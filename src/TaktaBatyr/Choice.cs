using System.Collections;
using System.ComponentModel.DataAnnotations;
using System.Reflection;
using System.Text.Json.Serialization;

namespace TaktaBatyr;

internal sealed record Choice(
    PropertyInfo Property,
    Type Source,
    PropertyInfo Collection,
    PropertyInfo? Key)
{
    internal string Field { get; } =
        Property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? Property.Name;

    internal static Choice[] For(Type decision)
    {
        var choices = new List<Choice>();
        foreach (var property in decision.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            var attributes = property.CustomAttributes
                .Where(a => a.AttributeType.IsGenericType &&
                    a.AttributeType.GetGenericTypeDefinition() == typeof(OneOfAttribute<>))
                .ToArray();
            if (attributes.Length == 0)
                continue;

            var name = $"{decision.Name}.{property.Name}";
            if (attributes.Length != 1 || property.PropertyType != typeof(string) ||
                property.GetMethod?.IsPublic != true || property.GetIndexParameters().Length != 0 ||
                property.IsDefined(typeof(JsonIgnoreAttribute)))
                throw new InvalidOperationException($"{name} requires one [OneOf] on a readable string property.");

            var attribute = attributes[0];
            var source = attribute.AttributeType.GenericTypeArguments[0];
            var collection = (string?)attribute.ConstructorArguments[0].Value;
            choices.Add(Bind(property, source, collection));
        }

        return choices.ToArray();
    }

    private static Choice Bind(PropertyInfo property, Type source, string? name)
    {
        var candidates = source.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.GetMethod?.IsPublic == true && p.GetIndexParameters().Length == 0 &&
                (name is null || p.Name == name))
            .SelectMany(p => p.PropertyType.GetInterfaces().Append(p.PropertyType)
                .Where(t => t.IsGenericType && t.GetGenericTypeDefinition() == typeof(IEnumerable<>))
                .Select(t => (Collection: p, Item: t.GenericTypeArguments[0])))
            .Where(pair => pair.Collection.PropertyType != typeof(string))
            .ToArray();

        if (candidates.Length != 1)
            throw new InvalidOperationException(
                $"[OneOf] on {property.Name} needs a single collection in {source.Name}. Specify its name.");

        var (collection, item) = candidates[0];
        if (item == typeof(string))
            return new(property, source, collection, null);

        var keys = item.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.IsDefined(typeof(KeyAttribute))).ToArray();
        if (keys.Length != 1 || keys[0].PropertyType != typeof(string) || keys[0].GetMethod?.IsPublic != true)
            throw new InvalidOperationException($"{item.Name} needs one readable string [Key] property.");

        return new(property, source, collection, keys[0]);
    }

    internal IReadOnlyList<string> Snapshot(object source)
    {
        var label = $"{Source.Name}.{Collection.Name}";
        if (Collection.GetValue(source) is not IEnumerable items)
            throw new InvalidOperationException($"Missing choices in {label}.");

        var values = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            var value = item is null || Key is null ? item as string : (string?)Key.GetValue(item);
            if (string.IsNullOrWhiteSpace(value) || !seen.Add(value))
                throw new InvalidOperationException($"Empty or duplicate key in {label}.");

            values.Add(value);
        }

        if (values.Count == 0)
            throw new InvalidOperationException($"No choices in {label}.");

        return values.AsReadOnly();
    }
}
