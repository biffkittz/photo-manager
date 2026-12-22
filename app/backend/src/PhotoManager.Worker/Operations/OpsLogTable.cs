namespace PhotoManager.Worker.Operations;

/// <summary>The first table of a Log Analytics query result, every cell as text.</summary>
/// <param name="Columns">Column names.</param>
/// <param name="Rows">Rows, each with one cell per column (empty for null).</param>
public sealed record OpsLogTable(IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<string>> Rows)
{
    /// <summary>Gets a cell by column name.</summary>
    /// <param name="row">The row.</param>
    /// <param name="column">The column name.</param>
    /// <returns>The cell, or an empty string when the column is absent.</returns>
    public string Cell(IReadOnlyList<string> row, string column)
    {
        ArgumentNullException.ThrowIfNull(row);
        var index = -1;
        for (var i = 0; i < Columns.Count; i++)
        {
            if (string.Equals(Columns[i], column, StringComparison.Ordinal))
            {
                index = i;
                break;
            }
        }

        return index >= 0 && index < row.Count ? row[index] : string.Empty;
    }
}
