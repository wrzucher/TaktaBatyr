using Xunit;

namespace TaktaBatyr.Tests;

public sealed class LiveDeskTests
{
    [Fact]
    public async Task Attach_ThinksOnlyOnReadyDesk()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var desk = new LiveDesk<Consultant>();
        await using var log = new EventLog<Consultant>(desk, ct);
        await using var ai = desk.Attach(new ScriptedConsultant(), "ai");
        await using var chat = desk.Connect<Chat, Conversation>();
        await using var books = desk.Connect<Books, StageInstruction>();

        // Книги обновляются — консультант не думает, хотя клиент уже спросил
        books.MarkUpdating();
        chat.Set(new Conversation("Сколько стоит авто?"));
        books.Set(new StageInstruction("Назови вилку цен."));

        var events = await log.UntilQuietAsync(desk, ct);

        // Пустые карточки после Connect не будят ИИ: одно размышление, на готовом столе
        var started = Assert.Single(events.OfType<ThinkingStarted<Consultant>>());
        Assert.True(started.Basis.IsReady);

        var decision = Assert.Single(Decisions(events));
        Assert.Equal("Назови вилку цен.", Assert.IsType<Reply>(decision.Value).Text);
        Assert.Equal("ai", decision.Seat);

        var types = new TypeCollector();
        foreach (var card in desk.Current.Cards)
        {
            card.Accept(types);
        }

        Assert.Equal([typeof(Conversation), typeof(StageInstruction)], types.Types);
    }

    [Fact]
    public async Task Attach_DeskChangeSupersedesThinking_AndRoleDecidesAgain()
    {
        var ct = TestContext.Current.CancellationToken;
        var consultant = new ScriptedConsultant();
        await using var desk = new LiveDesk<Consultant>();
        await using var log = new EventLog<Consultant>(desk, ct);
        await using var ai = desk.Attach(consultant, "ai");
        await using var chat = desk.Connect<Chat, Conversation>();

        chat.Set(new Conversation("Подумай подольше"));
        await consultant.SlowStarted.WaitAsync(ct);

        chat.Set(new Conversation("Позовите живого менеджера!"));
        var events = await log.UntilQuietAsync(desk, ct);

        var slow = events.OfType<ThinkingStarted<Consultant>>().First().Thinking;
        Assert.Contains(events, e => e is ThinkingSuperseded<Consultant> s && s.Thinking == slow);
        Assert.Contains(events, e => e is ThinkingAbandoned<Consultant> a && a.Thinking == slow);

        var decisions = Decisions(events);
        Assert.Equal(2, decisions.Length);
        Assert.Equal(2, events.OfType<ThinkingCompleted<Consultant>>().Single().Emitted);
        Assert.IsType<Thought>(decisions[0].Value);
        Assert.Equal("hot_lead", Assert.IsType<Escalate>(decisions[1].Value).Code);
        Assert.All(
            decisions,
            decision => Assert.Equal(
                "Позовите живого менеджера!",
                decision.Basis.Get<Conversation>()?.LastMessage));
    }

    [Fact]
    public async Task Connect_CardHasOneAuthor()
    {
        await using var desk = new LiveDesk<Consultant>();
        await using var chat = desk.Connect<Chat, Conversation>();

        Assert.Throws<InvalidOperationException>(() => desk.Connect<Books, Conversation>());
    }

    [Fact]
    public async Task CardHandleDispose_RemovesCard_AndFreesAuthorship()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var desk = new LiveDesk<Consultant>();
        await using var log = new EventLog<Consultant>(desk, ct);

        var chat = desk.Connect<Chat, Conversation>();
        chat.Set(new Conversation("Привет"));
        await chat.DisposeAsync();

        Assert.Throws<ObjectDisposedException>(() => chat.Set(new Conversation("Ещё")));

        await using var other = desk.Connect<Books, Conversation>();
        var events = await log.UntilAsync(
            e => e is CardChanged<Consultant> changed && changed.Card.Author == typeof(Books));

        Assert.Contains(
            events,
            e => e is CardRemoved<Consultant> removed && removed.Author == typeof(Chat));

        var card = desk.Current.FindCard<Conversation>();
        Assert.NotNull(card);
        Assert.Equal(typeof(Books), card.Author);
        Assert.Null(card.Value);
    }

    [Fact]
    public async Task Connect_DeskWaitsUntilEveryAuthorSpeaks()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var desk = new LiveDesk<Consultant>();
        await using var log = new EventLog<Consultant>(desk, ct);
        await using var ai = desk.Attach(new ScriptedConsultant(), "ai");
        await using var chat = desk.Connect<Chat, Conversation>();
        await using var books = desk.Connect<Books, StageInstruction>();

        // Клиент сказал, книги ещё нет — стол не готов
        chat.Set(new Conversation("Сколько стоит авто?"));
        var said = await log.UntilAsync(
            e => e is CardChanged<Consultant> { Card: Card<Conversation> { Value: not null } });

        var changed = Assert.IsType<CardChanged<Consultant>>(said[^1]);
        Assert.False(changed.Desk.IsReady);
        Assert.Equal(CardState.Updating, changed.Desk.FindCard<StageInstruction>()?.State);

        // Книгам нечего сказать — говорят явно: пусто
        books.Set(null);
        var events = await log.UntilQuietAsync(desk, ct);

        var started = Assert.Single(events.OfType<ThinkingStarted<Consultant>>());
        Assert.Null(started.Basis.Get<StageInstruction>());
        Assert.DoesNotContain(said, e => e is ThinkingStarted<Consultant>);
    }

    [Fact]
    public async Task ReactiveSeat_LateDecisionAfterDeskChange_IsNotPublished()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var desk = new LiveDesk<Consultant>();
        await using var log = new EventLog<Consultant>(desk, ct);
        await using var seat = desk.Sit<Consultant, ConsultantStep>("ai", SeatMode.Reactive);
        await using var chat = desk.Connect<Chat, Conversation>();

        chat.Set(new Conversation("Сколько стоит авто?"));
        var thinking = await seat.ThinkAsync();

        // Клиент передумал раньше, чем исполнитель отправил ответ
        chat.Set(new Conversation("Позовите менеджера!"));
        await log.UntilAsync(e => e is ThinkingSuperseded<Consultant>);

        thinking.Decide(new Reply("От 10 млн."));
        await thinking.DisposeAsync();

        var events = await log.UntilAsync(e => e is ThinkingCompleted<Consultant>);

        Assert.DoesNotContain(events, e => e is Decided<Consultant, ConsultantStep>);
        Assert.Equal(0, events.OfType<ThinkingCompleted<Consultant>>().Single().Emitted);
    }

    [Fact]
    public async Task FreeSeat_MayFinishThoughtAfterDeskChange()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var desk = new LiveDesk<Consultant>();
        await using var log = new EventLog<Consultant>(desk, ct);
        await using var human = desk.Sit<Consultant, ConsultantStep>("operator");
        await using var chat = desk.Connect<Chat, Conversation>();

        chat.Set(new Conversation("Сколько стоит авто?"));
        var thinking = await human.ThinkAsync();

        chat.Set(new Conversation("И какой цвет?"));
        await log.UntilAsync(e => e is ThinkingSuperseded<Consultant>);

        // Человек дописывает мысль: решение уходит со своим снимком стола
        var decision = thinking.Decide(new Reply("От 10 млн."));
        await thinking.DisposeAsync();

        var events = await log.UntilAsync(e => e is ThinkingCompleted<Consultant>);

        Assert.Contains(
            events,
            e => e is Decided<Consultant, ConsultantStep> decided && decided.Decision.Id == decision.Id);
        Assert.Equal("Сколько стоит авто?", decision.Basis.Get<Conversation>()?.LastMessage);
    }

    [Fact]
    public async Task FreeSeat_DecidesWhenItWants_TurnDoesNotWaitForIt()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var desk = new LiveDesk<Consultant>();
        await using var log = new EventLog<Consultant>(desk, ct);
        await using var chat = desk.Connect<Chat, Conversation>();
        await using var human = desk.Sit<Consultant, ConsultantStep>("operator");

        // Ход кончился, хотя оператор ещё не ответил
        chat.Set(new Conversation("Привет!"));
        await desk.QuietAsync(ct);

        Decision<Consultant, ConsultantStep> decision;
        await using (var thinking = await human.ThinkAsync())
        {
            decision = thinking.Decide(new Reply("Добрый день! Чем помочь?"));
        }

        var events = await log.UntilAsync(e => e is ThinkingCompleted<Consultant>);

        Assert.Equal("operator", decision.Seat);
        Assert.Equal("Привет!", decision.Basis.Get<Conversation>()?.LastMessage);
        Assert.Contains(
            events,
            e => e is Decided<Consultant, ConsultantStep> decided && decided.Decision.Id == decision.Id);
    }

    [Fact]
    public async Task Wiring_OperatorDecisionBecomesCardOnClientDesk_AiIsHint()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var consultantDesk = new LiveDesk<Consultant>();
        await using var clientDesk = new LiveDesk<Client>();
        await using var consultantLog = new EventLog<Consultant>(consultantDesk, ct);
        await using var clientLog = new EventLog<Client>(clientDesk, ct);

        await using var ai = consultantDesk.Attach(new ScriptedConsultant(), "ai");
        await using var human = consultantDesk.Sit<Consultant, ConsultantStep>("operator");
        await using var chat = consultantDesk.Connect<Chat, Conversation>();
        await using var reply = clientDesk.Connect<Consultant, Reply>();

        using var stopWiring = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var wiring = ForwardOperatorRepliesAsync(consultantDesk, reply, stopWiring.Token);

        chat.Set(new Conversation("Сколько стоит авто?"));
        var turn = await consultantLog.UntilQuietAsync(consultantDesk, ct);

        var hint = Assert.Single(Decisions(turn));
        Assert.Equal("ai", hint.Seat);

        await using (var thinking = await human.ThinkAsync())
        {
            thinking.Decide(new Reply("От 10 млн. Какой город?"));
        }

        await clientLog.UntilAsync(
            e => e is CardChanged<Client> { Card: Card<Reply> { Value: not null } });
        Assert.Equal("От 10 млн. Какой город?", clientDesk.Current.Get<Reply>()?.Text);

        await stopWiring.CancelAsync();
        await wiring;
    }

    [Fact]
    public async Task QuietAsync_WaitsUntilReactiveSeatAnswers()
    {
        var ct = TestContext.Current.CancellationToken;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var desk = new LiveDesk<Consultant>();
        await using var ai = desk.Attach(new GatedConsultant(gate.Task), "ai");
        await using var chat = desk.Connect<Chat, Conversation>();
        chat.Set(new Conversation("Привет!"));

        var quiet = desk.QuietAsync(ct);
        await Task.Delay(100, ct);
        Assert.False(quiet.IsCompleted);

        gate.TrySetResult();
        await quiet;
    }

    [Fact]
    public async Task ExecutorFailure_IsPublished_AndTurnEnds()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var desk = new LiveDesk<Consultant>();
        await using var log = new EventLog<Consultant>(desk, ct);
        await using var ai = desk.Attach(new FailingConsultant(), "ai");
        await using var chat = desk.Connect<Chat, Conversation>();

        chat.Set(new Conversation("Привет!"));
        var events = await log.UntilQuietAsync(desk, ct);

        var failed = Assert.Single(events.OfType<ThinkingFailed<Consultant>>());
        Assert.IsType<InvalidOperationException>(failed.Error);
    }

    [Fact]
    public async Task Seat_NameIsUnique()
    {
        await using var desk = new LiveDesk<Consultant>();
        await using var first = desk.Sit<Consultant, ConsultantStep>("operator");

        Assert.Throws<InvalidOperationException>(() => desk.Sit<Consultant, ConsultantStep>("operator"));
    }

    private static Decision<Consultant, ConsultantStep>[] Decisions(
        IEnumerable<DeskEvent<Consultant>> events)
    {
        return events
            .OfType<Decided<Consultant, ConsultantStep>>()
            .Select(decided => decided.Decision)
            .ToArray();
    }

    private static async Task ForwardOperatorRepliesAsync(
        LiveDesk<Consultant> desk,
        CardHandle<Reply> reply,
        CancellationToken ct)
    {
        try
        {
            // Клиенту уходит только ответ оператора; решение ИИ — подсказка
            await foreach (var deskEvent in desk.EventsAsync(ct))
            {
                if (deskEvent is Decided<Consultant, ConsultantStep> decided
                    && decided.Decision.Seat == "operator"
                    && decided.Decision.Value is Reply answer)
                {
                    reply.Set(answer);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Связку остановили
        }
    }
}
