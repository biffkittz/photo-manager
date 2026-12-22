namespace PhotoManager.Core.Operations;

/// <summary>One fault drill in the catalog.</summary>
/// <param name="Scenario">The scenario.</param>
/// <param name="Title">Short name for the Operations page.</param>
/// <param name="Description">What it does.</param>
/// <param name="Keywords">Words a finding that detected it mentions (case-insensitive).</param>
public sealed record FaultScenarioInfo(FaultScenario Scenario, string Title, string Description, IReadOnlyList<string> Keywords);
