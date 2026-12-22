namespace PhotoManager.Worker.Operations;

/// <summary>Gemini as the operations agent's reviewer. Section <c>Ops:Gemini</c>.</summary>
public sealed class OpsGeminiOptions
{
    /// <summary>
    /// Gets or sets the API key of a paid-tier Gemini project (Key Vault secret <c>Ops--Gemini--ApiKey</c>). Separate from
    /// the photo describer's key, so the agent has its own quota and can be revoked alone.
    /// </summary>
    public string? ApiKey { get; set; }

    /// <summary>Gets or sets the model id (pinned, never a "-latest" alias).</summary>
    public string Model { get; set; } = "gemini-4-neon";

    /// <summary>Gets or sets the thinking level ("low", "medium", "high" or "xhigh").</summary>
    public string ThinkingLevel { get; set; } = "medium";

    /// <summary>Gets or sets the per-request timeout; keep it below the model activity's StartToClose (5 minutes).</summary>
    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(150);

    /// <summary>Gets or sets the most output tokens of one answer (thinking included).</summary>
    public int MaxOutputTokens { get; set; } = 16_000;

    /// <summary>Gets or sets the price per million input tokens, in US dollars (for the cost shown on the page).</summary>
    public decimal InputPricePerMillion { get; set; } = 3m;

    /// <summary>Gets or sets the price per million output tokens, in US dollars.</summary>
    public decimal OutputPricePerMillion { get; set; } = 15m;
}
