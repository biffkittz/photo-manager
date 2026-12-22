namespace PhotoManager.Worker.Operations;

/// <summary>A tool call a model asked for.</summary>
/// <param name="CallId">The model's id of the call.</param>
/// <param name="Name">The tool name.</param>
/// <param name="Arguments">The arguments, as JSON.</param>
public sealed record OpsRequestedCall(string CallId, string Name, string Arguments);
