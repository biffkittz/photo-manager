namespace PhotoManager.Worker.Operations;

/// <summary>A tool the models may call: its name, what it does, and its parameters as JSON Schema.</summary>
/// <param name="Name">The name.</param>
/// <param name="Description">What it returns and when to use it.</param>
/// <param name="ParametersSchema">JSON Schema of its arguments (an object).</param>
public sealed record OpsToolSpec(string Name, string Description, string ParametersSchema);
