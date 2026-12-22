using PhotoManager.Core.Operations;

namespace PhotoManager.Worker.Operations;

/// <summary>The real models: Gemini reviews, Claude gives second opinions.</summary>
/// <param name="gemini">Gemini.</param>
/// <param name="claude">Claude.</param>
public sealed class OpsModelProvider(GeminiOpsModel gemini, ClaudeOpsModel claude) : IOpsModelProvider
{
    /// <inheritdoc />
    public IOpsModel For(OpsAgent agent) => agent == OpsAgent.Gemini ? gemini : claude;
}
