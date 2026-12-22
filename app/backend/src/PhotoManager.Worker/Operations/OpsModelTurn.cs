namespace PhotoManager.Worker.Operations;

/// <summary>A model's answer.</summary>
/// <param name="Transcript">The conversation with the new input and the answer added (the model's own JSON format).</param>
/// <param name="ToolCalls">The tool calls it asked for (none when it is done).</param>
/// <param name="Text">Its text (the report's JSON when a schema was given).</param>
/// <param name="InputTokens">Input tokens of the call (cached ones included).</param>
/// <param name="OutputTokens">Output tokens of the call (thinking included).</param>
public sealed record OpsModelTurn(string Transcript, IReadOnlyList<OpsRequestedCall> ToolCalls, string Text, long InputTokens, long OutputTokens);
