using PhotoManager.Core.Workflows;
using Temporalio.Api.Enums.V1;
using Temporalio.Exceptions;
using Temporalio.Workflows;

namespace PhotoManager.Worker.Workflows;

/// <summary>
/// Started by the nightly archive check schedule: starts the check under its fixed ID (<see cref="WorkflowIds.CheckArchive"/>),
/// the one checks started from the Actions page use too. A schedule appends the scheduled time to the IDs of the
/// workflows it starts, so a check it started directly could run alongside one started by hand, both reading the same
/// photos. Temporal runs one execution per ID at a time: when a check is already running, this night is skipped (that
/// check reads the night's share), and a check started by hand while the nightly one runs is refused.
/// </summary>
[Workflow(WorkflowTypes.NightlyArchiveCheck)]
public sealed class NightlyArchiveCheckWorkflow
{
    /// <summary>Starts tonight's check; it runs on its own once started.</summary>
    /// <returns>Whether a check was started (false when one was already running).</returns>
    [WorkflowRun]
    public async Task<bool> RunAsync()
    {
        var input = new CheckArchiveInput();
        var options = new ChildWorkflowOptions
        {
            Id = WorkflowIds.CheckArchive,
            TaskQueue = TaskQueues.Batch,
            IdReusePolicy = WorkflowIdReusePolicy.AllowDuplicate,
            ParentClosePolicy = Temporalio.Workflows.ParentClosePolicy.Abandon,
        };
        try
        {
            await Workflow.StartChildWorkflowAsync((CheckArchiveWorkflow wf) => wf.RunAsync(input), options);
            return true;
        }
        catch (WorkflowAlreadyStartedException)
        {
            Workflow.Logger.LogInformation("Nightly archive check skipped: a check is already running");
            return false;
        }
    }
}
