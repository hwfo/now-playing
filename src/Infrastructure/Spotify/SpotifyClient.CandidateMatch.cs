namespace NowPlaying.Infrastructure.Spotify
{
    internal sealed partial class SpotifyClient
    {
        private sealed class CandidateMatch
        {
            public string SpotifyId;
            public int Score;
            public int TitleRank;
            public int AlbumRank;
            public double DurationDifferenceMs;
        }
    }
}
