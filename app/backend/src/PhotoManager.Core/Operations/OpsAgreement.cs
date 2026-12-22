namespace PhotoManager.Core.Operations;

// Persisted as a string (see PhotoDbContext): renaming a member is a breaking change; adding is safe.
/// <summary>Claude's view of one of Gemini's findings.</summary>
public enum OpsAgreement
{
    /// <summary>The evidence supports the finding.</summary>
    Agree,

    /// <summary>The evidence does not support the finding, or contradicts it.</summary>
    Disagree,

    /// <summary>The evidence is not enough to tell.</summary>
    Uncertain,
}
