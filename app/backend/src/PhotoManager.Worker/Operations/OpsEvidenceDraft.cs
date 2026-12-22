using PhotoManager.Core.Operations;

namespace PhotoManager.Worker.Operations;

/// <summary>The result of a snapshot section or tool call, before it is stored as evidence.</summary>
/// <param name="Source">The section or tool.</param>
/// <param name="Title">What was queried, in one line.</param>
/// <param name="Status">Whether it ran.</param>
/// <param name="Detail">The redacted, bounded result the models see.</param>
/// <param name="Link">A link to the source in the Azure portal or Temporal Cloud (built from configuration).</param>
/// <param name="Signals">Health tiles it produced (snapshot sections only).</param>
public sealed record OpsEvidenceDraft(
    string Source,
    string Title,
    OpsEvidenceStatus Status,
    string Detail,
    string? Link,
    IReadOnlyList<OpsSignal> Signals)
{
    /// <summary>Creates the evidence of a source that could not be read.</summary>
    /// <param name="source">The section or tool.</param>
    /// <param name="title">What was queried.</param>
    /// <param name="reason">Why it could not be read (our words).</param>
    /// <param name="signals">Tiles to mark unknown.</param>
    /// <returns>The draft.</returns>
    public static OpsEvidenceDraft Unavailable(string source, string title, string reason, IReadOnlyList<OpsSignal>? signals = null) =>
        new(source, title, OpsEvidenceStatus.Unavailable, $"Unavailable: {reason}", null, signals ?? []);

    /// <summary>Creates the evidence of a tool call that was refused.</summary>
    /// <param name="source">The tool name (as the model wrote it, cleaned).</param>
    /// <param name="reason">Why it was refused (our words).</param>
    /// <returns>The draft.</returns>
    public static OpsEvidenceDraft Rejected(string source, string reason) =>
        new(source, "Tool call refused", OpsEvidenceStatus.Rejected, $"Refused: {reason}", null, []);
}
