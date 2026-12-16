using System.Text.Json;
using System.Text.Json.Schema;
using System.Text.Json.Serialization;
using FocusBatyr;

namespace TaktaBatyr;

/// <summary>The prepared inputs for one attempt. The executor has no access to the scope.</summary>
public sealed class AiTask<TDecision> where TDecision : class
{
    private readonly IReadOnlyDictionary<Type, object> _inputs;

    internal AiTask(
        Guid callId,
        int attempt,
        Type role,
        IReadOnlyList<Text> cards,
        IReadOnlyDictionary<Type, object> inputs,
        IReadOnlyDictionary<string, IReadOnlyList<string>> allowedValues)
    {
        CallId = callId;
        Attempt = attempt;
        Role = role;
        Cards = cards;
        _inputs = inputs;
        AllowedValues = allowedValues;
    }

    public Guid CallId { get; }

    public int Attempt { get; }

    public Type Role { get; }

    public IReadOnlyList<Text> Cards { get; }

    public IReadOnlyDictionary<string, IReadOnlyList<string>> AllowedValues { get; }

    public T? Input<T>() where T : class => (T?)_inputs.GetValueOrDefault(typeof(T));

    /// <summary>Build the JSON schema only for adapters that use structured output.</summary>
    public JsonElement Schema
    {
        get
        {
            var schema = AnswerJson.Options.GetJsonSchemaAsNode(
                typeof(TDecision),
                new JsonSchemaExporterOptions { TreatNullObliviousAsNonNullable = true });
            foreach (var (name, choices) in AllowedValues)
                schema["properties"]![name]!["enum"] = JsonSerializer.SerializeToNode(choices);

            return JsonSerializer.SerializeToElement(schema);
        }
    }

    public TDecision ReadAnswer(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<TDecision>(json, AnswerJson.Options)
                ?? throw new InvalidAnswerException($"Empty {typeof(TDecision).Name} answer.");
        }
        catch (JsonException exception)
        {
            throw new InvalidAnswerException($"Invalid {typeof(TDecision).Name} JSON at {exception.Path}.", exception);
        }
    }
}

internal static class AnswerJson
{
    internal static readonly JsonSerializerOptions Options = new(JsonSerializerOptions.Default)
    {
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false
    };
}
