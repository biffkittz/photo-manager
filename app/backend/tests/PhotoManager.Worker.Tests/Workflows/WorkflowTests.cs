using PhotoManager.Core.Domain;
using PhotoManager.Core.Workflows;
using PhotoManager.Worker.Activities;
using PhotoManager.Worker.Scheduling;
using PhotoManager.Worker.Workflows;
using Temporalio.Client;
using Temporalio.Client.Schedules;
using Temporalio.Testing;
using Temporalio.Worker;

namespace PhotoManager.Worker.Tests.Workflows;

/// <summary>Workflow logic on Temporal's time-skipping test server (timers and retries run instantly).</summary>
public sealed class WorkflowTests : IAsyncLifetime
{
    private WorkflowEnvironment? _env;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _env = await WorkflowEnvironment.StartTimeSkippingAsync();

    public async ValueTask DisposeAsync()
    {
        if (_env is not null)
        {
            await _env.ShutdownAsync();
        }
    }

    [Fact]
    public async Task Ingest_describes_before_archiving_and_embeds_the_description()
    {
        var fakes = new FakeActivities();
        var result = await RunAsync(fakes, (PhotoIngestWorkflow wf) => wf.RunAsync(new PhotoIngestInput(Guid.NewGuid())));

        Assert.Equal(PhotoStatus.Ready, result);
        var calls = fakes.Calls.ToList();
        Assert.True(calls.IndexOf("describe") < calls.IndexOf("archive"), string.Join(",", calls));
        Assert.Equal("woman and boy smiling on the beach", fakes.ArchivedWith!.Description);
        Assert.Equal("woman and boy smiling on the beach", fakes.Completed!.Description!.Description);
    }

    [Fact]
    public async Task Duplicate_ends_without_archiving_and_deletes_staging()
    {
        var fakes = new FakeActivities { Inspection = new("abc", "image/jpeg", Guid.NewGuid()) };
        var result = await RunAsync(fakes, (PhotoIngestWorkflow wf) => wf.RunAsync(new PhotoIngestInput(Guid.NewGuid())));

        Assert.Equal(PhotoStatus.Duplicate, result);
        Assert.DoesNotContain("archive", fakes.Calls);
        Assert.True(fakes.Outcome!.DeleteStaging);
    }

    [Fact]
    public async Task Unsupported_image_fails_fast_without_retrying()
    {
        var fakes = new FakeActivities { InspectError = FakeActivities.Permanent("UnsupportedImage") };
        var result = await RunAsync(fakes, (PhotoIngestWorkflow wf) => wf.RunAsync(new PhotoIngestInput(Guid.NewGuid())));

        Assert.Equal(PhotoStatus.Failed, result);
        Assert.Equal(1, fakes.Calls.Count(c => c == "inspect"));
        Assert.Equal("UnsupportedImage for test", fakes.Outcome!.Detail);
    }

    [Fact]
    public async Task Transient_inspection_failure_marks_failed_but_keeps_staging_for_retry()
    {
        // Not one of the permanent error types: the upload failed only because something was down, so the staged
        // copy must survive for the Retry button. (Non-retryable here only to keep the test fast.)
        var fakes = new FakeActivities { InspectError = new Temporalio.Exceptions.ApplicationFailureException("storage unavailable", "StorageUnavailable", nonRetryable: true) };
        var result = await RunAsync(fakes, (PhotoIngestWorkflow wf) => wf.RunAsync(new PhotoIngestInput(Guid.NewGuid())));

        Assert.Equal(PhotoStatus.Failed, result);
        Assert.False(fakes.Outcome!.DeleteStaging);
        Assert.Equal("Processing failed after several attempts. Try again later.", fakes.Outcome.Detail);
        Assert.DoesNotContain("archive", fakes.Calls);
    }

    [Fact]
    public async Task Identical_upload_completing_second_ends_as_duplicate()
    {
        var fakes = new FakeActivities { CompleteResult = PhotoStatus.Duplicate };
        var result = await RunAsync(fakes, (PhotoIngestWorkflow wf) => wf.RunAsync(new PhotoIngestInput(Guid.NewGuid())));

        Assert.Equal(PhotoStatus.Duplicate, result);
        Assert.Contains("complete", fakes.Calls);
    }

    [Fact]
    public async Task Gemini_failure_does_not_block_archiving()
    {
        var fakes = new FakeActivities { DescribeError = FakeActivities.Permanent("DescriptionRejected") };
        var result = await RunAsync(fakes, (PhotoIngestWorkflow wf) => wf.RunAsync(new PhotoIngestInput(Guid.NewGuid())));

        Assert.Equal(PhotoStatus.Ready, result);
        Assert.Null(fakes.ArchivedWith!.Description);
        Assert.Null(fakes.Completed!.Description);
    }

    [Fact]
    public async Task Upload_without_an_ai_description_is_archived_without_asking_gemini()
    {
        var fakes = new FakeActivities();
        var result = await RunAsync(fakes, (PhotoIngestWorkflow wf) => wf.RunAsync(new PhotoIngestInput(Guid.NewGuid(), SkipDescription: true)));

        Assert.Equal(PhotoStatus.Ready, result);
        Assert.DoesNotContain("describe", fakes.Calls);
        Assert.Contains("render", fakes.Calls);
        Assert.Null(fakes.ArchivedWith!.Description);
        Assert.True(fakes.Completed!.DescriptionSkipped); // left "not started", not "failed"
    }

    [Fact]
    public async Task Upload_that_cannot_be_fully_decoded_is_rejected_not_archived()
    {
        // Inspection only reads headers; the renderer's full decode is what catches corrupt or disguised files.
        var fakes = new FakeActivities { RenderError = FakeActivities.Permanent("UnsupportedImage") };
        var result = await RunAsync(fakes, (PhotoIngestWorkflow wf) => wf.RunAsync(new PhotoIngestInput(Guid.NewGuid())));

        Assert.Equal(PhotoStatus.Failed, result);
        Assert.DoesNotContain("archive", fakes.Calls);
        Assert.DoesNotContain("complete", fakes.Calls);
        Assert.True(fakes.Outcome!.DeleteStaging);
        Assert.Equal("UnsupportedImage for test", fakes.Outcome.Detail);
    }

    [Fact]
    public async Task Other_rendition_failures_still_archive_the_upload()
    {
        var photoId = Guid.NewGuid();
        var fakes = new FakeActivities { RenderError = FakeActivities.Permanent("DecryptionFailed") };
        var result = await RunAsync(fakes, (PhotoIngestWorkflow wf) => wf.RunAsync(new PhotoIngestInput(photoId)));

        Assert.Equal(PhotoStatus.Ready, result);
        Assert.Contains($"renditions-failed:{photoId}", fakes.Calls);
        Assert.Contains("archive", fakes.Calls);
    }

    [Fact]
    public async Task Every_later_read_of_the_staged_upload_is_checked_against_the_inspected_hash()
    {
        var photoId = Guid.NewGuid();
        var fakes = new FakeActivities { Inspection = new("inspected-hash", "image/jpeg", null) };
        await RunAsync(fakes, (PhotoIngestWorkflow wf) => wf.RunAsync(new PhotoIngestInput(photoId)));

        Assert.Equal(2, fakes.StagedInputs.Count);
        Assert.All(fakes.StagedInputs, input => Assert.Equal(new StagedUploadInput(photoId, "inspected-hash"), input));
        Assert.Equal("inspected-hash", fakes.ArchivedWith!.ExpectedSha256);
    }

    [Fact]
    public async Task Archive_failure_marks_failed_but_keeps_staging_for_retry()
    {
        var fakes = new FakeActivities { ArchiveError = FakeActivities.Permanent("NotFound") };
        var result = await RunAsync(fakes, (PhotoIngestWorkflow wf) => wf.RunAsync(new PhotoIngestInput(Guid.NewGuid())));

        Assert.Equal(PhotoStatus.Failed, result);
        Assert.False(fakes.Outcome!.DeleteStaging);
        Assert.DoesNotContain("complete", fakes.Calls);
    }

    [Fact]
    public async Task Reindex_continues_as_new_across_many_pages_then_sweeps()
    {
        var fakes = new FakeActivities();
        const int pages = 45; // > 2 x MaxPagesPerRun, so the workflow continues-as-new twice
        for (var i = 1; i <= pages; i++)
        {
            fakes.Pages.Enqueue(new IndexPageResult(i < pages ? $"t{i}" : null, new ReindexProgress(1, 1000, 10, 1)));
        }

        var progress = await RunAsync(fakes, (ReindexArchiveWorkflow wf) => wf.RunAsync(new ReindexArchiveInput(Guid.NewGuid())), TaskQueues.Batch);

        Assert.Equal(pages, progress.Pages);
        Assert.Equal(pages * 1000, progress.ObjectsSeen);
        Assert.Equal(2, progress.MarkedMissing);
        Assert.Equal(pages * 1000, fakes.Sweep!.ObjectsSeen);
        Assert.False(fakes.Sweep.Force);
        Assert.Equal(Core.Domain.JobStatus.Completed, fakes.Progress[^1].Status);
    }

    [Fact]
    public async Task Reindex_force_flag_survives_continue_as_new_and_reaches_the_sweep()
    {
        var fakes = new FakeActivities();
        for (var i = 1; i <= 25; i++)
        {
            fakes.Pages.Enqueue(new IndexPageResult(i < 25 ? $"t{i}" : null, new ReindexProgress(1, 10, 0, 0)));
        }

        var input = new ReindexArchiveInput(Guid.NewGuid(), Force: true);
        await RunAsync(fakes, (ReindexArchiveWorkflow wf) => wf.RunAsync(input), TaskQueues.Batch);

        Assert.True(fakes.Sweep!.Force);
    }

    [Fact]
    public async Task Backfill_processes_batches_and_records_per_photo_failures()
    {
        var fakes = new FakeActivities();
        var first = Enumerable.Range(0, 25).Select(_ => Guid.NewGuid()).ToList();
        var second = Enumerable.Range(0, 3).Select(_ => Guid.NewGuid()).ToList();
        fakes.Candidates.Enqueue(first);
        fakes.Candidates.Enqueue(second);
        fakes.FailingPhotos.Add(first[7]);
        fakes.BrokenPhotos.Add(first[9]);
        fakes.DuplicatePhotos.Add(second[1]);

        var progress = await RunAsync(fakes, (BackfillWorkflow wf) => wf.RunAsync(new BackfillInput(Guid.NewGuid(), JobKind.BackfillRenditions)), TaskQueues.Batch);

        Assert.Equal(28, progress.Processed);
        Assert.Equal(25, progress.Succeeded);
        Assert.Equal(2, progress.Failed);
        Assert.Equal(1, progress.Duplicates);

        // Unsupported images keep their "Unsupported" state (marking them failed would retry them forever);
        // other failures are recorded so the next backfill retries them.
        Assert.DoesNotContain($"renditions-failed:{first[7]}", fakes.Calls);
        Assert.Contains($"renditions-failed:{first[9]}", fakes.Calls);
        Assert.Equal(Core.Domain.JobStatus.Completed, fakes.Progress[^1].Status);
        Assert.Contains("1 were identical copies", fakes.Progress[^1].Summary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Description_backfill_keeps_descriptions_people_wrote()
    {
        var fakes = new FakeActivities();
        var ids = new List<Guid> { Guid.NewGuid(), Guid.NewGuid() };
        fakes.Candidates.Enqueue(ids);

        await RunAsync(fakes, (BackfillWorkflow wf) => wf.RunAsync(new BackfillInput(Guid.NewGuid(), JobKind.BackfillDescriptions)), TaskQueues.Batch);

        Assert.Equal(2, fakes.DescribedArchived.Count);
        Assert.All(fakes.DescribedArchived, input => Assert.True(input.KeepUserDescription));
    }

    [Fact]
    public async Task On_demand_renditions_leave_unsupported_photos_alone()
    {
        var fakes = new FakeActivities();
        var unsupported = Guid.NewGuid();
        fakes.FailingPhotos.Add(unsupported);

        await RunAsync(fakes, (EnsureRenditionsWorkflow wf) => wf.RunAsync(new PhotoWorkInput(unsupported)), TaskQueues.Interactive);

        Assert.DoesNotContain($"renditions-failed:{unsupported}", fakes.Calls);
    }

    [Fact]
    public async Task Archive_check_reads_its_share_in_batches_and_counts_each_finding()
    {
        var fakes = new FakeActivities { ArchiveCheckPlan = new ArchiveCheckPlan(LibraryPhotos: 2700, ReadsLastDay: 0, DailyLimit: 90, Quota: 30) };
        var first = Enumerable.Range(0, 25).Select(_ => Guid.NewGuid()).ToList();
        var second = Enumerable.Range(0, 5).Select(_ => Guid.NewGuid()).ToList();
        fakes.ArchiveCheckCandidates.Enqueue(first);
        fakes.ArchiveCheckCandidates.Enqueue(second);
        fakes.ArchiveCheckResults[first[3]] = ArchiveCheckResult.Missing;
        fakes.ArchiveCheckResults[first[4]] = ArchiveCheckResult.Unreadable;
        fakes.ArchiveCheckResults[second[0]] = ArchiveCheckResult.Changed;
        fakes.UncheckablePhotos.Add(second[1]);

        var progress = await RunAsync(fakes, (CheckArchiveWorkflow wf) => wf.RunAsync(new CheckArchiveInput(Guid.NewGuid())), TaskQueues.Batch);

        Assert.Equal(new CheckArchiveProgress(Intact: 26, Missing: 1, Unreadable: 1, Changed: 1, NotChecked: 1), progress);
        Assert.Equal(30, fakes.Calls.Count(c => c.StartsWith("check-archived:", StringComparison.Ordinal)));

        // Sized once; the second batch asks only for what is left of the share, and skips every photo the first read.
        Assert.Equal(1, fakes.Calls.Count(c => c == "plan-archive-check"));
        Assert.Equal([25, 5], fakes.ArchiveCheckQueries.Select(q => q.Limit));
        Assert.Equal(first, fakes.ArchiveCheckQueries[1].Skip!);

        var final = fakes.Progress[^1];
        Assert.Equal(JobStatus.Completed, final.Status);
        Assert.Equal((29, 26, 3), (final.Processed, final.Succeeded, final.Failed));
        Assert.Equal(
            "Checked 29 photos: 26 intact, 3 with a problem (1 missing, 1 unreadable, 1 changed). See Archive health. 1 photo could not be checked and will be tried again.",
            final.Summary);
    }

    [Fact]
    public async Task Archive_check_skips_what_it_has_read_or_tried_and_nothing_an_earlier_check_read()
    {
        // Nothing is recorded for a photo that could not be checked, so without the skip list it would head every
        // later batch again, retried each time. A new check starts with nothing to skip: a photo an earlier check read
        // a minute ago (and an admin restored since) is due again at once.
        var fakes = new FakeActivities { ArchiveCheckPlan = new ArchiveCheckPlan(LibraryPhotos: 2700, ReadsLastDay: 0, DailyLimit: 90, Quota: 30) };
        var first = Enumerable.Range(0, 25).Select(_ => Guid.NewGuid()).ToList();
        fakes.ArchiveCheckCandidates.Enqueue(first);
        fakes.ArchiveCheckCandidates.Enqueue(Enumerable.Range(0, 5).Select(_ => Guid.NewGuid()).ToList());
        fakes.UncheckablePhotos.Add(first[0]);

        var progress = await RunAsync(fakes, (CheckArchiveWorkflow wf) => wf.RunAsync(new CheckArchiveInput(Guid.NewGuid())), TaskQueues.Batch);

        Assert.Equal(new CheckArchiveProgress(Intact: 29, NotChecked: 1), progress);
        Assert.Empty(fakes.ArchiveCheckQueries[0].Skip!);
        Assert.Equal(first, fakes.ArchiveCheckQueries[1].Skip!); // the photo that could not be checked included
        Assert.Equal(JobStatus.Completed, fakes.Progress[^1].Status);
    }

    [Fact]
    public async Task Archive_check_skips_photos_that_left_the_library_without_counting_them()
    {
        // A photo found missing or hidden as a copy since it was picked is no longer due: it is neither "could not be
        // checked" nor part of the share, which goes to the next photo instead.
        var fakes = new FakeActivities { ArchiveCheckPlan = new ArchiveCheckPlan(LibraryPhotos: 2700, ReadsLastDay: 0, DailyLimit: 90, Quota: 3) };
        var gone = Guid.NewGuid();
        fakes.ArchiveCheckCandidates.Enqueue([Guid.NewGuid(), gone, Guid.NewGuid()]);
        fakes.ArchiveCheckCandidates.Enqueue([Guid.NewGuid()]);
        fakes.LeftLibraryPhotos.Add(gone);

        var progress = await RunAsync(fakes, (CheckArchiveWorkflow wf) => wf.RunAsync(new CheckArchiveInput(Guid.NewGuid())), TaskQueues.Batch);

        Assert.Equal(new CheckArchiveProgress(Intact: 3), progress);
        Assert.Equal([3, 1], fakes.ArchiveCheckQueries.Select(q => q.Limit));
        Assert.Equal("Checked 3 photos: all intact.", fakes.Progress[^1].Summary);
    }

    [Fact]
    public async Task Archive_check_stops_when_photo_after_photo_cannot_be_read()
    {
        // An outage: every retry still counts toward the daily limit, so the check gives up instead of spending it.
        var fakes = new FakeActivities { ArchiveCheckPlan = new ArchiveCheckPlan(LibraryPhotos: 2700, ReadsLastDay: 0, DailyLimit: 90, Quota: 30) };
        var first = Enumerable.Range(0, 25).Select(_ => Guid.NewGuid()).ToList();
        fakes.ArchiveCheckCandidates.Enqueue(first);
        fakes.ArchiveCheckCandidates.Enqueue(Enumerable.Range(0, 5).Select(_ => Guid.NewGuid()).ToList());
        foreach (var id in first.Skip(2).Take(6))
        {
            fakes.UncheckablePhotos.Add(id);
        }

        var progress = await RunAsync(fakes, (CheckArchiveWorkflow wf) => wf.RunAsync(new CheckArchiveInput(Guid.NewGuid())), TaskQueues.Batch);

        Assert.Equal(new CheckArchiveProgress(Intact: 2, NotChecked: 6), progress);
        Assert.Equal(8, fakes.Calls.Count(c => c.StartsWith("check-archived:", StringComparison.Ordinal)));
        Assert.Single(fakes.ArchiveCheckQueries);
        var final = fakes.Progress[^1];
        Assert.Equal(JobStatus.Failed, final.Status);
        Assert.Equal(
            "Archive check stopped: 6 photos in a row could not be read, so the archive may be unavailable. Checked 2 photos: all intact. 6 photos could not be checked and will be tried again.",
            final.Summary);
    }

    [Fact]
    public async Task The_nightly_schedule_starts_the_check_under_the_id_checks_started_by_hand_use()
    {
        // A schedule appends the scheduled time to the IDs it starts, so it starts a launcher, never the check itself.
        var schedule = NightlyArchiveCheckScheduler.Build(new PhotoManager.Worker.WorkerOptions());
        Assert.Equal(WorkflowTypes.NightlyArchiveCheck, Assert.IsType<ScheduleActionStartWorkflow>(schedule.Action).Workflow);

        var fakes = new FakeActivities { ArchiveCheckPlan = new ArchiveCheckPlan(LibraryPhotos: 3, ReadsLastDay: 0, DailyLimit: 9, Quota: 3) };
        fakes.ArchiveCheckCandidates.Enqueue([Guid.NewGuid(), Guid.NewGuid()]);
        using var worker = new TemporalWorker(_env!.Client, WorkerOptions(fakes, TaskQueues.Batch));
        var progress = await worker.ExecuteAsync(async () =>
        {
            Assert.True(await _env.Client.ExecuteWorkflowAsync((NightlyArchiveCheckWorkflow wf) => wf.RunAsync(), new WorkflowOptions($"{WorkflowIds.NightlyArchiveCheck}-{Guid.NewGuid():N}", TaskQueues.Batch)));
            return await _env.Client.GetWorkflowHandle(WorkflowIds.CheckArchive).GetResultAsync<CheckArchiveProgress>();
        }, Ct);

        Assert.Equal(2, progress.Intact);
    }

    [Fact]
    public async Task The_nightly_check_is_skipped_while_another_check_runs()
    {
        // A check started from the Actions page holds the ID: the nightly one must not read the same photos alongside it.
        var fakes = new FakeActivities();
        using var worker = new TemporalWorker(_env!.Client, WorkerOptions(fakes, TaskQueues.Batch));
        await worker.ExecuteAsync(async () =>
        {
            var running = await _env.Client.StartWorkflowAsync((WaitingWorkflow wf) => wf.RunAsync(), new WorkflowOptions(WorkflowIds.CheckArchive, TaskQueues.Batch));
            try
            {
                // Real time: waiting on a result would otherwise let the test server skip ahead until the waiting
                // workflow times out, freeing the ID.
                var started = await _env.WithAutoTimeSkippingDisabledAsync(() =>
                    _env.Client.ExecuteWorkflowAsync((NightlyArchiveCheckWorkflow wf) => wf.RunAsync(), new WorkflowOptions($"{WorkflowIds.NightlyArchiveCheck}-{Guid.NewGuid():N}", TaskQueues.Batch)));
                Assert.False(started);
            }
            finally
            {
                await running.TerminateAsync();
            }
        }, Ct);

        Assert.DoesNotContain("plan-archive-check", fakes.Calls);
    }

    [Fact]
    public async Task Archive_check_ends_when_nothing_else_is_due()
    {
        var fakes = new FakeActivities { ArchiveCheckPlan = new ArchiveCheckPlan(LibraryPhotos: 3, ReadsLastDay: 0, DailyLimit: 9, Quota: 3) };
        fakes.ArchiveCheckCandidates.Enqueue([Guid.NewGuid(), Guid.NewGuid()]);

        var progress = await RunAsync(fakes, (CheckArchiveWorkflow wf) => wf.RunAsync(new CheckArchiveInput(Guid.NewGuid())), TaskQueues.Batch);

        Assert.Equal(2, progress.Intact);
        Assert.Single(fakes.ArchiveCheckQueries);
        Assert.Equal("Checked 2 photos: all intact.", fakes.Progress[^1].Summary);
    }

    [Fact]
    public async Task Archive_check_reads_nothing_once_the_daily_limit_is_reached()
    {
        var fakes = new FakeActivities { ArchiveCheckPlan = new ArchiveCheckPlan(LibraryPhotos: 9000, ReadsLastDay: 300, DailyLimit: 300, Quota: 0) };
        fakes.ArchiveCheckCandidates.Enqueue([Guid.NewGuid()]);

        var progress = await RunAsync(fakes, (CheckArchiveWorkflow wf) => wf.RunAsync(new CheckArchiveInput()), TaskQueues.Batch);

        Assert.Equal(0, progress.Checked());
        Assert.Empty(fakes.ArchiveCheckQueries);
        Assert.DoesNotContain(fakes.Calls, c => c.StartsWith("check-archived:", StringComparison.Ordinal));
        Assert.Equal(JobStatus.Completed, fakes.Progress[^1].Status);
        Assert.Equal(
            "Nothing checked: originals were read back 300 times in the last 24 hours, and the daily limit is 300. The nightly check carries on tomorrow.",
            fakes.Progress[^1].Summary);
    }

    [Fact]
    public async Task Archive_check_stops_when_a_read_is_refused_at_the_daily_limit()
    {
        // The plan allowed a full share, but the read activity enforces the limit itself (reads elsewhere, or forged
        // workflow input): the check ends at the first refusal instead of trying every remaining photo.
        var fakes = new FakeActivities { ArchiveCheckPlan = new ArchiveCheckPlan(LibraryPhotos: 2700, ReadsLastDay: 0, DailyLimit: 90, Quota: 30), ArchiveReadsAllowed = 5 };
        fakes.ArchiveCheckCandidates.Enqueue(Enumerable.Range(0, 25).Select(_ => Guid.NewGuid()).ToList());
        fakes.ArchiveCheckCandidates.Enqueue(Enumerable.Range(0, 5).Select(_ => Guid.NewGuid()).ToList());

        var progress = await RunAsync(fakes, (CheckArchiveWorkflow wf) => wf.RunAsync(new CheckArchiveInput(Guid.NewGuid())), TaskQueues.Batch);

        Assert.Equal(new CheckArchiveProgress(Intact: 5), progress);
        Assert.Equal(6, fakes.Calls.Count(c => c.StartsWith("check-archived:", StringComparison.Ordinal))); // three groups of two
        Assert.Single(fakes.ArchiveCheckQueries);
        var final = fakes.Progress[^1];
        Assert.Equal(JobStatus.Completed, final.Status);
        Assert.Equal(
            "Checked 5 photos: all intact. The daily limit of archive reads was reached, so the check stopped there. The nightly check carries on tomorrow.",
            final.Summary);
    }

    private async Task<TResult> RunAsync<TWorkflow, TResult>(
        FakeActivities fakes,
        System.Linq.Expressions.Expression<Func<TWorkflow, Task<TResult>>> run,
        string taskQueue = TaskQueues.Ingest)
    {
        using var aiWorker = new TemporalWorker(_env!.Client, new TemporalWorkerOptions(TaskQueues.Ai).AddAllActivities(fakes));
        using var worker = new TemporalWorker(_env.Client, WorkerOptions(fakes, taskQueue));
        return await aiWorker.ExecuteAsync(() => worker.ExecuteAsync(() =>
            _env.Client.ExecuteWorkflowAsync(run, new WorkflowOptions($"test-{Guid.NewGuid():N}", taskQueue) { RunTimeout = TimeSpan.FromMinutes(5) })));
    }

    private async Task RunAsync<TWorkflow>(
        FakeActivities fakes,
        System.Linq.Expressions.Expression<Func<TWorkflow, Task>> run,
        string taskQueue)
    {
        using var worker = new TemporalWorker(_env!.Client, WorkerOptions(fakes, taskQueue));
        await worker.ExecuteAsync(() =>
            _env.Client.ExecuteWorkflowAsync(run, new WorkflowOptions($"test-{Guid.NewGuid():N}", taskQueue) { RunTimeout = TimeSpan.FromMinutes(5) }));
    }

    // Gemini activities run on their own task queue in production; tests serve them from a second worker.
    private static TemporalWorkerOptions WorkerOptions(FakeActivities fakes, string taskQueue) =>
        new TemporalWorkerOptions(taskQueue)
            .AddWorkflow<PhotoIngestWorkflow>()
            .AddWorkflow<ReindexArchiveWorkflow>()
            .AddWorkflow<BackfillWorkflow>()
            .AddWorkflow<CheckArchiveWorkflow>()
            .AddWorkflow<NightlyArchiveCheckWorkflow>()
            .AddWorkflow<WaitingWorkflow>()
            .AddWorkflow<EnsureRenditionsWorkflow>()
            .AddAllActivities(fakes);
}
