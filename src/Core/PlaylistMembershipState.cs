namespace NowPlaying.Core
{
    // Membership of the current track in one playlist for the playlist list's current snapshot.
    // Unknown must never be rendered or treated as "not in the playlist".
    internal enum PlaylistMembershipState
    {
        Unknown,
        KnownNotContains,
        KnownContains
    }
}
