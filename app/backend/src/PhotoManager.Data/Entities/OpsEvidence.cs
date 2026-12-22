using PhotoManager.Core.Operations;

namespace PhotoManager.Data.Entities;

/// <summary>
/// One piece of evidence of an operations review: the redacted result of a snapshot query or of a tool call a model asked
/// for. Models cite it by label (<c>E</c> + <see cref="Ordinal"/>); the Operations page shows it, with the link the
/// workers built for it (never a link a model wrote).
/// </summary>
public sealed class OpsEvidence
{
    /// <summary>Gets or sets the id.</summary>
    public Guid Id { get; set; }

    /// <summary>Gets or sets the review.</summary>
    public Guid ReviewId { get; set; }

    /// <summary>Gets or sets the ordinal within the review (snapshot sections first, then tool calls in order).</summary>
    public int Ordinal { get; set; }

    /// <summary>Gets or sets the snapshot section or tool that produced it.</summary>
    public string Source { get; set; } = string.Empty;

    /// <summary>Gets or sets a one-line description of what was queried.</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>Gets or sets whether the query ran.</summary>
    public OpsEvidenceStatus Status { get; set; }

    /// <summary>Gets or sets the redacted result (bounded in size), as the models saw it.</summary>
    public string Detail { get; set; } = string.Empty;

    /// <summary>Gets or sets a link to the source in the Azure portal, built by the workers from known resource ids.</summary>
    public string? Link { get; set; }

    /// <summary>Gets or sets when it was collected.</summary>
    public DateTimeOffset CreatedAt { get; set; }
}
