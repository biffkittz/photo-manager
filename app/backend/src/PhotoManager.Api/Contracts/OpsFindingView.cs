using PhotoManager.Core.Operations;

namespace PhotoManager.Api.Contracts;

/// <summary>A finding of a review (validated and redacted by the workers; shown as plain text).</summary>
/// <param name="Agent">The model that wrote it.</param>
/// <param name="Ordinal">Its number among that model's findings.</param>
/// <param name="Severity">The severity.</param>
/// <param name="Title">The title.</param>
/// <param name="Component">The component.</param>
/// <param name="Hypothesis">The root-cause hypothesis.</param>
/// <param name="Evidence">Ordinals of the evidence it cites.</param>
/// <param name="NextActions">What to check or do next.</param>
/// <param name="Agreement">Claude's view of it (Gemini's findings after a second opinion).</param>
/// <param name="AgreementComment">Claude's comment.</param>
public sealed record OpsFindingView(
    OpsAgent Agent,
    int Ordinal,
    OpsSeverity Severity,
    string Title,
    string Component,
    string Hypothesis,
    IReadOnlyList<int> Evidence,
    IReadOnlyList<string> NextActions,
    OpsAgreement? Agreement,
    string? AgreementComment);
