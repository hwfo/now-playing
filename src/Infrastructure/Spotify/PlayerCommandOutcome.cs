namespace NowPlaying.Infrastructure.Spotify
{
    internal enum PlayerCommandOutcome
    {
        Accepted,
        PremiumRequired,
        NoActiveDevice,
        RateLimited,
        Rejected
    }
}
