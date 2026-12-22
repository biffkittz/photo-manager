using PhotoManager.Core.Operations;

namespace PhotoManager.Api.Contracts;

/// <summary>A fault drill an admin can run.</summary>
/// <param name="Scenario">The scenario.</param>
/// <param name="Title">Its name.</param>
/// <param name="Description">What it does.</param>
public sealed record OpsScenarioView(FaultScenario Scenario, string Title, string Description);
