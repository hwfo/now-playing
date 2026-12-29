using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Serilog;
using NowPlaying.Core;
using NowPlaying.Infrastructure.Diagnostics;
using NowPlaying.Properties;

namespace NowPlaying.Infrastructure.Storage
{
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
    internal sealed partial class PlaylistMembershipCache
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
            get { return Path.Combine(UserSettingsFile.DirectoryPath, "playlist-membership.json"); }
        }

        public bool HasCompleteData(string playlistId, string snapshotId, bool requireRecordingCodes = false)
        {
            // Without a snapshot id there is no way to know whether the cached tracks are still
            // current, so a list from an older build must not suppress the first re-read.
            if (string.IsNullOrEmpty(playlistId) || string.IsNullOrEmpty(snapshotId)) return false;
            lock (_sync)
            {
                Entry entry;
                if (!_entries.TryGetValue(playlistId, out entry) || !entry.Complete) return false;
                if (requireRecordingCodes && entry.ReleasesByRecording == null) return false;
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
            return GetStates(playlists, new[] { trackId });
        }

        public Dictionary<string, PlaylistMembershipState> GetStates(
            IEnumerable<PlaylistInfo> playlists, IReadOnlyList<string> trackIds, string recordingCode = null)
        {
            var states = new Dictionary<string, PlaylistMembershipState>(StringComparer.Ordinal);
            if (playlists == null) return states;

            lock (_sync)
            {
                foreach (PlaylistInfo playlist in playlists)
                {
                    if (playlist == null || string.IsNullOrEmpty(playlist.Id)) continue;
                    states[playlist.Id] = RecordingStateLocked(playlist, trackIds, recordingCode).State;
                }
            }

            return states;
        }

        public (PlaylistMembershipState State, string TrackId) GetRecordingState(
            PlaylistInfo playlist, IReadOnlyList<string> trackIds, string recordingCode = null)
        {
            lock (_sync)
            {
                return RecordingStateLocked(playlist, trackIds, recordingCode);
            }
        }

        private (PlaylistMembershipState State, string TrackId) RecordingStateLocked(
            PlaylistInfo playlist, IReadOnlyList<string> trackIds, string recordingCode)
        {
            if (trackIds.Count > 0 &&
                StateLocked(playlist.Id, playlist.SnapshotId, trackIds[0]) == PlaylistMembershipState.KnownContains)
            {
                return (PlaylistMembershipState.KnownContains, trackIds[0]);
            }

            bool unknown = false;
            if (!string.IsNullOrEmpty(recordingCode) &&
                _entries.TryGetValue(playlist.Id, out Entry entry))
            {
                unknown = entry.ReleasesByRecording == null;
                if (entry.ReleasesByRecording?.TryGetValue(recordingCode, out var savedReleases) == true)
                {
                    foreach (string id in savedReleases)
                    {
                        if (StateLocked(playlist.Id, playlist.SnapshotId, id) == PlaylistMembershipState.KnownContains)
                        {
                            return (PlaylistMembershipState.KnownContains, id);
                        }
                    }
                }
            }

            foreach (string trackId in trackIds)
            {
                PlaylistMembershipState state = StateLocked(playlist.Id, playlist.SnapshotId, trackId);
                if (state == PlaylistMembershipState.KnownContains) return (state, trackId);
                unknown |= state == PlaylistMembershipState.Unknown;
            }
            return (unknown ? PlaylistMembershipState.Unknown : PlaylistMembershipState.KnownNotContains, null);
        }

        public HashSet<string> GetRecordingTrackIds(IEnumerable<PlaylistInfo> playlists, string recordingCode)
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            if (string.IsNullOrEmpty(recordingCode)) return ids;
            lock (_sync)
            {
                foreach (PlaylistInfo playlist in playlists)
                {
                    if (!_entries.TryGetValue(playlist.Id, out Entry entry) ||
                        entry.ReleasesByRecording?.TryGetValue(recordingCode, out var releases) != true) continue;
                    foreach (string id in releases)
                    {
                        if (StateLocked(playlist.Id, playlist.SnapshotId, id) == PlaylistMembershipState.KnownContains)
                        {
                            ids.Add(id);
                        }
                    }
                }
            }
            return ids;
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
            return UpdateCore(playlistId, snapshotId, trackIds, expectedGeneration, null, persist, null);
        }

        // Epoch-checked overload used by account-scoped scans: after Clear bumps the epoch, a read
        // that began for the previous account is rejected even for a playlist with no prior entry.
        public bool Update(string playlistId, string snapshotId, IEnumerable<string> trackIds,
            long expectedGeneration, long expectedEpoch, bool persist = true,
            IReadOnlyDictionary<string, string> recordingCodes = null)
        {
            return UpdateCore(playlistId, snapshotId, trackIds, expectedGeneration, expectedEpoch, persist, recordingCodes);
        }

        private bool UpdateCore(string playlistId, string snapshotId, IEnumerable<string> trackIds,
            long expectedGeneration, long? expectedEpoch, bool persist, IReadOnlyDictionary<string, string> recordingCodes)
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

                entry.SnapshotId = snapshotId ?? string.Empty;
                entry.TrackIds = incoming;
                if (recordingCodes != null)
                {
                    var releases = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
                    foreach (var pair in recordingCodes)
                    {
                        if (incoming.Contains(pair.Key)) AddRelease(releases, pair.Value, pair.Key);
                    }
                    if (entry.ReleasesByRecording != null && entry.Overlay.Count > 0)
                    {
                        foreach (var pair in entry.ReleasesByRecording)
                        {
                            foreach (string id in pair.Value)
                            {
                                if (entry.Overlay.TryGetValue(id, out bool present) && present && !recordingCodes.ContainsKey(id))
                                {
                                    AddRelease(releases, pair.Key, id);
                                }
                            }
                        }
                    }
                    entry.ReleasesByRecording = releases;
                }
                else
                {
                    entry.ReleasesByRecording = null;
                }
                if (confirmed != null)
                {
                    foreach (string trackId in confirmed) entry.Overlay.Remove(trackId);
                }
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
        public void AddTrack(string playlistId, string trackId, string snapshotId = null, string recordingCode = null,
            bool persist = true)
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
                if (!string.IsNullOrEmpty(recordingCode))
                {
                    entry.ReleasesByRecording ??= new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
                    AddRelease(entry.ReleasesByRecording, recordingCode, trackId);
                }
                entry.SnapshotId = snapshotId ?? string.Empty;
                entry.Complete = false;
                entry.Generation++;
            }

            if (persist) Save();
        }

        // A track removed from the card is known to be gone even when the playlist has not been
        // read again. Completeness is invalidated so the next open confirms the new state
        // against a fresh read instead of trusting the old snapshot.
        public void RemoveTrack(string playlistId, string trackId, string snapshotId = null, bool persist = true)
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
                if (entry.ReleasesByRecording != null)
                {
                    foreach (var pair in entry.ReleasesByRecording)
                    {
                        if (!pair.Value.Remove(trackId)) continue;
                        if (pair.Value.Count == 0) entry.ReleasesByRecording.Remove(pair.Key);
                        break;
                    }
                }
                entry.Overlay[trackId] = false;
                entry.SnapshotId = snapshotId ?? string.Empty;
                entry.Complete = false;
                entry.Generation++;
            }

            if (persist) Save();
        }

        private static void AddRelease(Dictionary<string, HashSet<string>> releases, string recordingCode, string trackId)
        {
            if (string.IsNullOrEmpty(recordingCode)) return;
            if (!releases.TryGetValue(recordingCode, out var ids))
            {
                ids = new HashSet<string>(StringComparer.Ordinal);
                releases.Add(recordingCode, ids);
            }
            ids.Add(trackId);
        }

        public bool Prune(IEnumerable<string> playlistIds, bool persist = true)
        {
            if (playlistIds == null) return false;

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

            if (changed && persist) Save();
            return changed;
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
                    if (entry.ReleasesByRecording != null)
                    {
                        foreach (string code in entry.ReleasesByRecording.Keys.ToList())
                        {
                            HashSet<string> ids = entry.ReleasesByRecording[code];
                            ids?.IntersectWith(entry.TrackIds);
                            if (ids == null || ids.Count == 0) entry.ReleasesByRecording.Remove(code);
                        }
                    }

                    // Older builds stored a local add only as an incomplete track set with no
                    // overlay. Treat those ids as known additions so an upgrade keeps the check.
                    if (entry.ReleasesByRecording == null &&
                        !entry.Complete && entry.Overlay.Count == 0 && entry.TrackIds.Count > 0)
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
    }
}
