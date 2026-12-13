namespace TaktaBatyr;

/// <summary>Как исполнитель сидит за столом.</summary>
public enum SeatMode
{
    /// <summary>Решает, когда хочет: человек, автономный агент.</summary>
    /// <remarks>Ход ждёт его, только пока он думает.</remarks>
    Free,

    /// <summary>Отвечает на каждое «стол готов». Ход ждёт его ответа.</summary>
    /// <remarks>Стол изменился под размышлением — его решения уже не публикуются.</remarks>
    Reactive,
}

/// <summary>Место исполнителя роли за столом. Исполнитель живёт сам по себе.</summary>
/// <remarks>Выдаёт <see cref="LiveDeskExtensions.Sit{TRole, TDecision}"/>.</remarks>
public sealed class Seat<TRole, TDecision> : IAsyncDisposable
    where TRole : IRole<TDecision>
    where TDecision : class
{
    private readonly LiveDesk<TRole> _desk;

    private int _disposed;

    internal Seat(LiveDesk<TRole> desk, string name, SeatMode mode)
    {
        _desk = desk;
        Name = name;
        Mode = mode;
    }

    /// <summary>Имя места. Им помечены решения.</summary>
    public string Name { get; }

    /// <summary>Как исполнитель сидит за столом.</summary>
    public SeatMode Mode { get; }

    /// <summary>Стол сейчас.</summary>
    public Desk<TRole> Current => _desk.Current;

    /// <summary>Начать думать на текущем столе.</summary>
    public async Task<Thinking<TRole, TDecision>> ThinkAsync()
    {
        var thinking = await StartAsync(deskVersion: null);

        // Без условия на версию стол всегда даёт размышление
        return thinking!;
    }

    /// <summary>Начать думать, только если стол всё ещё этой версии.</summary>
    /// <returns>Размышление или <see langword="null"/>, если стол уже изменился.</returns>
    /// <remarks>
    /// Для исполнителя на событиях: увидел <see cref="DeskReady{TRole}"/> — думает на том же столе.
    /// </remarks>
    public Task<Thinking<TRole, TDecision>?> TryThinkAsync(long deskVersion)
    {
        return StartAsync(deskVersion);
    }

    /// <summary>Встать из-за стола. Недодуманное брошено.</summary>
    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _desk.LeaveSeat(Name);
        }

        return ValueTask.CompletedTask;
    }

    private async Task<Thinking<TRole, TDecision>?> StartAsync(long? deskVersion)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        var id = Guid.NewGuid();
        var superseded = new CancellationTokenSource();
        var basis = await _desk.StartThinkingAsync(Name, id, superseded, deskVersion);

        if (basis is null)
        {
            superseded.Dispose();
            return null;
        }

        return new Thinking<TRole, TDecision>(_desk, Name, id, basis, superseded.Token);
    }
}

/// <summary>Одно размышление исполнителя. Всё уходит в очередь стола.</summary>
public sealed class Thinking<TRole, TDecision> : IAsyncDisposable
    where TRole : IRole<TDecision>
    where TDecision : class
{
    private readonly LiveDesk<TRole> _desk;

    private int _ended;

    internal Thinking(
        LiveDesk<TRole> desk,
        string seat,
        Guid id,
        Desk<TRole> basis,
        CancellationToken superseded)
    {
        _desk = desk;
        Seat = seat;
        Id = id;
        Basis = basis;
        Superseded = superseded;
    }

    /// <summary>Размышление.</summary>
    public Guid Id { get; }

    /// <summary>Место исполнителя.</summary>
    public string Seat { get; }

    /// <summary>Стол, на котором думаем.</summary>
    public Desk<TRole> Basis { get; }

    /// <summary>Стол изменился после <see cref="Basis"/>, место ушло или стол закрыт.</summary>
    /// <remarks>
    /// Сигнал: бросать или дописать — решает исполнитель свободного места. Токен действителен до конца
    /// размышления.
    /// </remarks>
    public CancellationToken Superseded { get; }

    /// <summary>Решение на снимке <see cref="Basis"/>.</summary>
    /// <remarks>
    /// Публикует стол. Не опубликует, если место ушло или — у реактивного места — стол уже изменился.
    /// </remarks>
    public Decision<TRole, TDecision> Decide(TDecision decision)
    {
        ArgumentNullException.ThrowIfNull(decision);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _ended) != 0, this);

        var result = new Decision<TRole, TDecision>(Guid.NewGuid(), Seat, Id, decision, Basis);
        _desk.PublishDecision(Id, (version, at) => new Decided<TRole, TDecision>(version, at, result));

        return result;
    }

    /// <summary>Бросить размышление.</summary>
    public void Abandon()
    {
        if (TryEnd())
        {
            _desk.AbandonThinking(Id);
        }
    }

    /// <summary>Размышление закончилось ошибкой.</summary>
    public void Fail(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);

        if (TryEnd())
        {
            _desk.FailThinking(Id, error);
        }
    }

    /// <summary>Додумал. После <see cref="Abandon"/> или <see cref="Fail"/> ничего не делает.</summary>
    public ValueTask DisposeAsync()
    {
        if (TryEnd())
        {
            _desk.CompleteThinking(Id);
        }

        return ValueTask.CompletedTask;
    }

    private bool TryEnd()
    {
        return Interlocked.Exchange(ref _ended, 1) == 0;
    }
}
