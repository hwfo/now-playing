namespace NowPlaying.Infrastructure.Spotify
{
    internal enum SpotifyActionOutcome
    {
        Accepted,
        NotConnected,
        MissingPermission,
        RateLimited,
        Rejected
    }
}
