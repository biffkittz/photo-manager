namespace PhotoManager.Core.Workflows;

/// <summary>
/// Input of the <see cref="WorkflowTypes.KeepArchiveFile"/> workflow: an admin has decided that a replaced legacy
/// original (for example re-uploaded with protect.ps1) is right, so the content the archive health check found in it
/// becomes what the photo's original must be (docs/adr/0015-archive-health-check.md).
/// </summary>
/// <param name="PhotoId">The photo.</param>
/// <param name="RequestedBy">Who decided (for the worker's log).</param>
public sealed record KeepArchiveFileInput(Guid PhotoId, string RequestedBy);
