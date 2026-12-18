namespace NowPlaying.Infrastructure.Spotify
{
    // Pure result of validating a loopback request head against the expected OAuth state. Only a
    // "GET /callback" request is terminal: a valid code is exchanged, while a denied/failed/missing
    // code or mismatched state ends the flow with a clear, non-secret error. Other requests are
    // rejected with 400/404 and the listener keeps waiting.
    internal sealed class OAuthCallbackRequest
    {
        private OAuthCallbackRequest(OAuthCallbackKind kind, string code, bool isTerminal, int statusCode,
            string failureMessage)
        {
            Kind = kind;
            Code = code;
            IsTerminal = isTerminal;
            StatusCode = statusCode;
            FailureMessage = failureMessage;
        }

        public OAuthCallbackKind Kind { get; }

        public string Code { get; }

        public bool IsTerminal { get; }

        // HTTP status for the loopback response: 200 for a terminal /callback page, 400/404 for a
        // rejected request that is not a callback.
        public int StatusCode { get; }

        // Non-secret message for ConnectAsync when IsTerminal is true and Kind is not
        // CodeReceived. It never contains the code, state or verifier.
        public string FailureMessage { get; }

        internal static OAuthCallbackRequest Valid(string code)
        {
            return new OAuthCallbackRequest(OAuthCallbackKind.CodeReceived, code, true, 200, null);
        }

        internal static OAuthCallbackRequest Failure(OAuthCallbackKind kind, string failureMessage)
        {
            return new OAuthCallbackRequest(kind, null, true, 200, failureMessage);
        }

        internal static OAuthCallbackRequest Rejected(OAuthCallbackKind kind, int statusCode)
        {
            return new OAuthCallbackRequest(kind, null, false, statusCode, null);
        }
    }
}
