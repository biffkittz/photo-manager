namespace PhotoManager.Core.Operations;

// Persisted as a string (see PhotoDbContext): renaming a member is a breaking change; adding is safe.
/// <summary>
/// A fault an admin can inject to test the operations agent (docs/adr/0016-operations-agent.md). Every scenario acts on
/// the canary only (<c>GET /api/ops/canary</c>, called every minute by the workers, and the canary workflow), never on a
/// path the family uses.
/// </summary>
public enum FaultScenario
{
    /// <summary>The canary endpoint answers 503.</summary>
    CanaryErrors,

    /// <summary>The canary endpoint answers after several seconds.</summary>
    CanarySlow,

    /// <summary>The canary endpoint throws an unhandled exception (500, recorded as an exception).</summary>
    CanaryExceptions,

    /// <summary>The canary workflow fails every minute.</summary>
    CanaryWorkflowFailures,
}
