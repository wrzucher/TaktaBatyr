namespace TaktaBatyr;

public interface IRole;

public interface IRole<TDecision> : IRole
    where TDecision : class;

public enum CardState
{
    Fresh,
    Updating,
    Stale,
}

public interface ICardVisitor
{
    void Visit<T>(Card<T> card)
        where T : class;
}

public abstract record Card(
    string Key,
    Type Author,
    int Version,
    CardState State,
    string? StaleBecause = null)
{
    public abstract Type ValueType { get; }

    public abstract void Accept(ICardVisitor visitor);
}

public sealed record Card<T>(
    string Key,
    Type Author,
    int Version,
    CardState State,
    T? Value,
    string? StaleBecause = null) : Card(Key, Author, Version, State, StaleBecause)
    where T : class
{
    public override Type ValueType => typeof(T);

    public override void Accept(ICardVisitor visitor)
    {
        ArgumentNullException.ThrowIfNull(visitor);
        visitor.Visit(this);
    }
}

public sealed record Desk<TRole>(long Version, IReadOnlyList<Card> Cards)
    where TRole : IRole
{
    public bool IsReady => Cards.All(card => card.State != CardState.Updating);

    public Card<T>? FindCard<T>(string key = "")
        where T : class
    {
        foreach (var card in Cards)
        {
            if (card is Card<T> typed && string.Equals(typed.Key, key, StringComparison.Ordinal))
            {
                return typed;
            }
        }

        return null;
    }

    public T? Get<T>(string key = "")
        where T : class => FindCard<T>(key)?.Value;
}

public sealed record Decision<TRole, TDecision>(
    Guid Id,
    TDecision? Value,
    Desk<TRole> Basis)
    where TRole : IRole
    where TDecision : class;

public interface IExecutor<TRole, TDecision>
    where TRole : IRole<TDecision>
    where TDecision : class
{
    IAsyncEnumerable<TDecision> DecideAsync(Guid sessionId, Desk<TRole> desk, CancellationToken ct);
}

public sealed class ManualSeat<TRole, TDecision> : IAsyncDisposable
    where TRole : IRole<TDecision>
    where TDecision : class
{
    private readonly LiveDesk<TRole> _desk;
    private readonly LiveDesk<TRole>.ManualSubscriber<TDecision> _subscriber;

    internal ManualSeat(LiveDesk<TRole> desk, LiveDesk<TRole>.ManualSubscriber<TDecision> subscriber)
    {
        _desk = desk;
        _subscriber = subscriber;
    }

    public Desk<TRole> Current => _desk.Current;

    public Decision<TRole, TDecision> Decide(TDecision? value) => _subscriber.Decide(value);

    public ValueTask DisposeAsync() => _subscriber.DisposeAsync();
}

public static class LiveDeskExtensions
{
    public static IAsyncDisposable Attach<TRole, TDecision>(
        this LiveDesk<TRole> desk,
        IExecutor<TRole, TDecision> executor)
        where TRole : IRole<TDecision>
        where TDecision : class
    {
        ArgumentNullException.ThrowIfNull(desk);
        ArgumentNullException.ThrowIfNull(executor);
        return desk.AttachCore(executor.DecideAsync);
    }

    public static ManualSeat<TRole, TDecision> AttachManual<TRole, TDecision>(this LiveDesk<TRole> desk)
        where TRole : IRole<TDecision>
        where TDecision : class
    {
        ArgumentNullException.ThrowIfNull(desk);
        return new ManualSeat<TRole, TDecision>(desk, desk.AttachManualCore<TDecision>());
    }

    public static Task<IReadOnlyList<Decision<TRole, TDecision>>> DecideOnceAsync<TRole, TDecision>(
        this LiveDesk<TRole> desk,
        IExecutor<TRole, TDecision> executor,
        CancellationToken ct = default)
        where TRole : IRole<TDecision>
        where TDecision : class
    {
        ArgumentNullException.ThrowIfNull(desk);
        ArgumentNullException.ThrowIfNull(executor);
        return desk.DecideOnceCoreAsync(executor.DecideAsync, ct);
    }
}

public abstract record DeskEvent<TRole>(DateTimeOffset At)
    where TRole : IRole;

public sealed record CardPut<TRole, T>(DateTimeOffset At, Card<T> Card, Desk<TRole> Desk) : DeskEvent<TRole>(At)
    where TRole : IRole
    where T : class;

public sealed record CardRemoved<TRole>(DateTimeOffset At, Type ValueType, string Key, Desk<TRole> Desk) : DeskEvent<TRole>(At)
    where TRole : IRole;

public sealed record ThinkingStarted<TRole>(DateTimeOffset At, Guid SessionId, Desk<TRole> Basis) : DeskEvent<TRole>(At)
    where TRole : IRole;

public sealed record ThinkingCanceled<TRole>(DateTimeOffset At, Guid SessionId, long SupersededByDeskVersion) : DeskEvent<TRole>(At)
    where TRole : IRole;

public sealed record Decided<TRole, TDecision>(
    DateTimeOffset At,
    Guid SessionId,
    Decision<TRole, TDecision> Decision) : DeskEvent<TRole>(At)
    where TRole : IRole
    where TDecision : class;

public sealed record ThinkingCompleted<TRole>(DateTimeOffset At, Guid SessionId, int EmittedCount) : DeskEvent<TRole>(At)
    where TRole : IRole;

public sealed record ThinkingFailed<TRole>(DateTimeOffset At, Guid SessionId, Exception Error) : DeskEvent<TRole>(At)
    where TRole : IRole;
