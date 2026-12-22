namespace PhotoManager.Worker.Operations;

/// <summary>
/// What the operations agent reads in Azure. Section <c>Ops:Azure</c>. The worker's identity may read the whole
/// subscription, but the agent only ever queries the resources listed here and the workspace below: tool arguments name
/// a resource by its key, never by id, so a model cannot point a query anywhere else.
/// </summary>
public sealed class OpsAzureOptions
{
    /// <summary>Gets or sets the subscription id.</summary>
    public string? SubscriptionId { get; set; }

    /// <summary>Gets or sets the resource group whose activity log the agent reads.</summary>
    public string? ResourceGroup { get; set; }

    /// <summary>Gets or sets the Log Analytics workspace (customer) id: Application Insights and Container Apps logs.</summary>
    public string? LogAnalyticsWorkspaceId { get; set; }

    /// <summary>Gets or sets the ARM id of that workspace (for "Open in Log Analytics" links on the Operations page).</summary>
    public string? LogAnalyticsWorkspaceResourceId { get; set; }

    /// <summary>Gets or sets the resources the agent may read, by the key the models use (for example <c>web</c>, <c>postgres</c>).</summary>
    public Dictionary<string, OpsResourceOptions> Resources { get; set; } = new(StringComparer.Ordinal);
}
