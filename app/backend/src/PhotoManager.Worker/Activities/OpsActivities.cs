using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PhotoManager.Core.Operations;
using PhotoManager.Data;
using PhotoManager.Data.Entities;
using PhotoManager.Worker.Operations;
using Temporalio.Activities;
using Temporalio.Exceptions;

namespace PhotoManager.Worker.Activities;

/// <summary>
/// The operations agent's activities (docs/adr/0016-operations-agent.md), on the <c>photo-ops</c> task queue. Each one is
/// idempotent: a retried model call finds its answer already stored instead of calling the model again, and a retried tool
/// call finds its evidence. The daily limits are counted here, from a ledger only workers write; whatever starts the
/// workflows (the web tier included) cannot raise them. Only identifiers cross Temporal; conversations, evidence and
/// findings live in the database.
/// </summary>
public sealed class OpsActivities(
    PhotoDbContext db,
    OpsSnapshotCollector snapshot,
    OpsToolbox toolbox,
    IOpsModelProvider models,
    IOptions<OpsOptions> options,
    TimeProvider time,
    ILogger<OpsActivities> logger)
{
    /// <summary>
    /// Attempts of the snapshot and tool activities (their retry policy's limit): the last attempt records a source that
    /// keeps failing as unavailable instead of failing the review.
    /// </summary>
    public const int SourceAttempts = 3;

    /// <summary>The login recorded for second opinions a review asks for itself.</summary>
    public const string Automatic = "automatic";

    // Postgres advisory lock serializing the daily limit of reviews and second opinions across workers.
    private const long LimitLock = 0x0001_0003;

    // The most characters of evidence Claude receives with its brief (tools can fetch the rest).
    private const int MaxBriefCharacters = 120_000;

    private OpsOptions Options => options.Value;

    private static CancellationToken Ct => ActivityExecutionContext.Current.CancellationToken;

    /// <summary>
    /// Records a review and reserves it under the daily limit, before any query or model call. The review id comes from
    /// the API; a review that already exists (another run) is refused.
    /// </summary>
    /// <param name="input">The review, who asked, and this run.</param>
    /// <returns>Whether the review may go ahead (false when the daily limit is reached; recorded as a failed review).</returns>
    [Activity("BeginOpsReview")]
    public async Task<OpsBeginResult> BeginReviewAsync(OpsBeginInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var now = time.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(Ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({LimitLock})", Ct);

        var review = await db.OpsReviews.SingleOrDefaultAsync(r => r.Id == input.ReviewId, Ct);
        if (review is not null)
        {
            // A retry of this run's start goes ahead; any other run of an existing review is refused.
            if (review.WorkflowRunId == input.RunId && review.Status == OpsReviewStatus.Running)
            {
                return new OpsBeginResult(true);
            }

            throw ActivityErrors.Permanent(ActivityErrors.InvalidOpsState, "This review has already run.");
        }

        var drill = await ActiveDrillAsync(now);
        review = new OpsReview
        {
            Id = input.ReviewId,
            WorkflowRunId = input.RunId,
            RequestedBy = Bounded(input.RequestedBy, 100),
            Status = OpsReviewStatus.Running,
            Stage = OpsStage.Starting,
            StartedAt = now,
            Model = models.For(OpsAgent.Gemini).ModelId,
            FaultDrillId = drill?.Id,
            FaultScenario = drill?.Scenario,
        };
        db.OpsReviews.Add(review);
        db.OpsTranscripts.Add(new OpsTranscript { ReviewId = review.Id, Agent = OpsAgent.Gemini, UpdatedAt = now });

        var started = await db.OpsReviewRuns.CountAsync(r => r.Agent == OpsAgent.Gemini && r.StartedAt > now.AddDays(-1), Ct);
        if (started >= Options.MaxReviewsPerDay)
        {
            review.Status = OpsReviewStatus.Failed;
            review.Stage = OpsStage.Done;
            review.CompletedAt = now;
            review.Summary = Invariant($"Not started: the daily limit of {Options.MaxReviewsPerDay} reviews was reached. Try again later.");
            Event(review.Id, OpsEventKind.Problem, review.Summary);
            await db.SaveChangesAsync(Ct);
            await transaction.CommitAsync(Ct);
            return new OpsBeginResult(false);
        }

        db.OpsReviewRuns.Add(new OpsReviewRun { Id = Guid.CreateVersion7(), ReviewId = review.Id, Agent = OpsAgent.Gemini, StartedAt = now });
        Event(review.Id, OpsEventKind.Stage, Invariant($"Review started by {review.RequestedBy}."));
        await db.SaveChangesAsync(Ct);
        await transaction.CommitAsync(Ct);
        return new OpsBeginResult(true);
    }

    /// <summary>Records the stage a review moves to (shown live on the Operations page).</summary>
    /// <param name="input">The review and stage.</param>
    /// <returns>A task.</returns>
    [Activity("SetOpsStage")]
    public async Task SetStageAsync(OpsStageInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var review = await LoadReviewAsync(input.ReviewId);
        if (review.Stage == input.Stage)
        {
            return;
        }

        review.Stage = input.Stage;
        Event(review.Id, OpsEventKind.Stage, input.Stage switch
        {
            OpsStage.CollectingTelemetry => "Collecting telemetry: requests, exceptions, dependencies, platform events, revisions, metrics, resource health, changes, workflows and jobs.",
            OpsStage.Analyzing => "Gemini is analyzing the snapshot.",
            OpsStage.Reporting => "Gemini is writing its report.",
            _ => input.Stage.ToString(),
        });
        await db.SaveChangesAsync(Ct);
    }

    /// <summary>
    /// Collects one snapshot section and stores it as evidence, with its health tiles. A source that keeps failing is
    /// stored as unavailable on the last attempt, so one outage never stops a review.
    /// </summary>
    /// <param name="input">The review and section.</param>
    /// <returns>A task.</returns>
    [Activity("CollectOpsSnapshot")]
    public async Task CollectSnapshotAsync(OpsSnapshotInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var ordinal = OpsSnapshotCollector.OrdinalOf(input.Section);
        if (await db.OpsEvidence.AnyAsync(e => e.ReviewId == input.ReviewId && e.Ordinal == ordinal, Ct))
        {
            return;
        }

        OpsEvidenceDraft draft;
        try
        {
            draft = await snapshot.CollectAsync(input.Section, Ct);
        }
        catch (Exception ex) when (IsLastAttemptFailure(ex))
        {
            draft = OpsSnapshotCollector.Unavailable(input.Section, SourceFailure(ex));
        }
        catch (Exception ex) when (ActivityErrors.TryTranslate(Transient(ex), out var failure))
        {
            throw failure;
        }

        await StoreEvidenceAndSignalsAsync(input.ReviewId, ordinal, draft);
    }

    /// <summary>
    /// Makes one model call of the analysis: sends the snapshot (first call) or the results of the tool calls the model
    /// asked for, records the tool calls it asks for now, and keeps the conversation. Stops the analysis when the model asks
    /// for nothing more, or when the tool rounds or the token budget are used up.
    /// </summary>
    /// <param name="input">The review, model and round.</param>
    /// <returns>The tool calls to run, or done.</returns>
    [Activity("TakeOpsTurn")]
    public async Task<OpsTurnResult> TakeTurnAsync(OpsTurnInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        try
        {
            var review = await LoadReviewAsync(input.ReviewId);
            var transcript = await LoadTranscriptAsync(input.ReviewId, input.Agent);

            // A retry after the call was stored: answer from what was stored instead of calling the model again.
            if (transcript.Calls > input.Round)
            {
                var stored = await CallsOfRoundAsync(input.ReviewId, input.Agent, transcript.Generation, input.Round);
                return new OpsTurnResult(stored.Where(c => c.Status == OpsToolCallStatus.Pending).Select(c => c.Id).ToList(), Done: stored.Count == 0);
            }

            // A retry after this round ended the analysis (token budget exhausted or max tool rounds reached).
            if (transcript.Done && transcript.Calls == input.Round)
            {
                return new OpsTurnResult([], Done: true);
            }

            if (transcript.Calls < input.Round || transcript.Done)
            {
                throw ActivityErrors.Permanent(ActivityErrors.InvalidOpsState, "The analysis is not at this round.");
            }

            var gemini = input.Agent == OpsAgent.Gemini;
            var maxRounds = gemini ? Options.MaxToolRounds : Options.MaxSecondOpinionToolRounds;
            if (input.Round >= maxRounds)
            {
                transcript.Done = true;
                transcript.UpdatedAt = time.GetUtcNow();
                if (maxRounds > 0)
                {
                    Event(review.Id, OpsEventKind.Note, Invariant($"{input.Agent} reached the limit of {maxRounds} tool round{(maxRounds == 1 ? string.Empty : "s")}; moving to the report."));
                }

                await db.SaveChangesAsync(Ct);
                return new OpsTurnResult([], Done: true);
            }

            var budget = gemini ? Options.MaxInputTokensPerReview : Options.MaxInputTokensPerSecondOpinion;
            if (!OpsBudget.CanTakeTurn(transcript.InputTokens, transcript.LastInputTokens, budget))
            {
                transcript.Done = true;
                transcript.UpdatedAt = time.GetUtcNow();
                Event(review.Id, OpsEventKind.Note, Invariant($"{input.Agent} stopped gathering evidence: its token budget ({budget:N0} input tokens) leaves room only for the report."));
                await db.SaveChangesAsync(Ct);
                return new OpsTurnResult([], Done: true);
            }

            var userText = input.Round == 0 ? await FirstMessageAsync(review, input.Agent, maxRounds) : null;
            var results = input.Round == 0 ? [] : await ToolResultsAsync(input.ReviewId, input.Agent, transcript.Generation, input.Round - 1);
            var model = models.For(input.Agent);
            var turn = await model.TurnAsync(
                new OpsModelRequest(SystemPrompt(input.Agent), transcript.Messages, userText, results, toolbox.Specs(), AllowTools: true, ResponseSchema: null),
                Ct);

            var now = time.GetUtcNow();
            var calls = await RecordCallsAsync(review.Id, input.Agent, transcript.Generation, input.Round, turn.ToolCalls, now);
            transcript.Messages = turn.Transcript;
            transcript.Calls++;
            transcript.Done = turn.ToolCalls.Count == 0;
            AddUsage(review, transcript, input.Agent, turn);
            if (gemini && turn.ToolCalls.Count > 0)
            {
                review.ToolRounds++;
            }

            Event(review.Id, OpsEventKind.Model, turn.ToolCalls.Count == 0
                ? Invariant($"{input.Agent} has the evidence it needs.")
                : Invariant($"{input.Agent} asked for {turn.ToolCalls.Count} tool call{(turn.ToolCalls.Count == 1 ? string.Empty : "s")}: {string.Join(", ", calls.Select(c => c.Name).Distinct())}."));
            await db.SaveChangesAsync(Ct);
            return new OpsTurnResult(calls.Where(c => c.Status == OpsToolCallStatus.Pending).Select(c => c.Id).ToList(), Done: turn.ToolCalls.Count == 0);
        }
        catch (Exception ex) when (ActivityErrors.TryTranslate(ex, out var failure))
        {
            throw failure;
        }
    }

    /// <summary>Runs one tool call a model asked for and stores its result as evidence.</summary>
    /// <param name="input">The review and the recorded call.</param>
    /// <returns>A task.</returns>
    [Activity("RunOpsTool")]
    public async Task RunToolAsync(OpsToolInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var call = await db.OpsToolCalls.SingleOrDefaultAsync(c => c.Id == input.ToolCallId && c.ReviewId == input.ReviewId, Ct)
            ?? throw ActivityErrors.Permanent(ActivityErrors.NotFound, "The tool call does not exist.");
        if (call.Status != OpsToolCallStatus.Pending)
        {
            return;
        }

        var ordinal = OpsSnapshotCollector.Sections.Count + call.Ordinal;
        var existing = await db.OpsEvidence.AsNoTracking().SingleOrDefaultAsync(e => e.ReviewId == call.ReviewId && e.Ordinal == ordinal, Ct);
        OpsEvidenceDraft? draft = null;
        if (existing is null)
        {
            try
            {
                draft = await toolbox.RunAsync(call.Name, call.Arguments, Ct);
            }
            catch (Exception ex) when (IsLastAttemptFailure(ex))
            {
                draft = OpsEvidenceDraft.Unavailable(call.Name, Invariant($"Tool {call.Name}"), SourceFailure(ex));
            }
            catch (Exception ex) when (ActivityErrors.TryTranslate(Transient(ex), out var failure))
            {
                throw failure;
            }

            db.OpsEvidence.Add(Evidence(call.ReviewId, ordinal, draft));
        }

        var status = draft?.Status ?? existing!.Status;
        call.Status = status switch
        {
            OpsEvidenceStatus.Ok => OpsToolCallStatus.Done,
            OpsEvidenceStatus.Rejected => OpsToolCallStatus.Rejected,
            _ => OpsToolCallStatus.Failed,
        };
        call.EvidenceOrdinal = ordinal;
        call.CompletedAt = time.GetUtcNow();
        Event(call.ReviewId, status == OpsEvidenceStatus.Ok ? OpsEventKind.Tool : OpsEventKind.Problem, Invariant($"{call.Agent} ran {call.Name}({ArgumentsSummary(call.Arguments)}): {status switch
        {
            OpsEvidenceStatus.Ok => "done",
            OpsEvidenceStatus.Rejected => "refused",
            _ => "source unavailable",
        }} ({OpsEvidenceLabels.Format(ordinal)})."));
        await db.SaveChangesAsync(Ct);
    }

    /// <summary>
    /// Has a model write its report (Gemini) or second opinion (Claude) as structured JSON, validates it (every finding must
    /// cite evidence of this review) and stores the findings. A report that cannot be read fails the attempt, so Temporal
    /// asks again.
    /// </summary>
    /// <param name="input">The review and model.</param>
    /// <returns>The most severe finding kept.</returns>
    [Activity("WriteOpsReport")]
    public async Task<OpsReportResult> WriteReportAsync(OpsReportInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        OpsReview? review = null;
        OpsTranscript? transcript = null;
        OpsModelTurn? turn = null;
        try
        {
            review = await LoadReviewAsync(input.ReviewId);
            var gemini = input.Agent == OpsAgent.Gemini;
            if ((gemini && review.Verdict is not null) || (!gemini && review.SecondOpinionVerdict is not null))
            {
                return await StoredResultAsync(review.Id, input.Agent);
            }

            transcript = await LoadTranscriptAsync(input.ReviewId, input.Agent);

            // Attach the results of the last turn's tool calls whenever that turn requested tools,
            // even if analysis ended early on a token budget or max-round limit (setting transcript.Done = true).
            var results = transcript.Calls == 0
                ? []
                : await ToolResultsAsync(input.ReviewId, input.Agent, transcript.Generation, transcript.Calls - 1);
            var userText = transcript.Calls == 0
                ? await FirstMessageAsync(review, input.Agent, 0) + "\n" + Instruction(input.Agent)
                : Instruction(input.Agent);
            turn = await models.For(input.Agent).TurnAsync(
                new OpsModelRequest(SystemPrompt(input.Agent), transcript.Messages, userText, results, toolbox.Specs(), AllowTools: false, gemini ? OpsReportParser.ReportSchema : OpsReportParser.SecondOpinionSchema),
                Ct);

            var evidence = (await db.OpsEvidence.AsNoTracking().Where(e => e.ReviewId == review.Id).Select(e => e.Ordinal).ToListAsync(Ct)).ToHashSet();
            var now = time.GetUtcNow();
            OpsReportResult result;
            if (gemini)
            {
                var report = OpsReportParser.ParseReport(turn.Text, evidence);
                var findings = report.Findings.Select((f, i) => Finding(review.Id, OpsAgent.Gemini, i + 1, f, now)).ToList();
                db.OpsFindings.AddRange(findings);
                review.Verdict = report.Overall;
                review.Summary = report.Summary;
                review.DroppedFindings = report.Dropped;
                if (review.FaultScenario is { } scenario)
                {
                    review.FaultDetected = FaultScenarios.IsDetected(scenario, findings.Select(Scored));
                }

                Event(review.Id, OpsEventKind.Model, Invariant($"Gemini reported: {report.Overall}, {Count(findings.Count, "finding")}{Dropped(report.Dropped)}."));
                result = new OpsReportResult(findings.Count == 0 ? null : findings.Max(f => f.Severity), findings.Count);
            }
            else
            {
                var reviewed = await db.OpsFindings.Where(f => f.ReviewId == review.Id && f.Agent == OpsAgent.Gemini).OrderBy(f => f.Ordinal).ToListAsync(Ct);
                var opinion = OpsReportParser.ParseSecondOpinion(turn.Text, evidence, reviewed.Count, reviewed.Select(f => f.Severity).ToList());
                foreach (var verdict in opinion.Reviews)
                {
                    var finding = reviewed[verdict.Finding - 1];
                    finding.Agreement = verdict.Verdict;
                    finding.AgreementComment = OpsReportParser.Clean(verdict.Comment, 600, singleLine: false);
                }

                var added = opinion.AdditionalFindings.Select((f, i) => Finding(review.Id, OpsAgent.Claude, i + 1, f, now)).ToList();
                db.OpsFindings.AddRange(added);
                review.SecondOpinionVerdict = opinion.Overall;
                review.SecondOpinionSummary = opinion.Summary;
                if (review.FaultScenario is { } scenario)
                {
                    // Claude found the drill if one of its own findings names it, or it agreed with one of Gemini's that does.
                    var agreed = reviewed.Where(f => f.Agreement == OpsAgreement.Agree);
                    review.SecondOpinionFaultDetected = FaultScenarios.IsDetected(scenario, added.Concat(agreed).Select(Scored));
                }

                var disagreements = opinion.Reviews.Count(r => r.Verdict == OpsAgreement.Disagree);
                Event(review.Id, OpsEventKind.Model, Invariant($"Claude reported: {opinion.Overall}; agrees with {opinion.Reviews.Count(r => r.Verdict == OpsAgreement.Agree)} of {reviewed.Count} findings, disagrees with {disagreements}, adds {added.Count}{Dropped(opinion.Dropped)}."));
                var all = added.Select(f => f.Severity).ToList();
                result = new OpsReportResult(all.Count == 0 ? null : all.Max(), added.Count);
            }

            transcript.Messages = turn.Transcript;
            transcript.Calls++;
            transcript.Done = true;
            AddUsage(review, transcript, input.Agent, turn);
            await db.SaveChangesAsync(Ct);
            return result;
        }
        catch (OpsReportInvalidException ex)
        {
            if (review is not null && transcript is not null && turn is not null)
            {
                AddUsage(review, transcript, input.Agent, turn);
                await db.SaveChangesAsync(Ct);
            }

            logger.LogWarning("The {Agent} report of review {ReviewId} could not be used: {Reason}", input.Agent, input.ReviewId, ex.Message);
            throw new ApplicationFailureException(ex.Message, inner: null, errorType: ActivityErrors.ReportInvalid, nonRetryable: false);
        }
        catch (Exception ex) when (ActivityErrors.TryTranslate(ex, out var failure))
        {
            throw failure;
        }
    }

    /// <summary>Records how a review ended and empties Gemini's conversation (the evidence and findings keep what matters).</summary>
    /// <param name="input">The review and outcome.</param>
    /// <returns>A task.</returns>
    [Activity("FinishOpsReview")]
    public async Task FinishReviewAsync(OpsFinishInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var review = await LoadReviewAsync(input.ReviewId);
        if (review.Status != OpsReviewStatus.Running)
        {
            return;
        }

        // Never downgrade a review whose report was already saved.
        var succeeded = input.Succeeded || review.Verdict is not null;
        review.Status = succeeded ? OpsReviewStatus.Completed : OpsReviewStatus.Failed;
        review.Stage = OpsStage.Done;
        review.CompletedAt = time.GetUtcNow();
        if (!succeeded)
        {
            review.Summary = Bounded(input.Message ?? "The review failed.", 2000);
        }

        await ClearTranscriptAsync(review.Id, OpsAgent.Gemini);
        Event(review.Id, succeeded ? OpsEventKind.Stage : OpsEventKind.Problem, succeeded ? "Review completed." : review.Summary!);
        await db.SaveChangesAsync(Ct);
    }

    /// <summary>
    /// Starts Claude's second opinion on a completed review, under its own daily limit. A second opinion that failed can be
    /// asked for again; it starts over (a new generation of the conversation).
    /// </summary>
    /// <param name="input">The review, who asked, and this run.</param>
    /// <returns>Whether it may go ahead.</returns>
    [Activity("BeginOpsSecondOpinion")]
    public async Task<OpsBeginResult> BeginSecondOpinionAsync(OpsBeginInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var now = time.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(Ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({LimitLock})", Ct);
        var review = await LoadReviewAsync(input.ReviewId);
        var transcript = await db.OpsTranscripts.SingleOrDefaultAsync(t => t.ReviewId == review.Id && t.Agent == OpsAgent.Claude, Ct);

        // A retry of this run's start: already counted and prepared. (Running under another run id means that run ended
        // without recording it, as Temporal runs one execution per ID at a time: this one starts over.)
        if (review.SecondOpinionState == OpsSecondOpinionState.Running && review.SecondOpinionRunId == input.RunId)
        {
            return new OpsBeginResult(true);
        }

        if (review.SecondOpinionVerdict is not null)
        {
            if (review.SecondOpinionState != OpsSecondOpinionState.Completed)
            {
                review.SecondOpinionState = OpsSecondOpinionState.Completed;
                review.SecondOpinionCompletedAt ??= now;
                await ClearTranscriptAsync(review.Id, OpsAgent.Claude);
                await db.SaveChangesAsync(Ct);
                await transaction.CommitAsync(Ct);
            }

            return new OpsBeginResult(false);
        }

        if (review.Status != OpsReviewStatus.Completed || review.SecondOpinionState == OpsSecondOpinionState.Completed)
        {
            return new OpsBeginResult(false);
        }

        var started = await db.OpsReviewRuns.CountAsync(r => r.Agent == OpsAgent.Claude && r.StartedAt > now.AddDays(-1), Ct);
        if (started >= Options.MaxSecondOpinionsPerDay)
        {
            review.SecondOpinionState = OpsSecondOpinionState.Failed;
            review.SecondOpinionSummary = Invariant($"Not started: the daily limit of {Options.MaxSecondOpinionsPerDay} second opinions was reached. Try again later.");
            Event(review.Id, OpsEventKind.Problem, review.SecondOpinionSummary);
            await db.SaveChangesAsync(Ct);
            await transaction.CommitAsync(Ct);
            return new OpsBeginResult(false);
        }

        if (transcript is null)
        {
            db.OpsTranscripts.Add(new OpsTranscript { ReviewId = review.Id, Agent = OpsAgent.Claude, UpdatedAt = now });
        }
        else
        {
            transcript.Generation++;
            transcript.Messages = "[]";
            transcript.Calls = 0;
            transcript.Done = false;
            transcript.InputTokens = 0;
            transcript.OutputTokens = 0;
            transcript.LastInputTokens = 0;
            transcript.UpdatedAt = now;
        }

        db.OpsReviewRuns.Add(new OpsReviewRun { Id = Guid.CreateVersion7(), ReviewId = review.Id, Agent = OpsAgent.Claude, StartedAt = now });
        review.SecondOpinionState = OpsSecondOpinionState.Running;
        review.SecondOpinionRunId = input.RunId;
        review.SecondOpinionRequestedBy = Bounded(input.RequestedBy, 100);
        review.SecondOpinionModel = models.For(OpsAgent.Claude).ModelId;
        review.SecondOpinionSummary = null;
        review.SecondOpinionCompletedAt = null;
        Event(review.Id, OpsEventKind.Stage, input.RequestedBy == Automatic
            ? "Claude is giving a second opinion (Gemini reported a warning or worse)."
            : Invariant($"Claude is giving a second opinion (asked by {review.SecondOpinionRequestedBy})."));
        await db.SaveChangesAsync(Ct);
        await transaction.CommitAsync(Ct);
        return new OpsBeginResult(true);
    }

    /// <summary>Records how a second opinion ended and empties Claude's conversation.</summary>
    /// <param name="input">The review and outcome.</param>
    /// <returns>A task.</returns>
    [Activity("FinishOpsSecondOpinion")]
    public async Task FinishSecondOpinionAsync(OpsFinishInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var review = await LoadReviewAsync(input.ReviewId);
        if (review.SecondOpinionState != OpsSecondOpinionState.Running)
        {
            return;
        }

        // Never downgrade a second opinion whose verdict was already saved.
        var succeeded = input.Succeeded || review.SecondOpinionVerdict is not null;
        review.SecondOpinionState = succeeded ? OpsSecondOpinionState.Completed : OpsSecondOpinionState.Failed;
        review.SecondOpinionCompletedAt = time.GetUtcNow();
        if (!succeeded)
        {
            review.SecondOpinionSummary = Bounded(input.Message ?? "The second opinion failed.", 2000);
        }

        await ClearTranscriptAsync(review.Id, OpsAgent.Claude);
        Event(review.Id, succeeded ? OpsEventKind.Stage : OpsEventKind.Problem, succeeded ? "Second opinion completed." : review.SecondOpinionSummary!);
        await db.SaveChangesAsync(Ct);
    }

    /// <summary>
    /// The canary workflow's check: fails while the failing-workflow drill runs, and succeeds otherwise. The failure reads
    /// like a real one; the drill record says it was not.
    /// </summary>
    /// <returns>A task.</returns>
    [Activity("CheckOpsCanary")]
    public async Task CheckCanaryAsync()
    {
        var drill = await ActiveDrillAsync(time.GetUtcNow());
        if (drill?.Scenario == FaultScenario.CanaryWorkflowFailures)
        {
            throw new ApplicationFailureException("Canary verification failed: the expected canary marker was not found.", "CanaryCheckFailed", nonRetryable: true);
        }
    }

    private static string Invariant(FormattableString value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Bounded(string value, int max) => value.Length <= max ? value : value[..max];

    private static string Count(int count, string noun) => Invariant($"{count} {noun}{(count == 1 ? string.Empty : "s")}");

    private static string Dropped(int dropped) => dropped == 0 ? string.Empty : Invariant($" ({dropped} left out for citing no evidence of this review or being invalid)");

    private static string Instruction(OpsAgent agent) => agent == OpsAgent.Gemini ? OpsPrompts.WriteReport : OpsPrompts.WriteSecondOpinion;

    private static string SystemPrompt(OpsAgent agent) => agent == OpsAgent.Gemini ? OpsPrompts.Reviewer : OpsPrompts.SecondOpinion;

    private static (OpsSeverity, string) Scored(OpsFinding finding) => (finding.Severity, $"{finding.Title} {finding.Component} {finding.Hypothesis}");

    private static OpsFinding Finding(Guid reviewId, OpsAgent agent, int ordinal, OpsReportFinding finding, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(),
        ReviewId = reviewId,
        Agent = agent,
        Ordinal = ordinal,
        Severity = finding.Severity,
        Title = finding.Title,
        Component = finding.Component,
        Hypothesis = finding.Hypothesis,
        Evidence = finding.Evidence.ToList(),
        NextActions = finding.NextActions.ToList(),
        CreatedAt = now,
    };

    // The arguments as the timeline shows them: redacted, one line, short.
    private static string ArgumentsSummary(string arguments)
    {
        try
        {
            using var document = JsonDocument.Parse(arguments);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                return OpsText.Cell(string.Join(", ", document.RootElement.EnumerateObject().Take(5).Select(p => $"{p.Name}={(p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : p.Value.GetRawText())}")));
            }
        }
        catch (JsonException)
        {
            // Shown as invalid below.
        }

        return "invalid arguments";
    }

    // A transient source failure on the activity's last attempt: recorded as unavailable instead of failing the review.
    private static bool IsLastAttemptFailure(Exception exception) =>
        exception is OpsSourceException { Transient: true } && ActivityExecutionContext.Current.Info.Attempt >= SourceAttempts;

    private static string SourceFailure(Exception exception) => exception is OpsSourceException source
        ? Invariant($"{source.Message} (still failing after {SourceAttempts} attempts)")
        : "the source failed.";

    // Transient source failures are retried with backoff; everything else goes through the usual translation.
    private static Exception Transient(Exception exception) => exception is OpsSourceException { Transient: true } source
        ? new ApplicationFailureException(source.Message, inner: null, errorType: ActivityErrors.SourceUnavailable, nonRetryable: false)
        : exception;

    private void Event(Guid reviewId, OpsEventKind kind, string message) =>
        db.OpsReviewEvents.Add(new OpsReviewEvent { ReviewId = reviewId, At = time.GetUtcNow(), Kind = kind, Message = Bounded(message, 500) });

    private OpsEvidence Evidence(Guid reviewId, int ordinal, OpsEvidenceDraft draft) => new()
    {
        Id = Guid.CreateVersion7(),
        ReviewId = reviewId,
        Ordinal = ordinal,
        Source = Bounded(draft.Source, 60),
        Title = Bounded(draft.Title, 200),
        Status = draft.Status,
        Detail = OpsText.Bound(draft.Detail, Options.MaxEvidenceCharacters),
        Link = draft.Link is { Length: <= 1000 } link ? link : null,
        CreatedAt = time.GetUtcNow(),
    };

    private async Task StoreEvidenceAndSignalsAsync(Guid reviewId, int ordinal, OpsEvidenceDraft draft)
    {
        DbUpdateException? conflict;
        await using (var transaction = await db.Database.BeginTransactionAsync(Ct))
        {
            try
            {
                db.OpsEvidence.Add(Evidence(reviewId, ordinal, draft));
                Event(reviewId, draft.Status == OpsEvidenceStatus.Ok ? OpsEventKind.Tool : OpsEventKind.Problem,
                    Invariant($"Snapshot {draft.Source}: {(draft.Status == OpsEvidenceStatus.Ok ? "collected" : "unavailable")} ({OpsEvidenceLabels.Format(ordinal)})."));
                await db.SaveChangesAsync(Ct);
                if (draft.Signals.Count > 0)
                {
                    await MergeSignalsAsync(reviewId, draft.Signals);
                }

                await transaction.CommitAsync(Ct);
                return;
            }
            catch (DbUpdateException ex)
            {
                conflict = ex;
                await transaction.RollbackAsync(CancellationToken.None);
                db.ChangeTracker.Clear();
            }
        }

        // Stored by an earlier attempt that timed out after committing: nothing to do. Anything else is a real failure.
        if (!await db.OpsEvidence.AsNoTracking().AnyAsync(e => e.ReviewId == reviewId && e.Ordinal == ordinal, CancellationToken.None))
        {
            ExceptionDispatchInfo.Throw(conflict);
        }
    }

    // Tiles are merged into the review's JSON in one statement, because the sections run at the same time.
    private async Task MergeSignalsAsync(Guid reviewId, IReadOnlyList<OpsSignal> signals)
    {
        var json = JsonSerializer.Serialize(
            signals.ToDictionary(s => s.Key, s => new { order = s.Order, label = s.Label, value = OpsText.Cell(s.Value), level = s.Level.ToString(), detail = s.Detail }),
            JsonSerializerOptions.Web);
        var now = time.GetUtcNow();
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE ops_reviews SET signals = signals || {json}::jsonb, updated_at = {now} WHERE id = {reviewId}", Ct);
    }

    private async Task<OpsReview> LoadReviewAsync(Guid reviewId) =>
        await db.OpsReviews.SingleOrDefaultAsync(r => r.Id == reviewId, Ct)
            ?? throw ActivityErrors.Permanent(ActivityErrors.NotFound, "The review does not exist.");

    private async Task<OpsTranscript> LoadTranscriptAsync(Guid reviewId, OpsAgent agent) =>
        await db.OpsTranscripts.SingleOrDefaultAsync(t => t.ReviewId == reviewId && t.Agent == agent, Ct)
            ?? throw ActivityErrors.Permanent(ActivityErrors.InvalidOpsState, "The conversation was not started.");

    private async Task ClearTranscriptAsync(Guid reviewId, OpsAgent agent)
    {
        var transcript = await db.OpsTranscripts.SingleOrDefaultAsync(t => t.ReviewId == reviewId && t.Agent == agent, Ct);
        if (transcript is not null)
        {
            transcript.Messages = "[]";
            transcript.Done = true;
            transcript.UpdatedAt = time.GetUtcNow();
        }
    }

    private async Task<OpsFaultDrill?> ActiveDrillAsync(DateTimeOffset now) =>
        await db.OpsFaultDrills.AsNoTracking()
            .Where(d => d.StoppedAt == null && d.StartedAt <= now && d.EndsAt > now)
            .OrderByDescending(d => d.StartedAt)
            .FirstOrDefaultAsync(Ct);

    private Task<List<OpsToolCall>> CallsOfRoundAsync(Guid reviewId, OpsAgent agent, int generation, int round) =>
        db.OpsToolCalls.Where(c => c.ReviewId == reviewId && c.Agent == agent && c.Generation == generation && c.Round == round).OrderBy(c => c.Ordinal).ToListAsync(Ct);

    private async Task<List<OpsToolResult>> ToolResultsAsync(Guid reviewId, OpsAgent agent, int generation, int round)
    {
        var calls = await CallsOfRoundAsync(reviewId, agent, generation, round);
        if (calls.Count == 0)
        {
            return [];
        }

        var ordinals = calls.Where(c => c.EvidenceOrdinal is not null).Select(c => c.EvidenceOrdinal!.Value).ToList();
        var evidence = await db.OpsEvidence.AsNoTracking().Where(e => e.ReviewId == reviewId && ordinals.Contains(e.Ordinal)).ToDictionaryAsync(e => e.Ordinal, Ct);
        return calls.Select(c => c.EvidenceOrdinal is { } ordinal && evidence.TryGetValue(ordinal, out var item)
                ? new OpsToolResult(c.CallId, c.Name, OpsPrompts.Block(item), item.Status != OpsEvidenceStatus.Ok)
                : new OpsToolResult(c.CallId, c.Name, "Unavailable: the tool did not run.", IsError: true))
            .ToList();
    }

    private async Task<List<OpsToolCall>> RecordCallsAsync(Guid reviewId, OpsAgent agent, int generation, int round, IReadOnlyList<OpsRequestedCall> requested, DateTimeOffset now)
    {
        var existing = await db.OpsToolCalls.CountAsync(c => c.ReviewId == reviewId, Ct);
        var calls = new List<OpsToolCall>();
        for (var i = 0; i < requested.Count; i++)
        {
            var sanitizedName = OpsText.Cell(Bounded(requested[i].Name, 60));
            var name = sanitizedName.Length > 0 ? sanitizedName : "unknown";
            var oversized = requested[i].Arguments.Length > 2000;
            var call = new OpsToolCall
            {
                Id = Guid.CreateVersion7(),
                ReviewId = reviewId,
                Agent = agent,
                Generation = generation,
                Round = round,
                Ordinal = existing + i + 1,
                CallId = Bounded(requested[i].CallId, 100),
                Name = name,
                Arguments = oversized ? "{}" : requested[i].Arguments,
                Status = OpsToolCallStatus.Pending,
                CreatedAt = now,
            };

            // Every call gets an answer (the API requires one); calls beyond the limit or with oversized arguments are answered with a refusal.
            if (i >= Options.MaxToolCallsPerRound)
            {
                var ordinal = OpsSnapshotCollector.Sections.Count + call.Ordinal;
                db.OpsEvidence.Add(Evidence(reviewId, ordinal, OpsEvidenceDraft.Rejected(call.Name, Invariant($"at most {Options.MaxToolCallsPerRound} tool calls per answer."))));
                call.Status = OpsToolCallStatus.Rejected;
                call.EvidenceOrdinal = ordinal;
                call.CompletedAt = now;
            }
            else if (oversized)
            {
                var ordinal = OpsSnapshotCollector.Sections.Count + call.Ordinal;
                db.OpsEvidence.Add(Evidence(reviewId, ordinal, OpsEvidenceDraft.Rejected(call.Name, "tool arguments exceeded 2,000 characters.")));
                call.Status = OpsToolCallStatus.Rejected;
                call.EvidenceOrdinal = ordinal;
                call.CompletedAt = now;
            }

            calls.Add(call);
        }

        db.OpsToolCalls.AddRange(calls);
        return calls;
    }

    private async Task<string> FirstMessageAsync(OpsReview review, OpsAgent agent, int toolRounds)
    {
        var now = time.GetUtcNow();
        if (agent == OpsAgent.Gemini)
        {
            var snapshotEvidence = await db.OpsEvidence.AsNoTracking()
                .Where(e => e.ReviewId == review.Id && e.Ordinal <= OpsSnapshotCollector.Sections.Count)
                .OrderBy(e => e.Ordinal)
                .ToListAsync(Ct);
            return OpsPrompts.Snapshot(now, snapshotEvidence, toolRounds);
        }

        var evidence = await db.OpsEvidence.AsNoTracking().Where(e => e.ReviewId == review.Id).OrderBy(e => e.Ordinal).ToListAsync(Ct);
        var findings = await db.OpsFindings.AsNoTracking().Where(f => f.ReviewId == review.Id && f.Agent == OpsAgent.Gemini).OrderBy(f => f.Ordinal).ToListAsync(Ct);
        return OpsPrompts.SecondOpinionBrief(now, review, evidence, findings, toolRounds, MaxBriefCharacters);
    }

    private void AddUsage(OpsReview review, OpsTranscript transcript, OpsAgent agent, OpsModelTurn turn)
    {
        transcript.InputTokens += turn.InputTokens;
        transcript.OutputTokens += turn.OutputTokens;
        transcript.LastInputTokens = turn.InputTokens;
        transcript.UpdatedAt = time.GetUtcNow();
        if (agent == OpsAgent.Gemini)
        {
            review.InputTokens += turn.InputTokens;
            review.OutputTokens += turn.OutputTokens;
            review.CostUsd = OpsBudget.EstimateCost(review.InputTokens, review.OutputTokens, Options.Gemini.InputPricePerMillion, Options.Gemini.OutputPricePerMillion);
        }
        else
        {
            review.SecondOpinionInputTokens += turn.InputTokens;
            review.SecondOpinionOutputTokens += turn.OutputTokens;
            review.SecondOpinionCostUsd = OpsBudget.EstimateCost(review.SecondOpinionInputTokens, review.SecondOpinionOutputTokens, Options.Claude.InputPricePerMillion, Options.Claude.OutputPricePerMillion);
        }
    }

    private async Task<OpsReportResult> StoredResultAsync(Guid reviewId, OpsAgent agent)
    {
        var severities = await db.OpsFindings.AsNoTracking().Where(f => f.ReviewId == reviewId && f.Agent == agent).Select(f => f.Severity).ToListAsync(Ct);
        return new OpsReportResult(severities.Count == 0 ? null : severities.Max(), severities.Count);
    }
}
