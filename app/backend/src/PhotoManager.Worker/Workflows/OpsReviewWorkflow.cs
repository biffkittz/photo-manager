using PhotoManager.Core.Operations;
using PhotoManager.Core.Workflows;
using PhotoManager.Worker.Activities;
using PhotoManager.Worker.Operations;
using Temporalio.Api.Enums.V1;
using Temporalio.Exceptions;
using Temporalio.Workflows;

namespace PhotoManager.Worker.Workflows;

/// <summary>
/// An operations review (docs/adr/0016-operations-agent.md). It reserves the review under the daily limit, runs the
/// fixed snapshot queries in parallel, lets Gemini analyze them and ask for read-only tools (each model call and each
/// tool call its own activity), has Gemini write a structured report, and, when the report has a warning or worse, asks
/// Claude for a second opinion. Limits (tool rounds, tokens, reviews a day) are enforced by the activities from
/// worker-only data. Started from the Operations page under a fixed ID, so only one review runs at a time.
/// </summary>
[Workflow(WorkflowTypes.OpsReview)]
public sealed class OpsReviewWorkflow
{
    // A hard stop for the analysis loop, above any configured tool round limit (the activities enforce the real one).
    private const int MaxRounds = 25;

    /// <summary>Runs a review.</summary>
    /// <param name="input">The review id (chosen by the API) and who asked.</param>
    /// <returns>A task that completes when the review (and any second opinion) has finished.</returns>
    [WorkflowRun]
    public async Task RunAsync(OpsReviewInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var reviewId = input.ReviewId;
        var begin = new OpsBeginInput(reviewId, input.RequestedBy, Workflow.Info.RunId);
        var started = await Workflow.ExecuteActivityAsync((OpsActivities a) => a.BeginReviewAsync(begin), ActivityProfiles.Database());
        if (!started.Started)
        {
            return;
        }

        OpsReportResult report;
        try
        {
            await StageAsync(reviewId, OpsStage.CollectingTelemetry);
            await Workflow.WhenAllAsync(OpsSnapshotCollector.Sections.Select(section => CollectAsync(reviewId, section)));

            await StageAsync(reviewId, OpsStage.Analyzing);
            await AnalyzeAsync(reviewId, OpsAgent.Gemini);

            await StageAsync(reviewId, OpsStage.Reporting);
            var reportInput = new OpsReportInput(reviewId, OpsAgent.Gemini);
            report = await Workflow.ExecuteActivityAsync((OpsActivities a) => a.WriteReportAsync(reportInput), ActivityProfiles.OpsModel());
        }
        catch (Exception ex) when (TemporalException.IsCanceledException(ex))
        {
            await FinishAsync(reviewId, succeeded: false, "The review was cancelled.");
            throw;
        }
        catch (ActivityFailureException ex)
        {
            await FinishAsync(reviewId, succeeded: false, $"The review failed: {ActivityErrors.UserMessage(ex)}");
            throw;
        }

        await FinishAsync(reviewId, succeeded: true, message: null);

        // A warning or worse is worth a second opinion. It runs under its own ID, the one the Operations page's button uses,
        // so the two never run together; its failure is recorded on the review and does not fail it.
        if (report.Highest >= OpsSeverity.Warning)
        {
            var secondOpinion = new OpsSecondOpinionInput(reviewId, OpsActivities.Automatic);
            try
            {
                await Workflow.ExecuteChildWorkflowAsync(
                    (OpsSecondOpinionWorkflow wf) => wf.RunAsync(secondOpinion),
                    new ChildWorkflowOptions
                    {
                        Id = WorkflowIds.OpsSecondOpinion(reviewId),
                        TaskQueue = TaskQueues.Ops,
                        IdReusePolicy = WorkflowIdReusePolicy.AllowDuplicate,
                    });
            }
            catch (Exception ex) when (ex is ChildWorkflowFailureException or WorkflowAlreadyStartedException)
            {
                Workflow.Logger.LogWarning("The automatic second opinion on review {ReviewId} did not complete", reviewId);
            }
        }
    }

    /// <summary>
    /// The analysis loop shared with the second opinion: a model call, then the tools it asked for (in parallel), until it
    /// is done or a limit stops it.
    /// </summary>
    /// <param name="reviewId">The review.</param>
    /// <param name="agent">The model.</param>
    /// <returns>A task.</returns>
    internal static async Task AnalyzeAsync(Guid reviewId, OpsAgent agent)
    {
        for (var round = 0; round < MaxRounds; round++)
        {
            var turnInput = new OpsTurnInput(reviewId, agent, round);
            var turn = await Workflow.ExecuteActivityAsync((OpsActivities a) => a.TakeTurnAsync(turnInput), ActivityProfiles.OpsModel());
            if (turn.Done)
            {
                return;
            }

            await Workflow.WhenAllAsync(turn.ToolCalls.Select(call => RunToolAsync(reviewId, call)));
        }
    }

    private static Task RunToolAsync(Guid reviewId, Guid toolCallId)
    {
        var input = new OpsToolInput(reviewId, toolCallId);
        return Workflow.ExecuteActivityAsync((OpsActivities a) => a.RunToolAsync(input), ActivityProfiles.OpsSource());
    }

    private static Task CollectAsync(Guid reviewId, string section)
    {
        var input = new OpsSnapshotInput(reviewId, section);
        return Workflow.ExecuteActivityAsync((OpsActivities a) => a.CollectSnapshotAsync(input), ActivityProfiles.OpsSource());
    }

    private static Task StageAsync(Guid reviewId, OpsStage stage)
    {
        var input = new OpsStageInput(reviewId, stage);
        return Workflow.ExecuteActivityAsync((OpsActivities a) => a.SetStageAsync(input), ActivityProfiles.Database());
    }

    private static Task FinishAsync(Guid reviewId, bool succeeded, string? message)
    {
        var input = new OpsFinishInput(reviewId, succeeded, message);
        return Workflow.ExecuteActivityAsync((OpsActivities a) => a.FinishReviewAsync(input), ActivityProfiles.DatabaseUntilDone());
    }
}
