namespace NowPlaying.Models
{
    internal sealed class LikeToggleOutcome
    {
        public LikeToggleOutcome(bool applied, bool stale, bool shouldRecheck,
            bool? knownSaved, string knownSpotifyId)
        {
            Applied = applied;
            Stale = stale;
            ShouldRecheck = shouldRecheck;
            KnownSaved = knownSaved;
            KnownSpotifyId = knownSpotifyId ?? string.Empty;
        }

        public bool Applied { get; }
        public bool Stale { get; }
        public bool ShouldRecheck { get; }
        public bool? KnownSaved { get; }
        public string KnownSpotifyId { get; }
    }
}
