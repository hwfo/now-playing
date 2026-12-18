using System.Collections.Generic;

namespace NowPlaying.Infrastructure.Spotify
{
    internal sealed partial class SpotifyClient
    {
        private sealed class TitleDescriptor
        {
            public string Full;
            public string Base;
            public HashSet<string> Categories;
            public bool HasAnnotation;
        }
    }
}
