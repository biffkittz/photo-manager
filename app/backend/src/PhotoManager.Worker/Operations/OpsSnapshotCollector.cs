using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PhotoManager.Core.Domain;
using PhotoManager.Core.Operations;
using PhotoManager.Data;
using PhotoManager.Infrastructure.Configuration;
using Temporalio.Api.Enums.V1;
using Temporalio.Client;
using Temporalio.Exceptions;

namespace PhotoManager.Worker.Operations;

/// <summary>
/// The fixed, read-only queries every review starts with (docs/adr/0016-operations-agent.md), run in parallel before any
/// model is called: requests, exceptions, dependencies, platform events, the apps' revisions, the database's metrics,
/// resource health, recent changes, failed workflows and the app's own jobs. Each section becomes one piece of evidence
/// (<c>E1</c> to <c>E10</c>, in <see cref="Sections"/> order) and some health tiles.
/// </summary>
/// <param name="azure">Azure reader.</param>
/// <param name="catalog">The resources the agent may read.</param>
/// <param name="db">The app database (jobs, archive health).</param>
/// <param name="temporal">Temporal client (failed workflows).</param>
/// <param name="options">Agent settings.</param>
/// <param name="temporalOptions">Temporal settings (namespace, for links).</param>
/// <param name="time">Clock.</param>
public sealed class OpsSnapshotCollector(
    IOpsAzureReader azure,
    OpsCatalog catalog,
    PhotoDbContext db,
    ITemporalClient temporal,
    IOptions<OpsOptions> options,
    IOptions<TemporalOptions> temporalOptions,
    TimeProvider time)
{
    /// <summary>The ARM API version of Container Apps.</summary>
    internal const string ContainerAppsApi = "2024-03-01";

    /// <summary>The ARM API version of Azure Monitor metrics.</summary>
    internal const string MetricsApi = "2021-05-01";

    /// <summary>The ARM API version of Resource Health.</summary>
    internal const string ResourceHealthApi = "2020-05-01";

    /// <summary>The ARM API version of the activity log.</summary>
    internal const string ActivityLogApi = "2015-04-01";

    /// <summary>Gets the sections, in evidence order (section <c>i</c> is evidence <c>E(i+1)</c>).</summary>
    public static IReadOnlyList<string> Sections { get; } =
        ["requests", "exceptions", "dependencies", "platform", "apps", "database", "health", "changes", "workflows", "jobs"];

    private int MaxCharacters => options.Value.MaxEvidenceCharacters;

    /// <summary>The evidence ordinal of a section.</summary>
    /// <param name="section">The section.</param>
    /// <returns>Its ordinal (1-based).</returns>
    public static int OrdinalOf(string section)
    {
        var index = Sections.ToList().IndexOf(section);
        return index >= 0 ? index + 1 : throw new ArgumentOutOfRangeException(nameof(section), section, "Unknown snapshot section.");
    }

    /// <summary>Builds unavailable evidence for a section that failed through every retry, keeping its title and unknown tiles.</summary>
    /// <param name="section">One of <see cref="Sections"/>.</param>
    /// <param name="reason">Why the source failed.</param>
    /// <returns>Unavailable evidence with unknown signals for the section.</returns>
    public static OpsEvidenceDraft Unavailable(string section, string reason) =>
        OpsEvidenceDraft.Unavailable(section, Titles.GetValueOrDefault(section, section), reason, UnknownSignals(section, reason));

    /// <summary>Collects one section.</summary>
    /// <param name="section">One of <see cref="Sections"/>.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The evidence; a source that cannot be read gives evidence marked unavailable.</returns>
    /// <exception cref="OpsSourceException">A transient failure (retry later).</exception>
    public async Task<OpsEvidenceDraft> CollectAsync(string section, CancellationToken cancellationToken)
    {
        var title = Titles[section];
        try
        {
            return section switch
            {
                "requests" => await RequestsAsync(title, cancellationToken),
                "exceptions" => await ExceptionsAsync(title, cancellationToken),
                "dependencies" => await DependenciesAsync(title, cancellationToken),
                "platform" => await PlatformAsync(title, cancellationToken),
                "apps" => await AppsAsync(title, cancellationToken),
                "database" => await DatabaseAsync(title, cancellationToken),
                "health" => await HealthAsync(title, cancellationToken),
                "changes" => await ChangesAsync(title, cancellationToken),
                "workflows" => await WorkflowsAsync(title, cancellationToken),
                "jobs" => await JobsAsync(title, cancellationToken),
                _ => throw new ArgumentOutOfRangeException(nameof(section), section, "Unknown snapshot section."),
            };
        }
        catch (OpsSourceException ex) when (!ex.Transient)
        {
            return OpsEvidenceDraft.Unavailable(section, title, ex.Message, UnknownSignals(section, ex.Message));
        }
    }

    private static readonly Dictionary<string, string> Titles = new(StringComparer.Ordinal)
    {
        ["requests"] = "Requests: volume, server errors and latency per app (last hour and day)",
        ["exceptions"] = "Exceptions per app and type (last day)",
        ["dependencies"] = "Failed dependency calls per app and target (last day)",
        ["platform"] = "Container Apps platform events: restarts, probe failures, scaling (last day)",
        ["apps"] = "Container apps: revisions, replicas and restarts",
        ["database"] = "PostgreSQL metrics (last 6 hours)",
        ["health"] = "Azure Resource Health of each resource",
        ["changes"] = "Activity log of the resource group: deployments and changes (last day)",
        ["workflows"] = "Temporal workflows: failures (last day) and running workflows",
        ["jobs"] = "App jobs and data: failed maintenance jobs, uploads and downloads, archive health",
    };

    private static List<OpsSignal> UnknownSignals(string section, string reason) => section switch
    {
        "requests" => [Signal("server-errors", 1, "Server errors (1 h)", "?", OpsSignalLevel.Unknown, reason), Signal("latency", 2, "Slowest p95 (1 h)", "?", OpsSignalLevel.Unknown, reason)],
        "exceptions" => [Signal("exceptions", 3, "Exceptions (24 h)", "?", OpsSignalLevel.Unknown, reason)],
        "dependencies" => [Signal("dependencies", 4, "Failed dependency calls (24 h)", "?", OpsSignalLevel.Unknown, reason)],
        "platform" => [Signal("platform", 5, "Platform warnings (24 h)", "?", OpsSignalLevel.Unknown, reason)],
        "apps" => [Signal("restarts", 6, "Container restarts", "?", OpsSignalLevel.Unknown, reason)],
        "database" => [Signal("database-cpu", 7, "Database CPU (max, 6 h)", "?", OpsSignalLevel.Unknown, reason), Signal("database-storage", 8, "Database storage", "?", OpsSignalLevel.Unknown, reason)],
        "health" => [Signal("resource-health", 9, "Resource health", "?", OpsSignalLevel.Unknown, reason)],
        "changes" => [Signal("failed-operations", 10, "Failed Azure operations (24 h)", "?", OpsSignalLevel.Unknown, reason)],
        "workflows" => [Signal("failed-workflows", 11, "Failed workflows (24 h)", "?", OpsSignalLevel.Unknown, reason)],
        "jobs" => [Signal("failed-jobs", 12, "Failed jobs (7 days)", "?", OpsSignalLevel.Unknown, reason)],
        _ => [],
    };

    private static OpsSignal Signal(string key, int order, string label, string value, OpsSignalLevel level, string? detail = null) =>
        new(key, order, label, value, level, detail);

    private async Task<OpsEvidenceDraft> RequestsAsync(string title, CancellationToken ct)
    {
        var totalsQuery = OpsQueries.RequestTotals(catalog.RoleNames);
        var totals = await azure.QueryLogsAsync(totalsQuery, ct);
        var failing = await azure.QueryLogsAsync(OpsQueries.FailingRequests(catalog.RoleNames), ct);

        long requests = 0, errors = 0;
        double slowest = 0;
        foreach (var row in totals.Rows)
        {
            requests += OpsText.Whole(totals.Cell(row, "Requests1h"));
            errors += OpsText.Whole(totals.Cell(row, "ServerErrors1h"));
            slowest = Math.Max(slowest, OpsText.Number(totals.Cell(row, "P95Ms1h")) ?? 0);
        }

        var rate = requests == 0 ? 0 : (double)errors / requests;
        var errorLevel = errors >= 10 && rate >= 0.05 ? OpsSignalLevel.Critical
            : errors >= 3 && rate >= 0.01 ? OpsSignalLevel.Warning
            : OpsSignalLevel.Ok;
        var latencyLevel = slowest >= 5000 ? OpsSignalLevel.Critical : slowest >= 2000 ? OpsSignalLevel.Warning : OpsSignalLevel.Ok;
        var detail = $"Per app:\n{OpsText.Table(totals, MaxCharacters / 3)}\n\nOperations failing with 5xx (last day):\n{OpsText.Table(failing, MaxCharacters / 2)}";
        return new OpsEvidenceDraft("requests", title, OpsEvidenceStatus.Ok, OpsText.Bound(detail, MaxCharacters), OpsPortalLinks.LogQuery(catalog.WorkspaceResourceId, totalsQuery),
        [
            Signal("server-errors", 1, "Server errors (1 h)", OpsText.Invariant($"{rate:P1} ({errors} of {requests})"), errorLevel, "Warning at 1% (3+ errors), critical at 5% (10+ errors)."),
            Signal("latency", 2, "Slowest p95 (1 h)", OpsText.Invariant($"{slowest:N0} ms"), latencyLevel, "Warning at 2 s, critical at 5 s."),
        ]);
    }

    private async Task<OpsEvidenceDraft> ExceptionsAsync(string title, CancellationToken ct)
    {
        var query = OpsQueries.Exceptions(catalog.RoleNames);
        var table = await azure.QueryLogsAsync(query, ct);
        var day = table.Rows.Sum(r => OpsText.Whole(table.Cell(r, "Count")));
        var hour = table.Rows.Sum(r => OpsText.Whole(table.Cell(r, "LastHour")));
        var level = hour >= 50 ? OpsSignalLevel.Critical : hour >= 5 || day >= 50 ? OpsSignalLevel.Warning : OpsSignalLevel.Ok;
        return new OpsEvidenceDraft("exceptions", title, OpsEvidenceStatus.Ok, OpsText.Bound(OpsText.Table(table, MaxCharacters), MaxCharacters), OpsPortalLinks.LogQuery(catalog.WorkspaceResourceId, query),
            [Signal("exceptions", 3, "Exceptions (24 h)", OpsText.Invariant($"{day} ({hour} in the last hour)"), level, "Warning at 5 an hour or 50 a day, critical at 50 an hour.")]);
    }

    private async Task<OpsEvidenceDraft> DependenciesAsync(string title, CancellationToken ct)
    {
        var query = OpsQueries.DependencyFailures(catalog.RoleNames);
        var table = await azure.QueryLogsAsync(query, ct);
        var day = table.Rows.Sum(r => OpsText.Whole(table.Cell(r, "Failures")));
        var hour = table.Rows.Sum(r => OpsText.Whole(table.Cell(r, "LastHour")));
        var level = hour >= 50 ? OpsSignalLevel.Critical : hour >= 3 || day >= 10 ? OpsSignalLevel.Warning : OpsSignalLevel.Ok;
        return new OpsEvidenceDraft("dependencies", title, OpsEvidenceStatus.Ok, OpsText.Bound(OpsText.Table(table, MaxCharacters), MaxCharacters), OpsPortalLinks.LogQuery(catalog.WorkspaceResourceId, query),
            [Signal("dependencies", 4, "Failed dependency calls (24 h)", OpsText.Invariant($"{day} ({hour} in the last hour)"), level, "Warning at 3 an hour or 10 a day, critical at 50 an hour.")]);
    }

    private async Task<OpsEvidenceDraft> PlatformAsync(string title, CancellationToken ct)
    {
        var apps = catalog.Apps.Select(a => OpsCatalog.NameOf(a.Value)).ToList();
        var query = OpsQueries.PlatformEvents(apps);
        var table = await azure.QueryLogsAsync(query, ct);
        var warnings = table.Rows.Sum(r => OpsText.Whole(table.Cell(r, "Warnings")));
        var level = warnings >= 20 ? OpsSignalLevel.Critical : warnings >= 1 ? OpsSignalLevel.Warning : OpsSignalLevel.Ok;
        return new OpsEvidenceDraft("platform", title, OpsEvidenceStatus.Ok, OpsText.Bound(OpsText.Table(table, MaxCharacters), MaxCharacters), OpsPortalLinks.LogQuery(catalog.WorkspaceResourceId, query),
            [Signal("platform", 5, "Platform warnings (24 h)", OpsText.Invariant($"{warnings}"), level, "Warning at 1, critical at 20.")]);
    }

    private async Task<OpsEvidenceDraft> AppsAsync(string title, CancellationToken ct)
    {
        var builder = new StringBuilder();
        long restarts = 0;
        DateTimeOffset? lastDeployment = null;
        string? link = null;
        foreach (var (key, app) in catalog.Apps)
        {
            link ??= OpsPortalLinks.Resource(app.Id);
            var (text, appRestarts, newest) = await DescribeAppAsync(azure, key, app, ct);
            builder.AppendLine(text);
            restarts += appRestarts;
            if (newest is { } created && (lastDeployment is null || created > lastDeployment))
            {
                lastDeployment = created;
            }
        }

        var level = restarts >= 5 ? OpsSignalLevel.Critical : restarts >= 1 ? OpsSignalLevel.Warning : OpsSignalLevel.Ok;
        return new OpsEvidenceDraft("apps", title, OpsEvidenceStatus.Ok, OpsText.Bound(builder.ToString(), MaxCharacters), link,
        [
            Signal("restarts", 6, "Container restarts", OpsText.Invariant($"{restarts}"), level, "Restarts of the replicas running now. Warning at 1, critical at 5."),
            Signal("last-deployment", 13, "Newest revision", lastDeployment?.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture) ?? "?", OpsSignalLevel.Ok),
        ]);
    }

    /// <summary>Describes one container app: state, revisions and the restarts of its active revisions' replicas.</summary>
    /// <param name="azure">Azure reader.</param>
    /// <param name="key">The app's key.</param>
    /// <param name="app">The app.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Text, restarts and the newest revision's creation time.</returns>
    internal static async Task<(string Text, long Restarts, DateTimeOffset? Newest)> DescribeAppAsync(IOpsAzureReader azure, string key, OpsResourceOptions app, CancellationToken ct)
    {
        var builder = new StringBuilder();
        using var appDocument = await azure.GetAsync(app.Id, ContainerAppsApi, null, ct);
        var properties = Json.Get(appDocument.RootElement, "properties");
        builder.AppendLine(OpsText.Invariant($"App {key} ({OpsCatalog.NameOf(app)}): provisioning {Json.Text(properties, "provisioningState")}, running {Json.Text(properties, "runningStatus")}, latest revision {Json.Text(properties, "latestRevisionName")}, latest ready {Json.Text(properties, "latestReadyRevisionName")}"));

        using var revisions = await azure.GetAsync($"{app.Id}/revisions", ContainerAppsApi, null, ct);
        long restarts = 0;
        DateTimeOffset? newest = null;
        var list = Json.Get(revisions.RootElement, "value");
        var ordered = list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().OrderByDescending(r => Json.Text(Json.Get(r, "properties"), "createdTime"), StringComparer.Ordinal).Take(5).ToList()
            : [];
        foreach (var revision in ordered)
        {
            var name = Json.Text(revision, "name");
            var p = Json.Get(revision, "properties");
            var created = Json.Text(p, "createdTime");
            if (DateTimeOffset.TryParse(created, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var createdAt) && (newest is null || createdAt > newest))
            {
                newest = createdAt;
            }

            var active = string.Equals(Json.Text(p, "active"), "true", StringComparison.OrdinalIgnoreCase);
            builder.AppendLine(OpsText.Invariant($"  revision {name}: created {created}, active {Json.Text(p, "active")}, traffic {Json.Text(p, "trafficWeight")}%, health {Json.Text(p, "healthState")}, running {Json.Text(p, "runningState")}, replicas {Json.Text(p, "replicas")}"));
            if (!active)
            {
                continue;
            }

            using var replicas = await azure.GetAsync($"{app.Id}/revisions/{name}/replicas", ContainerAppsApi, null, ct);
            foreach (var replica in Json.Items(replicas.RootElement, "value"))
            {
                foreach (var container in Json.Items(Json.Get(replica, "properties"), "containers"))
                {
                    var count = OpsText.Whole(Json.Text(container, "restartCount"));
                    restarts += count;
                    builder.AppendLine(OpsText.Invariant($"    replica {Json.Text(replica, "name")} container {Json.Text(container, "name")}: ready {Json.Text(container, "ready")}, state {Json.Text(container, "runningState")}, restarts {count}"));
                }
            }
        }

        return (builder.ToString(), restarts, newest);
    }

    private async Task<OpsEvidenceDraft> DatabaseAsync(string title, CancellationToken ct)
    {
        var databases = catalog.Resources.Where(r => r.Value.Kind == OpsResourceKind.PostgresFlexibleServer).OrderBy(r => r.Key, StringComparer.Ordinal).ToList();
        if (databases.Count == 0)
        {
            return OpsEvidenceDraft.Unavailable("database", title, "No database is configured.", UnknownSignals("database", "No database is configured."));
        }

        var builder = new StringBuilder();
        double cpu = 0;
        double? storage = null;
        foreach (var (key, database) in databases)
        {
            var series = await OpsMetrics.ReadAsync(azure, database, ["cpu_percent", "memory_percent", "storage_percent", "active_connections", "connections_failed"], TimeSpan.FromHours(6), time.GetUtcNow(), ct);
            builder.AppendLine(OpsText.Invariant($"Database {key} ({OpsCatalog.NameOf(database)}), 15-minute points:"));
            builder.AppendLine(series.Text);
            cpu = Math.Max(cpu, series.Maximum("cpu_percent") ?? 0);
            storage = series.Last("storage_percent") ?? storage;
        }

        var cpuLevel = cpu >= 95 ? OpsSignalLevel.Critical : cpu >= 80 ? OpsSignalLevel.Warning : OpsSignalLevel.Ok;
        var storageLevel = storage is null ? OpsSignalLevel.Unknown : storage >= 90 ? OpsSignalLevel.Critical : storage >= 80 ? OpsSignalLevel.Warning : OpsSignalLevel.Ok;
        return new OpsEvidenceDraft("database", title, OpsEvidenceStatus.Ok, OpsText.Bound(builder.ToString(), MaxCharacters), OpsPortalLinks.Resource(databases[0].Value.Id),
        [
            Signal("database-cpu", 7, "Database CPU (max, 6 h)", OpsText.Invariant($"{cpu:N0}%"), cpuLevel, "Warning at 80%, critical at 95%."),
            Signal("database-storage", 8, "Database storage", storage is { } s ? OpsText.Invariant($"{s:N0}%") : "?", storageLevel, "Warning at 80%, critical at 90%."),
        ]);
    }

    private async Task<OpsEvidenceDraft> HealthAsync(string title, CancellationToken ct)
    {
        var builder = new StringBuilder();
        var unavailable = 0;
        var degraded = 0;
        var unknown = 0;
        foreach (var (key, resource) in catalog.Resources.OrderBy(r => r.Key, StringComparer.Ordinal))
        {
            try
            {
                using var document = await azure.GetAsync($"{resource.Id}/providers/Microsoft.ResourceHealth/availabilityStatuses/current", ResourceHealthApi, null, ct);
                var p = Json.Get(document.RootElement, "properties");
                var state = Json.Text(p, "availabilityState");
                switch (state)
                {
                    case "Unavailable": unavailable++; break;
                    case "Degraded": degraded++; break;
                    case "Available": break;
                    default: unknown++; break;
                }

                builder.AppendLine(OpsText.Invariant($"{key} ({OpsCatalog.NameOf(resource)}): {state}; {Json.Text(p, "summary")} {Json.Text(p, "reasonType")} since {Json.Text(p, "occuredTime")}"));
            }
            catch (OpsSourceException ex) when (!ex.Transient)
            {
                unknown++;
                builder.AppendLine(OpsText.Invariant($"{key}: unavailable ({ex.Message})"));
            }
        }

        var level = unavailable > 0 ? OpsSignalLevel.Critical : degraded > 0 ? OpsSignalLevel.Warning : unknown > 0 ? OpsSignalLevel.Unknown : OpsSignalLevel.Ok;
        var value = unavailable + degraded + unknown == 0
            ? "All available"
            : OpsText.Invariant($"{unavailable} unavailable, {degraded} degraded, {unknown} unknown");
        return new OpsEvidenceDraft("health", title, OpsEvidenceStatus.Ok, OpsText.Bound(builder.ToString(), MaxCharacters), null,
            [Signal("resource-health", 9, "Resource health", value, level)]);
    }

    private async Task<OpsEvidenceDraft> ChangesAsync(string title, CancellationToken ct)
    {
        var (text, failed) = await ActivityLogAsync(azure, catalog, time.GetUtcNow(), TimeSpan.FromDays(1), failuresOnly: false, MaxCharacters, ct);
        var level = failed > 0 ? OpsSignalLevel.Warning : OpsSignalLevel.Ok;
        return new OpsEvidenceDraft("changes", title, OpsEvidenceStatus.Ok, text, null,
            [Signal("failed-operations", 10, "Failed Azure operations (24 h)", OpsText.Invariant($"{failed}"), level, "Warning at 1.")]);
    }

    /// <summary>Reads the resource group's activity log (writes, deletes and actions; newest first).</summary>
    /// <param name="azure">Azure reader.</param>
    /// <param name="catalog">The configured resources.</param>
    /// <param name="now">The current time.</param>
    /// <param name="span">How far back.</param>
    /// <param name="failuresOnly">True to list failed operations only.</param>
    /// <param name="maxCharacters">The longest result.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The text and the number of failed operations.</returns>
    internal static async Task<(string Text, int Failed)> ActivityLogAsync(IOpsAzureReader azure, OpsCatalog catalog, DateTimeOffset now, TimeSpan span, bool failuresOnly, int maxCharacters, CancellationToken ct)
    {
        if (!Kql.IsSafeText(catalog.ResourceGroup) || string.IsNullOrEmpty(catalog.ResourceGroup) || !Guid.TryParse(catalog.SubscriptionId, out var subscription))
        {
            throw new OpsSourceException("The subscription or resource group is not configured.", transient: false);
        }

        var filter = $"eventTimestamp ge '{now - span:yyyy-MM-ddTHH:mm:ssZ}' and eventTimestamp le '{now:yyyy-MM-ddTHH:mm:ssZ}' and resourceGroupName eq '{catalog.ResourceGroup}'";
        var select = "eventTimestamp,operationName,status,resourceId,level,caller";
        using var document = await azure.GetAsync(
            $"/subscriptions/{subscription:D}/providers/Microsoft.Insights/eventtypes/management/values",
            ActivityLogApi,
            $"$filter={Uri.EscapeDataString(filter)}&$select={Uri.EscapeDataString(select)}",
            ct);

        var builder = new StringBuilder();
        var failed = 0;
        var shown = 0;
        var events = Json.Items(document.RootElement, "value")
            .OrderByDescending(e => Json.Text(e, "eventTimestamp"), StringComparer.Ordinal)
            .ToList();
        foreach (var e in events)
        {
            var status = Json.Text(Json.Get(e, "status"), "value");
            var isFailure = string.Equals(status, "Failed", StringComparison.OrdinalIgnoreCase);
            failed += isFailure ? 1 : 0;
            if ((failuresOnly && !isFailure) || shown >= 40)
            {
                continue;
            }

            var resource = Json.Text(e, "resourceId");
            var shortResource = string.Join('/', resource.Split('/', StringSplitOptions.RemoveEmptyEntries).TakeLast(2));
            builder.AppendLine(OpsText.Invariant($"{Json.Text(e, "eventTimestamp")} {status} {Json.Text(Json.Get(e, "operationName"), "localizedValue")} on {shortResource} by {Json.Text(e, "caller")} ({Json.Text(e, "level")})"));
            shown++;
        }

        builder.Append(OpsText.Invariant($"({events.Count} events, {failed} failed)"));
        return (OpsText.Bound(builder.ToString(), maxCharacters), failed);
    }

    private async Task<OpsEvidenceDraft> WorkflowsAsync(string title, CancellationToken ct)
    {
        var (text, failed) = await FailedWorkflowsAsync(temporal, time.GetUtcNow(), TimeSpan.FromDays(1), null, MaxCharacters, ct);
        var running = await RunningWorkflowsAsync(ct);
        var level = failed >= 20 ? OpsSignalLevel.Critical : failed >= 1 ? OpsSignalLevel.Warning : OpsSignalLevel.Ok;
        return new OpsEvidenceDraft("workflows", title, OpsEvidenceStatus.Ok, OpsText.Bound($"{text}\n\nRunning now:\n{running}", MaxCharacters), OpsPortalLinks.TemporalWorkflows(temporalOptions.Value.Namespace),
            [Signal("failed-workflows", 11, "Failed workflows (24 h)", OpsText.Invariant($"{failed}"), level, "Failed, timed out or terminated. Warning at 1, critical at 20.")]);
    }

    /// <summary>Lists workflows that failed, timed out or were terminated, by type, with the latest failures' causes.</summary>
    /// <param name="temporal">Temporal client.</param>
    /// <param name="now">The current time.</param>
    /// <param name="span">How far back.</param>
    /// <param name="workflowType">A workflow type to keep to, or <see langword="null"/>.</param>
    /// <param name="maxCharacters">The longest result.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The text and the number of failures.</returns>
    internal static async Task<(string Text, int Failed)> FailedWorkflowsAsync(ITemporalClient temporal, DateTimeOffset now, TimeSpan span, string? workflowType, int maxCharacters, CancellationToken ct)
    {
        var query = $"CloseTime > '{now - span:yyyy-MM-ddTHH:mm:ssZ}' AND (ExecutionStatus = 'Failed' OR ExecutionStatus = 'TimedOut' OR ExecutionStatus = 'Terminated')"
            + (workflowType is null ? string.Empty : $" AND WorkflowType = '{workflowType}'");
        var failures = new List<WorkflowExecution>();
        try
        {
            await foreach (var execution in temporal.ListWorkflowsAsync(query, new WorkflowListOptions { Limit = 200, Rpc = new RpcOptions { CancellationToken = ct } }).WithCancellation(ct))
            {
                failures.Add(execution);
            }
        }
        catch (RpcException ex)
        {
            throw new OpsSourceException($"Temporal could not list workflows ({ex.Code}).", ex, transient: ex.Code is RpcException.StatusCode.Unavailable or RpcException.StatusCode.DeadlineExceeded or RpcException.StatusCode.ResourceExhausted);
        }

        var builder = new StringBuilder();
        foreach (var group in failures.GroupBy(f => (f.WorkflowType, f.Status)).OrderByDescending(g => g.Count()))
        {
            builder.AppendLine(OpsText.Invariant($"{group.Key.WorkflowType}: {group.Count()} {Status(group.Key.Status)}, last at {group.Max(f => f.CloseTime):yyyy-MM-ddTHH:mm:ssZ}"));
        }

        if (failures.Count == 0)
        {
            builder.AppendLine("No workflow failed, timed out or was terminated.");
        }

        // The causes of the latest few: the failure message of each run (redacted).
        foreach (var execution in failures.OrderByDescending(f => f.CloseTime).Take(5))
        {
            builder.AppendLine(OpsText.Invariant($"Latest: {execution.WorkflowType} {execution.Id} closed {execution.CloseTime:yyyy-MM-ddTHH:mm:ssZ}: {await CauseAsync(temporal, execution, ct)}"));
        }

        builder.Append(OpsText.Invariant($"({failures.Count} failures{(failures.Count >= 200 ? " or more" : string.Empty)})"));
        return (OpsText.Bound(builder.ToString(), maxCharacters), failures.Count);
    }

    private static string Status(WorkflowExecutionStatus status) => status switch
    {
        WorkflowExecutionStatus.Failed => "failed",
        WorkflowExecutionStatus.TimedOut => "timed out",
        WorkflowExecutionStatus.Terminated => "terminated",
        _ => status.ToString(),
    };

    private static async Task<string> CauseAsync(ITemporalClient temporal, WorkflowExecution execution, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            await temporal.GetWorkflowHandle(execution.Id, execution.RunId).GetResultAsync(rpcOptions: new RpcOptions { CancellationToken = timeout.Token });
            return "no failure recorded";
        }
        catch (WorkflowFailedException ex)
        {
            var cause = ex.InnerException;
            var messages = new List<string>();
            while (cause is not null && messages.Count < 4)
            {
                messages.Add($"{cause.GetType().Name}: {cause.Message}");
                cause = cause.InnerException;
            }

            return OpsText.Cell(string.Join(" <- ", messages));
        }
        catch (Exception ex) when (ex is RpcException or OperationCanceledException)
        {
            return "cause unavailable";
        }
    }

    private async Task<string> RunningWorkflowsAsync(CancellationToken ct)
    {
        var running = new List<WorkflowExecution>();
        try
        {
            await foreach (var execution in temporal.ListWorkflowsAsync("ExecutionStatus = 'Running'", new WorkflowListOptions { Limit = 200, Rpc = new RpcOptions { CancellationToken = ct } }).WithCancellation(ct))
            {
                running.Add(execution);
            }
        }
        catch (RpcException ex)
        {
            return OpsText.Invariant($"unavailable ({ex.Code})");
        }

        if (running.Count == 0)
        {
            return "None.";
        }

        var now = time.GetUtcNow();
        var builder = new StringBuilder();
        foreach (var group in running.GroupBy(r => r.WorkflowType).OrderByDescending(g => g.Count()))
        {
            var oldest = group.Min(r => r.StartTime);
            builder.AppendLine(OpsText.Invariant($"{group.Key}: {group.Count()} running, oldest started {oldest:yyyy-MM-ddTHH:mm:ssZ} ({(now - oldest).TotalHours:N1} h ago)"));
        }

        return builder.ToString();
    }

    private async Task<OpsEvidenceDraft> JobsAsync(string title, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var week = now.AddDays(-7);
        var day = now.AddDays(-1);
        var builder = new StringBuilder();

        var failedJobs = await db.Jobs.AsNoTracking()
            .Where(j => j.Status == JobStatus.Failed && j.CompletedAt > week)
            .OrderByDescending(j => j.CompletedAt)
            .Take(10)
            .Select(j => new { j.Kind, j.CompletedAt, j.Summary })
            .ToListAsync(ct);
        var runningJobs = await db.Jobs.AsNoTracking()
            .Where(j => j.Status == JobStatus.Running || j.Status == JobStatus.Queued)
            .Select(j => new { j.Kind, j.Status, j.StartedAt, j.CreatedAt })
            .ToListAsync(ct);
        builder.AppendLine(OpsText.Invariant($"Maintenance jobs failed in the last 7 days: {failedJobs.Count}"));
        foreach (var job in failedJobs)
        {
            builder.AppendLine(OpsText.Invariant($"  {job.Kind} failed {job.CompletedAt:yyyy-MM-ddTHH:mm:ssZ}: {OpsText.Cell(job.Summary ?? string.Empty)}"));
        }

        builder.AppendLine(OpsText.Invariant($"Maintenance jobs queued or running: {runningJobs.Count}"));
        foreach (var job in runningJobs)
        {
            builder.AppendLine(OpsText.Invariant($"  {job.Kind} {job.Status} since {job.StartedAt ?? job.CreatedAt:yyyy-MM-ddTHH:mm:ssZ}"));
        }

        var failedUploads = await db.Photos.CountAsync(p => p.Status == PhotoStatus.Failed && p.UpdatedAt > week, ct);
        var stuckUploads = await db.Photos.CountAsync(p => p.Status == PhotoStatus.Processing && p.UpdatedAt < now.AddHours(-1), ct);
        var pendingRenditions = await db.Photos.CountAsync(p => p.Status == PhotoStatus.Ready && p.RenditionState == ProcessingState.Pending && p.UpdatedAt < now.AddHours(-1), ct);
        var failedDownloads = await db.Downloads.CountAsync(d => d.Status == DownloadStatus.Failed && d.UpdatedAt > day, ct);
        builder.AppendLine(OpsText.Invariant($"Uploads failed in the last 7 days: {failedUploads}; uploads processing for over an hour: {stuckUploads}"));
        builder.AppendLine(OpsText.Invariant($"Library photos waiting over an hour for thumbnails: {pendingRenditions}"));
        builder.AppendLine(OpsText.Invariant($"Downloads failed in the last day: {failedDownloads}"));

        var problems = await db.ArchiveChecks.AsNoTracking()
            .Where(c => c.CheckedAt != null && c.Result != ArchiveCheckResult.Intact)
            .GroupBy(c => c.Result)
            .Select(g => new { Result = g.Key, Count = g.Count() })
            .ToListAsync(ct);
        var lastCheck = await db.ArchiveChecks.MaxAsync(c => c.CheckedAt, ct);
        var archiveProblems = problems.Sum(p => p.Count);
        builder.AppendLine(OpsText.Invariant($"Archive health: {archiveProblems} originals with a problem ({string.Join(", ", problems.Select(p => $"{p.Count} {p.Result}"))}); last check {lastCheck:yyyy-MM-ddTHH:mm:ssZ}"));

        var jobLevel = failedJobs.Count >= 1 ? OpsSignalLevel.Warning : OpsSignalLevel.Ok;
        var archiveLevel = archiveProblems >= 1 ? OpsSignalLevel.Warning : OpsSignalLevel.Ok;
        return new OpsEvidenceDraft("jobs", title, OpsEvidenceStatus.Ok, OpsText.Bound(builder.ToString(), MaxCharacters), null,
        [
            Signal("failed-jobs", 12, "Failed jobs (7 days)", OpsText.Invariant($"{failedJobs.Count}"), jobLevel, "Maintenance jobs (Actions page). Warning at 1."),
            Signal("archive-problems", 14, "Archive problems", OpsText.Invariant($"{archiveProblems}"), archiveLevel, "Originals the archive health check found missing, unreadable or changed."),
        ]);
    }
}
