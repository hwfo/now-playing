using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using Serilog;

namespace NowPlaying
{
    // The playlist menu has to open instantly, so the editable playlist list is kept in a small
    // file next to the settings and refreshed only when it is stale or when the menu asks.
    internal sealed class PlaylistCache
    {
        internal const int MaxAgeMinutes = 60;

        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true
        };

        private readonly string _path;
        private DateTime _fetchedUtc = DateTime.MinValue;
        private List<PlaylistInfo> _playlists = new List<PlaylistInfo>();

        public PlaylistCache(string path = null)
        {
            _path = string.IsNullOrEmpty(path) ? DefaultPath : path;
            Load();
        }

        public static string DefaultPath
        {
            get { return Path.Combine(AppConfig.DirectoryPath, "playlists.json"); }
        }

        public DateTime FetchedUtc
        {
            get { return _fetchedUtc; }
        }

        public List<PlaylistInfo> Snapshot()
        {
            return new List<PlaylistInfo>(_playlists);
        }

        public bool IsFresh(DateTime now)
        {
            if (_playlists.Count == 0 || _fetchedUtc == DateTime.MinValue) return false;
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

        public void Update(List<PlaylistInfo> playlists)
        {
            _playlists = playlists == null ? new List<PlaylistInfo>() : new List<PlaylistInfo>(playlists);
            _fetchedUtc = DateTime.UtcNow;
            Save();
        }

        private void Load()
        {
            try
            {
                if (!File.Exists(_path)) return;
                string json = File.ReadAllText(_path, Encoding.UTF8);
                FileModel model = JsonSerializer.Deserialize<FileModel>(json, JsonOptions);
                if (model == null) return;
                _fetchedUtc = model.FetchedUtc;
                if (model.Playlists == null) return;
                foreach (PlaylistInfo playlist in model.Playlists)
                {
                    if (playlist == null || string.IsNullOrEmpty(playlist.Id)) continue;
                    playlist.Name = playlist.Name ?? string.Empty;
                    playlist.OwnerId = playlist.OwnerId ?? string.Empty;
                    playlist.SnapshotId = playlist.SnapshotId ?? string.Empty;
                    _playlists.Add(playlist);
                }
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Could not read the cached playlist list");
                _playlists = new List<PlaylistInfo>();
                _fetchedUtc = DateTime.MinValue;
            }
        }

        private void Save()
        {
            try
            {
                string directory = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

                var model = new FileModel
                {
                    FetchedUtc = _fetchedUtc,
                    Playlists = _playlists
                };
                string json = JsonSerializer.Serialize(model, JsonOptions);
                string temp = _path + ".tmp";
                File.WriteAllText(temp, json, new UTF8Encoding(false));
                File.Move(temp, _path, true);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Could not save the playlist list");
            }
        }

        private sealed class FileModel
        {
            public DateTime FetchedUtc { get; set; }
            public List<PlaylistInfo> Playlists { get; set; }
        }
    }
}
