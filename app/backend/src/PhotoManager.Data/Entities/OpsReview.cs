using PhotoManager.Core.Operations;

namespace PhotoManager.Data.Entities;

/// <summary>
/// One operations review (docs/adr/0016-operations-agent.md): a telemetry snapshot, Gemini's analysis and report, and
/// Claude's second opinion when one was asked for. Written by the workers alone; the web tier reads it for the
/// Operations page.
/// </summary>
public sealed class OpsReview : ITimestamped
{
    /// <summary>Gets or sets the id (chosen by the API when it starts the review).</summary>
    public Guid Id { get; set; }

    /// <summary>Gets or sets the run id of the review's workflow.</summary>
    public string? WorkflowRunId { get; set; }

    /// <summary>Gets or sets the login of the admin who asked for the review.</summary>
    public string RequestedBy { get; set; } = string.Empty;

    /// <summary>Gets or sets the status.</summary>
    public OpsReviewStatus Status { get; set; }

    /// <summary>Gets or sets the step the review is at.</summary>
    public OpsStage Stage { get; set; }

    /// <summary>Gets or sets when the review started.</summary>
    public DateTimeOffset StartedAt { get; set; }

    /// <summary>Gets or sets when the review finished (its second opinion may finish later).</summary>
    public DateTimeOffset? CompletedAt { get; set; }

    /// <summary>Gets or sets Gemini's overall verdict.</summary>
    public OpsVerdict? Verdict { get; set; }

    /// <summary>Gets or sets Gemini's summary, or why the review failed.</summary>
    public string? Summary { get; set; }

    /// <summary>Gets or sets the Gemini model that did the review.</summary>
    public string Model { get; set; } = string.Empty;

    /// <summary>Gets or sets how many times Gemini asked for tools.</summary>
    public int ToolRounds { get; set; }

    /// <summary>Gets or sets Gemini's input tokens.</summary>
    public long InputTokens { get; set; }

    /// <summary>Gets or sets Gemini's output tokens (thinking included).</summary>
    public long OutputTokens { get; set; }

    /// <summary>Gets or sets the estimated cost of Gemini's calls, in US dollars.</summary>
    public decimal CostUsd { get; set; }

    /// <summary>Gets or sets how many of Gemini's findings were left out (invalid or citing no evidence).</summary>
    public int DroppedFindings { get; set; }

    /// <summary>
    /// Gets or sets the health tiles of the snapshot (JSON object keyed by signal), computed with fixed thresholds from
    /// the snapshot's queries, never by a model.
    /// </summary>
    public string Signals { get; set; } = "{}";

    /// <summary>Gets or sets the fault drill that was running when the review started, if any (the agent is not told).</summary>
    public Guid? FaultDrillId { get; set; }

    /// <summary>Gets or sets the scenario of that drill.</summary>
    public FaultScenario? FaultScenario { get; set; }

    /// <summary>Gets or sets whether Gemini's findings named the drill's symptom (see <c>FaultScenarios.IsDetected</c>).</summary>
    public bool? FaultDetected { get; set; }

    /// <summary>Gets or sets whether Claude has reviewed this review.</summary>
    public OpsSecondOpinionState SecondOpinionState { get; set; }

    /// <summary>Gets or sets the run id of the latest second opinion's workflow (a retried start is recognized by it).</summary>
    public string? SecondOpinionRunId { get; set; }

    /// <summary>Gets or sets who asked for the second opinion (an admin's login, or <c>automatic</c>).</summary>
    public string? SecondOpinionRequestedBy { get; set; }

    /// <summary>Gets or sets the Claude model that gave the second opinion.</summary>
    public string? SecondOpinionModel { get; set; }

    /// <summary>Gets or sets Claude's overall verdict.</summary>
    public OpsVerdict? SecondOpinionVerdict { get; set; }

    /// <summary>Gets or sets Claude's summary, or why the second opinion failed.</summary>
    public string? SecondOpinionSummary { get; set; }

    /// <summary>Gets or sets Claude's input tokens.</summary>
    public long SecondOpinionInputTokens { get; set; }

    /// <summary>Gets or sets Claude's output tokens (thinking included).</summary>
    public long SecondOpinionOutputTokens { get; set; }

    /// <summary>Gets or sets the estimated cost of Claude's calls, in US dollars.</summary>
    public decimal SecondOpinionCostUsd { get; set; }

    /// <summary>Gets or sets whether Claude's findings, or its agreement with Gemini's, named the drill's symptom.</summary>
    public bool? SecondOpinionFaultDetected { get; set; }

    /// <summary>Gets or sets when the second opinion finished.</summary>
    public DateTimeOffset? SecondOpinionCompletedAt { get; set; }

    /// <inheritdoc />
    public DateTimeOffset CreatedAt { get; set; }

    /// <inheritdoc />
    public DateTimeOffset UpdatedAt { get; set; }
}
