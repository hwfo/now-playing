using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Akavache.Sqlite3;
using Akavache.SystemTextJson;
using ReactiveUI.Primitives;
using Serilog;
using NowPlaying.Core;
using NowPlaying.Infrastructure.Diagnostics;

namespace NowPlaying.Infrastructure.Storage
{
    internal sealed partial class MediaCache : IDisposable
    {
        private const string DatabaseName = "media-cache.db";
        private static readonly Lazy<SystemJsonSerializer> Serializer = new(() =>
        {
            SQLitePCL.Batteries_V2.Init();
            return new SystemJsonSerializer();
        });

        private readonly SemaphoreSlim _gate = new(1, 1);
        private readonly LogThrottle _warnings = new();
        private readonly string _path;
        private readonly SqliteBlobCache _store;
        private int _disposed;
        private string _hotKey;
        private Entry _hotEntry;

        public MediaCache(string directory = null)
        {
            string local = directory ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NowPlaying", "cache");
            _path = Path.Combine(local, DatabaseName);
            _store = Open(_path);
            if (_store == null && directory == null)
            {
                _path = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NowPlaying", DatabaseName);
                _store = Open(_path);
            }
        }

        private static SqliteBlobCache Open(string path)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path) ?? ".");
                return new SqliteBlobCache(path, Serializer.Value);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Could not open the media cache at {Path}", path);
                return null;
            }
        }

        public async Task<bool> TryEnrichAsync(TrackInfo info)
        {
            if (info == null || _store == null || Volatile.Read(ref _disposed) != 0) return false;
            string key = info.Key;
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (Volatile.Read(ref _disposed) != 0) return false;
                var (_, entry) = await ReadAsync(key).ConfigureAwait(false);
                if (entry == null) return false;

                info.Year ??= entry.Year;
                if (!info.HasCover && (string.IsNullOrEmpty(info.CoverUrl) ||
                    string.Equals(entry.CoverUrl, info.CoverUrl, StringComparison.Ordinal)))
                {
                    info.CoverBytes = entry.CoverBytes;
                }
                if (string.IsNullOrEmpty(info.Title)) info.Title = entry.Title;
                if (string.IsNullOrEmpty(info.Artist)) info.Artist = entry.Artist;
                if (string.IsNullOrEmpty(info.Album)) info.Album = entry.Album;
                return true;
            }
            finally
            {
                _gate.Release();
            }
        }

        public async Task PutAsync(TrackInfo info)
        {
            if (info == null || !info.HasSession || _store == null || Volatile.Read(ref _disposed) != 0) return;
            string key = info.Key;
            var incoming = new Entry(info.Title ?? string.Empty, info.Artist ?? string.Empty,
                info.Album ?? string.Empty, info.Year, info.CoverUrl ?? string.Empty,
                info.HasCover ? info.CoverBytes : null);

            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (Volatile.Read(ref _disposed) != 0) return;
                var (read, previous) = await ReadAsync(key).ConfigureAwait(false);
                if (!read) return;
                bool localCover = incoming.CoverUrl.Length == 0;
                string coverUrl = localCover ? previous?.CoverUrl ?? string.Empty : incoming.CoverUrl;
                byte[] cover = incoming.CoverBytes;
                if (previous != null && coverUrl == previous.CoverUrl &&
                    (cover == null || (localCover && coverUrl.Length > 0) ||
                     (previous.CoverBytes != null && cover.AsSpan().SequenceEqual(previous.CoverBytes))))
                {
                    cover = previous.CoverBytes ?? cover;
                }

                Entry entry = incoming with { Year = incoming.Year ?? previous?.Year, CoverUrl = coverUrl, CoverBytes = cover };
                if (entry == previous) return;

                await _store.Insert(key, _store.Serializer.Serialize(entry)).ToTask().ConfigureAwait(false);
                Remember(key, entry);
                _warnings.ResetCategory("write");
            }
            catch (Exception ex)
            {
                _warnings.LogOnce(LogThrottle.FailureKey("write", ex),
                    () => SafeFailureLog.Write(Serilog.Events.LogEventLevel.Warning, "Writing the media cache at " + _path, ex));
            }
            finally
            {
                _gate.Release();
            }
        }

        public async Task PruneAsync(TimeSpan maxAge)
        {
            if (_store == null || Volatile.Read(ref _disposed) != 0) return;
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (Volatile.Read(ref _disposed) != 0) return;
                DateTimeOffset cutoff = DateTimeOffset.UtcNow - maxAge;
                var keys = await _store.GetAllKeys().ToList().ToTask().ConfigureAwait(false);
                var expired = new List<string>();
                foreach (string key in keys)
                {
                    DateTimeOffset? created = await _store.GetCreatedAt(key).ToTask().ConfigureAwait(false);
                    if (created <= cutoff) expired.Add(key);
                }
                if (expired.Count == 0) return;

                await _store.Invalidate(expired).ToTask().ConfigureAwait(false);
                await _store.Vacuum().ToTask().ConfigureAwait(false);
                _hotKey = null;
                _hotEntry = null;
                Log.Information("Removed {Count} expired media cache entries", expired.Count);
            }
            catch (Exception ex)
            {
                SafeFailureLog.Write(Serilog.Events.LogEventLevel.Warning, "Pruning the media cache at " + _path, ex);
            }
            finally
            {
                _gate.Release();
            }
        }

        private async Task<(bool Success, Entry Entry)> ReadAsync(string key)
        {
            if (_hotKey == key) return (true, _hotEntry);
            try
            {
                byte[] data = await _store.Get(key).ToTask().ConfigureAwait(false);
                Entry entry = data == null ? null : _store.Serializer.Deserialize<Entry>(data)
                    ?? throw new JsonException("The media cache entry is null.");
                Remember(key, entry);
                _warnings.ResetCategory("read");
                return (true, entry);
            }
            catch (KeyNotFoundException)
            {
                Remember(key, null);
                _warnings.ResetCategory("read");
                return (true, null);
            }
            catch (Exception ex)
            {
                _warnings.LogOnce(LogThrottle.FailureKey("read", ex),
                    () => SafeFailureLog.Write(Serilog.Events.LogEventLevel.Warning, "Reading the media cache at " + _path, ex));
                return (false, null);
            }
        }

        private void Remember(string key, Entry entry)
        {
            _hotKey = key;
            _hotEntry = entry;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            _gate.Wait();
            try
            {
                _store?.Dispose();
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Could not close the media cache at {Path}", _path);
            }
            finally
            {
                _gate.Release();
            }
        }
    }
}
