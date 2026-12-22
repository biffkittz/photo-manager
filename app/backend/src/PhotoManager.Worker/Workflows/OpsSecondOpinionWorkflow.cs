using PhotoManager.Core.Operations;
using PhotoManager.Core.Workflows;
using PhotoManager.Worker.Activities;
using Temporalio.Exceptions;
using Temporalio.Workflows;

namespace PhotoManager.Worker.Workflows;

/// <summary>
/// Claude's second opinion on a completed operations review: started by the review itself when it found a warning or
/// worse, or from the Operations page. Claude reads the review's evidence and Gemini's report, may call a few tools, and
/// writes its verdict on each finding plus any finding Gemini missed. Under its own daily limit.
/// </summary>
[Workflow(WorkflowTypes.OpsSecondOpinion)]
public sealed class OpsSecondOpinionWorkflow
{
    /// <summary>Runs a second opinion.</summary>
    /// <param name="input">The review and who asked.</param>
    /// <returns>A task that completes when the second opinion is recorded.</returns>
    [WorkflowRun]
    public async Task RunAsync(OpsSecondOpinionInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var reviewId = input.ReviewId;
        var begin = new OpsBeginInput(reviewId, input.RequestedBy, Workflow.Info.RunId);
        var started = await Workflow.ExecuteActivityAsync((OpsActivities a) => a.BeginSecondOpinionAsync(begin), ActivityProfiles.Database());
        if (!started.Started)
        {
            return;
        }

        try
        {
            await OpsReviewWorkflow.AnalyzeAsync(reviewId, OpsAgent.Claude);
            var reportInput = new OpsReportInput(reviewId, OpsAgent.Claude);
            await Workflow.ExecuteActivityAsync((OpsActivities a) => a.WriteReportAsync(reportInput), ActivityProfiles.OpsModel());
        }
        catch (Exception ex) when (TemporalException.IsCanceledException(ex))
        {
            await FinishAsync(reviewId, succeeded: false, "The second opinion was cancelled.");
            throw;
        }
        catch (ActivityFailureException ex)
        {
            await FinishAsync(reviewId, succeeded: false, $"The second opinion failed: {ActivityErrors.UserMessage(ex)}");
            throw;
        }

        await FinishAsync(reviewId, succeeded: true, message: null);
    }

    private static Task FinishAsync(Guid reviewId, bool succeeded, string? message)
    {
        var input = new OpsFinishInput(reviewId, succeeded, message);
        return Workflow.ExecuteActivityAsync((OpsActivities a) => a.FinishSecondOpinionAsync(input), ActivityProfiles.DatabaseUntilDone());
    }
}
