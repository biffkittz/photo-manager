using System.Security.Cryptography;
using PhotoManager.Core.Crypto;
using PhotoManager.Infrastructure.Gemini;
using PhotoManager.Infrastructure.Imaging;
using PhotoManager.Infrastructure.Storage;
using PhotoManager.Worker.Operations;
using Temporalio.Activities;
using Temporalio.Exceptions;

namespace PhotoManager.Worker.Activities;

/// <summary>
/// Classification of activity failures. Permanent failures become non-retryable
/// <see cref="ApplicationFailureException"/>s with a stable error type, so Temporal stops retrying
/// immediately (Temporal best practice: put 4xx-style errors in NonRetryableErrorTypes). Everything else
/// (network, throttling, transient storage errors) is left alone and retried with backoff.
/// </summary>
internal static class ActivityErrors
{
    public const string UnsupportedImage = "UnsupportedImage";

    private const int MaxFailureMessageLength = 1000;

    private const string ArchiveMismatchMessage = "The archived original is not this photo's file. Admins can see it under Archive health on the Actions page.";
    public const string DecryptionFailed = "DecryptionFailed";
    public const string KeyUnavailable = "KeyUnavailable";
    public const string NotFound = "NotFound";
    public const string DescriptionRejected = "DescriptionRejected";
    public const string InvalidState = "InvalidState";
    public const string TooLarge = "TooLarge";

    /// <summary>A configured limit was reached (for example the daily download limit); the message says which.</summary>
    public const string LimitReached = "LimitReached";

    /// <summary>A v2 archive file that is not its photo's own (see <see cref="ArchiveFileMismatchException"/>).</summary>
    public const string ArchiveMismatch = "ArchiveMismatch";

    /// <summary>An operations review was not in a state that allows the step.</summary>
    public const string InvalidOpsState = "OpsInvalidState";

    /// <summary>A model refused an operations agent request (bad request, authentication, a refusal); retrying will not help.</summary>
    public const string ModelRejected = "OpsModelRejected";

    /// <summary>A model was unavailable (rate limited, overloaded, timed out); retried.</summary>
    public const string ModelUnavailable = "OpsModelUnavailable";

    /// <summary>A model's report could not be used (not JSON, no verdict); retried, which asks the model again.</summary>
    public const string ReportInvalid = "OpsReportInvalid";

    /// <summary>A telemetry source was unavailable; retried, then recorded as unavailable evidence.</summary>
    public const string SourceUnavailable = "OpsSourceUnavailable";

    /// <summary>Gets error types that must never be retried. Shared by every retry policy.</summary>
    public static IReadOnlyCollection<string> PermanentTypes { get; } =
        [UnsupportedImage, DecryptionFailed, KeyUnavailable, NotFound, DescriptionRejected, InvalidState, InvalidOpsState, TooLarge, LimitReached, ArchiveMismatch, ModelRejected];

    /// <summary>Creates a non-retryable failure.</summary>
    public static ApplicationFailureException Permanent(string errorType, string message, Exception? inner = null) =>
        new(message, inner, errorType, nonRetryable: true);

    /// <summary>
    /// Maps known exceptions to Temporal failures. Returns false for unknown (assumed transient) exceptions and
    /// for exceptions that already are Temporal failures, which then propagate unchanged.
    /// </summary>
    public static bool TryTranslate(Exception exception, out Exception failure)
    {
        failure = exception switch
        {
            UnsupportedImageException => Permanent(UnsupportedImage, exception.Message, exception),
            PhotoDecryptionException or CryptographicException => Permanent(DecryptionFailed, "The file could not be decrypted; it may be corrupted.", exception),
            PhotoKeyUnavailableException => Permanent(KeyUnavailable, "The key required for this file is not configured.", exception),
            StorageObjectNotFoundException => Permanent(NotFound, "The stored file could not be found.", exception),
            ArchiveFileMismatchException => Permanent(ArchiveMismatch, ArchiveMismatchMessage, exception),
            PhotoDescriptionRejectedException => Permanent(DescriptionRejected, exception.Message, exception),

            // Rate limiting or overload at Gemini (429, 5xx): retried, honouring the server's Retry-After when it sends
            // one instead of the policy's backoff. GeminiPhotoDescriber has already logged Gemini's reason.
            GeminiTransientException transient => new ApplicationFailureException(exception.Message, inner: null, errorType: "GeminiTransient", nonRetryable: false, nextRetryDelay: transient.RetryAfter),

            // The operations agent's models: our own messages only, never the provider's text.
            OpsModelException { Transient: true } model => new ApplicationFailureException(model.Message, inner: null, errorType: ModelUnavailable, nonRetryable: false, nextRetryDelay: model.RetryAfter),
            OpsModelException model => Permanent(ModelRejected, model.Message),

            // Already a Temporal failure, or the activity being cancelled: propagate unchanged.
            TemporalException or OperationCanceledException => exception,
            _ => Unexpected(exception),
        };

        return !ReferenceEquals(failure, exception);
    }

    /// <summary>
    /// Anything unexpected stays retryable but reaches Temporal as a compact failure: the type and message of the
    /// innermost exception, without stack traces or the chain of causes. A database error's full chain is too large
    /// for Temporal ("Failure exceeds size limit"), which then shows nothing of the cause. The full exception is
    /// logged by the worker.
    /// </summary>
    /// <param name="exception">The unexpected exception.</param>
    /// <returns>A retryable failure whose error type is the exception's type name.</returns>
    internal static ApplicationFailureException Unexpected(Exception exception)
    {
        if (ActivityExecutionContext.HasCurrent)
        {
            ActivityExecutionContext.Current.Logger.LogWarning(exception, "Activity failed with an unexpected error; Temporal retries it while attempts remain");
        }

        var root = exception.GetBaseException();
        var message = $"{root.GetType().Name}: {root.Message}";
        if (message.Length > MaxFailureMessageLength)
        {
            message = message[..MaxFailureMessageLength];
        }

        return new ApplicationFailureException(message, inner: null, errorType: exception.GetType().Name, nonRetryable: false);
    }

    /// <summary>True when an activity failed with one of the <see cref="PermanentTypes"/>.</summary>
    public static bool IsPermanent(ActivityFailureException exception) =>
        exception.InnerException is ApplicationFailureException { ErrorType: { } type } && PermanentTypes.Contains(type);

    /// <summary>True when an activity failed with the given error type.</summary>
    public static bool Is(ActivityFailureException exception, string errorType) =>
        exception.InnerException is ApplicationFailureException { ErrorType: { } type } && string.Equals(type, errorType, StringComparison.Ordinal);

    /// <summary>
    /// Returns a message that is safe to show users and store in the database. Raw exception text is never
    /// surfaced; only our own fixed messages (and image validation messages written for users) are.
    /// </summary>
    public static string UserMessage(Exception exception)
    {
        var applicationFailure = exception as ApplicationFailureException ?? exception.InnerException as ApplicationFailureException;
        return applicationFailure?.ErrorType switch
        {
            UnsupportedImage or DescriptionRejected or TooLarge or LimitReached or ModelRejected => applicationFailure.Message,
            ModelUnavailable => "The model was unavailable through every retry. Try again later.",
            ReportInvalid => "The model's report could not be read, even after asking again.",
            DecryptionFailed => "The file could not be decrypted; it may be corrupted.",
            KeyUnavailable => "The key required for this file is not configured.",
            NotFound => "The stored file could not be found.",
            ArchiveMismatch => ArchiveMismatchMessage,
            InvalidState => "The photo was not in a state that allows this operation.",
            InvalidOpsState => "The review was not in a state that allows this step.",
            _ => "Processing failed after several attempts. Try again later.",
        };
    }
}
