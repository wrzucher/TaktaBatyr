using FocusBatyr;

namespace TaktaBatyr;

/// <summary>The view responsible for producing this decision.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class ProvidedByAttribute<TRole> : Attribute where TRole : IView;

/// <summary>Pass this single fact to the role's executor unchanged when available.</summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class UsesAttribute<TFact> : Attribute where TFact : class;

/// <summary>Limit a string property to the keys of a collection in a fact.</summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class OneOfAttribute<TSource>(string? collection = null) : Attribute where TSource : class
{
    public string? Collection { get; } = collection;
}

/// <summary>One call to the application's model adapter.</summary>
public interface IAiExecutor
{
    Task<TDecision> DecideAsync<TDecision>(
        AiTask<TDecision> task,
        CancellationToken cancellationToken) where TDecision : class;
}

/// <summary>Only invalid model output qualifies for another technical attempt.</summary>
public sealed class InvalidAnswerException(string message, Exception? inner = null)
    : Exception(message, inner);

public enum AttemptStatus
{
    Started,
    Rejected,
    Accepted,
    Failed,
    Cancelled
}

public sealed record AiEvent(
    Guid CallId,
    int Attempt,
    Type Role,
    Type Decision,
    AttemptStatus Status,
    string? Reason = null);
