# Публичный API TaktaBatyr — схема классов

Снимок удалённого кода версии 5, коммит `214827c`. Версия отклонена 2026-12-13 — почему, в
[контракте версии 5](contract-v5.md#почему-отклонена).

Только публичные типы; внутреннее (`ICardTable`, `ReactiveSeat`, очередь стола) не показано.

Обозначения: сплошная стрелка с треугольником — наследование, пунктир — «выдаёт» или «использует»,
ромб — «содержит».

## Стол, карточки, места

```mermaid
classDiagram
    direction TB

    class IRole
    <<interface>> IRole

    class DecidingRole["IRole‹TDecision›"]
    <<interface>> DecidingRole

    IRole <|-- DecidingRole

    class LiveDesk["LiveDesk‹TRole›"]
    LiveDesk : +LiveDesk(TimeProvider? clock)
    LiveDesk : +Desk‹TRole› Current
    LiveDesk : +Connect‹TAuthor, T›(string key) CardHandle‹T›
    LiveDesk : +QuietAsync(CancellationToken ct) Task
    LiveDesk : +EventsAsync(CancellationToken ct) IAsyncEnumerable‹DeskEvent›
    LiveDesk : +DisposeAsync() ValueTask

    class LiveDeskExtensions
    <<static>> LiveDeskExtensions
    LiveDeskExtensions : +Sit(LiveDesk desk, string name, SeatMode mode) Seat$
    LiveDeskExtensions : +Attach(LiveDesk desk, IExecutor executor, string name) IAsyncDisposable$

    class CardHandle["CardHandle‹T›"]
    CardHandle : +Type Author
    CardHandle : +string Key
    CardHandle : +Set(T? value)
    CardHandle : +MarkUpdating()
    CardHandle : +MarkStale(string because)
    CardHandle : +DisposeAsync() ValueTask

    class Desk["Desk‹TRole›"]
    Desk : +long Version
    Desk : +IReadOnlyList‹Card› Cards
    Desk : +bool IsReady
    Desk : +FindCard‹T›(string key) Card‹T›?
    Desk : +Get‹T›(string key) T?

    class Card
    <<abstract>> Card
    Card : +string Key
    Card : +Type Author
    Card : +int Version
    Card : +CardState State
    Card : +string? StaleBecause
    Card : +Type ValueType
    Card : +Accept(ICardVisitor visitor)

    class CardOfT["Card‹T›"]
    CardOfT : +T? Value

    Card <|-- CardOfT

    class CardState
    <<enumeration>> CardState
    CardState : Fresh
    CardState : Updating
    CardState : Stale

    class ICardVisitor
    <<interface>> ICardVisitor
    ICardVisitor : +Visit‹T›(Card‹T› card)

    class Seat["Seat‹TRole, TDecision›"]
    Seat : +string Name
    Seat : +SeatMode Mode
    Seat : +Desk‹TRole› Current
    Seat : +ThinkAsync() Task‹Thinking›
    Seat : +TryThinkAsync(long deskVersion) Task‹Thinking?›
    Seat : +DisposeAsync() ValueTask

    class SeatMode
    <<enumeration>> SeatMode
    SeatMode : Free
    SeatMode : Reactive

    class Thinking["Thinking‹TRole, TDecision›"]
    Thinking : +Guid Id
    Thinking : +string Seat
    Thinking : +Desk‹TRole› Basis
    Thinking : +CancellationToken Superseded
    Thinking : +Decide(TDecision decision) Decision
    Thinking : +Abandon()
    Thinking : +Fail(Exception error)
    Thinking : +DisposeAsync() ValueTask

    class Decision["Decision‹TRole, TDecision›"]
    Decision : +Guid Id
    Decision : +string Seat
    Decision : +Guid Thinking
    Decision : +TDecision Value
    Decision : +Desk‹TRole› Basis

    class IExecutor["IExecutor‹TRole, TDecision›"]
    <<interface>> IExecutor
    IExecutor : +DecideAsync(Desk‹TRole› desk, Guid thinkingId, CancellationToken ct) IAsyncEnumerable‹TDecision›

    class DeskEvent["DeskEvent‹TRole›"]
    <<abstract>> DeskEvent

    LiveDesk --> Desk : Current
    LiveDesk ..> CardHandle : Connect
    LiveDesk ..> DeskEvent : EventsAsync
    LiveDeskExtensions ..> LiveDesk : this
    LiveDeskExtensions ..> Seat : Sit
    LiveDeskExtensions ..> IExecutor : Attach
    Desk o-- "*" Card : Cards
    Card --> CardState
    Card ..> ICardVisitor : Accept
    Seat --> SeatMode
    Seat ..> Thinking : ThinkAsync
    Thinking --> Desk : Basis
    Thinking ..> Decision : Decide
    Decision --> Desk : Basis
    IExecutor ..> Desk : DecideAsync
    LiveDesk ..> DecidingRole : TRole
```

## События стола

Все события — неизменяемые записи с версией стола и временем. Порядок событий — порядок очереди стола.

```mermaid
classDiagram
    direction LR

    class DeskEvent["DeskEvent‹TRole›"]
    <<abstract>> DeskEvent
    DeskEvent : +long DeskVersion
    DeskEvent : +DateTimeOffset At

    class CardChanged["CardChanged‹TRole›"]
    CardChanged : +Card Card
    CardChanged : +Desk‹TRole› Desk

    class CardRemoved["CardRemoved‹TRole›"]
    CardRemoved : +Type Author
    CardRemoved : +Type ValueType
    CardRemoved : +string Key
    CardRemoved : +Desk‹TRole› Desk

    class DeskReady["DeskReady‹TRole›"]
    DeskReady : +Desk‹TRole› Desk

    class DeskQuiet["DeskQuiet‹TRole›"]

    class SeatTaken["SeatTaken‹TRole›"]
    SeatTaken : +string Seat
    SeatTaken : +SeatMode Mode
    SeatTaken : +Desk‹TRole› Desk

    class SeatLeft["SeatLeft‹TRole›"]
    SeatLeft : +string Seat

    class ThinkingStarted["ThinkingStarted‹TRole›"]
    ThinkingStarted : +string Seat
    ThinkingStarted : +Guid Thinking
    ThinkingStarted : +Desk‹TRole› Basis

    class ThinkingSuperseded["ThinkingSuperseded‹TRole›"]
    ThinkingSuperseded : +string Seat
    ThinkingSuperseded : +Guid Thinking

    class Decided["Decided‹TRole, TDecision›"]
    Decided : +Decision‹TRole, TDecision› Decision

    class ThinkingCompleted["ThinkingCompleted‹TRole›"]
    ThinkingCompleted : +string Seat
    ThinkingCompleted : +Guid Thinking
    ThinkingCompleted : +int Emitted

    class ThinkingAbandoned["ThinkingAbandoned‹TRole›"]
    ThinkingAbandoned : +string Seat
    ThinkingAbandoned : +Guid Thinking

    class ThinkingFailed["ThinkingFailed‹TRole›"]
    ThinkingFailed : +string Seat
    ThinkingFailed : +Guid Thinking
    ThinkingFailed : +Exception Error

    DeskEvent <|-- CardChanged
    DeskEvent <|-- CardRemoved
    DeskEvent <|-- DeskReady
    DeskEvent <|-- DeskQuiet
    DeskEvent <|-- SeatTaken
    DeskEvent <|-- SeatLeft
    DeskEvent <|-- ThinkingStarted
    DeskEvent <|-- ThinkingSuperseded
    DeskEvent <|-- Decided
    DeskEvent <|-- ThinkingCompleted
    DeskEvent <|-- ThinkingAbandoned
    DeskEvent <|-- ThinkingFailed
```

## Ограничения на параметры типов

| Тип | Ограничения |
|---|---|
| `LiveDesk<TRole>`, `Desk<TRole>`, `DeskEvent<TRole>` и наследники | `TRole : IRole` |
| `Seat<TRole, TDecision>`, `Thinking<TRole, TDecision>`, `IExecutor<TRole, TDecision>` | `TRole : IRole<TDecision>`, `TDecision : class` |
| `Decision<TRole, TDecision>`, `Decided<TRole, TDecision>` | `TRole : IRole`, `TDecision : class` |
| `Connect<TAuthor, T>` | `TAuthor : IRole`, `T : class` |
| `Card<T>`, `CardHandle<T>` | `T : class` |

`LiveDesk`, `CardHandle`, `Seat`, `Thinking` реализуют `IAsyncDisposable`.
