using NowPlaying.Core;

namespace NowPlaying.Application.Playlists
{
    // Decides what a playlist-menu click should do from the state the menu item showed when it
    // was clicked and the state the cache holds now. Never add against unknown membership and
    // never turn an add into a remove (or the reverse) when a background scan changes the cache
    // between drawing the menu and the click:
    //  - a checked item removes, which is what the user saw and asked for;
    //  - a known-unchecked item adds only while the cache still knows the track is absent;
    //  - if a scan found the track already present, the click is a no-op (no duplicate add);
    //  - unknown on either side resolves the playlist first instead of guessing.
    internal static class PlaylistTogglePolicy
    {
        public static PlaylistToggleAction Decide(PlaylistMembershipState clicked,
            PlaylistMembershipState current)
        {
            if (clicked == PlaylistMembershipState.Unknown) return PlaylistToggleAction.Resolve;
            if (clicked == PlaylistMembershipState.KnownContains) return PlaylistToggleAction.Remove;
            if (current == PlaylistMembershipState.KnownContains) return PlaylistToggleAction.None;
            if (current == PlaylistMembershipState.Unknown) return PlaylistToggleAction.Resolve;
            return PlaylistToggleAction.Add;
        }
    }
}
