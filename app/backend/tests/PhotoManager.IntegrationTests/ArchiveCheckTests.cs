using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PhotoManager.Core.Crypto;
using PhotoManager.Core.Domain;
using PhotoManager.Core.Workflows;
using PhotoManager.Data;
using PhotoManager.Data.Entities;
using PhotoManager.Infrastructure.Storage;
using PhotoManager.Worker;
using PhotoManager.Worker.Activities;
using Temporalio.Exceptions;
using Temporalio.Testing;

namespace PhotoManager.IntegrationTests;

/// <summary>
/// The archive health check against real encrypted files in the S3 mock and the real database. The check's activities
/// run directly (one photo at a time, so earlier runs' photos in the shared dev database cannot get in the way); the
/// last test runs a whole check as a job on the worker. Every photo made here leaves the library when its test ends,
/// and the reads made here are taken off the ledger again, so repeated runs never use up the dev database's daily limit.
/// </summary>
[Collection(LocalStackCollection.Name)]
public sealed class ArchiveCheckTests(LocalStackFixture stack)
{
    private const string SkipReason = "Set PHOTOMANAGER_INTEGRATION=1 with docker compose running.";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_intact_original_passes_and_a_damaged_one_is_reported_unreadable()
    {
        Assert.SkipUnless(LocalStackFixture.Enabled, SkipReason);
        var (photo, encrypted) = await ArchiveV2Async(RandomNumberGenerator.GetBytes(150_000)); // three 64 KiB chunks
        try
        {
            Assert.Equal(ArchiveCheckResult.Intact, await CheckAsync(photo.Id));
            var intact = await CheckOfAsync(photo.Id);
            Assert.Equal(photo.Sha256, intact.Sha256);
            Assert.NotNull(intact.IntactAt);

            // One flipped bit in the middle chunk: v2 authenticates every chunk, so the damage cannot go unnoticed.
            encrypted[encrypted.Length / 2] ^= 0x01;
            await UploadAsync(photo.ArchiveKey!, encrypted);
            Assert.Equal(ArchiveCheckResult.Unreadable, await CheckAsync(photo.Id));

            var damaged = await CheckOfAsync(photo.Id);
            Assert.Equal(intact.IntactAt, damaged.IntactAt); // when it was last known to be good
            Assert.True(damaged.CheckedAt > intact.CheckedAt);
            Assert.Equal(photo.Sha256, damaged.Sha256);

            // The check reports; it never changes the photo (the re-index decides what is missing).
            Assert.Equal(PhotoStatus.Ready, (await PhotoAsync(photo.Id)).Status);
        }
        finally
        {
            await RetireAsync(photo.Id);
        }
    }

    [Fact]
    public async Task Checks_of_the_same_photo_at_the_same_time_all_record_their_result()
    {
        Assert.SkipUnless(LocalStackFixture.Enabled, SkipReason);
        var (photo, _) = await ArchiveV2Async(RandomNumberGenerator.GetBytes(150_000));
        try
        {
            // Never checked, so each would insert its row: an upsert lets every one record its result, instead of all but
            // one failing on the key and reading the file again on retry.
            var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => CheckAsync(photo.Id)));

            Assert.All(results, r => Assert.Equal(ArchiveCheckResult.Intact, r));
            var check = await CheckOfAsync(photo.Id);
            Assert.Equal((photo.Sha256, photo.Sha256, (ArchiveCheckResult?)ArchiveCheckResult.Intact), (check.Sha256, check.FoundSha256, check.Result));
        }
        finally
        {
            await RetireAsync(photo.Id);
        }
    }

    [Fact]
    public async Task A_missing_original_is_reported()
    {
        Assert.SkipUnless(LocalStackFixture.Enabled, SkipReason);
        var id = Guid.CreateVersion7();
        await AddPhotoAsync(id, EncryptionFormat.V2, ArchiveObjectKeys.ForV2(id, DateTimeOffset.UtcNow), etag: "\"never-uploaded\"", sha256: null);
        try
        {
            Assert.Equal(ArchiveCheckResult.Missing, await CheckAsync(id));
            Assert.Null((await CheckOfAsync(id)).IntactAt);
        }
        finally
        {
            await RetireAsync(id);
        }
    }

    [Fact]
    public async Task A_replaced_legacy_original_is_reported_until_an_admin_keeps_it()
    {
        Assert.SkipUnless(LocalStackFixture.Enabled, SkipReason);

        // A legacy photo whose content was recorded (as the thumbnail backfill does) but which no check has read yet.
        var original = JpegLike(90_000);
        var key = $"2024-05-01/archive_check_{Guid.NewGuid():N}.jpg.encrypted";
        var id = Guid.CreateVersion7();
        var uploaded = await UploadAsync(key, await EncryptLegacyAsync(original, stack.ArchivePassword));
        await AddPhotoAsync(id, EncryptionFormat.LegacyV1, key, uploaded.ETag, Sha256(original), uploaded.Size);
        try
        {
            // Someone with write access to the bucket replaces it (legacy files are unauthenticated), and the nightly
            // re-index sees the new file before any check does: it clears the photo's recorded hash.
            var replacement = JpegLike(90_000);
            await UploadAsync(key, await EncryptLegacyAsync(replacement, stack.ArchivePassword));
            await ReindexAsync();
            Assert.Null((await PhotoAsync(id)).Sha256);

            // ... but hands it to the check first, which still expects the original.
            var handedOver = await CheckOfAsync(id);
            Assert.Equal((Sha256(original), (ArchiveCheckResult?)null), (handedOver.Sha256, handedOver.Result));

            // Even once the thumbnail backfill has recorded the new content's hash on the photo, it is reported.
            await stack.WithDbAsync(db => db.Photos.Where(p => p.Id == id).ExecuteUpdateAsync(s => s.SetProperty(p => p.Sha256, Sha256(replacement)), Ct));
            Assert.Equal(ArchiveCheckResult.Changed, await CheckAsync(id));
            var changed = await CheckOfAsync(id);
            Assert.Equal((Sha256(original), Sha256(replacement)), (changed.Sha256, changed.FoundSha256));
            Assert.Equal(ArchiveCheckResult.Changed, await CheckAsync(id)); // and again, until someone decides

            // An admin who replaced it on purpose keeps it, through the worker; from then on it is what the photo must be.
            await stack.Workflows.KeepArchivedFileAsync(id, "integration");
            var kept = await CheckOfAsync(id);
            Assert.Equal((Sha256(replacement), (ArchiveCheckResult?)ArchiveCheckResult.Intact), (kept.Sha256, kept.Result));
            Assert.Equal(ArchiveCheckResult.Intact, await CheckAsync(id));
        }
        finally
        {
            await RetireAsync(id);
        }
    }

    [Fact]
    public async Task A_v2_original_replaced_by_another_photos_file_is_reported_and_never_used()
    {
        Assert.SkipUnless(LocalStackFixture.Enabled, SkipReason);
        var (photo, _) = await ArchiveV2Async(RandomNumberGenerator.GetBytes(20_000));
        var (other, otherFile) = await ArchiveV2Async(RandomNumberGenerator.GetBytes(20_000));
        try
        {
            // Another photo's valid file copied over this one's, without the password. Even with nothing recorded about
            // the photo any more (no check yet, its hash cleared by a re-index), the sealed photo id gives it away.
            var copied = await UploadAsync(photo.ArchiveKey!, otherFile);
            await stack.WithDbAsync(db => db.Photos.Where(p => p.Id == photo.Id).ExecuteUpdateAsync(
                s => s.SetProperty(p => p.Sha256, (string?)null).SetProperty(p => p.ArchiveETag, copied.ETag), Ct));

            Assert.Equal(ArchiveCheckResult.Changed, await CheckAsync(photo.Id));
            Assert.Null((await CheckOfAsync(photo.Id)).FoundSha256);

            // Thumbnails and downloads refuse it too, rather than show or hand out the other photo as this one.
            var swapped = await PhotoAsync(photo.Id);
            await using (var scope = stack.Services.CreateAsyncScope())
            {
                var loader = scope.ServiceProvider.GetRequiredService<PlaintextLoader>();
                await Assert.ThrowsAsync<ArchiveFileMismatchException>(() => loader.OpenArchivedAsync(swapped, Ct));
            }

            // It cannot be kept: a v2 file is sealed to its photo, so a changed one is always the wrong file.
            var refused = await Assert.ThrowsAsync<ApplicationFailureException>(() => WithActivitiesAsync(async a =>
            {
                await a.KeepArchivedFileAsync(new KeepArchiveFileInput(photo.Id, "integration"));
                return 0;
            }));
            Assert.Equal("InvalidState", refused.ErrorType);
        }
        finally
        {
            await RetireAsync(photo.Id, other.Id);
        }
    }

    [Fact]
    public async Task A_legacy_photo_that_decrypts_to_random_bytes_is_unreadable()
    {
        Assert.SkipUnless(LocalStackFixture.Enabled, SkipReason);

        // What a file encrypted with another password gives about once in 256 files, when its padding happens to check
        // out: no error, just random bytes. Named as a photo, it must start like one, or it would pass as intact and be
        // held to its random content from then on.
        var random = RandomNumberGenerator.GetBytes(10_000);
        random.AsSpan(0, 12).Clear(); // no photo or video format starts with twelve zero bytes
        var photo = await AddLegacyAsync($"2024-05-01/archive_check_{Guid.NewGuid():N}.jpg.encrypted", random);
        var notes = await AddLegacyAsync($"2024-05-01/archive_check_{Guid.NewGuid():N}.txt.encrypted", random);
        try
        {
            Assert.Equal(ArchiveCheckResult.Unreadable, await CheckAsync(photo));
            Assert.Null((await CheckOfAsync(photo)).Sha256); // never what the photo must contain

            // A file not named as an image is taken as it decrypts, as before.
            Assert.Equal(ArchiveCheckResult.Intact, await CheckAsync(notes));
        }
        finally
        {
            await RetireAsync(photo, notes);
        }
    }

    [Fact]
    public async Task A_legacy_original_encrypted_with_another_password_is_unreadable()
    {
        Assert.SkipUnless(LocalStackFixture.Enabled, SkipReason);
        var key = $"2024-05-01/archive_check_{Guid.NewGuid():N}.jpg.encrypted";
        var id = Guid.CreateVersion7();
        var uploaded = await UploadAsync(key, await EncryptLegacyAsync(JpegLike(10_000), "not-the-archive-password"));
        await AddPhotoAsync(id, EncryptionFormat.LegacyV1, key, uploaded.ETag, sha256: null);
        try
        {
            Assert.Equal(ArchiveCheckResult.Unreadable, await CheckAsync(id));
        }
        finally
        {
            await RetireAsync(id);
        }
    }

    [Fact]
    public async Task A_photo_pointing_at_another_photos_file_is_reported_without_reading_it()
    {
        Assert.SkipUnless(LocalStackFixture.Enabled, SkipReason);

        // The web tier can create photo rows: one aimed at another photo's v2 file is never opened (so not "missing").
        var id = Guid.CreateVersion7();
        await AddPhotoAsync(id, EncryptionFormat.V2, ArchiveObjectKeys.ForV2(Guid.NewGuid(), DateTimeOffset.UtcNow), etag: "\"x\"", sha256: null);
        try
        {
            Assert.Equal(ArchiveCheckResult.Unreadable, await CheckAsync(id));
        }
        finally
        {
            await RetireAsync(id);
        }
    }

    [Fact]
    public async Task A_photo_that_left_the_library_is_not_read()
    {
        Assert.SkipUnless(LocalStackFixture.Enabled, SkipReason);
        var (photo, _) = await ArchiveV2Async(RandomNumberGenerator.GetBytes(20_000));
        try
        {
            // Found missing by a re-index (or hidden as a copy) after the check picked it.
            await stack.WithDbAsync(db => db.Photos.Where(p => p.Id == photo.Id).ExecuteUpdateAsync(s => s.SetProperty(p => p.Status, PhotoStatus.Missing), Ct));

            Assert.Null(await CheckAsync(photo.Id));
            Assert.False(await stack.WithDbAsync(db => db.ArchiveChecks.AnyAsync(c => c.PhotoId == photo.Id, Ct)));
            Assert.False(await stack.WithDbAsync(db => db.ArchiveCheckReads.AnyAsync(r => r.PhotoId == photo.Id, Ct))); // no read, none counted
        }
        finally
        {
            await RetireAsync(photo.Id);
        }
    }

    [Fact]
    public async Task Problems_come_first_then_photos_never_checked_then_the_longest_unchecked()
    {
        Assert.SkipUnless(LocalStackFixture.Enabled, SkipReason);
        var now = DateTimeOffset.UtcNow;
        Guid[] ids = [Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7()];
        var (problem, never, longAgo, lately, justNow) = (ids[0], ids[1], ids[2], ids[3], ids[4]);
        foreach (var id in ids)
        {
            await AddPhotoAsync(id, EncryptionFormat.V2, ArchiveObjectKeys.ForV2(id, now), etag: "\"x\"", sha256: null);
        }

        var (replaced, handedOver) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await AddPhotoAsync(replaced, EncryptionFormat.V2, ArchiveObjectKeys.ForV2(replaced, now), etag: "\"new\"", sha256: null);
        await AddPhotoAsync(handedOver, EncryptionFormat.V2, ArchiveObjectKeys.ForV2(handedOver, now), etag: "\"new\"", sha256: null);

        await stack.WithDbAsync(db =>
        {
            db.ArchiveChecks.AddRange(
                new ArchiveCheck { PhotoId = problem, Result = ArchiveCheckResult.Missing, CheckedAt = now.AddDays(-1) },
                new ArchiveCheck { PhotoId = longAgo, Result = ArchiveCheckResult.Intact, CheckedAt = now.AddDays(-80), IntactAt = now.AddDays(-80), ArchiveETag = "\"x\"" },
                new ArchiveCheck { PhotoId = lately, Result = ArchiveCheckResult.Intact, CheckedAt = now.AddDays(-10), IntactAt = now.AddDays(-10), ArchiveETag = "\"x\"" },
                new ArchiveCheck { PhotoId = justNow, Result = ArchiveCheckResult.Missing, CheckedAt = now.AddMinutes(-1) },

                // Intact when last read, but the file was replaced since (a re-index recorded a new ETag).
                new ArchiveCheck { PhotoId = replaced, Result = ArchiveCheckResult.Intact, CheckedAt = now.AddDays(-5), IntactAt = now.AddDays(-5), ArchiveETag = "\"old\"" },

                // Not checked yet: a re-index handed over the content of a file it found replaced.
                new ArchiveCheck { PhotoId = handedOver, Sha256 = new string('a', 64), ArchiveETag = "\"old\"" });
            return db.SaveChangesAsync(Ct);
        });
        try
        {
            var order = (await WithActivitiesAsync(a => a.FindArchiveCheckCandidatesAsync(new ArchiveCheckQuery(int.MaxValue)))).ToList();

            Assert.True(order.IndexOf(problem) >= 0 && order.IndexOf(problem) < order.IndexOf(never), "a problem is checked again before anything else");
            Assert.True(order.IndexOf(replaced) >= 0 && order.IndexOf(replaced) < order.IndexOf(never), "a file replaced since its last read is checked first");
            Assert.True(order.IndexOf(handedOver) >= 0 && order.IndexOf(handedOver) < order.IndexOf(never), "so is one replaced before its first check");
            Assert.True(order.IndexOf(never) < order.IndexOf(longAgo), "never-checked photos come before checked ones");
            Assert.True(order.IndexOf(longAgo) < order.IndexOf(lately), "the longest unchecked come first");
            // Found missing by an earlier check a minute ago, and perhaps restored since: a new check reads it again at once.
            Assert.True(order.IndexOf(justNow) >= 0 && order.IndexOf(justNow) < order.IndexOf(never), "a problem found moments ago is checked again at once");

            // A photo this check has read or tried to (an outage) is skipped by its later batches, however high it ranks.
            var later = await WithActivitiesAsync(a => a.FindArchiveCheckCandidatesAsync(new ArchiveCheckQuery(int.MaxValue, [problem])));
            Assert.DoesNotContain(problem, later);
            Assert.Contains(never, later);
        }
        finally
        {
            await RetireAsync([.. ids, replaced, handedOver]);
        }
    }

    [Fact]
    public async Task Every_read_counts_toward_the_daily_limit_even_of_the_same_photo()
    {
        Assert.SkipUnless(LocalStackFixture.Enabled, SkipReason);
        var (photo, _) = await ArchiveV2Async(RandomNumberGenerator.GetBytes(20_000));
        try
        {
            await LeaveReadsAsync(photo.Id, left: 2);

            // Checking one photo again and again is what the limit must stop: a photo with a problem is checked first by
            // every run, so counting photos (one row each) instead of reads would never reach the limit.
            Assert.Equal(ArchiveCheckResult.Intact, await CheckAsync(photo.Id));
            Assert.Equal(ArchiveCheckResult.Intact, await CheckAsync(photo.Id));
            var refused = await Assert.ThrowsAsync<ApplicationFailureException>(() => CheckAsync(photo.Id));
            Assert.Equal("LimitReached", refused.ErrorType);
            Assert.Equal(0, (await WithActivitiesAsync(a => a.PlanArchiveCheckAsync())).Quota);
        }
        finally
        {
            await RetireAsync(photo.Id);
        }
    }

    [Fact]
    public async Task Concurrent_reads_never_go_past_the_daily_limit()
    {
        Assert.SkipUnless(LocalStackFixture.Enabled, SkipReason);
        var (photo, _) = await ArchiveV2Async(RandomNumberGenerator.GetBytes(20_000));
        try
        {
            await LeaveReadsAsync(photo.Id, left: 1);

            // Reads reserved by several workers at once (or by forged workflows) get the one read left between them.
            var attempts = await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
            {
                try
                {
                    return await CheckAsync(photo.Id);
                }
                catch (ApplicationFailureException ex) when (ex.ErrorType == "LimitReached")
                {
                    return null;
                }
            }));

            Assert.Single(attempts, r => r == ArchiveCheckResult.Intact);
            Assert.Equal(3, attempts.Count(r => r is null));
        }
        finally
        {
            await RetireAsync(photo.Id);
        }
    }

    [Fact]
    public async Task A_check_runs_as_a_job_on_the_worker()
    {
        Assert.SkipUnless(LocalStackFixture.Enabled, SkipReason);
        var started = DateTimeOffset.UtcNow;
        var (photo, _) = await ArchiveV2Async(RandomNumberGenerator.GetBytes(20_000));
        var jobId = await stack.WithDbAsync(async db =>
        {
            var job = new MaintenanceJob { Id = Guid.CreateVersion7(), Kind = JobKind.CheckArchive, Status = JobStatus.Queued, WorkflowId = WorkflowIds.CheckArchive, RequestedBy = "integration" };
            db.Jobs.Add(job);
            await db.SaveChangesAsync(Ct);
            return job.Id;
        });
        try
        {
            await stack.Workflows.StartArchiveCheckAsync(jobId);
            var job = await stack.WaitForAsync(db => db.Jobs.AsNoTracking().SingleAsync(j => j.Id == jobId), j => j.Status is JobStatus.Completed or JobStatus.Failed or JobStatus.Cancelled, TimeSpan.FromMinutes(3));

            // How many photos it reads depends on what earlier runs left in the dev database and on the daily limit;
            // that it ran to the end on the real worker, and said what it did, does not.
            Assert.True(job.Status == JobStatus.Completed, $"The check ended {job.Status}: {job.Summary}");
            Assert.False(string.IsNullOrWhiteSpace(job.Summary));
        }
        finally
        {
            await RetireAsync(photo.Id);

            // The job read other photos of the dev database too (tests in this collection run one at a time).
            await stack.WithDbAsync(db => db.ArchiveCheckReads.Where(r => r.ReadAt >= started).ExecuteDeleteAsync(CancellationToken.None));
        }
    }

    /// <summary>
    /// Uses up today's archive reads but <paramref name="left"/>, as if the reads had been made already: ledger rows on
    /// the test's own photo, so they go with it.
    /// </summary>
    private async Task LeaveReadsAsync(Guid photoId, int left)
    {
        var plan = await WithActivitiesAsync(a => a.PlanArchiveCheckAsync());
        var used = plan.DailyLimit - plan.ReadsLastDay - left;
        Assert.True(used >= 0, $"The dev database already used {plan.ReadsLastDay} of today's {plan.DailyLimit} archive reads.");
        await stack.WithDbAsync(db =>
        {
            db.ArchiveCheckReads.AddRange(Enumerable.Range(0, used).Select(_ => new ArchiveCheckRead { Id = Guid.CreateVersion7(), PhotoId = photoId, ReadAt = DateTimeOffset.UtcNow }));
            return db.SaveChangesAsync(Ct);
        });
    }

    /// <summary>Encrypts <paramref name="content"/> as an uploaded original and archives it, with its photo record.</summary>
    private async Task<(Photo Photo, byte[] Encrypted)> ArchiveV2Async(byte[] content)
    {
        var id = Guid.CreateVersion7();
        var uploadedAt = DateTimeOffset.UtcNow;
        var key = ArchiveObjectKeys.ForV2(id, uploadedAt);
        var sha256 = Sha256(content);
        var metadata = new EmbeddedPhotoMetadata
        {
            PhotoId = id,
            OriginalFileName = "archive-check.jpg",
            ContentType = "image/jpeg",
            SizeBytes = content.Length,
            Sha256 = sha256,
            UploadedAt = uploadedAt,
            UploadedBy = "integration",
        };

        using var buffer = new MemoryStream();
        var encryptor = await stack.Crypto.CreateArchiveEncryptStreamAsync(buffer, metadata, leaveOpen: true, Ct);
        await using (encryptor)
        {
            await encryptor.WriteAsync(content, Ct);
            await encryptor.CompleteAsync(Ct);
        }

        var encrypted = buffer.ToArray();
        var uploaded = await UploadAsync(key, encrypted);
        var photo = await AddPhotoAsync(id, EncryptionFormat.V2, key, uploaded.ETag, sha256, uploaded.Size);
        return (photo, encrypted);
    }

    // Legacy files named as images must start like one: random content with a JPEG's first bytes.
    private static byte[] JpegLike(int length)
    {
        var content = RandomNumberGenerator.GetBytes(length);
        ((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF, 0xE0]).CopyTo(content);
        return content;
    }

    // A legacy photo encrypted with the archive password, whose content was never recorded.
    private async Task<Guid> AddLegacyAsync(string key, byte[] content)
    {
        var id = Guid.CreateVersion7();
        var uploaded = await UploadAsync(key, await EncryptLegacyAsync(content, stack.ArchivePassword));
        await AddPhotoAsync(id, EncryptionFormat.LegacyV1, key, uploaded.ETag, sha256: null, uploaded.Size);
        return id;
    }

    private static async Task<byte[]> EncryptLegacyAsync(byte[] content, string password)
    {
        using var encrypted = new MemoryStream();
        await LegacyPhotoCipher.EncryptAsync(new MemoryStream(content), encrypted, password, Ct);
        return encrypted.ToArray();
    }

    private async Task<ArchiveObjectInfo> UploadAsync(string key, byte[] encrypted)
    {
        var temp = Path.GetTempFileName();
        try
        {
            await File.WriteAllBytesAsync(temp, encrypted, Ct);
            return await stack.Archive.UploadFileAsync(key, temp, Ct);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    // Runs the nightly re-index now, on the worker (the real code that records replaced files).
    private async Task ReindexAsync()
    {
        var jobId = await stack.WithDbAsync(async db =>
        {
            var job = new MaintenanceJob { Id = Guid.CreateVersion7(), Kind = JobKind.ReindexArchive, Status = JobStatus.Queued, WorkflowId = WorkflowIds.ReindexArchive, RequestedBy = "integration" };
            db.Jobs.Add(job);
            await db.SaveChangesAsync(Ct);
            return job.Id;
        });
        await stack.Workflows.StartReindexAsync(jobId, force: false);
        var job = await stack.WaitForAsync(db => db.Jobs.AsNoTracking().SingleAsync(j => j.Id == jobId), j => j.Status is JobStatus.Completed or JobStatus.Failed or JobStatus.Cancelled, TimeSpan.FromMinutes(3));
        Assert.True(job.Status == JobStatus.Completed, $"The re-index ended {job.Status}: {job.Summary}");
    }

    // A library photo (renditions and description done, so no backfill picks it up meanwhile).
    private Task<Photo> AddPhotoAsync(Guid id, EncryptionFormat format, string key, string etag, string? sha256, long? size = null) =>
        stack.WithDbAsync(async db =>
        {
            var photo = new Photo
            {
                Id = id,
                Source = format == EncryptionFormat.V2 ? PhotoSource.Upload : PhotoSource.Archive,
                Status = PhotoStatus.Ready,
                EncryptionFormat = format,
                ArchiveKey = key,
                ArchiveETag = etag,
                ArchiveSizeBytes = size,
                OriginalFileName = "archive-check.jpg",
                FileName = "archive-check.jpg",
                ContentType = "image/jpeg",
                Sha256 = sha256,
                UploadedAt = DateTimeOffset.UtcNow,
                UploadedBy = "integration",
                RenditionState = ProcessingState.Ready,
                DescriptionState = ProcessingState.Ready,
            };
            db.Photos.Add(photo);
            await db.SaveChangesAsync(Ct);
            return photo;
        });

    private Task<ArchiveCheckResult?> CheckAsync(Guid photoId) => WithActivitiesAsync(a => a.CheckArchivedPhotoAsync(photoId));

    // A fresh scope (and so a fresh DbContext) for every activity call, as on the worker.
    private async Task<T> WithActivitiesAsync<T>(Func<ArchiveCheckActivities, Task<T>> call)
    {
        await using var scope = stack.Services.CreateAsyncScope();
        var activities = new ArchiveCheckActivities(
            scope.ServiceProvider.GetRequiredService<PhotoDbContext>(),
            scope.ServiceProvider.GetRequiredService<PlaintextLoader>(),
            scope.ServiceProvider.GetRequiredService<IOptions<WorkerOptions>>(),
            TimeProvider.System,
            NullLogger<ArchiveCheckActivities>.Instance);
        return await new ActivityEnvironment().RunAsync(() => call(activities));
    }

    private Task<ArchiveCheck> CheckOfAsync(Guid photoId) => stack.WithDbAsync(db => db.ArchiveChecks.AsNoTracking().SingleAsync(c => c.PhotoId == photoId, Ct));

    private Task<Photo> PhotoAsync(Guid photoId) => stack.WithDbAsync(db => db.Photos.AsNoTracking().SingleAsync(p => p.Id == photoId, Ct));

    // Takes the test's photos out of the library and their reads off the ledger (the dev database is shared with later
    // runs and the local site). Only the test, as the database owner, can delete reads: the workers only append them.
    private Task<int> RetireAsync(params Guid[] ids) =>
        stack.WithDbAsync(async db =>
        {
            await db.ArchiveCheckReads.Where(r => ids.Contains(r.PhotoId)).ExecuteDeleteAsync(CancellationToken.None);
            return await db.Photos.Where(p => ids.Contains(p.Id)).ExecuteUpdateAsync(
                s => s.SetProperty(p => p.Status, PhotoStatus.Failed).SetProperty(p => p.StatusDetail, "Integration test photo."),
                CancellationToken.None);
        });

    private static string Sha256(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));
}
