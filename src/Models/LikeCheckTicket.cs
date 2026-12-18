namespace NowPlaying.Models
{
    internal sealed class LikeCheckTicket
    {
        public LikeCheckTicket(long generation, string key, string spotifyId)
        {
            Generation = generation;
            Key = key;
            SpotifyId = spotifyId;
        }

        public long Generation { get; }
        public string Key { get; }
        public string SpotifyId { get; }
    }
}
