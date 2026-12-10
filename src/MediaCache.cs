using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Serilog;

namespace NowPlaying
{
    // Now-playing metadata is cached per track. Covers are content-addressed: one file per
    // unique image, shared by every track that uses it, and deleted only when the last entry
    // that references it is gone.
    internal sealed class MediaCache
    {
        private const int MaxEntries = 300;
        private const long MaxBytes = 200L * 1024 * 1024;

        private readonly string _directory;
        private readonly string _indexPath;
        private readonly object _sync = new object();
        private readonly Dictionary<string, Entry> _entries =
            new Dictionary<string, Entry>(StringComparer.Ordinal);

        public MediaCache(string directory = null)
        {
            if (!string.IsNullOrEmpty(directory))
            {
                _directory = directory;
            }
            else
            {
                string local = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "NowPlaying", "cache");
                string roaming = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "NowPlaying");
                _directory = TryPrepare(local) ? local : roaming;
            }

            _indexPath = Path.Combine(_directory, "index.json");
            Load();
        }

        private static bool TryPrepare(string directory)
        {
            try
            {
                Directory.CreateDirectory(directory);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public bool TryEnrich(TrackInfo info)
        {
            if (info == null || string.IsNullOrEmpty(info.Key)) return false;
            lock (_sync)
            {
                Entry entry;
                if (!_entries.TryGetValue(info.Key, out entry)) return false;

                if (!info.Year.HasValue) info.Year = entry.Year;
                if (!info.HasCover && !string.IsNullOrEmpty(entry.CoverFile) &&
                    (string.IsNullOrEmpty(info.CoverUrl) ||
                     string.Equals(entry.CoverUrl, info.CoverUrl, StringComparison.Ordinal)))
                {
                    info.CoverBytes = ReadCover(entry.CoverFile);
                }
                if (string.IsNullOrEmpty(info.SpotifyId) &&
                    string.Equals(info.Source, "local", StringComparison.Ordinal) &&
                    !string.IsNullOrEmpty(entry.SpotifyId))
                {
                    // The resolved id belongs to the same local song, so a replay never has to
                    // search Spotify again just to show the heart and playlist state.
                    info.SpotifyId = entry.SpotifyId;
                }
                if (string.IsNullOrEmpty(info.Title)) info.Title = entry.Title;
                if (string.IsNullOrEmpty(info.Artist)) info.Artist = entry.Artist;
                if (string.IsNullOrEmpty(info.Album)) info.Album = entry.Album;
                return true;
            }
        }

        public byte[] GetCover(string key, string coverUrl)
        {
            if (string.IsNullOrEmpty(key)) return null;
            lock (_sync)
            {
                Entry entry;
                if (!_entries.TryGetValue(key, out entry)) return null;
                if (!string.Equals(entry.CoverUrl, coverUrl, StringComparison.Ordinal)) return null;
                return ReadCover(entry.CoverFile);
            }
        }

        public void Put(TrackInfo info)
        {
            try
            {
                Directory.CreateDirectory(_directory);
            }
            catch
            {
                return;
            }

            if (info == null || !info.HasSession || string.IsNullOrEmpty(info.Key)) return;

            lock (_sync)
            {
                Entry previous;
                _entries.TryGetValue(info.Key, out previous);

                // A local frame that has not been resolved yet must not erase the Spotify id
                // learned earlier for the same song.
                string spotifyId = string.IsNullOrEmpty(info.SpotifyId) && previous != null
                    ? previous.SpotifyId ?? string.Empty
                    : info.SpotifyId ?? string.Empty;

                if (previous != null &&
                    (previous.ContentAddressed ||
                     string.IsNullOrEmpty(previous.CoverFile) ||
                     !info.HasCover) &&
                    string.Equals(previous.Title, info.Title ?? string.Empty, StringComparison.Ordinal) &&
                    string.Equals(previous.Artist, info.Artist ?? string.Empty, StringComparison.Ordinal) &&
                    string.Equals(previous.Album, info.Album ?? string.Empty, StringComparison.Ordinal) &&
                    previous.Year == info.Year &&
                    string.Equals(previous.CoverUrl, info.CoverUrl ?? string.Empty, StringComparison.Ordinal) &&
                    string.Equals(previous.SpotifyId ?? string.Empty, spotifyId, StringComparison.Ordinal) &&
                    (!info.HasCover || !string.IsNullOrEmpty(previous.CoverFile)))
                {
                    previous.LastSeenUtc = DateTime.UtcNow;
                    return;
                }

                var entry = new Entry
                {
                    Key = info.Key,
                    Title = info.Title ?? string.Empty,
                    Artist = info.Artist ?? string.Empty,
                    Album = info.Album ?? string.Empty,
                    Year = info.Year,
                    CoverUrl = info.CoverUrl ?? string.Empty,
                    SpotifyId = spotifyId,
                    CoverFile = previous == null ? null : previous.CoverFile,
                    ContentAddressed = previous != null && previous.ContentAddressed,
                    LastSeenUtc = DateTime.UtcNow
                };

                if (info.HasCover)
                {
                    string file = CoverFileName(info.CoverBytes);
                    if (WriteCover(file, info.CoverBytes))
                    {
                        entry.CoverFile = file;
                        entry.ContentAddressed = true;
                    }
                }

                _entries[info.Key] = entry;

                // The file is shared by every track with the same cover, so it may only be
                // deleted once no remaining entry points at it.
                if (previous != null && !string.IsNullOrEmpty(previous.CoverFile) &&
                    !string.Equals(previous.CoverFile, entry.CoverFile, StringComparison.OrdinalIgnoreCase))
                {
                    TryDeleteCover(previous.CoverFile);
                }

                Trim();
                Save();
            }
        }

        public void Remove(string key)
        {
            if (string.IsNullOrEmpty(key)) return;
            lock (_sync)
            {
                Entry entry;
                if (!_entries.TryGetValue(key, out entry)) return;
                _entries.Remove(key);
                TryDeleteCover(entry.CoverFile);
                Save();
            }
        }

        private void Load()
        {
            try
            {
                if (!File.Exists(_indexPath)) return;
                string json = File.ReadAllText(_indexPath, Encoding.UTF8);
                var entries = JsonSerializer.Deserialize<List<Entry>>(json);
                if (entries == null) return;
                bool changed = false;
                foreach (Entry entry in entries)
                {
                    if (entry == null || string.IsNullOrEmpty(entry.Key)) continue;
                    if (!string.IsNullOrEmpty(entry.CoverFile))
                    {
                        if (!File.Exists(Path.Combine(_directory, entry.CoverFile)))
                        {
                            entry.CoverFile = null;
                            entry.ContentAddressed = false;
                            changed = true;
                        }
                        else if (!entry.ContentAddressed)
                        {
                            string migrated = MigrateCoverToContentAddress(entry.CoverFile);
                            if (migrated != null)
                            {
                                entry.CoverFile = migrated;
                                entry.ContentAddressed = true;
                                changed = true;
                            }
                        }
                    }
                    _entries[entry.Key] = entry;
                }
                if (changed) Save();
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Could not load the media cache");
            }
        }

        // Covers written by older builds were named after the track and the cover URL, so the
        // same album art could exist several times. Reading the file once lets it move to its
        // content-addressed name; when that name already exists the old file is simply dropped.
        // A failed migration keeps the old name and is retried on the next start.
        private string MigrateCoverToContentAddress(string coverFile)
        {
            try
            {
                string source = Path.Combine(_directory, coverFile);
                byte[] bytes = File.ReadAllBytes(source);
                string target = CoverFileName(bytes);
                if (string.Equals(target, coverFile, StringComparison.OrdinalIgnoreCase)) return coverFile;

                string targetPath = Path.Combine(_directory, target);
                File.Move(source, targetPath, true);
                return target;
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Could not deduplicate a cached cover file");
                return null;
            }
        }

        private void Save()
        {
            try
            {
                Directory.CreateDirectory(_directory);
                string json = JsonSerializer.Serialize(_entries.Values.ToList(),
                    new JsonSerializerOptions { WriteIndented = false });
                string temp = _indexPath + ".tmp";
                File.WriteAllText(temp, json, new UTF8Encoding(false));
                File.Move(temp, _indexPath, true);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Could not save the media cache");
            }
        }

        private void Trim()
        {
            try
            {
                Directory.CreateDirectory(_directory);
                var ordered = _entries.Values.OrderByDescending(e => e.LastSeenUtc).ToList();
                long total = 0;
                var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var countedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var remove = new List<Entry>();

                foreach (Entry entry in ordered)
                {
                    // A shared cover counts once, no matter how many tracks reference it. A
                    // file is only counted when an entry that keeps it is kept.
                    long size = 0;
                    bool shared = !string.IsNullOrEmpty(entry.CoverFile) &&
                                  countedFiles.Contains(entry.CoverFile);
                    if (!shared) size = CoverSize(entry.CoverFile);

                    if (keep.Count >= MaxEntries || total + size > MaxBytes)
                    {
                        remove.Add(entry);
                        continue;
                    }

                    keep.Add(entry.Key);
                    total += size;
                    if (!string.IsNullOrEmpty(entry.CoverFile)) countedFiles.Add(entry.CoverFile);
                }

                foreach (Entry entry in remove) _entries.Remove(entry.Key);
                foreach (Entry entry in remove) TryDeleteCover(entry.CoverFile);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Could not trim the media cache");
            }
        }

        private byte[] ReadCover(string file)
        {
            if (string.IsNullOrEmpty(file)) return null;
            try
            {
                string path = Path.Combine(_directory, file);
                return File.Exists(path) ? File.ReadAllBytes(path) : null;
            }
            catch
            {
                return null;
            }
        }

        private bool WriteCover(string file, byte[] bytes)
        {
            if (string.IsNullOrEmpty(file) || bytes == null || bytes.Length == 0) return false;
            try
            {
                Directory.CreateDirectory(_directory);
                string path = Path.Combine(_directory, file);
                if (!File.Exists(path) || new FileInfo(path).Length != bytes.Length)
                {
                    string temp = path + ".tmp";
                    File.WriteAllBytes(temp, bytes);
                    File.Move(temp, path, true);
                }
                return true;
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Could not cache an album cover");
                return false;
            }
        }

        // Naming the file after the image bytes means every track that uses the same cover
        // points at the same file, and the format suffix can come from the same bytes.
        private static string CoverFileName(byte[] bytes)
        {
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(bytes);
                var builder = new StringBuilder(hash.Length * 2);
                foreach (byte b in hash) builder.Append(b.ToString("x2"));
                return builder.ToString() + CoverExtension(bytes);
            }
        }

        // The cached file holds the original bytes from Spotify's CDN or the Windows media
        // session, so its name follows the signature it actually carries. ".img" stays the
        // fallback for bytes this does not recognize; every reader goes through index.json.
        private static string CoverExtension(byte[] bytes)
        {
            if (bytes == null || bytes.Length < 2) return ".img";

            if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
            {
                return ".jpg";
            }
            if (bytes.Length >= 8 &&
                bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47 &&
                bytes[4] == 0x0D && bytes[5] == 0x0A && bytes[6] == 0x1A && bytes[7] == 0x0A)
            {
                return ".png";
            }
            if (bytes.Length >= 4 &&
                bytes[0] == (byte)'G' && bytes[1] == (byte)'I' &&
                bytes[2] == (byte)'F' && bytes[3] == (byte)'8')
            {
                return ".gif";
            }
            if (bytes.Length >= 2 && bytes[0] == (byte)'B' && bytes[1] == (byte)'M')
            {
                return ".bmp";
            }
            if (bytes.Length >= 12 &&
                bytes[0] == (byte)'R' && bytes[1] == (byte)'I' &&
                bytes[2] == (byte)'F' && bytes[3] == (byte)'F' &&
                bytes[8] == (byte)'W' && bytes[9] == (byte)'E' &&
                bytes[10] == (byte)'B' && bytes[11] == (byte)'P')
            {
                return ".webp";
            }

            return ".img";
        }

        private long CoverSize(string file)
        {
            if (string.IsNullOrEmpty(file)) return 0;
            try
            {
                string path = Path.Combine(_directory, file);
                return File.Exists(path) ? new FileInfo(path).Length : 0;
            }
            catch
            {
                return 0;
            }
        }

        private bool IsCoverFileReferenced(string file)
        {
            if (string.IsNullOrEmpty(file)) return false;
            foreach (Entry entry in _entries.Values)
            {
                if (string.Equals(entry.CoverFile, file, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private void TryDeleteCover(string file)
        {
            if (string.IsNullOrEmpty(file)) return;
            if (IsCoverFileReferenced(file)) return;
            TryDelete(file);
        }

        private void TryDelete(string file)
        {
            if (string.IsNullOrEmpty(file)) return;
            try
            {
                string path = Path.Combine(_directory, file);
                if (File.Exists(path)) File.Delete(path);
            }
            catch
            {
            }
        }

        private sealed class Entry
        {
            public Entry()
            {
            }

            public string Key { get; set; }
            public string Title { get; set; }
            public string Artist { get; set; }
            public string Album { get; set; }
            public int? Year { get; set; }
            public string CoverUrl { get; set; }
            public string SpotifyId { get; set; }
            public string CoverFile { get; set; }
            public bool ContentAddressed { get; set; }
            public DateTime LastSeenUtc { get; set; }
        }
    }
}
