namespace PhotoManager.Worker.Activities;

/// <summary>Input of the activity that collects one snapshot section.</summary>
/// <param name="ReviewId">The review.</param>
/// <param name="Section">One of <c>OpsSnapshotCollector.Sections</c>.</param>
public sealed record OpsSnapshotInput(Guid ReviewId, string Section);
