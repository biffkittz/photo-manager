namespace PhotoManager.Core.Operations;

// Persisted as a string (see PhotoDbContext): renaming a member is a breaking change; adding is safe.
/// <summary>Kind of a line on a review's live timeline.</summary>
public enum OpsEventKind
{
    /// <summary>The review moved to another stage.</summary>
    Stage,

    /// <summary>A snapshot query or a tool call ran.</summary>
    Tool,

    /// <summary>A model answered.</summary>
    Model,

    /// <summary>Something worth noting (a limit reached, a finding dropped).</summary>
    Note,

    /// <summary>Something failed.</summary>
    Problem,
}
