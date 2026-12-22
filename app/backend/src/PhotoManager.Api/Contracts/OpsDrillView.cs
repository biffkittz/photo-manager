using PhotoManager.Core.Operations;

namespace PhotoManager.Api.Contracts;

/// <summary>A fault drill.</summary>
/// <param name="Id">The drill.</param>
/// <param name="Scenario">What it does.</param>
/// <param name="Title">The scenario's name.</param>
/// <param name="StartedBy">Who started it.</param>
/// <param name="StartedAt">When it started.</param>
/// <param name="EndsAt">When it ends by itself.</param>
/// <param name="StoppedAt">When it was stopped early, if it was.</param>
/// <param name="StoppedBy">Who stopped it.</param>
/// <param name="Active">Whether it is running now.</param>
public sealed record OpsDrillView(
    Guid Id,
    FaultScenario Scenario,
    string Title,
    string StartedBy,
    DateTimeOffset StartedAt,
    DateTimeOffset EndsAt,
    DateTimeOffset? StoppedAt,
    string? StoppedBy,
    bool Active);
