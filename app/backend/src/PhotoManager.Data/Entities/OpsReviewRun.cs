using PhotoManager.Core.Operations;

namespace PhotoManager.Data.Entities;

/// <summary>
/// The ledger the operations agent's daily limits are counted from: one row per review or second opinion, written by a
/// worker before any model is called. Append-only for the workers and invisible to the web tier, which can start
/// workflows but can neither forge nor clear these rows (app/backend/CLAUDE.md, "Limits ... belong in the activity").
/// </summary>
public sealed class OpsReviewRun
{
    /// <summary>Gets or sets the id (UUID v7).</summary>
    public Guid Id { get; set; }

    /// <summary>Gets or sets the review.</summary>
    public Guid ReviewId { get; set; }

    /// <summary>Gets or sets which model's run it was: Gemini's review or Claude's second opinion.</summary>
    public OpsAgent Agent { get; set; }

    /// <summary>Gets or sets when it started.</summary>
    public DateTimeOffset StartedAt { get; set; }
}
