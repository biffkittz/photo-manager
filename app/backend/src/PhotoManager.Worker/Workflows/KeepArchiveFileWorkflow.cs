using PhotoManager.Core.Workflows;
using PhotoManager.Worker.Activities;
using Temporalio.Workflows;

namespace PhotoManager.Worker.Workflows;

/// <summary>
/// Keeps a replaced legacy original as its photo's content, on an admin's decision from the Actions page
/// (docs/adr/0015-archive-health-check.md). The web tier cannot write check results, so the decision is recorded here;
/// the activity checks again that the photo may be kept.
/// </summary>
[Workflow(WorkflowTypes.KeepArchiveFile)]
public sealed class KeepArchiveFileWorkflow
{
    /// <summary>Records the decision.</summary>
    /// <param name="input">The photo, and who decided.</param>
    /// <returns>A task that completes when the decision is recorded.</returns>
    [WorkflowRun]
    public Task RunAsync(KeepArchiveFileInput input) =>
        Workflow.ExecuteActivityAsync((ArchiveCheckActivities a) => a.KeepArchivedFileAsync(input), ActivityProfiles.Database());
}
