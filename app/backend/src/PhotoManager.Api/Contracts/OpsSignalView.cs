using PhotoManager.Core.Operations;

namespace PhotoManager.Api.Contracts;

/// <summary>A health tile of the Operations page, computed by the workers with fixed thresholds (never by a model).</summary>
/// <param name="Key">Stable key.</param>
/// <param name="Order">Position on the page.</param>
/// <param name="Label">Short label.</param>
/// <param name="Value">The value as shown.</param>
/// <param name="Level">How it is shown.</param>
/// <param name="Detail">The thresholds, or why it is unknown.</param>
public sealed record OpsSignalView(string Key, int Order, string Label, string Value, OpsSignalLevel Level, string? Detail);
