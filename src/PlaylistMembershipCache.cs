using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Serilog;

namespace NowPlaying
{
    // Spotify has no endpoint that answers "which playlists contain this track": every playlist
    // has to be read. Reading them all on every track change would exhaust the API quota, so the
    // track ids of each playlist are kept here and read again only when the playlist's
    // snapshot_id changes. A track added or removed from the card is recorded immediately, even
    // before the next full read, so the plus and the menu checks follow the action at once.
    internal sealed class PlaylistMembershipCache
    {
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = false,
            PropertyNameCaseInsensitive = true
        };

        private readonly string _path;
        private readonly object _sync = new object();
        private readonly Dictionary<string, Entry> _entries =
            new Dictionary<string, Entry>(StringComparer.Ordinal);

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

        public bool Contains(string playlistId, string trackId)
        {
            if (string.IsNullOrEmpty(playlistId) || string.IsNullOrEmpty(trackId)) return false;
            lock (_sync)
            {
                Entry entry;
                return _entries.TryGetValue(playlistId, out entry) && entry.TrackIds.Contains(trackId);
            }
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
                    Entry entry;
                    if (_entries.TryGetValue(playlist.Id, out entry) && entry.TrackIds.Contains(trackId))
                    {
                        result.Add(playlist.Id);
                    }
                }
            }

            return result;
        }

        public void Update(string playlistId, string snapshotId, IEnumerable<string> trackIds)
        {
            if (string.IsNullOrEmpty(playlistId)) return;

            var ids = new HashSet<string>(StringComparer.Ordinal);
            if (trackIds != null)
            {
                foreach (string id in trackIds)
                {
                    if (!string.IsNullOrEmpty(id)) ids.Add(id);
                }
            }

            lock (_sync)
            {
                _entries[playlistId] = new Entry
                {
                    SnapshotId = snapshotId ?? string.Empty,
                    Complete = true,
                    TrackIds = ids
                };
            }

            Save();
        }

        // A track added from the card is known to be in that playlist even when the full item
        // list has not been read yet. The entry stays incomplete so a later read still fills it.
        public void AddTrack(string playlistId, string trackId)
        {
            if (string.IsNullOrEmpty(playlistId) || string.IsNullOrEmpty(trackId)) return;

            lock (_sync)
            {
                Entry entry;
                if (!_entries.TryGetValue(playlistId, out entry))
                {
                    entry = new Entry
                    {
                        SnapshotId = string.Empty,
                        Complete = false,
                        TrackIds = new HashSet<string>(StringComparer.Ordinal)
                    };
                    _entries[playlistId] = entry;
                }

                if (!entry.TrackIds.Add(trackId)) return;
            }

            Save();
        }

        // A track removed from the card is known to be gone even when the playlist has not been
        // read again. The snapshot stays as it was, so the next scan notices the new snapshot
        // and confirms the removal against Spotify.
        public void RemoveTrack(string playlistId, string trackId)
        {
            if (string.IsNullOrEmpty(playlistId) || string.IsNullOrEmpty(trackId)) return;

            lock (_sync)
            {
                Entry entry;
                if (!_entries.TryGetValue(playlistId, out entry)) return;
                if (!entry.TrackIds.Remove(trackId)) return;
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

        private void Load()
        {
            try
            {
                if (!File.Exists(_path)) return;
                string json = File.ReadAllText(_path, Encoding.UTF8);
                FileModel model = JsonSerializer.Deserialize<FileModel>(json, JsonOptions);
                if (model == null || model.Playlists == null) return;

                foreach (KeyValuePair<string, Entry> pair in model.Playlists)
                {
                    if (string.IsNullOrEmpty(pair.Key) || pair.Value == null) continue;
                    Entry entry = pair.Value;
                    entry.SnapshotId = entry.SnapshotId ?? string.Empty;
                    entry.TrackIds = entry.TrackIds ??
                        new HashSet<string>(StringComparer.Ordinal);
                    _entries[pair.Key] = entry;
                }
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Could not read the cached playlist membership");
                _entries.Clear();
            }
        }

        private void Save()
        {
            try
            {
                string directory = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

                Dictionary<string, Entry> snapshot;
                lock (_sync)
                {
                    snapshot = new Dictionary<string, Entry>(_entries, StringComparer.Ordinal);
                }

                var model = new FileModel { Playlists = snapshot };
                string json = JsonSerializer.Serialize(model, JsonOptions);
                string temp = _path + ".tmp";
                File.WriteAllText(temp, json, new UTF8Encoding(false));
                File.Move(temp, _path, true);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Could not save the cached playlist membership");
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
        }
    }
}
