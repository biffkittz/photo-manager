namespace PhotoManager.Worker.Operations;

/// <summary>
/// The agent's KQL templates (Application Insights tables of a workspace-based resource, and the Container Apps log
/// tables). Arguments are formatted with <see cref="Kql"/> only. Results are summarized in the query itself, so a
/// handful of rows reach the models instead of raw logs.
/// </summary>
public static class OpsQueries
{
    private static readonly TimeSpan Day = TimeSpan.FromDays(1);

    /// <summary>Request volume, server errors and latency per app over the last hour and day.</summary>
    /// <param name="roles">Cloud role names.</param>
    /// <returns>The query.</returns>
    public static OpsQuery RequestTotals(IReadOnlyList<string> roles) => new("requests-totals", $"""
        AppRequests
        | where TimeGenerated > ago(24h) and AppRoleName in {Kql.List(roles)}
        | extend Code = toint(ResultCode)
        | summarize Requests24h = count(), ServerErrors24h = countif(Code >= 500), ClientErrors24h = countif(Code >= 400 and Code < 500),
            Requests1h = countif(TimeGenerated > ago(1h)), ServerErrors1h = countif(TimeGenerated > ago(1h) and Code >= 500),
            P95Ms1h = round(percentileif(DurationMs, 95, TimeGenerated > ago(1h)), 0) by AppRoleName
        """, Day);

    /// <summary>The operations failing with server errors in the last day.</summary>
    /// <param name="roles">Cloud role names.</param>
    /// <returns>The query.</returns>
    public static OpsQuery FailingRequests(IReadOnlyList<string> roles) => new("requests-failing", $"""
        AppRequests
        | where TimeGenerated > ago(24h) and AppRoleName in {Kql.List(roles)} and toint(ResultCode) >= 500
        | summarize Failures = count(), LastSeen = max(TimeGenerated), SampleOperationId = take_any(OperationId) by AppRoleName, Name, ResultCode
        | top 10 by Failures
        """, Day);

    /// <summary>Exceptions in the last day, grouped by type.</summary>
    /// <param name="roles">Cloud role names.</param>
    /// <returns>The query.</returns>
    public static OpsQuery Exceptions(IReadOnlyList<string> roles) => new("exceptions", $"""
        AppExceptions
        | where TimeGenerated > ago(24h) and AppRoleName in {Kql.List(roles)}
        | summarize Count = count(), LastHour = countif(TimeGenerated > ago(1h)), LastSeen = max(TimeGenerated),
            Message = take_any(OuterMessage), Operation = take_any(OperationName), SampleOperationId = take_any(OperationId) by AppRoleName, ExceptionType
        | order by Count desc
        | take 15
        """, Day);

    /// <summary>Failed dependency calls (database, Temporal, storage, Gemini, Wasabi) in the last day.</summary>
    /// <param name="roles">Cloud role names.</param>
    /// <returns>The query.</returns>
    public static OpsQuery DependencyFailures(IReadOnlyList<string> roles) => new("dependencies", $"""
        AppDependencies
        | where TimeGenerated > ago(24h) and AppRoleName in {Kql.List(roles)} and Success == false
        | summarize Failures = count(), LastHour = countif(TimeGenerated > ago(1h)), LastSeen = max(TimeGenerated),
            ResultCode = take_any(ResultCode), SampleOperationId = take_any(OperationId) by AppRoleName, DependencyType, Target
        | order by Failures desc
        | take 15
        """, Day);

    /// <summary>Container Apps platform events (restarts, probe failures, scaling) in the last day.</summary>
    /// <param name="apps">Container app names.</param>
    /// <returns>The query.</returns>
    public static OpsQuery PlatformEvents(IReadOnlyList<string> apps) => new("platform", $"""
        ContainerAppSystemLogs_CL
        | where TimeGenerated > ago(24h) and ContainerAppName_s in {Kql.List(apps)}
        | extend Level = tostring(column_ifexists("Type_s", "")), Reason = tostring(column_ifexists("Reason_s", ""))
        | summarize Events = count(), Warnings = countif(Level =~ "Warning"), LastSeen = max(TimeGenerated), Sample = take_any(Log_s)
            by ContainerAppName_s, Reason
        | order by Warnings desc, Events desc
        | take 20
        """, Day);

    /// <summary>One app's log lines at or above a severity (tool <c>search_logs</c>).</summary>
    /// <param name="role">The app's cloud role name.</param>
    /// <param name="minutes">How far back.</param>
    /// <param name="minimumSeverity">0 verbose, 1 information, 2 warning, 3 error, 4 critical.</param>
    /// <param name="contains">Text the message contains, or <see langword="null"/>.</param>
    /// <returns>The query.</returns>
    public static OpsQuery Logs(string role, int minutes, int minimumSeverity, string? contains) => new("tool-search-logs", $"""
        AppTraces
        | where TimeGenerated > ago({Kql.Number(minutes)}m) and AppRoleName == {Kql.Quote(role)} and SeverityLevel >= {Kql.Number(minimumSeverity)}{Contains("Message", contains)}
        | project TimeGenerated, SeverityLevel, Message, OperationId
        | order by TimeGenerated desc
        | take 40
        """, TimeSpan.FromMinutes(minutes));

    /// <summary>Exceptions of one app or all (tool <c>list_exceptions</c>).</summary>
    /// <param name="roles">Cloud role names.</param>
    /// <param name="minutes">How far back.</param>
    /// <param name="typeContains">Text the exception type contains, or <see langword="null"/>.</param>
    /// <returns>The query.</returns>
    public static OpsQuery ExceptionDetails(IReadOnlyList<string> roles, int minutes, string? typeContains) => new("tool-list-exceptions", $"""
        AppExceptions
        | where TimeGenerated > ago({Kql.Number(minutes)}m) and AppRoleName in {Kql.List(roles)}{Contains("ExceptionType", typeContains)}
        | summarize Count = count(), FirstSeen = min(TimeGenerated), LastSeen = max(TimeGenerated), SampleOperationId = take_any(OperationId)
            by AppRoleName, ExceptionType, OuterMessage, InnermostMessage, OperationName
        | order by Count desc
        | take 20
        """, TimeSpan.FromMinutes(minutes));

    /// <summary>Failing requests of one app or all (tool <c>list_failed_requests</c>).</summary>
    /// <param name="roles">Cloud role names.</param>
    /// <param name="minutes">How far back.</param>
    /// <param name="pathContains">Text the operation name contains, or <see langword="null"/>.</param>
    /// <param name="includeClientErrors">True to include 4xx answers.</param>
    /// <returns>The query.</returns>
    public static OpsQuery FailedRequestDetails(IReadOnlyList<string> roles, int minutes, string? pathContains, bool includeClientErrors) => new("tool-list-failed-requests", $"""
        AppRequests
        | where TimeGenerated > ago({Kql.Number(minutes)}m) and AppRoleName in {Kql.List(roles)} and toint(ResultCode) >= {(includeClientErrors ? "400" : "500")}{Contains("Name", pathContains)}
        | summarize Count = count(), FirstSeen = min(TimeGenerated), LastSeen = max(TimeGenerated), P95Ms = round(percentile(DurationMs, 95), 0),
            SampleOperationId = take_any(OperationId) by AppRoleName, Name, ResultCode
        | order by Count desc
        | take 20
        """, TimeSpan.FromMinutes(minutes));

    /// <summary>Failed dependency calls of one app or all (tool <c>list_dependency_failures</c>).</summary>
    /// <param name="roles">Cloud role names.</param>
    /// <param name="minutes">How far back.</param>
    /// <param name="targetContains">Text the target contains, or <see langword="null"/>.</param>
    /// <returns>The query.</returns>
    public static OpsQuery DependencyDetails(IReadOnlyList<string> roles, int minutes, string? targetContains) => new("tool-list-dependency-failures", $"""
        AppDependencies
        | where TimeGenerated > ago({Kql.Number(minutes)}m) and AppRoleName in {Kql.List(roles)} and Success == false{Contains("Target", targetContains)}
        | summarize Count = count(), FirstSeen = min(TimeGenerated), LastSeen = max(TimeGenerated), P95Ms = round(percentile(DurationMs, 95), 0),
            SampleOperationId = take_any(OperationId) by AppRoleName, DependencyType, Target, Name, ResultCode
        | order by Count desc
        | take 20
        """, TimeSpan.FromMinutes(minutes));

    /// <summary>Everything recorded for one operation (tool <c>trace_operation</c>).</summary>
    /// <param name="roles">Cloud role names.</param>
    /// <param name="operationId">A 32-character lowercase hex trace id.</param>
    /// <returns>The query.</returns>
    public static OpsQuery Operation(IReadOnlyList<string> roles, string operationId) => new("tool-trace-operation", $"""
        union withsource=Table AppRequests, AppDependencies, AppExceptions, AppTraces
        | where TimeGenerated > ago(7d) and AppRoleName in {Kql.List(roles)} and OperationId == {Kql.Quote(operationId)}
        | extend Detail = strcat(column_ifexists("Name", ""), " ", column_ifexists("Target", ""), " ", column_ifexists("ResultCode", ""), " ",
            column_ifexists("ExceptionType", ""), " ", column_ifexists("OuterMessage", ""), " ", column_ifexists("Message", ""))
        | project TimeGenerated, Table, AppRoleName, DurationMs = column_ifexists("DurationMs", real(null)), Success = column_ifexists("Success", bool(null)), Detail
        | order by TimeGenerated asc
        | take 60
        """, TimeSpan.FromDays(7));

    /// <summary>One app's console output (tool <c>container_logs</c>): what the process wrote, even before telemetry started.</summary>
    /// <param name="app">The container app name.</param>
    /// <param name="minutes">How far back.</param>
    /// <param name="contains">Text the line contains, or <see langword="null"/>.</param>
    /// <returns>The query.</returns>
    public static OpsQuery ConsoleLogs(string app, int minutes, string? contains) => new("tool-container-logs", $"""
        ContainerAppConsoleLogs_CL
        | where TimeGenerated > ago({Kql.Number(minutes)}m) and ContainerAppName_s == {Kql.Quote(app)}{Contains("Log_s", contains)}
        | project TimeGenerated, RevisionName_s, Log_s
        | order by TimeGenerated desc
        | take 40
        """, TimeSpan.FromMinutes(minutes));

    /// <summary>One app's platform events (tool <c>platform_events</c>).</summary>
    /// <param name="app">The container app name.</param>
    /// <param name="minutes">How far back.</param>
    /// <returns>The query.</returns>
    public static OpsQuery AppPlatformEvents(string app, int minutes) => new("tool-platform-events", $"""
        ContainerAppSystemLogs_CL
        | where TimeGenerated > ago({Kql.Number(minutes)}m) and ContainerAppName_s == {Kql.Quote(app)}
        | extend Level = tostring(column_ifexists("Type_s", "")), Reason = tostring(column_ifexists("Reason_s", ""))
        | project TimeGenerated, RevisionName_s, Level, Reason, Log_s
        | order by TimeGenerated desc
        | take 40
        """, TimeSpan.FromMinutes(minutes));

    private static string Contains(string column, string? text) =>
        string.IsNullOrEmpty(text) ? string.Empty : $" and {column} contains {Kql.Quote(text)}";
}
