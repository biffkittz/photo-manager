namespace PhotoManager.Core.Operations;

// Persisted as a string (see PhotoDbContext): renaming a member is a breaking change; adding is safe.
/// <summary>Severity of one finding (ordered: a larger value is more severe).</summary>
public enum OpsSeverity
{
    /// <summary>Worth knowing; no action needed.</summary>
    Info,

    /// <summary>Degradation, or a trend that will become a problem.</summary>
    Warning,

    /// <summary>People are affected now, or data is at risk.</summary>
    Critical,
}
