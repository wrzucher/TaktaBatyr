namespace TaktaBatyr;

/// <summary>Исполнитель-функция: стол на вход, ноль или несколько решений на выход.</summary>
/// <remarks>ИИ или код.</remarks>
public interface IExecutor<TRole, TDecision>
    where TRole : IRole<TDecision>
    where TDecision : class
{
    /// <summary>Решить на снимке стола.</summary>
    /// <param name="desk">Снимок стола.</param>
    /// <param name="thinkingId">Размышление — ключ склейки с журналом исполнителя.</param>
    /// <param name="ct">Стол изменился или исполнителя сняли.</param>
    IAsyncEnumerable<TDecision> DecideAsync(
        Desk<TRole> desk,
        Guid thinkingId,
        CancellationToken ct);
}

/// <summary>Посадка исполнителей за стол.</summary>
public static class LiveDeskExtensions
{
    /// <summary>Посадить исполнителя роли. Мест может быть несколько; имя у каждого своё.</summary>
    /// <exception cref="InvalidOperationException">Место с таким именем уже занято.</exception>
    public static Seat<TRole, TDecision> Sit<TRole, TDecision>(
        this LiveDesk<TRole> desk,
        string name,
        SeatMode mode = SeatMode.Free)
        where TRole : IRole<TDecision>
        where TDecision : class
    {
        ArgumentNullException.ThrowIfNull(desk);

        desk.ReserveSeat(name, mode);

        return new Seat<TRole, TDecision>(desk, name, mode);
    }

    /// <summary>Посадить исполнителя-функцию реактивно.</summary>
    /// <remarks>
    /// Обвязка на событиях стола: <see cref="DeskReady{TRole}"/> — думать заново; стол изменился —
    /// исполнитель получает отмену и размышление брошено.
    /// </remarks>
    public static IAsyncDisposable Attach<TRole, TDecision>(
        this LiveDesk<TRole> desk,
        IExecutor<TRole, TDecision> executor,
        string name)
        where TRole : IRole<TDecision>
        where TDecision : class
    {
        ArgumentNullException.ThrowIfNull(desk);
        ArgumentNullException.ThrowIfNull(executor);

        // Подписаться до посадки: своё SeatTaken не пропустить
        var events = desk.EventsAsync();
        var seat = desk.Sit<TRole, TDecision>(name, SeatMode.Reactive);

        return new ReactiveSeat<TRole, TDecision>(seat, executor, events);
    }
}

/// <summary>Реактивное место: думает на каждое «стол готов».</summary>
internal sealed class ReactiveSeat<TRole, TDecision> : IAsyncDisposable
    where TRole : IRole<TDecision>
    where TDecision : class
{
    private readonly Seat<TRole, TDecision> _seat;

    private readonly IExecutor<TRole, TDecision> _executor;

    private readonly CancellationTokenSource _stop = new();

    private readonly List<Task> _runs = [];

    private readonly Task _listening;

    private Thinking<TRole, TDecision>? _current;

    public ReactiveSeat(
        Seat<TRole, TDecision> seat,
        IExecutor<TRole, TDecision> executor,
        IAsyncEnumerable<DeskEvent<TRole>> events)
    {
        _seat = seat;
        _executor = executor;
        _listening = Task.Run(() => ListenAsync(events));
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        await _listening;
        await Task.WhenAll(_runs);
        await _seat.DisposeAsync();
        _stop.Dispose();
    }

    private async Task ListenAsync(IAsyncEnumerable<DeskEvent<TRole>> events)
    {
        try
        {
            await foreach (var deskEvent in events.WithCancellation(_stop.Token))
            {
                var ready = ReadyVersion(deskEvent);

                // Уже думаем на этом столе или новее
                if (ready == 0 || _current?.Basis.Version >= ready)
                {
                    continue;
                }

                // Думать на том самом готовом столе; стол уже другой — ждём его DeskReady
                var thinking = await _seat.TryThinkAsync(ready);
                if (thinking is null)
                {
                    continue;
                }

                _current = thinking;
                _runs.RemoveAll(run => run.IsCompleted);
                _runs.Add(Task.Run(() => RunAsync(thinking)));
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
            // Исполнителя сняли со стола
        }
        catch (ObjectDisposedException)
        {
            // Стол закрыли раньше, чем сняли исполнителя
        }
    }

    private long ReadyVersion(DeskEvent<TRole> deskEvent)
    {
        return deskEvent switch
        {
            DeskReady<TRole> ready => ready.DeskVersion,

            SeatTaken<TRole> taken
                when taken.Seat == _seat.Name && taken.Desk.Version > 0 && taken.Desk.IsReady
                => taken.Desk.Version,

            _ => 0,
        };
    }

    private async Task RunAsync(Thinking<TRole, TDecision> thinking)
    {
        var abandoned = false;
        Exception? failure = null;

        // Связанный источник отпустить до конца размышления: стол освободит токен Superseded
        using (var stop = CancellationTokenSource.CreateLinkedTokenSource(thinking.Superseded, _stop.Token))
        {
            try
            {
                var decisions = _executor.DecideAsync(thinking.Basis, thinking.Id, stop.Token);

                await foreach (var decision in decisions.WithCancellation(stop.Token))
                {
                    // Опоздавшее решение после смены стола стол сам не опубликует
                    thinking.Decide(decision);
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                abandoned = true;
            }
            catch (Exception error)
            {
                // Ошибка исполнителя уходит событием ThinkingFailed
                failure = error;
            }
        }

        if (failure is not null)
        {
            thinking.Fail(failure);
        }
        else if (abandoned)
        {
            thinking.Abandon();
        }
        else
        {
            await thinking.DisposeAsync();
        }
    }
}
