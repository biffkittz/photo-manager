namespace PhotoManager.Core.Operations;

// Persisted as a string (see PhotoDbContext): renaming a member is a breaking change; adding is safe.
/// <summary>Progress of one tool call a model asked for.</summary>
public enum OpsToolCallStatus
{
    /// <summary>Recorded, not run yet.</summary>
    Pending,

    /// <summary>Ran; its evidence holds the result.</summary>
    Done,

    /// <summary>Refused before running (unknown tool, invalid arguments, over a limit).</summary>
    Rejected,

    /// <summary>Ran but its source could not be read.</summary>
    Failed,
}
