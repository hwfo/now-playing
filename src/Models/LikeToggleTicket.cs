namespace NowPlaying.Models
{
    internal sealed class LikeToggleTicket
    {
        public LikeToggleTicket(long generation, string key, string spotifyId, bool? displayedState)
        {
            Generation = generation;
            Key = key;
            SpotifyId = spotifyId;
            DisplayedState = displayedState;
        }

        public long Generation { get; }
        public string Key { get; }
        public string SpotifyId { get; internal set; }
        public bool? DisplayedState { get; }
    }
}
