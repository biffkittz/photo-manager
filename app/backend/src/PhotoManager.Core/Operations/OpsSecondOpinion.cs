namespace PhotoManager.Core.Operations;

/// <summary>Claude's second opinion on a review, after validation (see <see cref="OpsReportParser"/>).</summary>
/// <param name="Overall">Claude's overall verdict, never milder than its most severe additional finding.</param>
/// <param name="Summary">A short summary.</param>
/// <param name="Reviews">Its view of Gemini's findings (at most one per finding).</param>
/// <param name="AdditionalFindings">Problems Gemini missed that the evidence supports.</param>
/// <param name="Dropped">Additional findings left out: invalid, citing no evidence of this review, or beyond the limit.</param>
public sealed record OpsSecondOpinion(
    OpsVerdict Overall,
    string Summary,
    IReadOnlyList<OpsFindingReview> Reviews,
    IReadOnlyList<OpsReportFinding> AdditionalFindings,
    int Dropped);
