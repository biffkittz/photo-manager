namespace PhotoManager.Worker.Activities;

/// <summary>The outcome of one model call of the analysis.</summary>
/// <param name="ToolCalls">The tool calls to run before the next call (ids of <c>ops_tool_calls</c> rows).</param>
/// <param name="Done">True when the analysis is over: the model asked for no tools, or a limit was reached.</param>
public sealed record OpsTurnResult(IReadOnlyList<Guid> ToolCalls, bool Done);
