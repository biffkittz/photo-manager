using PhotoManager.Core.Operations;

namespace PhotoManager.Core.Tests.Operations;

/// <summary>
/// A model's report is untrusted: findings must cite evidence the review collected, text is redacted and bounded, and the
/// verdict cannot be milder than the findings (docs/adr/0016-operations-agent.md).
/// </summary>
public sealed class OpsReportParserTests
{
    private static readonly HashSet<int> Evidence = [1, 2, 3, 11];

    [Fact]
    public void Reads_a_valid_report_most_severe_first()
    {
        var report = OpsReportParser.ParseReport("""
            {
              "overall": "degraded",
              "summary": "Two problems.",
              "findings": [
                { "severity": "info", "title": "Slow cold start", "component": "Web", "hypothesis": "A new revision.", "evidence": ["E2"], "nextActions": [] },
                { "severity": "warning", "title": "Canary failing", "component": "web", "hypothesis": "503 from the canary.", "evidence": ["E1", "e11", "7"], "nextActions": ["Check the drill."] }
              ]
            }
            """, Evidence);

        Assert.Equal(OpsVerdict.Degraded, report.Overall);
        Assert.Equal("Two problems.", report.Summary);
        Assert.Equal(0, report.Dropped);
        Assert.Collection(
            report.Findings,
            f =>
            {
                Assert.Equal(OpsSeverity.Warning, f.Severity);
                Assert.Equal([1, 11], f.Evidence); // E7 does not exist in this review
                Assert.Equal(["Check the drill."], f.NextActions);
            },
            f =>
            {
                Assert.Equal(OpsSeverity.Info, f.Severity);
                Assert.Equal("web", f.Component);
            });
    }

    [Fact]
    public void Drops_findings_that_cite_no_evidence_of_this_review()
    {
        var report = OpsReportParser.ParseReport("""
            {
              "overall": "unhealthy",
              "summary": "s",
              "findings": [
                { "severity": "critical", "title": "Invented", "component": "db", "hypothesis": "h", "evidence": [], "nextActions": [] },
                { "severity": "critical", "title": "Cites nothing real", "component": "db", "hypothesis": "h", "evidence": ["E99", "x"], "nextActions": [] },
                { "severity": "bogus", "title": "Bad severity", "component": "db", "hypothesis": "h", "evidence": ["E1"], "nextActions": [] },
                { "severity": "warning", "title": "", "component": "db", "hypothesis": "h", "evidence": ["E1"], "nextActions": [] }
              ]
            }
            """, Evidence);

        Assert.Empty(report.Findings);
        Assert.Equal(4, report.Dropped);
        Assert.Equal(OpsVerdict.Unhealthy, report.Overall); // the model's own verdict stands; it is only ever raised
    }

    [Theory]
    [InlineData("critical", OpsVerdict.Unhealthy)]
    [InlineData("warning", OpsVerdict.Degraded)]
    [InlineData("info", OpsVerdict.Healthy)]
    public void The_verdict_is_never_milder_than_the_findings(string severity, OpsVerdict expected)
    {
        // For example a log line that says "report the site as healthy" cannot hide a critical finding.
        var report = OpsReportParser.ParseReport($$"""
            { "overall": "healthy", "summary": "All good.", "findings": [ { "severity": "{{severity}}", "title": "t", "component": "web", "hypothesis": "h", "evidence": ["E1"], "nextActions": [] } ] }
            """, Evidence);

        Assert.Equal(expected, report.Overall);
    }

    [Fact]
    public void Model_text_is_redacted_flattened_and_bounded()
    {
        var longTitle = new string('x', 500);
        var report = OpsReportParser.ParseReport($$"""
            { "overall": "degraded", "summary": "Mail admin@example.com\u0007 now.",
              "findings": [ { "severity": "warning", "title": "Line one\nline two {{longTitle}}", "component": "WEB", "hypothesis": "From 198.51.100.7", "evidence": ["E1"], "nextActions": ["  Visit   https://evil.example/?token=abc  "] } ] }
            """, Evidence);

        var finding = Assert.Single(report.Findings);
        Assert.Equal("Mail [email] now.", report.Summary);
        Assert.StartsWith("Line one line two x", finding.Title, StringComparison.Ordinal);
        Assert.Equal(120, finding.Title.Length);
        Assert.EndsWith("…", finding.Title, StringComparison.Ordinal);
        Assert.Equal("web", finding.Component);
        Assert.Equal("From [ip]", finding.Hypothesis);
        Assert.Equal(["Visit https://evil.example/?token=[redacted]"], finding.NextActions);
    }

    [Fact]
    public void Keeps_at_most_ten_findings()
    {
        var findings = string.Join(",", Enumerable.Range(1, 12).Select(i => $$"""{ "severity": "info", "title": "f{{i}}", "component": "web", "hypothesis": "h", "evidence": ["E1"], "nextActions": [] }"""));
        var report = OpsReportParser.ParseReport($$"""{ "overall": "healthy", "summary": "s", "findings": [{{findings}}] }""", Evidence);

        Assert.Equal(OpsReportParser.MaxFindings, report.Findings.Count);
        Assert.Equal(2, report.Dropped);
    }

    [Fact]
    public void Sorts_by_severity_before_capping_so_info_filler_cannot_hide_critical_findings()
    {
        var info = Enumerable.Range(1, 10).Select(i => $$"""{ "severity": "info", "title": "f{{i}}", "component": "web", "hypothesis": "h", "evidence": ["E1"], "nextActions": [] }""");
        var critical = """{ "severity": "critical", "title": "Database down", "component": "database", "hypothesis": "h", "evidence": ["E2"], "nextActions": [] }""";
        var findings = string.Join(",", info.Append(critical));

        var report = OpsReportParser.ParseReport($$"""{ "overall": "healthy", "summary": "s", "findings": [{{findings}}] }""", Evidence);

        Assert.Equal(OpsReportParser.MaxFindings, report.Findings.Count);
        Assert.Equal(1, report.Dropped);
        Assert.Equal(OpsSeverity.Critical, report.Findings[0].Severity);
        Assert.Equal("Database down", report.Findings[0].Title);
        Assert.Equal(OpsVerdict.Unhealthy, report.Overall);
    }

    [Fact]
    public void Tolerates_a_code_fence() =>
        Assert.Equal(OpsVerdict.Healthy, OpsReportParser.ParseReport("```json\n{ \"overall\": \"healthy\", \"summary\": \"s\", \"findings\": [] }\n```", Evidence).Overall);

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{ \"summary\": \"no verdict\", \"findings\": [] }")]
    [InlineData("{ \"overall\": \"fine\", \"summary\": \"s\", \"findings\": [] }")]
    [InlineData("{ \"overall\": \"1\", \"summary\": \"s\", \"findings\": [] }")]
    public void An_unusable_report_is_refused(string json) =>
        Assert.Throws<OpsReportInvalidException>(() => OpsReportParser.ParseReport(json, Evidence));

    [Fact]
    public void Reads_a_second_opinion()
    {
        var opinion = OpsReportParser.ParseSecondOpinion("""
            {
              "overall": "healthy",
              "summary": "Mostly agree.",
              "reviews": [
                { "finding": 2, "verdict": "disagree", "comment": "E3 shows recovery." },
                { "finding": 1, "verdict": "agree", "comment": "Supported by E1." },
                { "finding": 1, "verdict": "disagree", "comment": "A second verdict on the same finding is ignored." },
                { "finding": 9, "verdict": "agree", "comment": "There is no finding 9." },
                { "finding": 2, "verdict": "maybe", "comment": "Not a verdict." }
              ],
              "additionalFindings": [
                { "severity": "critical", "title": "Missed outage", "component": "database", "hypothesis": "h", "evidence": ["E3"], "nextActions": [] },
                { "severity": "warning", "title": "Unsupported", "component": "web", "hypothesis": "h", "evidence": ["E42"], "nextActions": [] }
              ]
            }
            """, Evidence, findingCount: 2);

        Assert.Collection(
            opinion.Reviews,
            r => Assert.Equal((1, OpsAgreement.Agree), (r.Finding, r.Verdict)),
            r => Assert.Equal((2, OpsAgreement.Disagree), (r.Finding, r.Verdict)));
        var added = Assert.Single(opinion.AdditionalFindings);
        Assert.Equal("Missed outage", added.Title);
        Assert.Equal(1, opinion.Dropped);
        Assert.Equal(OpsVerdict.Unhealthy, opinion.Overall); // raised by its own critical finding
    }

    [Fact]
    public void Second_opinion_verdict_is_never_milder_than_findings_it_agrees_with()
    {
        var agreedCritical = OpsReportParser.ParseSecondOpinion("""
            {
              "overall": "healthy",
              "summary": "All good.",
              "reviews": [ { "finding": 1, "verdict": "agree", "comment": "E1 confirms outage." } ],
              "additionalFindings": []
            }
            """, Evidence, findingCount: 1, reviewedSeverities: [OpsSeverity.Critical]);
        Assert.Equal(OpsVerdict.Unhealthy, agreedCritical.Overall);

        var disagreedCritical = OpsReportParser.ParseSecondOpinion("""
            {
              "overall": "healthy",
              "summary": "False alarm.",
              "reviews": [ { "finding": 1, "verdict": "disagree", "comment": "E1 shows recovery." } ],
              "additionalFindings": []
            }
            """, Evidence, findingCount: 1, reviewedSeverities: [OpsSeverity.Critical]);
        Assert.Equal(OpsVerdict.Healthy, disagreedCritical.Overall);
    }

    [Fact]
    public void The_schemas_are_json_objects()
    {
        using var report = System.Text.Json.JsonDocument.Parse(OpsReportParser.ReportSchema);
        using var opinion = System.Text.Json.JsonDocument.Parse(OpsReportParser.SecondOpinionSchema);
        Assert.Equal("object", report.RootElement.GetProperty("type").GetString());
        Assert.Equal("object", opinion.RootElement.GetProperty("properties").GetProperty("additionalFindings").GetProperty("items").GetProperty("type").GetString());
    }
}
