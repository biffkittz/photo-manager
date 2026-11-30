using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PhotoManager.Core.Crypto;
using PhotoManager.Core.Domain;
using PhotoManager.Core.Workflows;
using PhotoManager.Data;
using PhotoManager.Data.Entities;
using PhotoManager.Infrastructure.Storage;
using Temporalio.Activities;

namespace PhotoManager.Worker.Activities;

/// <summary>
/// The archive health check (task queue photo-batch, docs/adr/0015-archive-health-check.md): reads library originals
/// back from the archive, decrypts them completely and compares them with their recorded content. Nothing is
/// written anywhere but the check's own result: the plaintext is only hashed, in bounded memory, and never leaves
/// the worker. A photo's status is never changed here (the re-index decides what is missing, with its safety limits).
/// The daily limit is enforced where the archive is read (<see cref="CheckArchivedPhotoAsync"/>), not only when a check
/// is planned: workflow input can be forged by anyone who can start workflows, which includes the web tier.
/// </summary>
public sealed class ArchiveCheckActivities(
    PhotoDbContext db,
    PlaintextLoader loader,
    IOptions<WorkerOptions> options,
    TimeProvider time,
    ILogger<ArchiveCheckActivities> logger)
{
    private const int BufferSize = 81920;
    private const long HeartbeatEveryBytes = 16L * 1024 * 1024;

    // Serializes reservations of reads across all workers (any constant no other code in this database locks on).
    private const long ReadLedgerLock = 0x0015_0001;

    /// <summary>Sizes a check: a night's share of the library, less whatever the daily limit no longer allows.</summary>
    /// <returns>The library size, the reads in the last 24 hours, the daily limit and how many this check may read.</returns>
    [Activity("PlanArchiveCheck")]
    public async Task<ArchiveCheckPlan> PlanArchiveCheckAsync()
    {
        var ct = ActivityExecutionContext.Current.CancellationToken;
        var library = await Library().CountAsync(ct);
        var reads = await ReadsLastDayAsync(ct);
        var maxReads = options.Value.MaxArchiveCheckReadsPerDay;
        return new ArchiveCheckPlan(library, reads, ArchiveChecks.DailyLimit(library, maxReads), ArchiveChecks.Quota(library, reads, maxReads));
    }

    /// <summary>
    /// Returns the next photos to check: first those whose last check found a problem (so a fix shows up the next day)
    /// and those whose archive file was replaced since it was last read (so a replacement is noticed the next day),
    /// then those never checked, then the longest unchecked. Photos the check has already read or tried to are skipped;
    /// nothing else is, however recently an earlier check read it.
    /// </summary>
    /// <param name="query">How many to return and which photos to skip.</param>
    /// <returns>Photo ids.</returns>
    [Activity("FindArchiveCheckCandidates")]
    public async Task<IReadOnlyList<Guid>> FindArchiveCheckCandidatesAsync(ArchiveCheckQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        var skip = query.Skip ?? [];
        var candidates =
            from photo in Library()
            join check in db.ArchiveChecks on photo.Id equals check.PhotoId into checks
            from check in checks.DefaultIfEmpty()
            where !skip.Contains(photo.Id)
            orderby (check == null ? 1 : check.Result != ArchiveCheckResult.Intact || check.ArchiveETag != photo.ArchiveETag ? 0 : 2), check!.CheckedAt, photo.Id
            select photo.Id;
        return await candidates.Take(query.Limit).ToListAsync(ActivityExecutionContext.Current.CancellationToken);
    }

    /// <summary>
    /// Reads one original back, decrypts it completely (v2 authenticates every chunk) and compares its SHA-256 with the
    /// content it must have, then records the result. A v2 file must also be the photo's own and match the hash sealed
    /// into it at upload, both under the archive password, so neither the database nor the bucket alone can make a
    /// wrong file pass. Archive or database outages are left to Temporal's retries; only what the file itself says
    /// becomes a result. Every attempt first records a read in the ledger, and fails with
    /// <see cref="ActivityErrors.LimitReached"/> (not retried) once the daily limit is used up.
    /// </summary>
    /// <param name="photoId">The photo.</param>
    /// <returns>The result, or <see langword="null"/> when the photo is no longer in the library.</returns>
    [Activity("CheckArchivedPhoto")]
    public async Task<ArchiveCheckResult?> CheckArchivedPhotoAsync(Guid photoId)
    {
        var context = ActivityExecutionContext.Current;
        var ct = context.CancellationToken;
        try
        {
            var photo = await Library().AsNoTracking().SingleOrDefaultAsync(p => p.Id == photoId, ct);
            if (photo is null)
            {
                return null;
            }

            var check = await db.ArchiveChecks.AsNoTracking().SingleOrDefaultAsync(c => c.PhotoId == photoId, ct);
            var expected = ExpectedSha256(photo.Sha256, check);
            var (result, found) = await ReadAsync(photo, expected, context, ct);
            await RecordAsync(photo, result, found, expected, ct);
            if (result != ArchiveCheckResult.Intact)
            {
                logger.LogWarning("Archive check: the original of photo {PhotoId} is {Result}", photoId, result);
            }

            return result;
        }
        catch (Exception ex) when (ActivityErrors.TryTranslate(ex, out var failure))
        {
            throw failure;
        }
    }

    /// <summary>
    /// Records what a check found, in one atomic upsert: another writer may have created the photo's row since it was
    /// read (the re-index handing over a replaced file's hash, or a check started some other way), and a plain insert
    /// would then fail and have the whole file read again.
    /// </summary>
    /// <remarks>
    /// The content the original must have is set once and then kept, whatever later checks find or the photo record
    /// says (a re-index clears the record's hash when the file is replaced, and the thumbnail backfill then records the
    /// new content's): <c>COALESCE</c> keeps the row's. Only an admin keeping the new file changes it. An archive file
    /// whose content was never recorded is held to what its first intact read found.
    /// </remarks>
    private Task<int> RecordAsync(Photo photo, ArchiveCheckResult result, string? found, string? expected, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var intact = result == ArchiveCheckResult.Intact;
        DateTimeOffset? intactAt = intact ? now : null;
        var mustBe = expected ?? (intact ? found : null);
        return db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO archive_checks (photo_id, result, checked_at, intact_at, sha256, found_sha256, archive_e_tag)
            VALUES ({photo.Id}, {result.ToString()}, {now}, {intactAt}, {mustBe}, {found}, {photo.ArchiveETag})
            ON CONFLICT (photo_id) DO UPDATE SET
                result = EXCLUDED.result,
                checked_at = EXCLUDED.checked_at,
                intact_at = COALESCE(EXCLUDED.intact_at, archive_checks.intact_at),
                sha256 = COALESCE(archive_checks.sha256, EXCLUDED.sha256),
                found_sha256 = EXCLUDED.found_sha256,
                archive_e_tag = EXCLUDED.archive_e_tag
            """,
            cancellationToken);
    }

    /// <summary>
    /// Keeps a replaced legacy original (an admin's decision, for a file replaced on purpose, for example re-uploaded
    /// with protect.ps1): the content its latest check found becomes what it must be. Nothing is read, so a file
    /// changed again since that check shows up at the next one. The photo's thumbnails and hash were made from the old
    /// content, so they are recomputed by the next "Generate missing thumbnails", as after a re-index finds a file
    /// replaced. v2 files are never kept: they are sealed to their photo, so a changed one is always the wrong file.
    /// </summary>
    /// <param name="input">The photo, and who decided.</param>
    /// <returns>A task that completes when the decision is recorded.</returns>
    [Activity("KeepArchivedFile")]
    public async Task KeepArchivedFileAsync(KeepArchiveFileInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var ct = ActivityExecutionContext.Current.CancellationToken;
        try
        {
            var photo = await Library().SingleOrDefaultAsync(p => p.Id == input.PhotoId, ct);
            var check = await db.ArchiveChecks.SingleOrDefaultAsync(c => c.PhotoId == input.PhotoId, ct);
            if (check is { Result: ArchiveCheckResult.Intact, Sha256: { } kept } && kept == check.FoundSha256)
            {
                return; // already the content it must have (a retry)
            }

            if (photo is not { EncryptionFormat: EncryptionFormat.LegacyV1 } || check is not { Result: ArchiveCheckResult.Changed, FoundSha256: { } found })
            {
                throw ActivityErrors.Permanent(ActivityErrors.InvalidState, "Only a legacy original whose latest check found it changed can be kept.");
            }

            check.Sha256 = found;
            check.Result = ArchiveCheckResult.Intact;
            check.IntactAt = check.CheckedAt;
            if (!string.Equals(photo.Sha256, found, StringComparison.Ordinal))
            {
                photo.Sha256 = null;
                photo.SizeBytes = null;
                photo.RenditionState = ProcessingState.NotStarted;
            }

            await db.SaveChangesAsync(ct);
            logger.LogInformation("Archive check: {RequestedBy} kept the replaced original of photo {PhotoId}", input.RequestedBy, input.PhotoId);
        }
        catch (Exception ex) when (ActivityErrors.TryTranslate(ex, out var failure))
        {
            throw failure;
        }
    }

    /// <summary>
    /// The content an original must have: what the check recorded for it, once it has (the authority from then on);
    /// before that, the photo's recorded hash; otherwise unknown, and the first intact read sets it.
    /// </summary>
    /// <param name="recordedSha256">The photo's recorded content hash, if known.</param>
    /// <param name="previous">The check's record of the photo, if any.</param>
    /// <returns>The expected hash, or <see langword="null"/> when it is not known.</returns>
    internal static string? ExpectedSha256(string? recordedSha256, ArchiveCheck? previous) => previous?.Sha256 ?? recordedSha256;

    private async Task<(ArchiveCheckResult Result, string? Found)> ReadAsync(Photo photo, string? expected, ActivityExecutionContext context, CancellationToken cancellationToken)
    {
        // Only workers record where a photo is archived, but the web tier can create photo rows: a row pointing at a
        // file that cannot be this photo's is reported, never read.
        if (!ArchiveObjectKeys.BelongsTo(photo.ArchiveKey!, photo.Id, photo.EncryptionFormat!.Value))
        {
            logger.LogWarning("Archive check: photo {PhotoId} points at an archive file that is not its own", photo.Id);
            return (ArchiveCheckResult.Unreadable, null);
        }

        await ReserveReadAsync(photo.Id, cancellationToken);
        string found;
        string? sealedSha256;
        var head = new byte[ImageSignatures.RequiredPrefixLength];
        bool plausible;
        try
        {
            var plaintext = await loader.OpenArchivedAsync(photo, cancellationToken);
            await using (plaintext)
            {
                sealedSha256 = (plaintext as V2DecryptStream)?.Metadata?.Sha256;
                found = await HashAsync(plaintext, head, context, cancellationToken);
            }

            plausible = photo.EncryptionFormat != EncryptionFormat.LegacyV1 || LooksLikeItsName(photo.ArchiveKey!, head);
        }
        catch (StorageObjectNotFoundException)
        {
            return (ArchiveCheckResult.Missing, null);
        }
        catch (ArchiveFileMismatchException)
        {
            // A valid v2 file, but sealed to another photo: copied over this one, so not the photo that was archived.
            logger.LogWarning("Archive check: the archive file of photo {PhotoId} is another photo's", photo.Id);
            return (ArchiveCheckResult.Changed, null);
        }
        catch (Exception ex) when (ex is PhotoDecryptionException or PhotoKeyUnavailableException or CryptographicException)
        {
            // A damaged or truncated file, or one encrypted with a password the workers do not have (legacy files
            // report that as bad padding, v2 files as an unknown key or a failed authentication).
            logger.LogWarning("Archive check: the original of photo {PhotoId} could not be decrypted ({Error})", photo.Id, ex.GetType().Name);
            return (ArchiveCheckResult.Unreadable, null);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(head);
        }

        if (!plausible)
        {
            logger.LogWarning("Archive check: the original of photo {PhotoId} decrypts to something that is not a photo (encrypted with another password, or damaged)", photo.Id);
            return (ArchiveCheckResult.Unreadable, null);
        }

        var intact = Matches(expected, found) && Matches(sealedSha256, found);
        return (intact ? ArchiveCheckResult.Intact : ArchiveCheckResult.Changed, found);
    }

    /// <summary>
    /// Whether a decrypted legacy file starts like what its name says it is. Legacy files are not authenticated: a
    /// wrong password (or damage) shows only in the padding of the last block, which random bytes pass about once in
    /// 256 files, and the file would then be held to its random content from that first check on. A file named as an
    /// image must therefore also start like a photo or video (any common format, so a photo in an unexpected format is
    /// never called damaged); other files are taken as they are.
    /// </summary>
    /// <param name="archiveKey">The legacy key, which keeps the original file name.</param>
    /// <param name="head">The first bytes of the decrypted file.</param>
    /// <returns>Whether the content is plausible.</returns>
    internal static bool LooksLikeItsName(string archiveKey, ReadOnlySpan<byte> head) =>
        ArchiveObjectKeys.GuessContentType(ArchiveObjectKeys.LegacyFileName(archiveKey)) == "application/octet-stream"
        || ImageSignatures.LooksLikePhotoOrVideo(head);

    private static bool Matches(string? expected, string found) => expected is null || string.Equals(expected, found, StringComparison.Ordinal);

    /// <summary>
    /// Records a read of <paramref name="photoId"/>'s original before it happens, or refuses it when the reads of the
    /// last 24 hours have reached the daily limit. Every attempt counts, retries and repeat reads of the same photo
    /// included: a retry reads the file again too, and a client of the Temporal namespace can raise a running
    /// activity's retry limit. Reservations are taken one at a time across all workers, so concurrent reads cannot
    /// overshoot the limit.
    /// </summary>
    private async Task ReserveReadAsync(Guid photoId, CancellationToken cancellationToken)
    {
        var library = await Library().CountAsync(cancellationToken);
        var limit = ArchiveChecks.DailyLimit(library, options.Value.MaxArchiveCheckReadsPerDay);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({ReadLedgerLock})", cancellationToken);
        var reads = await ReadsLastDayAsync(cancellationToken);
        if (reads >= limit)
        {
            logger.LogWarning("Archive check: read of photo {PhotoId} refused, {Reads} reads in the last 24 hours reached the daily limit of {Limit}", photoId, reads, limit);
            throw ActivityErrors.Permanent(
                ActivityErrors.LimitReached,
                string.Create(CultureInfo.InvariantCulture, $"The daily limit of {limit:N0} archive reads has been reached."));
        }

        db.ArchiveCheckReads.Add(new ArchiveCheckRead { Id = Guid.CreateVersion7(), PhotoId = photoId, ReadAt = time.GetUtcNow() });
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private Task<int> ReadsLastDayAsync(CancellationToken cancellationToken)
    {
        var since = time.GetUtcNow().AddDays(-1);
        return db.ArchiveCheckReads.CountAsync(r => r.ReadAt > since, cancellationToken);
    }

    // Hashes the plaintext as it streams past: nothing is buffered beyond one chunk, which is zeroed afterwards.
    // Also keeps the first bytes in head (the caller zeroes it).
    private static async Task<string> HashAsync(Stream plaintext, byte[] head, ActivityExecutionContext context, CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var chunk = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            long total = 0;
            long nextHeartbeat = HeartbeatEveryBytes;
            int read;
            while ((read = await plaintext.ReadAsync(chunk.AsMemory(0, BufferSize), cancellationToken)) > 0)
            {
                if (total < head.Length)
                {
                    var take = (int)Math.Min(read, head.Length - total);
                    chunk.AsSpan(0, take).CopyTo(head.AsSpan((int)total));
                }

                hash.AppendData(chunk, 0, read);
                total += read;
                if (total >= nextHeartbeat)
                {
                    context.Heartbeat(total);
                    nextHeartbeat += HeartbeatEveryBytes;
                }
            }

            return Convert.ToHexStringLower(hash.GetHashAndReset());
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunk, clearArray: true);
        }
    }

    // The library: photos people can see, whose originals are in the archive.
    private IQueryable<Photo> Library() => db.Photos.Where(p => p.Status == PhotoStatus.Ready && p.ArchiveKey != null && p.EncryptionFormat != null);
}
