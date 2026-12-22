using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PhotoManager.Api.Audit;
using PhotoManager.Api.Auth;
using PhotoManager.Api.Contracts;
using PhotoManager.Api.Security;
using PhotoManager.Core.Operations;
using PhotoManager.Data;
using PhotoManager.Data.Entities;
using PhotoManager.Infrastructure.Temporal;
using Temporalio.Exceptions;

namespace PhotoManager.Api.Operations;

/// <summary>
/// The Operations page (admins only; docs/adr/0016-operations-agent.md): reviews by the operations agent, their evidence
/// and findings, starting a review or a second opinion, and fault drills. Reviews are written by the workers; the web tier
/// only reads them and starts workflows. Also the canary endpoint the workers call every minute with a shared token.
/// </summary>
public static partial class OpsEndpoints
{
    // Postgres advisory lock: one drill at a time, even when two admins start one together.
    private const long DrillLock = 0x0001_0004;

    /// <summary>Maps <c>/api/ops/*</c>.</summary>
    /// <param name="api">The /api route group.</param>
    /// <returns>The same group.</returns>
    public static RouteGroupBuilder MapOpsEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);

        // Authenticated by shared X-Canary-Token (not cookie auth) and rate limited: the workers call it every minute;
        // while a fault drill runs it misbehaves on purpose. Missing or wrong tokens answer 404.
        api.MapGet("/ops/canary", CanaryAsync).AllowAnonymous().RequireRateLimiting(RateLimitPolicies.Canary);

        var ops = api.MapGroup("/ops").RequireAuthorization(PhotoRoles.AdminPolicy);
        ops.MapGet("/overview", OverviewAsync);
        ops.MapGet("/reviews", ReviewsAsync);
        ops.MapGet("/reviews/{id:guid}", ReviewAsync);
        ops.MapGet("/reviews/{id:guid}/evidence/{ordinal:int}", EvidenceAsync);
        ops.MapPost("/reviews", StartReviewAsync).RequireRateLimiting(RateLimitPolicies.Expensive);
        ops.MapPost("/reviews/{id:guid}/second-opinion", StartSecondOpinionAsync).RequireRateLimiting(RateLimitPolicies.Expensive);
        ops.MapGet("/drills", DrillsAsync);
        ops.MapPost("/drills", StartDrillAsync);
        ops.MapPost("/drills/{id:guid}/stop", StopDrillAsync);
        return api;
    }

    private static async Task<IResult> CanaryAsync(HttpContext http, PhotoDbContext db, CanaryState state, IOptions<OpsWebOptions> options, IHostEnvironment environment, ILoggerFactory loggers, CancellationToken ct)
    {
        if (!options.Value.Enabled || !HasValidCanaryToken(http, options.Value.CanaryToken, environment))
        {
            return TypedResults.NotFound();
        }

        var scenario = await state.ScenarioAsync(db, ct);
        var logger = loggers.CreateLogger("PhotoManager.Api.Canary");
        switch (scenario)
        {
            case FaultScenario.CanaryErrors:
                LogUpstreamUnavailable(logger);
                return TypedResults.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "The canary's upstream check is unavailable.");
            case FaultScenario.CanarySlow:
                await Task.Delay(TimeSpan.FromMilliseconds(Random.Shared.Next(4000, 8000)), ct);
                break;
            case FaultScenario.CanaryExceptions:
                throw new InvalidOperationException("The canary's upstream check returned an invalid response.");
            default:
                break;
        }

        return TypedResults.Ok(new { status = "ok" });
    }

    private static async Task<IResult> OverviewAsync(PhotoDbContext db, IOptions<OpsWebOptions> options, TimeProvider time, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var recent = await db.OpsReviews.AsNoTracking().OrderByDescending(r => r.StartedAt).Take(10).ToListAsync(ct);
        var latest = recent.FirstOrDefault();
        var withSignals = recent.FirstOrDefault(r => Signals(r.Signals).Count > 0);
        var drill = await ActiveDrillAsync(db, now, ct);
        return TypedResults.Ok(new OpsOverview(
            options.Value.Enabled,
            latest is null ? null : (await SummariesAsync(db, [latest], ct))[0],
            withSignals is null ? [] : Signals(withSignals.Signals),
            withSignals?.StartedAt,
            drill is null ? null : Drill(drill, now),
            await ScoreboardAsync(db, ct),
            await db.OpsReviews.CountAsync(r => r.StartedAt > now.AddDays(-1), ct),
            options.Value.MaxReviewsPerDay));
    }

    private static async Task<IResult> ReviewsAsync(PhotoDbContext db, CancellationToken ct)
    {
        var reviews = await db.OpsReviews.AsNoTracking().OrderByDescending(r => r.StartedAt).Take(20).ToListAsync(ct);
        return TypedResults.Ok(await SummariesAsync(db, reviews, ct));
    }

    private static async Task<IResult> ReviewAsync(Guid id, PhotoDbContext db, CancellationToken ct)
    {
        var review = await db.OpsReviews.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct);
        if (review is null)
        {
            // The worker records the review a moment after the start; the page keeps asking until it appears.
            return TypedResults.NotFound();
        }

        // Gemini's findings first, then Claude's (ordered here: the agent column holds names, not the enum's order).
        var findings = (await db.OpsFindings.AsNoTracking().Where(f => f.ReviewId == id).ToListAsync(ct))
            .OrderBy(f => f.Agent).ThenBy(f => f.Ordinal)
            .ToList();
        var evidence = await db.OpsEvidence.AsNoTracking()
            .Where(e => e.ReviewId == id)
            .OrderBy(e => e.Ordinal)
            .Select(e => new { e.Ordinal, e.Source, e.Title, e.Status, e.Link })
            .ToListAsync(ct);
        var events = await db.OpsReviewEvents.AsNoTracking()
            .Where(e => e.ReviewId == id)
            .OrderBy(e => e.Id)
            .Select(e => new OpsEventView(e.Id, e.At, e.Kind, e.Message))
            .ToListAsync(ct);
        return TypedResults.Ok(new OpsReviewDetail(
            (await SummariesAsync(db, [review], ct))[0],
            review.Model,
            review.ToolRounds,
            review.InputTokens,
            review.OutputTokens,
            review.CostUsd,
            review.DroppedFindings,
            review.SecondOpinionModel,
            review.SecondOpinionSummary,
            review.SecondOpinionRequestedBy,
            review.SecondOpinionInputTokens,
            review.SecondOpinionOutputTokens,
            review.SecondOpinionCostUsd,
            Signals(review.Signals),
            findings.Select(f => new OpsFindingView(f.Agent, f.Ordinal, f.Severity, f.Title, f.Component, f.Hypothesis, f.Evidence, f.NextActions, f.Agreement, f.AgreementComment)).ToList(),
            evidence.Select(e => new OpsEvidenceView(e.Ordinal, OpsEvidenceLabels.Format(e.Ordinal), e.Source, e.Title, e.Status, Link(e.Link))).ToList(),
            events));
    }

    private static async Task<IResult> EvidenceAsync(Guid id, int ordinal, PhotoDbContext db, CancellationToken ct)
    {
        var evidence = await db.OpsEvidence.AsNoTracking().SingleOrDefaultAsync(e => e.ReviewId == id && e.Ordinal == ordinal, ct);
        return evidence is null
            ? TypedResults.NotFound()
            : TypedResults.Ok(new OpsEvidenceDetail(evidence.Ordinal, OpsEvidenceLabels.Format(evidence.Ordinal), evidence.Source, evidence.Title, evidence.Status, Link(evidence.Link), evidence.Detail, evidence.CreatedAt));
    }

    /// <summary>
    /// Starts a review. Nothing is recorded here: the worker records the review (and counts it against the daily limit)
    /// when it starts, so a failed start leaves nothing behind. One review runs at a time.
    /// </summary>
    private static async Task<IResult> StartReviewAsync(HttpContext http, PhotoWorkflowClient workflows, IOptions<OpsWebOptions> options, AuditLog audit)
    {
        if (!options.Value.Enabled)
        {
            return NotSetUp();
        }

        var id = Guid.CreateVersion7();
        try
        {
            // Not tied to this request, as every start (PhotoWorkflowClient).
            await workflows.StartOpsReviewAsync(id, http.User.Login());
        }
        catch (WorkflowAlreadyStartedException)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "A review is already running.");
        }
        catch (Exception ex) when (TemporalUnavailable.Matches(ex))
        {
            return TemporalUnavailable.Problem();
        }

        await audit.WriteAsync("ops.review.start", id.ToString(), null);
        return TypedResults.Accepted($"/api/ops/reviews/{id}", new OpsReviewStarted(id));
    }

    private static async Task<IResult> StartSecondOpinionAsync(Guid id, HttpContext http, PhotoDbContext db, PhotoWorkflowClient workflows, IOptions<OpsWebOptions> options, AuditLog audit, CancellationToken ct)
    {
        if (!options.Value.Enabled)
        {
            return NotSetUp();
        }

        var review = await db.OpsReviews.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct);
        if (review is null)
        {
            return TypedResults.NotFound();
        }

        // Only reject reviews that have not completed or already have a completed second opinion; if the database still
        // shows Running from an unfinalized run, Temporal's per-review workflow ID enforces single-flight.
        if (review.Status != OpsReviewStatus.Completed || review.SecondOpinionState == OpsSecondOpinionState.Completed)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "A second opinion can be asked for once a review has completed, and only once.");
        }

        try
        {
            await workflows.StartOpsSecondOpinionAsync(id, http.User.Login());
        }
        catch (WorkflowAlreadyStartedException)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "Claude is already reviewing this review.");
        }
        catch (Exception ex) when (TemporalUnavailable.Matches(ex))
        {
            return TemporalUnavailable.Problem();
        }

        await audit.WriteAsync("ops.second_opinion.start", id.ToString(), null);
        return TypedResults.Accepted($"/api/ops/reviews/{id}");
    }

    private static async Task<IResult> DrillsAsync(PhotoDbContext db, TimeProvider time, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var recent = await db.OpsFaultDrills.AsNoTracking().OrderByDescending(d => d.StartedAt).Take(10).ToListAsync(ct);
        var active = recent.FirstOrDefault(d => IsActive(d, now));
        return TypedResults.Ok(new OpsDrills(
            FaultScenarios.All.Select(s => new OpsScenarioView(s.Scenario, s.Title, s.Description)).ToList(),
            active is null ? null : Drill(active, now),
            recent.Select(d => Drill(d, now)).ToList(),
            FaultScenarios.MinMinutes,
            FaultScenarios.MaxMinutes,
            FaultScenarios.DefaultMinutes));
    }

    /// <summary>Starts a fault drill: the canary misbehaves until it ends by itself or is stopped. One drill at a time.</summary>
    private static async Task<IResult> StartDrillAsync(StartDrillRequest request, HttpContext http, PhotoDbContext db, CanaryState canary, IOptions<OpsWebOptions> options, AuditLog audit, TimeProvider time, CancellationToken ct)
    {
        if (!options.Value.Enabled)
        {
            return NotSetUp();
        }

        if (!Enum.IsDefined(request.Scenario) || request.Minutes < FaultScenarios.MinMinutes || request.Minutes > FaultScenarios.MaxMinutes)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["minutes"] = [$"A drill lasts {FaultScenarios.MinMinutes} to {FaultScenarios.MaxMinutes} minutes."],
            });
        }

        var now = time.GetUtcNow();
        var drill = new OpsFaultDrill
        {
            Id = Guid.CreateVersion7(),
            Scenario = request.Scenario,
            StartedBy = http.User.Login(),
            StartedAt = now,
            EndsAt = now.AddMinutes(request.Minutes),
        };
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({DrillLock})", ct);
            if (await ActiveDrillAsync(db, now, ct) is not null)
            {
                return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "A drill is already running. Stop it first.");
            }

            db.OpsFaultDrills.Add(drill);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }

        canary.Invalidate();
        await audit.WriteAsync("ops.drill.start", drill.Id.ToString(), new { scenario = drill.Scenario.ToString(), minutes = request.Minutes });
        return TypedResults.Created($"/api/ops/drills/{drill.Id}", Drill(drill, now));
    }

    private static async Task<IResult> StopDrillAsync(Guid id, HttpContext http, PhotoDbContext db, CanaryState canary, AuditLog audit, TimeProvider time, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var login = http.User.Login();
        var stopped = await db.OpsFaultDrills
            .Where(d => d.Id == id && d.StoppedAt == null && d.EndsAt > now)
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.StoppedAt, now).SetProperty(d => d.StoppedBy, login), ct);
        if (stopped == 0)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "The drill is not running.");
        }

        canary.Invalidate();
        await audit.WriteAsync("ops.drill.stop", id.ToString(), null);
        return TypedResults.NoContent();
    }

    private static ProblemHttpResult NotSetUp() =>
        TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "The operations agent is not set up. See \"Operations agent\" in docs/operations.md.");

    private static bool IsActive(OpsFaultDrill drill, DateTimeOffset now) => drill.StoppedAt is null && drill.StartedAt <= now && drill.EndsAt > now;

    private static OpsDrillView Drill(OpsFaultDrill drill, DateTimeOffset now) => new(
        drill.Id,
        drill.Scenario,
        FaultScenarios.Describe(drill.Scenario).Title,
        drill.StartedBy,
        drill.StartedAt,
        drill.EndsAt,
        drill.StoppedAt,
        drill.StoppedBy,
        IsActive(drill, now));

    private static Task<OpsFaultDrill?> ActiveDrillAsync(PhotoDbContext db, DateTimeOffset now, CancellationToken ct) =>
        db.OpsFaultDrills.AsNoTracking()
            .Where(d => d.StoppedAt == null && d.StartedAt <= now && d.EndsAt > now)
            .OrderByDescending(d => d.StartedAt)
            .FirstOrDefaultAsync(ct);

    private static async Task<List<OpsReviewSummary>> SummariesAsync(PhotoDbContext db, List<OpsReview> reviews, CancellationToken ct)
    {
        if (reviews.Count == 0)
        {
            return [];
        }

        var ids = reviews.Select(r => r.Id).ToList();
        // OpsSeverity is stored as a string ("Info", "Warning", "Critical"); SQL MAX would order alphabetically
        // ("Warning" > "Info" > "Critical"), so compute counts and highest severity in memory using enum order.
        var rows = await db.OpsFindings.AsNoTracking()
            .Where(f => ids.Contains(f.ReviewId) && f.Agent == OpsAgent.Gemini)
            .Select(f => new { f.ReviewId, f.Severity })
            .ToListAsync(ct);
        var findings = rows
            .GroupBy(f => f.ReviewId)
            .ToDictionary(g => g.Key, g => (Count: g.Count(), Highest: g.Max(f => f.Severity)));
        return reviews.Select(r =>
        {
            var hasFindings = findings.TryGetValue(r.Id, out var counted);
            return new OpsReviewSummary(
                r.Id,
                r.RequestedBy,
                r.Status,
                r.Stage,
                r.StartedAt,
                r.CompletedAt,
                r.Verdict,
                r.Summary,
                hasFindings ? counted.Count : 0,
                hasFindings ? counted.Highest : null,
                r.FaultScenario,
                r.FaultDetected,
                r.SecondOpinionState,
                r.SecondOpinionVerdict,
                r.SecondOpinionFaultDetected,
                r.CostUsd + r.SecondOpinionCostUsd);
        }).ToList();
    }

    private static async Task<OpsScoreboard> ScoreboardAsync(PhotoDbContext db, CancellationToken ct)
    {
        var scored = db.OpsReviews.AsNoTracking().Where(r => r.FaultScenario != null && r.FaultDetected != null);
        var secondOpinions = db.OpsReviews.AsNoTracking().Where(r => r.FaultScenario != null && r.SecondOpinionFaultDetected != null);
        var quiet = db.OpsReviews.AsNoTracking().Where(r => r.FaultScenario == null && r.Verdict != null);
        return new OpsScoreboard(
            await scored.CountAsync(ct),
            await scored.CountAsync(r => r.FaultDetected == true, ct),
            await secondOpinions.CountAsync(ct),
            await secondOpinions.CountAsync(r => r.SecondOpinionFaultDetected == true, ct),
            await quiet.CountAsync(ct),
            await quiet.CountAsync(r => r.Verdict != OpsVerdict.Healthy, ct));
    }

    // Tiles are stored by the workers as {"key": {"order", "label", "value", "level", "detail"}}; anything malformed is skipped.
    private static List<OpsSignalView> Signals(string json)
    {
        var signals = new List<OpsSignalView>();
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return signals;
            }

            foreach (var property in document.RootElement.EnumerateObject())
            {
                var value = property.Value;
                if (value.ValueKind == JsonValueKind.Object
                    && value.TryGetProperty("order", out var order) && order.TryGetInt32(out var position)
                    && value.TryGetProperty("label", out var label) && label.ValueKind == JsonValueKind.String
                    && value.TryGetProperty("value", out var shown) && shown.ValueKind == JsonValueKind.String
                    && value.TryGetProperty("level", out var level) && Enum.TryParse<OpsSignalLevel>(level.GetString(), out var parsed))
                {
                    var detail = value.TryGetProperty("detail", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null;
                    signals.Add(new OpsSignalView(property.Name, position, label.GetString()!, shown.GetString()!, parsed, detail));
                }
            }
        }
        catch (JsonException)
        {
            return [];
        }

        return signals.OrderBy(s => s.Order).ToList();
    }

    private static bool HasValidCanaryToken(HttpContext http, string? expected, IHostEnvironment environment)
    {
        if (string.IsNullOrWhiteSpace(expected))
        {
            return environment.IsDevelopment();
        }

        if (!http.Request.Headers.TryGetValue(OpsCanary.HeaderName, out var values) || values.Count != 1)
        {
            return false;
        }

        var provided = values[0];
        if (string.IsNullOrEmpty(provided))
        {
            return false;
        }

        // Compare SHA-256 digests so constant-time comparison does not depend on token length.
        Span<byte> providedHash = stackalloc byte[32];
        Span<byte> expectedHash = stackalloc byte[32];
        SHA256.HashData(Encoding.UTF8.GetBytes(provided), providedHash);
        SHA256.HashData(Encoding.UTF8.GetBytes(expected), expectedHash);
        return CryptographicOperations.FixedTimeEquals(providedHash, expectedHash);
    }

    private static Uri? Link(string? link) =>
        link is not null
        && Uri.TryCreate(link, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && uri.IsDefaultPort
        && uri.Host is "portal.azure.com" or "cloud.temporal.io"
            ? uri
            : null;

    [LoggerMessage(Level = LogLevel.Error, Message = "Canary check failed: the upstream check is unavailable")]
    private static partial void LogUpstreamUnavailable(ILogger logger);
}
