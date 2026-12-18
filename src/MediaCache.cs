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
    // Runtime limits for MediaCache. Production keeps the documented 300 tracks / 200 MB caps;
    // tests use tiny values to exercise eviction and byte limits without real cover images.
    internal sealed class MediaCacheOptions
    {
        internal const int DefaultMaxEntries = 300;
        internal const long DefaultMaxBytes = 200L * 1024 * 1024;

        public int MaxEntries { get; set; } = DefaultMaxEntries;
        public long MaxBytes { get; set; } = DefaultMaxBytes;
        public TimeProvider Clock { get; set; } = TimeProvider.System;
    }

    // Now-playing metadata is cached per track. Covers are content-addressed: one file per
    // unique image, shared by every track that uses it, and deleted only when the last entry
    // that references it is gone.
    internal sealed class MediaCache
    {
        private const string IndexFileName = "index.json";
        private const int HashHexLength = 64;
        private static readonly string[] CoverExtensions = { ".jpg", ".png", ".gif", ".bmp", ".webp", ".img" };
        private static readonly string[] ReservedDeviceNames =
        {
            "CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
        };
        private static readonly char[] InvalidFileNameChars = Path.GetInvalidFileNameChars();

        private readonly string _directory;
        private readonly string _indexPath;
        private readonly object _sync = new object();
        private readonly Dictionary<string, Entry> _entries =
            new Dictionary<string, Entry>(StringComparer.Ordinal);
        // Cover files that became unreferenced in memory. They are deleted only after the index
        // that no longer names them has been saved successfully, so a failed save cannot leave
        // the on-disk index pointing at files that were already deleted.
        private readonly HashSet<string> _pendingDeletes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly int _maxEntries;
        private readonly long _maxBytes;
        private readonly TimeProvider _timeProvider;
        private bool _dirty;
        private int _coverFileReadCount;

        // The cover bytes most recently read or written. At most one cover is retained, so the
        // current track does not need to be re-read from disk on every poll; the file's existence,
        // length and write time are still checked so an externally deleted or changed file is
        // noticed. Cover byte arrays are shared and treated as immutable.
        private string _hotCoverFile;
        private byte[] _hotCoverBytes;
        private long _hotCoverLength;
        private DateTime _hotCoverWriteUtc;
        private readonly LogThrottle _warnings = new LogThrottle();

        public MediaCache(string directory = null)
            : this(directory, new MediaCacheOptions())
        {
        }

        internal MediaCache(string directory, MediaCacheOptions options)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            if (options.MaxEntries < 0) throw new ArgumentOutOfRangeException(nameof(options.MaxEntries));
            if (options.MaxBytes < 0) throw new ArgumentOutOfRangeException(nameof(options.MaxBytes));
            _maxEntries = options.MaxEntries;
            _maxBytes = options.MaxBytes;
            _timeProvider = options.Clock ?? TimeProvider.System;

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

            _indexPath = Path.Combine(_directory, IndexFileName);
            Load();
        }

        private DateTime UtcNow
        {
            get { return _timeProvider.GetUtcNow().UtcDateTime; }
        }

        internal int EntryCount
        {
            get { lock (_sync) { return _entries.Count; } }
        }

        // Number of full cover reads from disk for cache lookups (hot-cache hits and missing files
        // do not count). Exposed for the cache tests so the per-poll read reduction can be asserted.
        internal int CoverFileReadCount
        {
            get { lock (_sync) { return _coverFileReadCount; } }
        }

        private static bool TryPrepare(string directory)
        {
            try
            {
                Directory.CreateDirectory(directory);
                return true;
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Could not prepare the media cache at {Path}; using the roaming cache", directory);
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
                if (string.IsNullOrEmpty(info.Title)) info.Title = entry.Title;
                if (string.IsNullOrEmpty(info.Artist)) info.Artist = entry.Artist;
                if (string.IsNullOrEmpty(info.Album)) info.Album = entry.Album;

                Touch(entry);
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
                byte[] bytes = ReadCover(entry.CoverFile);
                if (bytes != null) Touch(entry);
                return bytes;
            }
        }

        public void Put(TrackInfo info)
        {
            try
            {
                Directory.CreateDirectory(_directory);
                _warnings.ResetCategory("prepare");
            }
            catch (Exception ex)
            {
                _warnings.LogOnce(LogThrottle.FailureKey("prepare", ex),
                    () => Log.Warning(ex, "Could not prepare the media cache at {Path}", _directory));
                return;
            }

            if (info == null || !info.HasSession || string.IsNullOrEmpty(info.Key)) return;

            lock (_sync)
            {
                Entry previous;
                _entries.TryGetValue(info.Key, out previous);

                string incomingUrl = info.CoverUrl ?? string.Empty;
                string coverUrl = incomingUrl;
                if (string.IsNullOrEmpty(incomingUrl) && previous != null &&
                    !string.IsNullOrEmpty(previous.CoverUrl))
                {
                    // Local frames have no URL. Keep a resolved API URL (like the preserved Spotify
                    // id) so switching back to the API source does not lose it or re-download art.
                    coverUrl = previous.CoverUrl;
                }

                byte[] coverBytes = info.HasCover ? info.CoverBytes : null;
                if (string.IsNullOrEmpty(incomingUrl) && previous != null &&
                    !string.IsNullOrEmpty(previous.CoverUrl) && HasUsableCoverFile(previous))
                {
                    // Cover reconciliation:
                    // - An incoming API cover (non-empty URL) with bytes always replaces the stored
                    //   cover, even for the same key/URL, so changed CDN art is refreshed.
                    // - A local frame (empty URL) with no usable stored API cover caches its bytes
                    //   (including when the previous entry only had an API URL but no cover file).
                    // - A local thumbnail must not replace a valid stored high-resolution API cover,
                    //   so the API URL and cover file survive an API -> local -> API switch.
                    coverBytes = null;
                }

                string expectedCoverFile = coverBytes != null ? CoverFileName(coverBytes) : null;
                // A frame without a year (for example a local frame captured before an earlier
                // lookup finished) must not erase the year already learned for this track, just
                // as a local frame without a cover does not erase the cached cover.
                int? year = info.Year ?? (previous != null ? previous.Year : null);
                bool metadataEqual =
                    previous != null &&
                    string.Equals(previous.Title, info.Title ?? string.Empty, StringComparison.Ordinal) &&
                    string.Equals(previous.Artist, info.Artist ?? string.Empty, StringComparison.Ordinal) &&
                    string.Equals(previous.Album, info.Album ?? string.Empty, StringComparison.Ordinal) &&
                    previous.Year == year &&
                    string.Equals(previous.CoverUrl, coverUrl, StringComparison.Ordinal);

                bool coverUnchanged;
                if (coverBytes == null)
                {
                    // No cover bytes to store (a frame without a cover, or a local thumbnail kept
                    // out of a stored API cover): preserve the previous cover as before.
                    coverUnchanged = true;
                }
                else
                {
                    // The fast path may only skip the write when the stored content-addressed file
                    // is exactly the one these bytes hash to and the file still exists at runtime.
                    // A changed image, a missing file or a legacy/unknown reference falls through.
                    coverUnchanged = previous != null &&
                        previous.ContentAddressed &&
                        !string.IsNullOrEmpty(previous.CoverFile) &&
                        string.Equals(previous.CoverFile, expectedCoverFile, StringComparison.Ordinal) &&
                        CoverFileExists(expectedCoverFile, coverBytes.Length);
                }

                if (metadataEqual && coverUnchanged)
                {
                    // A hit only refreshes recency in memory. Mark the index dirty so Flush (on
                    // app exit) persists it, without writing the index on every poll.
                    Touch(previous);
                    return;
                }

                var entry = new Entry
                {
                    Key = info.Key,
                    Title = info.Title ?? string.Empty,
                    Artist = info.Artist ?? string.Empty,
                    Album = info.Album ?? string.Empty,
                    Year = year,
                    CoverUrl = coverUrl,
                    CoverFile = previous == null ? null : previous.CoverFile,
                    ContentAddressed = previous != null && previous.ContentAddressed,
                    LastSeenUtc = UtcNow
                };

                if (coverBytes != null && WriteCover(expectedCoverFile, coverBytes))
                {
                    entry.CoverFile = expectedCoverFile;
                    entry.ContentAddressed = true;
                }

                _entries[info.Key] = entry;
                _dirty = true;

                // The file is shared by every track with the same cover, so it may only be
                // deleted once no remaining entry points at it. Deletion is deferred until after
                // the new index is saved successfully.
                if (previous != null && !string.IsNullOrEmpty(previous.CoverFile) &&
                    !string.Equals(previous.CoverFile, entry.CoverFile, StringComparison.OrdinalIgnoreCase))
                {
                    QueueCoverForDeletion(previous.CoverFile);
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
                QueueCoverForDeletion(entry.CoverFile);
                _dirty = true;
                Save();
            }
        }

        // Persists recency/other in-memory changes that are deliberately not written on every
        // poll. TrayAppContext calls this from its final shutdown step. A failed save stays dirty
        // so a later flush can retry.
        public void Flush()
        {
            lock (_sync)
            {
                if (_dirty) Save();
            }
        }

        private void Load()
        {
            List<Entry> rawEntries;
            try
            {
                string json = File.ReadAllText(_indexPath, Encoding.UTF8);
                rawEntries = JsonSerializer.Deserialize<List<Entry>>(json);
            }
            catch (Exception ex) when (IsMissing(ex))
            {
                return;
            }
            catch (Exception ex)
            {
                // A corrupt or unreadable index must not trigger the orphan sweep: the covers on
                // disk may still belong to the entries that could not be read.
                SafeFailureLog.Write(Serilog.Events.LogEventLevel.Warning, "Reading the media cache index at " + _indexPath, ex);
                return;
            }

            if (rawEntries == null)
            {
                Log.Warning("Could not load the media cache: the index is not a list of entries");
                return;
            }

            try
            {
                bool changed = false;
                int rejected = 0;

                foreach (Entry entry in rawEntries)
                {
                    if (entry == null || string.IsNullOrEmpty(entry.Key))
                    {
                        rejected++;
                        changed = true;
                        continue;
                    }

                    if (!string.IsNullOrEmpty(entry.CoverFile))
                    {
                        string coverFile = entry.CoverFile;
                        if (!IsSafeCoverFile(coverFile))
                        {
                            // A tampered or corrupt path must never be read, moved or deleted.
                            // Skip the entry rather than trusting any part of it.
                            rejected++;
                            changed = true;
                            continue;
                        }

                        string sourcePath = CoverPath(coverFile, allowLegacy: true);
                        long coverLength = sourcePath == null ? 0 : InspectCover(coverFile, allowLegacy: true);
                        if (coverLength == 0)
                        {
                            entry.CoverFile = null;
                            entry.ContentAddressed = false;
                            changed = true;
                        }
                        else if (coverLength > 0 && (!IsGeneratedCoverFile(coverFile) || !entry.ContentAddressed))
                        {
                            // Legacy names and stale content-addressed markers are migrated by
                            // copying the bytes to their content-addressed name. The old file is
                            // queued for deletion and only removed once the index that references
                            // the new name has been saved successfully.
                            byte[] bytes = ReadLegacyCover(coverFile);
                            if (bytes == null)
                            {
                                // Reading failed: keep the old reference so the next start retries;
                                // it is not read this session unless the name is generated-shaped.
                            }
                            else if (bytes.Length == 0)
                            {
                                entry.CoverFile = null;
                                entry.ContentAddressed = false;
                                QueueCoverForDeletion(coverFile);
                                changed = true;
                            }
                            else
                            {
                                string target = CoverFileName(bytes);
                                if (string.Equals(target, coverFile, StringComparison.Ordinal))
                                {
                                    entry.ContentAddressed = true;
                                    changed = true;
                                }
                                else if (WriteCover(target, bytes))
                                {
                                    entry.CoverFile = target;
                                    entry.ContentAddressed = true;
                                    QueueCoverForDeletion(coverFile);
                                    changed = true;
                                }
                            }
                        }
                    }

                    // Duplicate keys keep the last entry, matching the dictionary assignment the
                    // cache has always used; mark the index dirty so the duplicates are cleaned.
                    if (_entries.ContainsKey(entry.Key)) changed = true;
                    _entries[entry.Key] = entry;
                }

                if (rawEntries.Count > 0 && _entries.Count == 0)
                {
                    // The index parsed as JSON but contained nothing usable. Treat it like an
                    // unreadable index and preserve the covers instead of overwriting the index
                    // and sweeping what may be their only references.
                    Log.Warning("Could not load the media cache: no valid entries in the index");
                    return;
                }

                if (Trim()) changed = true;
                if (rejected > 0)
                {
                    Log.Warning("Ignored {Count} invalid media cache entries", rejected);
                }

                if (changed)
                {
                    if (Save()) SweepUnreferencedFiles();
                }
                else
                {
                    SweepUnreferencedFiles();
                }
            }
            catch (Exception ex)
            {
                // Avoid leaving a partially loaded index in memory; covers stay untouched.
                Log.Warning(ex, "Could not load the media cache");
                _entries.Clear();
                _pendingDeletes.Clear();
            }
        }

        private bool Save()
        {
            try
            {
                Directory.CreateDirectory(_directory);
                string json = JsonSerializer.Serialize(_entries.Values.ToList(),
                    new JsonSerializerOptions { WriteIndented = false });
                string temp = _indexPath + ".tmp";
                File.WriteAllText(temp, json, new UTF8Encoding(false));
                File.Move(temp, _indexPath, true);
                _dirty = false;
                FlushPendingDeletes();
                _warnings.ResetCategory("save");
                return true;
            }
            catch (Exception ex)
            {
                _dirty = true;
                _warnings.LogOnce(LogThrottle.FailureKey("save", ex),
                    () => Log.Warning(ex, "Could not save the media cache index at {Path}", _indexPath));
                return false;
            }
        }

        // Returns true when entries had to be removed. Removed entries' cover files are queued
        // for deletion after the trimmed index is saved (or removed earlier if the caller saves).
        private bool Trim()
        {
            try
            {
                var ordered = _entries.Values
                    .OrderByDescending(e => e.LastSeenUtc)
                    .ThenBy(e => e.Key, StringComparer.Ordinal)
                    .ToList();
                long total = 0;
                var keep = new HashSet<string>(StringComparer.Ordinal);
                var countedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var remove = new List<Entry>();

                foreach (Entry entry in ordered)
                {
                    if (keep.Count >= _maxEntries)
                    {
                        remove.Add(entry);
                        continue;
                    }

                    // A shared cover counts once, no matter how many tracks reference it. A
                    // file is only counted when an entry that keeps it is kept.
                    long size = 0;
                    bool shared = !string.IsNullOrEmpty(entry.CoverFile) &&
                                  countedFiles.Contains(entry.CoverFile);
                    if (!shared) size = CoverSize(entry.CoverFile);

                    if (total + size > _maxBytes)
                    {
                        remove.Add(entry);
                        continue;
                    }

                    keep.Add(entry.Key);
                    total += size;
                    if (!string.IsNullOrEmpty(entry.CoverFile)) countedFiles.Add(entry.CoverFile);
                }

                if (remove.Count == 0) return false;

                foreach (Entry entry in remove)
                {
                    _entries.Remove(entry.Key);
                    QueueCoverForDeletion(entry.CoverFile);
                }
                return true;
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Could not trim the media cache");
                return false;
            }
        }

        private void Touch(Entry entry)
        {
            entry.LastSeenUtc = UtcNow;
            _dirty = true;
        }

        // Removes orphans and stale temp files after a valid index has been loaded. Never called
        // when the index was missing, corrupt or had no usable entries.
        private void SweepUnreferencedFiles()
        {
            try
            {
                foreach (string path in Directory.EnumerateFiles(_directory))
                {
                    string name = Path.GetFileName(path);
                    if (name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                    {
                        TryDeletePath(path);
                        continue;
                    }
                    if (!IsSafeCoverFile(name)) continue;
                    if (IsCoverFileReferenced(name)) continue;
                    TryDeletePath(path);
                }
            }
            catch (DirectoryNotFoundException)
            {
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Could not clean up the media cache");
            }
        }

        private void FlushPendingDeletes()
        {
            if (_pendingDeletes.Count == 0) return;
            string[] queued = _pendingDeletes.ToArray();
            _pendingDeletes.Clear();
            foreach (string file in queued)
            {
                if (IsCoverFileReferenced(file)) continue;
                TryDeleteCoverFile(file);
            }
        }

        private void QueueCoverForDeletion(string file)
        {
            if (string.IsNullOrEmpty(file)) return;
            if (!IsSafeCoverFile(file)) return;
            _pendingDeletes.Add(file);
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

        private bool TryDeleteCoverFile(string file)
        {
            string path = CoverPath(file, allowLegacy: true);
            if (path == null) return false;
            try
            {
                File.Delete(path);
                ForgetHotCover(file);
                _warnings.ResetCategory("delete");
                return true;
            }
            catch (DirectoryNotFoundException)
            {
                return true;
            }
            catch (Exception ex)
            {
                _warnings.LogOnce(LogThrottle.FailureKey("delete", ex),
                    () => Log.Warning(ex, "Could not remove cached cover at {Path}", path));
                return false;
            }
        }

        private void TryDeletePath(string path)
        {
            string name = Path.GetFileName(path);
            try
            {
                File.Delete(path);
                ForgetHotCover(name);
                _warnings.ResetCategory("cleanup");
            }
            catch (DirectoryNotFoundException)
            {
            }
            catch (Exception ex)
            {
                _warnings.LogOnce(LogThrottle.FailureKey("cleanup", ex),
                    () => Log.Warning(ex, "Could not remove media cache artifact at {Path}", path));
            }
        }

        private byte[] ReadCover(string file)
        {
            string path = CoverPath(file, allowLegacy: false);
            if (path == null) return null;
            try
            {
                var disk = new FileInfo(path);
                long length = disk.Length;
                if (_hotCoverBytes != null &&
                    string.Equals(_hotCoverFile, file, StringComparison.OrdinalIgnoreCase) &&
                    length == _hotCoverLength &&
                    disk.LastWriteTimeUtc == _hotCoverWriteUtc)
                {
                    _warnings.ResetCategory("read|" + file);
                    return _hotCoverBytes;
                }

                byte[] bytes = File.ReadAllBytes(path);
                if (bytes.Length == 0) throw new InvalidDataException("Cached cover is empty");
                _coverFileReadCount++;
                RememberHotCover(file, bytes, disk.LastWriteTimeUtc);
                _warnings.ResetCategory("read|" + file);
                return bytes;
            }
            catch (Exception ex) when (IsMissing(ex))
            {
                ForgetHotCover(file);
                return null;
            }
            catch (Exception ex)
            {
                _warnings.LogOnce(LogThrottle.FailureKey("read|" + file, ex),
                    () => Log.Warning(ex, "Could not read the cached cover at {Path}", path));
                return null;
            }
        }

        private bool WriteCover(string file, byte[] bytes)
        {
            if (!IsGeneratedCoverFile(file) || bytes == null || bytes.Length == 0) return false;
            string path = CoverPath(file, allowLegacy: false);
            if (path == null) return false;
            try
            {
                Directory.CreateDirectory(_directory);
                var disk = new FileInfo(path);
                if (ReadCoverLength(disk) != bytes.Length)
                {
                    string temp = path + ".tmp";
                    File.WriteAllBytes(temp, bytes);
                    File.Move(temp, path, true);
                    disk.Refresh();
                }
                RememberHotCover(file, bytes, disk.Exists ? disk.LastWriteTimeUtc : DateTime.MinValue);
                _warnings.ResetCategory("write|" + file);
                return true;
            }
            catch (Exception ex)
            {
                _warnings.LogOnce(LogThrottle.FailureKey("write|" + file, ex),
                    () => Log.Warning(ex, "Could not cache an album cover at {Path}", path));
                return false;
            }
        }

        private void RememberHotCover(string file, byte[] bytes, DateTime writeUtc)
        {
            if (string.IsNullOrEmpty(file) || bytes == null || bytes.Length == 0)
            {
                ForgetHotCover(file);
                return;
            }
            _hotCoverFile = file;
            _hotCoverBytes = bytes;
            _hotCoverLength = bytes.Length;
            _hotCoverWriteUtc = writeUtc;
        }

        private void ForgetHotCover(string file)
        {
            if (string.IsNullOrEmpty(file)) return;
            if (!string.Equals(_hotCoverFile, file, StringComparison.OrdinalIgnoreCase)) return;
            _hotCoverFile = null;
            _hotCoverBytes = null;
            _hotCoverLength = 0;
            _hotCoverWriteUtc = DateTime.MinValue;
        }

        private byte[] ReadLegacyCover(string file)
        {
            string path = CoverPath(file, allowLegacy: true);
            if (path == null) return null;
            try
            {
                return File.ReadAllBytes(path);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Could not deduplicate a cached cover file");
                return null;
            }
        }

        private long CoverSize(string file)
        {
            return Math.Max(0, InspectCover(file, allowLegacy: true));
        }

        private bool HasUsableCoverFile(Entry entry)
        {
            return entry != null && InspectCover(entry.CoverFile, allowLegacy: false) > 0;
        }

        private bool CoverFileExists(string file, int expectedLength)
        {
            long length = InspectCover(file, allowLegacy: false);
            return length > 0 && length == expectedLength;
        }

        private long InspectCover(string file, bool allowLegacy)
        {
            string path = CoverPath(file, allowLegacy);
            if (path == null) return -1;
            try
            {
                long length = ReadCoverLength(new FileInfo(path));
                _warnings.ResetCategory("inspect|" + file);
                return length;
            }
            catch (Exception ex)
            {
                _warnings.LogOnce(LogThrottle.FailureKey("inspect|" + file, ex),
                    () => Log.Warning(ex, "Could not inspect the cached cover at {Path}", path));
                return -1;
            }
        }

        private static bool IsMissing(Exception ex) => ex is FileNotFoundException || ex is DirectoryNotFoundException;

        private static long ReadCoverLength(FileInfo file)
        {
            try { return file.Length; }
            catch (Exception ex) when (IsMissing(ex)) { return 0; }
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

        private static bool IsCoverExtension(string extension, bool ignoreCase)
        {
            if (string.IsNullOrEmpty(extension)) return false;
            StringComparison comparison = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            for (int i = 0; i < CoverExtensions.Length; i++)
            {
                if (string.Equals(extension, CoverExtensions[i], comparison)) return true;
            }
            return false;
        }

        private static bool IsReservedDeviceName(string file)
        {
            string stem = Path.GetFileNameWithoutExtension(file);
            if (string.IsNullOrEmpty(stem)) return false;
            for (int i = 0; i < ReservedDeviceNames.Length; i++)
            {
                if (string.Equals(stem, ReservedDeviceNames[i], StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        // A bare, non-reserved filename: no root, no directory separator, no "..", not the index
        // itself and not a temp file. Full-path containment is checked again in CoverPath.
        private static bool IsSafeBareFileName(string file)
        {
            if (string.IsNullOrEmpty(file)) return false;
            if (file == "." || file == "..") return false;
            if (file.EndsWith(".", StringComparison.Ordinal) || file.EndsWith(" ", StringComparison.Ordinal)) return false;
            if (Path.IsPathRooted(file)) return false;
            if (file.IndexOfAny(InvalidFileNameChars) >= 0) return false;
            if (file.IndexOf(Path.DirectorySeparatorChar) >= 0 ||
                file.IndexOf(Path.AltDirectorySeparatorChar) >= 0) return false;
            if (!string.Equals(Path.GetFileName(file), file, StringComparison.Ordinal)) return false;
            if (string.Equals(file, IndexFileName, StringComparison.OrdinalIgnoreCase)) return false;
            if (file.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) return false;
            if (IsReservedDeviceName(file)) return false;
            return true;
        }

        // Generated names are 64 lowercase hex characters (the SHA-256 of the image bytes) plus
        // the signature-derived extension. New writes always use this shape.
        private static bool IsGeneratedCoverFile(string file)
        {
            if (!IsSafeBareFileName(file)) return false;
            string extension = Path.GetExtension(file);
            if (!IsCoverExtension(extension, ignoreCase: false)) return false;
            if (file.Length - extension.Length != HashHexLength) return false;
            for (int i = 0; i < HashHexLength; i++)
            {
                char c = file[i];
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))) return false;
            }
            return true;
        }

        // Safe bare cover names that are not in the generated shape (older builds and tests use
        // names such as "<sha256>.img" or "legacy.img"). They are accepted on load only so they
        // can be migrated to the content-addressed shape; runtime reads/writes require generated
        // names. A known image extension is required so the sweep never treats unrelated files in
        // the cache directory as covers.
        private static bool IsLegacyCoverFile(string file)
        {
            if (!IsSafeBareFileName(file)) return false;
            return IsCoverExtension(Path.GetExtension(file), ignoreCase: true);
        }

        private static bool IsSafeCoverFile(string file)
        {
            return IsGeneratedCoverFile(file) || IsLegacyCoverFile(file);
        }

        // Resolves a validated cover file strictly inside the cache directory. When allowLegacy
        // is false only generated content-addressed names are accepted, which is what runtime
        // reads and writes use; migration, size accounting, deletion and sweep also accept safe
        // legacy bare cover names.
        private string CoverPath(string file, bool allowLegacy)
        {
            if (string.IsNullOrEmpty(file)) return null;
            bool valid = allowLegacy ? IsSafeCoverFile(file) : IsGeneratedCoverFile(file);
            if (!valid) return null;
            try
            {
                string root = Path.GetFullPath(_directory);
                if (!root.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal))
                {
                    root += Path.DirectorySeparatorChar;
                }
                string full = Path.GetFullPath(Path.Combine(root, file));
                if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return null;
                return full;
            }
            catch (Exception ex)
            {
                _warnings.LogOnce(LogThrottle.FailureKey("path", ex),
                    () => Log.Warning(ex, "Could not resolve a cover path in the media cache at {Path}", _directory));
                return null;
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
            public string CoverFile { get; set; }
            public bool ContentAddressed { get; set; }
            public DateTime LastSeenUtc { get; set; }
        }
    }
}
