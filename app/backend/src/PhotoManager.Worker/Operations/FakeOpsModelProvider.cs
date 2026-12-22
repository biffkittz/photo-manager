using PhotoManager.Core.Operations;

namespace PhotoManager.Worker.Operations;

/// <summary>The development stand-ins (<c>Ops:UseFake</c>).</summary>
public sealed class FakeOpsModelProvider : IOpsModelProvider
{
    private readonly FakeOpsModel _gemini = new(OpsAgent.Gemini);
    private readonly FakeOpsModel _claude = new(OpsAgent.Claude);

    /// <inheritdoc />
    public IOpsModel For(OpsAgent agent) => agent == OpsAgent.Gemini ? _gemini : _claude;
}
