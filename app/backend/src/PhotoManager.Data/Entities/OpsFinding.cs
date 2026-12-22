using PhotoManager.Core.Operations;

namespace PhotoManager.Data.Entities;

/// <summary>
/// A finding of an operations review, validated before it was stored (it cites evidence of this review; its text is
/// redacted and bounded). Gemini's findings carry Claude's view of them once Claude has given a second opinion; Claude's
/// own additional findings are rows of their own.
/// </summary>
public sealed class OpsFinding
{
    /// <summary>Gets or sets the id.</summary>
    public Guid Id { get; set; }

    /// <summary>Gets or sets the review.</summary>
    public Guid ReviewId { get; set; }

    /// <summary>Gets or sets the model that wrote it.</summary>
    public OpsAgent Agent { get; set; }

    /// <summary>Gets or sets its number among the model's findings (1-based, most severe first).</summary>
    public int Ordinal { get; set; }

    /// <summary>Gets or sets the severity.</summary>
    public OpsSeverity Severity { get; set; }

    /// <summary>Gets or sets the title.</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>Gets or sets the component.</summary>
    public string Component { get; set; } = string.Empty;

    /// <summary>Gets or sets the root-cause hypothesis.</summary>
    public string Hypothesis { get; set; } = string.Empty;

    /// <summary>Gets or sets the ordinals of the evidence it cites.</summary>
    public List<int> Evidence { get; set; } = [];

    /// <summary>Gets or sets what to check or do next.</summary>
    public List<string> NextActions { get; set; } = [];

    /// <summary>Gets or sets Claude's view of it (Gemini's findings, after a second opinion).</summary>
    public OpsAgreement? Agreement { get; set; }

    /// <summary>Gets or sets Claude's comment on it.</summary>
    public string? AgreementComment { get; set; }

    /// <summary>Gets or sets when it was stored.</summary>
    public DateTimeOffset CreatedAt { get; set; }
}
