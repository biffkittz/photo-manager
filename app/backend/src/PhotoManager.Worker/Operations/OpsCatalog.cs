using Microsoft.Extensions.Options;

namespace PhotoManager.Worker.Operations;

/// <summary>
/// The Azure resources the agent may read, from configuration: what tools accept as arguments, and what the snapshot
/// covers. Models name resources by key (<c>web</c>, <c>postgres</c>); ids never come from a model.
/// </summary>
/// <param name="options">Agent settings.</param>
public sealed class OpsCatalog(IOptions<OpsOptions> options)
{
    /// <summary>Gets the configured resources by key.</summary>
    public IReadOnlyDictionary<string, OpsResourceOptions> Resources => options.Value.Azure.Resources;

    /// <summary>Gets the container apps (key and settings), in key order.</summary>
    public IReadOnlyList<KeyValuePair<string, OpsResourceOptions>> Apps =>
        Resources.Where(r => r.Value.Kind == OpsResourceKind.ContainerApp).OrderBy(r => r.Key, StringComparer.Ordinal).ToList();

    /// <summary>Gets the cloud role names of the container apps (their telemetry in Application Insights).</summary>
    public IReadOnlyList<string> RoleNames => Apps.Select(a => a.Value.RoleName).OfType<string>().ToList();

    /// <summary>Gets the subscription id.</summary>
    public string SubscriptionId => options.Value.Azure.SubscriptionId ?? string.Empty;

    /// <summary>Gets the resource group whose activity log is read.</summary>
    public string ResourceGroup => options.Value.Azure.ResourceGroup ?? string.Empty;

    /// <summary>Gets the workspace's ARM id (for links), if configured.</summary>
    public string? WorkspaceResourceId => options.Value.Azure.LogAnalyticsWorkspaceResourceId;

    /// <summary>The name of a resource (the last segment of its id), for example <c>ca-photo-web</c>.</summary>
    /// <param name="resource">The resource.</param>
    /// <returns>Its name.</returns>
    public static string NameOf(OpsResourceOptions resource)
    {
        ArgumentNullException.ThrowIfNull(resource);
        var id = resource.Id.TrimEnd('/');
        return id[(id.LastIndexOf('/') + 1)..];
    }
}
