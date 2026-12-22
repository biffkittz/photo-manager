using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PhotoManager.Core.Operations;
using PhotoManager.Data;

namespace PhotoManager.Worker.Operations;

/// <summary>
/// Sample telemetry for development (<c>Ops:UseFake</c>): a quiet site, plus a failing canary while a fault drill runs, so
/// the whole review (and a drill's score) can be tried locally without Azure.
/// </summary>
/// <param name="db">The app database (the running drill).</param>
/// <param name="time">Clock.</param>
public sealed class FakeOpsAzureReader(PhotoDbContext db, TimeProvider time) : IOpsAzureReader
{
    /// <inheritdoc />
    public async Task<OpsLogTable> QueryLogsAsync(OpsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var now = time.GetUtcNow();
        var drill = await db.OpsFaultDrills.AsNoTracking()
            .Where(d => d.StoppedAt == null && d.EndsAt > now && d.StartedAt <= now)
            .Select(d => (FaultScenario?)d.Scenario)
            .FirstOrDefaultAsync(cancellationToken);
        var at = now.AddMinutes(-3).ToString("O", CultureInfo.InvariantCulture);
        return query.Id switch
        {
            "requests-totals" => Table(
                ["AppRoleName", "Requests24h", "ServerErrors24h", "ClientErrors24h", "Requests1h", "ServerErrors1h", "P95Ms1h"],
                ["photo-manager-web", "1840", drill is FaultScenario.CanaryErrors or FaultScenario.CanaryExceptions ? "31" : "0", "12", "92", drill is FaultScenario.CanaryErrors or FaultScenario.CanaryExceptions ? "31" : "0", drill is FaultScenario.CanarySlow ? "6200" : "180"]),
            "requests-failing" or "tool-list-failed-requests" => drill is FaultScenario.CanaryErrors or FaultScenario.CanaryExceptions
                ? Table(["AppRoleName", "Name", "ResultCode", "Failures", "LastSeen", "SampleOperationId"], ["photo-manager-web", "GET /api/ops/canary", drill is FaultScenario.CanaryErrors ? "503" : "500", "31", at, "4bf92f3577b34da6a3ce929d0e0e4736"])
                : Table(["AppRoleName", "Name", "ResultCode", "Failures", "LastSeen", "SampleOperationId"]),
            "exceptions" or "tool-list-exceptions" => drill is FaultScenario.CanaryExceptions
                ? Table(["AppRoleName", "ExceptionType", "Count", "LastHour", "LastSeen", "Message", "Operation", "SampleOperationId"], ["photo-manager-web", "System.InvalidOperationException", "31", "31", at, "The canary's upstream check returned an invalid response.", "GET /api/ops/canary", "4bf92f3577b34da6a3ce929d0e0e4736"])
                : Table(["AppRoleName", "ExceptionType", "Count", "LastHour", "LastSeen", "Message", "Operation", "SampleOperationId"]),
            _ => Table(["Note"], ["Sample telemetry (Ops:UseFake): nothing to report."]),
        };
    }

    /// <inheritdoc />
    public Task<JsonDocument> GetAsync(string path, string apiVersion, string? query, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var json = path switch
        {
            _ when path.EndsWith("/replicas", StringComparison.Ordinal) => """{"value":[{"name":"replica-1","properties":{"containers":[{"name":"app","ready":true,"runningState":"Running","restartCount":0}]}}]}""",
            _ when path.EndsWith("/revisions", StringComparison.Ordinal) => """{"value":[{"name":"rev-1","properties":{"createdTime":"2026-11-30T12:00:00Z","active":true,"trafficWeight":100,"healthState":"Healthy","runningState":"Running","replicas":1}}]}""",
            _ when path.EndsWith("/metrics", StringComparison.Ordinal) => """{"value":[{"name":{"value":"cpu_percent"},"unit":"Percent","timeseries":[{"data":[{"timeStamp":"2026-12-01T00:00:00Z","average":12,"maximum":20}]}]},{"name":{"value":"storage_percent"},"unit":"Percent","timeseries":[{"data":[{"timeStamp":"2026-12-01T00:00:00Z","average":31,"maximum":31}]}]}]}""",
            _ when path.Contains("availabilityStatuses", StringComparison.Ordinal) => """{"properties":{"availabilityState":"Available","summary":"There aren't any known Azure platform problems affecting this resource.","reasonType":""},"value":[]}""",
            _ when path.Contains("eventtypes/management", StringComparison.Ordinal) => """{"value":[]}""",
            _ => """{"properties":{"provisioningState":"Succeeded","runningStatus":"Running","latestRevisionName":"rev-1","latestReadyRevisionName":"rev-1"}}""",
        };
        return Task.FromResult(JsonDocument.Parse(json));
    }

    private static OpsLogTable Table(IReadOnlyList<string> columns, params IReadOnlyList<string>[] rows) => new(columns, rows);
}
