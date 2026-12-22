using System.IO.Compression;
using System.Text;
using System.Xml;

namespace PhotoManager.Worker.Operations;

/// <summary>
/// Links from evidence to its source, built only from configured ids and the agent's own queries. A model never supplies
/// a link: the Operations page shows only these (and only for these hosts).
/// </summary>
public static class OpsPortalLinks
{
    /// <summary>A resource's page in the Azure portal.</summary>
    /// <param name="resourceId">The ARM resource id.</param>
    /// <returns>The link.</returns>
    public static string Resource(string resourceId) => $"https://portal.azure.com/#resource{resourceId}";

    /// <summary>Log Analytics with the query that produced the evidence, or <see langword="null"/> without a workspace id.</summary>
    /// <param name="workspaceResourceId">The workspace's ARM id.</param>
    /// <param name="query">The query.</param>
    /// <returns>The link, or <see langword="null"/>.</returns>
    public static string? LogQuery(string? workspaceResourceId, OpsQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (string.IsNullOrWhiteSpace(workspaceResourceId))
        {
            return null;
        }

        // The portal takes the query gzipped and base64-encoded.
        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            gzip.Write(Encoding.UTF8.GetBytes(query.Kql));
        }

        var encoded = Uri.EscapeDataString(Convert.ToBase64String(buffer.ToArray()));
        return "https://portal.azure.com/#blade/Microsoft_OperationsManagementSuite_Workspace/Logs.ReactView/resourceId/"
            + $"{Uri.EscapeDataString(workspaceResourceId)}/source/LogsBlade.AnalyticsShareLinkToQuery/q/{encoded}/timespan/{XmlConvert.ToString(query.Window)}";
    }

    /// <summary>The namespace's workflows in Temporal Cloud, or <see langword="null"/> for a local Temporal server.</summary>
    /// <param name="temporalNamespace">The namespace (Temporal Cloud namespaces look like <c>name.account</c>).</param>
    /// <returns>The link, or <see langword="null"/>.</returns>
    public static string? TemporalWorkflows(string temporalNamespace) =>
        !string.IsNullOrEmpty(temporalNamespace) && temporalNamespace.Contains('.', StringComparison.Ordinal)
            ? $"https://cloud.temporal.io/namespaces/{Uri.EscapeDataString(temporalNamespace)}/workflows"
            : null;
}
