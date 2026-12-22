namespace PhotoManager.Core.Operations;

/// <summary>One finding of a model's report, after validation (see <see cref="OpsReportParser"/>).</summary>
/// <param name="Severity">How serious it is.</param>
/// <param name="Title">One line.</param>
/// <param name="Component">The part of the system it concerns (for example "web", "worker", "database").</param>
/// <param name="Hypothesis">The model's explanation of the root cause.</param>
/// <param name="Evidence">Ordinals of the evidence it cites (each one exists in the review).</param>
/// <param name="NextActions">What to look at or do next (text only; the agent cannot act).</param>
public sealed record OpsReportFinding(
    OpsSeverity Severity,
    string Title,
    string Component,
    string Hypothesis,
    IReadOnlyList<int> Evidence,
    IReadOnlyList<string> NextActions);
