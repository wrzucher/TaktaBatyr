# Контракт TaktaBatyr, версия 5

Рабочий прототип ядра в [`src/TaktaBatyr/`](../../src/TaktaBatyr/). Что изменилось относительно [версии 4](contract-v4.md) и разбора в [analysis.md](analysis.md):

- **проекции, текст и медиа полностью вынесены за пределы `TaktaBatyr`** — в ядре нет ни `TextContent`, ни `MediaContent`, ни `ReadOnlyMemory<byte>`, ни `Note`: как роль увидела карточки и как её решение покажут дальше — забота внешнего слоя (`FocusBatyr`, переходника ИИ, экрана человека);
- **убраны `GuardedBy`, `ReviewedBy`, `CardEffect` и граф связей из ядра** — ядро сфокусировано на одном живом столе роли (`LiveDesk<TRole>`), к которому можно приложить и воркфлоу, и автономного агента, и экран оператора;
- **обход разнородных `Card<T>` без `object` и рефлексии** — через `ICardVisitor`;
- **событийная модель вместо голого «а теперь реши»** — решатели подключаются к столу и отключаются от него (`Attach` / `AttachManual` / `DisposeAsync`), поток решений одной сессии размышления — `IAsyncEnumerable<TDecision>` (`0..N` решений), а вся жизнь стола выходит наружу единым потоком `DeskEvent<TRole>`.

Пометки: без пометки — зафиксировано с владельцем; **[П]** — предложение агента в прототипе.

## Ядро (`src/TaktaBatyr/Contracts.cs`)

```csharp
namespace TaktaBatyr;

public interface IRole;

public interface IRole<TDecision> : IRole
	where TDecision : class;

public enum CardState
{
	Fresh,
	Updating,
	Stale,
}

public interface ICardVisitor
{
	void Visit<T>(Card<T> card)
		where T : class;
}

public abstract record Card(
	string Key,
	Type Author,
	int Version,
	CardState State,
	string? StaleBecause = null)
{
	public abstract Type ValueType { get; }

	public abstract void Accept(ICardVisitor visitor);
}

public sealed record Card<T>(
	string Key,
	Type Author,
	int Version,
	CardState State,
	T? Value,
	string? StaleBecause = null) : Card(Key, Author, Version, State, StaleBecause)
	where T : class;

public sealed record Desk<TRole>(long Version, IReadOnlyList<Card> Cards)
	where TRole : IRole
{
	public bool IsReady => Cards.All(card => card.State != CardState.Updating);

	public Card<T>? FindCard<T>(string key = "") where T : class;
	public T? Get<T>(string key = "") where T : class;
}

public sealed record Decision<TRole, TDecision>(
	Guid Id,
	TDecision? Value,
	Desk<TRole> Basis)
	where TRole : IRole
	where TDecision : class;
```

`Guid Id` у `Decision` и `Guid sessionId` у вызова исполнителя дают жёсткий ключ склейки: внешний слой (например, `FocusBatyr` или адаптер LLM) пишет у себя в лог точный промпт/эпизод под тем же идентификатором, не таща байты и строки в `TaktaBatyr`.

## Решатели, подключение к столу и поток событий **[П]**

```csharp
public interface IExecutor<TRole, TDecision>
	where TRole : IRole<TDecision>
	where TDecision : class
{
	IAsyncEnumerable<TDecision> DecideAsync(
		Guid sessionId,
		Desk<TRole> desk,
		CancellationToken ct);
}

public sealed class LiveDesk<TRole> : IAsyncDisposable
	where TRole : IRole
{
	public Desk<TRole> Current { get; }

	public void Put<TAuthor, T>(T? value, string key = "")
		where TAuthor : IRole where T : class;

	public void MarkUpdating<TAuthor, T>(string key = "")
		where TAuthor : IRole where T : class;

	public void MarkStale<TAuthor, T>(string because, string key = "")
		where TAuthor : IRole where T : class;

	public void Remove<T>(string key = "") where T : class;

	public Task QuietAsync(CancellationToken ct = default);

	public IAsyncEnumerable<DeskEvent<TRole>> EventsAsync(CancellationToken ct = default);
}
```

Три способа работы роли со столом (расширения `LiveDeskExtensions`):

1. **Реактивная посадка (`desk.Attach(executor)`)** — роль сидит за столом постоянно; когда стол изменился и `IsReady` (нет карточек `Updating`), запускается `DecideAsync`, любое новое изменение стола отменяет текущее размышление через `CancellationToken`; `DisposeAsync()` снимает роль со стола.
2. **Свободная посадка человека / внешнего агента (`desk.AttachManual<TRole, TDecision>()`)** — никто не командует «решай сейчас»: участник смотрит `Current` / `EventsAsync` и в любой момент сам вызывает `seat.Decide(value)`, публикуя `Decided` со снимком стола.
3. **Разовый запрос для шага воркфлоу (`desk.DecideOnceAsync(executor, ct)`)** — обёртка поверх того же механизма для кода, где нужно дождаться одного такта решений и пойти дальше.

### Полный набор событий стола (`DeskEvent<TRole>`) **[П]**

- `CardPut<TRole, T>` — карточка добавлена, обновлена или сменила `CardState` (`Fresh` / `Updating` / `Stale`);
- `CardRemoved<TRole>` — карточка убрана со стола;
- `ThinkingStarted<TRole>` — подключённый исполнитель начал размышление на снимке `Basis`;
- `ThinkingCanceled<TRole>` — размышление отменено более новой версией стола;
- `Decided<TRole, TDecision>` — выпущено очередное решение со снимком `Basis`;
- `ThinkingCompleted<TRole>` — сессия размышления завершилась (`EmittedCount == 0` означает «промолчал»);
- `ThinkingFailed<TRole>` — ошибка исполнителя.

### Про «несколько решений» и «разные решения одной роли» **[П]**

- **Несколько решений за один подход (`0..N`)** — поддерживается нативно через `IAsyncEnumerable<TDecision>`: `0` — промолчал, `1` — обычный ответ, `N` — цепочка (например, `Thought` → `RequestFile` → `Reply`).
- **Разные виды решений у одной роли** — лучше оформлять **иерархией одного базового `abstract record` роли** (например, `ConsultantDecision = Reply | Escalate | Thought`), а не навешиванием пяти независимых `IRole<T1>, IRole<T2>` на одну роль. Тогда за одно обращение к модели у роли единая схема выбора, нет гонки между двумя «головами» одной и той же роли за одним столом, а наружу в `EventsAsync` все варианты легко разбираются обычным `switch` по типу `decision.Value`.
