using PhotoManager.Core.Operations;

namespace PhotoManager.Worker.Activities;

/// <summary>What a report found.</summary>
/// <param name="Highest">The most severe finding, or <see langword="null"/> without findings.</param>
/// <param name="Findings">How many findings were kept.</param>
public sealed record OpsReportResult(OpsSeverity? Highest, int Findings);
