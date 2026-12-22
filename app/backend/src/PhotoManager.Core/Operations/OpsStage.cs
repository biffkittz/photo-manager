namespace PhotoManager.Core.Operations;

// Persisted as a string (see PhotoDbContext): renaming a member is a breaking change; adding is safe.
/// <summary>The step a review is at, shown live on the Operations page.</summary>
public enum OpsStage
{
    /// <summary>Recorded, about to collect telemetry.</summary>
    Starting,

    /// <summary>Fixed, read-only queries run in parallel (the snapshot).</summary>
    CollectingTelemetry,

    /// <summary>Gemini reads the snapshot and may call read-only tools for more evidence.</summary>
    Analyzing,

    /// <summary>Gemini writes its structured report.</summary>
    Reporting,

    /// <summary>Finished (completed or failed). A second opinion, if any, is tracked on its own (<see cref="OpsSecondOpinionState"/>).</summary>
    Done,
}
