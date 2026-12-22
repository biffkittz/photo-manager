namespace PhotoManager.Core.Operations;

// Persisted as a string (see PhotoDbContext): renaming a member is a breaking change; adding is safe.
/// <summary>The model that wrote a finding or ran a tool.</summary>
public enum OpsAgent
{
    /// <summary>Gemini, which does every review.</summary>
    Gemini,

    /// <summary>Claude, consulted for a second opinion.</summary>
    Claude,
}
