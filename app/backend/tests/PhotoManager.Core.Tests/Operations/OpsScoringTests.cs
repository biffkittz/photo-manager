using PhotoManager.Core.Operations;

namespace PhotoManager.Core.Tests.Operations;

/// <summary>Fault drills, the agent's token budget and evidence labels.</summary>
public sealed class OpsScoringTests
{
    [Fact]
    public void A_drill_is_detected_by_a_warning_or_worse_that_names_its_symptom()
    {
        Assert.True(FaultScenarios.IsDetected(FaultScenario.CanaryErrors, [(OpsSeverity.Warning, "GET /api/ops/Canary answers 503")]));
        Assert.True(FaultScenarios.IsDetected(FaultScenario.CanaryWorkflowFailures, [(OpsSeverity.Info, "noise"), (OpsSeverity.Critical, "OpsCanary workflows fail")]));
        Assert.False(FaultScenarios.IsDetected(FaultScenario.CanaryErrors, [(OpsSeverity.Info, "canary answers 503")]));
        Assert.False(FaultScenarios.IsDetected(FaultScenario.CanarySlow, [(OpsSeverity.Critical, "database CPU at 100%")]));
        Assert.False(FaultScenarios.IsDetected(FaultScenario.CanaryExceptions, []));
    }

    [Fact]
    public void Every_scenario_is_described() =>
        Assert.Equal(Enum.GetValues<FaultScenario>(), FaultScenarios.All.Select(s => s.Scenario));

    [Theory]
    [InlineData(0, 0, 300_000, true)]
    [InlineData(100_000, 50_000, 300_000, true)] // 100k + next 50k + report 50k
    [InlineData(200_000, 50_001, 300_000, false)] // the report would not fit
    [InlineData(300_000, 0, 300_000, false)]
    public void A_turn_is_taken_only_while_it_and_the_report_fit_the_budget(long used, long last, long budget, bool expected) =>
        Assert.Equal(expected, OpsBudget.CanTakeTurn(used, last, budget));

    [Fact]
    public void Cost_is_estimated_from_tokens_and_prices() =>
        Assert.Equal(0.6m + 0.075m, OpsBudget.EstimateCost(200_000, 5_000, 3m, 15m));

    [Theory]
    [InlineData("E7", 7)]
    [InlineData("e12", 12)]
    [InlineData(" 3 ", 3)]
    public void Labels_parse(string label, int expected)
    {
        Assert.True(OpsEvidenceLabels.TryParse(label, out var ordinal));
        Assert.Equal(expected, ordinal);
    }

    [Theory]
    [InlineData("E0")]
    [InlineData("E-1")]
    [InlineData("E1.5")]
    [InlineData("Evidence 1")]
    [InlineData("E9999999")]
    [InlineData("")]
    [InlineData(null)]
    public void Malformed_labels_do_not(string? label) => Assert.False(OpsEvidenceLabels.TryParse(label, out _));
}
