namespace PhotoManager.Worker.Operations;

/// <summary>
/// A telemetry source (Log Analytics, Azure Resource Manager, Temporal) could not be read. Transient failures (throttling,
/// server errors, timeouts) are retried; others (forbidden, a table that does not exist yet) become evidence marked
/// unavailable, which the models are told about.
/// </summary>
public sealed class OpsSourceException : Exception
{
    /// <summary>Initializes a new instance of the <see cref="OpsSourceException"/> class.</summary>
    public OpsSourceException()
    {
    }

    /// <summary>Initializes a new instance of the <see cref="OpsSourceException"/> class.</summary>
    /// <param name="message">What failed, in our words (with the service's short error code at most).</param>
    public OpsSourceException(string message)
        : base(message)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="OpsSourceException"/> class.</summary>
    /// <param name="message">What failed.</param>
    /// <param name="innerException">The cause.</param>
    public OpsSourceException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="OpsSourceException"/> class.</summary>
    /// <param name="message">What failed.</param>
    /// <param name="transient">Whether trying again later may succeed.</param>
    public OpsSourceException(string message, bool transient)
        : base(message) => Transient = transient;

    /// <summary>Initializes a new instance of the <see cref="OpsSourceException"/> class.</summary>
    /// <param name="message">What failed.</param>
    /// <param name="innerException">The cause.</param>
    /// <param name="transient">Whether trying again later may succeed.</param>
    public OpsSourceException(string message, Exception innerException, bool transient)
        : base(message, innerException) => Transient = transient;

    /// <summary>Gets a value indicating whether trying again later may succeed.</summary>
    public bool Transient { get; }
}
