using PhotoManager.Core.Operations;

namespace PhotoManager.Data.Entities;

/// <summary>
/// A tool call a model asked for during an operations review. Recorded before it runs, so a retried activity runs the
/// same calls; only the workers read or write it.
/// </summary>
public sealed class OpsToolCall
{
    /// <summary>Gets or sets the id.</summary>
    public Guid Id { get; set; }

    /// <summary>Gets or sets the review.</summary>
    public Guid ReviewId { get; set; }

    /// <summary>Gets or sets the model that asked.</summary>
    public OpsAgent Agent { get; set; }

    /// <summary>Gets or sets the generation of the model's transcript that asked for it (see <see cref="OpsTranscript.Generation"/>).</summary>
    public int Generation { get; set; } = 1;

    /// <summary>Gets or sets the model call (0-based) that asked for it.</summary>
    public int Round { get; set; }

    /// <summary>Gets or sets the ordinal among all of the review's tool calls (1-based).</summary>
    public int Ordinal { get; set; }

    /// <summary>Gets or sets the model's id for the call (returned with the result).</summary>
    public string CallId { get; set; } = string.Empty;

    /// <summary>Gets or sets the tool name, as the model wrote it.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets the arguments, as JSON (bounded in size).</summary>
    public string Arguments { get; set; } = "{}";

    /// <summary>Gets or sets the progress.</summary>
    public OpsToolCallStatus Status { get; set; }

    /// <summary>Gets or sets the evidence holding the result.</summary>
    public int? EvidenceOrdinal { get; set; }

    /// <summary>Gets or sets when the model asked for it.</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>Gets or sets when it finished.</summary>
    public DateTimeOffset? CompletedAt { get; set; }
}
