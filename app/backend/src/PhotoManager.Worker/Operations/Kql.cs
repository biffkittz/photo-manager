using System.Globalization;
using System.Text.RegularExpressions;

namespace PhotoManager.Worker.Operations;

/// <summary>
/// Builds the values the agent's KQL templates embed. Text a model chose is accepted only from a narrow character set
/// (letters, digits, space and <c>_ . : / -</c>), so it can never close a string literal or start a new statement; it is
/// then quoted. Numbers are formatted invariantly.
/// </summary>
public static partial class Kql
{
    /// <summary>The longest text value a template accepts.</summary>
    public const int MaxTextLength = 80;

    /// <summary>Whether a model-chosen text value is safe to embed.</summary>
    /// <param name="value">The value.</param>
    /// <returns>True when it may be passed to <see cref="Quote"/>.</returns>
    public static bool IsSafeText(string? value) => value is not null && value.Length <= MaxTextLength && SafeText().IsMatch(value);

    /// <summary>Quotes a safe text value as a KQL string literal.</summary>
    /// <param name="value">A value for which <see cref="IsSafeText"/> is true.</param>
    /// <returns>The literal, for example <c>"photo-manager-web"</c>.</returns>
    /// <exception cref="ArgumentException">The value contains characters outside the safe set.</exception>
    public static string Quote(string value) =>
        IsSafeText(value) ? $"\"{value}\"" : throw new ArgumentException("The value contains characters a KQL query does not accept here.", nameof(value));

    /// <summary>Formats a list of safe values as a KQL list, for <c>in (...)</c>.</summary>
    /// <param name="values">The values.</param>
    /// <returns>For example <c>("a", "b")</c>.</returns>
    public static string List(IEnumerable<string> values) => $"({string.Join(", ", values.Select(Quote))})";

    /// <summary>Formats a whole number invariantly.</summary>
    /// <param name="value">The number.</param>
    /// <returns>Its digits.</returns>
    public static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);

    [GeneratedRegex(@"\A[A-Za-z0-9 _.:/-]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex SafeText();
}
