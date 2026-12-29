using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Windows.Media.Control;
using Serilog;
using NowPlaying.Core;
using NowPlaying.Infrastructure.Diagnostics;
using NowPlaying.Properties;

namespace NowPlaying.Infrastructure.Media
{
    internal sealed class MediaSessionReader
    {
        private GlobalSystemMediaTransportControlsSessionManager _manager;
        private GlobalSystemMediaTransportControlsSession _subscribedSession;
        private readonly ThumbnailCacheState _thumbnailCache = new ThumbnailCacheState();
        // Warnings below run on every poll while the media session is unhealthy; the throttle
        // keeps the first occurrence of each distinct failure and logs it again at most once per
        // interval, and a successful read resets that warning category.
        private readonly LogThrottle _readWarnings = new LogThrottle();

        private readonly object _subscriptionGate = new object();

        public event EventHandler Changed;

        public async Task StartWatchingAsync()
        {
            try
            {
                await EnsureManagerAsync();
                SubscribeToSpotify(out _);
                _readWarnings.ResetCategory("watch");
            }
            catch (Exception ex)
            {
                _readWarnings.Warn("watch", "Could not watch the Windows media sessions", ex);
            }
        }

        public async Task<TrackInfo> ReadAsync()
        {
            try
            {
                await EnsureManagerAsync();
                var session = SubscribeToSpotify(out _);
                if (session == null)
                {
                    _readWarnings.ResetCategory("session");
                    return TrackInfo.Empty();
                }

                var properties = await session.TryGetMediaPropertiesAsync();
                if (properties == null)
                {
                    _readWarnings.ResetCategory("session");
                    return TrackInfo.Empty();
                }
                _readWarnings.ResetCategory("session");

                var info = new TrackInfo
                {
                    HasSession = true,
                    Source = "local",
                    SourceAppId = session.SourceAppUserModelId,
                    Title = Clean(properties.Title),
                    Artist = Clean(properties.Artist),
                    Album = Clean(properties.AlbumTitle),
                    CanTogglePlayPause = true,
                    CanSkipNext = true,
                    CanSkipPrevious = true,
                    ReadAtUtc = DateTime.UtcNow
                };

                try
                {
                    var playback = session.GetPlaybackInfo();
                    info.IsPlaying = playback != null &&
                        playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                    if (playback != null && playback.Controls != null)
                    {
                        info.CanTogglePlayPause = playback.Controls.IsPlayPauseToggleEnabled;
                        info.CanSkipNext = playback.Controls.IsNextEnabled;
                        info.CanSkipPrevious = playback.Controls.IsPreviousEnabled;
                    }
                    _readWarnings.ResetCategory("playback-status");
                }
                catch (Exception ex)
                {
                    _readWarnings.LogOnce(LogThrottle.FailureKey("playback-status", ex),
                        () => Log.Warning(ex, "Could not read playback status"));
                }

                try
                {
                    var timeline = session.GetTimelineProperties();
                    if (timeline != null)
                    {
                        double duration = (timeline.EndTime - timeline.StartTime).TotalMilliseconds;
                        double position = (timeline.Position - timeline.StartTime).TotalMilliseconds;
                        if (duration > 0)
                        {
                            info.DurationMs = duration;
                            info.Progress = ProgressProjection.FromTimeline(position, duration,
                                info.IsPlaying, info.ReadAtUtc, timeline.LastUpdatedTime.UtcDateTime);
                        }
                    }
                    _readWarnings.ResetCategory("timeline");
                }
                catch (Exception ex)
                {
                    _readWarnings.LogOnce(LogThrottle.FailureKey("timeline", ex),
                        () => Log.Warning(ex, "Could not read playback timeline"));
                }

                string key = info.Key;
                byte[] cover;
                if (_thumbnailCache.ShouldReadThumbnail(key, properties.Thumbnail != null, DateTime.UtcNow, out cover))
                {
                    try
                    {
                        byte[] bytes = await ReadThumbnailAsync(properties.Thumbnail);
                        cover = _thumbnailCache.CompleteRead(key, bytes, DateTime.UtcNow);
                        if (bytes == null || bytes.Length == 0)
                            _readWarnings.LogOnce("cover|empty", () => Log.Warning("The Windows media session returned an empty thumbnail"));
                        else
                            _readWarnings.ResetCategory("cover");
                    }
                    catch (Exception ex)
                    {
                        _readWarnings.LogOnce(LogThrottle.FailureKey("cover", ex),
                            () => Log.Warning(ex, "Could not read the album cover"));
                        _thumbnailCache.RecordFailure(key, DateTime.UtcNow);
                        cover = null;
                    }
                }

                if (cover != null) info.CoverBytes = cover;
                return info;
            }
            catch (Exception ex)
            {
                _readWarnings.LogOnce(LogThrottle.FailureKey("session", ex),
                    () => Log.Warning(ex, "Could not read the Windows media session"));
                return TrackInfo.Empty();
            }
        }

        public async Task<bool> TogglePlayPauseAsync()
        {
            try
            {
                var session = await GetSpotifySessionAsync();
                return ReportTransportResult("toggle playback", session != null && await session.TryTogglePlayPauseAsync(), session != null);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Could not toggle Spotify playback through the Windows media session");
                return false;
            }
        }

        public async Task<bool> SkipNextAsync()
        {
            try
            {
                var session = await GetSpotifySessionAsync();
                return ReportTransportResult("skip next", session != null && await session.TrySkipNextAsync(), session != null);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Could not skip to the next Spotify track through the Windows media session");
                return false;
            }
        }

        public async Task<bool> SkipPreviousAsync()
        {
            try
            {
                var session = await GetSpotifySessionAsync();
                return ReportTransportResult("skip previous", session != null && await session.TrySkipPreviousAsync(), session != null);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Could not skip to the previous Spotify track through the Windows media session");
                return false;
            }
        }

        private static bool ReportTransportResult(string operation, bool accepted, bool hasSession)
        {
            if (!accepted)
                Log.Error("The Windows media session could not {Operation} ({Reason})",
                    operation, hasSession ? "command rejected" : "session unavailable");
            return accepted;
        }

        private async Task<GlobalSystemMediaTransportControlsSession> GetSpotifySessionAsync()
        {
            await EnsureManagerAsync();
            return FindSpotifySession(_manager);
        }

        private async Task EnsureManagerAsync()
        {
            if (_manager != null) return;

            var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            lock (_subscriptionGate)
            {
                if (_manager != null || manager == null) return;
                manager.CurrentSessionChanged += OnCurrentSessionChanged;
                manager.SessionsChanged += OnSessionsChanged;
                _manager = manager;
            }
        }

        private GlobalSystemMediaTransportControlsSession SubscribeToSpotify(out bool changed)
        {
            lock (_subscriptionGate)
            {
                var session = FindSpotifySession(_manager);
                changed = EnsureSessionSubscription(session);
                return session;
            }
        }

        private bool EnsureSessionSubscription(GlobalSystemMediaTransportControlsSession session)
        {
            if (ReferenceEquals(_subscribedSession, session)) return false;

            if (_subscribedSession != null)
            {
                try
                {
                    _subscribedSession.MediaPropertiesChanged -= OnMediaPropertiesChanged;
                    _subscribedSession.PlaybackInfoChanged -= OnPlaybackInfoChanged;
                    _readWarnings.ResetCategory("unsubscribe");
                }
                catch (Exception ex)
                {
                    _readWarnings.Warn("unsubscribe", "Could not unsubscribe from Windows media session changes", ex);
                }
            }

            _subscribedSession = session;
            if (_subscribedSession != null)
            {
                try
                {
                    _subscribedSession.MediaPropertiesChanged += OnMediaPropertiesChanged;
                    _subscribedSession.PlaybackInfoChanged += OnPlaybackInfoChanged;
                    _readWarnings.ResetCategory("subscribe");
                }
                catch (Exception ex)
                {
                    _readWarnings.Warn("subscribe", "Could not subscribe to Windows media session changes", ex);
                }
            }
            return true;
        }

        private void OnSessionsChanged(
            GlobalSystemMediaTransportControlsSessionManager sender,
            SessionsChangedEventArgs args)
        {
            SubscribeToSpotify(out bool changed);
            if (changed) RaiseChanged();
        }

        private void OnCurrentSessionChanged(
            GlobalSystemMediaTransportControlsSessionManager sender,
            CurrentSessionChangedEventArgs args)
        {
            SubscribeToSpotify(out _);
            RaiseChanged();
        }

        private void OnMediaPropertiesChanged(
            GlobalSystemMediaTransportControlsSession sender,
            MediaPropertiesChangedEventArgs args)
        {
            RaiseChanged();
        }

        private void OnPlaybackInfoChanged(
            GlobalSystemMediaTransportControlsSession sender,
            PlaybackInfoChangedEventArgs args)
        {
            RaiseChanged();
        }

        private void RaiseChanged()
        {
            var handler = Changed;
            if (handler != null) handler(this, EventArgs.Empty);
        }

        private GlobalSystemMediaTransportControlsSession FindSpotifySession(
            GlobalSystemMediaTransportControlsSessionManager manager)
        {
            if (manager == null) return null;

            IReadOnlyList<GlobalSystemMediaTransportControlsSession> sessions;
            try
            {
                sessions = manager.GetSessions();
                _readWarnings.ResetCategory("enumerate");
            }
            catch (Exception ex)
            {
                _readWarnings.Warn("enumerate", "Could not enumerate Windows media sessions", ex);
                return null;
            }

            if (sessions == null || sessions.Count == 0) return null;

            GlobalSystemMediaTransportControlsSession fallback = null;
            GlobalSystemMediaTransportControlsSession current = null;
            try
            {
                current = manager.GetCurrentSession();
                _readWarnings.ResetCategory("current");
            }
            catch (Exception ex)
            {
                _readWarnings.Warn("current", "Could not read the current Windows media session", ex);
            }

            for (int i = 0; i < sessions.Count; i++)
            {
                var session = sessions[i];
                if (session == null) continue;
                string appId = session.SourceAppUserModelId ?? string.Empty;
                if (appId.IndexOf("spotify", StringComparison.OrdinalIgnoreCase) < 0) continue;
                if (fallback == null) fallback = session;
                if (current != null && string.Equals(session.SourceAppUserModelId, current.SourceAppUserModelId,
                        StringComparison.OrdinalIgnoreCase))
                {
                    return session;
                }
                try
                {
                    var playback = session.GetPlaybackInfo();
                    _readWarnings.ResetCategory("selection|" + appId);
                    if (playback != null &&
                        playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                    {
                        return session;
                    }
                }
                catch (Exception ex)
                {
                    _readWarnings.Warn("selection|" + appId, "Could not read playback status while selecting a Spotify session", ex);
                }
            }

            return fallback;
        }

        private static int MaxThumbnailBytes => RuntimeOptions.Defaults.Media.MaxThumbnailBytes;

        private static async Task<byte[]> ReadThumbnailAsync(
            global::Windows.Storage.Streams.IRandomAccessStreamReference reference)
        {
            using (var randomAccessStream = await reference.OpenReadAsync())
            using (var stream = randomAccessStream.AsStreamForRead())
            {
                return await ReadThumbnailBytesAsync(stream, MaxThumbnailBytes);
            }
        }

        // Kept apart from the WinRT stream so the copy and its size cap can be unit-tested.
        internal static async Task<byte[]> ReadThumbnailBytesAsync(Stream source, int maxBytes)
        {
            using (var memory = new MemoryStream())
            {
                var buffer = new byte[16 * 1024];
                int read;
                while ((read = await source.ReadAsync(buffer, 0, buffer.Length)) > 0)
                {
                    if (memory.Length + read > maxBytes)
                    {
                        throw new InvalidDataException("The album cover is larger than " + maxBytes + " bytes");
                    }

                    memory.Write(buffer, 0, read);
                }

                return memory.ToArray();
            }
        }

        private static string Clean(string value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            return value.Replace("\r", " ").Replace("\n", " ").Trim();
        }
    }
}
