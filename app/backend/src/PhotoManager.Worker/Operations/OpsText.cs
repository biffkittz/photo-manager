using System.Globalization;
using System.Text;
using PhotoManager.Core.Operations;

namespace PhotoManager.Worker.Operations;

/// <summary>Formats query results as compact, redacted text for the models and the Operations page.</summary>
public static class OpsText
{
    private const int MaxCell = 300;

    /// <summary>Formats a log table: a header line, then one line per row, cells separated by <c> | </c>.</summary>
    /// <param name="table">The table.</param>
    /// <param name="maxCharacters">The longest result; rows that do not fit are counted, not shown.</param>
    /// <returns>The text (redacted).</returns>
    public static string Table(OpsLogTable table, int maxCharacters)
    {
        ArgumentNullException.ThrowIfNull(table);
        if (table.Rows.Count == 0)
        {
            return "No rows.";
        }

        var builder = new StringBuilder();
        builder.AppendLine(string.Join(" | ", table.Columns));
        var shown = 0;
        foreach (var row in table.Rows)
        {
            var line = string.Join(" | ", row.Select(Cell));
            if (builder.Length + line.Length + 60 > maxCharacters)
            {
                break;
            }

            builder.AppendLine(line);
            shown++;
        }

        builder.Append(shown == table.Rows.Count
            ? Invariant($"({shown} rows)")
            : Invariant($"({shown} of {table.Rows.Count} rows shown; the rest did not fit)"));
        return builder.ToString();
    }

    /// <summary>Redacts a piece of text and cuts it to a length, saying so when it was cut.</summary>
    /// <param name="text">The text.</param>
    /// <param name="maxCharacters">The longest result.</param>
    /// <returns>The text.</returns>
    public static string Bound(string text, int maxCharacters)
    {
        var redacted = OpsRedactor.Redact(text);
        return redacted.Length <= maxCharacters
            ? redacted
            : string.Concat(redacted.AsSpan(0, Math.Max(0, maxCharacters - 40)), "\n(cut short: the result was too long)");
    }

    /// <summary>Formats a value of a log cell: redacted, one line, at most a few hundred characters.</summary>
    /// <param name="value">The cell.</param>
    /// <returns>The text.</returns>
    public static string Cell(string value) => OpsReportParser.Clean(value, MaxCell, singleLine: true);

    /// <summary>Formats an invariant string.</summary>
    /// <param name="value">The interpolated string.</param>
    /// <returns>The text.</returns>
    public static string Invariant(FormattableString value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>Parses a whole number from a log cell (0 when empty or not a number).</summary>
    /// <param name="value">The cell.</param>
    /// <returns>The number.</returns>
    public static long Whole(string value) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? (long)Math.Round(number) : 0;

    /// <summary>Parses a number from a log cell (null when empty or not a number).</summary>
    /// <param name="value">The cell.</param>
    /// <returns>The number.</returns>
    public static double? Number(string value) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : null;
}
