namespace PhotoManager.Worker.Activities;

/// <summary>Input of the activities that start an operations review or second opinion.</summary>
/// <param name="ReviewId">The review.</param>
/// <param name="RequestedBy">Who asked (an admin's login, or <c>automatic</c>).</param>
/// <param name="RunId">The workflow run, so a retried start is recognized.</param>
public sealed record OpsBeginInput(Guid ReviewId, string RequestedBy, string RunId);
