namespace PhotoManager.Core.Operations;

// Persisted as a string (see PhotoDbContext): renaming a member is a breaking change; adding is safe.
/// <summary>Lifecycle of an operations review (docs/adr/0016-operations-agent.md).</summary>
public enum OpsReviewStatus
{
    /// <summary>The workflow is collecting telemetry, analyzing or writing its report.</summary>
    Running,

    /// <summary>The review finished and has a report.</summary>
    Completed,

    /// <summary>The review stopped without a report (the summary says why).</summary>
    Failed,
}
