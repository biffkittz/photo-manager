using Temporalio.Workflows;

namespace PhotoManager.Worker.Tests.Workflows;

/// <summary>Holds a workflow ID until terminated (stands in for a long check running under that ID).</summary>
[Workflow("Waiting")]
public sealed class WaitingWorkflow
{
    /// <summary>Waits forever.</summary>
    /// <returns>Never completes.</returns>
    [WorkflowRun]
    public Task RunAsync() => Workflow.WaitConditionAsync(() => false);
}
