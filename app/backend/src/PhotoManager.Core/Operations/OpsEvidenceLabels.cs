using System.Globalization;

namespace PhotoManager.Core.Operations;

/// <summary>
/// How a review's evidence is named for the models and on the Operations page: <c>E1</c>, <c>E2</c>, ... by ordinal. Models
/// cite evidence by these labels; a citation of a label the review does not have is ignored.
/// </summary>
public static class OpsEvidenceLabels
{
    /// <summary>Formats an ordinal as a label.</summary>
    /// <param name="ordinal">The evidence ordinal (1-based).</param>
    /// <returns>For example <c>E7</c>.</returns>
    public static string Format(int ordinal) => string.Create(CultureInfo.InvariantCulture, $"E{ordinal}");

    /// <summary>Parses a label a model wrote (<c>E7</c>, <c>e7</c> or <c>7</c>).</summary>
    /// <param name="label">The label.</param>
    /// <param name="ordinal">The ordinal.</param>
    /// <returns>True when the label is well formed.</returns>
    public static bool TryParse(string? label, out int ordinal)
    {
        ordinal = 0;
        var text = label?.Trim() ?? string.Empty;
        if (text.StartsWith('E') || text.StartsWith('e'))
        {
            text = text[1..];
        }

        return text.Length is > 0 and <= 6
            && text.All(char.IsAsciiDigit)
            && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out ordinal)
            && ordinal > 0;
    }
}
