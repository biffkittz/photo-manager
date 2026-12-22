namespace PhotoManager.Core.Workflows;

/// <summary>Input of the <see cref="WorkflowTypes.OpsReview"/> workflow (docs/adr/0016-operations-agent.md).</summary>
/// <param name="ReviewId">Id of the review record the workflow creates (chosen by the API, so the page can follow it).</param>
/// <param name="RequestedBy">Login of the admin who asked for it.</param>
public sealed record OpsReviewInput(Guid ReviewId, string RequestedBy);
