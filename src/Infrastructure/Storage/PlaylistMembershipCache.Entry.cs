using System;
using System.Collections.Generic;
using System.Linq;

namespace NowPlaying.Infrastructure.Storage
{
    internal sealed partial class PlaylistMembershipCache
    {
        private sealed class Entry
        {
            public string SnapshotId { get; set; }
            public bool Complete { get; set; }
            public HashSet<string> TrackIds { get; set; }
            public Dictionary<string, bool> Overlay { get; set; }
            public Dictionary<string, HashSet<string>> ReleasesByRecording { get; set; }
            public long Generation { get; set; }

            public Entry()
            {
                SnapshotId = string.Empty;
                TrackIds = new HashSet<string>(StringComparer.Ordinal);
                Overlay = new Dictionary<string, bool>(StringComparer.Ordinal);
            }

            public Entry Clone()
            {
                return new Entry
                {
                    SnapshotId = SnapshotId,
                    Complete = Complete,
                    TrackIds = new HashSet<string>(TrackIds, StringComparer.Ordinal),
                    Overlay = new Dictionary<string, bool>(Overlay, StringComparer.Ordinal),
                    ReleasesByRecording = ReleasesByRecording?.ToDictionary(pair => pair.Key,
                        pair => new HashSet<string>(pair.Value, StringComparer.Ordinal), StringComparer.Ordinal),
                    Generation = Generation
                };
            }
        }
    }
}
