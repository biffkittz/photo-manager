using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PhotoManager.Core.Operations;
using PhotoManager.Data;
using PhotoManager.Infrastructure.Configuration;
using Temporalio.Client;

namespace PhotoManager.Worker.Operations;

/// <summary>
/// The read-only tools the models may call for more evidence (docs/adr/0016-operations-agent.md). Each one runs a fixed
/// query template or Resource Manager read with validated arguments: a model chooses among configured resources and
/// fixed options, and may add a short filter text from a narrow character set, but never writes a query or a URL. Results
/// are redacted and bounded like the snapshot's.
/// </summary>
/// <param name="azure">Azure reader.</param>
/// <param name="catalog">The resources the agent may read.</param>
/// <param name="db">The app database (jobs).</param>
/// <param name="temporal">Temporal client (failed workflows).</param>
/// <param name="options">Agent settings.</param>
/// <param name="temporalOptions">Temporal settings (namespace, for links).</param>
/// <param name="time">Clock.</param>
public sealed partial class OpsToolbox(
    IOpsAzureReader azure,
    OpsCatalog catalog,
    PhotoDbContext db,
    ITemporalClient temporal,
    IOptions<OpsOptions> options,
    IOptions<TemporalOptions> temporalOptions,
    TimeProvider time)
{
    private const string All = "all";
    private static readonly string[] Severities = ["verbose", "information", "warning", "error", "critical"];

    private int MaxCharacters => options.Value.MaxEvidenceCharacters;

    private List<string> AppKeys => catalog.Apps.Select(a => a.Key).ToList();

    private List<string> ResourceKeys => catalog.Resources.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();

    /// <summary>Gets the tools, with the configured apps and resources as the choices of their arguments.</summary>
    /// <returns>The tool specifications.</returns>
    public IReadOnlyList<OpsToolSpec> Specs()
    {
        var apps = AppKeys;
        var appsOrAll = apps.Append(All).ToList();
        var resources = ResourceKeys;
        return
        [
            Spec("search_logs", "Log lines (Application Insights traces) of one app at or above a severity, newest first, at most 40.",
                ("app", Choice(apps, "The app.")),
                ("minutes", Integer("How far back, 5 to 1440. Default 60.")),
                ("min_severity", Choice(Severities, "The lowest severity. Default warning.")),
                ("contains", Filter("Only lines containing this text."))),
            Spec("list_exceptions", "Exceptions grouped by type, message and operation, with a sample operation id for trace_operation.",
                ("app", Choice(appsOrAll, "The app, or all. Default all.")),
                ("minutes", Integer("How far back, 5 to 10080. Default 1440.")),
                ("type_contains", Filter("Only exception types containing this text."))),
            Spec("list_failed_requests", "Requests answered with 5xx (or 4xx too) grouped by operation and status, with p95 latency and a sample operation id.",
                ("app", Choice(appsOrAll, "The app, or all. Default all.")),
                ("minutes", Integer("How far back, 5 to 10080. Default 1440.")),
                ("path_contains", Filter("Only operations whose name (method and route) contains this text.")),
                ("include_client_errors", Boolean("Include 4xx answers. Default false."))),
            Spec("list_dependency_failures", "Failed outgoing calls (database, Temporal, storage, Gemini, Wasabi) grouped by type and target.",
                ("app", Choice(appsOrAll, "The app, or all. Default all.")),
                ("minutes", Integer("How far back, 5 to 10080. Default 1440.")),
                ("target_contains", Filter("Only targets containing this text."))),
            Spec("trace_operation", "Everything recorded for one operation (request, dependencies, exceptions, log lines) in order, from the last 7 days.",
                ("operation_id", Filter("The 32-character operation id from another result.")), Required("operation_id")),
            Spec("container_logs", "What one app's process wrote to its console, newest first, at most 40 lines (shows crashes before telemetry starts).",
                ("app", Choice(apps, "The app.")),
                ("minutes", Integer("How far back, 5 to 1440. Default 60.")),
                ("contains", Filter("Only lines containing this text."))),
            Spec("platform_events", "Container Apps platform events of one app: restarts, probe failures, scaling, image pulls.",
                ("app", Choice(apps, "The app.")),
                ("minutes", Integer("How far back, 5 to 10080. Default 1440."))),
            Spec("get_metric", "An Azure Monitor metric of one resource over time. Metrics per kind: " + MetricHelp(),
                ("resource", Choice(resources, "The resource.")),
                ("metric", Filter("The metric name.")),
                ("hours", Integer("How far back, 1 to 72. Default 6.")), Required("resource", "metric")),
            Spec("list_revisions", "One app's revisions (deployments): state, traffic, replicas and restart counts.",
                ("app", Choice(apps, "The app.")), Required("app")),
            Spec("resource_health", "Azure Resource Health of one resource: its current state and recent history.",
                ("resource", Choice(resources, "The resource.")), Required("resource")),
            Spec("activity_log", "The resource group's activity log (deployments, configuration and role changes), newest first.",
                ("hours", Integer("How far back, 1 to 168. Default 24.")),
                ("failures_only", Boolean("Only failed operations. Default false."))),
            Spec("failed_workflows", "Temporal workflows that failed, timed out or were terminated, by type, with the latest causes.",
                ("hours", Integer("How far back, 1 to 168. Default 24.")),
                ("workflow_type", Filter("Only this workflow type."))),
            Spec("recent_jobs", "The app's maintenance jobs (re-index, backfills, archive checks) with their outcome.",
                ("days", Integer("How far back, 1 to 30. Default 7."))),
        ];
    }

    /// <summary>Runs a tool call.</summary>
    /// <param name="name">The tool, as the model wrote it.</param>
    /// <param name="argumentsJson">The arguments, as the model wrote them.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The evidence: the result, or why the call was refused or its source unavailable.</returns>
    /// <exception cref="OpsSourceException">A transient failure (retry later).</exception>
    public async Task<OpsEvidenceDraft> RunAsync(string name, string argumentsJson, CancellationToken cancellationToken)
    {
        var source = OpsText.Cell(name.Length > 60 ? name[..60] : name);
        var spec = Specs().FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.Ordinal));
        if (spec is null)
        {
            return OpsEvidenceDraft.Rejected(source, $"There is no tool '{source}'. Tools: {string.Join(", ", Specs().Select(s => s.Name))}.");
        }

        try
        {
            var parameters = JsonNode.Parse(spec.ParametersSchema)!["properties"]!.AsObject().Select(p => p.Key).ToList();
            var args = OpsToolArguments.Parse(argumentsJson, parameters);
            return name switch
            {
                "search_logs" => await SearchLogsAsync(args, cancellationToken),
                "list_exceptions" => await LogsAsync(name, "Exceptions", OpsQueries.ExceptionDetails(Roles(args), Minutes(args, 1440, 10080), args.Text("type_contains")), cancellationToken),
                "list_failed_requests" => await LogsAsync(name, "Failed requests", OpsQueries.FailedRequestDetails(Roles(args), Minutes(args, 1440, 10080), args.Text("path_contains"), args.Flag("include_client_errors", fallback: false)), cancellationToken),
                "list_dependency_failures" => await LogsAsync(name, "Failed dependency calls", OpsQueries.DependencyDetails(Roles(args), Minutes(args, 1440, 10080), args.Text("target_contains")), cancellationToken),
                "trace_operation" => await LogsAsync(name, "One operation", OpsQueries.Operation(catalog.RoleNames, OperationId(args)), cancellationToken),
                "container_logs" => await LogsAsync(name, "Console output", OpsQueries.ConsoleLogs(AppName(args), Minutes(args, 60, 1440), args.Text("contains")), cancellationToken),
                "platform_events" => await LogsAsync(name, "Platform events", OpsQueries.AppPlatformEvents(AppName(args), Minutes(args, 1440, 10080)), cancellationToken),
                "get_metric" => await MetricAsync(args, cancellationToken),
                "list_revisions" => await RevisionsAsync(args, cancellationToken),
                "resource_health" => await ResourceHealthAsync(args, cancellationToken),
                "activity_log" => await ActivityLogAsync(args, cancellationToken),
                "failed_workflows" => await FailedWorkflowsAsync(args, cancellationToken),
                "recent_jobs" => await RecentJobsAsync(args, cancellationToken),
                _ => OpsEvidenceDraft.Rejected(source, "This tool is not available."),
            };
        }
        catch (OpsToolRejectedException ex)
        {
            return OpsEvidenceDraft.Rejected(source, ex.Message);
        }
        catch (OpsSourceException ex) when (!ex.Transient)
        {
            return OpsEvidenceDraft.Unavailable(source, Title(source), ex.Message);
        }
    }

    private static OpsToolSpec Spec(string name, string description, params (string Name, JsonObject Schema)[] parameters) =>
        Spec(name, description, parameters, []);

    private static OpsToolSpec Spec(string name, string description, (string Name, JsonObject Schema) p1, string[] required) =>
        Spec(name, description, [p1], required);

    private static OpsToolSpec Spec(string name, string description, (string Name, JsonObject Schema) p1, (string Name, JsonObject Schema) p2, (string Name, JsonObject Schema) p3, string[] required) =>
        Spec(name, description, [p1, p2, p3], required);

    private static OpsToolSpec Spec(string name, string description, (string Name, JsonObject Schema)[] parameters, string[] required)
    {
        var properties = new JsonObject();
        foreach (var (parameter, schema) in parameters)
        {
            properties[parameter] = schema;
        }

        // Parameters with a default are optional; "app" is required wherever it has no "all".
        var requiredNames = required.Length > 0
            ? required
            : parameters.Where(p => p.Name == "app" && p.Schema["enum"] is JsonArray choices && !choices.Any(c => c?.GetValue<string>() == All)).Select(p => p.Name).ToArray();
        var schemaObject = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = properties,
            ["required"] = new JsonArray(requiredNames.Select(r => (JsonNode)JsonValue.Create(r)!).ToArray()),
            ["additionalProperties"] = false,
        };
        return new OpsToolSpec(name, description, schemaObject.ToJsonString());
    }

    private static string[] Required(params string[] names) => names;

    private static JsonObject Choice(IEnumerable<string> choices, string description) => new()
    {
        ["type"] = "string",
        ["enum"] = new JsonArray(choices.Select(c => (JsonNode)JsonValue.Create(c)!).ToArray()),
        ["description"] = description,
    };

    private static JsonObject Integer(string description) => new() { ["type"] = "integer", ["description"] = description };

    private static JsonObject Boolean(string description) => new() { ["type"] = "boolean", ["description"] = description };

    private static JsonObject Filter(string description) => new()
    {
        ["type"] = "string",
        ["description"] = $"{description} Letters, digits, spaces and _ . : / - only, at most {Kql.MaxTextLength} characters.",
    };

    private static string MetricHelp() =>
        string.Join("; ", Enum.GetValues<OpsResourceKind>().Select(k => $"{k}: {string.Join(", ", OpsMetrics.For(k))}")) + ".";

    private static string Title(string source) => $"Tool {source}";

    private static int Minutes(OpsToolArguments args, int fallback, int max) => args.Number("minutes", 5, max, fallback);

    private IReadOnlyList<string> Roles(OpsToolArguments args)
    {
        var app = args.Choice("app", AppKeys.Append(All).ToList(), All);
        return app == All ? catalog.RoleNames : [Role(app)];
    }

    private string Role(string app) =>
        catalog.Resources[app].RoleName ?? throw new OpsToolRejectedException($"No telemetry role is configured for '{app}'.");

    private string AppName(OpsToolArguments args) => OpsCatalog.NameOf(catalog.Resources[args.Choice("app", AppKeys)]);

    private static string OperationId(OpsToolArguments args)
    {
        var id = args.Text("operation_id") ?? throw new OpsToolRejectedException("'operation_id' is required.");
        return OperationIdPattern().IsMatch(id) ? id : throw new OpsToolRejectedException("'operation_id' must be 32 lowercase hexadecimal characters.");
    }

    private async Task<OpsEvidenceDraft> SearchLogsAsync(OpsToolArguments args, CancellationToken ct)
    {
        var app = args.Choice("app", AppKeys);
        var severity = Array.IndexOf(Severities, args.Choice("min_severity", Severities, "warning"));
        return await LogsAsync("search_logs", $"Log lines of {app}", OpsQueries.Logs(Role(app), Minutes(args, 60, 1440), severity, args.Text("contains")), ct);
    }

    private async Task<OpsEvidenceDraft> LogsAsync(string source, string title, OpsQuery query, CancellationToken ct)
    {
        var table = await azure.QueryLogsAsync(query, ct);
        var window = query.Window.TotalHours >= 1 ? OpsText.Invariant($"{query.Window.TotalHours:0.#} h") : OpsText.Invariant($"{query.Window.TotalMinutes:0} min");
        return new OpsEvidenceDraft(source, $"{title} (last {window})", OpsEvidenceStatus.Ok, OpsText.Bound(OpsText.Table(table, MaxCharacters), MaxCharacters), OpsPortalLinks.LogQuery(catalog.WorkspaceResourceId, query), []);
    }

    private async Task<OpsEvidenceDraft> MetricAsync(OpsToolArguments args, CancellationToken ct)
    {
        var key = args.Choice("resource", ResourceKeys);
        var resource = catalog.Resources[key];
        var metric = args.Text("metric") ?? throw new OpsToolRejectedException("'metric' is required.");
        var allowed = OpsMetrics.For(resource.Kind);
        if (!allowed.Contains(metric))
        {
            throw new OpsToolRejectedException($"'{metric}' is not a metric of {key}. Metrics: {string.Join(", ", allowed)}.");
        }

        var hours = args.Number("hours", 1, 72, 6);
        var series = await OpsMetrics.ReadAsync(azure, resource, [metric], TimeSpan.FromHours(hours), time.GetUtcNow(), ct);
        return new OpsEvidenceDraft("get_metric", OpsText.Invariant($"Metric {metric} of {key} (last {hours} h)"), OpsEvidenceStatus.Ok, OpsText.Bound(series.Text, MaxCharacters), OpsPortalLinks.Resource(resource.Id), []);
    }

    private async Task<OpsEvidenceDraft> RevisionsAsync(OpsToolArguments args, CancellationToken ct)
    {
        var key = args.Choice("app", AppKeys);
        var app = catalog.Resources[key];
        var (text, _, _) = await OpsSnapshotCollector.DescribeAppAsync(azure, key, app, ct);
        return new OpsEvidenceDraft("list_revisions", $"Revisions of {key}", OpsEvidenceStatus.Ok, OpsText.Bound(text, MaxCharacters), OpsPortalLinks.Resource(app.Id), []);
    }

    private async Task<OpsEvidenceDraft> ResourceHealthAsync(OpsToolArguments args, CancellationToken ct)
    {
        var key = args.Choice("resource", ResourceKeys);
        var resource = catalog.Resources[key];
        using var document = await azure.GetAsync($"{resource.Id}/providers/Microsoft.ResourceHealth/availabilityStatuses", OpsSnapshotCollector.ResourceHealthApi, null, ct);
        var builder = new StringBuilder();
        foreach (var status in Json.Items(document.RootElement, "value").Take(20))
        {
            var p = Json.Get(status, "properties");
            builder.AppendLine(OpsText.Invariant($"{Json.Text(p, "occuredTime")} {Json.Text(p, "availabilityState")}: {Json.Text(p, "summary")} {Json.Text(p, "reasonType")} {Json.Text(p, "detailedStatus")}"));
        }

        var text = builder.Length == 0 ? "No health history." : builder.ToString();
        return new OpsEvidenceDraft("resource_health", $"Resource Health of {key}", OpsEvidenceStatus.Ok, OpsText.Bound(text, MaxCharacters), OpsPortalLinks.Resource(resource.Id), []);
    }

    private async Task<OpsEvidenceDraft> ActivityLogAsync(OpsToolArguments args, CancellationToken ct)
    {
        var hours = args.Number("hours", 1, 168, 24);
        var failuresOnly = args.Flag("failures_only", fallback: false);
        var (text, _) = await OpsSnapshotCollector.ActivityLogAsync(azure, catalog, time.GetUtcNow(), TimeSpan.FromHours(hours), failuresOnly, MaxCharacters, ct);
        return new OpsEvidenceDraft("activity_log", OpsText.Invariant($"Activity log (last {hours} h{(failuresOnly ? ", failures only" : string.Empty)})"), OpsEvidenceStatus.Ok, text, null, []);
    }

    private async Task<OpsEvidenceDraft> FailedWorkflowsAsync(OpsToolArguments args, CancellationToken ct)
    {
        var hours = args.Number("hours", 1, 168, 24);
        var type = args.Text("workflow_type");
        if (type is not null && !WorkflowTypePattern().IsMatch(type))
        {
            throw new OpsToolRejectedException("'workflow_type' must be a workflow type name such as PhotoIngest.");
        }

        var (text, _) = await OpsSnapshotCollector.FailedWorkflowsAsync(temporal, time.GetUtcNow(), TimeSpan.FromHours(hours), type, MaxCharacters, ct);
        return new OpsEvidenceDraft("failed_workflows", OpsText.Invariant($"Failed workflows (last {hours} h)"), OpsEvidenceStatus.Ok, text, OpsPortalLinks.TemporalWorkflows(temporalOptions.Value.Namespace), []);
    }

    private async Task<OpsEvidenceDraft> RecentJobsAsync(OpsToolArguments args, CancellationToken ct)
    {
        var days = args.Number("days", 1, 30, 7);
        var since = time.GetUtcNow().AddDays(-days);
        var jobs = await db.Jobs.AsNoTracking()
            .Where(j => j.CreatedAt > since)
            .OrderByDescending(j => j.CreatedAt)
            .Take(20)
            .Select(j => new { j.Kind, j.Status, j.CreatedAt, j.CompletedAt, j.ProcessedCount, j.FailedCount, j.Summary })
            .ToListAsync(ct);
        var builder = new StringBuilder();
        foreach (var job in jobs)
        {
            builder.AppendLine(OpsText.Invariant($"{job.CreatedAt:yyyy-MM-ddTHH:mm:ssZ} {job.Kind} {job.Status} (completed {job.CompletedAt:yyyy-MM-ddTHH:mm:ssZ}; {job.ProcessedCount} processed, {job.FailedCount} failed): {OpsText.Cell(job.Summary ?? string.Empty)}"));
        }

        var text = jobs.Count == 0 ? "No jobs." : builder.ToString();
        return new OpsEvidenceDraft("recent_jobs", OpsText.Invariant($"Maintenance jobs (last {days} days)"), OpsEvidenceStatus.Ok, OpsText.Bound(text, MaxCharacters), null, []);
    }

    [GeneratedRegex(@"\A[0-9a-f]{32}\z", RegexOptions.CultureInvariant)]
    private static partial Regex OperationIdPattern();

    [GeneratedRegex(@"\A[A-Za-z][A-Za-z0-9]{0,60}\z", RegexOptions.CultureInvariant)]
    private static partial Regex WorkflowTypePattern();
}
