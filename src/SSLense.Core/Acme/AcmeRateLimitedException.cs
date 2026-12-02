using SSLense.Core.Errors;

namespace SSLense.Core.Acme;

/// <summary>The ACME server refused a request for now, and may have said when it can be made again.</summary>
public abstract class AcmeRetryLaterException(ErrorCode code, string message, DateTimeOffset? retryAt, Exception? innerException)
    : SslenseException(code, message, innerException)
{
    /// <summary>The time from the server's Retry-After, or null when it gave none.</summary>
    public DateTimeOffset? RetryAt { get; } = retryAt;
}

/// <summary>
/// The ACME server refused a request because a rate limit was reached. Retrying immediately only extends the limit, so
/// callers must not retry before <see cref="AcmeRetryLaterException.RetryAt"/>, or for a day when the server gave no time.
/// </summary>
public sealed class AcmeRateLimitedException(string message, Exception? innerException = null, DateTimeOffset? retryAt = null)
    : AcmeRetryLaterException(ErrorCodes.AcmeRateLimited, message, retryAt, innerException)
{
    public const string ProblemType = "urn:ietf:params:acme:error:rateLimited";
}

/// <summary>The ACME server is overloaded or down for maintenance (503), and said when to come back.</summary>
public sealed class AcmeServerBusyException(string message, DateTimeOffset retryAt, Exception? innerException = null)
    : AcmeRetryLaterException(ErrorCodes.AcmeServerBusy, message, retryAt, innerException);
