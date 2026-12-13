using System.Runtime.CompilerServices;
using Xunit;

namespace TaktaBatyr.Tests;

public sealed class LiveDeskScenarioTests
{
    public sealed class Chat : IRole;

    public sealed class Books : IRole;

    public abstract record ConsultantStep;

    public sealed record Thought(string Summary) : ConsultantStep;

    public sealed record Reply(string Text) : ConsultantStep;

    public sealed record Escalate(string Code) : ConsultantStep;

    public sealed class Consultant : IRole<ConsultantStep>;

    public sealed record Conversation(string LastMessage);

    public sealed record StageInstruction(string Text);

    [Fact]
    public async Task AttachedExecutor_WaitsUntilUpdatingCardsFinish_CancelsOnChange_AndStreamsMultipleVariantDecisions()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var desk = new LiveDesk<Consultant>();
        var observedEvents = new List<DeskEvent<Consultant>>();

        using var collectorCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var collector = Task.Run(
            async () =>
            {
                try
                {
                    await foreach (var item in desk.EventsAsync(collectorCts.Token))
                    {
                        observedEvents.Add(item);
                    }
                }
                catch (OperationCanceledException)
                {
                }
            },
            ct);

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var seat = desk.Attach(new ScriptedConsultant(firstStarted, gate.Task));

        desk.MarkUpdating<Books, StageInstruction>();
        desk.Put<Chat, Conversation>(new Conversation("Здравствуйте, сколько стоит авто?"));
        await desk.QuietAsync(ct);
        Assert.DoesNotContain(observedEvents, e => e is ThinkingStarted<Consultant>);

        desk.Put<Books, StageInstruction>(new StageInstruction("Назови вилку цен и уточни город."));
        await firstStarted.Task.WaitAsync(ct);

        desk.Put<Chat, Conversation>(new Conversation("Позовите живого менеджера!"));
        gate.TrySetResult();

        await desk.QuietAsync(ct);
        collectorCts.Cancel();
        await collector;

        Assert.Contains(observedEvents, e => e is ThinkingCanceled<Consultant>);

        var decided = observedEvents.OfType<Decided<Consultant, ConsultantStep>>().ToArray();
        Assert.Equal(2, decided.Length);
        Assert.IsType<Thought>(decided[0].Decision.Value);
        var escalate = Assert.IsType<Escalate>(decided[1].Decision.Value);
        Assert.Equal("hot_lead", escalate.Code);
        Assert.Equal("Позовите живого менеджера!", decided[1].Decision.Basis.Get<Conversation>()?.LastMessage);

        var visitedTypes = new TypeCollector();
        foreach (var card in desk.Current.Cards)
        {
            card.Accept(visitedTypes);
        }

        Assert.Equal([typeof(StageInstruction), typeof(Conversation)], visitedTypes.Types);
    }

    [Fact]
    public async Task ManualSeat_AllowsHumanOrExternalAgentToDecideWheneverWithoutPullCall()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var desk = new LiveDesk<Consultant>();
        await using var human = desk.AttachManual<Consultant, ConsultantStep>();

        desk.Put<Chat, Conversation>(new Conversation("Привет!"));
        await desk.QuietAsync(ct);

        var decision = human.Decide(new Reply("Добрый день! Чем помочь?"));
        await desk.QuietAsync(ct);

        Assert.Equal("Привет!", decision.Basis.Get<Conversation>()?.LastMessage);
        Assert.Equal("Добрый день! Чем помочь?", Assert.IsType<Reply>(decision.Value).Text);
    }

    private sealed class ScriptedConsultant(TaskCompletionSource firstStarted, Task slowTurnGate)
        : IExecutor<Consultant, ConsultantStep>
    {
        private int _calls;

        public async IAsyncEnumerable<ConsultantStep> DecideAsync(
            Guid sessionId,
            Desk<Consultant> desk,
            [EnumeratorCancellation] CancellationToken ct)
        {
            var call = Interlocked.Increment(ref _calls);
            var text = desk.Get<Conversation>()?.LastMessage ?? string.Empty;

            if (call == 1)
            {
                firstStarted.TrySetResult();
                await slowTurnGate.WaitAsync(ct);
            }

            if (text.Contains("менеджера", StringComparison.OrdinalIgnoreCase))
            {
                yield return new Thought("Клиент просит человека — передаю менеджеру.");
                yield return new Escalate("hot_lead");
                yield break;
            }

            yield return new Reply("Сейчас подскажу по ценам.");
        }
    }

    private sealed class TypeCollector : ICardVisitor
    {
        public List<Type> Types { get; } = [];

        public void Visit<T>(Card<T> card)
            where T : class => Types.Add(typeof(T));
    }
}
