using System.Runtime.CompilerServices;
using Xunit;

namespace TaktaBatyr.Tests.Samples;

// Внутри пространства имён: имена примера важнее одноимённых из TestKit
using TaktaBatyr.Samples.CarConsultant;

public sealed class CarConsultingOfficeTests
{
    private const string PriceAnswer = "От 10 до 15 млн тенге. В каком вы городе?";

    [Fact]
    public async Task PriceQuestion_ConsultantAnswersByBook()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var office = new CarConsultingOffice(new KeywordClassifier(), new BookConsultant());

        office.ClientSays("Сколько стоит Camry?");

        var reply = await office.Outbox.ReadAsync(ct);
        Assert.Equal(Speaker.Consultant, reply.From);
        Assert.Equal(PriceAnswer, reply.Text);
    }

    [Fact]
    public async Task HotLead_GoesToManager_AndManagerAnswers()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var office = new CarConsultingOffice(new KeywordClassifier(), new BookConsultant());
        await using var manager = office.ManagerDesk.Sit<Manager, ManagerStep>("manager");

        office.ClientSays("Беру, позовите менеджера");

        var handover = await office.Outbox.ReadAsync(ct);
        Assert.Equal("Передаю вас менеджеру, он скоро напишет.", handover.Text);

        // Менеджер видит горячего клиента на своём столе и отвечает сам
        await using (var thinking = await manager.ThinkAsync())
        {
            var handoff = thinking.Basis.Get<Handoff>();
            Assert.NotNull(handoff);
            Assert.Equal("Беру, позовите менеджера", handoff.Conversation.LastClientText);

            thinking.Decide(new ManagerReply("Здравствуйте, я менеджер. Когда удобно созвониться?"));
        }

        var answer = await office.Outbox.ReadAsync(ct);
        Assert.Equal(Speaker.Manager, answer.From);
    }

    [Fact]
    public async Task ClientWritesAgain_WhileClassifying_AnswerIsToNewMessage()
    {
        var ct = TestContext.Current.CancellationToken;
        var classifier = new SlowFirstClassifier();
        await using var office = new CarConsultingOffice(classifier, new BookConsultant());

        office.ClientSays("Здравствуйте");
        await classifier.FirstStarted.WaitAsync(ct);

        // Клиент дописал, пока классификатор думал над первой репликой
        office.ClientSays("Сколько стоит Camry?");

        var reply = await office.Outbox.ReadAsync(ct);
        Assert.Equal(PriceAnswer, reply.Text);
    }

    // Над первой репликой думает, пока не отменят; дальше — по ключевым словам
    private sealed class SlowFirstClassifier : IExecutor<Classifier, Situation>
    {
        private readonly KeywordClassifier _inner = new();

        private readonly TaskCompletionSource _firstStarted =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        private int _calls;

        public Task FirstStarted => _firstStarted.Task;

        public async IAsyncEnumerable<Situation> DecideAsync(
            Desk<Classifier> desk,
            Guid thinkingId,
            [EnumeratorCancellation] CancellationToken ct)
        {
            if (Interlocked.Increment(ref _calls) == 1)
            {
                _firstStarted.SetResult();
                await Task.Delay(Timeout.Infinite, ct);
            }

            await foreach (var situation in _inner.DecideAsync(desk, thinkingId, ct))
            {
                yield return situation;
            }
        }
    }
}
