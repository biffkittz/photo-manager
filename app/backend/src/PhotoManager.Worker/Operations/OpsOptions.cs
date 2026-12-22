namespace PhotoManager.Worker.Operations;

/// <summary>
/// The operations agent (docs/adr/0016-operations-agent.md). Section <c>Ops</c>. Off unless <see cref="Enabled"/> is set,
/// so a worker without the agent's keys and Azure settings still runs the photo pipeline.
/// </summary>
public sealed class OpsOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "Ops";

    /// <summary>Gets or sets a value indicating whether the worker runs the operations agent and its canary.</summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether to use scripted models and sample telemetry instead of Gemini, Claude and
    /// Azure (development only; nothing leaves the machine).
    /// </summary>
    public bool UseFake { get; set; }

    /// <summary>Gets or sets the Gemini settings (the model that does every review).</summary>
    public OpsGeminiOptions Gemini { get; set; } = new();

    /// <summary>Gets or sets the Claude settings (the model consulted for a second opinion).</summary>
    public OpsClaudeOptions Claude { get; set; } = new();

    /// <summary>Gets or sets what the agent may read in Azure.</summary>
    public OpsAzureOptions Azure { get; set; } = new();

    /// <summary>
    /// Gets or sets the most reviews in any 24 hours. Counted by the worker from a ledger only workers write, before any
    /// model is called, so it holds whatever starts the workflows.
    /// </summary>
    public int MaxReviewsPerDay { get; set; } = 10;

    /// <summary>Gets or sets the most second opinions in any 24 hours (counted the same way).</summary>
    public int MaxSecondOpinionsPerDay { get; set; } = 10;

    /// <summary>Gets or sets how many times Gemini may ask for tools in one review.</summary>
    public int MaxToolRounds { get; set; } = 8;

    /// <summary>Gets or sets how many times Claude may ask for tools in one second opinion.</summary>
    public int MaxSecondOpinionToolRounds { get; set; } = 2;

    /// <summary>Gets or sets how many tool calls one model answer may make; calls beyond it are refused.</summary>
    public int MaxToolCallsPerRound { get; set; } = 6;

    /// <summary>Gets or sets the input token budget of a review (Gemini's calls, the report included).</summary>
    public long MaxInputTokensPerReview { get; set; } = 300_000;

    /// <summary>Gets or sets the input token budget of a second opinion (Claude's calls, its report included).</summary>
    public long MaxInputTokensPerSecondOpinion { get; set; } = 150_000;

    /// <summary>Gets or sets the most characters of one piece of evidence (a query or tool result) the models see.</summary>
    public int MaxEvidenceCharacters { get; set; } = 12_000;

    /// <summary>
    /// Gets or sets the canary endpoint the worker calls every <see cref="CanaryInterval"/> (the site's
    /// <c>/api/ops/canary</c>), or <see langword="null"/> for no canary.
    /// </summary>
    public Uri? CanaryUrl { get; set; }

    /// <summary>
    /// Gets or sets the shared token sent in the <c>X-Canary-Token</c> header when calling <see cref="CanaryUrl"/>
    /// (Key Vault secret <c>Ops--CanaryToken</c>), or <see langword="null"/> in Development when no token is configured.
    /// </summary>
    public string? CanaryToken { get; set; }

    /// <summary>Gets or sets how often the canary is called.</summary>
    public TimeSpan CanaryInterval { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>Gets or sets the concurrent activity slots on the operations queue.</summary>
    public int MaxConcurrentActivities { get; set; } = 4;
}
