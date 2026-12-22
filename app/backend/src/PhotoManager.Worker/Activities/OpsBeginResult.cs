namespace PhotoManager.Worker.Activities;

/// <summary>Whether a review or second opinion may go ahead (false: a daily limit, or nothing to review; already recorded).</summary>
/// <param name="Started">True to go ahead.</param>
public sealed record OpsBeginResult(bool Started);
