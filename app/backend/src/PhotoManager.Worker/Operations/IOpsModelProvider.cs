using PhotoManager.Core.Operations;

namespace PhotoManager.Worker.Operations;

/// <summary>Gives the activities the model for each agent role (real models, or the development fakes).</summary>
public interface IOpsModelProvider
{
    /// <summary>Gets the model of an agent.</summary>
    /// <param name="agent">The agent.</param>
    /// <returns>Its model.</returns>
    IOpsModel For(OpsAgent agent);
}
