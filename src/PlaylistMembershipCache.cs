using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Serilog;

namespace NowPlaying
{
    // Membership of the current track in one playlist for the playlist list's current snapshot.
    // Unknown must never be rendered or treated as "not in the playlist".
    internal enum PlaylistMembershipState
    {
        Unknown,
        KnownNotContains,
        KnownContains
    }

    internal enum PlaylistToggleAction
    {
        None,
        Add,
        Remove,
        Resolve
    }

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

    // Spotify has no endpoint that answers "which playlists contain this track": every playlist
    // has to be read. Reading them all on every track change would exhaust the API quota, so the
    // track ids of each playlist are kept here and read again only when the playlist's
    // snapshot_id changes.
    //
    // Membership is tri-state. An entry that was read completely for the playlist list's current
    // snapshot answers KnownContains/KnownNotContains; missing, incomplete or stale entries stay
    // Unknown. A successful add/remove records a local overlay and a per-playlist generation:
    // the overlay answers for the mutated track at once (even before the playlist is read again),
    // a scan that started before the mutation is rejected, and a scan that started after it keeps
    // the overlay until the read confirms it. Completeness is invalidated until that confirmation,
    // so a stale snapshot can never look fresh for the rest of the playlist.
    //
    // Every editable playlist's full id set is retained so known membership is never dropped to
    // save space; the file therefore grows with playlists x tracks. Scans batch their writes so
    // that cost is paid once per menu burst instead of once per playlist.
    internal sealed class PlaylistMembershipCache
    {
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = false,
            PropertyNameCaseInsensitive = true
        };

        private readonly string _path;
        private readonly object _sync = new object();
        // Serializes file writes and keeps each write's snapshot consistent with the state at the
        // moment it was taken, even when a scan flushes on a background thread while a click saves.
        private readonly object _fileSync = new object();
        private readonly Dictionary<string, Entry> _entries =
            new Dictionary<string, Entry>(StringComparer.Ordinal);
        // Bumped whenever the whole cache is cleared for a different Spotify account/connection.
        // Scans capture this epoch before reading and only apply a result to the same epoch, so a
        // read that started for the previous account cannot repopulate the cleared cache.
        private long _epoch;

        public PlaylistMembershipCache(string path = null)
        {
            _path = string.IsNullOrEmpty(path) ? DefaultPath : path;
            Load();
        }

        public static string DefaultPath
        {
            get { return Path.Combine(AppConfig.DirectoryPath, "playlist-membership.json"); }
        }

        public bool HasCompleteData(string playlistId, string snapshotId)
        {
            // Without a snapshot id there is no way to know whether the cached tracks are still
            // current, so a list from an older build must not suppress the first re-read.
            if (string.IsNullOrEmpty(playlistId) || string.IsNullOrEmpty(snapshotId)) return false;
            lock (_sync)
            {
                Entry entry;
                if (!_entries.TryGetValue(playlistId, out entry) || !entry.Complete) return false;
                return string.Equals(entry.SnapshotId ?? string.Empty, snapshotId ?? string.Empty,
                    StringComparison.Ordinal);
            }
        }

        public PlaylistMembershipState GetState(string playlistId, string snapshotId, string trackId)
        {
            lock (_sync)
            {
                return StateLocked(playlistId, snapshotId, trackId);
            }
        }

        // State for every playlist in the list the menu is about to show, including Unknown
        // playlists, so the menu never has to guess that an absent entry means "not in playlist".
        public Dictionary<string, PlaylistMembershipState> GetStates(
            IEnumerable<PlaylistInfo> playlists, string trackId)
        {
            var states = new Dictionary<string, PlaylistMembershipState>(StringComparer.Ordinal);
            if (playlists == null) return states;

            lock (_sync)
            {
                foreach (PlaylistInfo playlist in playlists)
                {
                    if (playlist == null || string.IsNullOrEmpty(playlist.Id)) continue;
                    states[playlist.Id] = StateLocked(playlist.Id, playlist.SnapshotId, trackId);
                }
            }

            return states;
        }

        // Only playlists from the card's cached list are considered, so a stale entry for a
        // followed or deleted playlist can never put a green sign on the card.
        public List<string> PlaylistsContaining(IEnumerable<PlaylistInfo> playlists, string trackId)
        {
            var result = new List<string>();
            if (playlists == null || string.IsNullOrEmpty(trackId)) return result;

            lock (_sync)
            {
                foreach (PlaylistInfo playlist in playlists)
                {
                    if (playlist == null || string.IsNullOrEmpty(playlist.Id)) continue;
                    if (StateLocked(playlist.Id, playlist.SnapshotId, trackId) ==
                        PlaylistMembershipState.KnownContains)
                    {
                        result.Add(playlist.Id);
                    }
                }
            }

            return result;
        }

        // Captured before a playlist is read; Update only applies if no local mutation (or other
        // update) changed that playlist's generation while the read was in progress.
        public long GetGeneration(string playlistId)
        {
            if (string.IsNullOrEmpty(playlistId)) return 0;
            lock (_sync)
            {
                Entry entry;
                return _entries.TryGetValue(playlistId, out entry) ? entry.Generation : 0;
            }
        }

        // Captured at the start of a scan (or a single-playlist read) and passed to Update so a
        // clear for a new account invalidates results from the previous account even when the
        // playlist's own generation happened to be zero before the read.
        public long GetEpoch()
        {
            lock (_sync)
            {
                return _epoch;
            }
        }

        public bool Update(string playlistId, string snapshotId, IEnumerable<string> trackIds,
            long expectedGeneration)
        {
            return Update(playlistId, snapshotId, trackIds, expectedGeneration, persist: true);
        }

        // Applies a complete playlist read. Returns false when a local add/remove or another
        // update happened since the scan captured expectedGeneration. Pending overlays that the
        // read does not confirm (or that cannot be marked complete without a snapshot id) are
        // kept and the entry stays incomplete, so a scan can never erase a successful add/remove
        // or lose the known state of the mutated track. Pass persist:false to batch several reads
        // and call Save once at the end.
        public bool Update(string playlistId, string snapshotId, IEnumerable<string> trackIds,
            long expectedGeneration, bool persist)
        {
            return UpdateCore(playlistId, snapshotId, trackIds, expectedGeneration, null, persist);
        }

        // Epoch-checked overload used by account-scoped scans: after Clear bumps the epoch, a read
        // that began for the previous account is rejected even for a playlist with no prior entry.
        public bool Update(string playlistId, string snapshotId, IEnumerable<string> trackIds,
            long expectedGeneration, long expectedEpoch, bool persist = true)
        {
            return UpdateCore(playlistId, snapshotId, trackIds, expectedGeneration, expectedEpoch, persist);
        }

        private bool UpdateCore(string playlistId, string snapshotId, IEnumerable<string> trackIds,
            long expectedGeneration, long? expectedEpoch, bool persist)
        {
            if (string.IsNullOrEmpty(playlistId)) return false;

            var incoming = new HashSet<string>(StringComparer.Ordinal);
            if (trackIds != null)
            {
                foreach (string id in trackIds)
                {
                    if (!string.IsNullOrEmpty(id)) incoming.Add(id);
                }
            }

            lock (_sync)
            {
                if (expectedEpoch.HasValue && expectedEpoch.Value != _epoch) return false;
                Entry entry;
                if (!_entries.TryGetValue(playlistId, out entry))
                {
                    if (expectedGeneration != 0) return false;
                    entry = new Entry();
                    _entries[playlistId] = entry;
                }
                if (entry.Generation != expectedGeneration) return false;

                bool canComplete = !string.IsNullOrEmpty(snapshotId);
                bool overlayRemaining = false;
                List<string> confirmed = null;
                foreach (KeyValuePair<string, bool> pending in entry.Overlay)
                {
                    bool presentInRead = incoming.Contains(pending.Key);
                    if (pending.Value == presentInRead && canComplete)
                    {
                        if (confirmed == null) confirmed = new List<string>();
                        confirmed.Add(pending.Key);
                    }
                    else
                    {
                        overlayRemaining = true;
                        if (pending.Value != presentInRead)
                        {
                            if (pending.Value) incoming.Add(pending.Key);
                            else incoming.Remove(pending.Key);
                        }
                    }
                }

                if (confirmed != null)
                {
                    foreach (string trackId in confirmed) entry.Overlay.Remove(trackId);
                }

                entry.SnapshotId = snapshotId ?? string.Empty;
                entry.TrackIds = incoming;
                entry.Complete = !overlayRemaining && canComplete;
                entry.Generation = expectedGeneration + 1;
            }

            if (persist) Save();
            return true;
        }

        // Drops all account-scoped membership data from memory and disk. Used only when the
        // Spotify account/connection changes, so the next account cannot show or edit the previous
        // account's playlists. The epoch bump makes in-flight scans/queued writes from the old
        // account stale; the file lock orders this against a Save that is already running.
        public void Clear()
        {
            lock (_fileSync)
            {
                lock (_sync)
                {
                    _entries.Clear();
                    _epoch++;
                }

                try
                {
                    File.Delete(_path);
                }
                catch (DirectoryNotFoundException)
                {
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "Could not delete the cached playlist membership at {Path}", _path);
                }
            }
        }

        // A track added from the card is known to be in that playlist even before the full item
        // list has been read again. The entry stays incomplete so a later read still fills it.
        // snapshotId is the snapshot_id returned by the add (or the playlist list's snapshot at
        // click time); an empty value means the snapshot is unknown and must be re-read.
        public void AddTrack(string playlistId, string trackId, string snapshotId = null)
        {
            if (string.IsNullOrEmpty(playlistId) || string.IsNullOrEmpty(trackId)) return;

            lock (_sync)
            {
                Entry entry;
                if (!_entries.TryGetValue(playlistId, out entry))
                {
                    entry = new Entry();
                    _entries[playlistId] = entry;
                }

                entry.Overlay[trackId] = true;
                entry.TrackIds.Add(trackId);
                entry.SnapshotId = snapshotId ?? string.Empty;
                entry.Complete = false;
                entry.Generation++;
            }

            Save();
        }

        // A track removed from the card is known to be gone even when the playlist has not been
        // read again. Completeness is invalidated so the next open confirms the new state
        // against a fresh read instead of trusting the old snapshot.
        public void RemoveTrack(string playlistId, string trackId, string snapshotId = null)
        {
            if (string.IsNullOrEmpty(playlistId) || string.IsNullOrEmpty(trackId)) return;

            lock (_sync)
            {
                Entry entry;
                if (!_entries.TryGetValue(playlistId, out entry)) return;

                bool overlayPresent;
                bool knownPresent = entry.TrackIds.Contains(trackId) ||
                    (entry.Overlay.TryGetValue(trackId, out overlayPresent) && overlayPresent);
                if (!knownPresent) return;

                entry.TrackIds.Remove(trackId);
                entry.Overlay[trackId] = false;
                entry.SnapshotId = snapshotId ?? string.Empty;
                entry.Complete = false;
                entry.Generation++;
            }

            Save();
        }

        public void Prune(IEnumerable<string> playlistIds)
        {
            if (playlistIds == null) return;

            var keep = new HashSet<string>(StringComparer.Ordinal);
            foreach (string id in playlistIds)
            {
                if (!string.IsNullOrEmpty(id)) keep.Add(id);
            }

            bool changed = false;
            lock (_sync)
            {
                foreach (string id in _entries.Keys.ToList())
                {
                    if (keep.Contains(id)) continue;
                    _entries.Remove(id);
                    changed = true;
                }
            }

            if (changed) Save();
        }

        // Writes the current snapshot once. Safe to call from a background thread; a concurrent
        // mutation either lands in this write or in a later one that waits for this write to
        // finish, so an older snapshot can never overwrite a newer one.
        public void Save()
        {
            lock (_fileSync)
            {
                Dictionary<string, Entry> snapshot;
                lock (_sync)
                {
                    snapshot = new Dictionary<string, Entry>(_entries.Count, StringComparer.Ordinal);
                    foreach (KeyValuePair<string, Entry> pair in _entries)
                    {
                        snapshot[pair.Key] = pair.Value.Clone();
                    }
                }

                try
                {
                    // A queued Save from an old scan after Clear has nothing left to persist. Do
                    // not recreate an empty cache file (and never write a pre-clear snapshot: the
                    // snapshot is taken above, inside the same file lock Clear takes).
                    if (snapshot.Count == 0)
                    {
                        try { File.Delete(_path); }
                        catch (DirectoryNotFoundException) { }
                        return;
                    }

                    string directory = Path.GetDirectoryName(_path);
                    if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

                    var model = new FileModel { Playlists = snapshot };
                    string json = JsonSerializer.Serialize(model, JsonOptions);
                    string temp = _path + ".tmp";
                    File.WriteAllText(temp, json, new UTF8Encoding(false));
                    File.Move(temp, _path, true);
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "Could not save the cached playlist membership at {Path}", _path);
                }
            }
        }

        private PlaylistMembershipState StateLocked(string playlistId, string snapshotId, string trackId)
        {
            if (string.IsNullOrEmpty(playlistId) || string.IsNullOrEmpty(trackId))
            {
                return PlaylistMembershipState.Unknown;
            }

            Entry entry;
            if (!_entries.TryGetValue(playlistId, out entry))
            {
                return PlaylistMembershipState.Unknown;
            }

            // A local add/remove is authoritative for that track even while the rest of the
            // playlist is incomplete or the playlist list still carries an older snapshot.
            bool overlay;
            if (entry.Overlay.TryGetValue(trackId, out overlay))
            {
                return overlay
                    ? PlaylistMembershipState.KnownContains
                    : PlaylistMembershipState.KnownNotContains;
            }

            if (entry.Complete &&
                !string.IsNullOrEmpty(snapshotId) &&
                string.Equals(entry.SnapshotId ?? string.Empty, snapshotId ?? string.Empty,
                    StringComparison.Ordinal))
            {
                return entry.TrackIds.Contains(trackId)
                    ? PlaylistMembershipState.KnownContains
                    : PlaylistMembershipState.KnownNotContains;
            }

            return PlaylistMembershipState.Unknown;
        }

        private void Load()
        {
            try
            {
                string json = File.ReadAllText(_path, Encoding.UTF8);
                FileModel model = JsonSerializer.Deserialize<FileModel>(json, JsonOptions);
                if (model == null || model.Playlists == null)
                {
                    Log.Warning("Could not read the cached playlist membership at {Path}: missing playlist index", _path);
                    return;
                }

                int rejected = 0;
                foreach (KeyValuePair<string, Entry> pair in model.Playlists)
                {
                    if (string.IsNullOrEmpty(pair.Key) || pair.Value == null)
                    {
                        rejected++;
                        continue;
                    }
                    Entry entry = pair.Value;
                    entry.SnapshotId = entry.SnapshotId ?? string.Empty;
                    entry.TrackIds = entry.TrackIds == null
                        ? new HashSet<string>(StringComparer.Ordinal)
                        : new HashSet<string>(entry.TrackIds, StringComparer.Ordinal);
                    var overlay = new Dictionary<string, bool>(StringComparer.Ordinal);
                    if (entry.Overlay != null)
                    {
                        foreach (KeyValuePair<string, bool> pending in entry.Overlay)
                        {
                            if (!string.IsNullOrEmpty(pending.Key)) overlay[pending.Key] = pending.Value;
                        }
                    }
                    entry.Overlay = overlay;

                    // Older builds stored a local add only as an incomplete track set with no
                    // overlay. Treat those ids as known additions so an upgrade keeps the check.
                    if (!entry.Complete && entry.Overlay.Count == 0 && entry.TrackIds.Count > 0)
                    {
                        foreach (string trackId in entry.TrackIds) entry.Overlay[trackId] = true;
                    }

                    _entries[pair.Key] = entry;
                }
                if (rejected > 0) Log.Warning("Ignored {Count} invalid cached membership entries at {Path}", rejected, _path);
            }
            catch (Exception ex) when (ex is FileNotFoundException || ex is DirectoryNotFoundException)
            {
            }
            catch (Exception ex)
            {
                SafeFailureLog.Write(Serilog.Events.LogEventLevel.Warning, "Reading cached playlist membership at " + _path, ex);
                _entries.Clear();
            }
        }

        private sealed class FileModel
        {
            public Dictionary<string, Entry> Playlists { get; set; }
        }

        private sealed class Entry
        {
            public string SnapshotId { get; set; }
            public bool Complete { get; set; }
            public HashSet<string> TrackIds { get; set; }
            public Dictionary<string, bool> Overlay { get; set; }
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
                    Generation = Generation
                };
            }
        }
    }
}
