using System;
using System.Collections.Generic;
using NowPlaying.Core;

namespace NowPlaying.Infrastructure.Storage
{
    internal sealed partial class PlaylistCache
    {
        private sealed class FileModel
        {
            public DateTime FetchedUtc { get; set; }
            public List<PlaylistInfo> Playlists { get; set; }
        }
    }
}
