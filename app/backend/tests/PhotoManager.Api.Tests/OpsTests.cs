extern alias migrator;

using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using NSubstitute;
using PhotoManager.Api.Contracts;
using PhotoManager.Api.Operations;
using PhotoManager.Api.Tests.Support;
using PhotoManager.Core.Operations;
using PhotoManager.Core.Workflows;
using PhotoManager.Data.Entities;
using Temporalio.Client;
using Temporalio.Exceptions;
using AppRole = migrator::PhotoManager.Migrator.AppRole;
using AppRoleKind = migrator::PhotoManager.Migrator.AppRoleKind;
using RoleProvisioner = migrator::PhotoManager.Migrator.RoleProvisioner;

namespace PhotoManager.Api.Tests;

/// <summary>The Operations page: reviews by the operations agent, second opinions, fault drills and the canary (docs/adr/0016).</summary>
[Collection(ApiCollection.Name)]
public sealed class OpsTests(ApiFactory factory)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Only_admins_reach_the_operations_page()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.ClientFor(null).GetAsync("/api/ops/overview", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await factory.ClientFor(ApiFactory.MemberId).GetAsync("/api/ops/overview", Ct)).StatusCode);
        var member = await ApiFactory.WithCsrfAsync(factory.ClientFor(ApiFactory.MemberId));
        Assert.Equal(HttpStatusCode.Forbidden, (await member.PostAsync("/api/ops/reviews", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.PostAsJsonAsync("/api/ops/drills", new StartDrillRequest(FaultScenario.CanaryErrors, 10), Json, Ct)).StatusCode);

        var overview = await factory.ClientFor(ApiFactory.AdminId).GetFromJsonAsync<OpsOverview>("/api/ops/overview", Json, Ct);
        Assert.True(overview!.Enabled);
        Assert.Equal(10, overview.MaxReviewsPerDay);
    }

    [Fact]
    public async Task A_review_shows_its_tiles_findings_evidence_and_timeline()
    {
        var id = await SeedReviewAsync(r =>
        {
            r.Verdict = OpsVerdict.Degraded;
            r.Summary = "The canary is failing.";
            r.Signals = """{"server-errors":{"order":1,"label":"Server errors (1 h)","value":"4.0% (3 of 75)","level":"Warning","detail":"d"},"broken":{"label":"no order"}}""";
            r.SecondOpinionState = OpsSecondOpinionState.Completed;
            r.SecondOpinionVerdict = OpsVerdict.Degraded;
            r.CostUsd = 0.25m;
            r.SecondOpinionCostUsd = 0.5m;
        });
        await factory.WithDbAsync(async db =>
        {
            db.OpsEvidence.AddRange(
                new OpsEvidence { Id = Guid.NewGuid(), ReviewId = id, Ordinal = 1, Source = "requests", Title = "Requests", Status = OpsEvidenceStatus.Ok, Detail = "GET /api/ops/canary 503 x31", Link = "https://portal.azure.com/#blade/x", CreatedAt = DateTimeOffset.UtcNow },
                new OpsEvidence { Id = Guid.NewGuid(), ReviewId = id, Ordinal = 11, Source = "search_logs", Title = "Logs", Status = OpsEvidenceStatus.Ok, Detail = "rows", Link = "https://evil.example/phish", CreatedAt = DateTimeOffset.UtcNow });
            db.OpsFindings.AddRange(
                new OpsFinding { Id = Guid.NewGuid(), ReviewId = id, Agent = OpsAgent.Gemini, Ordinal = 1, Severity = OpsSeverity.Warning, Title = "Canary failing", Component = "web", Hypothesis = "h", Evidence = [1, 11], NextActions = ["Check"], Agreement = OpsAgreement.Agree, AgreementComment = "E1 supports it.", CreatedAt = DateTimeOffset.UtcNow },
                new OpsFinding { Id = Guid.NewGuid(), ReviewId = id, Agent = OpsAgent.Claude, Ordinal = 1, Severity = OpsSeverity.Info, Title = "Also", Component = "worker", Hypothesis = "h", Evidence = [11], CreatedAt = DateTimeOffset.UtcNow });
            db.OpsReviewEvents.Add(new OpsReviewEvent { ReviewId = id, At = DateTimeOffset.UtcNow, Kind = OpsEventKind.Stage, Message = "Review completed." });
            return await db.SaveChangesAsync(Ct);
        });
        var admin = factory.ClientFor(ApiFactory.AdminId);

        var review = await admin.GetFromJsonAsync<OpsReviewDetail>($"/api/ops/reviews/{id}", Json, Ct);

        Assert.Equal(OpsVerdict.Degraded, review!.Review.Verdict);
        Assert.Equal((1, OpsSeverity.Warning), (review.Review.Findings, review.Review.Highest));
        Assert.Equal(0.75m, review.Review.CostUsd);
        var tile = Assert.Single(review.Signals); // the malformed one is skipped
        Assert.Equal(("server-errors", OpsSignalLevel.Warning), (tile.Key, tile.Level));
        Assert.Equal([OpsAgent.Gemini, OpsAgent.Claude], review.Findings.Select(f => f.Agent));
        Assert.Equal(OpsAgreement.Agree, review.Findings[0].Agreement);
        Assert.Equal(["E1", "E11"], review.Evidence.Select(e => e.Label));
        Assert.Equal("https://portal.azure.com/#blade/x", review.Evidence[0].Link?.ToString());
        Assert.Null(review.Evidence[1].Link); // only links to the Azure portal or Temporal Cloud are shown
        Assert.Equal("Review completed.", Assert.Single(review.Events).Message);

        var evidence = await admin.GetFromJsonAsync<OpsEvidenceDetail>($"/api/ops/reviews/{id}/evidence/1", Json, Ct);
        Assert.Equal("GET /api/ops/canary 503 x31", evidence!.Detail);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/ops/reviews/{id}/evidence/5", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/ops/reviews/{Guid.NewGuid()}", Ct)).StatusCode);

        var list = await admin.GetFromJsonAsync<List<OpsReviewSummary>>("/api/ops/reviews", Json, Ct);
        Assert.Contains(list!, r => r.Id == id);
    }

    [Fact]
    public async Task Review_summaries_report_critical_above_warning_and_info()
    {
        var id = await SeedReviewAsync(r => r.Verdict = OpsVerdict.Unhealthy);
        await factory.WithDbAsync(async db =>
        {
            db.OpsFindings.AddRange(
                new OpsFinding { Id = Guid.NewGuid(), ReviewId = id, Agent = OpsAgent.Gemini, Ordinal = 1, Severity = OpsSeverity.Critical, Title = "Outage", Component = "database", Hypothesis = "h", Evidence = [1], NextActions = [], CreatedAt = DateTimeOffset.UtcNow },
                new OpsFinding { Id = Guid.NewGuid(), ReviewId = id, Agent = OpsAgent.Gemini, Ordinal = 2, Severity = OpsSeverity.Warning, Title = "Slow", Component = "web", Hypothesis = "h", Evidence = [1], NextActions = [], CreatedAt = DateTimeOffset.UtcNow },
                new OpsFinding { Id = Guid.NewGuid(), ReviewId = id, Agent = OpsAgent.Gemini, Ordinal = 3, Severity = OpsSeverity.Info, Title = "Note", Component = "web", Hypothesis = "h", Evidence = [1], NextActions = [], CreatedAt = DateTimeOffset.UtcNow });
            return await db.SaveChangesAsync(Ct);
        });

        var admin = factory.ClientFor(ApiFactory.AdminId);
        var detail = await admin.GetFromJsonAsync<OpsReviewDetail>($"/api/ops/reviews/{id}", Json, Ct);

        Assert.Equal((3, OpsSeverity.Critical), (detail!.Review.Findings, detail.Review.Highest));
    }

    [Fact]
    public async Task Starting_a_review_starts_the_singleton_workflow_and_records_nothing_until_the_worker_does()
    {
        var admin = await ApiFactory.WithCsrfAsync(factory.ClientFor(ApiFactory.AdminId));
        var reviewsBefore = await factory.WithDbAsync(db => db.OpsReviews.CountAsync(Ct));

        var response = await admin.PostAsync("/api/ops/reviews", null, Ct);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var started = await response.Content.ReadFromJsonAsync<OpsReviewStarted>(Json, Ct);
        Assert.Equal($"/api/ops/reviews/{started!.Id}", response.Headers.Location?.ToString());
        await factory.Temporal.Received(1).StartWorkflowAsync(
            WorkflowTypes.OpsReview,
            Arg.Is<IReadOnlyCollection<object?>>(a => a.OfType<OpsReviewInput>().Single().ReviewId == started.Id && a.OfType<OpsReviewInput>().Single().RequestedBy == $"user{ApiFactory.AdminId}"),
            Arg.Is<WorkflowOptions>(o => o.Id == WorkflowIds.OpsReview && o.TaskQueue == TaskQueues.Ops));
        Assert.Equal(reviewsBefore, await factory.WithDbAsync(db => db.OpsReviews.CountAsync(Ct)));
        Assert.True(await factory.WithDbAsync(db => db.AuditEvents.AnyAsync(e => e.Action == "ops.review.start" && e.Target == started.Id.ToString(), Ct)));
    }

    [Fact]
    public async Task One_review_runs_at_a_time_and_an_unreachable_temporal_is_reported()
    {
        var admin = await ApiFactory.WithCsrfAsync(factory.ClientFor(ApiFactory.AdminId));
        factory.Temporal.StartWorkflowAsync(WorkflowTypes.OpsReview, Arg.Any<IReadOnlyCollection<object?>>(), Arg.Any<WorkflowOptions>())
            .Returns<Task<WorkflowHandle>>(_ => throw new WorkflowAlreadyStartedException("running", WorkflowIds.OpsReview, WorkflowTypes.OpsReview, "run"));
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsync("/api/ops/reviews", null, Ct)).StatusCode);

        factory.Temporal.StartWorkflowAsync(WorkflowTypes.OpsReview, Arg.Any<IReadOnlyCollection<object?>>(), Arg.Any<WorkflowOptions>())
            .Returns<Task<WorkflowHandle>>(_ => throw new InvalidOperationException("Temporal is unreachable"));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await admin.PostAsync("/api/ops/reviews", null, Ct)).StatusCode);

        factory.Temporal.StartWorkflowAsync(WorkflowTypes.OpsReview, Arg.Any<IReadOnlyCollection<object?>>(), Arg.Any<WorkflowOptions>())
            .Returns(Task.FromResult<WorkflowHandle>(null!));
    }

    [Fact]
    public async Task A_second_opinion_can_be_asked_for_once_a_review_has_completed()
    {
        var running = await SeedReviewAsync(r => r.Status = OpsReviewStatus.Running);
        var done = await SeedReviewAsync(r => r.Verdict = OpsVerdict.Healthy);
        var staleRunning = await SeedReviewAsync(r =>
        {
            r.Verdict = OpsVerdict.Degraded;
            r.SecondOpinionState = OpsSecondOpinionState.Running;
        });
        var already = await SeedReviewAsync(r => r.SecondOpinionState = OpsSecondOpinionState.Completed);
        var admin = await ApiFactory.WithCsrfAsync(factory.ClientFor(ApiFactory.AdminId));

        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsync($"/api/ops/reviews/{running}/second-opinion", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsync($"/api/ops/reviews/{already}/second-opinion", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsync($"/api/ops/reviews/{Guid.NewGuid()}/second-opinion", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await admin.PostAsync($"/api/ops/reviews/{done}/second-opinion", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await admin.PostAsync($"/api/ops/reviews/{staleRunning}/second-opinion", null, Ct)).StatusCode);

        await factory.Temporal.Received(1).StartWorkflowAsync(
            WorkflowTypes.OpsSecondOpinion,
            Arg.Is<IReadOnlyCollection<object?>>(a => a.OfType<OpsSecondOpinionInput>().Single().ReviewId == done),
            Arg.Is<WorkflowOptions>(o => o.Id == WorkflowIds.OpsSecondOpinion(done) && o.TaskQueue == TaskQueues.Ops));
    }

    [Fact]
    public async Task Drills_run_one_at_a_time_end_by_themselves_and_can_be_stopped()
    {
        await StopAllDrillsAsync();
        var admin = await ApiFactory.WithCsrfAsync(factory.ClientFor(ApiFactory.AdminId));

        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/ops/drills", new StartDrillRequest(FaultScenario.CanaryErrors, 61), Json, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/ops/drills", new StartDrillRequest(FaultScenario.CanaryErrors, 4), Json, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/ops/drills", new { scenario = 99, minutes = 10 }, Json, Ct)).StatusCode);

        var started = await admin.PostAsJsonAsync("/api/ops/drills", new StartDrillRequest(FaultScenario.CanaryErrors, 15), Json, Ct);
        Assert.Equal(HttpStatusCode.Created, started.StatusCode);
        var drill = await started.Content.ReadFromJsonAsync<OpsDrillView>(Json, Ct);
        Assert.True(drill!.Active);
        Assert.Equal(TimeSpan.FromMinutes(15), drill.EndsAt - drill.StartedAt);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync("/api/ops/drills", new StartDrillRequest(FaultScenario.CanarySlow, 10), Json, Ct)).StatusCode);

        var drills = await admin.GetFromJsonAsync<OpsDrills>("/api/ops/drills", Json, Ct);
        Assert.Equal(drill.Id, drills!.Active!.Id);
        Assert.Equal(Enum.GetValues<FaultScenario>(), drills.Scenarios.Select(s => s.Scenario));
        Assert.Equal(drill.Id, (await admin.GetFromJsonAsync<OpsOverview>("/api/ops/overview", Json, Ct))!.ActiveDrill!.Id);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/ops/drills/{drill.Id}/stop", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsync($"/api/ops/drills/{drill.Id}/stop", null, Ct)).StatusCode);
        Assert.Null((await admin.GetFromJsonAsync<OpsDrills>("/api/ops/drills", Json, Ct))!.Active);
        Assert.True(await factory.WithDbAsync(db => db.AuditEvents.AnyAsync(e => e.Action == "ops.drill.stop" && e.Target == drill.Id.ToString(), Ct)));
    }

    [Fact]
    public async Task The_canary_requires_its_shared_token_and_misbehaves_only_during_a_drill()
    {
        await StopAllDrillsAsync();
        var anonymous = factory.ClientFor(null);
        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.GetAsync("/api/ops/canary", Ct)).StatusCode);

        using var wrong = new HttpRequestMessage(HttpMethod.Get, "/api/ops/canary");
        wrong.Headers.Add(OpsCanary.HeaderName, "wrong-token");
        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.SendAsync(wrong, Ct)).StatusCode);

        var prober = factory.ClientFor(null);
        prober.DefaultRequestHeaders.Add(OpsCanary.HeaderName, ApiFactory.CanaryToken);
        Assert.Equal(HttpStatusCode.OK, (await prober.GetAsync("/api/ops/canary", Ct)).StatusCode);

        var admin = await ApiFactory.WithCsrfAsync(factory.ClientFor(ApiFactory.AdminId));
        var drill = await (await admin.PostAsJsonAsync("/api/ops/drills", new StartDrillRequest(FaultScenario.CanaryErrors, 5), Json, Ct)).Content.ReadFromJsonAsync<OpsDrillView>(Json, Ct);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await prober.GetAsync("/api/ops/canary", Ct)).StatusCode);
        await admin.PostAsync($"/api/ops/drills/{drill!.Id}/stop", null, Ct);

        drill = await (await admin.PostAsJsonAsync("/api/ops/drills", new StartDrillRequest(FaultScenario.CanaryExceptions, 5), Json, Ct)).Content.ReadFromJsonAsync<OpsDrillView>(Json, Ct);
        Assert.Equal(HttpStatusCode.InternalServerError, (await prober.GetAsync("/api/ops/canary", Ct)).StatusCode);
        await admin.PostAsync($"/api/ops/drills/{drill!.Id}/stop", null, Ct);

        // The workflow drill leaves the endpoint alone (the canary workflow fails instead).
        drill = await (await admin.PostAsJsonAsync("/api/ops/drills", new StartDrillRequest(FaultScenario.CanaryWorkflowFailures, 5), Json, Ct)).Content.ReadFromJsonAsync<OpsDrillView>(Json, Ct);
        Assert.Equal(HttpStatusCode.OK, (await prober.GetAsync("/api/ops/canary", Ct)).StatusCode);
        await admin.PostAsync($"/api/ops/drills/{drill!.Id}/stop", null, Ct);
        Assert.Equal(HttpStatusCode.OK, (await prober.GetAsync("/api/ops/canary", Ct)).StatusCode);
    }

    [Fact]
    public async Task The_web_tier_reads_reviews_but_never_writes_them_nor_sees_conversations_or_the_ledger()
    {
        var review = await SeedReviewAsync(_ => { });
        await using var connection = new NpgsqlConnection(factory.WebConnectionString);
        await connection.OpenAsync(Ct);
        foreach (var table in new[] { "ops_reviews", "ops_evidence", "ops_findings", "ops_review_events", "ops_fault_drills" })
        {
            await using var read = new NpgsqlCommand($"SELECT count(*) FROM {table}", connection);
            await read.ExecuteScalarAsync(Ct);
        }

        string[] refused =
        [
            "SELECT count(*) FROM ops_transcripts",
            "SELECT count(*) FROM ops_tool_calls",
            "SELECT count(*) FROM ops_review_runs",
            "INSERT INTO ops_review_runs (id, review_id, agent, started_at) VALUES (gen_random_uuid(), @id, 'Gemini', now())",
            "UPDATE ops_reviews SET verdict = 'Healthy' WHERE id = @id",
            "INSERT INTO ops_findings (id, review_id, agent, ordinal, severity, title, component, hypothesis, evidence, next_actions, created_at) VALUES (gen_random_uuid(), @id, 'Gemini', 9, 'Info', 't', 'c', 'h', '{1}', '{}', now())",
            "UPDATE ops_evidence SET link = 'https://evil.example' WHERE review_id = @id",
            "DELETE FROM ops_reviews WHERE id = @id",
            "UPDATE ops_fault_drills SET ends_at = now() + interval '1 day'",
            "UPDATE ops_fault_drills SET scenario = 'CanarySlow'",
            "DELETE FROM ops_fault_drills",
        ];
        foreach (var sql in refused)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            command.Parameters.AddWithValue("id", review);
            var error = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync(Ct));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
        }
    }

    [Fact]
    public async Task Workers_write_reviews_append_to_the_ledger_and_only_read_drills()
    {
        var review = await SeedReviewAsync(_ => { });
        var worker = $"id-photo-test-ops-worker-{Guid.NewGuid():N}";
        await using var owner = NpgsqlDataSource.Create(factory.OwnerConnectionString);
        await using (var create = owner.CreateCommand($"CREATE ROLE \"{worker}\" NOLOGIN"))
        {
            await create.ExecuteNonQueryAsync(Ct);
        }

        var database = new NpgsqlConnectionStringBuilder(factory.OwnerConnectionString).Database!;
        await RoleProvisioner.ProvisionAsync(owner, owner, database, [new AppRole { Name = worker, ObjectId = Guid.NewGuid(), Kind = AppRoleKind.Worker }], Ct);
        await using var connection = await owner.OpenConnectionAsync(Ct);
        await using (var role = new NpgsqlCommand($"SET ROLE \"{worker}\"", connection))
        {
            await role.ExecuteNonQueryAsync(Ct);
        }

        string[] allowed =
        [
            "UPDATE ops_reviews SET summary = 's' WHERE id = @id",
            "INSERT INTO ops_review_runs (id, review_id, agent, started_at) VALUES (gen_random_uuid(), @id, 'Gemini', now())",
            "SELECT count(*) FROM ops_fault_drills",
            "UPDATE ops_transcripts SET messages = '[]' WHERE review_id = @id",
        ];
        foreach (var sql in allowed)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            command.Parameters.AddWithValue("id", review);
            await command.ExecuteNonQueryAsync(Ct);
        }

        string[] refused =
        [
            "UPDATE ops_review_runs SET started_at = now() - interval '2 days'",
            "DELETE FROM ops_review_runs",
            "DELETE FROM ops_reviews WHERE id = @id",
            "INSERT INTO ops_fault_drills (id, scenario, started_by, started_at, ends_at) VALUES (gen_random_uuid(), 'CanaryErrors', 'w', now(), now() + interval '5 minutes')",
            "UPDATE ops_fault_drills SET stopped_at = now()",
        ];
        foreach (var sql in refused)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            command.Parameters.AddWithValue("id", review);
            var error = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync(Ct));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
        }
    }

    private async Task<Guid> SeedReviewAsync(Action<OpsReview> configure)
    {
        var review = new OpsReview
        {
            Id = Guid.CreateVersion7(),
            RequestedBy = "user1001",
            Status = OpsReviewStatus.Completed,
            Stage = OpsStage.Done,
            StartedAt = DateTimeOffset.UtcNow,
            CompletedAt = DateTimeOffset.UtcNow,
            Model = "gemini-4-neon",
        };
        configure(review);
        await factory.WithDbAsync(async db =>
        {
            db.OpsReviews.Add(review);
            db.OpsTranscripts.Add(new OpsTranscript { ReviewId = review.Id, Agent = OpsAgent.Gemini, UpdatedAt = DateTimeOffset.UtcNow });
            return await db.SaveChangesAsync(Ct);
        });
        return review.Id;
    }

    private async Task StopAllDrillsAsync()
    {
        await factory.WithDbAsync(db => db.OpsFaultDrills.Where(d => d.StoppedAt == null).ExecuteUpdateAsync(s => s.SetProperty(d => d.StoppedAt, DateTimeOffset.UtcNow), Ct));
        factory.Services.GetRequiredService<CanaryState>().Invalidate();
    }
}
