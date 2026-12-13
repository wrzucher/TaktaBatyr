namespace TaktaBatyr;

/// <summary>Роль — позиция за столом. Тип-метка.</summary>
/// <remarks>Чат, книги, клиент — тоже роли: внешние, без решений.</remarks>
public interface IRole;

/// <summary>Роль, которая принимает решения типа <typeparamref name="TDecision"/>.</summary>
/// <remarks>Разные виды решений одной роли — наследники одного типа.</remarks>
public interface IRole<TDecision> : IRole
    where TDecision : class;

/// <summary>Состояние карточки. Поведения у карточки нет, только состояние.</summary>
public enum CardState
{
    /// <summary>Свежая.</summary>
    Fresh,

    /// <summary>Автор её обновляет. Пока такая карточка есть, стол не готов.</summary>
    Updating,

    /// <summary>Устарела; причина — в <see cref="Card.StaleBecause"/>.</summary>
    Stale,
}

/// <summary>Обход карточек разных типов без приведений.</summary>
public interface ICardVisitor
{
    /// <summary>Посетить карточку типа <typeparamref name="T"/>.</summary>
    void Visit<T>(Card<T> card)
        where T : class;
}

/// <summary>Карточка на столе. Неизменяемая версия.</summary>
/// <remarks>Карточка с одним типом и ключом на столе одна; менять её может только автор.</remarks>
public abstract record Card(
    string Key,
    Type Author,
    int Version,
    CardState State,
    string? StaleBecause)
{
    /// <summary>Тип значения карточки.</summary>
    public abstract Type ValueType { get; }

    /// <summary>Передать карточку посетителю с её настоящим типом.</summary>
    public abstract void Accept(ICardVisitor visitor);
}

/// <summary>Карточка со значением. Значение <see langword="null"/> — карточка пуста.</summary>
public sealed record Card<T>(
    string Key,
    Type Author,
    int Version,
    CardState State,
    T? Value,
    string? StaleBecause = null)
    : Card(Key, Author, Version, State, StaleBecause)
    where T : class
{
    /// <inheritdoc />
    public override Type ValueType => typeof(T);

    /// <inheritdoc />
    public override void Accept(ICardVisitor visitor)
    {
        ArgumentNullException.ThrowIfNull(visitor);
        visitor.Visit(this);
    }
}

/// <summary>Стол — всё, что видит роль в момент решения. Неизменяемый снимок.</summary>
public sealed record Desk<TRole>(
    long Version,
    IReadOnlyList<Card> Cards)
    where TRole : IRole
{
    /// <summary>Ни одна карточка не обновляется.</summary>
    public bool IsReady => Cards.All(card => card.State != CardState.Updating);

    /// <summary>Карточка типа <typeparamref name="T"/> с ключом или <see langword="null"/>.</summary>
    public Card<T>? FindCard<T>(string key = "")
        where T : class
    {
        foreach (var card in Cards)
        {
            if (card is Card<T> typed && string.Equals(typed.Key, key, StringComparison.Ordinal))
            {
                return typed;
            }
        }

        return null;
    }

    /// <summary>Значение карточки или <see langword="null"/>, если карточки нет или она пуста.</summary>
    public T? Get<T>(string key = "")
        where T : class
    {
        return FindCard<T>(key)?.Value;
    }
}

/// <summary>Решение исполнителя и стол, на котором оно принято.</summary>
/// <remarks>Молчание — ноль решений, поэтому значение не бывает пустым.</remarks>
public sealed record Decision<TRole, TDecision>(
    Guid Id,
    string Seat,
    Guid Thinking,
    TDecision Value,
    Desk<TRole> Basis)
    where TRole : IRole
    where TDecision : class;
