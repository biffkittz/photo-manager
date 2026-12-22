namespace PhotoManager.Core.Operations;

// Persisted as a string (see PhotoDbContext): renaming a member is a breaking change; adding is safe.
/// <summary>Whether Claude has reviewed a review.</summary>
public enum OpsSecondOpinionState
{
    /// <summary>Not asked.</summary>
    None,

    /// <summary>Claude is reviewing.</summary>
    Running,

    /// <summary>Claude's review is recorded.</summary>
    Completed,

    /// <summary>The second opinion could not be completed (the summary says why).</summary>
    Failed,
}
