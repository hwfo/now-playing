using System.Collections.Generic;

namespace NowPlaying.Infrastructure.Storage
{
    internal sealed partial class PlaylistMembershipCache
    {
        private sealed class FileModel
        {
            public Dictionary<string, Entry> Playlists { get; set; }
        }
    }
}
