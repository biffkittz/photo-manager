namespace PhotoManager.Worker.Activities;

/// <summary>Input of the activity that runs one tool call.</summary>
/// <param name="ReviewId">The review.</param>
/// <param name="ToolCallId">The recorded call.</param>
public sealed record OpsToolInput(Guid ReviewId, Guid ToolCallId);
