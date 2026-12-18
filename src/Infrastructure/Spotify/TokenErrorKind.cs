namespace NowPlaying.Infrastructure.Spotify
{
    // Classification of a failed token-endpoint response; see
    // SpotifyClient.ClassifyTokenFailure.
    internal enum TokenErrorKind
    {
        InvalidGrant,
        InvalidClient,
        UnauthorizedClient,
        RateLimited,
        ServerError,
        Rejected,
        MalformedResponse
    }
}
