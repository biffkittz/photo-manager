namespace PhotoManager.Api.Contracts;

/// <summary>The Operations page's summary (polled).</summary>
/// <param name="Enabled">Whether the operations agent is set up (docs/operations.md).</param>
/// <param name="Latest">The latest review, running or finished.</param>
/// <param name="Signals">Health tiles of the latest review that collected them.</param>
/// <param name="SignalsAt">When those were collected.</param>
/// <param name="ActiveDrill">The fault drill running now, if any.</param>
/// <param name="Scoreboard">How well the agent finds injected faults.</param>
/// <param name="ReviewsLast24Hours">Reviews started in the last 24 hours.</param>
/// <param name="MaxReviewsPerDay">The workers' daily limit of reviews.</param>
public sealed record OpsOverview(
    bool Enabled,
    OpsReviewSummary? Latest,
    IReadOnlyList<OpsSignalView> Signals,
    DateTimeOffset? SignalsAt,
    OpsDrillView? ActiveDrill,
    OpsScoreboard Scoreboard,
    int ReviewsLast24Hours,
    int MaxReviewsPerDay);
