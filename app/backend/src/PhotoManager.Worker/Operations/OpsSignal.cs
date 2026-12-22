using PhotoManager.Core.Operations;

namespace PhotoManager.Worker.Operations;

/// <summary>
/// A health tile of the Operations page, computed by the snapshot from query results with fixed thresholds (never by a
/// model), so the page shows the site's state even when a model is wrong or unavailable.
/// </summary>
/// <param name="Key">Stable key (the review stores tiles by it).</param>
/// <param name="Order">Position on the page.</param>
/// <param name="Label">Short label.</param>
/// <param name="Value">The value as shown, for example <c>0.4%</c>.</param>
/// <param name="Level">How it is shown.</param>
/// <param name="Detail">A short explanation (the threshold, or why it is unknown).</param>
public sealed record OpsSignal(string Key, int Order, string Label, string Value, OpsSignalLevel Level, string? Detail = null);
