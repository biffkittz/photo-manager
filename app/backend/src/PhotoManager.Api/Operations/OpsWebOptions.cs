namespace PhotoManager.Api.Operations;

/// <summary>What the web tier knows of the operations agent (docs/adr/0016-operations-agent.md). Section <c>Ops</c>.</summary>
public sealed class OpsWebOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "Ops";

    /// <summary>Gets or sets a value indicating whether the workers run the agent (Terraform sets it on both tiers).</summary>
    public bool Enabled { get; set; }

    /// <summary>Gets or sets the workers' daily limit of reviews, for display only (the workers enforce their own).</summary>
    public int MaxReviewsPerDay { get; set; } = 10;

    /// <summary>
    /// Gets or sets the shared token the workers send in <c>X-Canary-Token</c> when calling <c>/api/ops/canary</c>
    /// (Key Vault secret <c>Ops--CanaryToken</c>), or <see langword="null"/> in Development.
    /// </summary>
    public string? CanaryToken { get; set; }
}
