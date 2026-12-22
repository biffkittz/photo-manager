using PhotoManager.Core.Workflows;
using PhotoManager.Worker.Activities;
using Temporalio.Common;
using Temporalio.Workflows;

namespace PhotoManager.Worker.Workflows;

/// <summary>
/// The canary workflow (docs/adr/0016-operations-agent.md): started every minute by the canary prober while the
/// failing-workflow drill runs, so the operations agent can be tested on a workflow that fails, without touching photo
/// work. Its one activity fails while the drill runs.
/// </summary>
[Workflow(WorkflowTypes.OpsCanary)]
public sealed class OpsCanaryWorkflow
{
    /// <summary>Runs the canary check.</summary>
    /// <returns>A task.</returns>
    [WorkflowRun]
    public Task RunAsync() =>
        Workflow.ExecuteActivityAsync(
            (OpsActivities a) => a.CheckCanaryAsync(),
            new ActivityOptions
            {
                StartToCloseTimeout = TimeSpan.FromSeconds(30),
                RetryPolicy = new RetryPolicy { MaximumAttempts = 2, InitialInterval = TimeSpan.FromSeconds(1) },
            });
}
