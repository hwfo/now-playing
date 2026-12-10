using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;
using Serilog;

namespace NowPlaying
{
    internal sealed class TrayAppContext : ApplicationContext
    {
        private readonly AppConfig _config;
        private readonly MediaCache _cache;
        private readonly PlaylistCache _playlists;
        private readonly PlaylistMembershipCache _membership;
        private readonly MediaSessionReader _reader;
        private readonly SpotifyClient _spotify;
        private readonly ReleaseYearLookup _yearLookup;
        private readonly NowPlayingForm _form;
        private readonly NotifyIcon _notifyIcon;
        private readonly ContextMenuStrip _menu;
        private readonly Timer _timer;
        private readonly Icon _defaultIcon;
        private readonly ToolStripMenuItem _pinItem;
        private readonly ToolStripMenuItem _artItem;
        private readonly ToolStripMenuItem _startupItem;
        private readonly ToolStripMenuItem _connectItem;

        private TrackInfo _lastInfo = TrackInfo.Empty();
        private Icon _currentTrayIcon;
        private string _trayIconKey;
        private bool _polling;
        private bool _pollPending;
        private bool _disposed;
        private bool _settingsOpen;
        private bool _aboutOpen;
        private DateTime _apiRetryUtc = DateTime.MinValue;
        private DateTime _lastEventPollUtc = DateTime.MinValue;
        private bool _transportBusy;
        private bool _wasUsingApi;
        private bool _apiGapHeld;
        private bool _likeBusy;
        private bool _playlistsLoading;
        private bool _membershipLoading;
        private string _resolvingTrackKey;
        private string _scanAfterResolveKey;
        private string _resolveFailedKey;
        private DateTime _resolveRetryUtc = DateTime.MinValue;

        // A large playlist collection is indexed in batches. Opening the menu again continues
        // where the previous batch stopped, because each finished playlist is saved by snapshot.
        private const int MembershipPlaylistsPerRefresh = 40;
        private string _likeKey;
        private string _likeSpotifyId;
        private string _resolvedTrackId;
        private string _resolvedTrackKey;
        private string _resolvedTrackSource;

        private enum TransportCommand
        {
            Previous,
            PlayPause,
            Next
        }

        public TrayAppContext(bool showOnStart, bool openSettings)
        {
            Log.Information("Starting tray app (show={ShowOnStart}, settings={OpenSettings})", showOnStart, openSettings);
            _config = AppConfig.Load();
            _cache = new MediaCache();
            _reader = new MediaSessionReader();
            _spotify = new SpotifyClient(_config, _cache);
            _wasUsingApi = UsingApi;
            Log.Information("Metadata source: {Source}",
                _wasUsingApi ? "Spotify Web API" : "Windows media session");
            _yearLookup = new ReleaseYearLookup { Enabled = _config.LookUpReleaseYear };
            _playlists = new PlaylistCache();
            _membership = new PlaylistMembershipCache();
            _membership.Prune(PlaylistIds(_playlists.Snapshot()));
            _form = new NowPlayingForm(_config);
            var formHandle = _form.Handle; // create the window handle so second-instance signals work while hidden
            _form.PreviousRequested += delegate { RunTransport(TransportCommand.Previous); };
            _form.PlayPauseRequested += delegate { RunTransport(TransportCommand.PlayPause); };
            _form.NextRequested += delegate { RunTransport(TransportCommand.Next); };
            _form.LikeRequested += delegate { ToggleLike(); };
            _form.PlaylistsRequested += delegate { ShowPlaylists(false); };
            _form.PlaylistsRefreshRequested += delegate { ShowPlaylists(true); };
            _form.PlaylistChosen += delegate(object sender, PlaylistInfo playlist) { TogglePlaylistMembership(playlist); };
            UpdateLibraryState();
            _reader.Changed += delegate
            {
                if (_disposed || _form.IsDisposed) return;
                double sinceLast = (DateTime.UtcNow - _lastEventPollUtc).TotalMilliseconds;
                if (PollPolicy.SkipsEventPoll(UsingApi, sinceLast)) return;
                _lastEventPollUtc = DateTime.UtcNow;
                try
                {
                    _form.BeginInvoke(new Action(BeginPoll));
                }
                catch
                {
                }
            };
            _form.VisibilityChanged += delegate { ApplyPollInterval(); };

            _defaultIcon = TrayIconFactory.CreateDefault();
            _currentTrayIcon = _defaultIcon;

            _menu = new ContextMenuStrip
            {
                Renderer = new DarkMenuRenderer(),
                BackColor = Color.FromArgb(28, 28, 28),
                ForeColor = Theme.Text,
                Font = Theme.BodyFont,
                ShowImageMargin = true,
                ShowCheckMargin = true
            };

            var showItem = new ToolStripMenuItem("Show now playing");
            showItem.Font = new Font(Theme.BodyFont, FontStyle.Bold);
            showItem.Click += delegate { ShowCardFromTray(); };

            _connectItem = new ToolStripMenuItem("Connect Spotify\u2026");
            _connectItem.Click += delegate { OpenSettings(); };

            _pinItem = new ToolStripMenuItem("Pin window");
            _pinItem.CheckOnClick = true;
            _pinItem.Checked = _config.PinWindow;
            _pinItem.Click += delegate { _form.Pinned = _pinItem.Checked; };

            _artItem = new ToolStripMenuItem("Album art as tray icon");
            _artItem.CheckOnClick = true;
            _artItem.Checked = _config.UseAlbumArtTrayIcon;
            _artItem.Click += delegate
            {
                _config.UseAlbumArtTrayIcon = _artItem.Checked;
                _config.Save();
                _trayIconKey = null;
                UpdateTray(_lastInfo);
            };

            var settingsItem = new ToolStripMenuItem("Settings\u2026");
            settingsItem.Click += delegate { OpenSettings(); };

            var refreshItem = new ToolStripMenuItem("Refresh now");
            refreshItem.Click += delegate
            {
                BeginPoll();
                ShowCardFromTray();
            };

            _startupItem = new ToolStripMenuItem("Start with Windows");
            _startupItem.CheckOnClick = true;
            _startupItem.Checked = StartupManager.IsEnabled();
            _startupItem.Click += delegate
            {
                try
                {
                    StartupManager.SetEnabled(_startupItem.Checked);
                }
                catch (Exception ex)
                {
                    MessageBox.Show("Could not update the Windows startup entry.\n\n" + ex.Message,
                        "Now Playing", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    _startupItem.Checked = StartupManager.IsEnabled();
                }
            };

            var openSpotify = new ToolStripMenuItem("Open Spotify");
            openSpotify.Click += delegate { OpenSpotify(); };

            var aboutItem = new ToolStripMenuItem("About Now Playing\u2026");
            aboutItem.Click += delegate { ShowAbout(); };

            var exitItem = new ToolStripMenuItem("Exit");
            exitItem.Click += delegate { ExitApp(); };

            _menu.Items.Add(showItem);
            _menu.Items.Add(_connectItem);
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add(_pinItem);
            _menu.Items.Add(_artItem);
            _menu.Items.Add(refreshItem);
            _menu.Items.Add(settingsItem);
            _menu.Items.Add(_startupItem);
            _menu.Items.Add(openSpotify);
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add(aboutItem);
            _menu.Items.Add(exitItem);
            _menu.Opening += delegate { RefreshMenuChecks(); };

            _notifyIcon = new NotifyIcon
            {
                Icon = _defaultIcon,
                Text = "Now Playing",
                Visible = true,
                ContextMenuStrip = _menu
            };
            _notifyIcon.MouseClick += NotifyMouseClick;
            _notifyIcon.DoubleClick += NotifyMouseDoubleClick;

            _timer = new Timer();
            _timer.Tick += delegate
            {
                _form.EnsureTopMost();
                BeginPoll();
            };
            ApplyPollInterval();
            _timer.Start();

            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += DisplaySettingsChanged;

            BeginPoll();

            if (!_config.FirstRunDone)
            {
                _config.FirstRunDone = true;
                _config.Save();
            }

            if (ShouldShowCardAtStartup(_config, showOnStart))
            {
                Log.Information("Restoring the card at startup (pinned={Pinned})", _config.PinWindow);
                ShowCardFromTray();
            }

            if (_wasUsingApi && _spotify.NeedsReconnect)
            {
                _notifyIcon.BalloonTipTitle = "Spotify permission update";
                _notifyIcon.BalloonTipText =
                    "Reconnect Spotify in Settings to enable playback controls, Liked Songs and playlists.";
                _notifyIcon.BalloonTipIcon = ToolTipIcon.Info;
                _notifyIcon.ShowBalloonTip(6000);
            }

            if (openSettings)
            {
                BeginInvoke(delegate { OpenSettings(); });
            }
        }

        public void SignalShow(bool settings)
        {
            if (_form.IsDisposed) return;
            try
            {
                _form.BeginInvoke(new Action(delegate
                {
                    if (settings) OpenSettings();
                    else ShowCardFromTray();
                }));
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Could not deliver the show signal");
            }
        }

        private void BeginInvoke(Action action)
        {
            try
            {
                _form.BeginInvoke(action);
            }
            catch
            {
            }
        }

        private void BeginPoll()
        {
            var ignored = PollAsync();
        }

        // The Web API is rate limited, the local media session is not: the polling cadence and
        // the way events are combined with polls depend on which source is in use.
        private bool UsingApi
        {
            get { return _config.ShouldUseSpotifyApi(_spotify.IsConnected); }
        }

        private void ApplyPollInterval()
        {
            if (_timer == null || _form == null) return;
            _timer.Interval = PollPolicy.IntervalMs(UsingApi, _form.Visible);
        }

        // The first run introduces the card. Later runs restore it when asked to or when it is
        // pinned: leaving a pinned card hidden after sign-in would contradict the pin.
        internal static bool ShouldShowCardAtStartup(AppConfig config, bool showOnStart)
        {
            if (config == null) return false;
            if (!config.FirstRunDone) return true;
            return showOnStart || config.PinWindow;
        }

        private async void RunTransport(TransportCommand command)
        {
            if (_transportBusy || _disposed) return;
            _transportBusy = true;
            try
            {
                PlayerCommandOutcome outcome;
                if (UsingApi)
                {
                    switch (command)
                    {
                        case TransportCommand.Previous:
                            outcome = await _spotify.SkipPreviousAsync();
                            break;
                        case TransportCommand.Next:
                            outcome = await _spotify.SkipNextAsync();
                            break;
                        default:
                            outcome = await _spotify.TogglePlayPauseAsync(_lastInfo != null && _lastInfo.IsPlaying);
                            break;
                    }
                }
                else
                {
                    bool accepted;
                    switch (command)
                    {
                        case TransportCommand.Previous:
                            accepted = await _reader.SkipPreviousAsync();
                            break;
                        case TransportCommand.Next:
                            accepted = await _reader.SkipNextAsync();
                            break;
                        default:
                            accepted = await _reader.TogglePlayPauseAsync();
                            break;
                    }
                    outcome = accepted ? PlayerCommandOutcome.Accepted : PlayerCommandOutcome.Rejected;
                }

                if (outcome != PlayerCommandOutcome.Accepted)
                {
                    Log.Warning("A transport command was not accepted ({Outcome})", outcome);
                    _notifyIcon.BalloonTipTitle = "Spotify playback control";
                    _notifyIcon.BalloonTipText = DescribeTransportFailure(outcome);
                    _notifyIcon.BalloonTipIcon = ToolTipIcon.Warning;
                    _notifyIcon.ShowBalloonTip(4000);
                }
                await Task.Delay(250);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "A transport command failed");
            }
            finally
            {
                _transportBusy = false;
                BeginPoll();
            }
        }

        private static string DescribeTransportFailure(PlayerCommandOutcome outcome)
        {
            switch (outcome)
            {
                case PlayerCommandOutcome.PremiumRequired:
                    return "Spotify refused the command. Playback control requires Spotify Premium. " +
                           "If you have Premium, reconnect Spotify in Settings so it grants the control permission.";
                case PlayerCommandOutcome.NoActiveDevice:
                    return "Spotify has no active device right now. Start playback in Spotify, then try again.";
                case PlayerCommandOutcome.RateLimited:
                    return "Spotify is limiting requests. Try again in a minute.";
                default:
                    return "Spotify did not accept the command. Try again.";
            }
        }

        private async Task PollAsync()
        {
            if (_disposed) return;
            if (_polling)
            {
                // A local change that lands during a poll is not lost: it runs one more poll as
                // soon as this one finishes. The API keeps dropping it to protect the quota.
                if (PollPolicy.QueuesFollowUp(UsingApi)) _pollPending = true;
                return;
            }
            _polling = true;
            try
            {
                TrackInfo info;
                if (UsingApi)
                {
                    if (DateTime.UtcNow < _apiRetryUtc) return;
                    info = await _spotify.GetNowPlayingAsync();
                    if (info == null)
                    {
                        _apiRetryUtc = DateTime.UtcNow.AddSeconds(3);

                        // The API can be rate-limited or temporarily unreachable. Keep the local
                        // desktop session visible in that case rather than blanking the card.
                        TrackInfo fallback = await _reader.ReadAsync();
                        if (fallback.HasSession)
                        {
                            _cache.TryEnrich(fallback);
                            info = fallback;
                        }
                        else if (_lastInfo != null && _lastInfo.HasSession)
                        {
                            return;
                        }
                        else
                        {
                            info = TrackInfo.Empty();
                            info.Source = "api";
                            info.StatusMessage = _spotify.IsRateLimited
                                ? "RATE LIMITED"
                                : "API UNAVAILABLE";
                        }
                    }
                    else
                    {
                        _apiRetryUtc = DateTime.MinValue;
                        if (info.HasSession)
                        {
                            _apiGapHeld = false;
                        }
                        else if (_lastInfo != null && _lastInfo.HasSession)
                        {
                            TrackInfo held = await HoldAcrossApiGapAsync();
                            if (held != null) info = held;
                        }
                    }
                }
                else
                {
                    info = await _reader.ReadAsync();
                    if (info.HasSession) _cache.TryEnrich(info);
                }

                if (_disposed) return;

                // Keep resolved values for the same track and the same source. Never carry a
                // local-session cover into an API frame (or vice versa).
                if (_lastInfo != null &&
                    _lastInfo.Key == info.Key &&
                    string.Equals(_lastInfo.Source, info.Source, StringComparison.Ordinal))
                {
                    if (!info.Year.HasValue) info.Year = _lastInfo.Year;
                    if (!info.HasCover) info.CoverBytes = _lastInfo.CoverBytes;
                    if (string.IsNullOrEmpty(info.DeviceName)) info.DeviceName = _lastInfo.DeviceName;
                }

                if (_lastInfo == null ||
                    _lastInfo.Key != info.Key ||
                    !string.Equals(_lastInfo.Source, info.Source, StringComparison.Ordinal))
                {
                    Log.Information("Now showing [{Source}] {Title} \u2014 {Artist}",
                        string.IsNullOrEmpty(info.Source) ? "none" : info.Source, info.Title, info.Artist);
                }

                if (info.HasSession && string.Equals(info.Source, "local", StringComparison.Ordinal))
                {
                    _cache.Put(info);
                }

                _lastInfo = info;
                _form.UpdateTrack(info);
                UpdateLikeState(info);
                UpdateMembershipState(info);
                UpdateTray(info);

                if (info.HasSession && _config.LookUpReleaseYear && !info.Year.HasValue &&
                    string.Equals(info.Source, "local", StringComparison.Ordinal))
                {
                    QueueYearLookup(info);
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Polling the media session failed");
            }
            finally
            {
                _polling = false;
                if (_pollPending && !_disposed)
                {
                    _pollPending = false;
                    BeginPoll();
                }
            }
        }

        private async Task<TrackInfo> HoldAcrossApiGapAsync()
        {
            try
            {
                TrackInfo local = await _reader.ReadAsync();
                if (local == null || !local.HasSession || !local.IsPlaying) return null;
                if (!local.IsSameSong(_lastInfo)) return null;

                // Spotify sometimes reports no playback for a while even though audio is still
                // running (seen with the web player). Keep the last frame so the card and the
                // transport buttons do not blank out during the gap.
                if (!_apiGapHeld)
                {
                    _apiGapHeld = true;
                    Log.Information("Spotify reported no playback while the desktop session was still playing; " +
                                    "keeping the current track on the card");
                }

                TrackInfo held = _lastInfo;
                held.IsPlaying = true;
                if (local.Progress > 0 && local.Progress < 1) held.Progress = local.Progress;
                held.ReadAtUtc = DateTime.UtcNow;
                return held;
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Could not confirm desktop playback during an API gap");
                return null;
            }
        }

        private async void QueueYearLookup(TrackInfo info)
        {
            string key = info.Key;
            if (!_yearLookup.Begin(key)) return;
            try
            {
                int? year = await _yearLookup.LookupAsync(info);
                if (year.HasValue && !_disposed && _lastInfo != null && _lastInfo.Key == key &&
                    string.Equals(_lastInfo.Source, "local", StringComparison.Ordinal))
                {
                    _lastInfo.Year = year;
                    _cache.Put(_lastInfo);
                    _form.UpdateTrack(_lastInfo);
                }
            }
            finally
            {
                _yearLookup.End(key);
            }
        }

        private void UpdateTray(TrackInfo info)
        {
            if (info == null) info = TrackInfo.Empty();

            string tooltip;
            if (!info.HasSession)
            {
                tooltip = string.IsNullOrEmpty(info.StatusMessage)
                    ? "Now Playing \u2014 Spotify not detected"
                    : "Now Playing \u2014 " + info.StatusMessage;
            }
            else if (string.IsNullOrEmpty(info.Title))
            {
                tooltip = "Now Playing \u2014 Spotify";
            }
            else
            {
                tooltip = info.Title + (string.IsNullOrEmpty(info.Artist) ? string.Empty : " \u2014 " + info.Artist);
                if (!string.IsNullOrEmpty(info.DeviceName))
                {
                    tooltip += " \u00B7 " + info.DeviceName;
                }
            }
            string text = Theme.Truncate(tooltip, 63);
            if (!string.Equals(_notifyIcon.Text, text, StringComparison.Ordinal)) _notifyIcon.Text = text;

            if (!_config.UseAlbumArtTrayIcon || !info.HasCover)
            {
                SetTrayIcon(_defaultIcon, "default");
                return;
            }

            string key = (info.Source ?? string.Empty) + "|" + info.Key + "|" +
                         (info.IsPlaying ? "play" : "pause") + "|" +
                         (info.CoverBytes == null ? 0 : info.CoverBytes.Length);
            if (key == _trayIconKey) return;

            Icon icon = null;
            try
            {
                icon = TrayIconFactory.CreateAlbum(info.CoverBytes, info.IsPlaying);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Could not create the album-art tray icon");
            }

            if (icon != null) SetTrayIcon(icon, key);
        }

        private void SetTrayIcon(Icon icon, string key)
        {
            if (icon == null) return;
            if (_currentTrayIcon == icon && _trayIconKey == key) return;

            var old = _currentTrayIcon;
            _notifyIcon.Icon = icon;
            _currentTrayIcon = icon;
            _trayIconKey = key;

            if (old != null && old != _defaultIcon && old != icon)
            {
                old.Dispose();
            }
        }

        private void NotifyMouseClick(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            if (_form.Visible)
            {
                if (_form.Pinned)
                {
                    _form.ShowCard();
                    return;
                }
                _form.HideCard();
            }
            else if (!_form.WasJustHiddenByDeactivation())
            {
                // Clicking the tray icon deactivates and hides the card before this event runs;
                // that hide was the click's toggle, so the card must not be shown again.
                ShowCardFromTray();
            }
        }

        // WinForms reports a double-click as one MouseClick plus a DoubleClick, so the click has
        // already toggled the card. The second press also hands the foreground back to the
        // taskbar, so only the activation is restored here: showing the card again would hide it
        // and immediately bring it back (the old flicker).
        private void NotifyMouseDoubleClick(object sender, EventArgs e)
        {
            if (_form.Visible) _form.ActivateCard();
        }

        private void ShowCardFromTray()
        {
            _form.ShowCard();
            RefreshLikeStateNow(_lastInfo);
            BeginPoll();
        }

        // Showing the card or opening the playlist menu is an explicit moment to re-read the
        // heart even when the same track has been playing for a while.
        private void RefreshLikeStateNow(TrackInfo info)
        {
            string trackId = info == null ? null : info.SpotifyId;
            if (string.IsNullOrEmpty(trackId)) trackId = MembershipTrackId(info);
            if (string.IsNullOrEmpty(trackId) || !_spotify.CanManageLibrary) return;
            _likeSpotifyId = trackId;
            var ignored = CheckLikeStateAsync(trackId);
        }

        private void UpdateLibraryState()
        {
            _form.SetLibraryState(_spotify.IsConnected, _spotify.CanManageLibrary,
                _spotify.CanManagePlaylists);
            // Newly granted scopes make the saved state worth checking again.
            _likeSpotifyId = null;

            if (!_spotify.IsConnected || !_spotify.CanManagePlaylists)
            {
                _form.SetPlaylistMembership(null);
            }
            else
            {
                UpdateMembershipState(_lastInfo);
            }
        }

        // The playlist index answers from local data only. Reading every playlist on every
        // track change would exhaust the API quota, so a refresh is started from the playlist
        // menu, where the checks are actually shown.
        private void UpdateMembershipState(TrackInfo info)
        {
            string trackId = MembershipTrackId(info);
            if (string.IsNullOrEmpty(trackId))
            {
                _form.SetPlaylistMembership(null);
                QueueLocalTrackResolution(info, false);
                return;
            }

            _form.SetPlaylistMembership(
                _membership.PlaylistsContaining(_playlists.Snapshot(), trackId));
        }

        // In local-session mode the card has no Spotify id. Resolve it once per track so the
        // heart and playlist signs can be shown without waiting for a click, and keep it while
        // the same track remains current.
        private string MembershipTrackId(TrackInfo info)
        {
            if (info == null) return null;
            if (!string.IsNullOrEmpty(info.SpotifyId)) return info.SpotifyId;
            return IsResolvedFor(info) ? _resolvedTrackId : null;
        }

        private bool IsResolvedFor(TrackInfo info)
        {
            if (info == null || string.IsNullOrEmpty(_resolvedTrackId)) return false;
            if (!string.Equals(info.Key, _resolvedTrackKey, StringComparison.Ordinal)) return false;
            return string.Equals(info.Source ?? string.Empty, _resolvedTrackSource ?? string.Empty,
                StringComparison.Ordinal);
        }

        private static string TrackStateKey(TrackInfo info)
        {
            if (info == null) return string.Empty;
            return (info.Source ?? string.Empty) + "|" + info.Key;
        }

        // A local track has no Spotify id, so one is resolved through the Web API. This is one
        // lookup per track, not a playlist scan; the playlist index is still read only from the
        // menu. Passing scanPlaylists asks the resolve to refresh the index afterwards too.
        private void QueueLocalTrackResolution(TrackInfo info, bool scanPlaylists)
        {
            if (_disposed || info == null || !info.HasSession) return;
            if (!string.IsNullOrEmpty(info.SpotifyId)) return;
            if (!string.Equals(info.Source, "local", StringComparison.Ordinal)) return;
            if (!_form.Visible) return;
            if (!_spotify.IsConnected) return;
            if (!_spotify.CanManageLibrary && !_spotify.CanManagePlaylists) return;

            string key = TrackStateKey(info);
            if (scanPlaylists) _scanAfterResolveKey = key;
            if (IsResolvedFor(info)) return;

            if (!scanPlaylists &&
                string.Equals(_resolveFailedKey, key, StringComparison.Ordinal) &&
                DateTime.UtcNow < _resolveRetryUtc)
            {
                return;
            }

            if (string.Equals(_resolvingTrackKey, key, StringComparison.Ordinal)) return;
            _resolvingTrackKey = key;
            var ignored = ResolveLocalTrackStateAsync(info);
        }

        private async Task ResolveLocalTrackStateAsync(TrackInfo info)
        {
            string key = TrackStateKey(info);
            try
            {
                string trackId = await _spotify.FindTrackIdAsync(info);
                if (_disposed || !IsStillCurrent(info)) return;
                if (string.IsNullOrEmpty(trackId))
                {
                    MarkResolveFailed(key);
                    return;
                }

                _resolveFailedKey = null;
                _resolvedTrackId = trackId;
                _resolvedTrackKey = info.Key;
                _resolvedTrackSource = info.Source;
                info.SpotifyId = trackId;
                _cache.Put(info);
                Log.Information("Resolved local track {Title} to Spotify id {TrackId}",
                    info.Title, trackId);
                UpdateMembershipState(_lastInfo);

                if (_spotify.CanManageLibrary)
                {
                    _likeSpotifyId = trackId;
                    bool? saved = await _spotify.IsTrackSavedAsync(trackId);
                    if (saved.HasValue && !_likeBusy && !_disposed && IsStillCurrent(info))
                    {
                        _form.SetLikeState(saved);
                    }
                }

                if (string.Equals(_scanAfterResolveKey, key, StringComparison.Ordinal) &&
                    !_disposed && IsStillCurrent(info))
                {
                    _scanAfterResolveKey = null;
                    await RefreshMembershipAsync(_playlists.Snapshot());
                }
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Could not resolve the local track for the library state");
                MarkResolveFailed(key);
            }
            finally
            {
                if (string.Equals(_resolvingTrackKey, key, StringComparison.Ordinal))
                {
                    _resolvingTrackKey = null;
                }
                if (string.Equals(_scanAfterResolveKey, key, StringComparison.Ordinal))
                {
                    _scanAfterResolveKey = null;
                }
            }
        }

        private void MarkResolveFailed(string key)
        {
            if (string.IsNullOrEmpty(key)) return;
            _resolveFailedKey = key;
            _resolveRetryUtc = DateTime.UtcNow.AddMinutes(2);
        }

        // The heart is only accurate when the Web API supplied a track id. In local-session mode
        // the id is resolved first. The state is read once per track, then refreshed when the
        // card or playlist menu is shown, so an idle track is not polled for likes.
        private void UpdateLikeState(TrackInfo info)
        {
            string key = info != null && info.HasSession
                ? (info.Source ?? string.Empty) + "|" + info.Key
                : string.Empty;
            if (!string.Equals(key, _likeKey, StringComparison.Ordinal))
            {
                _likeKey = key;
                _likeSpotifyId = null;
                if (_form.LikeState != null) _form.SetLikeState(null);
            }

            string trackId = info == null ? null : info.SpotifyId;
            if (string.IsNullOrEmpty(trackId)) trackId = MembershipTrackId(info);
            if (string.IsNullOrEmpty(trackId)) return;
            if (!_spotify.CanManageLibrary) return;
            if (string.Equals(trackId, _likeSpotifyId, StringComparison.Ordinal)) return;
            _likeSpotifyId = trackId;
            var ignored = CheckLikeStateAsync(trackId);
        }

        private async Task CheckLikeStateAsync(string trackId)
        {
            bool? saved = await _spotify.IsTrackSavedAsync(trackId);
            if (_disposed || saved == null || _likeBusy) return;
            if (!string.Equals(MembershipTrackId(_lastInfo), trackId, StringComparison.Ordinal)) return;
            _form.SetLikeState(saved);
        }

        private async void ToggleLike()
        {
            if (_likeBusy || _disposed) return;
            TrackInfo info = _lastInfo;
            if (info == null || !info.HasSession) return;

            if (!_spotify.IsConnected || !_spotify.CanManageLibrary)
            {
                // The heart is disabled in this state. Routine library actions never raise a
                // notification; Windows notifications are kept for urgent problems only.
                Log.Information("Ignoring a like request without a connected account with library permissions");
                return;
            }

            _likeBusy = true;
            _form.SetLikeBusy(true);
            try
            {
                string trackId = await _spotify.FindTrackIdAsync(info);
                if (string.IsNullOrEmpty(trackId))
                {
                    ShowBalloon("Now Playing", "Couldn't find this song on Spotify.", ToolTipIcon.Warning);
                    return;
                }
                if (!IsStillCurrent(info)) return;

                bool? saved = _form.LikeState;
                if (saved == null)
                {
                    // In local-session mode the saved state was never checked. The first click only
                    // adds: a track that turns out to be saved must not be removed by accident.
                    bool? existing = await _spotify.IsTrackSavedAsync(trackId);
                    if (!IsStillCurrent(info)) return;
                    if (existing == true)
                    {
                        _likeSpotifyId = trackId;
                        _form.SetLikeState(true);
                        Log.Information("{Title} is already in Liked Songs", info.Title);
                        return;
                    }
                }

                bool add = saved != true;
                SpotifyActionOutcome outcome = await _spotify.SetTrackSavedAsync(trackId, add);
                if (outcome == SpotifyActionOutcome.Accepted)
                {
                    _likeSpotifyId = trackId;
                    _form.SetLikeState(add);
                    Log.Information("{Action} {Title} \u2014 {Artist}", add ? "Liked" : "Unliked",
                        info.Title, info.Artist);
                }
                else
                {
                    ReportActionFailure(outcome, "update Liked Songs");
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Liking the current track failed");
                ShowBalloon("Spotify", "Could not update Liked Songs.", ToolTipIcon.Warning);
            }
            finally
            {
                _likeBusy = false;
                if (!_disposed) _form.SetLikeBusy(false);
            }
        }

        private async void ShowPlaylists(bool forceRefresh)
        {
            if (_playlistsLoading || _disposed) return;
            if (!_spotify.IsConnected || !_spotify.CanManagePlaylists)
            {
                // The plus is disabled in this state. Opening the playlist menu is a routine
                // action and must not raise a Windows notification.
                Log.Information("Ignoring a playlist request without a connected account with playlist permissions");
                return;
            }

            List<PlaylistInfo> cached = _playlists.Snapshot();
            if (!forceRefresh && cached.Count > 0 && _playlists.IsFresh(DateTime.UtcNow))
            {
                ShowPlaylistMenuAndRefresh(cached);
                return;
            }

            _playlistsLoading = true;
            try
            {
                List<PlaylistInfo> fetched = await _spotify.GetEditablePlaylistsAsync();
                if (_disposed) return;
                if (fetched == null)
                {
                    if (cached.Count > 0)
                    {
                        ShowPlaylistMenuAndRefresh(cached);
                        ShowBalloon("Now Playing", "Could not refresh your playlists; showing the saved list.",
                            ToolTipIcon.Warning);
                    }
                    else
                    {
                        ShowBalloon("Now Playing", "Could not load your playlists from Spotify.",
                            ToolTipIcon.Warning);
                    }
                    return;
                }

                _playlists.Update(fetched);
                _membership.Prune(PlaylistIds(fetched));
                ShowPlaylistMenuAndRefresh(fetched);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Loading the playlists failed");
                ShowBalloon("Now Playing", "Could not load your playlists from Spotify.",
                    ToolTipIcon.Warning);
            }
            finally
            {
                _playlistsLoading = false;
            }
        }

        private void ShowPlaylistMenuAndRefresh(List<PlaylistInfo> playlists)
        {
            TrackInfo info = _lastInfo;
            RefreshLikeStateNow(info);
            UpdateMembershipState(info);
            _form.ShowPlaylistMenu(playlists);

            // Show the cached checks immediately, then fill in the playlists whose snapshot_id
            // changed. The menu repaints each check as it arrives.
            if (_disposed) return;
            if (!_spotify.IsConnected || !_spotify.CanManagePlaylists) return;
            if (info == null || !info.HasSession) return;

            if (!string.IsNullOrEmpty(info.SpotifyId))
            {
                var ignored = RefreshMembershipAsync(playlists);
                return;
            }

            // The Windows media session does not expose a Spotify track id. Resolve it the same
            // way the heart and the add action do, then fill in the checks and scan changed
            // playlists. If a resolve is already running, it will pick up the scan request.
            if (IsResolvedFor(info))
            {
                var ignored = RefreshMembershipAsync(playlists);
            }
            else
            {
                QueueLocalTrackResolution(info, true);
            }
        }

        // The index is global, so a scan keeps going when the track changes. Each playlist is
        // read once per snapshot; after that every track is answered from local data.
        private async Task RefreshMembershipAsync(List<PlaylistInfo> playlists)
        {
            if (_membershipLoading) return;
            _membershipLoading = true;
            try
            {
                int scanned = 0;
                foreach (PlaylistInfo playlist in playlists)
                {
                    if (_disposed) break;
                    if (_membership.HasCompleteData(playlist.Id, playlist.SnapshotId)) continue;
                    if (_spotify.IsRateLimited) break;
                    if (scanned >= MembershipPlaylistsPerRefresh) break;
                    scanned++;

                    HashSet<string> ids = await _spotify.GetPlaylistTrackIdsAsync(playlist.Id);
                    if (_disposed) break;
                    if (ids == null)
                    {
                        if (_spotify.IsRateLimited) break;
                        continue;
                    }

                    _membership.Update(playlist.Id, playlist.SnapshotId, ids);
                    UpdateMembershipState(_lastInfo);

                    // Keep the burst small enough that the regular now-playing poll still
                    // gets its turn; Spotify rate limits development-mode apps aggressively.
                    await Task.Delay(1500);
                }
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Refreshing the playlist membership failed");
            }
            finally
            {
                _membershipLoading = false;
            }
        }

        private static List<string> PlaylistIds(IEnumerable<PlaylistInfo> playlists)
        {
            var ids = new List<string>();
            if (playlists == null) return ids;
            foreach (PlaylistInfo playlist in playlists)
            {
                if (playlist != null && !string.IsNullOrEmpty(playlist.Id)) ids.Add(playlist.Id);
            }
            return ids;
        }

        // A checked playlist menu item removes the current track; an unchecked one adds it. The
        // check comes from the same membership cache the menu was populated from, so a click
        // always does what the check in front of the playlist says.
        private async void TogglePlaylistMembership(PlaylistInfo playlist)
        {
            if (playlist == null || _disposed) return;
            TrackInfo info = _lastInfo;
            if (info == null || !info.HasSession) return;

            try
            {
                string trackId = await _spotify.FindTrackIdAsync(info);
                if (string.IsNullOrEmpty(trackId))
                {
                    ShowBalloon("Now Playing", "Couldn't find this song on Spotify.", ToolTipIcon.Warning);
                    return;
                }
                if (!IsStillCurrent(info)) return;

                bool remove = _membership.Contains(playlist.Id, trackId);
                SpotifyActionOutcome outcome = remove
                    ? await _spotify.RemoveTrackFromPlaylistAsync(playlist.Id, trackId)
                    : await _spotify.AddTrackToPlaylistAsync(playlist.Id, trackId);
                if (_disposed) return;

                if (outcome == SpotifyActionOutcome.Accepted)
                {
                    if (remove)
                    {
                        _membership.RemoveTrack(playlist.Id, trackId);
                        Log.Information("Removed {Title} from the playlist {Playlist}",
                            info.Title, playlist.Name);
                    }
                    else
                    {
                        _membership.AddTrack(playlist.Id, trackId);
                        Log.Information("Added {Title} to the playlist {Playlist}",
                            info.Title, playlist.Name);
                    }

                    if (IsStillCurrent(info))
                    {
                        _form.SetPlaylistMembership(
                            _membership.PlaylistsContaining(_playlists.Snapshot(), trackId));
                    }
                }
                else
                {
                    ReportActionFailure(outcome, remove
                        ? "remove the song from the playlist"
                        : "add the song to a playlist");
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Changing the playlist membership failed");
                ShowBalloon("Spotify", "Could not change the playlist.", ToolTipIcon.Warning);
            }
        }

        private bool IsStillCurrent(TrackInfo info)
        {
            return _lastInfo != null &&
                   string.Equals(_lastInfo.Key, info.Key, StringComparison.Ordinal) &&
                   string.Equals(_lastInfo.Source ?? string.Empty, info.Source ?? string.Empty,
                       StringComparison.Ordinal);
        }

        private void ReportActionFailure(SpotifyActionOutcome outcome, string action)
        {
            string message;
            switch (outcome)
            {
                case SpotifyActionOutcome.NotConnected:
                    message = "Spotify is not connected. Open Settings and connect your account.";
                    break;
                case SpotifyActionOutcome.MissingPermission:
                    message = "Spotify did not grant the permission this needs. Reconnect Spotify in Settings.";
                    break;
                case SpotifyActionOutcome.RateLimited:
                    message = "Spotify is limiting requests. Try again in a minute.";
                    break;
                default:
                    message = "Spotify did not accept the request.";
                    break;
            }

            Log.Warning("Could not {Action}: {Outcome}", action, outcome);
            ShowBalloon("Spotify", message, ToolTipIcon.Warning);
        }

        private void ShowBalloon(string title, string text, ToolTipIcon icon)
        {
            _notifyIcon.BalloonTipTitle = title;
            _notifyIcon.BalloonTipText = text;
            _notifyIcon.BalloonTipIcon = icon;
            _notifyIcon.ShowBalloonTip(4000);
        }

        private void OpenSpotify()
        {
            try
            {
                Process.Start(new ProcessStartInfo("spotify:") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Could not open Spotify");
                MessageBox.Show("Could not open Spotify.\n\n" + ex.Message,
                    "Now Playing", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void OpenSettings()
        {
            if (_settingsOpen || _disposed) return;
            _settingsOpen = true;
            _form.SuppressHide = true;
            try
            {
                using (var settings = new SettingsForm(_config, _spotify, SettingsChanged,
                           delegate(int value) { _form.SetOpacity(value); }))
                {
                    settings.ShowDialog();
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Settings dialog failed");
                MessageBox.Show("Could not open settings.\n\n" + ex.Message,
                    "Now Playing", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                _settingsOpen = false;
                _form.SuppressHide = false;
                _yearLookup.Enabled = _config.LookUpReleaseYear;
                _trayIconKey = null;
                UpdateTray(_lastInfo);
                BeginPoll();
            }
        }

        private void ShowAbout()
        {
            if (_aboutOpen || _disposed) return;
            _aboutOpen = true;
            try
            {
                using (var about = new AboutForm())
                {
                    about.ShowDialog();
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, "About dialog failed");
                MessageBox.Show("Could not open the about dialog.\n\n" + ex.Message,
                    "Now Playing", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                _aboutOpen = false;
            }
        }

        private void SettingsChanged()
        {
            _yearLookup.Enabled = _config.LookUpReleaseYear;
            _apiRetryUtc = DateTime.MinValue;
            _form.SetOpacity(_config.Opacity);
            UpdateLibraryState();

            bool useApi = UsingApi;
            if (useApi != _wasUsingApi)
            {
                _wasUsingApi = useApi;
                _lastEventPollUtc = DateTime.MinValue;
                _pollPending = false;
                _lastInfo = TrackInfo.Empty();
                _apiGapHeld = false;
                _form.UpdateTrack(_lastInfo);
                _form.SetPlaylistMembership(null);
                UpdateTray(_lastInfo);
                Log.Information("Metadata source changed to: {Source}",
                    useApi ? "Spotify Web API" : "Windows media session");
            }

            ApplyPollInterval();
            RefreshMenuChecks();
        }

        private void RefreshMenuChecks()
        {
            _connectItem.Visible = !_spotify.IsConnected || _spotify.NeedsReconnect;
            _connectItem.Text = _spotify.NeedsReconnect ? "Reconnect Spotify\u2026" : "Connect Spotify\u2026";
            _pinItem.Checked = _form.Pinned;
            _artItem.Checked = _config.UseAlbumArtTrayIcon;
            _startupItem.Checked = StartupManager.IsEnabled();
        }

        private void DisplaySettingsChanged(object sender, EventArgs e)
        {
            if (_form.IsDisposed) return;
            if (!_form.Visible)
            {
                _form.PositionNearTray();
            }
            _form.EnsureTopMost();
        }

        private void ExitApp()
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                _timer.Stop();
                _notifyIcon.Visible = false;
                Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= DisplaySettingsChanged;
                _form.SavePosition();
                _notifyIcon.Dispose();
                _form.Dispose();
                _spotify.Dispose();
                _yearLookup.Dispose();
                if (_currentTrayIcon != null && _currentTrayIcon != _defaultIcon) _currentTrayIcon.Dispose();
                _defaultIcon.Dispose();
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error while shutting down");
            }
            Application.Exit();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_disposed)
            {
                _disposed = true;
                _timer.Stop();
                _notifyIcon.Visible = false;
            }
            base.Dispose(disposing);
        }
    }
}
