using System.Globalization;
using System.Text.Json;

namespace PhotoManager.Worker.Operations;

/// <summary>
/// A model's tool arguments, read strictly: an object with only the tool's parameters; choices from fixed lists; numbers
/// kept within their range; text from the narrow character set <see cref="Kql"/> accepts. Anything else refuses the call.
/// </summary>
public sealed class OpsToolArguments
{
    private readonly JsonElement _root;

    private OpsToolArguments(JsonElement root) => _root = root;

    /// <summary>Parses a call's arguments.</summary>
    /// <param name="json">The arguments as JSON (empty means none).</param>
    /// <param name="parameters">The tool's parameter names.</param>
    /// <returns>The arguments.</returns>
    /// <exception cref="OpsToolRejectedException">Not an object, or a parameter the tool does not have.</exception>
    public static OpsToolArguments Parse(string? json, IReadOnlyCollection<string> parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        JsonElement root;
        try
        {
            using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json, new JsonDocumentOptions { MaxDepth = 4 });
            root = document.RootElement.Clone();
        }
        catch (JsonException ex)
        {
            throw new OpsToolRejectedException("The arguments are not valid JSON.", ex);
        }

        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new OpsToolRejectedException("The arguments must be a JSON object.");
        }

        foreach (var property in root.EnumerateObject())
        {
            if (!parameters.Contains(property.Name))
            {
                throw new OpsToolRejectedException($"Unknown parameter '{Shorten(property.Name)}'. Parameters: {string.Join(", ", parameters)}.");
            }
        }

        return new OpsToolArguments(root);
    }

    /// <summary>Reads a choice from a fixed list.</summary>
    /// <param name="name">The parameter.</param>
    /// <param name="choices">The allowed values.</param>
    /// <param name="fallback">The value when it is absent, or <see langword="null"/> when it is required.</param>
    /// <returns>The choice.</returns>
    public string Choice(string name, IReadOnlyCollection<string> choices, string? fallback = null)
    {
        ArgumentNullException.ThrowIfNull(choices);
        if (!_root.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return fallback ?? throw new OpsToolRejectedException($"'{name}' is required: one of {string.Join(", ", choices)}.");
        }

        var text = value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        return text is not null && choices.Contains(text)
            ? text
            : throw new OpsToolRejectedException($"'{name}' must be one of {string.Join(", ", choices)}.");
    }

    /// <summary>Reads a whole number, kept within a range.</summary>
    /// <param name="name">The parameter.</param>
    /// <param name="min">The smallest value.</param>
    /// <param name="max">The largest value.</param>
    /// <param name="fallback">The value when it is absent.</param>
    /// <returns>The number, clamped to the range.</returns>
    public int Number(string name, int min, int max, int fallback)
    {
        if (!_root.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return fallback;
        }

        double number;
        if (value.ValueKind == JsonValueKind.Number)
        {
            number = value.GetDouble();
        }
        else if (value.ValueKind != JsonValueKind.String || !double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out number))
        {
            throw new OpsToolRejectedException($"'{name}' must be a number from {min} to {max}.");
        }

        return double.IsFinite(number) ? (int)Math.Clamp(Math.Round(number), min, max) : fallback;
    }

    /// <summary>Reads a true/false value.</summary>
    /// <param name="name">The parameter.</param>
    /// <param name="fallback">The value when it is absent.</param>
    /// <returns>The value.</returns>
    public bool Flag(string name, bool fallback) =>
        _root.TryGetProperty(name, out var value) ? value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Null => fallback,
            _ => throw new OpsToolRejectedException($"'{name}' must be true or false."),
        } : fallback;

    /// <summary>Reads optional free text to filter on (letters, digits, space and <c>_ . : / -</c>, at most 80 characters).</summary>
    /// <param name="name">The parameter.</param>
    /// <returns>The text, or <see langword="null"/> when absent or empty.</returns>
    public string? Text(string name)
    {
        if (!_root.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        var text = value.ValueKind == JsonValueKind.String ? value.GetString()?.Trim(' ') : null;
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        return Kql.IsSafeText(text)
            ? text
            : throw new OpsToolRejectedException($"'{name}' may contain only letters, digits, spaces and _ . : / - (at most {Kql.MaxTextLength} characters).");
    }

    private static string Shorten(string value) => OpsText.Cell(value.Length > 40 ? value[..40] : value);
}
