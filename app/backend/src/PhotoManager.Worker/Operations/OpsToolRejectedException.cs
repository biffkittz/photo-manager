namespace PhotoManager.Worker.Operations;

/// <summary>A tool call the workers refuse to run (unknown tool, invalid or unsafe arguments); the reason goes back to the model.</summary>
public sealed class OpsToolRejectedException : Exception
{
    /// <summary>Initializes a new instance of the <see cref="OpsToolRejectedException"/> class.</summary>
    public OpsToolRejectedException()
    {
    }

    /// <summary>Initializes a new instance of the <see cref="OpsToolRejectedException"/> class.</summary>
    /// <param name="message">Why the call was refused (our words).</param>
    public OpsToolRejectedException(string message)
        : base(message)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="OpsToolRejectedException"/> class.</summary>
    /// <param name="message">Why the call was refused.</param>
    /// <param name="innerException">The cause.</param>
    public OpsToolRejectedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
