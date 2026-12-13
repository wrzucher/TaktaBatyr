namespace TaktaBatyr;

/// <summary>Всё, что случилось со столом. Только факты, без команд.</summary>
/// <remarks>Порядок событий — порядок очереди стола.</remarks>
public abstract record DeskEvent<TRole>(
    long DeskVersion,
    DateTimeOffset At)
    where TRole : IRole;

// ─────────────────────────────────────────
// Стол
// ─────────────────────────────────────────

/// <summary>Автор положил карточку, обновляет её или пометил устаревшей.</summary>
public sealed record CardChanged<TRole>(
    long DeskVersion,
    DateTimeOffset At,
    Card Card,
    Desk<TRole> Desk)
    : DeskEvent<TRole>(DeskVersion, At)
    where TRole : IRole;

/// <summary>Автор ушёл — карточка снята со стола.</summary>
public sealed record CardRemoved<TRole>(
    long DeskVersion,
    DateTimeOffset At,
    Type Author,
    Type ValueType,
    string Key,
    Desk<TRole> Desk)
    : DeskEvent<TRole>(DeskVersion, At)
    where TRole : IRole;

/// <summary>Стол изменился, и ни одна карточка не обновляется. Пора решать.</summary>
public sealed record DeskReady<TRole>(
    long DeskVersion,
    DateTimeOffset At,
    Desk<TRole> Desk)
    : DeskEvent<TRole>(DeskVersion, At)
    where TRole : IRole;

/// <summary>Стол готов, никто не думает, реактивные места ответили. Ход кончился.</summary>
public sealed record DeskQuiet<TRole>(
    long DeskVersion,
    DateTimeOffset At)
    : DeskEvent<TRole>(DeskVersion, At)
    where TRole : IRole;

// ─────────────────────────────────────────
// Исполнители
// ─────────────────────────────────────────

/// <summary>Исполнитель сел за стол.</summary>
public sealed record SeatTaken<TRole>(
    long DeskVersion,
    DateTimeOffset At,
    string Seat,
    SeatMode Mode,
    Desk<TRole> Desk)
    : DeskEvent<TRole>(DeskVersion, At)
    where TRole : IRole;

/// <summary>Исполнитель ушёл из-за стола.</summary>
public sealed record SeatLeft<TRole>(
    long DeskVersion,
    DateTimeOffset At,
    string Seat)
    : DeskEvent<TRole>(DeskVersion, At)
    where TRole : IRole;

/// <summary>Исполнитель начал думать на снимке <paramref name="Basis"/>.</summary>
public sealed record ThinkingStarted<TRole>(
    long DeskVersion,
    DateTimeOffset At,
    string Seat,
    Guid Thinking,
    Desk<TRole> Basis)
    : DeskEvent<TRole>(DeskVersion, At)
    where TRole : IRole;

/// <summary>Стол изменился под размышлением. Сигнал, а не отмена.</summary>
public sealed record ThinkingSuperseded<TRole>(
    long DeskVersion,
    DateTimeOffset At,
    string Seat,
    Guid Thinking)
    : DeskEvent<TRole>(DeskVersion, At)
    where TRole : IRole;

/// <summary>Исполнитель принял решение.</summary>
public sealed record Decided<TRole, TDecision>(
    long DeskVersion,
    DateTimeOffset At,
    Decision<TRole, TDecision> Decision)
    : DeskEvent<TRole>(DeskVersion, At)
    where TRole : IRole
    where TDecision : class;

/// <summary>Исполнитель додумал. <paramref name="Emitted"/> = 0 — промолчал.</summary>
public sealed record ThinkingCompleted<TRole>(
    long DeskVersion,
    DateTimeOffset At,
    string Seat,
    Guid Thinking,
    int Emitted)
    : DeskEvent<TRole>(DeskVersion, At)
    where TRole : IRole;

/// <summary>Исполнитель бросил размышление: сам или ушёл из-за стола.</summary>
public sealed record ThinkingAbandoned<TRole>(
    long DeskVersion,
    DateTimeOffset At,
    string Seat,
    Guid Thinking)
    : DeskEvent<TRole>(DeskVersion, At)
    where TRole : IRole;

/// <summary>Размышление закончилось ошибкой.</summary>
public sealed record ThinkingFailed<TRole>(
    long DeskVersion,
    DateTimeOffset At,
    string Seat,
    Guid Thinking,
    Exception Error)
    : DeskEvent<TRole>(DeskVersion, At)
    where TRole : IRole;
