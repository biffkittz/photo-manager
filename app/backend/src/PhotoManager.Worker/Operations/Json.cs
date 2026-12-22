using System.Text.Json;

namespace PhotoManager.Worker.Operations;

/// <summary>Tolerant reading of Azure's JSON: a missing property reads as empty, never as an exception.</summary>
public static class Json
{
    /// <summary>Gets a property, or an undefined element when it is absent.</summary>
    /// <param name="element">The object.</param>
    /// <param name="property">The property name.</param>
    /// <returns>The property's value.</returns>
    public static JsonElement Get(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) ? value : default;

    /// <summary>Gets a property as text: strings as they are, other values as JSON, absent or null as empty.</summary>
    /// <param name="element">The object.</param>
    /// <param name="property">The property name.</param>
    /// <returns>The text.</returns>
    public static string Text(JsonElement element, string property)
    {
        var value = Get(element, property);
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? string.Empty,
            JsonValueKind.Undefined or JsonValueKind.Null => string.Empty,
            _ => value.GetRawText(),
        };
    }

    /// <summary>Gets the items of an array property (none when it is absent or not an array).</summary>
    /// <param name="element">The object.</param>
    /// <param name="property">The property name.</param>
    /// <returns>The items.</returns>
    public static IEnumerable<JsonElement> Items(JsonElement element, string property)
    {
        var value = Get(element, property);
        return value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : [];
    }
}
