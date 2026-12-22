namespace PhotoManager.Core.Operations;

// Persisted as a string (see PhotoDbContext): renaming a member is a breaking change; adding is safe.
/// <summary>A model's overall view of the site's health.</summary>
public enum OpsVerdict
{
    /// <summary>Nothing needs attention.</summary>
    Healthy,

    /// <summary>Something is degraded or trending towards a problem.</summary>
    Degraded,

    /// <summary>People are affected now, or data is at risk.</summary>
    Unhealthy,
}
