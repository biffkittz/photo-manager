namespace PhotoManager.Core.Operations;

/// <summary>Claude's view of one of Gemini's findings.</summary>
/// <param name="Finding">The finding's number in Gemini's report (1-based, as shown to Claude).</param>
/// <param name="Verdict">Whether the evidence supports it.</param>
/// <param name="Comment">Why, in a sentence or two.</param>
public sealed record OpsFindingReview(int Finding, OpsAgreement Verdict, string Comment);
