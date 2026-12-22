namespace PhotoManager.Core.Operations;

/// <summary>A model's report could not be used: not JSON, or without a valid overall verdict.</summary>
public sealed class OpsReportInvalidException : Exception
{
    /// <summary>Initializes a new instance of the <see cref="OpsReportInvalidException"/> class.</summary>
    public OpsReportInvalidException()
    {
    }

    /// <summary>Initializes a new instance of the <see cref="OpsReportInvalidException"/> class.</summary>
    /// <param name="message">What is wrong (our own words; never the model's text).</param>
    public OpsReportInvalidException(string message)
        : base(message)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="OpsReportInvalidException"/> class.</summary>
    /// <param name="message">What is wrong (our own words; never the model's text).</param>
    /// <param name="innerException">The parse error.</param>
    public OpsReportInvalidException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
