using NowPlaying.Core;

namespace NowPlaying.Presentation.Forms
{
    // Raised by the playlist menu with the check state that was rendered when the item was
    // clicked, so the toggle action follows what the user saw rather than re-deriving it from a
    // cache that a background scan may have moved.
    internal sealed class PlaylistChoice
    {
        public PlaylistChoice(PlaylistInfo playlist, PlaylistMembershipState state)
        {
            Playlist = playlist;
            State = state;
        }

        public PlaylistInfo Playlist { get; }
        public PlaylistMembershipState State { get; }
    }
}
