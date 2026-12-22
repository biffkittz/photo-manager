namespace PhotoManager.Core.Operations;

/// <summary>
/// Token and cost arithmetic for the operations agent. A review's input tokens are capped (each model call resends the
/// conversation so far, so input dominates the cost); the cap is checked before every call, leaving room for the
/// report, which needs one more call of about the same size as the last.
/// </summary>
public static class OpsBudget
{
    /// <summary>
    /// Whether another analysis turn fits the budget: the input used so far, plus the next turn and the report (each
    /// estimated at the size of the last turn's input), stays within it.
    /// </summary>
    /// <param name="inputTokensUsed">Input tokens of the calls made so far.</param>
    /// <param name="lastTurnInputTokens">Input tokens of the last call (0 before the first).</param>
    /// <param name="budget">The review's input token budget.</param>
    /// <returns>True when the turn may be taken.</returns>
    public static bool CanTakeTurn(long inputTokensUsed, long lastTurnInputTokens, long budget) =>
        inputTokensUsed < budget && inputTokensUsed + (2 * lastTurnInputTokens) <= budget;

    /// <summary>Estimates what calls cost in US dollars from their token counts and per-million-token prices.</summary>
    /// <param name="inputTokens">Input tokens.</param>
    /// <param name="outputTokens">Output tokens (thinking included).</param>
    /// <param name="inputPricePerMillion">Price per million input tokens.</param>
    /// <param name="outputPricePerMillion">Price per million output tokens.</param>
    /// <returns>The estimate, rounded to a hundredth of a cent.</returns>
    public static decimal EstimateCost(long inputTokens, long outputTokens, decimal inputPricePerMillion, decimal outputPricePerMillion) =>
        Math.Round(((inputTokens * inputPricePerMillion) + (outputTokens * outputPricePerMillion)) / 1_000_000m, 4);
}
