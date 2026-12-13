using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace TaktaBatyr;

/// <summary>Живой стол одной роли.</summary>
/// <remarks>
/// Все изменения применяет один читатель очереди, без блокировок. Стол изменился и ни одна карточка
/// не обновляется — <see cref="DeskReady{TRole}"/>. Стол готов, никто не думает и реактивные места
/// ответили — <see cref="DeskQuiet{TRole}"/>: ход кончился.
/// </remarks>
public sealed class LiveDesk<TRole> : ICardTable, IAsyncDisposable
    where TRole : IRole
{
    private readonly TimeProvider _clock;

    private readonly Channel<Command> _commands = Channel.CreateUnbounded<Command>(
        new UnboundedChannelOptions { SingleReader = true });

    // Кто автор какой карточки и какие места заняты — проверяется сразу, у вызывающего.
    private readonly ConcurrentDictionary<CardSlot, Type> _authors = new();

    private readonly ConcurrentDictionary<string, SeatMode> _seatNames = new(StringComparer.Ordinal);

    private readonly Task _worker;

    // Дальше — только читатель очереди.
    private readonly List<Card> _cards = [];

    private readonly Dictionary<string, SeatState> _seats = new(StringComparer.Ordinal);

    private readonly Dictionary<Guid, OpenThinking> _thinkings = [];

    private readonly List<Channel<DeskEvent<TRole>>> _subscribers = [];

    private readonly List<TaskCompletionSource> _quietWaiters = [];

    private bool _quiet = true;

    private long _quietVersion;

    private volatile Desk<TRole> _current = new(0, []);

    private int _disposed;

    /// <summary>Создать пустой стол.</summary>
    public LiveDesk(TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
        _worker = Task.Run(ProcessAsync);
    }

    /// <summary>Стол сейчас.</summary>
    public Desk<TRole> Current => _current;

    private DateTimeOffset Now => _clock.GetUtcNow();

    /// <summary>Подключить автора карточки.</summary>
    /// <remarks>
    /// Подключился — участвуешь: карточка сразу на столе, пустая и обновляется. Пока автор не сказал —
    /// <see cref="CardHandle{T}.Set(T)"/>, в том числе <see langword="null"/>, — стол не готов.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// У карточки с этим типом и ключом уже есть автор.
    /// </exception>
    public CardHandle<T> Connect<TAuthor, T>(string key = "")
        where TAuthor : IRole
        where T : class
    {
        ArgumentNullException.ThrowIfNull(key);
        ThrowIfDisposed();

        if (!_authors.TryAdd(new CardSlot(typeof(T), key), typeof(TAuthor)))
        {
            throw new InvalidOperationException($"Card {typeof(T).Name} '{key}' already has an author.");
        }

        var handle = new CardHandle<T>(this, typeof(TAuthor), key);

        // Автор ещё не сказал: стол не готов, ИИ не бежит отвечать на пустые карточки
        handle.MarkUpdating();

        return handle;
    }

    /// <summary>Дождаться конца хода.</summary>
    public Task QuietAsync(CancellationToken ct = default)
    {
        var waiter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Enqueue(new WaitQuietCommand(waiter));

        return waiter.Task.WaitAsync(ct);
    }

    /// <summary>События стола с момента вызова.</summary>
    /// <remarks>Подписка — сразу при вызове: перечислите результат, иначе события копятся.</remarks>
    public IAsyncEnumerable<DeskEvent<TRole>> EventsAsync(CancellationToken ct = default)
    {
        var channel = Channel.CreateUnbounded<DeskEvent<TRole>>(
            new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
        Enqueue(new SubscribeCommand(channel));

        return ReadEventsAsync(channel, ct);
    }

    /// <summary>Закрыть стол.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _commands.Writer.TryComplete();
        await _worker;
    }

    void ICardTable.Put(Type valueType, string key, Func<Card?, Card> next)
    {
        Enqueue(new PutCardCommand(valueType, key, next));
    }

    void ICardTable.Remove(Type valueType, string key)
    {
        // Сначала снять карточку, потом освободить авторство: новый автор встанет в очередь после
        TryEnqueue(new RemoveCardCommand(valueType, key));
        _authors.TryRemove(new CardSlot(valueType, key), out _);
    }

    internal void ReserveSeat(string name, SeatMode mode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ThrowIfDisposed();

        if (!_seatNames.TryAdd(name, mode))
        {
            throw new InvalidOperationException($"Seat '{name}' is already taken.");
        }

        Enqueue(new TakeSeatCommand(name, mode));
    }

    internal void LeaveSeat(string name)
    {
        TryEnqueue(new LeaveSeatCommand(name));
        _seatNames.TryRemove(name, out _);
    }

    internal Task<Desk<TRole>?> StartThinkingAsync(
        string seat,
        Guid id,
        CancellationTokenSource superseded,
        long? onlyAtVersion)
    {
        var basis = new TaskCompletionSource<Desk<TRole>?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        Enqueue(new StartThinkingCommand(seat, id, superseded, onlyAtVersion, basis));

        return basis.Task;
    }

    internal void PublishDecision(Guid thinking, Func<long, DateTimeOffset, DeskEvent<TRole>> decided)
    {
        Enqueue(new PublishDecisionCommand(thinking, decided));
    }

    internal void CompleteThinking(Guid thinking)
    {
        TryEnqueue(new CompleteThinkingCommand(thinking));
    }

    internal void AbandonThinking(Guid thinking)
    {
        TryEnqueue(new AbandonThinkingCommand(thinking));
    }

    internal void FailThinking(Guid thinking, Exception error)
    {
        TryEnqueue(new FailThinkingCommand(thinking, error));
    }

    private async IAsyncEnumerable<DeskEvent<TRole>> ReadEventsAsync(
        Channel<DeskEvent<TRole>> channel,
        [EnumeratorCancellation] CancellationToken ct)
    {
        try
        {
            await foreach (var deskEvent in channel.Reader.ReadAllAsync(ct))
            {
                yield return deskEvent;
            }
        }
        finally
        {
            TryEnqueue(new UnsubscribeCommand(channel));
        }
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
    }

    private void Enqueue(Command command)
    {
        if (!_commands.Writer.TryWrite(command))
        {
            throw new ObjectDisposedException(GetType().Name);
        }
    }

    private void TryEnqueue(Command command)
    {
        // Стол закрыт — уходить и заканчивать уже некуда
        _commands.Writer.TryWrite(command);
    }

    // ─────────────────────────────────────────
    // Читатель очереди
    // ─────────────────────────────────────────

    private async Task ProcessAsync()
    {
        await foreach (var command in _commands.Reader.ReadAllAsync())
        {
            Apply(command);
            UpdateQuiet();
        }

        Shutdown();
    }

    private void Apply(Command command)
    {
        switch (command)
        {
            case PutCardCommand put:
                ApplyPut(put);
                break;

            case RemoveCardCommand remove:
                ApplyRemove(remove);
                break;

            case TakeSeatCommand take:
                ApplyTakeSeat(take);
                break;

            case LeaveSeatCommand leave:
                ApplyLeaveSeat(leave);
                break;

            case StartThinkingCommand start:
                ApplyStartThinking(start);
                break;

            case PublishDecisionCommand publish:
                ApplyPublishDecision(publish);
                break;

            case CompleteThinkingCommand complete:
                ApplyCompleteThinking(complete);
                break;

            case AbandonThinkingCommand abandon:
                ApplyAbandonThinking(abandon);
                break;

            case FailThinkingCommand fail:
                ApplyFailThinking(fail);
                break;

            case WaitQuietCommand wait:
                _quietWaiters.Add(wait.Waiter);
                break;

            case SubscribeCommand subscribe:
                _subscribers.Add(subscribe.Channel);
                break;

            case UnsubscribeCommand unsubscribe:
                _subscribers.Remove(unsubscribe.Channel);
                unsubscribe.Channel.Writer.TryComplete();
                break;
        }
    }

    private void ApplyPut(PutCardCommand put)
    {
        var index = IndexOf(put.ValueType, put.Key);
        var previous = index >= 0 ? _cards[index] : null;
        var card = put.Next(previous);

        if (index >= 0)
        {
            _cards[index] = card;
        }
        else
        {
            _cards.Add(card);
        }

        var desk = ChangeDesk();
        Publish(new CardChanged<TRole>(desk.Version, Now, card, desk));
        AfterDeskChanged(desk);
    }

    private void ApplyRemove(RemoveCardCommand remove)
    {
        var index = IndexOf(remove.ValueType, remove.Key);
        if (index < 0)
        {
            return;
        }

        var card = _cards[index];
        _cards.RemoveAt(index);

        var desk = ChangeDesk();
        Publish(new CardRemoved<TRole>(desk.Version, Now, card.Author, card.ValueType, card.Key, desk));
        AfterDeskChanged(desk);
    }

    private Desk<TRole> ChangeDesk()
    {
        var desk = new Desk<TRole>(_current.Version + 1, _cards.ToArray());
        _current = desk;

        return desk;
    }

    private void AfterDeskChanged(Desk<TRole> desk)
    {
        // Стол изменился под размышлениями — сигнал, а не отмена
        foreach (var thinking in _thinkings.Values)
        {
            if (thinking.Superseded || thinking.Closed)
            {
                continue;
            }

            // Сначала сигнал, потом событие: кто увидел событие, тот видит и взведённый токен
            thinking.Superseded = true;
            thinking.Signal();
            Publish(new ThinkingSuperseded<TRole>(desk.Version, Now, thinking.Seat.Name, thinking.Id));
        }

        if (!desk.IsReady)
        {
            return;
        }

        // Реактивные места должны ответить на этот стол
        foreach (var seat in _seats.Values)
        {
            if (seat.Mode == SeatMode.Reactive)
            {
                seat.OwesAnswer = true;
            }
        }

        Publish(new DeskReady<TRole>(desk.Version, Now, desk));
    }

    private void ApplyTakeSeat(TakeSeatCommand take)
    {
        var desk = _current;
        var seat = new SeatState(take.Name, take.Mode);

        // Сел за готовый стол — отвечает и на него
        seat.OwesAnswer = take.Mode == SeatMode.Reactive && desk.Version > 0 && desk.IsReady;

        _seats.Add(seat.Name, seat);
        Publish(new SeatTaken<TRole>(desk.Version, Now, seat.Name, seat.Mode, desk));
    }

    private void ApplyLeaveSeat(LeaveSeatCommand leave)
    {
        if (!_seats.Remove(leave.Name))
        {
            return;
        }

        var version = _current.Version;

        // Недодуманное брошено. Источник отмены освободим, когда исполнитель сам закончит
        foreach (var thinking in _thinkings.Values)
        {
            if (thinking.Seat.Name != leave.Name || thinking.Closed)
            {
                continue;
            }

            thinking.Closed = true;
            thinking.Signal();
            Publish(new ThinkingAbandoned<TRole>(version, Now, leave.Name, thinking.Id));
        }

        Publish(new SeatLeft<TRole>(version, Now, leave.Name));
    }

    private void ApplyStartThinking(StartThinkingCommand start)
    {
        if (!_seats.TryGetValue(start.Seat, out var seat))
        {
            start.Basis.TrySetException(new InvalidOperationException($"Seat '{start.Seat}' has left."));
            return;
        }

        var desk = _current;

        // Стол уже другой — думать не на чем: о новом готовом столе придёт свой DeskReady
        if (start.OnlyAtVersion is { } version && version != desk.Version)
        {
            start.Basis.TrySetResult(null);
            return;
        }

        // Размышление всегда на текущем столе — значит, это ответ на него
        seat.OwesAnswer = false;
        _thinkings.Add(start.Id, new OpenThinking(start.Id, seat, start.Signal));

        Publish(new ThinkingStarted<TRole>(desk.Version, Now, seat.Name, start.Id, desk));
        start.Basis.TrySetResult(desk);
    }

    private void ApplyPublishDecision(PublishDecisionCommand publish)
    {
        // Размышление брошено, место ушло — решение не публикуем
        if (!_thinkings.TryGetValue(publish.Thinking, out var thinking) || thinking.Closed)
        {
            return;
        }

        // Реактивное место отвечает только на текущий стол: решение со старого — опоздало.
        // Порядок знает только читатель очереди, поэтому проверка здесь, а не у исполнителя.
        if (thinking.Superseded && thinking.Seat.Mode == SeatMode.Reactive)
        {
            return;
        }

        thinking.Published++;
        Publish(publish.Decided(_current.Version, Now));
    }

    private void ApplyCompleteThinking(CompleteThinkingCommand complete)
    {
        if (Finish(complete.Thinking) is not { } thinking)
        {
            return;
        }

        Publish(new ThinkingCompleted<TRole>(
            _current.Version,
            Now,
            thinking.Seat.Name,
            thinking.Id,
            thinking.Published));
    }

    private void ApplyAbandonThinking(AbandonThinkingCommand abandon)
    {
        if (Finish(abandon.Thinking) is not { } thinking)
        {
            return;
        }

        Publish(new ThinkingAbandoned<TRole>(
            _current.Version,
            Now,
            thinking.Seat.Name,
            thinking.Id));
    }

    private void ApplyFailThinking(FailThinkingCommand fail)
    {
        if (Finish(fail.Thinking) is not { } thinking)
        {
            return;
        }

        Publish(new ThinkingFailed<TRole>(
            _current.Version,
            Now,
            thinking.Seat.Name,
            thinking.Id,
            fail.Error));
    }

    // Исполнитель закончил размышление: источник отмены больше не нужен.
    // Вернёт null, если публиковать нечего: размышления нет или стол уже закрыл его (место ушло).
    private OpenThinking? Finish(Guid id)
    {
        if (!_thinkings.Remove(id, out var thinking))
        {
            return null;
        }

        thinking.Release();

        return thinking.Closed ? null : thinking;
    }

    private void UpdateQuiet()
    {
        var desk = _current;
        var quiet = desk.IsReady
            && _thinkings.Values.All(thinking => thinking.Closed)
            && _seats.Values.All(seat => !seat.OwesAnswer);

        // Ход кончился: стол стих или стих на новой версии
        if (quiet && (!_quiet || _quietVersion != desk.Version))
        {
            Publish(new DeskQuiet<TRole>(desk.Version, Now));
            _quietVersion = desk.Version;
        }

        _quiet = quiet;

        if (!quiet)
        {
            return;
        }

        foreach (var waiter in _quietWaiters)
        {
            waiter.TrySetResult();
        }

        _quietWaiters.Clear();
    }

    private void Shutdown()
    {
        // Стол закрыт — сигнал всем, кто ещё думает. Источники отмены не освобождаем:
        // исполнители могут ещё держать токен
        foreach (var thinking in _thinkings.Values)
        {
            thinking.Signal();
        }

        _thinkings.Clear();

        foreach (var subscriber in _subscribers)
        {
            subscriber.Writer.TryComplete();
        }

        _subscribers.Clear();

        foreach (var waiter in _quietWaiters)
        {
            waiter.TrySetCanceled();
        }

        _quietWaiters.Clear();
    }

    private int IndexOf(Type valueType, string key)
    {
        return _cards.FindIndex(card =>
            card.ValueType == valueType
            && string.Equals(card.Key, key, StringComparison.Ordinal));
    }

    private void Publish(DeskEvent<TRole> deskEvent)
    {
        foreach (var subscriber in _subscribers)
        {
            subscriber.Writer.TryWrite(deskEvent);
        }
    }

    // ─────────────────────────────────────────
    // Состояние читателя и команды
    // ─────────────────────────────────────────

    private readonly record struct CardSlot(Type ValueType, string Key);

    private sealed class SeatState(string name, SeatMode mode)
    {
        public string Name { get; } = name;

        public SeatMode Mode { get; } = mode;

        public bool OwesAnswer { get; set; }
    }

    private sealed class OpenThinking(Guid id, SeatState seat, CancellationTokenSource source)
    {
        private Task? _signalling;

        public Guid Id { get; } = id;

        public SeatState Seat { get; } = seat;

        // Стол изменился после начала размышления
        public bool Superseded { get; set; }

        // Стол закрыл размышление (место ушло); ждём, когда исполнитель закончит сам
        public bool Closed { get; set; }

        // Сколько решений опубликовано
        public int Published { get; set; }

        // Подать сигнал Superseded. Обработчики токена работают не на читателе очереди
        public void Signal()
        {
            _signalling ??= source.CancelAsync();
        }

        // Освободить источник отмены — после того как сигнал доставлен
        public void Release()
        {
            if (_signalling is { IsCompleted: false } signalling)
            {
                _ = signalling.ContinueWith(_ => source.Dispose(), TaskScheduler.Default);
                return;
            }

            source.Dispose();
        }
    }

    private abstract record Command;

    private sealed record PutCardCommand(
        Type ValueType,
        string Key,
        Func<Card?, Card> Next) : Command;

    private sealed record RemoveCardCommand(
        Type ValueType,
        string Key) : Command;

    private sealed record TakeSeatCommand(
        string Name,
        SeatMode Mode) : Command;

    private sealed record LeaveSeatCommand(string Name) : Command;

    private sealed record StartThinkingCommand(
        string Seat,
        Guid Id,
        CancellationTokenSource Signal,
        long? OnlyAtVersion,
        TaskCompletionSource<Desk<TRole>?> Basis) : Command;

    private sealed record PublishDecisionCommand(
        Guid Thinking,
        Func<long, DateTimeOffset, DeskEvent<TRole>> Decided) : Command;

    private sealed record CompleteThinkingCommand(Guid Thinking) : Command;

    private sealed record AbandonThinkingCommand(Guid Thinking) : Command;

    private sealed record FailThinkingCommand(
        Guid Thinking,
        Exception Error) : Command;

    private sealed record WaitQuietCommand(TaskCompletionSource Waiter) : Command;

    private sealed record SubscribeCommand(Channel<DeskEvent<TRole>> Channel) : Command;

    private sealed record UnsubscribeCommand(Channel<DeskEvent<TRole>> Channel) : Command;
}
