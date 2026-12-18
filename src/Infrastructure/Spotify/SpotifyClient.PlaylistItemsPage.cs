using System.Collections.Generic;

namespace NowPlaying.Infrastructure.Spotify
{
    internal sealed partial class SpotifyClient
    {
        internal sealed class PlaylistItemsPage
        {
            public int Total { get; set; } = -1;
            public int ItemCount { get; set; }
            public bool InvalidRows { get; set; }
            public List<string> TrackIds { get; } = new List<string>();
            public Dictionary<string, string> RecordingCodes { get; } = new Dictionary<string, string>();
        }
    }
}
