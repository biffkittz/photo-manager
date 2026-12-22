using PhotoManager.Core.Operations;

namespace PhotoManager.Worker.Operations;

/// <summary>
/// One of the operations agent's models. A call takes the conversation so far (in the model's own JSON format, stored
/// between activities), adds the new input, makes exactly one model request (the SDK's own retries are off: Temporal
/// retries the activity), and returns the conversation with the answer added.
/// </summary>
public interface IOpsModel
{
    /// <summary>Gets which model this is.</summary>
    OpsAgent Agent { get; }

    /// <summary>Gets the model id.</summary>
    string ModelId { get; }

    /// <summary>Makes one model call.</summary>
    /// <param name="request">The conversation and the new input.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The answer and the updated conversation.</returns>
    /// <exception cref="OpsModelException">The call failed (transient or not).</exception>
    Task<OpsModelTurn> TurnAsync(OpsModelRequest request, CancellationToken cancellationToken);
}
