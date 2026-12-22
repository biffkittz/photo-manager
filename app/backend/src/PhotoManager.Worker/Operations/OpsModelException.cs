namespace PhotoManager.Worker.Operations;

/// <summary>
/// A model call failed. Transient failures (rate limits, overload, timeouts, server errors) are retried by Temporal,
/// honouring the provider's Retry-After; others (bad request, authentication, a refusal) are not.
/// </summary>
public sealed class OpsModelException : Exception
{
    /// <summary>Initializes a new instance of the <see cref="OpsModelException"/> class.</summary>
    public OpsModelException()
    {
    }

    /// <summary>Initializes a new instance of the <see cref="OpsModelException"/> class.</summary>
    /// <param name="message">What failed, in our words (never the model's text).</param>
    public OpsModelException(string message)
        : base(message)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="OpsModelException"/> class.</summary>
    /// <param name="message">What failed.</param>
    /// <param name="innerException">The SDK's exception.</param>
    public OpsModelException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="OpsModelException"/> class.</summary>
    /// <param name="message">What failed.</param>
    /// <param name="transient">Whether trying again later may succeed.</param>
    /// <param name="innerException">The SDK's exception, if any.</param>
    /// <param name="retryAfter">How long the provider asked to wait, if it said.</param>
    public OpsModelException(string message, bool transient, Exception? innerException = null, TimeSpan? retryAfter = null)
        : base(message, innerException)
    {
        Transient = transient;
        RetryAfter = retryAfter;
    }

    /// <summary>Gets a value indicating whether trying again later may succeed.</summary>
    public bool Transient { get; }

    /// <summary>Gets how long the provider asked to wait before trying again.</summary>
    public TimeSpan? RetryAfter { get; }
}
