using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;
using Serilog;
using NowPlaying.Core;
using NowPlaying.Infrastructure.Diagnostics;
using NowPlaying.Properties;
using NowPlaying.Infrastructure.Windows;
using NowPlaying.Presentation.Controls;

namespace NowPlaying.Presentation.Forms
{
    internal sealed class NowPlayingForm : Form
    {
        private readonly UserSettings _config;
        private readonly int _simulatedDpi;
        private readonly CoverView _cover;
        private readonly TextBlock _title;
        private readonly TextBlock _artist;
        private readonly TextBlock _album;
        private readonly TextBlock _status;
        private readonly ProgressLine _progress;
        private readonly TransportButton _previousButton;
        private readonly TransportButton _playPauseButton;
        private readonly TransportButton _nextButton;
        private readonly IconButton _playlistButton;
        private readonly ContextMenuStrip _playlistMenu;
        private readonly ToolTip _toolTip;
        private readonly Dictionary<Control, string> _toolTipText = new Dictionary<Control, string>();
        private readonly Timer _progressTimer;
        private TrackInfo _info;
        private string _coverKey;
        private int _coverLength = -1;
        private DateTime _progressAnchorUtc;
        private double _progressAnchorValue;
        private double _progressDurationMs;
        private bool _pinned;
        private bool _connected;
        private bool _canLike;
        private bool _canManagePlaylists;
        private bool? _likeState;
        private readonly Dictionary<string, PlaylistMembershipState> _playlistStates =
            new Dictionary<string, PlaylistMembershipState>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _playlistMenuBaseText =
            new Dictionary<string, string>(StringComparer.Ordinal);
        private bool _likeBusy;
        private bool _suppressHide;
        private bool _menuOpen;
        private bool _positioning;
        private bool _userMoved;
        private DateTime _deactivatedHideUtc = DateTime.MinValue;
        // Topmost loss and foreground failures can repeat on every tray tick/activation; keep the
        // first occurrence of each state and log it again at most once per throttle interval.
        private readonly LogThrottle _topMostRestoreWarnings = new LogThrottle();
        private readonly LogThrottle _foregroundWarnings = new LogThrottle();
        private readonly LogThrottle _uiWarnings = new LogThrottle();

        // How long after a deactivation hide a tray click still counts as the click that caused
        // it. The click event follows the deactivation by a few milliseconds.
        private static int DeactivationHideWindowMs => RuntimeOptions.Defaults.Tray.DeactivationHideWindowMs;

        public NowPlayingForm(UserSettings config) : this(config, 0)
        {
        }

        // simulatedDpi is a test seam: zero lays the card out for the real display, while a
        // value such as 144 or 192 lays it out for that simulated display DPI. Layout stays
        // suspended until the children exist so WinForms scales the form and every child
        // together; assigning AutoScaleDimensions before the children were added grew the form
        // but left the children at their unscaled 96-DPI coordinates.
        internal NowPlayingForm(UserSettings config, int simulatedDpi)
        {
            _config = config;
            _pinned = config.PinWindow;
            _simulatedDpi = simulatedDpi;

            SuspendLayout();
            Text = "Now Playing";
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            MinimizeBox = false;
            MaximizeBox = false;
            StartPosition = FormStartPosition.Manual;
            ClientSize = new Size(408, 164);
            BackColor = Theme.Background;
            DoubleBuffered = true;
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = Theme.AutoScaleDimensionsFor(simulatedDpi, CurrentAutoScaleDimensions);
            TopMost = _pinned;
            KeyPreview = true;

            SetStyle(ControlStyles.UserPaint |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw, true);

            _cover = new CoverView
            {
                Location = new Point(16, 16),
                Size = new Size(132, 132)
            };

            _title = new TextBlock
            {
                Location = new Point(162, 16),
                Size = new Size(208, 52),
                Font = Theme.TitleFont,
                ForeColor = Theme.Text,
                MaxLines = 2
            };

            _artist = new TextBlock
            {
                Location = new Point(162, 70),
                Size = new Size(208, 22),
                Font = Theme.ArtistFont,
                ForeColor = Theme.Accent,
                SingleLine = true
            };

            _album = new TextBlock
            {
                Location = new Point(162, 94),
                Size = new Size(208, 20),
                Font = Theme.SmallFont,
                ForeColor = Theme.Muted,
                SingleLine = true
            };

            _status = new TextBlock
            {
                Location = new Point(274, 122),
                Size = new Size(100, 18),
                Font = Theme.TinyFont,
                ForeColor = Theme.Faint,
                SingleLine = true
            };

            _progress = new ProgressLine
            {
                Location = new Point(0, 161),
                Size = new Size(408, 3)
            };

            // The local media session reports no position changes between polls, so the card
            // advances the progress line itself. The Web API keeps its sampled value.
            _progressTimer = new Timer { Interval = 250 };
            _progressTimer.Tick += delegate { AdvanceProgress(); };

            _previousButton = new TransportButton
            {
                Location = new Point(162, 116),
                Size = new Size(30, 30),
                Action = TransportAction.Previous,
                AccessibleName = "Previous track"
            };
            _previousButton.Click += delegate { Raise(PreviousRequested); };

            _playPauseButton = new TransportButton
            {
                Location = new Point(198, 116),
                Size = new Size(30, 30),
                Action = TransportAction.PlayPause,
                AccessibleName = "Play"
            };
            _playPauseButton.Click += delegate { Raise(PlayPauseRequested); };

            _nextButton = new TransportButton
            {
                Location = new Point(234, 116),
                Size = new Size(30, 30),
                Action = TransportAction.Next,
                AccessibleName = "Next track"
            };
            _nextButton.Click += delegate { Raise(NextRequested); };

            _playlistButton = new IconButton
            {
                Location = new Point(372, 16),
                Size = new Size(28, 28),
                Text = "+",
                Font = Theme.SymbolFont,
                Enabled = false,
                ForeColor = Theme.Text,
                RestColor = Theme.Text,
                AccessibleName = "Open Liked Songs and playlists"
            };
            _playlistButton.Click += delegate { Raise(PlaylistsRequested); };

            _playlistMenu = new ContextMenuStrip
            {
                Renderer = new DarkMenuRenderer(true),
                BackColor = Color.FromArgb(28, 28, 28),
                ForeColor = Theme.Text,
                Font = Theme.BodyFont,
                ShowImageMargin = false,
                ShowCheckMargin = true
            };
            _playlistMenu.Closed += delegate { MenuClosed(); };

            Controls.Add(_cover);
            Controls.Add(_title);
            Controls.Add(_artist);
            Controls.Add(_album);
            Controls.Add(_status);
            Controls.Add(_progress);
            Controls.Add(_previousButton);
            Controls.Add(_playPauseButton);
            Controls.Add(_nextButton);
            Controls.Add(_playlistButton);
            ResumeLayout(false);
            PositionProgressLine();

            _toolTip = new ToolTip();
            SetToolTip(_previousButton, "Previous track");
            SetToolTip(_playPauseButton, "Play / pause");
            SetToolTip(_nextButton, "Next track");
            SetToolTip(_cover, "Album cover");
            SetToolTip(_playlistButton, "Open Liked Songs and playlists");

            AttachDrag(this);

            if (_config.WindowX.HasValue && _config.WindowY.HasValue)
            {
                _userMoved = true;
            }

            UpdateTrack(TrackInfo.Empty());
            Deactivate += OnFormDeactivate;
            KeyDown += OnFormKeyDown;
            SetOpacity(_config.Opacity);
        }

        public event EventHandler PreviousRequested;
        public event EventHandler PlayPauseRequested;
        public event EventHandler NextRequested;
        public event EventHandler LikeRequested;
        public event EventHandler PlaylistsRequested;
        public event EventHandler PlaylistsRefreshRequested;
        public event EventHandler<PlaylistChoice> PlaylistChosen;
        public event EventHandler VisibilityChanged;

        [System.ComponentModel.Browsable(false)]
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool Pinned
        {
            get { return _pinned; }
            set
            {
                bool wasPinned = _pinned;
                bool changed = wasPinned != value;
                _pinned = value;
                TopMost = value;
                if (value) EnsureTopMost();
                if (!changed) return;
                _config.PinWindow = value;
                _config.Save();
                if (ShouldHideOnUnpin(wasPinned, _pinned, Visible, Form.ActiveForm == this,
                        _suppressHide, _menuOpen))
                {
                    ScheduleHideIfAllowed();
                }
            }
        }

        [System.ComponentModel.Browsable(false)]
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool SuppressHide
        {
            get { return _suppressHide; }
            set
            {
                bool changed = _suppressHide != value;
                _suppressHide = value;
                if (changed && !value) ScheduleHideIfAllowed();
            }
        }

        // Test seam: counts real ToolTip.SetToolTip calls so a test can prove that an unchanged
        // track does not reset the tooltips on every poll.
        internal int ToolTipUpdateCount { get; private set; }

        public void ShowCard()
        {
            if (!MayShowOrActivate(_suppressHide)) return;
            if (!Visible)
            {
                if (_userMoved) RestorePosition();
                else PositionNearTray();
                Show();
            }
            ActivateCard();
            Log.Information("Showing the card (pinned={Pinned})", _pinned);
        }

        // A tray click moves the foreground, and so deactivates the card, before the click
        // reaches the icon: the deactivation has already hidden the card by the time the click
        // event runs. That click meant "hide", so it must not show the card again.
        public bool WasJustHiddenByDeactivation()
        {
            if (Visible) return false;
            if ((DateTime.UtcNow - _deactivatedHideUtc).TotalMilliseconds > DeactivationHideWindowMs)
            {
                return false;
            }
            _deactivatedHideUtc = DateTime.MinValue;
            return true;
        }

        // Brings an already shown card back to the front and gives it the foreground without
        // showing it again, so the tray handling can restore focus after a double-click.
        public void ActivateCard()
        {
            TopMost = _pinned;
            EnsureTopMost();
            if (!MayShowOrActivate(_suppressHide)) return;
            BringToFront();
            Activate();

            if (NativeMethods.ActivateForeground(Handle))
            {
                _foregroundWarnings.Reset();
            }
            else
            {
                _foregroundWarnings.LogOnce("foreground",
                    () => Log.Warning("The card could not take the foreground window"));
            }
        }

        // While a modal dialog owns the foreground (SuppressHide), a show or activation request
        // must not show, raise or focus the card. Topmost style maintenance stays independent.
        internal static bool MayShowOrActivate(bool suppressHide)
        {
            return !suppressHide;
        }

        // The card hides itself when it loses the foreground, when the playlist menu closes, and
        // when it is unpinned while visible and inactive. Every automatic hide runs these checks,
        // and the queued path re-checks them before hiding.
        internal static bool ShouldAutoHide(bool pinned, bool visible, bool active, bool suppressHide,
            bool menuOpen)
        {
            return visible && !pinned && !active && !suppressHide && !menuOpen;
        }

        // Unpinning from the tray menu leaves the card visible and inactive: no deactivation will
        // follow, so the pin transition itself has to hide it. Unpinning an active or hidden card
        // schedules nothing (an active card hides on its next deactivation).
        internal static bool ShouldHideOnUnpin(bool wasPinned, bool nowPinned, bool visible, bool active,
            bool suppressHide, bool menuOpen)
        {
            return wasPinned && !nowPinned && ShouldAutoHide(nowPinned, visible, active, suppressHide, menuOpen);
        }

        // Windows can drop the topmost window style, for example when the app is started by
        // Windows at sign-in. Control.TopMost ignores a repeated assignment while the property
        // still reads true, so the style has to be checked and re-applied directly instead.
        public void EnsureTopMost()
        {
            if (!_pinned || !IsHandleCreated)
            {
                _topMostRestoreWarnings.Reset();
                return;
            }
            bool? hasTopMost = NativeMethods.HasTopMostStyle(Handle);
            if (hasTopMost == true)
            {
                // The style is present: the loss state ended, so a new loss logs promptly.
                _topMostRestoreWarnings.Reset();
                return;
            }
            if (hasTopMost == false)
                _topMostRestoreWarnings.LogOnce("lost-topmost",
                    () => Log.Warning("The card lost its always-on-top window style; restoring it"));
            NativeMethods.ApplyTopMost(Handle);
        }

        // The playlist menu keeps the card open while it is up and hides it when it goes away.
        private void MenuClosed()
        {
            _menuOpen = false;
            ScheduleHideIfAllowed();
        }

        // Queues a hide when the card should no longer stay open. The queued action re-checks
        // every condition because activation, menu state or the pin can change before it runs.
        private void ScheduleHideIfAllowed()
        {
            if (IsDisposed || Disposing || !IsHandleCreated) return;
            if (!ShouldAutoHide(_pinned, Visible, Form.ActiveForm == this, _suppressHide, _menuOpen)) return;
            try
            {
                BeginInvoke(new Action(delegate
                {
                    if (ShouldAutoHide(_pinned, Visible, Form.ActiveForm == this, _suppressHide, _menuOpen))
                    {
                        HideCard();
                    }
                }));
                _uiWarnings.ResetCategory("hide");
            }
            catch (InvalidOperationException) when (IsDisposed || Disposing)
            {
            }
            catch (Exception ex)
            {
                _uiWarnings.Warn("hide", "Could not schedule the card to hide", ex);
            }
        }

        public void SetLibraryState(bool connected, bool canLike, bool canManagePlaylists)
        {
            if ((_connected && !connected) || (_canManagePlaylists && !canManagePlaylists))
                _playlistMenu.Close();
            _connected = connected;
            _canLike = canLike;
            _canManagePlaylists = canManagePlaylists;
            UpdateActionButtons();
        }

        public void SetLikeState(bool? saved)
        {
            _likeState = saved;
            UpdateActionButtons();
        }

        public bool? LikeState
        {
            get { return _likeState; }
        }

        public void SetLikeBusy(bool busy)
        {
            _likeBusy = busy;
            UpdateActionButtons();
        }

        // The membership state of every playlist for the current track. Menu name, check,
        // enabled state and label come from this map; an entry that is absent is Unknown, never
        // "not in playlist". A null or empty map means there is no known state/permission, so
        // the plus keeps its ordinary glyph and no menu item claims to be known.
        public void SetPlaylistMembership(IReadOnlyDictionary<string, PlaylistMembershipState> states)
        {
            var next = new Dictionary<string, PlaylistMembershipState>(StringComparer.Ordinal);
            if (states != null)
            {
                foreach (KeyValuePair<string, PlaylistMembershipState> pair in states)
                {
                    if (!string.IsNullOrEmpty(pair.Key)) next[pair.Key] = pair.Value;
                }
            }

            if (SameStates(next)) return;
            _playlistStates.Clear();
            foreach (KeyValuePair<string, PlaylistMembershipState> pair in next)
            {
                _playlistStates[pair.Key] = pair.Value;
            }

            UpdateActionButtons();
            UpdatePlaylistMenuChecks();
        }

        private bool SameStates(Dictionary<string, PlaylistMembershipState> next)
        {
            if (next.Count != _playlistStates.Count) return false;
            foreach (KeyValuePair<string, PlaylistMembershipState> pair in next)
            {
                PlaylistMembershipState current;
                if (!_playlistStates.TryGetValue(pair.Key, out current) || current != pair.Value)
                {
                    return false;
                }
            }
            return true;
        }

        private PlaylistMembershipState PlaylistState(string playlistId)
        {
            if (string.IsNullOrEmpty(playlistId)) return PlaylistMembershipState.Unknown;
            PlaylistMembershipState state;
            return _playlistStates.TryGetValue(playlistId, out state)
                ? state
                : PlaylistMembershipState.Unknown;
        }

        private int CountPlaylists(PlaylistMembershipState state)
        {
            int count = 0;
            foreach (PlaylistMembershipState value in _playlistStates.Values)
            {
                if (value == state) count++;
            }
            return count;
        }

        private void UpdateActionButtons()
        {
            bool hasItem = _info != null && _info.HasSession;
            bool supported = hasItem && _info.SupportsLibraryActions;
            bool canLike = supported && _connected && _canLike;
            bool canUsePlaylists = supported && _connected && _canManagePlaylists;
            _playlistButton.Enabled = canLike || canUsePlaylists;
            _playlistButton.Cursor = _playlistButton.Enabled ? Cursors.Hand : Cursors.Default;
            bool liked = canLike && _likeState == true;
            int containing = canUsePlaylists ? CountPlaylists(PlaylistMembershipState.KnownContains) : 0;
            _playlistButton.CircleCheck = liked || containing > 0;
            string hint;
            if (hasItem && !supported) hint = "Library actions are available for tracks only";
            else if (!_connected) hint = "Connect Spotify in Settings to save songs";
            else if (!_canLike && !_canManagePlaylists) hint = "Reconnect Spotify in Settings to save songs";
            else if (!hasItem) hint = "No active track to save";
            else if (liked && containing > 0) hint = "Saved to Liked Songs and in your playlists";
            else if (liked) hint = "Saved to Liked Songs";
            else if (containing > 0) hint = "In " + containing + " of your playlists";
            else if (canUsePlaylists && CountPlaylists(PlaylistMembershipState.Unknown) > 0) hint = "Checking your playlists";
            else hint = "Open Liked Songs and playlists";
            _playlistButton.AccessibleName = hint;
            SetToolTip(_playlistButton, hint);

            if (_playlistMenu?.Items.Count > 0 && _playlistMenu.Items[0] is ToolStripMenuItem likedItem)
            {
                likedItem.Enabled = canLike && !_likeBusy;
                likedItem.Checked = liked;
                likedItem.Text = _likeBusy ? "Liked Songs (updating\u2026)"
                    : canLike && !_likeState.HasValue ? "Liked Songs (checking\u2026)" : "Liked Songs";
                likedItem.ToolTipText = !_canLike ? "Reconnect Spotify in Settings to use Liked Songs"
                    : liked ? "Remove from Liked Songs"
                    : _likeState == false ? "Add to Liked Songs" : "Liked Songs status unknown";
            }
        }

        public void ShowPlaylistMenu(IReadOnlyList<PlaylistInfo> playlists, bool loadFailed = false)
        {
            if (IsDisposed || !Visible) return;

            PopulatePlaylistMenu(playlists, loadFailed);
            if (_playlistMenu.Visible) return;
            _menuOpen = true;
            _playlistMenu.Show(_playlistButton, new Point(0, _playlistButton.Height),
                ToolStripDropDownDirection.BelowLeft);
        }

        // Split out of ShowPlaylistMenu so the checked state can be tested without showing a
        // window, and so a background membership read can repaint the checks while it is open.
        internal void PopulatePlaylistMenu(IReadOnlyList<PlaylistInfo> playlists, bool loadFailed = false)
        {
            // ToolStripItemCollection.Clear only detaches items without disposing them, and
            // ToolStripItem.Dispose only marks an item disposed while it still has an owner, so
            // dispose each old item while it is still in the collection.
            int keep = _playlistMenu.Visible ? 1 : 0;
            while (_playlistMenu.Items.Count > keep)
            {
                _playlistMenu.Items[keep].Dispose();
            }
            _playlistMenuBaseText.Clear();
            if (keep == 0)
            {
                var liked = new ToolStripMenuItem("Liked Songs");
                liked.Click += delegate { Raise(LikeRequested); };
                _playlistMenu.Items.Add(liked);
            }
            UpdateActionButtons();
            if (!_canManagePlaylists) return;

            _playlistMenu.Items.Add(new ToolStripSeparator());
            if (playlists?.Count > 0)
            {
                foreach (PlaylistInfo playlist in playlists)
                {
                    if (playlist == null || string.IsNullOrEmpty(playlist.Id)) continue;
                    PlaylistInfo chosen = playlist;
                    string baseText = Theme.Truncate(playlist.Name, 48);
                    _playlistMenuBaseText[playlist.Id] = baseText;
                    var item = new ToolStripMenuItem(baseText);
                    item.Tag = playlist.Id;
                    item.CheckOnClick = false;
                    // Capture the state shown when the item is pressed: a background scan may
                    // change the check between press and click, and the action must follow what
                    // the user clicked. Keyboard activation (no mouse press) uses the current
                    // displayed state.
                    bool mousePressed = false;
                    PlaylistMembershipState pressedState = PlaylistMembershipState.Unknown;
                    item.MouseDown += delegate
                    {
                        mousePressed = true;
                        pressedState = PlaylistState(playlist.Id);
                    };
                    item.MouseLeave += delegate { mousePressed = false; };
                    item.Click += delegate
                    {
                        PlaylistMembershipState clicked = mousePressed
                            ? pressedState
                            : PlaylistState(playlist.Id);
                        mousePressed = false;
                        RaisePlaylistChosen(chosen, clicked);
                    };
                    _playlistMenu.Items.Add(item);
                    ApplyPlaylistMenuItemState(item, playlist.Id);
                }
            }
            else
            {
                var empty = new ToolStripMenuItem(loadFailed ? "Playlist list unavailable"
                    : playlists == null ? "Loading playlists\u2026" : "No editable playlists");
                empty.Enabled = false;
                _playlistMenu.Items.Add(empty);
            }

            if (playlists == null && !loadFailed) return;
            _playlistMenu.Items.Add(new ToolStripSeparator());
            var refresh = new ToolStripMenuItem("Refresh list");
            refresh.Click += delegate { Raise(PlaylistsRefreshRequested); };
            _playlistMenu.Items.Add(refresh);
        }

        internal ContextMenuStrip PlaylistMenu
        {
            get { return _playlistMenu; }
        }

        private void UpdatePlaylistMenuChecks()
        {
            if (_playlistMenu == null || _playlistMenu.IsDisposed) return;
            bool changed = false;
            foreach (ToolStripItem entry in _playlistMenu.Items)
            {
                var item = entry as ToolStripMenuItem;
                if (item == null || !(item.Tag is string playlistId)) continue;
                if (ApplyPlaylistMenuItemState(item, playlistId)) changed = true;
            }
            if (changed) _playlistMenu.Invalidate();
        }

        // Unknown entries are disabled and labelled "(checking...)" so they are never presented
        // as "not in playlist" and cannot be clicked into a blind add; known entries carry their
        // check or no-check according to the tri-state membership cache.
        private bool ApplyPlaylistMenuItemState(ToolStripMenuItem item, string playlistId)
        {
            PlaylistMembershipState state = PlaylistState(playlistId);
            string baseText;
            if (!_playlistMenuBaseText.TryGetValue(playlistId, out baseText)) baseText = item.Text;
            bool unknown = state == PlaylistMembershipState.Unknown;
            bool contains = state == PlaylistMembershipState.KnownContains;
            string text = unknown ? baseText + " (checking\u2026)" : baseText;
            string accessible = unknown ? baseText + ", checking membership" : baseText;
            string tooltip = unknown ? "Checking whether this playlist contains the track" : null;
            bool changed = item.Checked != contains || item.Enabled != !unknown ||
                           item.Text != text || item.AccessibleName != accessible ||
                           item.ToolTipText != tooltip;
            if (!changed) return false;

            item.Checked = contains;
            item.Enabled = !unknown;
            item.Text = text;
            item.AccessibleName = accessible;
            item.ToolTipText = tooltip;
            return true;
        }

        private void RaisePlaylistChosen(PlaylistInfo playlist, PlaylistMembershipState state)
        {
            var handler = PlaylistChosen;
            if (handler != null) handler(this, new PlaylistChoice(playlist, state));
        }

        public void HideCard()
        {
            SavePosition();
            if (Visible) Log.Information("Hiding the card (pinned={Pinned})", _pinned);
            Hide();
        }

        public void SavePosition()
        {
            if (!_userMoved) return;
            _config.WindowX = Left;
            _config.WindowY = Top;
            _config.Save();
        }

        public void UpdateTrack(TrackInfo info)
        {
            _info = info ?? TrackInfo.Empty();
            if (!_info.SupportsLibraryActions)
            {
                // Episodes, ads, API local files and other non-track items have no like or playlist
                // state. Drop anything left from the previous item so the disabled button never
                // shows a stale check.
                if (_likeState != null) SetLikeState(null);
                if (_playlistStates.Count > 0) SetPlaylistMembership(null);
            }

            string title;
            string artist;
            string album;
            string status;

            bool apiProblem = !string.IsNullOrEmpty(_info.StatusMessage) &&
                              (_info.StatusMessage.IndexOf("RATE LIMITED", StringComparison.OrdinalIgnoreCase) >= 0 ||
                               _info.StatusMessage.IndexOf("UNAVAILABLE", StringComparison.OrdinalIgnoreCase) >= 0);

            if (!_info.HasSession)
            {
                if (apiProblem)
                {
                    title = "Spotify unavailable";
                    artist = "Retrying automatically";
                    album = "Local desktop fallback is used when available";
                    status = _info.StatusMessage;
                }
                else
                {
                    title = "Nothing playing";
                    artist = "Start a song in Spotify";
                    album = "Waiting for Spotify";
                    status = _info.Source == "api" ? "NO PLAYBACK" : "NOT DETECTED";
                }
            }
            else
            {
                title = string.IsNullOrWhiteSpace(_info.Title) ? "Advertisement" : _info.Title;
                artist = string.IsNullOrWhiteSpace(_info.DisplayArtist) ? "Unknown artist" : _info.DisplayArtist;
                album = FormatAlbum(_info);
                status = (_info.IsPlaying ? "\u25CF  PLAYING" : "\u25CF  PAUSED") +
                         (_info.Source == "api" ? "  \u00B7  API" : "  \u00B7  LOCAL");
            }

            SetText(_title, title);
            SetText(_artist, artist);
            SetText(_album, album);
            SetText(_status, status);
            LayoutTrackText();
            _status.ForeColor = apiProblem
                ? Theme.Warning
                : (!_info.HasSession
                    ? Theme.Faint
                    : (_info.IsPlaying ? Theme.StatusPlaying : Theme.Faint));
            string sourceLabel = _info.Source == "api" ? "Spotify Web API" : "Windows media session";
            SetToolTip(_status, !_info.HasSession
                ? (apiProblem
                    ? "Spotify is temporarily unavailable. Showing the local desktop session when possible."
                    : "No active playback (" + sourceLabel + ")")
                : (string.IsNullOrEmpty(_info.DeviceName)
                    ? "Playing via " + sourceLabel
                    : "Playing on " + _info.DeviceName + " via " + sourceLabel));
            _progress.Value = _info.Progress;
            RestartProgressProjection();

            _previousButton.Enabled = _info.HasSession && _info.CanSkipPrevious;
            _playPauseButton.Enabled = _info.HasSession && _info.CanTogglePlayPause;
            _nextButton.Enabled = _info.HasSession && _info.CanSkipNext;
            _playPauseButton.IsPlaying = _info.IsPlaying;
            _playPauseButton.AccessibleName = _info.IsPlaying ? "Pause" : "Play";

            string key = _info.HasSession
                ? (_info.Source ?? string.Empty) + "|" + _info.Key
                : string.Empty;
            if (_info.HasCover)
            {
                if (!string.Equals(key, _coverKey, StringComparison.Ordinal) ||
                    _cover.ImageKey == null ||
                    _info.CoverBytes.Length != _coverLength)
                {
                    var image = DecodeCover(_info.CoverBytes);
                    _cover.SetCover(key, image);
                    _coverKey = key;
                    _coverLength = _info.CoverBytes.Length;
                }
            }
            else
            {
                _cover.ClearCover();
                _coverKey = null;
                _coverLength = -1;
            }

            UpdateActionButtons();
        }

        // A release-year lookup finishes after the track is already on the card. Refresh only the
        // album line so the progress projection keeps its anchor instead of snapping back to the
        // position from the poll that started the track.
        public void UpdateYear(int? year)
        {
            if (_info == null || !_info.HasSession) return;
            _info.Year = year;
            SetText(_album, FormatAlbum(_info));
            LayoutTrackText();
        }

        public void UpdateArtists(string allArtists)
        {
            if (_info == null || !_info.HasSession) return;
            _info.AllArtists = allArtists;
            if (string.IsNullOrWhiteSpace(_info.DisplayArtist)) return;
            SetText(_artist, _info.DisplayArtist);
            LayoutTrackText();
        }

        // A long artist list wraps to two lines: into the title's unused second line when the
        // title is short, otherwise over the album line, which then moves to the tooltip.
        private void LayoutTrackText()
        {
            bool wraps = !FitsOneLine(_artist);
            bool usesTitleSpace = wraps && FitsOneLine(_title);
            bool showAlbum = !wraps || usesTitleSpace;
            int lineHeight = TextRenderer.MeasureText("Ag", _artist.Font, Size.Empty, TextFormatFlags.NoPadding).Height;

            _title.Height = Theme.ScaleInt(PaintDpi, usesTitleSpace ? 30f : 52f);
            _artist.SingleLine = !wraps;
            _artist.Bounds = new Rectangle(_artist.Left, Theme.ScaleInt(PaintDpi, usesTitleSpace ? 48f : 70f),
                _artist.Width, wraps ? lineHeight * 2 : Theme.ScaleInt(PaintDpi, 22f));
            _artist.Invalidate();
            _album.Visible = showAlbum;
            SetToolTip(_artist, !wraps ? string.Empty
                : showAlbum ? _artist.Text : _artist.Text + Environment.NewLine + _album.Text);
        }

        private static bool FitsOneLine(TextBlock block)
        {
            return TextRenderer.MeasureText(block.Text, block.Font, Size.Empty,
                TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width <= block.Width;
        }

        private static string FormatAlbum(TrackInfo info)
        {
            string album = info.Album ?? string.Empty;
            if (info.Year.HasValue)
            {
                album = string.IsNullOrWhiteSpace(album)
                    ? info.Year.Value.ToString()
                    : album + "  \u00B7  " + info.Year.Value;
            }
            return album;
        }

        public void SetOpacity(int percent)
        {
            _config.Opacity = Math.Max(0, Math.Min(100, percent));
            try
            {
                Opacity = _config.Opacity / 100.0;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Could not apply window opacity");
            }
        }

        // Called after a display change. Hidden cards are positioned near the tray as before; a
        // visible card keeps a user-chosen position that is still mostly on screen, and an
        // off-screen visible card is brought back near the tray.
        public void RevalidateDisplayBounds()
        {
            if (IsDisposed) return;
            var bounds = new Rectangle(Left, Top, Width, Height);
            if (ShouldRepositionForDisplayChange(Visible, bounds, SystemInformation.VirtualScreen))
            {
                PositionNearTray();
            }
        }

        internal static bool ShouldRepositionForDisplayChange(bool visible, Rectangle bounds, Rectangle virtualScreen)
        {
            if (!visible) return true;
            return !IsMostlyOnScreen(bounds, virtualScreen);
        }

        internal static bool IsMostlyOnScreen(Rectangle rectangle, Rectangle virtualScreen)
        {
            Rectangle visible = Rectangle.Intersect(virtualScreen, rectangle);
            if (visible.Width <= 0 || visible.Height <= 0) return false;
            return visible.Width * visible.Height >= rectangle.Width * rectangle.Height / 2;
        }

        public void RestorePosition()
        {
            if (_config.WindowX.HasValue && _config.WindowY.HasValue)
            {
                var rectangle = new Rectangle(_config.WindowX.Value, _config.WindowY.Value, Width, Height);
                if (IsMostlyOnScreen(rectangle))
                {
                    _positioning = true;
                    Location = new Point(_config.WindowX.Value, _config.WindowY.Value);
                    _positioning = false;
                    return;
                }
            }
            PositionNearTray();
        }

        private static bool IsMostlyOnScreen(Rectangle rectangle)
        {
            return IsMostlyOnScreen(rectangle, SystemInformation.VirtualScreen);
        }

        public void PositionNearTray()
        {
            var area = Screen.PrimaryScreen.WorkingArea;
            int x = area.Right - Width - 12;
            int y = area.Bottom - Height - 12;
            _positioning = true;
            Location = new Point(Math.Max(area.Left + 8, x), Math.Max(area.Top + 8, y));
            _positioning = false;
        }

        // The card does not use CS_DROPSHADOW: the system shadow is drawn a few pixels behind
        // the window, so it reads as a second panel peeking out from under the card.
        protected override CreateParams CreateParams
        {
            get
            {
                var parameters = base.CreateParams;
                if (_pinned)
                {
                    parameters.ExStyle |= NativeMethods.WsExTopmost;
                }
                return parameters;
            }
        }

        protected override void WndProc(ref Message message)
        {
            if (_pinned &&
                message.Msg == NativeMethods.WmSysCommand &&
                (message.WParam.ToInt32() & 0xFFF0) == NativeMethods.ScMinimize)
            {
                return;
            }
            base.WndProc(ref message);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            NativeMethods.UseCustomWindowShape(Handle);
            ApplyRegion();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (_pinned && WindowState == FormWindowState.Minimized)
            {
                WindowState = FormWindowState.Normal;
                Activate();
            }
            // Auto-scaling moves the form's bounds before it scales the children, so placing the
            // progress line here while a scale is pending would make WinForms scale it a second
            // time. The constructor and OnDpiChanged place it once the scale has finished.
            if (!AutoScalePending)
            {
                PositionProgressLine();
            }
            ApplyRegion();
        }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            LayoutTrackText();
            PositionProgressLine();
            ApplyRegion();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (Visible && _pinned) EnsureTopMost();
            if (_progressTimer != null)
            {
                if (Visible && ProgressProjection.Applies(_info)) _progressTimer.Start();
                else _progressTimer.Stop();
            }
            var handler = VisibilityChanged;
            if (handler != null) handler(this, EventArgs.Empty);
        }

        protected override void OnLocationChanged(EventArgs e)
        {
            base.OnLocationChanged(e);
            if (!_positioning) _userMoved = true;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.Clear(Theme.Background);

            var bounds = new RectangleF(0.5f, 0.5f, ClientSize.Width - 1f, ClientSize.Height - 1f);
            float radius = Theme.Scale(PaintDpi, 15f);
            using (var path = Theme.RoundedRect(bounds, radius))
            {
                using (var brush = new LinearGradientBrush(bounds,
                           Theme.BackgroundTop, Theme.Background, 90f))
                {
                    e.Graphics.FillPath(brush, path);
                }

                var highlightBounds = new RectangleF(bounds.X, bounds.Y, bounds.Width, bounds.Height);
                using (var highlight = new LinearGradientBrush(highlightBounds,
                           Color.FromArgb(13, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90f))
                {
                    e.Graphics.FillPath(highlight, path);
                }

                using (var pen = new Pen(Color.FromArgb(85, 255, 255, 255), 1f))
                {
                    e.Graphics.DrawPath(pen, path);
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _progressTimer.Dispose();
                _playlistMenu.Dispose();
                _toolTip.Dispose();
                _cover.Dispose();
            }
            base.Dispose(disposing);
        }

        // Anchors the projection at the position that was just read. The anchor is kept while
        // the card is hidden so that showing it again resumes from the real elapsed time.
        private void RestartProgressProjection()
        {
            // Anchor at the moment the sample was read (local track info carries it), so time the
            // poll spent reaching the UI is not projected away and snapped back on the next poll.
            DateTime nowUtc = DateTime.UtcNow;
            DateTime sampleUtc = _info != null ? _info.ReadAtUtc : DateTime.MinValue;
            if (sampleUtc <= DateTime.MinValue || sampleUtc > nowUtc ||
                (nowUtc - sampleUtc).TotalSeconds > 30)
            {
                sampleUtc = nowUtc;
            }
            _progressAnchorUtc = sampleUtc;
            _progressAnchorValue = _progress.Value;
            _progressDurationMs = _info.DurationMs;
            if (Visible && ProgressProjection.Applies(_info)) _progressTimer.Start();
            else _progressTimer.Stop();
        }

        private void AdvanceProgress()
        {
            if (!Visible || !ProgressProjection.Applies(_info))
            {
                _progressTimer.Stop();
                return;
            }

            double elapsed = (DateTime.UtcNow - _progressAnchorUtc).TotalMilliseconds;
            _progress.Value = ProgressProjection.Advance(_progressAnchorValue, _progressDurationMs, elapsed);
        }

        private void OnFormDeactivate(object sender, EventArgs e)
        {
            if (_pinned || _suppressHide || _menuOpen) return;
            if (!Visible || IsDisposed || Disposing || !IsHandleCreated) return;
            try
            {
                BeginInvoke(new Action(delegate
                {
                    if (!ShouldAutoHide(_pinned, Visible, Form.ActiveForm == this, _suppressHide, _menuOpen))
                    {
                        return;
                    }
                    _deactivatedHideUtc = DateTime.UtcNow;
                    HideCard();
                }));
                _uiWarnings.ResetCategory("deactivate");
            }
            catch (InvalidOperationException) when (IsDisposed || Disposing)
            {
            }
            catch (Exception ex)
            {
                _uiWarnings.Warn("deactivate", "Could not schedule the card to hide after deactivation", ex);
            }
        }

        private void OnFormKeyDown(object sender, KeyEventArgs e)
        {
            // Esc is the only card keyboard shortcut; the buttons themselves are mouse-only.
            if (e.KeyCode == Keys.Escape)
            {
                HideCard();
                e.Handled = true;
            }
        }

        private void ApplyRegion()
        {
            if (ClientSize.Width <= 1 || ClientSize.Height <= 1) return;
            using (var path = Theme.RoundedRect(new RectangleF(0, 0, ClientSize.Width, ClientSize.Height),
                       Theme.Scale(PaintDpi, 15f)))
            {
                var old = Region;
                Region = new Region(path);
                if (old != null) old.Dispose();
            }
        }

        // WinForms scales the progress line with the rest of the card. Recomputing it from the
        // current client size and display scale keeps its bottom edge flush and its thickness
        // proportional at every scale.
        private void PositionProgressLine()
        {
            if (_progress == null) return;
            int thickness = Math.Max(1, Theme.ScaleInt(PaintDpi, 3f));
            _progress.Location = new Point(0, Math.Max(0, ClientSize.Height - thickness));
            _progress.Size = new Size(ClientSize.Width, thickness);
        }

        private bool AutoScalePending
        {
            get
            {
                SizeF factor = AutoScaleFactor;
                return factor.Width != 1f || factor.Height != 1f;
            }
        }

        private void AttachDrag(Control control)
        {
            if (!(control is CardButton))
            {
                control.MouseDown += DragMouseDown;
            }

            foreach (Control child in control.Controls)
            {
                AttachDrag(child);
            }
        }

        // Paint and the rounded-corner region follow the same scale as the layout (the card is
        // 15 px corners at 96 DPI). The internal constructor can supply a simulated display DPI.
        private int PaintDpi
        {
            get { return _simulatedDpi > 0 ? _simulatedDpi : DeviceDpi; }
        }

        private void DragMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            NativeMethods.ReleaseDragCapture();
            NativeMethods.SendMessage(Handle, NativeMethods.WmNcLButtonDown,
                (IntPtr)NativeMethods.HtCaption, IntPtr.Zero);
        }

        private static void SetText(TextBlock block, string text)
        {
            if (!string.Equals(block.Text, text, StringComparison.Ordinal))
            {
                block.Text = text;
            }
        }

        private void SetToolTip(Control control, string text)
        {
            string current;
            if (_toolTipText.TryGetValue(control, out current) &&
                string.Equals(current, text ?? string.Empty, StringComparison.Ordinal))
            {
                return;
            }
            _toolTipText[control] = text ?? string.Empty;
            _toolTip.SetToolTip(control, text);
            ToolTipUpdateCount++;
        }

        private void Raise(EventHandler handler)
        {
            if (handler != null) handler(this, EventArgs.Empty);
        }

        private Image DecodeCover(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0) return null;
            try
            {
                using (var stream = new MemoryStream(bytes))
                using (var image = Image.FromStream(stream))
                {
                    var result = new Bitmap(image);
                    _uiWarnings.ResetCategory("cover decode");
                    return result;
                }
            }
            catch (Exception ex)
            {
                _uiWarnings.Warn("cover decode", "Could not decode the card album cover", ex);
                return null;
            }
        }
    }
}
