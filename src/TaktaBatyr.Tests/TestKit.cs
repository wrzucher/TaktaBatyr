using System.Runtime.CompilerServices;

namespace TaktaBatyr.Tests;

// ─────────────────────────────────────────
// Роли и решения консультанта
// ─────────────────────────────────────────

public sealed class Chat : IRole;

public sealed class Books : IRole;

public sealed class Client : IRole;

public sealed class Consultant : IRole<ConsultantStep>;

public abstract record ConsultantStep;

public sealed record Thought(string Summary) : ConsultantStep;

public sealed record Reply(string Text) : ConsultantStep;

public sealed record Escalate(string Code) : ConsultantStep;

public sealed record Conversation(string LastMessage);

public sealed record StageInstruction(string Text);

// ─────────────────────────────────────────
// Исполнители
// ─────────────────────────────────────────

/// <summary>Консультант по сценарию: «подольше» — думает, пока стол не сменится.</summary>
internal sealed class ScriptedConsultant : IExecutor<Consultant, ConsultantStep>
{
    private readonly TaskCompletionSource _slowStarted =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task SlowStarted => _slowStarted.Task;

    public async IAsyncEnumerable<ConsultantStep> DecideAsync(
        Desk<Consultant> desk,
        Guid thinkingId,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var message = desk.Get<Conversation>()?.LastMessage;
        if (message is null)
        {
            yield break;
        }

        if (message.Contains("подольше", StringComparison.Ordinal))
        {
            _slowStarted.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
        }

        if (message.Contains("менеджер", StringComparison.Ordinal))
        {
            yield return new Thought("Клиент просит человека.");
            yield return new Escalate("hot_lead");
            yield break;
        }

        var instruction = desk.Get<StageInstruction>()?.Text ?? "Уточню и вернусь.";
        yield return new Reply(instruction);
    }
}

/// <summary>Консультант, который отвечает только по сигналу.</summary>
internal sealed class GatedConsultant(Task gate) : IExecutor<Consultant, ConsultantStep>
{
    public async IAsyncEnumerable<ConsultantStep> DecideAsync(
        Desk<Consultant> desk,
        Guid thinkingId,
        [EnumeratorCancellation] CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        yield return new Reply("Готово.");
    }
}

/// <summary>Консультант, у которого модель недоступна.</summary>
internal sealed class FailingConsultant : IExecutor<Consultant, ConsultantStep>
{
    public async IAsyncEnumerable<ConsultantStep> DecideAsync(
        Desk<Consultant> desk,
        Guid thinkingId,
        [EnumeratorCancellation] CancellationToken ct)
    {
        await Task.Yield();

        if (desk.Get<Conversation>() is null)
        {
            yield break;
        }

        throw new InvalidOperationException("Модель недоступна.");
    }
}

// ─────────────────────────────────────────
// Журнал событий стола для проверок
// ─────────────────────────────────────────

internal sealed class EventLog<TRole> : IAsyncDisposable
    where TRole : IRole
{
    private readonly IAsyncEnumerator<DeskEvent<TRole>> _events;

    public EventLog(LiveDesk<TRole> desk, CancellationToken ct)
    {
        _events = desk.EventsAsync(ct).GetAsyncEnumerator(ct);
    }

    /// <summary>Читать события, пока не придёт <paramref name="last"/>.</summary>
    public async Task<IReadOnlyList<DeskEvent<TRole>>> UntilAsync(Func<DeskEvent<TRole>, bool> last)
    {
        var batch = new List<DeskEvent<TRole>>();

        while (await _events.MoveNextAsync())
        {
            batch.Add(_events.Current);

            if (last(_events.Current))
            {
                return batch;
            }
        }

        throw new InvalidOperationException("Desk events ended.");
    }

    /// <summary>Дождаться конца хода и прочитать события до него.</summary>
    public async Task<IReadOnlyList<DeskEvent<TRole>>> UntilQuietAsync(
        LiveDesk<TRole> desk,
        CancellationToken ct)
    {
        await desk.QuietAsync(ct);
        var version = desk.Current.Version;

        return await UntilAsync(e => e is DeskQuiet<TRole> quiet && quiet.DeskVersion == version);
    }

    public ValueTask DisposeAsync()
    {
        return _events.DisposeAsync();
    }
}

internal sealed class TypeCollector : ICardVisitor
{
    public List<Type> Types { get; } = [];

    public void Visit<T>(Card<T> card)
        where T : class
    {
        Types.Add(typeof(T));
    }
}
