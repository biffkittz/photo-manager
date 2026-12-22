using PhotoManager.Core.Operations;

namespace PhotoManager.Data.Entities;

/// <summary>A line on an operations review's live timeline, in the workers' own words (never a model's).</summary>
public sealed class OpsReviewEvent
{
    /// <summary>Gets or sets the id (increasing, so the timeline keeps its order).</summary>
    public long Id { get; set; }

    /// <summary>Gets or sets the review.</summary>
    public Guid ReviewId { get; set; }

    /// <summary>Gets or sets when it happened.</summary>
    public DateTimeOffset At { get; set; }

    /// <summary>Gets or sets the kind.</summary>
    public OpsEventKind Kind { get; set; }

    /// <summary>Gets or sets the message.</summary>
    public string Message { get; set; } = string.Empty;
}
