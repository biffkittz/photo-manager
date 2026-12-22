using PhotoManager.Core.Operations;

namespace PhotoManager.Data.Entities;

/// <summary>
/// A fault drill an admin started from the Operations page (docs/adr/0016-operations-agent.md): for its duration the
/// canary misbehaves as its scenario says. It ends at <see cref="EndsAt"/> by itself, or earlier when stopped. The web
/// tier creates and stops drills; the workers only read them (the canary workflow, and reviews, which record the drill
/// they ran during to be scored against it).
/// </summary>
public sealed class OpsFaultDrill
{
    /// <summary>Gets or sets the id.</summary>
    public Guid Id { get; set; }

    /// <summary>Gets or sets the scenario.</summary>
    public FaultScenario Scenario { get; set; }

    /// <summary>Gets or sets the login of the admin who started it.</summary>
    public string StartedBy { get; set; } = string.Empty;

    /// <summary>Gets or sets when it started.</summary>
    public DateTimeOffset StartedAt { get; set; }

    /// <summary>Gets or sets when it ends by itself.</summary>
    public DateTimeOffset EndsAt { get; set; }

    /// <summary>Gets or sets when an admin stopped it, if before <see cref="EndsAt"/>.</summary>
    public DateTimeOffset? StoppedAt { get; set; }

    /// <summary>Gets or sets the login of the admin who stopped it.</summary>
    public string? StoppedBy { get; set; }
}
