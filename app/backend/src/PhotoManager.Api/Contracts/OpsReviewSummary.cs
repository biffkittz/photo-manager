using PhotoManager.Core.Operations;

namespace PhotoManager.Api.Contracts;

/// <summary>An operations review in a list (docs/adr/0016-operations-agent.md).</summary>
/// <param name="Id">The review.</param>
/// <param name="RequestedBy">Who asked for it.</param>
/// <param name="Status">Its status.</param>
/// <param name="Stage">The step it is at.</param>
/// <param name="StartedAt">When it started.</param>
/// <param name="CompletedAt">When it finished.</param>
/// <param name="Verdict">Gemini's overall verdict.</param>
/// <param name="Summary">Gemini's summary, or why the review failed.</param>
/// <param name="Findings">How many findings Gemini reported.</param>
/// <param name="Highest">The most severe of them.</param>
/// <param name="Drill">The fault drill running when the review started, if any.</param>
/// <param name="DrillDetected">Whether Gemini's findings named the drill's symptom.</param>
/// <param name="SecondOpinion">Whether Claude has reviewed it.</param>
/// <param name="SecondOpinionVerdict">Claude's overall verdict.</param>
/// <param name="SecondOpinionDrillDetected">Whether Claude's findings (or the ones it agreed with) named the drill's symptom.</param>
/// <param name="CostUsd">Estimated cost of both models' calls, in US dollars.</param>
public sealed record OpsReviewSummary(
    Guid Id,
    string RequestedBy,
    OpsReviewStatus Status,
    OpsStage Stage,
    DateTimeOffset StartedAt,
    DateTimeOffset? CompletedAt,
    OpsVerdict? Verdict,
    string? Summary,
    int Findings,
    OpsSeverity? Highest,
    FaultScenario? Drill,
    bool? DrillDetected,
    OpsSecondOpinionState SecondOpinion,
    OpsVerdict? SecondOpinionVerdict,
    bool? SecondOpinionDrillDetected,
    decimal CostUsd);
