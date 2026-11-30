using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PhotoManager.Core.Crypto;
using PhotoManager.Core.Domain;
using PhotoManager.Data;
using PhotoManager.Data.Entities;
using PhotoManager.Infrastructure.Crypto;
using PhotoManager.Infrastructure.Storage;
using PhotoManager.Worker;
using PhotoManager.Worker.Activities;
using Temporalio.Exceptions;
using Temporalio.Testing;

namespace PhotoManager.IntegrationTests;

/// <summary>
/// The daily download limit against the real database (docs/adr/0001-split-keys.md): counted from the workers' ledger,
/// set aside before any original is read, one reservation at a time. The photos here point at archive files that do
/// not exist, so a download that gets past the limit fails at its first read, after reserving; nothing is decrypted.
/// Every row made here is removed again, so the shared dev database keeps its limit.
/// </summary>
[Collection(LocalStackCollection.Name)]
public sealed class DownloadLimitTests(LocalStackFixture stack)
{
    private const string SkipReason = "Set PHOTOMANAGER_INTEGRATION=1 with docker compose running.";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_download_counts_before_any_original_is_read_even_when_it_then_fails()
    {
        Assert.SkipUnless(LocalStackFixture.Enabled, SkipReason);
        var photo = await AddPhotoAsync();
        var download = await AddDownloadAsync(photo);
        try
        {
            // A download that fails part-way may already have written (and exposed) some originals: it still counts.
            var failure = await Assert.ThrowsAsync<ApplicationFailureException>(() => PrepareAsync(download, limit: 2000));
            Assert.Equal("NotFound", failure.ErrorType);
            Assert.Equal([1], await ReservedAsync(download));
        }
        finally
        {
            await CleanUpAsync([photo], [download]);
        }
    }

    [Fact]
    public async Task Concurrent_downloads_never_go_past_the_daily_limit()
    {
        Assert.SkipUnless(LocalStackFixture.Enabled, SkipReason);
        var photo = await AddPhotoAsync();
        Guid[] downloads = [await AddDownloadAsync(photo), await AddDownloadAsync(photo), await AddDownloadAsync(photo)];
        try
        {
            // Room for exactly one more photo today; three workers prepare a one-photo download at once.
            var limit = await stack.WithDbAsync(db => db.DownloadReservations.Where(r => r.ReservedAt > DateTimeOffset.UtcNow.AddDays(-1)).SumAsync(r => r.Photos, Ct)) + 1;
            var outcomes = await Task.WhenAll(downloads.Select(async id =>
            {
                try
                {
                    await PrepareAsync(id, limit);
                    return "prepared";
                }
                catch (ApplicationFailureException ex)
                {
                    return ex.ErrorType!;
                }
            }));

            Assert.Equal(["LimitReached", "LimitReached", "NotFound"], outcomes.Order());
            Assert.Equal(1, await stack.WithDbAsync(db => db.DownloadReservations.CountAsync(r => downloads.Contains(r.DownloadId), Ct)));
        }
        finally
        {
            await CleanUpAsync([photo], downloads);
        }
    }

    [Fact]
    public async Task A_prepared_download_is_never_prepared_again_whatever_its_status_says()
    {
        Assert.SkipUnless(LocalStackFixture.Enabled, SkipReason);
        var photo = await AddPhotoAsync();
        var download = await AddDownloadAsync(photo);
        try
        {
            // Prepared by a worker earlier; the web tier (which may update the status) has set it back to Pending.
            await stack.WithDbAsync(db => db.Downloads.Where(d => d.Id == download).ExecuteUpdateAsync(s => s.SetProperty(d => d.PreparedAt, DateTimeOffset.UtcNow.AddHours(-1)), Ct));

            await PrepareAsync(download, limit: 2000);

            Assert.Empty(await ReservedAsync(download)); // nothing read, nothing counted
        }
        finally
        {
            await CleanUpAsync([photo], [download]);
        }
    }

    // A library photo whose archive file does not exist: reading it fails with NotFound, after the reservation.
    private Task<Guid> AddPhotoAsync() =>
        stack.WithDbAsync(async db =>
        {
            var id = Guid.CreateVersion7();
            db.Photos.Add(new Photo
            {
                Id = id,
                Source = PhotoSource.Upload,
                Status = PhotoStatus.Ready,
                EncryptionFormat = EncryptionFormat.V2,
                ArchiveKey = ArchiveObjectKeys.ForV2(id, DateTimeOffset.UtcNow),
                ArchiveETag = "\"never-uploaded\"",
                OriginalFileName = "download-limit.jpg",
                FileName = "download-limit.jpg",
                ContentType = "image/jpeg",
                UploadedAt = DateTimeOffset.UtcNow,
                UploadedBy = "integration",
                RenditionState = ProcessingState.Ready,
                DescriptionState = ProcessingState.Ready,
            });
            await db.SaveChangesAsync(Ct);
            return id;
        });

    private Task<Guid> AddDownloadAsync(Guid photo) =>
        stack.WithDbAsync(async db =>
        {
            var id = Guid.CreateVersion7();
            db.Downloads.Add(new PreparedDownload { Id = id, Status = DownloadStatus.Pending, PhotoIds = [photo], RequestedBy = "integration", FileName = "photo", ExpiresAt = DateTimeOffset.UtcNow.AddDays(1) });
            await db.SaveChangesAsync(Ct);
            return id;
        });

    // Runs the activity as a worker would, in a fresh scope, with the given daily limit.
    private async Task PrepareAsync(Guid download, int limit)
    {
        await using var scope = stack.Services.CreateAsyncScope();
        var activities = new DownloadActivities(
            scope.ServiceProvider.GetRequiredService<PhotoDbContext>(),
            scope.ServiceProvider.GetRequiredService<PlaintextLoader>(),
            scope.ServiceProvider.GetRequiredService<PhotoCryptoService>(),
            scope.ServiceProvider.GetRequiredService<IBlobStore>(),
            Options.Create(new WorkerOptions { MaxDownloadPhotosPerDay = limit }),
            TimeProvider.System,
            NullLogger<DownloadActivities>.Instance);
        await new ActivityEnvironment().RunAsync(() => activities.PrepareDownloadAsync(download));
    }

    private Task<List<int>> ReservedAsync(Guid download) =>
        stack.WithDbAsync(db => db.DownloadReservations.Where(r => r.DownloadId == download).Select(r => r.Photos).ToListAsync(Ct));

    // As the database owner: the workers only ever append to the ledger, and nothing deletes downloads or photos.
    private Task<int> CleanUpAsync(Guid[] photos, Guid[] downloads) =>
        stack.WithDbAsync(async db =>
        {
            await db.DownloadReservations.Where(r => downloads.Contains(r.DownloadId)).ExecuteDeleteAsync(CancellationToken.None);
            await db.Downloads.Where(d => downloads.Contains(d.Id)).ExecuteDeleteAsync(CancellationToken.None);
            return await db.Photos.Where(p => photos.Contains(p.Id)).ExecuteUpdateAsync(
                s => s.SetProperty(p => p.Status, PhotoStatus.Failed).SetProperty(p => p.StatusDetail, "Integration test photo."),
                CancellationToken.None);
        });
}
