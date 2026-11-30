using System.IO.Compression;
using Microsoft.EntityFrameworkCore;
using PhotoManager.Core.Crypto;
using PhotoManager.Core.Domain;
using PhotoManager.Core.Workflows;
using PhotoManager.Data.Entities;
using PhotoManager.Infrastructure.Storage;
using PhotoManager.Worker;

namespace PhotoManager.IntegrationTests;

[Collection(LocalStackCollection.Name)]
public sealed class PipelineTests(LocalStackFixture stack)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Upload_is_described_rendered_archived_and_self_describing()
    {
        Assert.SkipUnless(LocalStackFixture.Enabled, "Set PHOTOMANAGER_INTEGRATION=1 with docker compose running.");
        var jpeg = TestImages.Jpeg();

        var photoId = await StageUploadAsync(jpeg, "Beach Day.JPG");
        await stack.Workflows.StartIngestAsync(photoId);
        var photo = await stack.WaitForAsync(db => db.Photos.AsNoTracking().SingleAsync(p => p.Id == photoId), p => p.Status is not (PhotoStatus.Queued or PhotoStatus.Processing));

        Assert.Equal(PhotoStatus.Ready, photo.Status);
        Assert.Equal(EncryptionFormat.V2, photo.EncryptionFormat);
        Assert.StartsWith("v2/", photo.ArchiveKey, StringComparison.Ordinal);
        Assert.Equal(ProcessingState.Ready, photo.DescriptionState);
        Assert.Contains("placeholder", photo.Description, StringComparison.Ordinal);
        // Named after its AI description from now on; the archive keeps the name it was uploaded with.
        Assert.Matches("^local_development_placeholder_for_a_(small|large)_photo\\.jpg$", photo.FileName);
        Assert.Equal("Beach Day.JPG", photo.OriginalFileName);
        Assert.Equal(ProcessingState.Ready, photo.RenditionState);
        Assert.Equal((1600, 1200), (photo.Width, photo.Height));
        Assert.Equal(new DateTimeOffset(2024, 7, 4, 18, 22, 1, TimeSpan.Zero), photo.TakenAt);
        Assert.False(await stack.Blobs.ExistsAsync(BlobArea.Staging, BlobNames.Staging(photoId), Ct), "staged upload should be deleted");

        // The archive object decrypts (archive key) to the exact original and carries sealed metadata.
        await using (var encrypted = await stack.Archive.OpenReadAsync(photo.ArchiveKey!, Ct))
        await using (var plaintext = (V2DecryptStream)await stack.Crypto.OpenArchiveDecryptStreamAsync(encrypted, EncryptionFormat.V2, Ct))
        {
            using var copy = new MemoryStream();
            await plaintext.CopyToAsync(copy, Ct);
            Assert.Equal(jpeg, copy.ToArray());
            Assert.Equal(photoId, plaintext.Metadata!.PhotoId);
            Assert.Equal(photo.Description, plaintext.Metadata.Description);
            Assert.Equal("Beach Day.JPG", plaintext.Metadata.OriginalFileName); // original casing kept when the extension already matches
        }

        // Renditions are web-key encrypted WebP files.
        await using var thumbnail = await stack.Crypto.OpenWebDecryptStreamAsync(await stack.Blobs.OpenReadAsync(BlobArea.Renditions, BlobNames.Thumbnail(photoId), Ct), Ct);
        var header = new byte[12];
        await thumbnail.ReadExactlyAsync(header, Ct);
        Assert.Equal("WEBP", System.Text.Encoding.ASCII.GetString(header, 8, 4));
    }

    [Fact]
    public async Task Upload_without_an_ai_description_is_archived_and_left_for_later()
    {
        Assert.SkipUnless(LocalStackFixture.Enabled, "Set PHOTOMANAGER_INTEGRATION=1 with docker compose running.");
        var photoId = await StageUploadAsync(TestImages.Jpeg(400, 300), "no-ai.jpg");

        await stack.Workflows.StartIngestAsync(photoId, skipDescription: true);
        var photo = await stack.WaitForAsync(db => db.Photos.AsNoTracking().SingleAsync(p => p.Id == photoId), p => p.Status is not (PhotoStatus.Queued or PhotoStatus.Processing));

        Assert.Equal(PhotoStatus.Ready, photo.Status);
        Assert.Equal(ProcessingState.Ready, photo.RenditionState);
        Assert.Null(photo.Description);
        Assert.Equal("no-ai.jpg", photo.FileName);
        Assert.Equal(ProcessingState.NotStarted, photo.DescriptionState); // picked up by "Generate missing descriptions"
    }

    [Fact]
    public async Task Duplicate_and_corrupt_uploads_are_rejected_without_archiving()
    {
        Assert.SkipUnless(LocalStackFixture.Enabled, "Set PHOTOMANAGER_INTEGRATION=1 with docker compose running.");
        var jpeg = TestImages.Jpeg(800, 600);
        var first = await StageUploadAsync(jpeg, "first.jpg");
        await stack.Workflows.StartIngestAsync(first);
        await stack.WaitForAsync(db => db.Photos.AsNoTracking().SingleAsync(p => p.Id == first), p => p.Status == PhotoStatus.Ready);

        var duplicate = await StageUploadAsync(jpeg, "copy.jpg");
        await stack.Workflows.StartIngestAsync(duplicate);
        var duplicatePhoto = await stack.WaitForAsync(db => db.Photos.AsNoTracking().SingleAsync(p => p.Id == duplicate), p => p.Status is PhotoStatus.Duplicate or PhotoStatus.Failed or PhotoStatus.Ready);
        Assert.Equal(PhotoStatus.Duplicate, duplicatePhoto.Status);
        Assert.Null(duplicatePhoto.ArchiveKey);

        // JPEG magic bytes followed by garbage: passes sniffing, fails decoding -> permanent failure, no retries.
        var corrupt = await StageUploadAsync([0xFF, 0xD8, 0xFF, 0xE0, .. new byte[5000]], "broken.jpg");
        await stack.Workflows.StartIngestAsync(corrupt);
        var corruptPhoto = await stack.WaitForAsync(db => db.Photos.AsNoTracking().SingleAsync(p => p.Id == corrupt), p => p.Status is PhotoStatus.Failed or PhotoStatus.Ready, TimeSpan.FromSeconds(60));
        Assert.Equal(PhotoStatus.Failed, corruptPhoto.Status);
        Assert.False(string.IsNullOrWhiteSpace(corruptPhoto.StatusDetail));
    }

    [Fact]
    public async Task Legacy_objects_are_indexed_backfilled_described_and_downloadable()
    {
        Assert.SkipUnless(LocalStackFixture.Enabled, "Set PHOTOMANAGER_INTEGRATION=1 with docker compose running.");

        // An object exactly as protect.ps1 would have written it.
        var jpeg = TestImages.Jpeg(1200, 900, offsetTimeOriginal: "-04:00");
        var key = $"2024-05-01/integration_{Guid.NewGuid():N}_beach_day.jpg.encrypted";
        var temp = Path.GetTempFileName();
        try
        {
            await using (var file = File.Create(temp))
            {
                await LegacyPhotoCipher.EncryptAsync(new MemoryStream(jpeg), file, stack.ArchivePassword, Ct);
            }

            await stack.Archive.UploadFileAsync(key, temp, Ct);
        }
        finally
        {
            File.Delete(temp);
        }

        var reindexJob = await CreateJobAsync(JobKind.ReindexArchive, WorkflowIds.ReindexArchive);
        await stack.Workflows.StartReindexAsync(reindexJob, force: false);
        await WaitForJobAsync(reindexJob);
        var legacy = await stack.WithDbAsync(db => db.Photos.AsNoTracking().SingleAsync(p => p.ArchiveKey == key));
        Assert.Equal(EncryptionFormat.LegacyV1, legacy.EncryptionFormat);
        Assert.Equal(PhotoSource.Archive, legacy.Source);
        Assert.Equal(new DateTimeOffset(2024, 5, 1, 0, 0, 0, TimeSpan.Zero), legacy.UploadedAt);
        Assert.Contains("beach", legacy.SearchKeywords, StringComparison.Ordinal);

        var backfill = await CreateJobAsync(JobKind.BackfillRenditions, WorkflowIds.Backfill(JobKind.BackfillRenditions));
        await stack.Workflows.StartBackfillAsync(backfill, JobKind.BackfillRenditions);
        await WaitForJobAsync(backfill, TimeSpan.FromMinutes(3));
        legacy = await stack.WithDbAsync(db => db.Photos.AsNoTracking().SingleAsync(p => p.Id == legacy.Id));
        Assert.Equal(ProcessingState.Ready, legacy.RenditionState);
        Assert.Equal((1200, 900), (legacy.Width, legacy.Height));

        // 18:22:01 at -04:00 (the camera's zone) is stored as the same instant in UTC. A non-UTC value used to make
        // every save of a phone photo fail ("only offset 0 (UTC) is supported").
        Assert.Equal(new DateTimeOffset(2024, 7, 4, 22, 22, 1, TimeSpan.Zero), legacy.TakenAt);
        Assert.NotNull(legacy.Sha256);

        await stack.Workflows.StartDescribeAsync(legacy.Id);
        var described = await stack.WaitForAsync(db => db.Photos.AsNoTracking().SingleAsync(p => p.Id == legacy.Id), p => p.DescriptionState == ProcessingState.Ready);

        // "Describe" renames the photo after its description; the name from the object key is kept and still searchable.
        Assert.Matches("^local_development_placeholder_for_a_(small|large)_photo\\.jpg$", described.FileName);
        Assert.Equal(legacy.OriginalFileName, described.OriginalFileName);
        Assert.Contains("beach", described.SearchKeywords, StringComparison.Ordinal);

        // A ZIP of the legacy photo plus a fresh upload (not described, so it keeps its name): originals decrypted by
        // the worker, re-encrypted for the web tier, and named as in the library.
        var uploadJpeg = TestImages.Jpeg(640, 480);
        var uploaded = await StageUploadAsync(uploadJpeg, "zip-me.jpg");
        await stack.Workflows.StartIngestAsync(uploaded, skipDescription: true);
        await stack.WaitForAsync(db => db.Photos.AsNoTracking().SingleAsync(p => p.Id == uploaded), p => p.Status == PhotoStatus.Ready);

        var downloadId = Guid.CreateVersion7();
        await stack.WithDbAsync(async db =>
        {
            db.Downloads.Add(new PreparedDownload { Id = downloadId, Status = DownloadStatus.Pending, PhotoIds = [legacy.Id, uploaded], RequestedBy = "integration", FileName = "photos.zip", ExpiresAt = DateTimeOffset.UtcNow.AddDays(1) });
            return await db.SaveChangesAsync(Ct);
        });
        await stack.Workflows.StartPrepareDownloadAsync(downloadId);
        var download = await stack.WaitForAsync(db => db.Downloads.AsNoTracking().SingleAsync(d => d.Id == downloadId), d => d.Status != DownloadStatus.Pending);
        Assert.Equal(DownloadStatus.Ready, download.Status);

        await using var zipPlain = await stack.Crypto.OpenWebDecryptStreamAsync(await stack.Blobs.OpenReadAsync(BlobArea.Downloads, download.BlobName!, Ct), Ct);
        using var zipBytes = new MemoryStream();
        await zipPlain.CopyToAsync(zipBytes, Ct);
        zipBytes.Position = 0;
        using var zip = new ZipArchive(zipBytes, ZipArchiveMode.Read);
        Assert.Equal([described.FileName, "zip-me.jpg"], zip.Entries.Select(e => e.Name).Order(StringComparer.Ordinal));
        var legacyEntry = zip.Entries.Single(e => e.Name == described.FileName);
        using var entryCopy = new MemoryStream();
        await using (var entryStream = await legacyEntry.OpenAsync(Ct))
        {
            await entryStream.CopyToAsync(entryCopy, Ct);
        }

        Assert.Equal(jpeg, entryCopy.ToArray());
    }

    [Fact]
    public async Task Recovery_from_the_archive_keeps_one_ready_copy_of_identical_uploads()
    {
        Assert.SkipUnless(LocalStackFixture.Enabled, "Set PHOTOMANAGER_INTEGRATION=1 with docker compose running.");

        // Two identical uploads archived at the same moment leave two v2 files with the same content (ingest hides the
        // later one as a duplicate). Rebuilding the records from the archive alone must do the same, instead of failing
        // on the one-ready-copy-per-content rule at that page and every page after it.
        var jpeg = TestImages.Jpeg(640, 480);
        var first = await StageUploadAsync(jpeg, "twin.jpg");
        await stack.Workflows.StartIngestAsync(first);
        var original = await stack.WaitForAsync(db => db.Photos.AsNoTracking().SingleAsync(p => p.Id == first), p => p.Status == PhotoStatus.Ready);
        var twin = Guid.CreateVersion7();
        await ArchiveV2CopyAsync(jpeg, twin, original);

        // The database loses both records (as after restoring an older backup); the re-index rebuilds them.
        await stack.WithDbAsync(db => db.Photos.Where(p => p.Id == first || p.Id == twin).ExecuteDeleteAsync(Ct));
        var job = await CreateJobAsync(JobKind.ReindexArchive, WorkflowIds.ReindexArchive);
        await stack.Workflows.StartReindexAsync(job, force: false);
        await WaitForJobAsync(job);

        var recovered = await stack.WithDbAsync(db => db.Photos.AsNoTracking().Where(p => p.Id == first || p.Id == twin).ToListAsync(Ct));
        Assert.Equal(2, recovered.Count);
        Assert.Single(recovered, p => p.Status == PhotoStatus.Ready);
        Assert.Single(recovered, p => p.Status == PhotoStatus.Duplicate);
        Assert.All(recovered, p => Assert.Equal(original.Sha256, p.Sha256));

        // Names come back too: after the sealed AI description, or the sealed uploaded name when there is none.
        var rebuilt = recovered.Single(p => p.Id == first);
        Assert.Equal((original.FileName, original.OriginalFileName), (rebuilt.FileName, rebuilt.OriginalFileName));
        Assert.Equal("twin-copy.jpg", recovered.Single(p => p.Id == twin).FileName);
    }

    [Fact]
    public async Task Worker_refuses_downloads_beyond_the_daily_limit()
    {
        Assert.SkipUnless(LocalStackFixture.Enabled, "Set PHOTOMANAGER_INTEGRATION=1 with docker compose running.");
        var limit = new WorkerOptions().MaxDownloadPhotosPerDay; // the fixture keeps the default
        var photoId = await StageUploadAsync(TestImages.Jpeg(320, 240), "limit.jpg");
        await stack.Workflows.StartIngestAsync(photoId);
        await stack.WaitForAsync(db => db.Photos.AsNoTracking().SingleAsync(p => p.Id == photoId), p => p.Status == PhotoStatus.Ready);

        // A full day's worth of downloads the workers already prepared (their ledger), then a request for one more photo.
        // Also a forged record of the kind a compromised web tier can insert (a vast "skipped" count, prepared in ten
        // years): it must not buy anything, as the limit is counted from the workers' ledger alone.
        var earlier = Guid.CreateVersion7();
        var forged = Guid.CreateVersion7();
        var downloadId = Guid.CreateVersion7();
        try
        {
            await stack.WithDbAsync(async db =>
            {
                var now = DateTimeOffset.UtcNow;
                db.Downloads.Add(new PreparedDownload { Id = earlier, Status = DownloadStatus.Ready, PhotoIds = [.. Enumerable.Range(0, limit).Select(_ => Guid.NewGuid())], RequestedBy = "integration", FileName = "earlier.zip", BlobName = "earlier", ExpiresAt = now.AddHours(1), PreparedAt = now.AddHours(-1) });
                db.DownloadReservations.Add(new DownloadReservation { Id = Guid.CreateVersion7(), DownloadId = earlier, Photos = limit, ReservedAt = now.AddHours(-1) });
                db.Downloads.Add(new PreparedDownload { Id = forged, Status = DownloadStatus.Ready, PhotoIds = [], SkippedCount = 1_000_000_000, RequestedBy = "integration", FileName = "forged.zip", ExpiresAt = now.AddDays(1), PreparedAt = now.AddYears(10) });
                db.Downloads.Add(new PreparedDownload { Id = downloadId, Status = DownloadStatus.Pending, PhotoIds = [photoId], RequestedBy = "integration", FileName = "photo", ExpiresAt = now.AddDays(1) });
                return await db.SaveChangesAsync(Ct);
            });

            await stack.Workflows.StartPrepareDownloadAsync(downloadId);
            var download = await stack.WaitForAsync(db => db.Downloads.AsNoTracking().SingleAsync(d => d.Id == downloadId), d => d.Status != DownloadStatus.Pending);

            Assert.Equal(DownloadStatus.Failed, download.Status);
            Assert.Contains("daily download limit", download.Error, StringComparison.Ordinal);
            Assert.Null(download.PreparedAt);
        }
        finally
        {
            // The limit looks back 24 hours: leave nothing behind that would refuse downloads in later runs.
            await stack.WithDbAsync(async db =>
            {
                await db.DownloadReservations.Where(r => r.DownloadId == earlier || r.DownloadId == downloadId).ExecuteDeleteAsync(CancellationToken.None);
                return await db.Downloads.Where(d => d.Id == earlier || d.Id == forged).ExecuteDeleteAsync(CancellationToken.None);
            });
        }
    }

    /// <summary>Writes a genuine v2 archive file of <paramref name="content"/> for another photo id, as a second upload would.</summary>
    private async Task ArchiveV2CopyAsync(byte[] content, Guid photoId, Photo like)
    {
        var metadata = new EmbeddedPhotoMetadata
        {
            PhotoId = photoId,
            OriginalFileName = "twin-copy.jpg",
            ContentType = "image/jpeg",
            SizeBytes = content.Length,
            Sha256 = like.Sha256,
            UploadedAt = like.UploadedAt,
            UploadedBy = "integration",
        };
        var temp = Path.GetTempFileName();
        try
        {
            var encryptor = await stack.Crypto.CreateArchiveEncryptStreamAsync(File.Create(temp), metadata, leaveOpen: false, Ct);
            await using (encryptor)
            {
                await encryptor.WriteAsync(content, Ct);
                await encryptor.CompleteAsync(Ct);
            }

            await stack.Archive.UploadFileAsync(ArchiveObjectKeys.ForV2(photoId, like.UploadedAt), temp, Ct);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    /// <summary>Stages an upload exactly like the API's UploadService (web-key encryption into the staging container).</summary>
    private async Task<Guid> StageUploadAsync(byte[] content, string fileName)
    {
        var id = Guid.CreateVersion7();
        var encryptor = await stack.Crypto.CreateWebEncryptStreamAsync(await stack.Blobs.OpenWriteAsync(BlobArea.Staging, BlobNames.Staging(id), Ct), leaveOpen: false, Ct);
        await using (encryptor)
        {
            await encryptor.WriteAsync(content, Ct);
            await encryptor.CompleteAsync(Ct);
        }

        await stack.WithDbAsync(async db =>
        {
            db.Photos.Add(new Photo
            {
                Id = id,
                Source = PhotoSource.Upload,
                Status = PhotoStatus.Queued,
                OriginalFileName = FileNames.WithExtension(FileNames.Sanitize(fileName), ".jpg"),
                FileName = FileNames.WithExtension(FileNames.Sanitize(fileName), ".jpg"),
                ContentType = "image/jpeg",
                UploadedAt = DateTimeOffset.UtcNow,
                UploadedBy = "integration",
                DescriptionState = ProcessingState.Pending,
                RenditionState = ProcessingState.Pending,
            });
            return await db.SaveChangesAsync(Ct);
        });
        return id;
    }

    private Task<Guid> CreateJobAsync(JobKind kind, string workflowId) =>
        stack.WithDbAsync(async db =>
        {
            var job = new MaintenanceJob { Id = Guid.CreateVersion7(), Kind = kind, Status = JobStatus.Queued, WorkflowId = workflowId, RequestedBy = "integration" };
            db.Jobs.Add(job);
            await db.SaveChangesAsync(Ct);
            return job.Id;
        });

    private async Task WaitForJobAsync(Guid jobId, TimeSpan? timeout = null)
    {
        var job = await stack.WaitForAsync(db => db.Jobs.AsNoTracking().SingleAsync(j => j.Id == jobId), j => j.Status is JobStatus.Completed or JobStatus.Failed or JobStatus.Cancelled, timeout);
        Assert.True(job.Status == JobStatus.Completed, $"Job {job.Kind} ended {job.Status}: {job.Summary}");
    }
}
