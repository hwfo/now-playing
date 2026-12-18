using System;
using System.Net;

namespace NowPlaying.Infrastructure.Spotify
{
    // Carries the classified token-endpoint failure with the response metadata needed for
    // backoff handling. Derives from InvalidOperationException so existing login callers/tests keep
    // receiving a clear non-secret error. It stores no request body, response body or token.
    internal sealed class TokenRequestException : InvalidOperationException
    {
        public TokenRequestException(string message, TokenErrorKind kind, HttpStatusCode statusCode,
            string errorCode, TimeSpan? retryAfter, Exception innerException = null)
            : base(message, innerException)
        {
            Kind = kind;
            StatusCode = statusCode;
            ErrorCode = errorCode ?? string.Empty;
            RetryAfter = retryAfter;
        }

        public TokenErrorKind Kind { get; }

        public HttpStatusCode StatusCode { get; }

        // The Spotify error code (for example "invalid_grant"), or empty when the body had none.
        public string ErrorCode { get; }

        public TimeSpan? RetryAfter { get; }
        public bool AlreadyLogged { get; init; }
    }
}
