using System;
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
        private bool _disposed;
        private bool _settingsOpen;
        private DateTime _apiRetryUtc = DateTime.MinValue;
        private DateTime _lastEventPollUtc = DateTime.MinValue;
        private bool _transportBusy;
        private bool _wasUsingApi;
        private bool _apiGapHeld;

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
            _wasUsingApi = _config.ShouldUseSpotifyApi(_spotify.IsConnected);
            Log.Information("Metadata source: {Source}",
                _wasUsingApi ? "Spotify Web API" : "Windows media session");
            _yearLookup = new ReleaseYearLookup { Enabled = _config.LookUpReleaseYear };
            _form = new NowPlayingForm(_config);
            var formHandle = _form.Handle; // create the window handle so second-instance signals work while hidden
            _form.SettingsRequested += delegate { OpenSettings(); };
            _form.PreviousRequested += delegate { RunTransport(TransportCommand.Previous); };
            _form.PlayPauseRequested += delegate { RunTransport(TransportCommand.PlayPause); };
            _form.NextRequested += delegate { RunTransport(TransportCommand.Next); };
            _reader.Changed += delegate
            {
                if (_disposed || _form.IsDisposed) return;
                if ((DateTime.UtcNow - _lastEventPollUtc).TotalMilliseconds < 1000) return;
                _lastEventPollUtc = DateTime.UtcNow;
                try
                {
                    _form.BeginInvoke(new Action(BeginPoll));
                }
                catch
                {
                }
            };
            _form.VisibilityChanged += delegate
            {
                if (_timer != null)
                {
                    _timer.Interval = _form.Visible ? 5000 : 10000;
                }
            };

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
            openSpotify.Click += delegate
            {
                try
                {
                    Process.Start(new ProcessStartInfo("spotify:") { UseShellExecute = true });
                }
                catch (Exception ex)
                {
                    MessageBox.Show("Could not open Spotify.\n\n" + ex.Message,
                        "Now Playing", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            };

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
            _notifyIcon.MouseDown += delegate { _form.NotifyTrayClick(); };
            _notifyIcon.DoubleClick += delegate
            {
                _form.NotifyTrayClick();
                ShowCardFromTray();
            };

            _timer = new Timer { Interval = 5000 };
            _timer.Tick += delegate
            {
                _form.EnsureTopMost();
                BeginPoll();
            };
            _timer.Start();
            if (!_form.Visible) _timer.Interval = 10000;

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
                _notifyIcon.BalloonTipText = "Reconnect Spotify in Settings to enable previous, play/pause and next.";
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
                    else
                    {
                        _form.NotifyTrayClick();
                        ShowCardFromTray();
                    }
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

        // The first run introduces the card. Later runs restore it when asked to or when it is
        // pinned: "Always on top" is meaningless if the card is left hidden after sign-in.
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
                if (_config.ShouldUseSpotifyApi(_spotify.IsConnected))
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
            if (_polling || _disposed) return;
            _polling = true;
            try
            {
                TrackInfo info;
                if (_config.ShouldUseSpotifyApi(_spotify.IsConnected))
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
            _notifyIcon.Text = Theme.Truncate(tooltip, 63);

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
            _form.NotifyTrayClick();
            if (_form.Visible)
            {
                if (_form.Pinned)
                {
                    _form.ShowCard();
                    return;
                }
                _form.HideCard();
            }
            else
            {
                ShowCardFromTray();
            }
        }

        private void ShowCardFromTray()
        {
            _form.ShowCard();
            BeginPoll();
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

        private void SettingsChanged()
        {
            _yearLookup.Enabled = _config.LookUpReleaseYear;
            _apiRetryUtc = DateTime.MinValue;
            _form.SetOpacity(_config.Opacity);

            bool useApi = _config.ShouldUseSpotifyApi(_spotify.IsConnected);
            if (useApi != _wasUsingApi)
            {
                _wasUsingApi = useApi;
                _lastInfo = TrackInfo.Empty();
                _apiGapHeld = false;
                _form.UpdateTrack(_lastInfo);
                UpdateTray(_lastInfo);
                Log.Information("Metadata source changed to: {Source}",
                    useApi ? "Spotify Web API" : "Windows media session");
            }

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
