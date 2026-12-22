namespace PhotoManager.Api.Contracts;

/// <summary>The fault drill panel of the Operations page.</summary>
/// <param name="Scenarios">The drills an admin can run.</param>
/// <param name="Active">The drill running now, if any.</param>
/// <param name="Recent">The latest drills.</param>
/// <param name="MinMinutes">The shortest drill.</param>
/// <param name="MaxMinutes">The longest drill.</param>
/// <param name="DefaultMinutes">The default length.</param>
public sealed record OpsDrills(
    IReadOnlyList<OpsScenarioView> Scenarios,
    OpsDrillView? Active,
    IReadOnlyList<OpsDrillView> Recent,
    int MinMinutes,
    int MaxMinutes,
    int DefaultMinutes);
