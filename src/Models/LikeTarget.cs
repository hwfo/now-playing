namespace NowPlaying.Models
{
    // The identity and access state a like check/toggle belongs to. Key includes the metadata
    // source (so API and local frames never share state); SpotifyId is empty until a local
    // track has been resolved.
    internal sealed class LikeTarget
    {
        public LikeTarget(string key, string spotifyId, bool actionable, bool readable)
        {
            Key = key ?? string.Empty;
            SpotifyId = spotifyId ?? string.Empty;
            Actionable = actionable;
            Readable = readable;
        }

        public string Key { get; }
        public string SpotifyId { get; }
        public bool Actionable { get; }
        public bool Readable { get; }
    }
}
