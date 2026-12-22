using System.Text.Json;
using PhotoManager.Worker.Operations;

namespace PhotoManager.Worker.Tests.Operations;

/// <summary>An Azure reader that records queries and paths and answers with a fixed table and document.</summary>
public sealed class RecordingAzureReader : IOpsAzureReader
{
    public List<OpsQuery> Queries { get; } = [];

    public List<(string Path, string ApiVersion, string? Query)> Reads { get; } = [];

    public OpsLogTable Table { get; set; } = new(["Column"], [["value"]]);

    public string Document { get; set; } = """{"value":[]}""";

    public Exception? Failure { get; set; }

    public Task<OpsLogTable> QueryLogsAsync(OpsQuery query, CancellationToken cancellationToken)
    {
        Queries.Add(query);
        return Failure is null ? Task.FromResult(Table) : Task.FromException<OpsLogTable>(Failure);
    }

    public Task<JsonDocument> GetAsync(string path, string apiVersion, string? query, CancellationToken cancellationToken)
    {
        Reads.Add((path, apiVersion, query));
        return Failure is null ? Task.FromResult(JsonDocument.Parse(Document)) : Task.FromException<JsonDocument>(Failure);
    }
}
