using System;
using System.Collections.Generic;

namespace NowPlaying.Infrastructure.Spotify
{
    // Result of reading one playlist's item list. A null result means the read failed (network,
    // authentication, permission or rate limit). Complete is false when the 400-page/20,000-item
    // guard was reached or a page ended before the server-reported total was read, so callers must
    // not mark the playlist's membership known-complete from partial ids.
    internal sealed class PlaylistTrackIdsResult
    {
        public PlaylistTrackIdsResult(IEnumerable<string> trackIds, bool complete, bool truncated,
            IReadOnlyDictionary<string, string> recordingCodes = null)
        {
            TrackIds = new HashSet<string>(trackIds ?? Array.Empty<string>(), StringComparer.Ordinal);
            Complete = complete;
            Truncated = truncated || !complete;
            RecordingCodes = recordingCodes;
        }

        public HashSet<string> TrackIds { get; }
        public IReadOnlyDictionary<string, string> RecordingCodes { get; }
        public bool Complete { get; }
        public bool Truncated { get; }
    }
}
