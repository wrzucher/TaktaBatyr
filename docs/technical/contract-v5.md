# Контракт TaktaBatyr, версия 5

**Отклонена 2026-12-13, код удалён.** Последнее состояние кода — коммит `214827c`: ядро `src/TaktaBatyr/`,
тесты `src/TaktaBatyr.Tests/`, примеры `samples/TaktaBatyr.Samples/`. Схема классов — [public-api.md](public-api.md).

Пометки: без пометки — решение или направление владельца; **[П]** — предложение агента, владелец не утверждал.

## Почему отклонена

Слова владельца, 2026-12-13:

- `LiveDesk` внутри устроен так, что проще выкинуть весь код, чем разбираться, что в нём не так.
- Кода и абстракций столько, что похоже — сделали не то.
- `ICardVisitor` остался, хотя зависимость инвертировали.
- События не стали важной частью API.

Решение владельца: удалить код вместе с тестами, описать версию 5 в документации, вернуться к README и
проектировать сильно меньший кусок.

Размер на момент удаления:

- ядро — 1359 строк, из них `LiveDesk.cs` — 667;
- тесты и примеры — 1470 строк, из них примеры — 732;
- публичных типов — 28, из них событий — 13 вместе с базовым.

Наблюдения агента **[П]**:

- Из десяти команд очереди `LiveDesk` карточек касаются две (положить, снять). Семь — места и размышления:
  занять, уйти, начать, опубликовать решение, закончить, бросить, упасть. Десятая — ожидание конца хода.
  Сложность стола — от жизненного цикла исполнителя, а не от карточек.
- Самое трудное в примерах осталось снаружи ядра. Связке столов консультанта понадобились свой замок и
  отсечка решений по `Basis`. Ревьюеру понадобились свой цикл на событиях и своя память о просмотренном
  коммите.

## Что изменилось относительно версии 4

- Ядро — один живой стол роли. Связи между столами, `GuardedBy`, `ReviewedBy`, эффекты карточек из ядра
  ушли: взаимодействие маманов — не часть TaktaBatyr, оно снаружи, на событиях.
- Проекций, текста и медиа в ядре нет: как роль видит карточки — забота её исполнителя.
- У карточки нет поведения, только состояние.
- Больше событий, меньше контрактов: исполнитель живёт сам по себе, стол рассказывает событиями, что
  случилось.
- Карточку меняет только автор — через ручку **[П]**.
- За столом одна роль, исполнителей у неё может быть несколько; решение помечено местом исполнителя **[П]**.
- Изменение стола — сигнал размышлению, а не принудительная отмена; отменяет обвязка `Attach` **[П]**.

## Как работает стол

1. Автор подключает карточку и получает ручку. Карточка сразу на столе, пустая и обновляется: пока автор не
   сказал (`Set`, в том числе `null`), стол не готов и ИИ не бежит отвечать на пустые карточки.
2. Любое изменение карточки — новая версия стола и событие `CardChanged`.
3. Стол изменился и ни одна карточка не обновляется — событие `DeskReady`.
4. Исполнитель думает на снимке стола и выдаёт ноль, одно или несколько решений.
5. Стол изменился под размышлением — сигнал `Superseded`, следом событие `ThinkingSuperseded`: кто увидел
   событие, видит и взведённый токен. Решения такого размышления у реактивного места больше не публикуются;
   свободное место может дописать мысль.
6. Стол готов, никто не думает, реактивные места ответили — событие `DeskQuiet`: ход кончился.

Все изменения применяет один читатель очереди, без блокировок. Исполнитель и автор состояние стола не трогают —
шлют команды в очередь. Поэтому опоздавшее решение отсекает читатель: только он знает, что пришло раньше —
решение или новая реплика.

## Роль, карточка, стол, решение

```csharp
/// Роль — позиция за столом. Тип-метка.
/// Чат, книги, клиент — тоже роли: внешние, без решений.
public interface IRole;

/// Роль, которая принимает решения типа TDecision.
/// Разные виды решений одной роли — наследники одного типа.
public interface IRole<TDecision> : IRole
    where TDecision : class;


public enum CardState
{
    Fresh,

    /// Пока такая карточка есть, стол не готов.
    Updating,

    Stale,
}


/// Карточка с одним типом и ключом на столе одна; менять её может только автор.
public abstract record Card(
    string Key,
    Type Author,
    int Version,
    CardState State,
    string? StaleBecause)
{
    public abstract Type ValueType { get; }

    /// Обход карточек разных типов без приведений.
    public abstract void Accept(ICardVisitor visitor);
}


/// Значение null — карточка пуста.
public sealed record Card<T>(
    string Key,
    Type Author,
    int Version,
    CardState State,
    T? Value,
    string? StaleBecause = null)
    : Card(Key, Author, Version, State, StaleBecause)
    where T : class;


/// Стол — всё, что видит роль в момент решения. Неизменяемый снимок.
public sealed record Desk<TRole>(
    long Version,
    IReadOnlyList<Card> Cards)
    where TRole : IRole
{
    /// Ни одна карточка не обновляется.
    public bool IsReady { get; }

    public Card<T>? FindCard<T>(string key = "");

    public T? Get<T>(string key = "");
}


/// Молчание — ноль решений, поэтому значение не бывает пустым.
public sealed record Decision<TRole, TDecision>(
    Guid Id,
    string Seat,
    Guid Thinking,
    TDecision Value,
    Desk<TRole> Basis);
```

## Живой стол и ручка автора **[П]**

```csharp
public sealed class LiveDesk<TRole> : IAsyncDisposable
    where TRole : IRole
{
    public Desk<TRole> Current { get; }

    /// Подключить автора карточки. Карточка сразу на столе, пустая и обновляется:
    /// пока автор не сказал, стол не готов.
    /// Второй автор на тот же тип и ключ — InvalidOperationException.
    public CardHandle<T> Connect<TAuthor, T>(string key = "")
        where TAuthor : IRole
        where T : class;

    /// Дождаться конца хода.
    public Task QuietAsync(CancellationToken ct = default);

    /// События с момента вызова.
    public IAsyncEnumerable<DeskEvent<TRole>> EventsAsync(CancellationToken ct = default);
}


/// Менять карточку может только тот, у кого ручка.
public sealed class CardHandle<T> : IAsyncDisposable
    where T : class
{
    public Type Author { get; }

    public string Key { get; }

    /// Новая версия, свежая. null — карточка пуста.
    public void Set(T? value);

    public void MarkUpdating();

    public void MarkStale(string because);

    /// Автор ушёл — карточка снята, авторство свободно.
    public ValueTask DisposeAsync();
}
```

## Места и размышления **[П]**

```csharp
public enum SeatMode
{
    /// Решает, когда хочет: человек, автономный агент.
    /// Ход ждёт его, только пока он думает.
    Free,

    /// Отвечает на каждое «стол готов». Ход ждёт его ответа.
    /// Стол изменился под размышлением — его решения уже не публикуются.
    Reactive,
}


public static class LiveDeskExtensions
{
    /// Посадить исполнителя роли. Имя места уникально.
    public static Seat<TRole, TDecision> Sit<TRole, TDecision>(
        this LiveDesk<TRole> desk,
        string name,
        SeatMode mode = SeatMode.Free);

    /// Посадить исполнителя-функцию реактивно. Обвязка на событиях.
    public static IAsyncDisposable Attach<TRole, TDecision>(
        this LiveDesk<TRole> desk,
        IExecutor<TRole, TDecision> executor,
        string name);
}


public sealed class Seat<TRole, TDecision> : IAsyncDisposable
{
    public string Name { get; }

    public SeatMode Mode { get; }

    public Desk<TRole> Current { get; }

    /// Начать думать на текущем столе.
    public Task<Thinking<TRole, TDecision>> ThinkAsync();

    /// Начать думать, только если стол всё ещё этой версии; иначе null.
    public Task<Thinking<TRole, TDecision>?> TryThinkAsync(long deskVersion);

    /// Встать из-за стола. Недодуманное брошено.
    public ValueTask DisposeAsync();
}


public sealed class Thinking<TRole, TDecision> : IAsyncDisposable
{
    public Guid Id { get; }

    public string Seat { get; }

    /// Стол, на котором думаем.
    public Desk<TRole> Basis { get; }

    /// Стол изменился, место ушло или стол закрыт.
    /// Сигнал: бросать или дописать — решает исполнитель свободного места.
    /// Токен действителен до конца размышления.
    public CancellationToken Superseded { get; }

    /// Публикует стол. Не опубликует, если место ушло
    /// или — у реактивного места — стол уже изменился.
    public Decision<TRole, TDecision> Decide(TDecision decision);

    public void Abandon();

    public void Fail(Exception error);

    /// Додумал.
    public ValueTask DisposeAsync();
}


/// Исполнитель-функция: ИИ или код.
public interface IExecutor<TRole, TDecision>
    where TRole : IRole<TDecision>
    where TDecision : class
{
    IAsyncEnumerable<TDecision> DecideAsync(
        Desk<TRole> desk,
        Guid thinkingId,
        CancellationToken ct);
}
```

`thinkingId` — ключ склейки: переходник ИИ пишет у себя промпт под тем же идентификатором, текст в
TaktaBatyr не попадает.

## События **[П]**

Все — наследники `DeskEvent<TRole>(long DeskVersion, DateTimeOffset At)`. Только факты, без команд; порядок —
порядок очереди стола.

| Событие | Поля сверх общих | Когда |
|---|---|---|
| `CardChanged` | `Card`, `Desk` | автор положил, обновляет или пометил устаревшей |
| `CardRemoved` | `Author`, `ValueType`, `Key`, `Desk` | автор ушёл |
| `DeskReady` | `Desk` | стол изменился, ни одна карточка не обновляется |
| `DeskQuiet` | — | ход кончился |
| `SeatTaken` | `Seat`, `Mode`, `Desk` | исполнитель сел |
| `SeatLeft` | `Seat` | исполнитель ушёл |
| `ThinkingStarted` | `Seat`, `Thinking`, `Basis` | начал думать |
| `ThinkingSuperseded` | `Seat`, `Thinking` | стол изменился под размышлением |
| `Decided` | `Decision` | решение |
| `ThinkingCompleted` | `Seat`, `Thinking`, `Emitted` | додумал; `Emitted` — опубликованные, `0` — промолчал |
| `ThinkingAbandoned` | `Seat`, `Thinking` | бросил сам или ушёл из-за стола |
| `ThinkingFailed` | `Seat`, `Thinking`, `Error` | ошибка |

## Применение

```csharp
await using var desk = new LiveDesk<Consultant>();

// ИИ — реактивно
await using var ai = desk.Attach(new AiConsultant(model), "ai");

// Человек — сам по себе, рядом с ИИ: для него это подсказки
await using var human = desk.Sit<Consultant, ConsultantStep>("operator");

// Авторы карточек. Пока оба не сказали — стол не готов, ИИ молчит
await using var chat = desk.Connect<Chat, Conversation>();
await using var books = desk.Connect<Books, StageInstruction>();

// Ход
chat.Set(new Conversation("Сколько стоит авто?"));
books.Set(new StageInstruction("Назови вилку цен."));

await desk.QuietAsync(ct);

// Человек решил, когда захотел
await using (var thinking = await human.ThinkAsync())
{
    thinking.Decide(new Reply("От 10 млн. Какой город?"));
}
```

Взаимодействие маманов — снаружи, подписчиком событий. Решение одного стола — карточка на другом:

```csharp
await using var reply = clientDesk.Connect<Consultant, Reply>();

await foreach (var e in desk.EventsAsync(ct))
{
    // Клиенту уходит ответ оператора; решение ИИ — подсказка
    if (e is Decided<Consultant, ConsultantStep> decided
        && decided.Decision.Seat == "operator"
        && decided.Decision.Value is Reply answer)
    {
        reply.Set(answer);
    }
}
```

## Примеры **[П]**

[`samples/TaktaBatyr.Samples/`](../../samples/TaktaBatyr.Samples/) — только публичный API, исполнители по
сценарию вместо ИИ.

- `CarConsultant` — консультант по машинам: столы классификатора, консультанта и менеджера; книжка — код;
  связи — подписки на события в `CarConsultingOffice`.
- `PullRequestReview` — автономный ревьюер PR: свободное место и свой цикл на событиях; сам решает, когда
  смотреть; новый коммит посреди ревью — досматривает файл и бросает.

Что вскрылось:

- Связка столов — сама маленький стол: реплики и решения соседних столов применяются по одному, а решение
  со старого снимка соседа отсекается по `Basis`. Повторится в каждом офисе.
- Свой ответ, положенный на стол, будит ИИ снова. В примере ответ попадает на стол со следующей репликой.
- Конец хода есть у стола, у офиса из нескольких столов — нет.
- Классификатор промолчал или упал — карточка ситуации `Updating` навсегда, консультант ждёт.

## Проверено тестами

`dotnet test` из корня; восемнадцать сценариев, из них шесть — на примерах; 40 прогонов подряд и 48 по
шесть параллельно — без падений.

- реактивный исполнитель думает только на готовом столе; пустые карточки после `Connect` его не будят;
- стол ждёт, пока скажет каждый подключённый автор; нечего сказать — `Set(null)`;
- изменение стола: сигнал, размышление брошено, решение заново на новом столе, несколько решений за раз;
- опоздавшее решение реактивного места после смены стола не публикуется;
- свободное место может дописать мысль после смены стола — решение уходит со своим снимком;
- у карточки один автор; ручка снята — карточка ушла, авторство свободно;
- свободное место решает когда хочет, ход его не ждёт;
- связка: решение оператора — карточка на столе клиента, решение ИИ — подсказка;
- конец хода ждёт ответа реактивного места;
- ошибка исполнителя — событием, ход кончается;
- имя места уникально.

## Открыто

- Автор поставил `Updating` и пропал — ход не кончится никогда. Срок, `Stale` или забота автора. С версии
  5 это важнее: подключённый автор, который так и не сказал, держит стол.
- `ICardTable` — внутренний и реализован явно, снаружи не виден; вынести в отдельный объект — при работе над
  поверхностью API. `SeatId` вместо строки — когда имена станут мешать.
- Медленный подписчик копит события без границ.
- Подписка `EventsAsync` начинается при вызове: не перечисленный результат копит события.
- Поверхность публичного API в ControlBatyr — чтобы документация API генерировалась. Решение владельца
  2026-12-13: комментарии и документация по-русски, код по-английски; подключать позже, как в FocusBatyr
  (профиль `library`, `[Requirement<T>]` на тестах, проверка свежести сборкой).
- Как публиковать решения в чат необратимо — забота доставщика, снаружи.
