using System.Globalization;
using System.Text;
using System.Text.Json;

namespace PhotoManager.Worker.Operations;

/// <summary>Azure Monitor metric time series, as text for the models and as values for the health tiles.</summary>
public sealed class OpsMetricSeries
{
    private const int MaxPoints = 100;
    private readonly Dictionary<string, List<(double? Average, double? Maximum, double? Total)>> _values = new(StringComparer.Ordinal);

    private OpsMetricSeries(string text) => Text = text;

    /// <summary>Gets the series as text: per metric, one line per point (time, average, maximum, total).</summary>
    public string Text { get; private set; }

    /// <summary>Reads a metrics API response.</summary>
    /// <param name="root">The response body.</param>
    /// <returns>The series.</returns>
    public static OpsMetricSeries Read(JsonElement root)
    {
        var series = new OpsMetricSeries(string.Empty);
        var builder = new StringBuilder();
        foreach (var metric in Json.Items(root, "value"))
        {
            var name = Json.Text(Json.Get(metric, "name"), "value");
            var unit = Json.Text(metric, "unit");
            var points = new List<(double?, double?, double?)>();
            builder.AppendLine(string.Create(CultureInfo.InvariantCulture, $"{name} ({unit}): time | average | maximum | total"));
            foreach (var timeseries in Json.Items(metric, "timeseries"))
            {
                foreach (var point in Json.Items(timeseries, "data").Take(MaxPoints))
                {
                    var average = Number(point, "average");
                    var maximum = Number(point, "maximum");
                    var total = Number(point, "total");
                    if (average is null && maximum is null && total is null)
                    {
                        continue;
                    }

                    points.Add((average, maximum, total));
                    builder.AppendLine(string.Create(CultureInfo.InvariantCulture, $"  {Json.Text(point, "timeStamp")} | {Format(average)} | {Format(maximum)} | {Format(total)}"));
                }
            }

            if (points.Count == 0)
            {
                builder.AppendLine("  no data");
            }

            series._values[name] = points;
        }

        series.Text = builder.ToString();
        return series;
    }

    /// <summary>Combines this series with another (metrics read with another aggregation).</summary>
    /// <param name="other">The other series.</param>
    /// <returns>This series, with the other's metrics added.</returns>
    public OpsMetricSeries Merge(OpsMetricSeries other)
    {
        ArgumentNullException.ThrowIfNull(other);
        foreach (var (name, points) in other._values)
        {
            _values[name] = points;
        }

        Text += other.Text;
        return this;
    }

    /// <summary>The largest maximum (or average) of a metric.</summary>
    /// <param name="metric">The metric name.</param>
    /// <returns>The value, or <see langword="null"/> without data.</returns>
    public double? Maximum(string metric) =>
        _values.TryGetValue(metric, out var points) && points.Count > 0 ? points.Max(p => p.Maximum ?? p.Average ?? 0) : null;

    /// <summary>The last average (or maximum) of a metric.</summary>
    /// <param name="metric">The metric name.</param>
    /// <returns>The value, or <see langword="null"/> without data.</returns>
    public double? Last(string metric) =>
        _values.TryGetValue(metric, out var points) && points.Count > 0 ? points[^1].Average ?? points[^1].Maximum : null;

    private static double? Number(JsonElement point, string property)
    {
        var value = Json.Get(point, property);
        return value.ValueKind == JsonValueKind.Number ? value.GetDouble() : null;
    }

    private static string Format(double? value) => value is { } v ? v.ToString("0.##", CultureInfo.InvariantCulture) : "-";
}
