namespace PhotoManager.Core.Operations;

// Persisted as a string (see PhotoDbContext): renaming a member is a breaking change; adding is safe.
/// <summary>Outcome of the query or tool call that produced a piece of evidence.</summary>
public enum OpsEvidenceStatus
{
    /// <summary>The query ran; the evidence holds its (redacted) result.</summary>
    Ok,

    /// <summary>The source could not be read (outage, missing table, missing permission).</summary>
    Unavailable,

    /// <summary>A tool call the workers refused (unknown tool, invalid arguments, over a limit).</summary>
    Rejected,
}
