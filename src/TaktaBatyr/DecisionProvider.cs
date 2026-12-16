using System.Collections.ObjectModel;
using System.Reflection;
using FocusBatyr;
using Microsoft.Extensions.DependencyInjection;

namespace TaktaBatyr;

internal sealed class DecisionProvider<TRole, TDecision>(Plan plan)
    where TRole : IView
    where TDecision : class
{
    private delegate Task<object?> ReadFact(IFacts<TRole> facts, CancellationToken ct);

    private readonly Dictionary<Type, ReadFact> _readers = plan.Sources.ToDictionary(
        source => source,
        source => typeof(DecisionProvider<TRole, TDecision>)
            .GetMethod(nameof(ReadAsync), BindingFlags.Static | BindingFlags.NonPublic)!
            .MakeGenericMethod(source)
            .CreateDelegate<ReadFact>());

    private static async Task<object?> ReadAsync<T>(IFacts<TRole> facts, CancellationToken ct)
        where T : class => await facts.ResolveAsync<T>(ct);

    internal async Task<TDecision?> DecideAsync<TFloor>(
        IServiceProvider services,
        IFacts<TRole> facts,
        Key<TFloor> key,
        CancellationToken ct) where TFloor : IFloor
    {
        var executor = services.GetRequiredService<IAiExecutor>();
        var callId = Guid.NewGuid();
        for (var attempt = 1; ; attempt++)
        {
            void Notify(AttemptStatus status, string? reason = null) =>
                plan.OnEvent?.Invoke(new(callId, attempt, typeof(TRole), typeof(TDecision), status, reason));

            ct.ThrowIfCancellationRequested();
            Notify(AttemptStatus.Started);
            TDecision answer;
            try
            {
                var task = await PrepareAsync(facts, callId, attempt, ct);
                ct.ThrowIfCancellationRequested();
                answer = await executor.DecideAsync(task, ct);
                ct.ThrowIfCancellationRequested();
                Validate(answer, task);
            }
            catch (InvalidAnswerException exception)
            {
                Notify(AttemptStatus.Rejected, exception.Message);
                if (attempt >= plan.MaxAttempts)
                    throw;

                continue;
            }
            catch (OperationCanceledException)
            {
                Notify(AttemptStatus.Cancelled);
                throw;
            }
            catch (Exception exception)
            {
                Notify(AttemptStatus.Failed, exception.Message);
                throw;
            }

            Notify(AttemptStatus.Accepted);
            return answer;
        }
    }

    private async Task<AiTask<TDecision>> PrepareAsync(
        IFacts<TRole> facts,
        Guid callId,
        int attempt,
        CancellationToken ct)
    {
        var inputs = new Dictionary<Type, object>();
        var allowed = new Dictionary<string, IReadOnlyList<string>>();
        foreach (var (type, read) in _readers)
        {
            var source = await read(facts, ct);
            if (source is not null && plan.Inputs.Contains(type))
                inputs.Add(type, source);

            foreach (var group in plan.Choices.Where(c => c.Source == type).GroupBy(c => c.Collection))
            {
                if (source is null)
                    throw new InvalidOperationException(
                        $"Missing [OneOf] source {type.Name} for {typeof(TDecision).Name}.");

                var snapshot = group.First().Snapshot(source);
                foreach (var choice in group)
                    allowed.Add(choice.Field, snapshot);
            }
        }

        return new AiTask<TDecision>(
            callId,
            attempt,
            typeof(TRole),
            await facts.ResolveTextsAsync(ct),
            inputs,
            new ReadOnlyDictionary<string, IReadOnlyList<string>>(allowed));
    }

    private void Validate(TDecision? answer, AiTask<TDecision> task)
    {
        if (answer is null)
            throw new InvalidAnswerException($"Empty {typeof(TDecision).Name} answer.");

        foreach (var choice in plan.Choices)
        {
            var field = choice.Field;
            var values = task.AllowedValues[field];
            if (choice.Property.GetValue(answer) is not string value || !values.Contains(value, StringComparer.Ordinal))
                throw new InvalidAnswerException($"{typeof(TDecision).Name}.{field} is outside the allowed choices.");
        }
    }
}
