using System.Text.Json;
using System.Text.Json.Nodes;
using PhotoManager.Core.Operations;

namespace PhotoManager.Worker.Operations;

/// <summary>
/// A scripted stand-in for Gemini and Claude (development only, <c>Ops:UseFake</c>): nothing leaves the machine. It asks
/// for one tool call, then reports what the sample telemetry shows: a warning when the canary is failing (a fault drill
/// is running), otherwise a healthy site. Claude's stand-in agrees with every finding.
/// </summary>
/// <param name="agent">The role it plays.</param>
public sealed class FakeOpsModel(OpsAgent agent) : IOpsModel
{
    private static readonly string[] FirstEvidence = ["E1"];
    private static readonly string[] CanaryActions = ["Open the failing requests in Application Insights.", "Check whether a fault drill is running."];

    /// <inheritdoc />
    public OpsAgent Agent => agent;

    /// <inheritdoc />
    public string ModelId => agent == OpsAgent.Gemini ? "fake-gemini" : "fake-claude";

    /// <inheritdoc />
    public Task<OpsModelTurn> TurnAsync(OpsModelRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var transcript = string.IsNullOrWhiteSpace(request.Transcript) ? new JsonArray() : JsonNode.Parse(request.Transcript)!.AsArray();
        var input = string.Concat(request.ToolResults.Select(r => r.Content)) + request.UserText;
        transcript.Add(input);
        var seen = string.Concat(transcript.Select(t => t?.GetValue<string>()));
        var calls = new List<OpsRequestedCall>();
        string text;
        if (request.ResponseSchema is not null)
        {
            text = agent == OpsAgent.Gemini ? Report(seen) : SecondOpinion(seen);
        }
        else if (request.AllowTools && transcript.Count == 1)
        {
            calls.Add(new OpsRequestedCall($"fake-{Guid.NewGuid():N}", "list_failed_requests", """{"app":"all","minutes":60}"""));
            text = string.Empty;
        }
        else
        {
            text = "I have what I need.";
        }

        transcript.Add(text);
        var tokens = (request.SystemPrompt.Length + seen.Length) / 4;
        return Task.FromResult(new OpsModelTurn(transcript.ToJsonString(), calls, text, tokens, text.Length / 4 + 50));
    }

    private static bool CanaryFailing(string seen) => seen.Contains("/api/ops/canary", StringComparison.Ordinal);

    private static string Report(string seen) => CanaryFailing(seen)
        ? JsonSerializer.Serialize(new
        {
            overall = "degraded",
            summary = "The canary endpoint is failing; everything else in the sample telemetry looks normal.",
            findings = new[]
            {
                new
                {
                    severity = "warning",
                    title = "GET /api/ops/canary is failing",
                    component = "web",
                    hypothesis = "Requests to the canary endpoint fail or are slow while the rest of the site answers normally, so the cause is specific to that endpoint.",
                    evidence = FirstEvidence,
                    nextActions = CanaryActions,
                },
            },
        })
        : JsonSerializer.Serialize(new
        {
            overall = "healthy",
            summary = "Sample telemetry (Ops:UseFake): no errors, restarts or failed workflows.",
            findings = new[]
            {
                new
                {
                    severity = "info",
                    title = "No problems in the sample telemetry",
                    component = "web",
                    hypothesis = "This is the development stand-in for Gemini; it reads sample data, not Azure.",
                    evidence = FirstEvidence,
                    nextActions = Array.Empty<string>(),
                },
            },
        });

    private static string SecondOpinion(string seen) => JsonSerializer.Serialize(new
    {
        overall = CanaryFailing(seen) ? "degraded" : "healthy",
        summary = "Development stand-in for Claude: agrees with the first review.",
        reviews = new[] { new { finding = 1, verdict = "agree", comment = "The cited evidence (E1) supports it." } },
        additionalFindings = Array.Empty<object>(),
    });
}
