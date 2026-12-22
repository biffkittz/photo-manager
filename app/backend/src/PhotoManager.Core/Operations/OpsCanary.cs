namespace PhotoManager.Core.Operations;

/// <summary>Shared constants for the operations agent's canary endpoint (docs/adr/0016-operations-agent.md).</summary>
public static class OpsCanary
{
    /// <summary>HTTP request header carrying the shared canary token between the worker and the web tier.</summary>
    public const string HeaderName = "X-Canary-Token";
}
