using PhotoManager.Core.Operations;

namespace PhotoManager.Data.Entities;

/// <summary>
/// A model's conversation during an operations review, in the model's own message format (JSON), so each model call can
/// run as its own Temporal activity and a retry resumes where the last call ended. Only the workers read or write it; it
/// is emptied when the review (or second opinion) ends, as the evidence and findings keep what matters.
/// </summary>
public sealed class OpsTranscript
{
    /// <summary>Gets or sets the review.</summary>
    public Guid ReviewId { get; set; }

    /// <summary>Gets or sets the model.</summary>
    public OpsAgent Agent { get; set; }

    /// <summary>
    /// Gets or sets which run of the model this is (1 for the first): a second opinion that failed can be asked for again,
    /// and starts over with the next generation, so tool calls of the failed run are never sent to the new one.
    /// </summary>
    public int Generation { get; set; } = 1;

    /// <summary>Gets or sets the messages so far (a JSON array in the model's format).</summary>
    public string Messages { get; set; } = "[]";

    /// <summary>Gets or sets how many model calls were made.</summary>
    public int Calls { get; set; }

    /// <summary>Gets or sets whether the last call ended the analysis (no tool calls, or a limit reached).</summary>
    public bool Done { get; set; }

    /// <summary>Gets or sets the input tokens of all calls.</summary>
    public long InputTokens { get; set; }

    /// <summary>Gets or sets the output tokens of all calls (thinking included).</summary>
    public long OutputTokens { get; set; }

    /// <summary>Gets or sets the input tokens of the last call (the budget's estimate of the next).</summary>
    public long LastInputTokens { get; set; }

    /// <summary>Gets or sets when it last changed.</summary>
    public DateTimeOffset UpdatedAt { get; set; }
}
