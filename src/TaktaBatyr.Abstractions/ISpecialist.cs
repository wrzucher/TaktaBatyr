namespace TaktaBatyr;

/// <summary>
/// Приложение определяет типы поручения и результата. Специалист выбирает способ выполнения.
/// </summary>
public interface ISpecialist<TRequest, TResult>
{
    Task<TResult> HandleAsync(
        TRequest request,
        CancellationToken cancellationToken);
}
