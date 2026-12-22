namespace PhotoManager.Worker.Operations;

/// <summary>One model call of the operations agent.</summary>
/// <param name="SystemPrompt">The system prompt (fixed per model, so it can be cached).</param>
/// <param name="Transcript">The conversation so far, in the model's own JSON format (<c>[]</c> for the first call).</param>
/// <param name="UserText">New text for the model (the evidence, or the instruction to write the report), or <see langword="null"/>.</param>
/// <param name="ToolResults">Results of the tool calls the model asked for in its last answer (each one answered).</param>
/// <param name="Tools">The tools it may call.</param>
/// <param name="AllowTools">False to make it answer without calling tools (the tools stay declared: the conversation has calls).</param>
/// <param name="ResponseSchema">JSON Schema the answer must follow (the report), or <see langword="null"/> for free text.</param>
public sealed record OpsModelRequest(
    string SystemPrompt,
    string Transcript,
    string? UserText,
    IReadOnlyList<OpsToolResult> ToolResults,
    IReadOnlyList<OpsToolSpec> Tools,
    bool AllowTools,
    string? ResponseSchema);
