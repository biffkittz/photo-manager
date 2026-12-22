using System.Globalization;
using System.Text;
using System.Text.Json;

namespace PhotoManager.Core.Operations;

/// <summary>
/// Turns a model's JSON report into validated findings (docs/adr/0016-operations-agent.md). Everything a model writes is
/// untrusted: its text may echo log lines an attacker wrote. So every string is redacted, stripped of control characters
/// and cut to a fixed length; a finding must cite at least one piece of evidence this review actually has, or it is
/// dropped; and the overall verdict is never milder than the most severe finding left. Nothing a model writes becomes a
/// link: the Operations page builds links only from the evidence records the workers wrote.
/// </summary>
public static class OpsReportParser
{
    /// <summary>The most findings kept from a report.</summary>
    public const int MaxFindings = 10;

    /// <summary>The most additional findings kept from a second opinion.</summary>
    public const int MaxAdditionalFindings = 5;

    private const int MaxEvidencePerFinding = 8;
    private const int MaxNextActions = 5;
    private const int MaxTitle = 120;
    private const int MaxComponent = 60;
    private const int MaxHypothesis = 1200;
    private const int MaxAction = 300;
    private const int MaxSummary = 800;
    private const int MaxComment = 600;

    /// <summary>
    /// JSON Schema of Gemini's report (structured output). Only keywords both models' structured outputs accept are used;
    /// lengths and counts are enforced here instead.
    /// </summary>
    public static string ReportSchema { get; } = $$"""
        {
          "type": "object",
          "properties": {
            "overall": { "type": "string", "enum": ["healthy", "degraded", "unhealthy"], "description": "unhealthy: people are affected now or data is at risk; degraded: something is degraded or trending towards a problem; healthy: nothing needs attention." },
            "summary": { "type": "string", "description": "Two or three sentences for the site's admins." },
            "findings": { "type": "array", "items": {{FindingSchema}}, "description": "Most severe first; an empty array when nothing needs attention." }
          },
          "required": ["overall", "summary", "findings"],
          "additionalProperties": false
        }
        """;

    /// <summary>JSON Schema of Claude's second opinion (structured output).</summary>
    public static string SecondOpinionSchema { get; } = $$"""
        {
          "type": "object",
          "properties": {
            "overall": { "type": "string", "enum": ["healthy", "degraded", "unhealthy"], "description": "Your own overall verdict." },
            "summary": { "type": "string", "description": "Two or three sentences: where you agree with the first review and where you do not." },
            "reviews": {
              "type": "array",
              "description": "One entry per finding of the first review, by its number.",
              "items": {
                "type": "object",
                "properties": {
                  "finding": { "type": "integer", "description": "The finding's number in the first review." },
                  "verdict": { "type": "string", "enum": ["agree", "disagree", "uncertain"] },
                  "comment": { "type": "string", "description": "One or two sentences citing evidence labels." }
                },
                "required": ["finding", "verdict", "comment"],
                "additionalProperties": false
              }
            },
            "additionalFindings": { "type": "array", "items": {{FindingSchema}}, "description": "Problems the evidence supports that the first review missed; usually empty." }
          },
          "required": ["overall", "summary", "reviews", "additionalFindings"],
          "additionalProperties": false
        }
        """;

    private static string FindingSchema => """
        {
          "type": "object",
          "properties": {
            "severity": { "type": "string", "enum": ["info", "warning", "critical"] },
            "title": { "type": "string", "description": "One line." },
            "component": { "type": "string", "description": "web, worker, database, temporal, archive, key-vault, storage, network or azure." },
            "hypothesis": { "type": "string", "description": "The most likely root cause, and what supports it." },
            "evidence": { "type": "array", "items": { "type": "string" }, "description": "Labels of the evidence that supports the finding, such as E3." },
            "nextActions": { "type": "array", "items": { "type": "string" }, "description": "What an admin should check or do next." }
          },
          "required": ["severity", "title", "component", "hypothesis", "evidence", "nextActions"],
          "additionalProperties": false
        }
        """;

    /// <summary>Parses and validates Gemini's report.</summary>
    /// <param name="json">The model's answer.</param>
    /// <param name="evidence">Ordinals of the evidence this review has.</param>
    /// <returns>The validated report.</returns>
    /// <exception cref="OpsReportInvalidException">The answer is not JSON or has no valid overall verdict.</exception>
    public static OpsReport ParseReport(string json, IReadOnlySet<int> evidence)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        using var document = Parse(json);
        var root = document.RootElement;
        var overall = Verdict(root);
        var (findings, dropped) = Findings(root, "findings", evidence, MaxFindings);
        return new OpsReport(AtLeast(overall, findings), Clean(String(root, "summary"), MaxSummary, singleLine: false), findings, dropped);
    }

    /// <summary>Parses and validates Claude's second opinion.</summary>
    /// <param name="json">The model's answer.</param>
    /// <param name="evidence">Ordinals of the evidence this review has.</param>
    /// <param name="findingCount">How many findings the first review has (numbered from 1).</param>
    /// <param name="reviewedSeverities">Optional severities of the first review's findings (1-indexed), so findings Claude agrees with also bound its overall verdict.</param>
    /// <returns>The validated second opinion.</returns>
    /// <exception cref="OpsReportInvalidException">The answer is not JSON or has no valid overall verdict.</exception>
    public static OpsSecondOpinion ParseSecondOpinion(string json, IReadOnlySet<int> evidence, int findingCount, IReadOnlyList<OpsSeverity>? reviewedSeverities = null)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        using var document = Parse(json);
        var root = document.RootElement;
        var overall = Verdict(root);
        var reviews = new List<OpsFindingReview>();
        if (root.TryGetProperty("reviews", out var items) && items.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in items.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Object
                    && item.TryGetProperty("finding", out var number)
                    && number.ValueKind == JsonValueKind.Number
                    && number.TryGetInt32(out var finding)
                    && finding >= 1 && finding <= findingCount
                    && reviews.All(r => r.Finding != finding)
                    && TryEnum(String(item, "verdict"), out OpsAgreement verdict))
                {
                    reviews.Add(new OpsFindingReview(finding, verdict, Clean(String(item, "comment"), MaxComment, singleLine: false)));
                }
            }
        }

        var (additional, dropped) = Findings(root, "additionalFindings", evidence, MaxAdditionalFindings);
        var severities = additional.Select(f => f.Severity).ToList();
        if (reviewedSeverities is not null)
        {
            foreach (var review in reviews)
            {
                if (review.Verdict == OpsAgreement.Agree && review.Finding <= reviewedSeverities.Count)
                {
                    severities.Add(reviewedSeverities[review.Finding - 1]);
                }
            }
        }

        return new OpsSecondOpinion(
            AtLeast(overall, severities),
            Clean(String(root, "summary"), MaxSummary, singleLine: false),
            reviews.OrderBy(r => r.Finding).ToList(),
            additional,
            dropped);
    }

    /// <summary>Cleans one piece of model or log text for display: redacted, without control characters, cut to a length.</summary>
    /// <param name="text">The text.</param>
    /// <param name="maxLength">The longest result.</param>
    /// <param name="singleLine">True to fold line breaks and runs of white space into single spaces.</param>
    /// <returns>The cleaned text.</returns>
    public static string Clean(string? text, int maxLength, bool singleLine)
    {
        var redacted = OpsRedactor.Redact(text);
        var builder = new StringBuilder(redacted.Length);
        var lastWasSpace = false;
        foreach (var c in redacted)
        {
            var space = singleLine ? char.IsWhiteSpace(c) : c is ' ' or '\t';
            if (space)
            {
                if (!lastWasSpace)
                {
                    builder.Append(' ');
                }

                lastWasSpace = true;
                continue;
            }

            builder.Append(c);
            lastWasSpace = false;
        }

        var result = builder.ToString().Trim();
        return result.Length <= maxLength ? result : string.Concat(result.AsSpan(0, maxLength - 1).TrimEnd(), "…");
    }

    private static JsonDocument Parse(string json)
    {
        var text = (json ?? string.Empty).Trim();

        // Tolerate a Markdown code fence around the JSON.
        if (text.StartsWith("```", StringComparison.Ordinal))
        {
            var firstLine = text.IndexOf('\n', StringComparison.Ordinal);
            var lastFence = text.LastIndexOf("```", StringComparison.Ordinal);
            if (firstLine > 0 && lastFence > firstLine)
            {
                text = text[(firstLine + 1)..lastFence].Trim();
            }
        }

        try
        {
            var document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 16 });
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                document.Dispose();
                throw new OpsReportInvalidException("The report is not a JSON object.");
            }

            return document;
        }
        catch (JsonException ex)
        {
            throw new OpsReportInvalidException("The report is not valid JSON.", ex);
        }
    }

    private static OpsVerdict Verdict(JsonElement root) =>
        TryEnum(String(root, "overall"), out OpsVerdict verdict)
            ? verdict
            : throw new OpsReportInvalidException("The report has no valid overall verdict.");

    // The verdict is never milder than the findings: a critical finding means unhealthy, a warning at least degraded.
    private static OpsVerdict AtLeast(OpsVerdict overall, List<OpsReportFinding> findings) =>
        AtLeast(overall, findings.Select(f => f.Severity).ToList());

    private static OpsVerdict AtLeast(OpsVerdict overall, List<OpsSeverity> severities)
    {
        var highest = severities.Count == 0 ? OpsSeverity.Info : severities.Max();
        var implied = highest switch
        {
            OpsSeverity.Critical => OpsVerdict.Unhealthy,
            OpsSeverity.Warning => OpsVerdict.Degraded,
            _ => OpsVerdict.Healthy,
        };
        return (OpsVerdict)Math.Max((int)overall, (int)implied);
    }

    private static (List<OpsReportFinding> Findings, int Dropped) Findings(JsonElement root, string property, IReadOnlySet<int> evidence, int max)
    {
        var findings = new List<OpsReportFinding>();
        var dropped = 0;
        if (!root.TryGetProperty(property, out var items) || items.ValueKind != JsonValueKind.Array)
        {
            return (findings, dropped);
        }

        foreach (var item in items.EnumerateArray())
        {
            var finding = item.ValueKind == JsonValueKind.Object ? Finding(item, evidence) : null;
            if (finding is null)
            {
                dropped++;
                continue;
            }

            findings.Add(finding);
        }

        // Most severe first (preserving model order within a severity), then cap so low-severity filler cannot crowd out critical findings.
        var ordered = findings.Select((f, i) => (f, i)).OrderByDescending(x => x.f.Severity).ThenBy(x => x.i).Select(x => x.f).ToList();
        if (ordered.Count > max)
        {
            dropped += ordered.Count - max;
            ordered.RemoveRange(max, ordered.Count - max);
        }

        return (ordered, dropped);
    }

    private static OpsReportFinding? Finding(JsonElement item, IReadOnlySet<int> evidence)
    {
        if (!TryEnum(String(item, "severity"), out OpsSeverity severity))
        {
            return null;
        }

        var title = Clean(String(item, "title"), MaxTitle, singleLine: true);
        if (title.Length == 0)
        {
            return null;
        }

        var cited = new List<int>();
        foreach (var label in Strings(item, "evidence"))
        {
            if (OpsEvidenceLabels.TryParse(label, out var ordinal) && evidence.Contains(ordinal) && !cited.Contains(ordinal))
            {
                cited.Add(ordinal);
            }
        }

        // Grounding: a finding that cites nothing this review collected is not kept, whatever it says.
        if (cited.Count == 0)
        {
            return null;
        }

        var actions = Strings(item, "nextActions")
            .Select(a => Clean(a, MaxAction, singleLine: true))
            .Where(a => a.Length > 0)
            .Take(MaxNextActions)
            .ToList();
        return new OpsReportFinding(
            severity,
            title,
            Clean(String(item, "component"), MaxComponent, singleLine: true).ToLowerInvariant(),
            Clean(String(item, "hypothesis"), MaxHypothesis, singleLine: false),
            cited.Take(MaxEvidencePerFinding).ToList(),
            actions);
    }

    private static string? String(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static IEnumerable<string> Strings(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value) || value.ValueKind != JsonValueKind.Array)
        {
            yield break;
        }

        foreach (var item in value.EnumerateArray().Take(20))
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                yield return item.GetString() ?? string.Empty;
            }
        }
    }

    private static bool TryEnum<TEnum>(string? value, out TEnum result)
        where TEnum : struct, Enum
    {
        result = default;
        var text = value?.Trim();
        return !string.IsNullOrEmpty(text)
            && text.All(char.IsAsciiLetter)
            && Enum.TryParse(text, ignoreCase: true, out result)
            && Enum.IsDefined(result)
            && string.Equals(result.ToString(), text, StringComparison.OrdinalIgnoreCase)
            && !int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out _);
    }
}
