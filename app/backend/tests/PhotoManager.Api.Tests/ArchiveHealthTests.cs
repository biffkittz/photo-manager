extern alias migrator;

using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NSubstitute;
using PhotoManager.Api.Contracts;
using PhotoManager.Api.Tests.Support;
using PhotoManager.Core.Domain;
using PhotoManager.Core.Workflows;
using PhotoManager.Data.Entities;
using Temporalio.Api.Enums.V1;
using Temporalio.Api.History.V1;
using Temporalio.Client;
using Temporalio.Client.Interceptors;
using Temporalio.Exceptions;
using AppRole = migrator::PhotoManager.Migrator.AppRole;
using AppRoleKind = migrator::PhotoManager.Migrator.AppRoleKind;
using RoleProvisioner = migrator::PhotoManager.Migrator.RoleProvisioner;

namespace PhotoManager.Api.Tests;

/// <summary>The archive health report on the Actions page, and starting a check from there.</summary>
[Collection(ApiCollection.Name)]
public sealed class ArchiveHealthTests(ApiFactory factory)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Admins_see_which_library_originals_failed_their_latest_check()
    {
        var now = DateTimeOffset.UtcNow;
        var ids = await Seed.PhotosAsync(
            factory,
            new PhotoSeed(FileName: "fine.jpg"),
            new PhotoSeed(FileName: "gone.jpg"),
            new PhotoSeed(FileName: "altered.jpg"),
            new PhotoSeed(FileName: "never-checked.jpg"),
            new PhotoSeed(FileName: "hidden-copy.jpg", Status: PhotoStatus.Duplicate),
            new PhotoSeed(FileName: "replaced-unchecked.jpg"),
            new PhotoSeed(FileName: "swapped.jpg", V2: true));
        var (fine, gone, altered, hiddenCopy, replaced, swapped) = (ids[0], ids[1], ids[2], ids[4], ids[5], ids[6]);
        await AddChecksAsync(
            new ArchiveCheck { PhotoId = fine, Result = ArchiveCheckResult.Intact, CheckedAt = now.AddHours(-3), IntactAt = now.AddHours(-3) },
            new ArchiveCheck { PhotoId = gone, Result = ArchiveCheckResult.Missing, CheckedAt = now.AddHours(-2) },
            new ArchiveCheck { PhotoId = altered, Result = ArchiveCheckResult.Changed, CheckedAt = now.AddHours(-1), IntactAt = now.AddDays(-40), FoundSha256 = new string('a', 64) },
            new ArchiveCheck { PhotoId = swapped, Result = ArchiveCheckResult.Changed, CheckedAt = now.AddHours(-1.5) },
            new ArchiveCheck { PhotoId = hiddenCopy, Result = ArchiveCheckResult.Unreadable, CheckedAt = now },

            // Handed over by a re-index that found the file replaced: no check has read it yet.
            new ArchiveCheck { PhotoId = replaced, Sha256 = new string('b', 64) });

        var health = await GetAsync(factory.ClientFor(ApiFactory.AdminId));

        var (library, checkedPhotos, problems) = await factory.WithDbAsync(async db =>
        {
            var ready = db.Photos.Where(p => p.Status == PhotoStatus.Ready && p.ArchiveKey != null).Select(p => p.Id);
            var checks = db.ArchiveChecks.Where(c => c.CheckedAt != null && ready.Contains(c.PhotoId));
            return (await ready.CountAsync(Ct), await checks.CountAsync(Ct), await checks.CountAsync(c => c.Result != ArchiveCheckResult.Intact, Ct));
        });
        Assert.Equal((library, checkedPhotos, problems), (health.Photos, health.CheckedPhotos, health.Problems));
        Assert.Equal(90, health.CycleDays);
        Assert.Null(health.AllCheckedSince); // a library photo has never been checked

        // Newest first; hidden duplicates are not the library's concern, and an expectation is not a check.
        var listed = health.ProblemPhotos.Where(p => ids.Contains(p.Id)).ToList();
        Assert.Equal([altered, swapped, gone], listed.Select(p => p.Id));
        Assert.Equal(("altered.jpg", ArchiveCheckResult.Changed), (listed[0].FileName, listed[0].Result));
        Assert.Equal(now.AddDays(-40), listed[0].IntactAt!.Value, TimeSpan.FromMilliseconds(1));
        Assert.Null(listed[2].IntactAt);
        Assert.DoesNotContain(health.ProblemPhotos, p => p.Id == fine || p.Id == hiddenCopy || p.Id == replaced);

        // Only a changed legacy file can be kept: a changed v2 file is another photo's, and a missing one is gone.
        Assert.Equal([true, false, false], listed.Select(p => p.CanKeep));
    }

    [Fact]
    public async Task Says_since_when_every_original_has_been_read_back()
    {
        await Seed.PhotosAsync(factory, new PhotoSeed(), new PhotoSeed());

        // Every library photo checked, the longest ago 50 days back.
        var oldest = DateTimeOffset.UtcNow.AddDays(-50);
        await factory.WithDbAsync(async db =>
        {
            var due = await db.Photos
                .Where(p => p.Status == PhotoStatus.Ready && p.ArchiveKey != null && !db.ArchiveChecks.Any(c => c.PhotoId == p.Id))
                .Select(p => p.Id)
                .ToListAsync(Ct);
            db.ArchiveChecks.AddRange(due.Select((id, i) => new ArchiveCheck { PhotoId = id, Result = ArchiveCheckResult.Intact, CheckedAt = i == 0 ? oldest : oldest.AddDays(1), IntactAt = oldest }));

            // Other tests' rows checked earlier, or not checked yet (an expectation handed over by a re-index).
            await db.ArchiveChecks.Where(c => c.CheckedAt == null || c.CheckedAt < oldest).ExecuteUpdateAsync(
                s => s.SetProperty(c => c.CheckedAt, oldest.AddDays(1)).SetProperty(c => c.Result, c => c.Result ?? ArchiveCheckResult.Intact),
                Ct);
            return await db.SaveChangesAsync(Ct);
        });

        var health = await GetAsync(factory.ClientFor(ApiFactory.AdminId));

        Assert.Equal(health.Photos, health.CheckedPhotos);
        Assert.Equal(oldest, health.AllCheckedSince!.Value, TimeSpan.FromMilliseconds(1));
    }

    [Fact]
    public async Task Only_admins_see_archive_health()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.ClientFor(null).GetAsync("/api/jobs/archive-health", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await factory.ClientFor(ApiFactory.MemberId).GetAsync("/api/jobs/archive-health", Ct)).StatusCode);
    }

    [Fact]
    public async Task An_admin_can_start_a_check_of_the_archive()
    {
        var admin = await ApiFactory.WithCsrfAsync(factory.ClientFor(ApiFactory.AdminId));
        var started = await admin.PostAsJsonAsync("/api/jobs", new StartJobRequest(JobKind.CheckArchive), Json, Ct);

        Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
        var job = await started.Content.ReadFromJsonAsync<JobResponse>(Json, Ct);
        await factory.Temporal.Received().StartWorkflowAsync(
            WorkflowTypes.CheckArchive,
            Arg.Is<IReadOnlyCollection<object?>>(a => a.OfType<CheckArchiveInput>().Single().JobId == job!.Id),
            Arg.Is<WorkflowOptions>(o => o.Id == WorkflowIds.CheckArchive && o.TaskQueue == TaskQueues.Batch));

        var member = await ApiFactory.WithCsrfAsync(factory.ClientFor(ApiFactory.MemberId));
        Assert.Equal(HttpStatusCode.Forbidden, (await member.PostAsJsonAsync("/api/jobs", new StartJobRequest(JobKind.CheckArchive), Json, Ct)).StatusCode);
    }

    [Fact]
    public async Task The_web_tier_can_read_check_results_but_never_write_them_nor_touch_the_read_ledger()
    {
        // A compromised web tier must not be able to fake or clear results, nor the ledger of reads the workers count
        // their daily limit from (which it has no reason to read either).
        var photo = await Seed.PhotoAsync(factory, new PhotoSeed());
        await AddChecksAsync(new ArchiveCheck { PhotoId = photo, Result = ArchiveCheckResult.Missing, CheckedAt = DateTimeOffset.UtcNow });
        await using var connection = new NpgsqlConnection(factory.WebConnectionString);
        await connection.OpenAsync(Ct);

        await using (var read = new NpgsqlCommand("SELECT count(*) FROM archive_checks WHERE photo_id = @id", connection))
        {
            read.Parameters.AddWithValue("id", photo);
            Assert.Equal(1L, await read.ExecuteScalarAsync(Ct));
        }

        string[] tampering =
        [
            "UPDATE archive_checks SET result = 'Intact', checked_at = now() - interval '2 days' WHERE photo_id = @id",
            "DELETE FROM archive_checks WHERE photo_id = @id",
            "INSERT INTO archive_checks (photo_id, result, checked_at) VALUES (gen_random_uuid(), 'Intact', now())",
            "SELECT count(*) FROM archive_check_reads",
            "DELETE FROM archive_check_reads",
            "UPDATE archive_check_reads SET read_at = now() - interval '2 days'",
            "INSERT INTO archive_check_reads (id, photo_id, read_at) VALUES (gen_random_uuid(), @id, now())",
        ];
        foreach (var sql in tampering)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            command.Parameters.AddWithValue("id", photo);
            var error = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync(Ct));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
        }
    }

    [Fact]
    public async Task Workers_may_only_append_to_the_ledgers_the_daily_limits_are_counted_from()
    {
        // The ledgers bound how fast the archive is read back and how many originals are decrypted for downloads:
        // workers add to them and count the last day's, and can neither change nor remove a row once recorded.
        var worker = $"id-photo-test-worker-{Guid.NewGuid():N}";
        await using var owner = NpgsqlDataSource.Create(factory.OwnerConnectionString);
        await using (var create = owner.CreateCommand($"CREATE ROLE \"{worker}\" NOLOGIN"))
        {
            await create.ExecuteNonQueryAsync(Ct);
        }

        var database = new NpgsqlConnectionStringBuilder(factory.OwnerConnectionString).Database!;
        await RoleProvisioner.ProvisionAsync(owner, owner, database, [new AppRole { Name = worker, ObjectId = Guid.NewGuid(), Kind = AppRoleKind.Worker }], Ct);

        foreach (var ledger in new[] { "archive_check_reads", "download_reservations" })
        {
            var granted = new List<string>();
            foreach (var privilege in new[] { "SELECT", "INSERT", "UPDATE", "DELETE", "TRUNCATE" })
            {
                await using var check = owner.CreateCommand("SELECT has_table_privilege(@role, @ledger, @privilege)");
                check.Parameters.AddWithValue("role", worker);
                check.Parameters.AddWithValue("ledger", ledger);
                check.Parameters.AddWithValue("privilege", privilege);
                if (await check.ExecuteScalarAsync(Ct) is true)
                {
                    granted.Add(privilege);
                }
            }

            Assert.True(granted.SequenceEqual(["SELECT", "INSERT"]), $"{ledger}: {string.Join(", ", granted)}");
        }
    }

    [Fact]
    public async Task An_admin_keeps_a_replaced_legacy_original_through_a_worker()
    {
        var photo = await Seed.PhotoAsync(factory, new PhotoSeed(FileName: "re-uploaded.jpg"));
        await AddChecksAsync(new ArchiveCheck { PhotoId = photo, Result = ArchiveCheckResult.Changed, CheckedAt = DateTimeOffset.UtcNow, Sha256 = new string('a', 64), FoundSha256 = new string('b', 64) });
        var completed = CompletedHandle(WorkflowIds.KeepArchiveFile(photo));
        factory.Temporal.StartWorkflowAsync(WorkflowTypes.KeepArchiveFile, Arg.Is<IReadOnlyCollection<object?>>(a => a.OfType<KeepArchiveFileInput>().Any(i => i.PhotoId == photo)), Arg.Any<WorkflowOptions>())
            .Returns(completed);
        var admin = await ApiFactory.WithCsrfAsync(factory.ClientFor(ApiFactory.AdminId));

        var response = await admin.PostAsync($"/api/jobs/archive-health/{photo}/keep", null, Ct);

        // The web tier cannot write check results: the worker records the decision, and the request waits for it.
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        await factory.Temporal.Received().StartWorkflowAsync(
            WorkflowTypes.KeepArchiveFile,
            Arg.Is<IReadOnlyCollection<object?>>(a => a.OfType<KeepArchiveFileInput>().Single().PhotoId == photo),
            Arg.Is<WorkflowOptions>(o => o.Id == WorkflowIds.KeepArchiveFile(photo) && o.TaskQueue == TaskQueues.Batch));
        Assert.True(await factory.WithDbAsync(db => db.AuditEvents.AnyAsync(e => e.Action == "archive.keep" && e.Target == photo.ToString(), Ct)));

        var member = await ApiFactory.WithCsrfAsync(factory.ClientFor(ApiFactory.MemberId));
        Assert.Equal(HttpStatusCode.Forbidden, (await member.PostAsync($"/api/jobs/archive-health/{photo}/keep", null, Ct)).StatusCode);
    }

    [Fact]
    public async Task Only_a_legacy_original_found_changed_can_be_kept()
    {
        var ids = await Seed.PhotosAsync(factory, new PhotoSeed(), new PhotoSeed(), new PhotoSeed(V2: true), new PhotoSeed(), new PhotoSeed(Status: PhotoStatus.Duplicate));
        var (missing, unread, swapped, hidden) = (ids[0], ids[1], ids[2], ids[4]); // ids[3] was never checked
        var now = DateTimeOffset.UtcNow;
        await AddChecksAsync(
            new ArchiveCheck { PhotoId = missing, Result = ArchiveCheckResult.Missing, CheckedAt = now },
            new ArchiveCheck { PhotoId = unread, Result = ArchiveCheckResult.Changed, CheckedAt = now }, // a swapped v2 file is never hashed
            new ArchiveCheck { PhotoId = swapped, Result = ArchiveCheckResult.Changed, CheckedAt = now, FoundSha256 = new string('c', 64) },
            new ArchiveCheck { PhotoId = hidden, Result = ArchiveCheckResult.Changed, CheckedAt = now, FoundSha256 = new string('d', 64) });
        var admin = await ApiFactory.WithCsrfAsync(factory.ClientFor(ApiFactory.AdminId));

        foreach (var id in ids.Append(Guid.NewGuid()))
        {
            var response = await admin.PostAsync($"/api/jobs/archive-health/{id}/keep", null, Ct);
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        }

        await factory.Temporal.DidNotReceive().StartWorkflowAsync(
            WorkflowTypes.KeepArchiveFile,
            Arg.Is<IReadOnlyCollection<object?>>(a => a.OfType<KeepArchiveFileInput>().Any(i => ids.Contains(i.PhotoId))),
            Arg.Any<WorkflowOptions>());
    }

    [Fact]
    public async Task Keeping_says_when_the_worker_refuses_or_cannot_be_reached()
    {
        var ids = await Seed.PhotosAsync(factory, new PhotoSeed(), new PhotoSeed());
        var (refused, unreachable) = (ids[0], ids[1]);
        await AddChecksAsync(ids.Select(id => new ArchiveCheck { PhotoId = id, Result = ArchiveCheckResult.Changed, CheckedAt = DateTimeOffset.UtcNow, FoundSha256 = new string('e', 64) }).ToArray());
        factory.Temporal.StartWorkflowAsync(WorkflowTypes.KeepArchiveFile, Arg.Is<IReadOnlyCollection<object?>>(a => a.OfType<KeepArchiveFileInput>().Any(i => i.PhotoId == refused)), Arg.Any<WorkflowOptions>())
            .Returns(Task.FromException<WorkflowHandle>(new WorkflowFailedException(new InvalidOperationException("refused"))));
        factory.Temporal.StartWorkflowAsync(WorkflowTypes.KeepArchiveFile, Arg.Is<IReadOnlyCollection<object?>>(a => a.OfType<KeepArchiveFileInput>().Any(i => i.PhotoId == unreachable)), Arg.Any<WorkflowOptions>())
            .Returns(Task.FromException<WorkflowHandle>(new TimeoutException()));
        var admin = await ApiFactory.WithCsrfAsync(factory.ClientFor(ApiFactory.AdminId));

        // Checked again since the page was loaded (the worker checks for itself), or the worker is down.
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsync($"/api/jobs/archive-health/{refused}/keep", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await admin.PostAsync($"/api/jobs/archive-health/{unreachable}/keep", null, Ct)).StatusCode);
        Assert.False(await factory.WithDbAsync(db => db.AuditEvents.AnyAsync(e => e.Action == "archive.keep" && (e.Target == refused.ToString() || e.Target == unreachable.ToString()), Ct)));
    }

    // A handle whose workflow has completed, as Temporal reports it once the worker has run it.
    private static WorkflowHandle CompletedHandle(string workflowId)
    {
        var client = Substitute.For<ITemporalClient>();
        client.OutboundInterceptor.Returns(new CompletedWorkflows());
        client.Options.Returns(new TemporalClientOptions());
        return new WorkflowHandle(client, workflowId);
    }

    private sealed class CompletedWorkflows() : ClientOutboundInterceptor(null!)
    {
        public override Task<WorkflowHistoryEventPage> FetchWorkflowHistoryEventPageAsync(FetchWorkflowHistoryEventPageInput input) =>
            Task.FromResult(new WorkflowHistoryEventPage(
                [new HistoryEvent { EventType = EventType.WorkflowExecutionCompleted, WorkflowExecutionCompletedEventAttributes = new() }],
                null));
    }

    private Task<int> AddChecksAsync(params ArchiveCheck[] checks) =>
        factory.WithDbAsync(db =>
        {
            db.ArchiveChecks.AddRange(checks);
            return db.SaveChangesAsync(Ct);
        });

    private static async Task<ArchiveHealth> GetAsync(HttpClient client)
    {
        var response = await client.GetAsync("/api/jobs/archive-health", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ArchiveHealth>(Json, Ct))!;
    }
}
