using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using Serilog;
using NowPlaying.Core;
using NowPlaying.Infrastructure.Diagnostics;
using NowPlaying.Properties;

namespace NowPlaying.Infrastructure.Storage
{
    // The playlist menu has to open instantly, so the editable playlist list is kept in a small
    // file next to the settings and refreshed only when it is stale or when the menu asks.
    internal sealed partial class PlaylistCache
    {
        internal static int MaxAgeMinutes => RuntimeOptions.Defaults.Spotify.PlaylistMaxAgeMinutes;

        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true
        };

        private readonly string _path;
        private readonly object _sync = new object();
        private readonly object _fileSync = new object();
        private DateTime _fetchedUtc = DateTime.MinValue;
        private List<PlaylistInfo> _playlists = new List<PlaylistInfo>();
        private bool _loadFailed;
        private long _generation;

        public PlaylistCache(string path = null)
        {
            _path = string.IsNullOrEmpty(path) ? DefaultPath : path;
            Load();
        }

        public static string DefaultPath
        {
            get { return Path.Combine(UserSettingsFile.DirectoryPath, "playlists.json"); }
        }

        public DateTime FetchedUtc
        {
            get
            {
                lock (_sync)
                {
                    return _fetchedUtc;
                }
            }
        }

        // True when an existing cache file could not be read or parsed. A missing file is a normal
        // first run, not a failure; a valid file with an empty playlist list is also a success.
        // Startup code must not treat an empty failed load as an authoritative empty playlist list.
        public bool LoadFailed
        {
            get
            {
                lock (_sync)
                {
                    return _loadFailed;
                }
            }
        }

        public List<PlaylistInfo> Snapshot()
        {
            lock (_sync)
            {
                return new List<PlaylistInfo>(_playlists);
            }
        }

        public bool IsFresh(DateTime now)
        {
            lock (_sync)
            {
                if (_playlists.Count == 0 || _fetchedUtc == DateTime.MinValue) return false;
                // A timestamp in the future cannot establish age (for example after a backward
                // clock change). Treat it as stale until a new listing is fetched.
                if (_fetchedUtc > now) return false;
                if (now - _fetchedUtc > TimeSpan.FromMinutes(MaxAgeMinutes)) return false;

                // A cache written before snapshot ids were stored cannot tell whether a playlist
                // changed. Treat it as stale so the next menu open refreshes the list and the
                // membership index.
                foreach (PlaylistInfo playlist in _playlists)
                {
                    if (playlist == null || string.IsNullOrEmpty(playlist.SnapshotId)) return false;
                }

                return true;
            }
        }

        // After a local add/remove, keep the cached list coherent with what Spotify returned.
        // A new snapshot_id keeps the list valid; an empty snapshot_id clears this playlist's
        // snapshot, which makes IsFresh false so the next menu open re-reads the list instead of
        // trusting presentation state that changed underneath it.
        public bool UpdateSnapshot(string playlistId, string snapshotId)
        {
            if (string.IsNullOrEmpty(playlistId)) return false;
            string next = snapshotId ?? string.Empty;
            long generation = 0;
            bool changed = false;
            lock (_sync)
            {
                for (int i = 0; i < _playlists.Count; i++)
                {
                    PlaylistInfo playlist = _playlists[i];
                    if (playlist == null || !string.Equals(playlist.Id, playlistId, StringComparison.Ordinal))
                    {
                        continue;
                    }
                    if (string.Equals(playlist.SnapshotId ?? string.Empty, next, StringComparison.Ordinal))
                    {
                        return true;
                    }
                    playlist.SnapshotId = next;
                    generation = ++_generation;
                    changed = true;
                    break;
                }
                if (!changed) return false;
            }

            Save(generation);
            return true;
        }

        public void Update(List<PlaylistInfo> playlists)
        {
            long generation;
            lock (_sync)
            {
                _playlists = playlists == null ? new List<PlaylistInfo>() : new List<PlaylistInfo>(playlists);
                _fetchedUtc = DateTime.UtcNow;
                _loadFailed = false;
                generation = ++_generation;
            }
            Save(generation);
        }

        // Drops the cached list from memory and disk. Used when the Spotify account/connection
        // changes: a different account must never be shown the previous account's playlists.
        // Takes the file lock so an in-flight Save either finishes before the delete or, if it was
        // queued behind this clear, observes the cleared generation and does not write old data.
        public void Clear()
        {
            lock (_fileSync)
            {
                lock (_sync)
                {
                    _playlists = new List<PlaylistInfo>();
                    _fetchedUtc = DateTime.MinValue;
                    _loadFailed = false;
                    _generation++;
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
                    Log.Error(ex, "Could not delete the cached playlist list at {Path}", _path);
                }
            }
        }

        private void Load()
        {
            _loadFailed = false;
            try
            {
                string json = File.ReadAllText(_path, Encoding.UTF8);
                FileModel model = JsonSerializer.Deserialize<FileModel>(json, JsonOptions);
                if (model == null || model.Playlists == null)
                {
                    Log.Warning("Could not read the cached playlist list: the file is empty or malformed");
                    _loadFailed = true;
                    _fetchedUtc = DateTime.MinValue;
                    _playlists = new List<PlaylistInfo>();
                    return;
                }

                DateTime fetchedUtc = model.FetchedUtc;
                if (fetchedUtc > DateTime.UtcNow)
                {
                    // Do not let a future timestamp keep an old list fresh after a clock change.
                    Log.Warning("The cached playlist list has a timestamp in the future; treating it as stale");
                    fetchedUtc = DateTime.MinValue;
                }

                _fetchedUtc = fetchedUtc;
                int rejected = 0;
                foreach (PlaylistInfo playlist in model.Playlists)
                {
                    if (playlist == null || string.IsNullOrEmpty(playlist.Id))
                    {
                        rejected++;
                        continue;
                    }
                    playlist.Name = playlist.Name ?? string.Empty;
                    playlist.OwnerId = playlist.OwnerId ?? string.Empty;
                    playlist.SnapshotId = playlist.SnapshotId ?? string.Empty;
                    _playlists.Add(playlist);
                }
                if (rejected > 0) Log.Warning("Ignored {Count} invalid cached playlist entries at {Path}", rejected, _path);
            }
            catch (Exception ex) when (ex is FileNotFoundException || ex is DirectoryNotFoundException)
            {
            }
            catch (Exception ex)
            {
                SafeFailureLog.Write(Serilog.Events.LogEventLevel.Warning, "Reading the cached playlist list at " + _path, ex);
                _loadFailed = true;
                _playlists = new List<PlaylistInfo>();
                _fetchedUtc = DateTime.MinValue;
            }
        }

        // Writes the snapshot captured for expectedGeneration. A Clear or newer Update while this
        // write is queued bumps the generation, so a delayed Save for an old account/list cannot
        // overwrite the cleared state. The file lock keeps each write atomic with respect to Clear.
        private void Save(long expectedGeneration)
        {
            lock (_fileSync)
            {
                DateTime fetchedUtc;
                List<PlaylistInfo> playlists;
                lock (_sync)
                {
                    if (expectedGeneration != _generation) return;
                    fetchedUtc = _fetchedUtc;
                    playlists = new List<PlaylistInfo>(_playlists.Count);
                    foreach (PlaylistInfo playlist in _playlists)
                    {
                        playlists.Add(ClonePlaylist(playlist));
                    }
                }

                try
                {
                    string directory = Path.GetDirectoryName(_path);
                    if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

                    var model = new FileModel
                    {
                        FetchedUtc = fetchedUtc,
                        Playlists = playlists
                    };
                    string json = JsonSerializer.Serialize(model, JsonOptions);
                    string temp = _path + ".tmp";
                    File.WriteAllText(temp, json, new UTF8Encoding(false));
                    File.Move(temp, _path, true);
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "Could not save the playlist list at {Path}", _path);
                }
            }
        }

        private static PlaylistInfo ClonePlaylist(PlaylistInfo playlist)
        {
            if (playlist == null) return null;
            return new PlaylistInfo
            {
                Id = playlist.Id,
                Name = playlist.Name,
                OwnerId = playlist.OwnerId,
                SnapshotId = playlist.SnapshotId,
                Collaborative = playlist.Collaborative
            };
        }
    }
}
