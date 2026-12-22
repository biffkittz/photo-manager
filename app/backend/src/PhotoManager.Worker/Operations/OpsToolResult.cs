namespace PhotoManager.Worker.Operations;

/// <summary>The result of one tool call, sent back to the model that asked for it.</summary>
/// <param name="CallId">The model's id of the call.</param>
/// <param name="Name">The tool name, as the model wrote it.</param>
/// <param name="Content">The evidence, as text.</param>
/// <param name="IsError">True when the call was refused or its source unavailable.</param>
public sealed record OpsToolResult(string CallId, string Name, string Content, bool IsError);
