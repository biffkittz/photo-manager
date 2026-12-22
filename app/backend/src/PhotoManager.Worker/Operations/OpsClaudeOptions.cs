namespace PhotoManager.Worker.Operations;

/// <summary>Claude as the operations agent's second opinion. Section <c>Ops:Claude</c>.</summary>
public sealed class OpsClaudeOptions
{
    /// <summary>Gets or sets the Anthropic API key (Key Vault secret <c>Ops--Claude--ApiKey</c>).</summary>
    public string? ApiKey { get; set; }

    /// <summary>Gets or sets the model id.</summary>
    public string Model { get; set; } = "claude-opus-5-5";

    /// <summary>Gets or sets the effort ("low", "medium", "high", "xhigh" or "max"); this model's default is medium.</summary>
    public string Effort { get; set; } = "high";

    /// <summary>Gets or sets the most output tokens of one answer (thinking included).</summary>
    public int MaxTokens { get; set; } = 16_000;

    /// <summary>Gets or sets the per-request timeout; keep it below the model activity's StartToClose (5 minutes).</summary>
    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(200);

    /// <summary>Gets or sets the price per million input tokens, in US dollars (for the cost shown on the page).</summary>
    public decimal InputPricePerMillion { get; set; } = 4m;

    /// <summary>Gets or sets the price per million output tokens, in US dollars.</summary>
    public decimal OutputPricePerMillion { get; set; } = 20m;
}
