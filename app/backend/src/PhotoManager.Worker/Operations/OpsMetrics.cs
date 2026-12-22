using System.Text.Json;

namespace PhotoManager.Worker.Operations;

/// <summary>
/// The Azure Monitor metrics the agent may read per kind of resource, each with an aggregation it supports. Requests are
/// grouped by aggregation, because a metrics request asks every metric for the same aggregations.
/// </summary>
public static class OpsMetrics
{
    private static readonly Dictionary<OpsResourceKind, Dictionary<string, string>> Allowed = new()
    {
        [OpsResourceKind.ContainerApp] = new(StringComparer.Ordinal)
        {
            ["Requests"] = "Total",
            ["RestartCount"] = "Maximum",
            ["UsageNanoCores"] = "Average,Maximum",
            ["WorkingSetBytes"] = "Average,Maximum",
            ["Replicas"] = "Maximum",
        },
        [OpsResourceKind.PostgresFlexibleServer] = new(StringComparer.Ordinal)
        {
            ["cpu_percent"] = "Average,Maximum",
            ["memory_percent"] = "Average,Maximum",
            ["storage_percent"] = "Average,Maximum",
            ["active_connections"] = "Average,Maximum",
            ["connections_failed"] = "Total",
            ["network_bytes_egress"] = "Total",
        },
        [OpsResourceKind.KeyVault] = new(StringComparer.Ordinal)
        {
            ["Availability"] = "Average",
            ["ServiceApiLatency"] = "Average",
            ["SaturationShoebox"] = "Average",
        },
        [OpsResourceKind.StorageAccount] = new(StringComparer.Ordinal)
        {
            ["Availability"] = "Average",
            ["Transactions"] = "Total",
            ["SuccessE2ELatency"] = "Average",
            ["UsedCapacity"] = "Average",
        },
    };

    /// <summary>The metrics a kind of resource allows.</summary>
    /// <param name="kind">The kind.</param>
    /// <returns>Their names.</returns>
    public static IReadOnlyList<string> For(OpsResourceKind kind) => Allowed[kind].Keys.ToList();

    /// <summary>Reads metrics of a resource over a span ending now.</summary>
    /// <param name="azure">Azure reader.</param>
    /// <param name="resource">The resource.</param>
    /// <param name="metrics">Metric names (each allowed for its kind).</param>
    /// <param name="span">How far back.</param>
    /// <param name="now">The current time.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The series of all of them.</returns>
    public static async Task<OpsMetricSeries> ReadAsync(IOpsAzureReader azure, OpsResourceOptions resource, IReadOnlyList<string> metrics, TimeSpan span, DateTimeOffset now, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(azure);
        ArgumentNullException.ThrowIfNull(resource);
        var allowed = Allowed[resource.Kind];
        var interval = span <= TimeSpan.FromHours(2) ? "PT5M" : span <= TimeSpan.FromHours(6) ? "PT15M" : span <= TimeSpan.FromHours(24) ? "PT30M" : "PT1H";
        var timespan = Uri.EscapeDataString($"{(now - span).UtcDateTime:yyyy-MM-ddTHH:mm:ssZ}/{now.UtcDateTime:yyyy-MM-ddTHH:mm:ssZ}");
        OpsMetricSeries? result = null;
        foreach (var group in metrics.Where(allowed.ContainsKey).GroupBy(m => allowed[m], StringComparer.Ordinal))
        {
            var query = $"metricnames={Uri.EscapeDataString(string.Join(',', group))}&timespan={timespan}&interval={interval}&aggregation={group.Key}";
            using var document = await azure.GetAsync($"{resource.Id}/providers/Microsoft.Insights/metrics", OpsSnapshotCollector.MetricsApi, query, ct).ConfigureAwait(false);
            var series = OpsMetricSeries.Read(document.RootElement);
            result = result is null ? series : result.Merge(series);
        }

        return result ?? OpsMetricSeries.Read(JsonElement.Parse("{}"));
    }
}
