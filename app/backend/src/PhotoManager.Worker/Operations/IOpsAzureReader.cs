using System.Text.Json;

namespace PhotoManager.Worker.Operations;

/// <summary>
/// Read-only access to Azure for the operations agent: Log Analytics queries and Resource Manager GET requests. There is
/// no method that writes; the worker's role in Azure is read-only as well (docs/adr/0016-operations-agent.md).
/// </summary>
public interface IOpsAzureReader
{
    /// <summary>Runs a query against the configured Log Analytics workspace.</summary>
    /// <param name="query">The query.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The first result table.</returns>
    /// <exception cref="OpsSourceException">The workspace could not be queried.</exception>
    Task<OpsLogTable> QueryLogsAsync(OpsQuery query, CancellationToken cancellationToken);

    /// <summary>Reads a Resource Manager path (GET).</summary>
    /// <param name="path">A path under <c>/subscriptions/</c>, built from configured resource ids.</param>
    /// <param name="apiVersion">The API version.</param>
    /// <param name="query">Further query-string parameters (already encoded), or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The response body.</returns>
    /// <exception cref="OpsSourceException">The path could not be read.</exception>
    Task<JsonDocument> GetAsync(string path, string apiVersion, string? query, CancellationToken cancellationToken);
}
