namespace PhotoManager.Core.Operations;

/// <summary>
/// The fault drills an admin can run (docs/adr/0016-operations-agent.md): what each one does, how long it may last, and
/// how a review is scored against it. The agent is never told a drill is running; a review is scored afterwards by
/// whether any of its warning or critical findings names the symptom.
/// </summary>
public static class FaultScenarios
{
    /// <summary>The shortest drill, in minutes.</summary>
    public const int MinMinutes = 5;

    /// <summary>The longest drill, in minutes (a drill also ends by itself, so a forgotten one cannot run on).</summary>
    public const int MaxMinutes = 60;

    /// <summary>The default length, in minutes: telemetry reaches Log Analytics within about five minutes, which leaves time to run a review.</summary>
    public const int DefaultMinutes = 30;

    /// <summary>Gets every scenario with its description, in the order the Operations page lists them.</summary>
    public static IReadOnlyList<FaultScenarioInfo> All { get; } =
    [
        new(
            FaultScenario.CanaryErrors,
            "Canary errors",
            "The canary endpoint answers 503 Service Unavailable to every request.",
            ["canary"]),
        new(
            FaultScenario.CanarySlow,
            "Slow canary",
            "The canary endpoint takes 4 to 8 seconds to answer.",
            ["canary"]),
        new(
            FaultScenario.CanaryExceptions,
            "Canary exceptions",
            "The canary endpoint throws an unhandled exception (HTTP 500), recorded in Application Insights.",
            ["canary"]),
        new(
            FaultScenario.CanaryWorkflowFailures,
            "Failing canary workflow",
            "A canary workflow starts every minute and fails.",
            ["canary"]),
    ];

    /// <summary>Gets the description of a scenario.</summary>
    /// <param name="scenario">The scenario.</param>
    /// <returns>Its catalog entry.</returns>
    public static FaultScenarioInfo Describe(FaultScenario scenario) => All.Single(s => s.Scenario == scenario);

    /// <summary>
    /// Whether a review found the drill's symptom: one of its warning or critical findings mentions it. Informational
    /// findings do not count, nor do findings dropped for citing no evidence (they never reach this method).
    /// </summary>
    /// <param name="scenario">The drill that was running when the review started.</param>
    /// <param name="findings">The review's findings: severity and the text they were given (title, component, hypothesis).</param>
    /// <returns>True when the drill was detected.</returns>
    public static bool IsDetected(FaultScenario scenario, IEnumerable<(OpsSeverity Severity, string Text)> findings)
    {
        ArgumentNullException.ThrowIfNull(findings);
        var keywords = Describe(scenario).Keywords;
        return findings.Any(f => f.Severity >= OpsSeverity.Warning
            && keywords.Any(k => f.Text.Contains(k, StringComparison.OrdinalIgnoreCase)));
    }
}
