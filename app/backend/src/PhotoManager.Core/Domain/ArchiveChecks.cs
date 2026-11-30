namespace PhotoManager.Core.Domain;

/// <summary>
/// Pace of the archive health check (docs/adr/0015-archive-health-check.md): every library photo's original is read
/// back, decrypted and compared with its recorded content once per <see cref="Cycle"/>, a share of the library each
/// night. Shared by the worker (which paces the reads) and the web tier (which reports on them).
/// </summary>
public static class ArchiveChecks
{
    /// <summary>How long a full pass over the library takes: each night checks about 1/90 of it.</summary>
    public static readonly TimeSpan Cycle = TimeSpan.FromDays(90);

    /// <summary>The fewest photos a run checks (one batch), so a small library is not checked one photo a night.</summary>
    public const int MinPhotosPerRun = 25;

    /// <summary>
    /// How many runs' worth of reads the workers allow in any 24 hours: the nightly run plus two started from the
    /// Actions page. The workers count every read of an original (retries included) in a ledger only they write, and
    /// refuse a read beyond the limit, so even a compromised web tier cannot have the archive read back faster.
    /// </summary>
    public const int RunsPerDay = 3;

    /// <summary>How many photos one run checks: a night's share of a full pass.</summary>
    /// <param name="libraryPhotos">Photos in the library (archived, ready).</param>
    /// <returns>The share, at most the whole library.</returns>
    public static int PhotosPerRun(int libraryPhotos)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(libraryPhotos);
        var share = (int)Math.Ceiling(libraryPhotos / Cycle.TotalDays);
        return Math.Min(libraryPhotos, Math.Max(MinPhotosPerRun, share));
    }

    /// <summary>
    /// The most reads of originals in any 24 hours: <see cref="RunsPerDay"/> shares, but never more than
    /// <paramref name="maxReadsPerDay"/>, a fixed ceiling from the workers' configuration. The ceiling matters because
    /// the web tier can add photo rows: it must not be able to raise the limit by inflating the library.
    /// </summary>
    /// <param name="libraryPhotos">Photos in the library.</param>
    /// <param name="maxReadsPerDay">The workers' fixed ceiling.</param>
    /// <returns>The daily limit.</returns>
    public static int DailyLimit(int libraryPhotos, int maxReadsPerDay)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxReadsPerDay);
        return Math.Min(RunsPerDay * PhotosPerRun(libraryPhotos), maxReadsPerDay);
    }

    /// <summary>How many photos a run starting now may check.</summary>
    /// <param name="libraryPhotos">Photos in the library.</param>
    /// <param name="readsLastDay">Reads of originals in the last 24 hours (every read counts, of the same photo too).</param>
    /// <param name="maxReadsPerDay">The workers' fixed ceiling.</param>
    /// <returns>A run's share, less whatever the daily limit no longer allows.</returns>
    public static int Quota(int libraryPhotos, int readsLastDay, int maxReadsPerDay) =>
        Math.Max(0, Math.Min(PhotosPerRun(libraryPhotos), DailyLimit(libraryPhotos, maxReadsPerDay) - readsLastDay));
}
