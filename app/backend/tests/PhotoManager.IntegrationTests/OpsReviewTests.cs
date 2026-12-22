using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PhotoManager.Core.Operations;
using PhotoManager.Data;
using PhotoManager.Data.Entities;
using PhotoManager.Worker.Activities;
using PhotoManager.Worker.Operations;
using Temporalio.Testing;

namespace PhotoManager.IntegrationTests;

/// <summary>
/// The operations agent end to end on the worker, against the real database and Temporal, with its development
/// stand-ins for the models and Azure (docs/adr/0016-operations-agent.md). Every review made here is removed when its
/// test ends, ledger rows included, so repeated runs never use up the dev database's daily limits.
/// </summary>
[Collection(LocalStackCollection.Name)]
public sealed class OpsReviewTests(LocalStackFixture stack)
{
    private const string SkipReason = "Set PHOTOMANAGER_INTEGRATION=1 with docker compose running.";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_review_collects_the_snapshot_calls_a_tool_and_reports_grounded_findings()
    {
        Assert.SkipUnless(LocalStackFixture.Enabled, SkipReason);
        var id = Guid.CreateVersion7();
        try
        {
            await stack.Workflows.StartOpsReviewAsync(id, "integration-test");
            var review = await WaitForReviewAsync(id, r => r.Status != OpsReviewStatus.Running);

            Assert.Equal(OpsReviewStatus.Completed, review.Status);
            Assert.Equal(OpsVerdict.Healthy, review.Verdict);
            Assert.Equal(OpsSecondOpinionState.None, review.SecondOpinionState); // nothing worth a second opinion
            Assert.Null(review.FaultScenario);
            Assert.Equal(1, review.ToolRounds);
            Assert.True(review.InputTokens > 0);
            Assert.Contains("server-errors", review.Signals, StringComparison.Ordinal);

            var (evidence, findings, transcript, runs, calls) = await stack.WithDbAsync(async db => (
                await db.OpsEvidence.Where(e => e.ReviewId == id).OrderBy(e => e.Ordinal).ToListAsync(),
                await db.OpsFindings.Where(f => f.ReviewId == id).ToListAsync(),
                await db.OpsTranscripts.SingleAsync(t => t.ReviewId == id && t.Agent == OpsAgent.Gemini),
                await db.OpsReviewRuns.CountAsync(r => r.ReviewId == id),
                await db.OpsToolCalls.Where(c => c.ReviewId == id).ToListAsync()));
            Assert.Equal(Enumerable.Range(1, OpsSnapshotCollector.Sections.Count + 1), evidence.Select(e => e.Ordinal));
            Assert.Equal(OpsSnapshotCollector.Sections, evidence.Take(OpsSnapshotCollector.Sections.Count).Select(e => e.Source));
            var call = Assert.Single(calls);
            Assert.Equal(("list_failed_requests", OpsToolCallStatus.Done, OpsSnapshotCollector.Sections.Count + 1), (call.Name, call.Status, call.EvidenceOrdinal));
            var finding = Assert.Single(findings);
            Assert.Equal((OpsAgent.Gemini, OpsSeverity.Info), (finding.Agent, finding.Severity));
            Assert.Equal([1], finding.Evidence);
            Assert.Equal("[]", transcript.Messages); // the conversation is emptied once the review ends
            Assert.Equal(1, runs);
        }
        finally
        {
            await RemoveAsync(id);
        }
    }

    [Fact]
    public async Task During_a_drill_the_review_finds_the_canary_and_claude_agrees()
    {
        Assert.SkipUnless(LocalStackFixture.Enabled, SkipReason);
        var id = Guid.CreateVersion7();
        var drill = new OpsFaultDrill { Id = Guid.CreateVersion7(), Scenario = FaultScenario.CanaryErrors, StartedBy = "integration-test", StartedAt = DateTimeOffset.UtcNow, EndsAt = DateTimeOffset.UtcNow.AddMinutes(5) };
        await stack.WithDbAsync(async db =>
        {
            await db.OpsFaultDrills.Where(d => d.StoppedAt == null).ExecuteUpdateAsync(s => s.SetProperty(d => d.StoppedAt, DateTimeOffset.UtcNow));
            db.OpsFaultDrills.Add(drill);
            return await db.SaveChangesAsync();
        });
        try
        {
            await stack.Workflows.StartOpsReviewAsync(id, "integration-test");
            var review = await WaitForReviewAsync(id, r => r.Status != OpsReviewStatus.Running && r.SecondOpinionState is OpsSecondOpinionState.Completed or OpsSecondOpinionState.Failed);

            Assert.Equal(OpsVerdict.Degraded, review.Verdict);
            Assert.Equal((FaultScenario.CanaryErrors, drill.Id), (review.FaultScenario!.Value, review.FaultDrillId!.Value));
            Assert.True(review.FaultDetected);
            Assert.Equal(OpsSecondOpinionState.Completed, review.SecondOpinionState);
            Assert.Equal(OpsActivities.Automatic, review.SecondOpinionRequestedBy);
            Assert.True(review.SecondOpinionFaultDetected);
            var finding = await stack.WithDbAsync(db => db.OpsFindings.SingleAsync(f => f.ReviewId == id && f.Agent == OpsAgent.Gemini));
            Assert.Equal((OpsSeverity.Warning, OpsAgreement.Agree), (finding.Severity, finding.Agreement!.Value));
        }
        finally
        {
            await stack.WithDbAsync(db => db.OpsFaultDrills.Where(d => d.Id == drill.Id).ExecuteUpdateAsync(s => s.SetProperty(d => d.StoppedAt, DateTimeOffset.UtcNow)));
            await RemoveAsync(id);
        }
    }

    [Fact]
    public async Task The_daily_limit_is_counted_by_the_worker_before_anything_runs()
    {
        Assert.SkipUnless(LocalStackFixture.Enabled, SkipReason);
        var id = Guid.CreateVersion7();
        var filler = Guid.CreateVersion7();
        try
        {
            // One review on today's ledger, and a limit of exactly what the ledger holds: the next one is refused.
            await stack.WithDbAsync(async db =>
            {
                db.OpsReviews.Add(new OpsReview { Id = filler, RequestedBy = "integration-test", StartedAt = DateTimeOffset.UtcNow, Model = "m", Status = OpsReviewStatus.Completed });
                db.OpsReviewRuns.Add(new OpsReviewRun { Id = Guid.CreateVersion7(), ReviewId = filler, Agent = OpsAgent.Gemini, StartedAt = DateTimeOffset.UtcNow });
                return await db.SaveChangesAsync(Ct);
            });
            var startedToday = await stack.WithDbAsync(db => db.OpsReviewRuns.CountAsync(r => r.Agent == OpsAgent.Gemini && r.StartedAt > DateTimeOffset.UtcNow.AddDays(-1), Ct));
            await using var scope = stack.Services.CreateAsyncScope();
            var activities = Activities(scope.ServiceProvider, new OpsOptions { MaxReviewsPerDay = startedToday });

            var result = await new ActivityEnvironment().RunAsync(() => activities.BeginReviewAsync(new OpsBeginInput(id, "integration-test", "run-1")));

            Assert.False(result.Started);
            var review = await stack.WithDbAsync(db => db.OpsReviews.SingleAsync(r => r.Id == id, Ct));
            Assert.Equal(OpsReviewStatus.Failed, review.Status);
            Assert.Contains("daily limit", review.Summary, StringComparison.Ordinal);
            Assert.Equal(0, await stack.WithDbAsync(db => db.OpsReviewRuns.CountAsync(r => r.ReviewId == id, Ct)));
        }
        finally
        {
            await RemoveAsync(id);
            await RemoveAsync(filler);
        }
    }

    [Fact]
    public async Task A_failed_second_opinion_starts_over_with_a_new_generation()
    {
        Assert.SkipUnless(LocalStackFixture.Enabled, SkipReason);
        var id = Guid.CreateVersion7();
        try
        {
            await stack.WithDbAsync(async db =>
            {
                db.OpsReviews.Add(new OpsReview { Id = id, RequestedBy = "integration-test", StartedAt = DateTimeOffset.UtcNow, Model = "m", Status = OpsReviewStatus.Completed, Verdict = OpsVerdict.Degraded, SecondOpinionState = OpsSecondOpinionState.Failed });
                db.OpsTranscripts.Add(new OpsTranscript { ReviewId = id, Agent = OpsAgent.Claude, Messages = "[\"old\"]", Calls = 2, InputTokens = 900, UpdatedAt = DateTimeOffset.UtcNow });
                db.OpsToolCalls.Add(new OpsToolCall { Id = Guid.CreateVersion7(), ReviewId = id, Agent = OpsAgent.Claude, Generation = 1, Round = 0, Ordinal = 1, CallId = "old", Name = "search_logs", CreatedAt = DateTimeOffset.UtcNow });
                return await db.SaveChangesAsync();
            });
            await using var scope = stack.Services.CreateAsyncScope();
            var activities = Activities(scope.ServiceProvider, new OpsOptions { MaxSecondOpinionsPerDay = 1000 });

            var result = await new ActivityEnvironment().RunAsync(() => activities.BeginSecondOpinionAsync(new OpsBeginInput(id, "octocat", "run-2")));

            Assert.True(result.Started);
            var transcript = await stack.WithDbAsync(db => db.OpsTranscripts.SingleAsync(t => t.ReviewId == id && t.Agent == OpsAgent.Claude));
            Assert.Equal((2, 0, "[]", 0L, false), (transcript.Generation, transcript.Calls, transcript.Messages, transcript.InputTokens, transcript.Done));
            var review = await stack.WithDbAsync(db => db.OpsReviews.SingleAsync(r => r.Id == id));
            Assert.Equal((OpsSecondOpinionState.Running, "octocat"), (review.SecondOpinionState, review.SecondOpinionRequestedBy));

            // A retried start of the same run goes ahead without counting again; a completed second opinion is not given twice.
            var retried = await new ActivityEnvironment().RunAsync(() => Activities(scope.ServiceProvider, new OpsOptions { MaxSecondOpinionsPerDay = 1000 }).BeginSecondOpinionAsync(new OpsBeginInput(id, "octocat", "run-2")));
            Assert.True(retried.Started);
            Assert.Equal(1, await stack.WithDbAsync(db => db.OpsReviewRuns.CountAsync(r => r.ReviewId == id && r.Agent == OpsAgent.Claude, Ct)));
            await stack.WithDbAsync(db => db.OpsReviews.Where(r => r.Id == id).ExecuteUpdateAsync(s => s.SetProperty(r => r.SecondOpinionState, OpsSecondOpinionState.Completed), Ct));
            await using var fresh = stack.Services.CreateAsyncScope();
            var again = await new ActivityEnvironment().RunAsync(() => Activities(fresh.ServiceProvider, new OpsOptions()).BeginSecondOpinionAsync(new OpsBeginInput(id, "octocat", "run-3")));
            Assert.False(again.Started);
        }
        finally
        {
            await RemoveAsync(id);
        }
    }

    [Fact]
    public async Task Exhausting_the_token_budget_still_attaches_pending_tool_results_to_the_report_and_retries_cleanly()
    {
        Assert.SkipUnless(LocalStackFixture.Enabled, SkipReason);
        var id = Guid.CreateVersion7();
        try
        {
            await stack.WithDbAsync(async db =>
            {
                db.OpsReviews.Add(new OpsReview { Id = id, RequestedBy = "integration-test", StartedAt = DateTimeOffset.UtcNow, Model = "m", Status = OpsReviewStatus.Running });
                db.OpsTranscripts.Add(new OpsTranscript { ReviewId = id, Agent = OpsAgent.Gemini, Messages = "[]", Calls = 1, Done = false, InputTokens = 9_500, LastInputTokens = 1_000, UpdatedAt = DateTimeOffset.UtcNow });
                db.OpsEvidence.Add(new OpsEvidence { Id = Guid.CreateVersion7(), ReviewId = id, Ordinal = 11, Source = "search_logs", Title = "Logs", Status = OpsEvidenceStatus.Ok, Detail = "rows", CreatedAt = DateTimeOffset.UtcNow });
                db.OpsToolCalls.Add(new OpsToolCall { Id = Guid.CreateVersion7(), ReviewId = id, Agent = OpsAgent.Gemini, Generation = 1, Round = 0, Ordinal = 1, CallId = "call-1", Name = "search_logs", Arguments = "{}", Status = OpsToolCallStatus.Done, EvidenceOrdinal = 11, CreatedAt = DateTimeOffset.UtcNow });
                return await db.SaveChangesAsync(Ct);
            });

            var model = new CapturingModel();
            var options = new OpsOptions { MaxInputTokensPerReview = 10_000, MaxToolRounds = 8 };
            await using var scope = stack.Services.CreateAsyncScope();
            var activities = Activities(scope.ServiceProvider, options, new SingleModelProvider(model));

            // Round 1 exceeds budget: stops cleanly without calling the model, and a retry is idempotent.
            var first = await new ActivityEnvironment().RunAsync(() => activities.TakeTurnAsync(new OpsTurnInput(id, OpsAgent.Gemini, Round: 1)));
            Assert.True(first.Done);
            Assert.Empty(model.Requests);
            var retry = await new ActivityEnvironment().RunAsync(() => activities.TakeTurnAsync(new OpsTurnInput(id, OpsAgent.Gemini, Round: 1)));
            Assert.True(retry.Done);

            // WriteReportAsync must still send call-1's tool result from round 0 even though transcript.Done is true.
            await new ActivityEnvironment().RunAsync(() => activities.WriteReportAsync(new OpsReportInput(id, OpsAgent.Gemini)));
            var reportRequest = Assert.Single(model.Requests);
            var toolResult = Assert.Single(reportRequest.ToolResults);
            Assert.Equal(("call-1", "search_logs"), (toolResult.CallId, toolResult.Name));

            // FinishReviewAsync must never downgrade a review whose verdict is already saved.
            await new ActivityEnvironment().RunAsync(() => activities.FinishReviewAsync(new OpsFinishInput(id, Succeeded: false, Message: "spurious failure")));
            var review = await stack.WithDbAsync(db => db.OpsReviews.SingleAsync(r => r.Id == id, Ct));
            Assert.Equal(OpsReviewStatus.Completed, review.Status);
            Assert.Equal(OpsVerdict.Healthy, review.Verdict);
        }
        finally
        {
            await RemoveAsync(id);
        }
    }

    private static OpsActivities Activities(IServiceProvider services, OpsOptions options, IOpsModelProvider? modelProvider = null) => new(
        services.GetRequiredService<PhotoDbContext>(),
        services.GetRequiredService<OpsSnapshotCollector>(),
        services.GetRequiredService<OpsToolbox>(),
        modelProvider ?? services.GetRequiredService<IOpsModelProvider>(),
        Options.Create(options),
        TimeProvider.System,
        NullLogger<OpsActivities>.Instance);

    private sealed class SingleModelProvider(IOpsModel model) : IOpsModelProvider
    {
        public IOpsModel For(OpsAgent agent) => model;
    }

    private sealed class CapturingModel : IOpsModel
    {
        public OpsAgent Agent => OpsAgent.Gemini;

        public string ModelId => "capturing";

        public List<OpsModelRequest> Requests { get; } = [];

        public Task<OpsModelTurn> TurnAsync(OpsModelRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(new OpsModelTurn("[]", [], """{"overall":"healthy","summary":"ok","findings":[]}""", 100, 20));
        }
    }

    private Task<OpsReview> WaitForReviewAsync(Guid id, Func<OpsReview, bool> done) =>
        stack.WaitForAsync(db => db.OpsReviews.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id), r => r is not null && done(r), TimeSpan.FromMinutes(2))!;

    // Removes a review and everything recorded for it (the test database owner may delete; the app's roles may not).
    private Task<int> RemoveAsync(Guid id) => stack.WithDbAsync(async db =>
    {
        await db.OpsReviewEvents.Where(e => e.ReviewId == id).ExecuteDeleteAsync();
        await db.OpsFindings.Where(e => e.ReviewId == id).ExecuteDeleteAsync();
        await db.OpsEvidence.Where(e => e.ReviewId == id).ExecuteDeleteAsync();
        await db.OpsToolCalls.Where(e => e.ReviewId == id).ExecuteDeleteAsync();
        await db.OpsTranscripts.Where(e => e.ReviewId == id).ExecuteDeleteAsync();
        await db.OpsReviewRuns.Where(e => e.ReviewId == id).ExecuteDeleteAsync();
        return await db.OpsReviews.Where(e => e.Id == id).ExecuteDeleteAsync();
    });
}
