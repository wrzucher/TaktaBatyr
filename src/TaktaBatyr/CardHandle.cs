namespace TaktaBatyr;

/// <summary>Ручка автора карточки. Менять карточку может только тот, у кого ручка.</summary>
/// <remarks>Выдаёт <see cref="LiveDesk{TRole}.Connect{TAuthor, T}(string)"/>.</remarks>
public sealed class CardHandle<T> : IAsyncDisposable
    where T : class
{
    private readonly ICardTable _table;

    private int _disposed;

    internal CardHandle(ICardTable table, Type author, string key)
    {
        _table = table;
        Author = author;
        Key = key;
    }

    /// <summary>Автор карточки.</summary>
    public Type Author { get; }

    /// <summary>Ключ карточки.</summary>
    public string Key { get; }

    /// <summary>Новая версия, свежая. <see langword="null"/> — карточка пуста.</summary>
    public void Set(T? value)
    {
        ThrowIfDisposed();
        _table.Put(typeof(T), Key, previous => Next(previous, CardState.Fresh, value, because: null));
    }

    /// <summary>Автор обновляет карточку. Пока так, стол не готов.</summary>
    public void MarkUpdating()
    {
        ThrowIfDisposed();
        _table.Put(
            typeof(T),
            Key,
            previous => Next(previous, CardState.Updating, ValueOf(previous), because: null));
    }

    /// <summary>Карточка устарела.</summary>
    public void MarkStale(string because)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(because);
        ThrowIfDisposed();
        _table.Put(
            typeof(T),
            Key,
            previous => Next(previous, CardState.Stale, ValueOf(previous), because));
    }

    /// <summary>Автор ушёл — карточка снята со стола, место автора свободно.</summary>
    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _table.Remove(typeof(T), Key);
        }

        return ValueTask.CompletedTask;
    }

    private static T? ValueOf(Card? previous)
    {
        return (previous as Card<T>)?.Value;
    }

    private Card<T> Next(Card? previous, CardState state, T? value, string? because)
    {
        var version = (previous?.Version ?? 0) + 1;
        return new Card<T>(Key, Author, version, state, value, because);
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
    }
}

/// <summary>Стол глазами ручки автора.</summary>
internal interface ICardTable
{
    void Put(Type valueType, string key, Func<Card?, Card> next);

    void Remove(Type valueType, string key);
}
