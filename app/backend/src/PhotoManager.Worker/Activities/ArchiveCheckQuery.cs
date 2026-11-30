namespace PhotoManager.Worker.Activities;

/// <summary>Input of the FindArchiveCheckCandidates activity.</summary>
/// <param name="Limit">Batch size.</param>
/// <param name="Skip">Photos this check has already read or tried to: skipped, so no check reads a photo twice.</param>
public sealed record ArchiveCheckQuery(int Limit, IReadOnlyList<Guid>? Skip = null);
