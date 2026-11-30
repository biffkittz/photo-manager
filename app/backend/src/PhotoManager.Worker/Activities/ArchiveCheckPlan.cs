namespace PhotoManager.Worker.Activities;

/// <summary>Result of the PlanArchiveCheck activity.</summary>
/// <param name="LibraryPhotos">Photos in the library (ready, archived).</param>
/// <param name="ReadsLastDay">Reads of originals in the last 24 hours.</param>
/// <param name="DailyLimit">The most reads allowed in any 24 hours.</param>
/// <param name="Quota">How many photos this check may read.</param>
public sealed record ArchiveCheckPlan(int LibraryPhotos, int ReadsLastDay, int DailyLimit, int Quota);
