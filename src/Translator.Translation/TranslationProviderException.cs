using System.Net;

namespace Translator.Translation;

/// <summary>
/// Error reported by a translation provider. <see cref="Exception.Message"/> is a user-facing Russian text.
/// <see cref="IsTransient"/> errors (network, 429, 5xx) are retried by <see cref="TranslationService"/>.
/// </summary>
public sealed class TranslationProviderException : Exception
{
    public TranslationProviderException(
        string message,
        bool isTransient,
        HttpStatusCode? statusCode = null,
        TimeSpan? retryAfter = null,
        Exception? innerException = null)
        : base(message, innerException)
    {
        IsTransient = isTransient;
        StatusCode = statusCode;
        RetryAfter = retryAfter;
    }

    public bool IsTransient { get; }
    public HttpStatusCode? StatusCode { get; }
    /// <summary>Server-suggested delay before the next attempt (from the Retry-After header), if any.</summary>
    public TimeSpan? RetryAfter { get; }
    /// <summary>True when the server rejected the credentials (401/403).</summary>
    public bool IsAuthError => StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden;
}
