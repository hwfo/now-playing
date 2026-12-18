namespace NowPlaying.Infrastructure.Spotify
{
    internal sealed partial class SpotifyClient
    {
        private sealed class PlaylistItemsScanState
        {
            // Once Spotify rejects the fields filter with 400, the rest of this scan uses the
            // unfiltered items request instead of paying a 400 + retry on every page.
            public bool UseUnfiltered;
        }
    }
}
