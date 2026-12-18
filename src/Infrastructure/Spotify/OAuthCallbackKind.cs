namespace NowPlaying.Infrastructure.Spotify
{
    // Classification of one loopback OAuth callback request; see
    // SpotifyClient.ParseOAuthCallbackRequest.
    internal enum OAuthCallbackKind
    {
        CodeReceived,
        AccessDenied,
        LoginFailed,
        StateMismatch,
        MissingCode,
        WrongMethod,
        WrongPath,
        Malformed,
        TooLarge
    }
}
