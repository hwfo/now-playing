using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Windows.Media.Control;
using Serilog;

namespace NowPlaying
{
    internal sealed class MediaSessionReader
    {
        private GlobalSystemMediaTransportControlsSessionManager _manager;
        private GlobalSystemMediaTransportControlsSession _subscribedSession;
        private string _cachedCoverKey;
        private byte[] _cachedCover;

        public event EventHandler Changed;

        public async Task<TrackInfo> ReadAsync()
        {
            try
            {
                if (_manager == null)
                {
                    _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
                    if (_manager != null)
                    {
                        _manager.CurrentSessionChanged += OnCurrentSessionChanged;
                    }
                }

                var session = FindSpotifySession(_manager);
                EnsureSessionSubscription(session);
                if (session == null)
                {
                    return TrackInfo.Empty();
                }

                var properties = await session.TryGetMediaPropertiesAsync();
                if (properties == null)
                {
                    return TrackInfo.Empty();
                }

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
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "Could not read playback status");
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
                            info.Progress = Math.Max(0, Math.Min(1, position / duration));
                        }
                    }
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "Could not read playback timeline");
                }

                string key = info.Key;
                if (key != _cachedCoverKey)
                {
                    _cachedCoverKey = key;
                    _cachedCover = null;
                    if (properties.Thumbnail != null)
                    {
                        try
                        {
                            _cachedCover = await ReadThumbnailAsync(properties.Thumbnail);
                        }
                        catch (Exception ex)
                        {
                            Log.Warning(ex, "Could not read the album cover");
                        }
                    }
                }

                if (_cachedCover != null) info.CoverBytes = _cachedCover;
                return info;
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Could not read the Windows media session");
                return TrackInfo.Empty();
            }
        }

        public async Task<bool> TogglePlayPauseAsync()
        {
            try
            {
                var session = await GetSpotifySessionAsync();
                return session != null && await session.TryTogglePlayPauseAsync();
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Could not toggle Spotify playback");
                return false;
            }
        }

        public async Task<bool> SkipNextAsync()
        {
            try
            {
                var session = await GetSpotifySessionAsync();
                return session != null && await session.TrySkipNextAsync();
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Could not skip to the next Spotify track");
                return false;
            }
        }

        public async Task<bool> SkipPreviousAsync()
        {
            try
            {
                var session = await GetSpotifySessionAsync();
                return session != null && await session.TrySkipPreviousAsync();
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Could not skip to the previous Spotify track");
                return false;
            }
        }

        private async Task<GlobalSystemMediaTransportControlsSession> GetSpotifySessionAsync()
        {
            if (_manager == null)
            {
                _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            }
            return FindSpotifySession(_manager);
        }

        private void EnsureSessionSubscription(GlobalSystemMediaTransportControlsSession session)
        {
            if (ReferenceEquals(_subscribedSession, session)) return;

            if (_subscribedSession != null)
            {
                try
                {
                    _subscribedSession.MediaPropertiesChanged -= OnMediaPropertiesChanged;
                    _subscribedSession.PlaybackInfoChanged -= OnPlaybackInfoChanged;
                }
                catch
                {
                }
            }

            _subscribedSession = session;
            if (_subscribedSession != null)
            {
                try
                {
                    _subscribedSession.MediaPropertiesChanged += OnMediaPropertiesChanged;
                    _subscribedSession.PlaybackInfoChanged += OnPlaybackInfoChanged;
                }
                catch
                {
                }
            }
        }

        private void OnCurrentSessionChanged(
            GlobalSystemMediaTransportControlsSessionManager sender,
            CurrentSessionChangedEventArgs args)
        {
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

        private static GlobalSystemMediaTransportControlsSession FindSpotifySession(
            GlobalSystemMediaTransportControlsSessionManager manager)
        {
            if (manager == null) return null;

            IReadOnlyList<GlobalSystemMediaTransportControlsSession> sessions;
            try
            {
                sessions = manager.GetSessions();
            }
            catch
            {
                return null;
            }

            if (sessions == null || sessions.Count == 0) return null;

            GlobalSystemMediaTransportControlsSession fallback = null;
            GlobalSystemMediaTransportControlsSession current = null;
            try
            {
                current = manager.GetCurrentSession();
            }
            catch
            {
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
                    if (playback != null &&
                        playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                    {
                        return session;
                    }
                }
                catch
                {
                }
            }

            return fallback;
        }

        private static async Task<byte[]> ReadThumbnailAsync(
            Windows.Storage.Streams.IRandomAccessStreamReference reference)
        {
            using (var randomAccessStream = await reference.OpenReadAsync())
            using (var stream = randomAccessStream.AsStreamForRead())
            using (var memory = new MemoryStream())
            {
                await stream.CopyToAsync(memory);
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
