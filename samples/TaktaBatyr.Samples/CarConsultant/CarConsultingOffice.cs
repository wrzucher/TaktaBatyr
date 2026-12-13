using System.Collections.Immutable;
using System.Threading.Channels;

namespace TaktaBatyr.Samples.CarConsultant;

/// <summary>Офис консультанта по машинам: три стола и связи между ними.</summary>
/// <remarks>
/// Ход: клиент написал → классификатор решает, что за ситуация → книжка даёт указание →
/// консультант отвечает или передаёт менеджеру. Каждая стрелка — подписка на события стола.
/// </remarks>
public sealed class CarConsultingOffice : IAsyncDisposable
{
    private readonly LiveDesk<Classifier> _classifierDesk = new();

    private readonly LiveDesk<Consultant> _consultantDesk = new();

    private readonly LiveDesk<Manager> _managerDesk = new();

    // Стол классификатора: переписка
    private readonly CardHandle<Conversation> _classifierConversation;

    // Стол консультанта: переписка, ситуация, указание книжки
    private readonly CardHandle<Conversation> _consultantConversation;

    private readonly CardHandle<Situation> _situation;

    private readonly CardHandle<StageInstruction> _instruction;

    // Стол менеджера: передача горячего клиента
    private readonly CardHandle<Handoff> _handoff;

    private readonly Channel<Message> _outbox = Channel.CreateUnbounded<Message>();

    private readonly CancellationTokenSource _stop = new();

    // Связка — сама маленький стол: реплики клиента и решения столов применяются по одному
    private readonly Lock _gate = new();

    private readonly Task[] _wiring;

    private readonly IAsyncDisposable _classifier;

    private readonly IAsyncDisposable _consultant;

    private ImmutableList<Message> _transcript = [];

    private Conversation? _conversation;

    public CarConsultingOffice(
        IExecutor<Classifier, Situation> classifier,
        IExecutor<Consultant, ConsultantStep> consultant)
    {
        _classifierConversation = _classifierDesk.Connect<Client, Conversation>();

        _consultantConversation = _consultantDesk.Connect<Client, Conversation>();
        _situation = _consultantDesk.Connect<Classifier, Situation>();
        _instruction = _consultantDesk.Connect<Books, StageInstruction>();

        // Горячего клиента пока нет
        _handoff = _managerDesk.Connect<Consultant, Handoff>();
        _handoff.Set(null);

        // Подписки — до посадки исполнителей: ни одно решение не потеряется
        _wiring =
        [
            Wire(_classifierDesk, OnClassifier),
            Wire(_consultantDesk, OnConsultant),
            Wire(_managerDesk, OnManager),
        ];

        // ИИ — реактивно. Менеджер садится сам: ManagerDesk.Sit
        _classifier = _classifierDesk.Attach(classifier, "classifier");
        _consultant = _consultantDesk.Attach(consultant, "consultant");
    }

    /// <summary>Стол менеджера. Человек садится за него сам.</summary>
    public LiveDesk<Manager> ManagerDesk => _managerDesk;

    /// <summary>Что ушло клиенту.</summary>
    public ChannelReader<Message> Outbox => _outbox.Reader;

    /// <summary>Клиент написал. Начинается ход.</summary>
    public void ClientSays(string text)
    {
        lock (_gate)
        {
            _conversation = Append(new Message(Speaker.Client, text));

            // Ситуация и указание устарели: пока классификатор и книжка не скажут, консультант ждёт
            _situation.MarkUpdating();
            _instruction.MarkUpdating();

            _consultantConversation.Set(_conversation);
            _classifierConversation.Set(_conversation);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _classifier.DisposeAsync();
        await _consultant.DisposeAsync();

        await _stop.CancelAsync();
        await Task.WhenAll(_wiring);

        await _classifierDesk.DisposeAsync();
        await _consultantDesk.DisposeAsync();
        await _managerDesk.DisposeAsync();

        _outbox.Writer.TryComplete();
        _stop.Dispose();
    }

    // Классификатор решил → ситуация на столе консультанта, следом указание книжки
    private void OnClassifier(DeskEvent<Classifier> e)
    {
        if (e is not Decided<Classifier, Situation> decided)
        {
            return;
        }

        lock (_gate)
        {
            // Клиент успел написать ещё: решение принято на старой переписке
            if (!ReferenceEquals(decided.Decision.Basis.Get<Conversation>(), _conversation))
            {
                return;
            }

            var situation = decided.Decision.Value;
            _situation.Set(situation);

            // Книжка — код: указание по ситуации
            _instruction.Set(ConsultantBook.For(situation.Kind));
        }
    }

    // Консультант решил → ответ клиенту или передача менеджеру
    private void OnConsultant(DeskEvent<Consultant> e)
    {
        if (e is not Decided<Consultant, ConsultantStep> decided)
        {
            return;
        }

        lock (_gate)
        {
            switch (decided.Decision.Value)
            {
                case Reply reply:
                {
                    Send(Speaker.Consultant, reply.Text);
                    break;
                }

                case Escalate escalate:
                {
                    var conversation = decided.Decision.Basis.Get<Conversation>()!;
                    _handoff.Set(new Handoff(escalate.Reason, conversation));
                    Send(Speaker.Consultant, "Передаю вас менеджеру, он скоро напишет.");
                    break;
                }
            }
        }
    }

    // Менеджер решил → ответ клиенту
    private void OnManager(DeskEvent<Manager> e)
    {
        if (e is not Decided<Manager, ManagerStep> { Decision.Value: ManagerReply reply })
        {
            return;
        }

        lock (_gate)
        {
            Send(Speaker.Manager, reply.Text);
        }
    }

    // Ответ уходит клиенту и в переписку. На столы попадёт со следующей репликой клиента:
    // свой ответ ИИ не будит
    private void Send(Speaker from, string text)
    {
        var message = new Message(from, text);
        Append(message);
        _outbox.Writer.TryWrite(message);
    }

    private Conversation Append(Message message)
    {
        _transcript = _transcript.Add(message);

        return new Conversation(_transcript);
    }

    private Task Wire<TRole>(LiveDesk<TRole> desk, Action<DeskEvent<TRole>> handle)
        where TRole : IRole
    {
        // Подписка сразу, обработка — в фоне
        var events = desk.EventsAsync(_stop.Token);

        return Task.Run(async () =>
        {
            try
            {
                await foreach (var e in events)
                {
                    handle(e);
                }
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested)
            {
                // Офис закрыт
            }
        });
    }
}
