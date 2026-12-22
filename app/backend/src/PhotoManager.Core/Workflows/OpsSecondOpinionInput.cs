namespace PhotoManager.Core.Workflows;

/// <summary>Input of the <see cref="WorkflowTypes.OpsSecondOpinion"/> workflow.</summary>
/// <param name="ReviewId">The completed review Claude is asked about.</param>
/// <param name="RequestedBy">Login of the admin who asked, or <c>automatic</c> when the review asked because it found a warning or worse.</param>
public sealed record OpsSecondOpinionInput(Guid ReviewId, string RequestedBy);
