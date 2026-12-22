namespace PhotoManager.Core.Operations;

/// <summary>How a health tile is shown, decided by fixed thresholds (never by a model).</summary>
public enum OpsSignalLevel
{
    /// <summary>Within normal bounds.</summary>
    Ok,

    /// <summary>Above the warning threshold.</summary>
    Warning,

    /// <summary>Above the critical threshold.</summary>
    Critical,

    /// <summary>The source could not be read.</summary>
    Unknown,
}
