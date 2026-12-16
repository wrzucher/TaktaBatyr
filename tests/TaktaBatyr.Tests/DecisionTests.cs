using System.Text.Json.Serialization;
using FocusBatyr;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace TaktaBatyr.Tests;

public sealed class DecisionTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_role_gets_only_its_cards_and_declared_inputs()
    {
        var client = new Script();
        await using var services = Build(client);
        var turn = services.GetRequiredService<ScopeStore>().Open<Turn>("customer");
        var chat = new Conversation("When do you close?");
        var profile = new Profile("quick");
        var chatId = await turn.SetAsync(chat, "customer", Ct);
        var profileId = await turn.SetAsync(profile, "dispatcher", Ct);
        var guideId = await turn.SetAsync(new Guide("Select a topic"), "editor", Ct);
        var catalogId = await turn.SetAsync(new Topics(["hours", "prices"]), "catalog", Ct);
        await turn.SetAsync(new PrivateNote("hidden"), "manager", Ct);

        var entry = await turn.ResolveRequiredEntryAsync<Selection>(Ct);
        var task = Assert.Single(client.Calls);
        Assert.Same(chat, task.Input<Conversation>());
        Assert.Same(profile, task.Input<Profile>());
        Assert.Null(task.Input<PrivateNote>());
        Assert.Null(task.Input<Topics>());
        Assert.Equal("Select a topic", Assert.Single(task.Cards).Value);
        Assert.Equal(guideId, Assert.Single(entry.ShownCards!).Source);
        Assert.Equivalent(new[] { guideId, chatId, profileId, catalogId }, entry.InputIds, strict: true);
        Assert.Equal("hours", entry.Value.Topic);

        var again = await turn.ResolveRequiredEntryAsync<Selection>(Ct);
        Assert.Equal(entry.Id, again.Id);
        Assert.Single(client.Calls);
    }

    [Fact]
    public async Task Reconsideration_uses_new_cards_and_profile_but_keeps_the_first_desk()
    {
        var client = new Script();
        await using var services = Build(client);
        var store = services.GetRequiredService<ScopeStore>();
        var turn = store.Open<Turn>("revision");
        await turn.SetAsync(new Topics(["hours", "prices"]), "catalog", Ct);
        await turn.SetAsync(new Guide("First pass"), "editor", Ct);
        await turn.SetAsync(new Profile("quick"), "dispatcher", Ct);
        var first = await turn.ResolveRequiredEntryAsync<Selection>(Ct);

        await turn.SetAsync(new Guide("Check opening hours"), "editor", Ct);
        await turn.SetAsync(new Profile("careful"), "dispatcher", Ct);
        await turn.StaleAsync<Selection>("supervisor", Ct);
        var second = await turn.ResolveRequiredEntryAsync<Selection>(Ct);

        Assert.NotEqual(first.Id, second.Id);
        Assert.NotEqual(client.Calls[0].CallId, client.Calls[1].CallId);
        Assert.Equal("quick", client.Calls[0].Input<Profile>()?.Name);
        Assert.Equal("careful", client.Calls[1].Input<Profile>()?.Name);
        Assert.Equal("Check opening hours", Assert.Single(second.ShownCards!).Text);
        var original = await store.GetEntryAsync<Selection>(first.Id, Ct);
        Assert.Equal("First pass", Assert.Single(original.ShownCards!).Text);
        Assert.Equal(2, client.Calls.Count);
    }

    [Fact]
    public async Task A_changed_catalog_cannot_validate_a_choice_the_model_never_had()
    {
        var keys = new List<string> { "hours", "prices" };
        var client = new Script
        {
            Reply = task =>
            {
                keys.Add("secret");
                return """{"topic":"secret","Backup":"hours"}""";
            }
        };
        await using var services = Build(client);
        var turn = services.GetRequiredService<ScopeStore>().Open<Turn>("snapshot");
        await turn.SetAsync(new Topics(keys), "catalog", Ct);

        var error = await Assert.ThrowsAsync<FocusException>(() => turn.ResolveRequiredAsync<Selection>(Ct));
        Assert.IsType<InvalidAnswerException>(error.InnerException);
        var task = Assert.Single(client.Calls);
        Assert.Equal("object", task.Schema.GetProperty("type").GetString());
        Assert.Same(task.AllowedValues["topic"], task.AllowedValues["Backup"]);
        var choices = task.Schema.GetProperty("properties").GetProperty("topic").GetProperty("enum");
        Assert.Equal(["hours", "prices"], choices.EnumerateArray().Select(x => x.GetString()));
        Assert.Null(await turn.ReadAsync<Selection>(Ct));
    }

    [Theory]
    [InlineData("""{"topic":"hours","Backup":"unknown"}""")]
    [InlineData("""{"topic":"hours"}""")]
    [InlineData("""{"topic":"hours","Backup":"hours","Other":1}""")]
    [InlineData("unstructured answer")]
    public async Task Only_an_accepted_answer_becomes_a_fact(string first)
    {
        var client = new Script { Reply = task => task.Attempt == 1 ? first : Valid };
        await using var services = Build(client, maxAttempts: 2);
        var turn = services.GetRequiredService<ScopeStore>().Open<Turn>("retry");
        var guide = await turn.SetAsync(new Guide("Choose"), "editor", Ct);
        var topics = await turn.SetAsync(new Topics(["hours", "prices"]), "catalog", Ct);

        var entry = await turn.ResolveRequiredEntryAsync<Selection>(Ct);
        Assert.Equal("prices", entry.Value.Backup);
        Assert.Equal([guide, guide], entry.ShownCards!.Select(c => c.Source));
        Assert.Equivalent(new[] { guide, topics }, entry.InputIds, strict: true);
        Assert.Equal([1, 2], client.Calls.Select(c => c.Attempt));
        Assert.Equal(
            [AttemptStatus.Started, AttemptStatus.Rejected, AttemptStatus.Started, AttemptStatus.Accepted],
            client.Events.Select(e => e.Status));
        Assert.All(client.Events, e => Assert.Equal(client.Calls[0].CallId, e.CallId));
        Assert.All(client.Calls, task => Assert.Null(task.Input<Conversation>()));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("hours,hours")]
    public async Task An_unusable_catalog_stops_before_the_model(string? source)
    {
        var client = new Script();
        await using var services = Build(client, maxAttempts: 3);
        var turn = services.GetRequiredService<ScopeStore>().Open<Turn>("configuration");
        if (source is not null)
            await turn.SetAsync(new Topics(source.Length == 0 ? [] : source.Split(',')), "catalog", Ct);

        var error = await Assert.ThrowsAsync<FocusException>(
            () => turn.ResolveRequiredAsync<Selection>(Ct));
        var cause = Assert.IsType<InvalidOperationException>(error.InnerException);
        Assert.Contains(nameof(Topics), cause.Message);
        Assert.Empty(client.Calls);
        Assert.Equal(AttemptStatus.Failed, client.Events.Last().Status);
    }

    [Fact]
    public async Task Transport_errors_are_not_answer_rejections()
    {
        var client = new Script { Reply = _ => throw new IOException("offline") };
        await using var services = Build(client, maxAttempts: 3);
        var turn = services.GetRequiredService<ScopeStore>().Open<Turn>("transport");
        await turn.SetAsync(new Topics(["hours"]), "catalog", Ct);

        var error = await Assert.ThrowsAsync<FocusException>(() => turn.ResolveRequiredAsync<Selection>(Ct));
        Assert.IsType<IOException>(error.InnerException);
        Assert.Single(client.Calls);
        Assert.Equal(AttemptStatus.Failed, client.Events.Last().Status);
    }

    [Fact]
    public async Task Cancellation_after_dispatch_never_commits_a_result()
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var client = new Script
        {
            Reply = _ =>
            {
                stop.Cancel();
                return Valid;
            }
        };
        await using var services = Build(client, maxAttempts: 2);
        var turn = services.GetRequiredService<ScopeStore>().Open<Turn>("cancel");
        await turn.SetAsync(new Topics(["hours", "prices"]), "catalog", Ct);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => turn.ResolveRequiredAsync<Selection>(stop.Token));
        Assert.Single(client.Calls);
        Assert.Equal(AttemptStatus.Cancelled, client.Events.Last().Status);
        Assert.Null(await turn.ReadAsync<Selection>(Ct));
    }

    private static ServiceProvider Build(Script client, int maxAttempts = 1)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IAiExecutor>(client);
        services.AddFocusBatyr(focus => focus
            .FloorsFromAssemblyOf<Turn>()
            .FactsFromAssemblyOf<Selection>()
            .AiDecisionsFromAssemblyOf<Selection>(maxAttempts, client.Events.Add)
            .Project<Classifier, Guide, Text<Guide>>(guide => new(guide.Value)));
        return services.BuildServiceProvider();
    }

    private const string Valid = """{"topic":"hours","Backup":"prices"}""";

    private sealed class Script : IAiExecutor
    {
        internal List<AiTask<Selection>> Calls { get; } = [];

        internal List<AiEvent> Events { get; } = [];

        internal Func<AiTask<Selection>, string> Reply { get; init; } = _ => Valid;

        public Task<TDecision> DecideAsync<TDecision>(
            AiTask<TDecision> task,
            CancellationToken cancellationToken) where TDecision : class
        {
            var question = Assert.IsType<AiTask<Selection>>(task);
            Calls.Add(question);
            return Task.FromResult(task.ReadAnswer(Reply(question)));
        }
    }
}

internal sealed class Turn : IFloor;

[Uses<Conversation>, Uses<Profile>]
internal sealed class Classifier : IView;

[LivesOn<Turn>]
internal sealed record Guide(string Value);

[LivesOn<Turn>]
internal sealed record Topics(IReadOnlyList<string> Keys);

[LivesOn<Turn>]
internal sealed record Conversation(string Question);

[LivesOn<Turn>]
internal sealed record PrivateNote(string Text);

[LivesOn<Turn>]
internal sealed record Profile(string Name);

[LivesOn<Turn>, ProvidedBy<Classifier>]
internal sealed record Selection(
    [property: OneOf<Topics>, JsonPropertyName("topic")] string Topic,
    [property: OneOf<Topics>] string Backup);
