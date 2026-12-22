using System.Globalization;
using PhotoManager.Core.Domain;

namespace PhotoManager.Core.Workflows;

/// <summary>
/// Deterministic workflow IDs. Deriving IDs from domain identifiers makes workflow starts idempotent:
/// a retried HTTP request or a double click resolves to the same execution instead of duplicating work.
/// </summary>
public static class WorkflowIds
{
    /// <summary>ID of the Temporal Schedule that triggers the nightly re-index.</summary>
    public const string NightlyReindexSchedule = "nightly-reindex";

    /// <summary>Singleton ID of the archive re-index workflow.</summary>
    public const string ReindexArchive = "reindex-archive";

    /// <summary>ID of the Temporal Schedule that triggers the nightly archive health check.</summary>
    public const string NightlyArchiveCheckSchedule = "nightly-archive-check";

    /// <summary>
    /// Singleton ID of the archive health check workflow, whether started from the Actions page or by the nightly
    /// schedule (through <see cref="NightlyArchiveCheck"/>): Temporal runs one execution per ID at a time, so two checks
    /// never overlap.
    /// </summary>
    public const string CheckArchive = "check-archive";

    /// <summary>
    /// ID of the workflow the nightly schedule starts (Temporal appends the scheduled time). A schedule cannot start
    /// <see cref="CheckArchive"/> itself under that fixed ID, so this one does.
    /// </summary>
    public const string NightlyArchiveCheck = "start-nightly-archive-check";

    /// <summary>
    /// Singleton ID of the operations review workflow: one review runs at a time, and a second start while one runs is
    /// refused (docs/adr/0016-operations-agent.md).
    /// </summary>
    public const string OpsReview = "ops-review";

    /// <summary>Gets the ingest workflow ID for a photo.</summary>
    /// <param name="photoId">The photo identifier.</param>
    /// <returns>The workflow ID.</returns>
    public static string PhotoIngest(Guid photoId) => Format("photo-ingest", photoId);

    /// <summary>Gets the download preparation workflow ID.</summary>
    /// <param name="downloadId">The download identifier.</param>
    /// <returns>The workflow ID.</returns>
    public static string PrepareDownload(Guid downloadId) => Format("download", downloadId);

    /// <summary>Gets the rendition workflow ID for a photo.</summary>
    /// <param name="photoId">The photo identifier.</param>
    /// <returns>The workflow ID.</returns>
    public static string EnsureRenditions(Guid photoId) => Format("renditions", photoId);

    /// <summary>Gets the describe workflow ID for a photo.</summary>
    /// <param name="photoId">The photo identifier.</param>
    /// <returns>The workflow ID.</returns>
    public static string DescribePhoto(Guid photoId) => Format("describe", photoId);

    /// <summary>Gets the ID of the workflow that keeps a replaced legacy original as its photo's content.</summary>
    /// <param name="photoId">The photo identifier.</param>
    /// <returns>The workflow ID.</returns>
    public static string KeepArchiveFile(Guid photoId) => Format("keep-archive-file", photoId);

    /// <summary>
    /// Gets the ID of Claude's second opinion on a review, whether the review asked for it or an admin did: Temporal runs
    /// one execution per ID at a time, so the two never run together.
    /// </summary>
    /// <param name="reviewId">The review.</param>
    /// <returns>The workflow ID.</returns>
    public static string OpsSecondOpinion(Guid reviewId) => Format("ops-second-opinion", reviewId);

    /// <summary>Gets the ID of the canary workflow for a minute: every worker replica starts the same one.</summary>
    /// <param name="minute">The minute (UTC).</param>
    /// <returns>The workflow ID.</returns>
    public static string OpsCanary(DateTimeOffset minute) =>
        string.Create(CultureInfo.InvariantCulture, $"ops-canary-{minute.UtcDateTime:yyyyMMddHHmm}");

    /// <summary>Gets the singleton backfill workflow ID for a job kind.</summary>
    /// <param name="kind">The backfill kind.</param>
    /// <returns>The workflow ID.</returns>
    public static string Backfill(JobKind kind) =>
        string.Create(CultureInfo.InvariantCulture, $"backfill-{kind.ToString().ToLowerInvariant()}");

    private static string Format(string prefix, Guid id) =>
        string.Create(CultureInfo.InvariantCulture, $"{prefix}-{id:N}");
}
