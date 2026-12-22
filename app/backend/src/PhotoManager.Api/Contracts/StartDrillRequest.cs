using PhotoManager.Core.Operations;

namespace PhotoManager.Api.Contracts;

/// <summary>Starts a fault drill.</summary>
/// <param name="Scenario">What it does.</param>
/// <param name="Minutes">How long it lasts (5 to 60).</param>
public sealed record StartDrillRequest(FaultScenario Scenario, int Minutes);
