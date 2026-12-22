using PhotoManager.Core.Operations;
using PhotoManager.Core.Workflows;
using PhotoManager.Worker.Activities;
using PhotoManager.Worker.Operations;
using PhotoManager.Worker.Workflows;
using Temporalio.Client;
using Temporalio.Exceptions;
using Temporalio.Testing;
using Temporalio.Worker;

namespace PhotoManager.Worker.Tests.Workflows;

/// <summary>The operations agent's workflows on Temporal's time-skipping test server (docs/adr/0016-operations-agent.md).</summary>
public sealed class OpsWorkflowTests : IAsyncLifetime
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
    public async Task A_review_collects_the_snapshot_runs_the_tools_gemini_asks_for_then_reports()
    {
        var fakes = new FakeOpsActivities { Highest = { [OpsAgent.Gemini] = OpsSeverity.Info } };
        Guid[] firstTools = [Guid.NewGuid(), Guid.NewGuid()];
        Guid[] secondTools = [Guid.NewGuid()];
        fakes.Turns[OpsAgent.Gemini].Enqueue(firstTools);
        fakes.Turns[OpsAgent.Gemini].Enqueue(secondTools);

        await RunReviewAsync(fakes);

        var calls = fakes.Calls.ToList();
        Assert.Equal(OpsSnapshotCollector.Sections.Select(s => $"snapshot:{s}").Order(), calls.Where(c => c.StartsWith("snapshot:", StringComparison.Ordinal)).Order());
        Assert.Equal(["turn:Gemini:0", "turn:Gemini:1", "turn:Gemini:2"], calls.Where(c => c.StartsWith("turn:", StringComparison.Ordinal)));
        Assert.Equal(3, calls.Count(c => c.StartsWith("tool:", StringComparison.Ordinal)));
        Assert.True(calls.IndexOf("turn:Gemini:1") > calls.IndexOf($"tool:{firstTools[1]}"), "tools run before the next model call");
        Assert.All(calls.Where(c => c.StartsWith("snapshot:", StringComparison.Ordinal)), c => Assert.True(calls.IndexOf(c) < calls.IndexOf("turn:Gemini:0"), "the snapshot is complete before the model is called"));
        Assert.Equal(["stage:CollectingTelemetry", "stage:Analyzing", "stage:Reporting"], calls.Where(c => c.StartsWith("stage:", StringComparison.Ordinal)));
        var finish = Assert.Single(fakes.FinishedReviews);
        Assert.True(finish.Succeeded);
        Assert.DoesNotContain("begin-second-opinion", calls); // only informational findings
    }

    [Fact]
    public async Task A_warning_asks_claude_for_a_second_opinion()
    {
        var fakes = new FakeOpsActivities { Highest = { [OpsAgent.Gemini] = OpsSeverity.Warning } };
        fakes.Turns[OpsAgent.Claude].Enqueue([Guid.NewGuid()]);

        await RunReviewAsync(fakes);

        var calls = fakes.Calls.ToList();
        Assert.True(calls.IndexOf("finish-review") < calls.IndexOf("begin-second-opinion"), "Gemini's report is shown before Claude starts");
        Assert.Equal(OpsActivities.Automatic, Assert.Single(fakes.SecondOpinionStarts).RequestedBy);
        Assert.Equal(["turn:Claude:0", "turn:Claude:1"], calls.Where(c => c.StartsWith("turn:Claude", StringComparison.Ordinal)));
        Assert.Contains("report:Claude", calls);
        Assert.True(Assert.Single(fakes.FinishedSecondOpinions).Succeeded);
    }

    [Fact]
    public async Task A_failed_second_opinion_is_recorded_and_does_not_fail_the_review()
    {
        var fakes = new FakeOpsActivities
        {
            Highest = { [OpsAgent.Gemini] = OpsSeverity.Critical },
            ReportFailure = { [OpsAgent.Claude] = new ApplicationFailureException("Claude refused the request (401 Unauthorized).", ActivityErrors.ModelRejected, nonRetryable: true) },
        };

        await RunReviewAsync(fakes);

        Assert.True(Assert.Single(fakes.FinishedReviews).Succeeded);
        var failed = Assert.Single(fakes.FinishedSecondOpinions);
        Assert.False(failed.Succeeded);
        Assert.Equal("The second opinion failed: Claude refused the request (401 Unauthorized).", failed.Message);
    }

    [Fact]
    public async Task Over_the_daily_limit_nothing_runs()
    {
        var fakes = new FakeOpsActivities { ReviewAllowed = false };

        await RunReviewAsync(fakes);

        Assert.Equal(["begin"], fakes.Calls);
    }

    [Fact]
    public async Task A_report_that_fails_fails_the_review_and_says_why()
    {
        var fakes = new FakeOpsActivities
        {
            ReportFailure = { [OpsAgent.Gemini] = new ApplicationFailureException("Gemini refused the request (403 PERMISSION_DENIED).", ActivityErrors.ModelRejected, nonRetryable: true) },
        };

        var ex = await Assert.ThrowsAsync<WorkflowFailedException>(() => RunReviewAsync(fakes));

        Assert.NotNull(ex);
        var finish = Assert.Single(fakes.FinishedReviews);
        Assert.False(finish.Succeeded);
        Assert.Equal("The review failed: Gemini refused the request (403 PERMISSION_DENIED).", finish.Message);
        Assert.DoesNotContain("begin-second-opinion", fakes.Calls);
    }

    [Fact]
    public async Task A_second_opinion_asked_for_by_an_admin_runs_on_its_own()
    {
        var fakes = new FakeOpsActivities();
        var reviewId = Guid.NewGuid();
        using var worker = Worker(fakes);
        await worker.ExecuteAsync(() => _env!.Client.ExecuteWorkflowAsync(
            (OpsSecondOpinionWorkflow wf) => wf.RunAsync(new OpsSecondOpinionInput(reviewId, "octocat")),
            new WorkflowOptions(WorkflowIds.OpsSecondOpinion(reviewId), TaskQueues.Ops)), Ct);

        Assert.Equal("octocat", Assert.Single(fakes.SecondOpinionStarts).RequestedBy);
        Assert.True(Assert.Single(fakes.FinishedSecondOpinions).Succeeded);
    }

    [Fact]
    public async Task The_canary_workflow_fails_while_its_drill_runs()
    {
        var fakes = new FakeOpsActivities { CanaryFailure = new ApplicationFailureException("Canary verification failed.", "CanaryCheckFailed", nonRetryable: true) };
        using var worker = Worker(fakes);

        await Assert.ThrowsAsync<WorkflowFailedException>(() => worker.ExecuteAsync(() => _env!.Client.ExecuteWorkflowAsync(
            (OpsCanaryWorkflow wf) => wf.RunAsync(),
            new WorkflowOptions(WorkflowIds.OpsCanary(DateTimeOffset.UnixEpoch), TaskQueues.Ops)), Ct));
        Assert.Single(fakes.Calls, "canary");
    }

    [Fact]
    public void Canary_workflow_ids_are_per_minute() =>
        Assert.Equal("ops-canary-202612011205", WorkflowIds.OpsCanary(new DateTimeOffset(2026, 12, 1, 12, 5, 59, TimeSpan.Zero)));

    private TemporalWorker Worker(FakeOpsActivities fakes) => new(
        _env!.Client,
        new TemporalWorkerOptions(TaskQueues.Ops)
            .AddWorkflow<OpsReviewWorkflow>()
            .AddWorkflow<OpsSecondOpinionWorkflow>()
            .AddWorkflow<OpsCanaryWorkflow>()
            .AddAllActivities(fakes));

    private async Task RunReviewAsync(FakeOpsActivities fakes)
    {
        using var worker = Worker(fakes);
        var reviewId = Guid.NewGuid();
        await worker.ExecuteAsync(() => _env!.Client.ExecuteWorkflowAsync(
            (OpsReviewWorkflow wf) => wf.RunAsync(new OpsReviewInput(reviewId, "octocat")),
            new WorkflowOptions(WorkflowIds.OpsReview, TaskQueues.Ops)), Ct);
    }
}
