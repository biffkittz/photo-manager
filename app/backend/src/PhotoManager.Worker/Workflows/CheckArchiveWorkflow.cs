using System.Globalization;
using PhotoManager.Core.Domain;
using PhotoManager.Core.Workflows;
using PhotoManager.Worker.Activities;
using Temporalio.Exceptions;
using Temporalio.Workflows;

namespace PhotoManager.Worker.Workflows;

/// <summary>
/// The archive health check (docs/adr/0015-archive-health-check.md): reads a night's share of the library's originals
/// back from the archive and verifies each one, so every original is checked once per <see cref="ArchiveChecks.Cycle"/>.
/// The first run sizes the check (bounded by a daily limit the workers enforce); each run then checks one batch with
/// small parallelism and continues-as-new, as the backfill does. A photo that cannot be checked (outage) is counted,
/// skipped by the rest of the check and left due for the next one; several in a row stop the check, as the archive is
/// then probably unavailable. A photo that left the library meanwhile is skipped and not counted. A damaged original
/// is recorded on the photo's check, never as a failure of the job. The read activity enforces the daily limit itself,
/// whatever this workflow's input says; when it refuses a read, the check stops. Triggered nightly by a Temporal
/// Schedule and from the Actions page.
/// </summary>
[Workflow(WorkflowTypes.CheckArchive)]
public sealed class CheckArchiveWorkflow
{
    private const int BatchSize = 25;

    // Two reads at a time: the batch queue is shared with re-indexing and backfills, and Wasabi reads are the slow part.
    private const int Parallelism = 2;

    // Photos in a row (within a batch) that could not be checked, each through every retry, before the check gives up:
    // the archive or database is then most likely down, and every retry still counts toward the daily limit. Three
    // groups, so one or two photos that keep failing on their own never stop a check.
    private const int MaxFailuresInARow = 6;

    private const string StoppedAtLimit = " The daily limit of archive reads was reached, so the check stopped there. The nightly check carries on tomorrow.";

    /// <summary>Runs (or continues) an archive health check.</summary>
    /// <param name="input">Job, start, remaining quota and counters.</param>
    /// <returns>Final counters.</returns>
    [WorkflowRun]
    public async Task<CheckArchiveProgress> RunAsync(CheckArchiveInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var jobId = input.JobId ?? Workflow.NewGuid();
        var startedAt = input.StartedAt ?? new DateTimeOffset(Workflow.UtcNow, TimeSpan.Zero);
        var progress = input.Progress ?? new CheckArchiveProgress();
        if (input.StartedAt is null)
        {
            await Workflow.ExecuteActivityAsync(
                (MaintenanceActivities a) => a.EnsureJobAsync(new EnsureJobInput(jobId, JobKind.CheckArchive, Workflow.Info.WorkflowId, Workflow.Info.FirstExecutionRunId)),
                ActivityProfiles.Database());
        }

        try
        {
            int remaining;
            if (input.Remaining is { } left)
            {
                remaining = left;
            }
            else
            {
                var plan = await Workflow.ExecuteActivityAsync((ArchiveCheckActivities a) => a.PlanArchiveCheckAsync(), ActivityProfiles.Database());
                if (plan.Quota == 0)
                {
                    await RecordAsync(jobId, JobStatus.Completed, progress, NothingToCheck(plan), detached: false);
                    return progress;
                }

                remaining = plan.Quota;
            }

            // The photos this check has read or tried to: skipped by its later batches. Nothing is skipped by time, so a
            // photo restored after an earlier check (even a minute ago) is read again.
            var attempted = new List<Guid>(input.Attempted ?? []);
            var query = new ArchiveCheckQuery(Math.Min(BatchSize, remaining), attempted.ToArray());
            var batch = await Workflow.ExecuteActivityAsync((ArchiveCheckActivities a) => a.FindArchiveCheckCandidatesAsync(query), ActivityProfiles.Database());
            var read = 0;
            var failedInARow = 0;
            var limitReached = false;
            foreach (var group in batch.Chunk(Parallelism))
            {
                var outcomes = await Workflow.WhenAllAsync(group.Select(CheckAsync));
                for (var i = 0; i < group.Length; i++)
                {
                    var (outcome, result) = outcomes[i];
                    switch (outcome)
                    {
                        case Outcome.Checked:
                            progress = Add(progress, result);
                            attempted.Add(group[i]);
                            read++;
                            failedInARow = 0;
                            break;
                        case Outcome.Failed:
                            progress = progress with { NotChecked = progress.NotChecked + 1 };
                            attempted.Add(group[i]);
                            read++;
                            failedInARow++;
                            break;
                        case Outcome.LimitReached:
                            limitReached = true;
                            break;
                        case Outcome.LeftLibrary:
                        default:
                            // Left the library meanwhile (found missing, hidden as a copy): no longer due, and not read.
                            break;
                    }
                }

                if (limitReached)
                {
                    await RecordAsync(jobId, JobStatus.Completed, progress, Summary(progress) + StoppedAtLimit, detached: false);
                    return progress;
                }

                if (failedInARow >= MaxFailuresInARow)
                {
                    await RecordAsync(jobId, JobStatus.Failed, progress, Unavailable(progress), detached: false);
                    return progress;
                }
            }

            // A short batch means nothing else is due: this check has read (or tried) every library photo. Photos that
            // left the library meanwhile were not read, so they leave the share to others.
            remaining -= read;
            if (batch.Count < query.Limit || remaining <= 0)
            {
                await RecordAsync(jobId, JobStatus.Completed, progress, Summary(progress), detached: false);
                return progress;
            }

            await RecordAsync(jobId, JobStatus.Running, progress, summary: null, detached: false);
            var next = input with { JobId = jobId, StartedAt = startedAt, Remaining = remaining, Progress = progress, Attempted = attempted.ToArray() };
            throw Workflow.CreateContinueAsNewException((CheckArchiveWorkflow wf) => wf.RunAsync(next));
        }
        catch (Exception ex) when (TemporalException.IsCanceledException(ex))
        {
            await RecordAsync(jobId, JobStatus.Cancelled, progress, "Cancelled by a user.", detached: true);
            throw;
        }
        catch (ActivityFailureException ex)
        {
            await RecordAsync(jobId, JobStatus.Failed, progress, $"Archive check failed: {ActivityErrors.UserMessage(ex)}", detached: true);
            throw;
        }
    }

    /// <summary>The job summary of a finished check.</summary>
    /// <param name="progress">Final counters.</param>
    /// <returns>A short sentence for the Actions page.</returns>
    internal static string Summary(CheckArchiveProgress progress)
    {
        var problems = progress.Problems();
        var summary = progress.Checked() == 0
            ? "No photos were checked."
            : problems == 0
                ? Invariant($"Checked {Photos(progress.Checked())}: all intact.")
                : Invariant($"Checked {Photos(progress.Checked())}: {progress.Intact} intact, {problems} with a problem ({Problems(progress)}). See Archive health.");
        if (progress.NotChecked > 0)
        {
            summary += Invariant($" {Photos(progress.NotChecked)} could not be checked and will be tried again.");
        }

        return summary;
    }

    /// <summary>The job summary of a check that had nothing to do.</summary>
    /// <param name="plan">The plan.</param>
    /// <returns>A short sentence for the Actions page.</returns>
    internal static string NothingToCheck(ArchiveCheckPlan plan) =>
        plan.LibraryPhotos == 0
            ? "No photos to check yet."
            : Invariant($"Nothing checked: originals were read back {plan.ReadsLastDay:N0} times in the last 24 hours, and the daily limit is {plan.DailyLimit:N0}. The nightly check carries on tomorrow.");

    /// <summary>The job summary of a check that stopped because photo after photo could not be read.</summary>
    /// <param name="progress">Counters so far.</param>
    /// <returns>A short sentence for the Actions page.</returns>
    internal static string Unavailable(CheckArchiveProgress progress) =>
        Invariant($"Archive check stopped: {MaxFailuresInARow} photos in a row could not be read, so the archive may be unavailable. ") + Summary(progress);

    private static async Task<(Outcome Outcome, ArchiveCheckResult Result)> CheckAsync(Guid photoId)
    {
        try
        {
            var result = await Workflow.ExecuteActivityAsync((ArchiveCheckActivities a) => a.CheckArchivedPhotoAsync(photoId), ActivityProfiles.ArchiveCheck());
            return result is { } found ? (Outcome.Checked, found) : (Outcome.LeftLibrary, default);
        }
        catch (ActivityFailureException ex) when (ActivityErrors.Is(ex, ActivityErrors.LimitReached))
        {
            // Refused before anything was read: not a failed check, the end of this one.
            return (Outcome.LimitReached, default);
        }
        catch (ActivityFailureException ex) when (!TemporalException.IsCanceledException(ex))
        {
            // The archive or database was unavailable through every retry: nothing was learned about the file, so
            // nothing is recorded and the photo stays due for the next check.
            return (Outcome.Failed, default);
        }
    }

    private static CheckArchiveProgress Add(CheckArchiveProgress progress, ArchiveCheckResult result) => result switch
    {
        ArchiveCheckResult.Intact => progress with { Intact = progress.Intact + 1 },
        ArchiveCheckResult.Missing => progress with { Missing = progress.Missing + 1 },
        ArchiveCheckResult.Unreadable => progress with { Unreadable = progress.Unreadable + 1 },
        ArchiveCheckResult.Changed => progress with { Changed = progress.Changed + 1 },
        _ => throw new ArgumentOutOfRangeException(nameof(result), result, "Unknown archive check result."),
    };

    private static string Problems(CheckArchiveProgress progress)
    {
        var parts = new List<string>(3);
        if (progress.Missing > 0)
        {
            parts.Add(Invariant($"{progress.Missing} missing"));
        }

        if (progress.Unreadable > 0)
        {
            parts.Add(Invariant($"{progress.Unreadable} unreadable"));
        }

        if (progress.Changed > 0)
        {
            parts.Add(Invariant($"{progress.Changed} changed"));
        }

        return string.Join(", ", parts);
    }

    private static string Photos(int count) => count == 1 ? "1 photo" : Invariant($"{count} photos");

    private static string Invariant(FormattableString value) => value.ToString(CultureInfo.InvariantCulture);

    private enum Outcome
    {
        Checked,
        LeftLibrary,
        Failed,
        LimitReached,
    }

    private static Task RecordAsync(Guid jobId, JobStatus status, CheckArchiveProgress progress, string? summary, bool detached) =>
        Workflow.ExecuteActivityAsync(
            (MaintenanceActivities a) => a.RecordJobProgressAsync(new JobProgressInput(jobId, status, progress.Checked(), progress.Intact, progress.Problems(), summary)),
            detached ? ActivityProfiles.DatabaseDetached() : ActivityProfiles.Database());
}
