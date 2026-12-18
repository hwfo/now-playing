using System.Collections.Generic;
using NowPlaying.Core;

namespace NowPlaying.Infrastructure.Spotify
{
    internal sealed partial class SpotifyClient
    {
        internal sealed class PlaylistPage
        {
            public List<PlaylistInfo> Items { get; } = new List<PlaylistInfo>();
            public string NextUrl { get; set; }
            public bool InvalidRows { get; set; }
        }
    }
}
