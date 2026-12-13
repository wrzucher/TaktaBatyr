using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace TaktaBatyr;

public sealed class LiveDesk<TRole> : IAsyncDisposable
    where TRole : IRole
{
    private readonly TimeProvider _clock;
    private readonly Channel<DeskCommand> _commands = Channel.CreateUnbounded<DeskCommand>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
    private readonly List<Channel<DeskEvent<TRole>>> _subscribers = [];
    private readonly List<CardSlot> _cards = [];
    private readonly List<QuietWaiter> _quietWaiters = [];
    private readonly List<ActiveSubscriber> _attachedDeciders = [];
    private readonly Task _worker;
    private volatile Desk<TRole> _current = new(0, []);
    private long _version;
    private int _disposed;

    public LiveDesk(TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
        _worker = Task.Run(ProcessCommandsAsync);
    }

    public Desk<TRole> Current => _current;

    public void Put<TAuthor, T>(T? value, string key = "")
        where TAuthor : IRole
        where T : class
    {
        ArgumentNullException.ThrowIfNull(key);
        Enqueue(new PutCardCommand(typeof(T), key, typeof(TAuthor), CardState.Fresh, null, prev =>
            new Card<T>(key, typeof(TAuthor), prev + 1, CardState.Fresh, value),
            (at, card, desk) => new CardPut<TRole, T>(at, (Card<T>)card, desk)));
    }

    public void MarkUpdating<TAuthor, T>(string key = "")
        where TAuthor : IRole
        where T : class
    {
        ArgumentNullException.ThrowIfNull(key);
        Enqueue(new PutCardCommand(typeof(T), key, typeof(TAuthor), CardState.Updating, null, prev =>
            new Card<T>(key, typeof(TAuthor), prev + 1, CardState.Updating, FindExistingValue<T>(key)),
            (at, card, desk) => new CardPut<TRole, T>(at, (Card<T>)card, desk)));
    }

    public void MarkStale<TAuthor, T>(string because, string key = "")
        where TAuthor : IRole
        where T : class
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(because);
        ArgumentNullException.ThrowIfNull(key);
        Enqueue(new PutCardCommand(typeof(T), key, typeof(TAuthor), CardState.Stale, because, prev =>
            new Card<T>(key, typeof(TAuthor), prev + 1, CardState.Stale, FindExistingValue<T>(key), because),
            (at, card, desk) => new CardPut<TRole, T>(at, (Card<T>)card, desk)));
    }

    public void Remove<T>(string key = "")
        where T : class
    {
        ArgumentNullException.ThrowIfNull(key);
        Enqueue(new RemoveCardCommand(typeof(T), key));
    }

    internal IAsyncDisposable AttachCore<TDecision>(
        Func<Guid, Desk<TRole>, CancellationToken, IAsyncEnumerable<TDecision>> decide)
        where TDecision : class
    {
        var runner = new AttachedExecutor<TDecision>(this, decide, _clock);
        Enqueue(new AttachDeciderCommand(runner));
        return runner;
    }

    internal ManualSubscriber<TDecision> AttachManualCore<TDecision>()
        where TDecision : class
    {
        var seat = new ManualSubscriber<TDecision>(this, _clock);
        Enqueue(new AttachDeciderCommand(seat));
        return seat;
    }

    internal async Task<IReadOnlyList<Decision<TRole, TDecision>>> DecideOnceCoreAsync<TDecision>(
        Func<Guid, Desk<TRole>, CancellationToken, IAsyncEnumerable<TDecision>> decide,
        CancellationToken ct = default)
        where TDecision : class
    {
        var tcs = new TaskCompletionSource<IReadOnlyList<Decision<TRole, TDecision>>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var once = new OneShotDecider<TDecision>(this, decide, _clock, tcs, ct);
        Enqueue(new AttachDeciderCommand(once));
        await using (ct.Register(() => once.CancelExternal()))
        {
            return await tcs.Task;
        }
    }

    public Task QuietAsync(CancellationToken ct = default)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Enqueue(new WaitQuietCommand(tcs, ct));
        return tcs.Task;
    }

    public async IAsyncEnumerable<DeskEvent<TRole>> EventsAsync([EnumeratorCancellation] CancellationToken ct = default)
    {
        var channel = Channel.CreateUnbounded<DeskEvent<TRole>>(
            new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
        Enqueue(new SubscribeEventsCommand(channel));
        try
        {
            await foreach (var item in channel.Reader.ReadAllAsync(ct))
            {
                yield return item;
            }
        }
        finally
        {
            Enqueue(new UnsubscribeEventsCommand(channel));
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _commands.Writer.TryComplete();
        await _worker;
    }

    internal void PublishFromRunner(DeskEvent<TRole> deskEvent, ActiveSubscriber? finishedSubscriber = null)
    {
        _commands.Writer.TryWrite(new RunnerProgressCommand(deskEvent, finishedSubscriber));
    }

    internal void DetachSubscriber(ActiveSubscriber subscriber)
    {
        _commands.Writer.TryWrite(new DetachDeciderCommand(subscriber));
    }

    private T? FindExistingValue<T>(string key)
        where T : class
    {
        foreach (var slot in _cards)
        {
            if (slot.Card is Card<T> typed && string.Equals(slot.Key, key, StringComparison.Ordinal))
            {
                return typed.Value;
            }
        }

        return null;
    }

    private void Enqueue(DeskCommand command)
    {
        if (!_commands.Writer.TryWrite(command))
        {
            throw new ObjectDisposedException(nameof(LiveDesk<TRole>));
        }
    }

    private async Task ProcessCommandsAsync()
    {
        await foreach (var command in _commands.Reader.ReadAllAsync())
        {
            switch (command)
            {
                case PutCardCommand put:
                    ApplyPutCard(put);
                    break;
                case RemoveCardCommand remove:
                    ApplyRemoveCard(remove);
                    break;
                case AttachDeciderCommand attach:
                    _attachedDeciders.Add(attach.Subscriber);
                    if (_current.Version > 0 && _current.IsReady)
                    {
                        attach.Subscriber.OnDeskChanged(_current, triggeredByChange: true);
                    }

                    TryCompleteQuietWaiters();
                    break;
                case DetachDeciderCommand detach:
                    if (_attachedDeciders.Remove(detach.Subscriber))
                    {
                        detach.Subscriber.Stop(_current.Version);
                    }

                    TryCompleteQuietWaiters();
                    break;
                case RunnerProgressCommand progress:
                    Broadcast(progress.Event);
                    if (progress.FinishedSubscriber is { } oneShot && oneShot.RemoveWhenFinished)
                    {
                        _attachedDeciders.Remove(oneShot);
                    }

                    TryCompleteQuietWaiters();
                    break;
                case WaitQuietCommand wait:
                    var waiter = new QuietWaiter(wait.Completion, wait.CancellationToken);
                    _quietWaiters.Add(waiter);
                    TryCompleteQuietWaiters();
                    break;
                case SubscribeEventsCommand subscribe:
                    _subscribers.Add(subscribe.Channel);
                    break;
                case UnsubscribeEventsCommand unsubscribe:
                    _subscribers.Remove(unsubscribe.Channel);
                    unsubscribe.Channel.Writer.TryComplete();
                    break;
            }
        }

        foreach (var decider in _attachedDeciders)
        {
            decider.Stop(_current.Version);
        }

        _attachedDeciders.Clear();
        foreach (var sub in _subscribers)
        {
            sub.Writer.TryComplete();
        }

        _subscribers.Clear();
        foreach (var waiter in _quietWaiters)
        {
            waiter.Completion.TrySetCanceled();
        }

        _quietWaiters.Clear();
    }

    private void ApplyPutCard(PutCardCommand put)
    {
        var index = _cards.FindIndex(slot => slot.ValueType == put.ValueType && string.Equals(slot.Key, put.Key, StringComparison.Ordinal));
        var prevVersion = index >= 0 ? _cards[index].Card.Version : 0;
        var nextCard = put.Factory(prevVersion);
        if (index >= 0)
        {
            _cards[index] = new CardSlot(put.ValueType, put.Key, nextCard);
        }
        else
        {
            _cards.Add(new CardSlot(put.ValueType, put.Key, nextCard));
        }

        _version++;
        _current = new Desk<TRole>(_version, _cards.Select(slot => slot.Card).ToArray());
        Broadcast(put.EventFactory(_clock.GetUtcNow(), nextCard, _current));
        NotifyDeskChanged();
        TryCompleteQuietWaiters();
    }

    private void ApplyRemoveCard(RemoveCardCommand remove)
    {
        var index = _cards.FindIndex(slot => slot.ValueType == remove.ValueType && string.Equals(slot.Key, remove.Key, StringComparison.Ordinal));
        if (index < 0)
        {
            return;
        }

        _cards.RemoveAt(index);
        _version++;
        _current = new Desk<TRole>(_version, _cards.Select(slot => slot.Card).ToArray());
        Broadcast(new CardRemoved<TRole>(_clock.GetUtcNow(), remove.ValueType, remove.Key, _current));
        NotifyDeskChanged();
        TryCompleteQuietWaiters();
    }

    private void NotifyDeskChanged()
    {
        foreach (var decider in _attachedDeciders)
        {
            decider.OnDeskChanged(_current, triggeredByChange: true);
        }
    }

    private void Broadcast(DeskEvent<TRole> deskEvent)
    {
        foreach (var subscriber in _subscribers)
        {
            subscriber.Writer.TryWrite(deskEvent);
        }
    }

    private void TryCompleteQuietWaiters()
    {
        if (_quietWaiters.Count == 0)
        {
            return;
        }

        _quietWaiters.RemoveAll(waiter =>
        {
            if (waiter.CancellationToken.IsCancellationRequested)
            {
                waiter.Completion.TrySetCanceled(waiter.CancellationToken);
                return true;
            }

            return false;
        });

        if (!_current.IsReady || _attachedDeciders.Any(decider => decider.IsThinking))
        {
            return;
        }

        foreach (var waiter in _quietWaiters)
        {
            waiter.Completion.TrySetResult();
        }

        _quietWaiters.Clear();
    }

    internal abstract class ActiveSubscriber
    {
        public abstract bool IsThinking { get; }

        public virtual bool RemoveWhenFinished => false;

        public abstract void OnDeskChanged(Desk<TRole> desk, bool triggeredByChange);

        public abstract void Stop(long supersededByVersion);
    }

    private sealed class AttachedExecutor<TDecision>(
        LiveDesk<TRole> owner,
        Func<Guid, Desk<TRole>, CancellationToken, IAsyncEnumerable<TDecision>> decide,
        TimeProvider clock) : ActiveSubscriber, IAsyncDisposable
        where TDecision : class
    {
        private CancellationTokenSource? _cts;
        private Guid _sessionId;
        private Task _running = Task.CompletedTask;
        private volatile bool _thinking;

        public override bool IsThinking => _thinking;

        public override void OnDeskChanged(Desk<TRole> desk, bool triggeredByChange)
        {
            CancelCurrent(desk.Version);
            if (!desk.IsReady)
            {
                return;
            }

            var cts = new CancellationTokenSource();
            var sessionId = Guid.NewGuid();
            _cts = cts;
            _sessionId = sessionId;
            _thinking = true;
            owner.PublishFromRunner(new ThinkingStarted<TRole>(clock.GetUtcNow(), sessionId, desk));
            _running = RunAsync(sessionId, desk, cts.Token);
        }

        public override void Stop(long supersededByVersion) => CancelCurrent(supersededByVersion);

        public async ValueTask DisposeAsync()
        {
            owner.DetachSubscriber(this);
            try
            {
                await _running;
            }
            catch (OperationCanceledException)
            {
            }
        }

        private void CancelCurrent(long supersededByVersion)
        {
            if (_cts is { } existing)
            {
                _cts = null;
                if (_thinking)
                {
                    _thinking = false;
                    owner.PublishFromRunner(new ThinkingCanceled<TRole>(clock.GetUtcNow(), _sessionId, supersededByVersion));
                }

                existing.Cancel();
                existing.Dispose();
            }
        }

        private async Task RunAsync(Guid sessionId, Desk<TRole> basis, CancellationToken ct)
        {
            var count = 0;
            try
            {
                await foreach (var item in decide(sessionId, basis, ct))
                {
                    ct.ThrowIfCancellationRequested();
                    count++;
                    var decision = new Decision<TRole, TDecision>(Guid.NewGuid(), item, basis);
                    owner.PublishFromRunner(new Decided<TRole, TDecision>(clock.GetUtcNow(), sessionId, decision));
                }

                if (_sessionId == sessionId && !ct.IsCancellationRequested)
                {
                    _thinking = false;
                    owner.PublishFromRunner(new ThinkingCompleted<TRole>(clock.GetUtcNow(), sessionId, count));
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                if (_sessionId == sessionId)
                {
                    _thinking = false;
                    owner.PublishFromRunner(new ThinkingFailed<TRole>(clock.GetUtcNow(), sessionId, ex));
                }
            }
        }
    }

    private sealed class OneShotDecider<TDecision> : ActiveSubscriber
        where TDecision : class
    {
        private readonly LiveDesk<TRole> _owner;
        private readonly Func<Guid, Desk<TRole>, CancellationToken, IAsyncEnumerable<TDecision>> _decide;
        private readonly TimeProvider _clock;
        private readonly TaskCompletionSource<IReadOnlyList<Decision<TRole, TDecision>>> _tcs;
        private readonly CancellationToken _externalCt;
        private CancellationTokenSource? _cts;
        private Guid _sessionId;
        private volatile bool _thinking;

        public OneShotDecider(
            LiveDesk<TRole> owner,
            Func<Guid, Desk<TRole>, CancellationToken, IAsyncEnumerable<TDecision>> decide,
            TimeProvider clock,
            TaskCompletionSource<IReadOnlyList<Decision<TRole, TDecision>>> tcs,
            CancellationToken externalCt)
        {
            _owner = owner;
            _decide = decide;
            _clock = clock;
            _tcs = tcs;
            _externalCt = externalCt;
        }

        public override bool IsThinking => _thinking;

        public override bool RemoveWhenFinished => true;

        public override void OnDeskChanged(Desk<TRole> desk, bool triggeredByChange)
        {
            CancelCurrent(desk.Version);
            if (_externalCt.IsCancellationRequested)
            {
                _tcs.TrySetCanceled(_externalCt);
                return;
            }

            if (!desk.IsReady)
            {
                return;
            }

            var linked = CancellationTokenSource.CreateLinkedTokenSource(_externalCt);
            var sessionId = Guid.NewGuid();
            _cts = linked;
            _sessionId = sessionId;
            _thinking = true;
            _owner.PublishFromRunner(new ThinkingStarted<TRole>(_clock.GetUtcNow(), sessionId, desk));
            _ = RunOnceAsync(sessionId, desk, linked.Token);
        }

        public override void Stop(long supersededByVersion)
        {
            CancelCurrent(supersededByVersion);
            _tcs.TrySetCanceled();
        }

        public void CancelExternal()
        {
            _owner.DetachSubscriber(this);
            _tcs.TrySetCanceled(_externalCt);
        }

        private void CancelCurrent(long supersededByVersion)
        {
            if (_cts is { } existing)
            {
                _cts = null;
                if (_thinking)
                {
                    _thinking = false;
                    _owner.PublishFromRunner(new ThinkingCanceled<TRole>(_clock.GetUtcNow(), _sessionId, supersededByVersion));
                }

                existing.Cancel();
                existing.Dispose();
            }
        }

        private async Task RunOnceAsync(Guid sessionId, Desk<TRole> basis, CancellationToken ct)
        {
            var results = new List<Decision<TRole, TDecision>>();
            try
            {
                await foreach (var item in _decide(sessionId, basis, ct))
                {
                    ct.ThrowIfCancellationRequested();
                    var decision = new Decision<TRole, TDecision>(Guid.NewGuid(), item, basis);
                    results.Add(decision);
                    _owner.PublishFromRunner(new Decided<TRole, TDecision>(_clock.GetUtcNow(), sessionId, decision));
                }

                if (_sessionId == sessionId && !ct.IsCancellationRequested)
                {
                    _thinking = false;
                    _owner.PublishFromRunner(new ThinkingCompleted<TRole>(_clock.GetUtcNow(), sessionId, results.Count), this);
                    _tcs.TrySetResult(results);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested && !_externalCt.IsCancellationRequested)
            {
            }
            catch (OperationCanceledException) when (_externalCt.IsCancellationRequested)
            {
                _thinking = false;
                _owner.DetachSubscriber(this);
                _tcs.TrySetCanceled(_externalCt);
            }
            catch (Exception ex)
            {
                if (_sessionId == sessionId)
                {
                    _thinking = false;
                    _owner.PublishFromRunner(new ThinkingFailed<TRole>(_clock.GetUtcNow(), sessionId, ex), this);
                    _tcs.TrySetException(ex);
                }
            }
        }
    }

    internal sealed class ManualSubscriber<TDecision>(LiveDesk<TRole> owner, TimeProvider clock)
        : ActiveSubscriber, IAsyncDisposable
        where TDecision : class
    {
        public override bool IsThinking => false;

        public Decision<TRole, TDecision> Decide(TDecision? value)
        {
            var basis = owner.Current;
            var sessionId = Guid.NewGuid();
            var decision = new Decision<TRole, TDecision>(Guid.NewGuid(), value, basis);
            owner.PublishFromRunner(new Decided<TRole, TDecision>(clock.GetUtcNow(), sessionId, decision));
            return decision;
        }

        public override void OnDeskChanged(Desk<TRole> desk, bool triggeredByChange)
        {
        }

        public override void Stop(long supersededByVersion)
        {
        }

        public ValueTask DisposeAsync()
        {
            owner.DetachSubscriber(this);
            return ValueTask.CompletedTask;
        }
    }

    private abstract record DeskCommand;

    private sealed record PutCardCommand(
        Type ValueType,
        string Key,
        Type Author,
        CardState State,
        string? StaleBecause,
        Func<int, Card> Factory,
        Func<DateTimeOffset, Card, Desk<TRole>, DeskEvent<TRole>> EventFactory) : DeskCommand;

    private sealed record RemoveCardCommand(Type ValueType, string Key) : DeskCommand;

    private sealed record AttachDeciderCommand(ActiveSubscriber Subscriber) : DeskCommand;

    private sealed record DetachDeciderCommand(ActiveSubscriber Subscriber) : DeskCommand;

    private sealed record RunnerProgressCommand(DeskEvent<TRole> Event, ActiveSubscriber? FinishedSubscriber) : DeskCommand;

    private sealed record WaitQuietCommand(TaskCompletionSource Completion, CancellationToken CancellationToken) : DeskCommand;

    private sealed record SubscribeEventsCommand(Channel<DeskEvent<TRole>> Channel) : DeskCommand;

    private sealed record UnsubscribeEventsCommand(Channel<DeskEvent<TRole>> Channel) : DeskCommand;

    private sealed record CardSlot(Type ValueType, string Key, Card Card);

    private sealed record QuietWaiter(TaskCompletionSource Completion, CancellationToken CancellationToken);
}
