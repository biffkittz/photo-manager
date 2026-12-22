namespace PhotoManager.Worker.Operations;

/// <summary>One Azure resource the operations agent may read.</summary>
public sealed class OpsResourceOptions
{
    /// <summary>Gets or sets the ARM resource id.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Gets or sets what kind of resource it is (decides which metrics and queries apply).</summary>
    public OpsResourceKind Kind { get; set; }

    /// <summary>
    /// Gets or sets, for a container app, the cloud role name its telemetry carries in Application Insights
    /// (<c>AppRoleName</c>, the OpenTelemetry service name).
    /// </summary>
    public string? RoleName { get; set; }
}
