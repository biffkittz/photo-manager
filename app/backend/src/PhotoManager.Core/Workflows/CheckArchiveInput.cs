namespace PhotoManager.Core.Workflows;

/// <summary>
/// Input (and continue-as-new state) of the <see cref="WorkflowTypes.CheckArchive"/> workflow, which reads a share of
/// the library's originals back from the archive and verifies them, one batch per run.
/// </summary>
/// <param name="JobId">Job record tracking this run; <see langword="null"/> when started by the schedule (the workflow creates one).</param>
/// <param name="StartedAt">When the check began (set on the first run, so continued runs know they are continued).</param>
/// <param name="Remaining">Photos this check may still read (set on the first run from the library size and the daily limit).</param>
/// <param name="Progress">Counters carried across continue-as-new.</param>
/// <param name="Attempted">
/// Photos this check has already read or tried to: its later batches skip them, so it never reads a photo twice. That
/// includes photos it could not check (the archive or database failed through every retry), which nothing records and
/// which would otherwise head every later batch again. Only this check's own photos are skipped, never by time, so a
/// photo restored right after an earlier check is read again by the next one.
/// </param>
public sealed record CheckArchiveInput(
    Guid? JobId = null,
    DateTimeOffset? StartedAt = null,
    int? Remaining = null,
    CheckArchiveProgress? Progress = null,
    IReadOnlyList<Guid>? Attempted = null);
