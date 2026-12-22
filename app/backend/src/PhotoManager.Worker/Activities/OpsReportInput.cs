using PhotoManager.Core.Operations;

namespace PhotoManager.Worker.Activities;

/// <summary>Input of the activity that has a model write its report.</summary>
/// <param name="ReviewId">The review.</param>
/// <param name="Agent">Gemini (the review's report) or Claude (the second opinion).</param>
public sealed record OpsReportInput(Guid ReviewId, OpsAgent Agent);
