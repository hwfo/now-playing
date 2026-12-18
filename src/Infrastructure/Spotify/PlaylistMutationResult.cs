namespace NowPlaying.Infrastructure.Spotify
{
    // Result of adding or removing a track: whether Spotify accepted the change and the playlist
    // snapshot_id its response reported. The snapshot is empty when the response did not include
    // one, in which case the caller must re-read the playlist instead of trusting an old snapshot.
    internal sealed class PlaylistMutationResult
    {
        public PlaylistMutationResult(SpotifyActionOutcome outcome, string snapshotId)
        {
            Outcome = outcome;
            SnapshotId = snapshotId ?? string.Empty;
        }

        public SpotifyActionOutcome Outcome { get; }
        public string SnapshotId { get; }
    }
}
