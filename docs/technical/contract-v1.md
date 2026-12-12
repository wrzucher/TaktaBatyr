# Контракт TaktaBatyr, версия 1

Черновик поверхности API, зафиксирован владельцем 2026-12-13 как точка отсчёта. Кода ещё нет.

Пометки: без пометки — решение владельца; **[П]** — предложение агента, владелец не утверждал.

## Решения владельца в этой версии

- Имена в коде английские: `Desk`, `Card`, `Role`, `Decision` (в README — Такта, Жазба, Маман, Шешім).
- В ядре нет `object`, локов и семафоров.
- Решает роль, а не стол.
- Типизированное содержимое карточки — `DataContent<T>`.
- Тонкое ядро утолщается хабом.
- Сколько раз возражать — дело проверяющего. Апрув — механизм: автоапрув или апрув ролью.
- Конец хода должен быть виден в коде.
- Для экспериментов допустим вариант, где консультант сам решает, ответить или эскалировать.

## Ядро **[П]**

```csharp
namespace TaktaBatyr;

/// Кто: роль, человек, код. Ядру всё равно.
public readonly record struct RoleId(string Value);


/// Содержимое карточки. Закрытый набор видов, без object.
public abstract record CardContent;

public sealed record TextContent(string Text) : CardContent;

/// Звук, картинка, видео.
public sealed record MediaContent(ReadOnlyMemory<byte> Data, string MediaType) : CardContent;

/// Типизированное значение: разговор, данные для ролей-кода.
public sealed record DataContent<T>(T Value) : CardContent;


public enum CardState
{
    Fresh,
    Updating,
    Stale,
}


/// Одна версия карточки. Неизменяемая.
/// Пустой Content — карточка подключена, но показать нечего.
public sealed record Card(
    string Key,
    RoleId Author,
    int Version,
    CardState State,
    IReadOnlyList<CardContent> Content,
    string? StaleBecause = null);


/// Стол — то, что видит роль. Неизменяемый, он же снимок.
public sealed record Desk(
    long Version,
    IReadOnlyList<Card> Cards);


/// Решение и стол, на котором оно принято.
public sealed record Decision<T>(
    T Value,
    RoleId By,
    Desk Basis);


/// Роль: на вход стол, на выход 0..N решений.
/// Между вызовами ничего не помнит.
public interface IRole<T>
{
    RoleId Id { get; }

    IAsyncEnumerable<Decision<T>> DecideAsync(Desk desk, CancellationToken ct);
}
```

Разные решения одной роли — варианты одного типа: абстрактная запись и её наследники. Роль выдала ноль
решений — промолчала.

## Хаб **[П]**

```csharp
/// Хаб дела. Изменения каждого стола применяет один читатель Channel — без локов.
public sealed class DeskHub : IAsyncDisposable
{
    /// Посадить роль за живой стол.
    /// Стол изменился и готов — роль решает. Новое изменение отменяет недорешённое.
    public Seat<T> Seat<T>(IRole<T> role);

    /// Подключить карточку внешнего автора (чат, книги) к одному или нескольким столам.
    public CardConnection Connect(string key, RoleId author, params Seat[] on);

    /// Ход кончился: все столы готовы, никто не решает, ничего не ждёт апрува.
    public Task QuietAsync(CancellationToken ct);

    /// История для сохранения: карточки и решения со столами.
    public IAsyncEnumerable<HubEvent> EventsAsync(CancellationToken ct);

    public ValueTask DisposeAsync();
}


/// Место роли за живым столом.
public abstract class Seat
{
    public RoleId Role { get; }

    /// Стол сейчас.
    public Desk Desk { get; }
}


public sealed class Seat<T> : Seat
{
    /// Решения этого вида показывать карточкой на столе другой роли.
    /// Без view карточка — DataContent с самим решением.
    public void Show<TVariant>(Seat on, string key, Func<TVariant, CardContent>? view = null)
        where TVariant : T;

    /// Решения этого вида исполнять в мире — после апрува.
    /// Исполненное не отменяется.
    public void Effect<TVariant>(Func<TVariant, CancellationToken, Task> run, Approval approval)
        where TVariant : T;
}


/// Апрув решения перед исполнением.
public abstract record Approval
{
    /// Без проверки.
    public static Approval Auto { get; }

    /// Проверяет роль: черновик ложится карточкой "draft" на её стол.
    /// Промолчала — одобрено. Замечание — карточка "remark" на столе автора, он решает заново.
    /// Сколько раз возражать — дело проверяющего.
    public static Approval By<TRemark>(Seat<TRemark> reviewer);
}


/// Ручка внешнего автора: менять карточку может только тот, у кого она.
public sealed class CardConnection : IAsyncDisposable
{
    /// Новая версия, свежая. Без содержимого — пусто.
    public ValueTask SetAsync(params CardContent[] content);

    public ValueTask MarkUpdatingAsync();

    public ValueTask MarkStaleAsync(string because);

    /// Отключилась — ушла со всех столов.
    public ValueTask DisposeAsync();
}


public abstract record HubEvent;

public sealed record CardChanged(RoleId Owner, Card Card) : HubEvent;

public sealed record Decided<T>(Decision<T> Decision) : HubEvent;
```

## Пример: консультант

Вариант А — эскалатор отдельной ролью:

```csharp
await using var hub = new DeskHub();

// Роли за столами
var escalator = hub.Seat(escalatorRole);
var stage = hub.Seat(stageRole);
var topic = hub.Seat(topicRole);
var consultant = hub.Seat(consultantRole);
var supervisor = hub.Seat(supervisorRole);

// Разговор — на всех столах
var conversation = hub.Connect("conversation", Chat, escalator, stage, topic, consultant, supervisor);

// Справочники — тем, кому нужны
await hub.Connect("codes", Books, escalator).SetAsync(books.EscalationCodes);
await hub.Connect("stages", Books, stage).SetAsync(books.DealStages);
await hub.Connect("topics", Books, topic).SetAsync(books.CompanyTopics);
await hub.Connect("violations", Books, supervisor).SetAsync(books.ViolationCodes);

// Решения классификаторов — на стол консультанта
stage.Show<DealStage>(on: consultant, key: "instruction", view: books.InstructionFor);
topic.Show<CompanyTopic>(on: consultant, key: "company", view: books.CompanyInfoFor);
escalator.Show<Escalation>(on: consultant, key: "escalated");

// Что уходит в мир
consultant.Effect<Answer>(chat.ReplyAsync, Approval.By(supervisor));
escalator.Effect<Escalation>(managers.CallAsync, Approval.Auto);

// Ход: новая реплика клиента
await conversation.SetAsync(new DataContent<Conversation>(talk));

// Ход кончился
await hub.QuietAsync(ct);
```

Вариант Б — консультант сам решает, ответить или эскалировать:

```csharp
public abstract record Turn;
public sealed record Reply(string Text) : Turn;
public sealed record Escalate(string Code) : Turn;

// consultantRole — IRole<Turn>; эскалатора нет
var consultant = hub.Seat(consultantRole);

consultant.Effect<Reply>(chat.ReplyAsync, Approval.By(supervisor));
consultant.Effect<Escalate>(managers.CallAsync, Approval.Auto);
```

## Открыто

- Владелец: убрать `Approval` и `Effect` в таком виде.
- Что с черновиком на столе проверяющего, если новая реплика отменила решение автора.
- Помощники для тех, кто пишет роли (`desk["key"]`, `Card.Of`), не показаны.
