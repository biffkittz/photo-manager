namespace PhotoManager.Core.Operations;

/// <summary>Gemini's report on a review, after validation (see <see cref="OpsReportParser"/>).</summary>
/// <param name="Overall">The overall verdict, never milder than the most severe finding.</param>
/// <param name="Summary">A short summary for the Operations page.</param>
/// <param name="Findings">Findings that cite evidence, most severe first.</param>
/// <param name="Dropped">Findings left out: invalid, citing no evidence of this review, or beyond the limit.</param>
public sealed record OpsReport(OpsVerdict Overall, string Summary, IReadOnlyList<OpsReportFinding> Findings, int Dropped);
