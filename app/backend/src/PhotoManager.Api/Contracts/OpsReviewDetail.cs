namespace PhotoManager.Api.Contracts;

/// <summary>Everything about one review, for the Operations page (polled while it runs).</summary>
/// <param name="Review">The summary.</param>
/// <param name="Model">The Gemini model.</param>
/// <param name="ToolRounds">How many times Gemini asked for tools.</param>
/// <param name="InputTokens">Gemini's input tokens.</param>
/// <param name="OutputTokens">Gemini's output tokens.</param>
/// <param name="GeminiCostUsd">Estimated cost of Gemini's calls.</param>
/// <param name="DroppedFindings">Findings left out for citing no evidence or being invalid.</param>
/// <param name="SecondOpinionModel">The Claude model, if asked.</param>
/// <param name="SecondOpinionSummary">Claude's summary, or why the second opinion failed.</param>
/// <param name="SecondOpinionRequestedBy">Who asked for it (an admin, or <c>automatic</c>).</param>
/// <param name="SecondOpinionInputTokens">Claude's input tokens.</param>
/// <param name="SecondOpinionOutputTokens">Claude's output tokens.</param>
/// <param name="SecondOpinionCostUsd">Estimated cost of Claude's calls.</param>
/// <param name="Signals">The snapshot's health tiles.</param>
/// <param name="Findings">Gemini's findings (with Claude's view), then Claude's own.</param>
/// <param name="Evidence">The evidence collected, in order.</param>
/// <param name="Events">The timeline, in order.</param>
public sealed record OpsReviewDetail(
    OpsReviewSummary Review,
    string Model,
    int ToolRounds,
    long InputTokens,
    long OutputTokens,
    decimal GeminiCostUsd,
    int DroppedFindings,
    string? SecondOpinionModel,
    string? SecondOpinionSummary,
    string? SecondOpinionRequestedBy,
    long SecondOpinionInputTokens,
    long SecondOpinionOutputTokens,
    decimal SecondOpinionCostUsd,
    IReadOnlyList<OpsSignalView> Signals,
    IReadOnlyList<OpsFindingView> Findings,
    IReadOnlyList<OpsEvidenceView> Evidence,
    IReadOnlyList<OpsEventView> Events);
