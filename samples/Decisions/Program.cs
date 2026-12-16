using System.ComponentModel.DataAnnotations;
using FocusBatyr;
using Microsoft.Extensions.DependencyInjection;
using TaktaBatyr;

var services = new ServiceCollection();
services.AddSingleton<IAiExecutor, ExampleExecutor>();
services.AddFocusBatyr(focus => focus
    .FloorsFromAssemblyOf<Turn>()
    .FactsFromAssemblyOf<CompanyTopic>()
    .AiDecisionsFromAssemblyOf<CompanyTopic>(
        maxAttempts: 2,
        onEvent: e => Console.WriteLine($"{e.Role.Name} #{e.Attempt} {e.Status} {e.Reason}"))
    .Project<TopicClassifier, Guide, Text<Guide>>(guide => new(guide.Text), order: -1)
    .Project<TopicClassifier, CompanyTopicBook, Text<CompanyTopicBook>>(book =>
        new(string.Join(", ", book.Topics.Select(t => $"{t.Code} = {t.Title}"))))
    .Project<Reviewer, ReviewBrief, Text<ReviewBrief>>(brief => new(brief.Text)));

await using var provider = services.BuildServiceProvider();
var store = provider.GetRequiredService<ScopeStore>();

var turn = store.Open<Turn>("inquiry");
await turn.SetAsync(new Guide("Выбери тему последнего сообщения клиента."), "editor");
await turn.SetAsync(new CompanyTopicBook([
    new Topic("hours", "Время работы"),
    new Topic("address", "Адрес")
]), "catalog");
await turn.SetAsync(new Conversation("До скольки вы открыты?"), "customer");
await turn.SetAsync(new ModelProfile("economy"), "dispatcher");
var topic = await turn.ResolveRequiredEntryAsync<CompanyTopic>();
Console.WriteLine($"Тема: {topic.Value.Topic}. Входов: {topic.InputIds.Count}. Карточек: {topic.ShownCards!.Count}.");

var revision = store.Open<Revision>("revision");
await revision.SetAsync(new ReviewBrief("Выбери замечание для повторной проверки."), "editor");
await revision.SetAsync(new Remarks(["R1", "R2"]), "review");
var followUp = await revision.ResolveRequiredAsync<FollowUp>();
Console.WriteLine($"Проверить: {followUp.Number}.");

public sealed class Turn : IFloor;

[Uses<Conversation>, Uses<ModelProfile>]
public sealed class TopicClassifier : IView;

[LivesOn<Turn>, ProvidedBy<TopicClassifier>]
public sealed record CompanyTopic([property: OneOf<CompanyTopicBook>] string Topic);

[LivesOn<Turn>]
public sealed record Guide(string Text);

[LivesOn<Turn>]
public sealed record Conversation(string LastMessage);

[LivesOn<Turn>]
public sealed record ModelProfile(string Name);

[LivesOn<Turn>]
public sealed record CompanyTopicBook(IReadOnlyList<Topic> Topics);

public sealed record Topic([property: Key] string Code, string Title);

public sealed class Revision : IFloor;

public sealed class Reviewer : IView;

[LivesOn<Revision>, ProvidedBy<Reviewer>]
public sealed record FollowUp([property: OneOf<Remarks>] string Number);

[LivesOn<Revision>]
public sealed record Remarks(IReadOnlyList<string> Numbers);

[LivesOn<Revision>]
public sealed record ReviewBrief(string Text);

// Local fixtures stand in for the two applications' model clients.
internal sealed class ExampleExecutor : IAiExecutor
{
    public Task<TDecision> DecideAsync<TDecision>(
        AiTask<TDecision> task,
        CancellationToken cancellationToken) where TDecision : class
    {
        foreach (var card in task.Cards)
            Console.WriteLine(card.Value);

        Console.WriteLine(task.Schema);
        if (task.Input<Conversation>() is { } chat)
        {
            Console.WriteLine($"{task.Input<ModelProfile>()?.Name}: {chat.LastMessage}");
            return Task.FromResult(task.ReadAnswer("""{"Topic":"hours"}"""));
        }

        var reply = task.Attempt == 1 ? """{"Number":"R99"}""" : """{"Number":"R2"}""";
        return Task.FromResult(task.ReadAnswer(reply));
    }
}
