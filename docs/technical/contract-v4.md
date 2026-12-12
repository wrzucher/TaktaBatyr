# Контракт TaktaBatyr, версия 4

Черновик поверхности API, 2026-12-13. Кода ещё нет. Что изменилось после [версии 3](contract-v3.md):

- проверка ушла из параметров `Show`: страж стола `GuardedBy` и проверка связи `ReviewedBy`;
- правило «подключился — участвуешь»: стол не готов, пока связанные авторы не решили;
- связи `Show` — без кругов.

Пометки: без пометки — решение владельца; **[П]** — предложение агента, владелец не утверждал.

## Решения владельца

Из версий 1–3:

- Имена в коде английские: `Desk`, `Card`, `Role`, `Decision` (в README — Такта, Жазба, Маман, Шешім).
- В ядре нет `object`, локов и семафоров.
- Решает роль, а не стол.
- Типизированное содержимое карточки — `DataContent<T>`.
- Тонкое ядро утолщается хабом.
- Сколько раз возражать — дело проверяющего. Апрув — механизм: автоапрув или апрув ролью.
- Конец хода должен быть виден в коде.
- Для экспериментов допустим вариант, где консультант сам решает, ответить или эскалировать.
- Необратимость — забота доставщика.
- Черновик, отменённый новой репликой, со стола проверяющего снимается. Решения надо уметь отзывать.
- Один вид решения — одна карточка, последнее побеждает.
- Тип решений проверяющего наследует `Review` из ядра — на этом этапе нормально.
- Апрув только явный: `Approve`. Молчание проверяющего держит решение.
- `Func view` убран. После показа новой сигнатуры `Show` владелец сказал, что смущает только `reviewedBy`.

Новые:

- Проверка — `GuardedBy` у стола и `ReviewedBy` у связи.
- Подключился — участвуешь в процессе: пока связанный автор решает, роль за столом не спрашивают.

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

/// Типизированное значение: решение другой роли, разговор, данные для ролей-кода.
/// Как показать его роли — забота её исполнителя.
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
    RoleId? ApprovedBy = null,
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


/// Решение проверяющего. Продукт добавляет свои варианты наследованием.
public abstract record Review;

/// Одобрено. Только оно пропускает решение дальше.
public sealed record Approve : Review;

public sealed record Remark(IReadOnlyList<CardContent> Content) : Review;
```

Разные решения одной роли — варианты одного типа: абстрактная запись и её наследники. Роль выдала ноль
решений — промолчала.

## Хаб **[П]**

```csharp
/// Хаб дела. Изменения каждого стола применяет один читатель Channel — без локов.
///
/// Правила:
/// 1. Стол изменился и готов — его роль решает. Новое изменение отменяет недорешённое.
/// 2. Карточка из решения живёт вместе с решением:
///    стол автора изменился — карточка Updating; новое решение — заменена; промолчал — пустая.
/// 3. Подключился — участвуешь. Связь Show сразу кладёт на стол получателя пустую карточку.
///    Пока автор решает, она Updating, и стол не готов: роль за ним не спрашивают.
/// 4. Связи Show — без кругов: круг хаб отвергает при связывании.
///    Замечание проверяющего — не связь: стол автора проверяющего не ждёт.
public sealed class DeskHub : IAsyncDisposable
{
    /// Посадить роль за живой стол.
    public Seat<T> Seat<T>(IRole<T> role);

    /// Внешний участник: клиент, менеджер. Его стол смотрит доставщик.
    public Seat Seat(RoleId participant);

    /// Подключить карточку внешнего автора (чат, книги) к одному или нескольким столам.
    public CardConnection Connect(string key, RoleId author, params Seat[] on);

    /// Ход кончился: все столы готовы, никто не решает.
    public Task QuietAsync(CancellationToken ct);

    /// История для сохранения: карточки и решения со столами.
    public IAsyncEnumerable<HubEvent> EventsAsync(CancellationToken ct);

    public ValueTask DisposeAsync();
}


/// Место за живым столом.
public abstract class Seat
{
    public RoleId Role { get; }

    /// Стол сейчас.
    public Desk Desk { get; }

    /// Каждый новый стол. Для доставщиков и экранов.
    public IAsyncEnumerable<Desk> ChangesAsync(CancellationToken ct);

    /// Страж стола: всё, что ложится на этот стол через Show, сначала идёт проверяющему.
    /// На месте — только после Approve. Замечание — карточка на столе автора, он решает заново.
    public void GuardedBy(Seat<Review> reviewer);
}


public sealed class Seat<T> : Seat
{
    /// Решения этого вида показывать карточкой на другом столе.
    public Link Show<TVariant>(Seat on, string key)
        where TVariant : T;
}


/// Связь «решения роли — карточка на столе».
public sealed class Link
{
    /// Проверка этой связи. Если у стола есть страж, проверяют оба: сначала проверяющий связи, потом страж.
    public Link ReviewedBy(Seat<Review> reviewer);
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

```csharp
// Супервизор может сдаться — свой вариант решения
public sealed record GiveUp(string Code) : Review;


await using var hub = new DeskHub();

// Роли за столами
var escalator = hub.Seat(escalatorRole);
var stage = hub.Seat(stageRole);
var topic = hub.Seat(topicRole);
var consultant = hub.Seat(consultantRole);
var supervisor = hub.Seat(supervisorRole);

// Знатоки книг — роли-код
var instructions = hub.Seat(instructionKeeper);
var companyInfo = hub.Seat(companyInfoKeeper);

// Внешние участники
var client = hub.Seat(Client);
var manager = hub.Seat(Manager);

// Что ложится на стол клиента — сначала супервизору
client.GuardedBy(supervisor);

// Разговор — на всех столах ролей, которым он нужен
var conversation = hub.Connect("conversation", Chat, escalator, stage, topic, consultant, supervisor);

// Справочники — тем, кому нужны
await hub.Connect("codes", Books, escalator).SetAsync(books.EscalationCodes);
await hub.Connect("stages", Books, stage).SetAsync(books.DealStages);
await hub.Connect("topics", Books, topic).SetAsync(books.CompanyTopics);
await hub.Connect("violations", Books, supervisor).SetAsync(books.ViolationCodes);

// Этап и тема — знатокам книг
stage.Show<DealStage>(on: instructions, key: "stage");
topic.Show<CompanyTopic>(on: companyInfo, key: "topic");

// Инструкция и сведения о фирме — на стол консультанта
instructions.Show<Instruction>(on: consultant, key: "instruction");
companyInfo.Show<CompanyInfo>(on: consultant, key: "company");

// Эскалация — менеджеру; консультант видит, что передано, и ждёт эскалатора
escalator.Show<Escalation>(on: manager, key: "escalation");
escalator.Show<Escalation>(on: consultant, key: "escalated");

// Ответ — клиенту; страж стола клиента проверит
consultant.Show<Answer>(on: client, key: "reply");

// Супервизор сдался — менеджеру
supervisor.Show<GiveUp>(on: manager, key: "escalation");

// Доставка — фоновые службы приложения, не TaktaBatyr:
// чат читает client.ChangesAsync и шлёт клиенту, экран менеджера читает manager.ChangesAsync.

// Ход: новая реплика клиента
await conversation.SetAsync(new DataContent<Conversation>(talk));

// Ход кончился
await hub.QuietAsync(ct);
```

Проверка одной связи вместо стража стола:

```csharp
consultant.Show<Answer>(on: client, key: "reply").ReviewedBy(supervisor);
```

Вариант, где консультант сам решает, ответить или эскалировать:

```csharp
// consultantRole — IRole<Turn>, Turn = Reply | Escalate; эскалатора нет
consultant.Show<Reply>(on: client, key: "reply");
consultant.Show<Escalate>(on: manager, key: "escalation");
```

## Ход по шагам

1. Реплика клиента: разговор изменился на столах эскалатора, этапа, темы, консультанта, супервизора.
2. Эскалатор, этап и тема решают. Их карточки на чужих столах — `Updating` (правила 2 и 3).
3. Стол консультанта не готов, пока не решили эскалатор и оба знатока. Консультанта никто не спрашивает.
4. Стол супервизора меняется от разговора, но решать ему нечего: черновика нет.
5. Все решили — стол консультанта готов, консультант отвечает. Черновик — на стол супервизора.
6. `Approve` — ответ на столе клиента, чат отправляет. `Remark` — карточка у консультанта, он решает заново.
7. Никто не решает — `QuietAsync` вернулся, ход кончился.

## Открыто

- Шаг 4: что делает проверяющий, у которого изменился стол, а черновика нет. Пока **[П]**: стол без черновика
  проверяющему не готов.
- Отзыв со стола клиента: для чата новая версия карточки — новое сообщение, снятие и `Updating` чат пропускает
  **[П]**; правка и удаление в Telegram — политика доставщика.
- Помощники для тех, кто пишет роли (`desk["key"]`, `Card.Of`), не показаны.
