namespace NowPlaying.Infrastructure.Spotify
{
    internal sealed partial class SpotifyClient
    {
        private enum TitleMatchKind
        {
            None,
            Annotation,
            Exact
        }
    }
}
