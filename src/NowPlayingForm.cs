using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;
using Serilog;

namespace NowPlaying
{
    internal sealed class NowPlayingForm : Form
    {
        private readonly AppConfig _config;
        private readonly CoverView _cover;
        private readonly TextBlock _title;
        private readonly TextBlock _artist;
        private readonly TextBlock _album;
        private readonly TextBlock _status;
        private readonly ProgressLine _progress;
        private readonly TransportButton _previousButton;
        private readonly TransportButton _playPauseButton;
        private readonly TransportButton _nextButton;
        private readonly IconButton _menuButton;
        private readonly IconButton _likeButton;
        private readonly IconButton _playlistButton;
        private readonly ContextMenuStrip _cardMenu;
        private readonly ContextMenuStrip _playlistMenu;
        private readonly ToolStripMenuItem _pinMenuItem;
        private readonly ToolTip _toolTip;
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
        private HashSet<string> _playlistIds = new HashSet<string>(StringComparer.Ordinal);
        private bool _likeBusy;
        private bool _suppressHide;
        private bool _menuOpen;
        private bool _positioning;
        private bool _userMoved;
        private DateTime _deactivatedHideUtc = DateTime.MinValue;

        // How long after a deactivation hide a tray click still counts as the click that caused
        // it. The click event follows the deactivation by a few milliseconds.
        private const int DeactivationHideWindowMs = 300;

        public NowPlayingForm(AppConfig config)
        {
            _config = config;
            _pinned = config.PinWindow;

            Text = "Now Playing";
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            MinimizeBox = false;
            MaximizeBox = false;
            StartPosition = FormStartPosition.Manual;
            ClientSize = new Size(408, 164);
            MinimumSize = new Size(300, 140);
            BackColor = Theme.Background;
            DoubleBuffered = true;
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96f, 96f);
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
                Action = TransportAction.Previous
            };
            _previousButton.Click += delegate { Raise(PreviousRequested); };

            _playPauseButton = new TransportButton
            {
                Location = new Point(198, 116),
                Size = new Size(30, 30),
                Action = TransportAction.PlayPause
            };
            _playPauseButton.Click += delegate { Raise(PlayPauseRequested); };

            _nextButton = new TransportButton
            {
                Location = new Point(234, 116),
                Size = new Size(30, 30),
                Action = TransportAction.Next
            };
            _nextButton.Click += delegate { Raise(NextRequested); };

            _menuButton = new IconButton
            {
                Location = new Point(376, 8),
                Size = new Size(24, 24),
                Text = "\u22EE",
                Font = new Font("Segoe UI Symbol", 12f, FontStyle.Regular, GraphicsUnit.Point)
            };
            _menuButton.Click += delegate { ShowCardMenu(); };

            // The two library actions sit in the free strip along the right edge, under the menu
            // button. The heart fills when the track is saved; the plus opens the playlist list.
            _likeButton = new IconButton
            {
                Location = new Point(376, 38),
                Size = new Size(24, 24),
                Text = "\u2661",
                Font = new Font("Segoe UI Symbol", 15f, FontStyle.Regular, GraphicsUnit.Point),
                Enabled = false,
                ForeColor = Theme.Text,
                RestColor = Theme.Text,
                AccessibleName = "Add to Liked Songs"
            };
            _likeButton.Click += delegate { Raise(LikeRequested); };

            _playlistButton = new IconButton
            {
                Location = new Point(376, 68),
                Size = new Size(24, 24),
                Text = "+",
                Font = new Font("Segoe UI Symbol", 16f, FontStyle.Regular, GraphicsUnit.Point),
                Enabled = false,
                ForeColor = Theme.Text,
                RestColor = Theme.Text,
                AccessibleName = "Add to a playlist"
            };
            _playlistButton.Click += delegate { Raise(PlaylistsRequested); };

            _cardMenu = new ContextMenuStrip
            {
                Renderer = new DarkMenuRenderer(),
                BackColor = Color.FromArgb(28, 28, 28),
                ForeColor = Theme.Text,
                Font = Theme.BodyFont,
                ShowImageMargin = false,
                ShowCheckMargin = true
            };
            _pinMenuItem = new ToolStripMenuItem("Always on top");
            _pinMenuItem.CheckOnClick = true;
            _pinMenuItem.Checked = _pinned;
            _pinMenuItem.Click += delegate { Pinned = _pinMenuItem.Checked; };
            var openSpotifyItem = new ToolStripMenuItem("Open Spotify");
            openSpotifyItem.Click += delegate { Raise(OpenSpotifyRequested); };
            var settingsItem = new ToolStripMenuItem("Settings\u2026");
            settingsItem.Click += delegate { Raise(SettingsRequested); };
            _cardMenu.Items.Add(_pinMenuItem);
            _cardMenu.Items.Add(openSpotifyItem);
            _cardMenu.Items.Add(settingsItem);
            _cardMenu.Opening += delegate { _pinMenuItem.Checked = _pinned; };
            _cardMenu.Closed += delegate { MenuClosed(); };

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
            Controls.Add(_menuButton);
            Controls.Add(_likeButton);
            Controls.Add(_playlistButton);

            _toolTip = new ToolTip();
            _toolTip.SetToolTip(_previousButton, "Previous track");
            _toolTip.SetToolTip(_playPauseButton, "Play / pause");
            _toolTip.SetToolTip(_nextButton, "Next track");
            _toolTip.SetToolTip(_menuButton, "More options");
            _toolTip.SetToolTip(_cover, "Album cover");
            _toolTip.SetToolTip(_likeButton, "Add to Liked Songs");
            _toolTip.SetToolTip(_playlistButton, "Add to a playlist");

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

        public event EventHandler SettingsRequested;
        public event EventHandler OpenSpotifyRequested;
        public event EventHandler PreviousRequested;
        public event EventHandler PlayPauseRequested;
        public event EventHandler NextRequested;
        public event EventHandler LikeRequested;
        public event EventHandler PlaylistsRequested;
        public event EventHandler PlaylistsRefreshRequested;
        public event EventHandler<PlaylistInfo> PlaylistChosen;
        public event EventHandler VisibilityChanged;

        [System.ComponentModel.Browsable(false)]
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        internal ContextMenuStrip CardMenu
        {
            get { return _cardMenu; }
        }

        [System.ComponentModel.Browsable(false)]
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool Pinned
        {
            get { return _pinned; }
            set
            {
                bool changed = _pinned != value;
                _pinned = value;
                TopMost = value;
                if (value) EnsureTopMost();
                if (_pinMenuItem != null)
                {
                    _pinMenuItem.Checked = value;
                }
                if (!changed) return;
                _config.PinWindow = value;
                _config.Save();
            }
        }

        [System.ComponentModel.Browsable(false)]
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool SuppressHide
        {
            get { return _suppressHide; }
            set { _suppressHide = value; }
        }

        public void ShowCard()
        {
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
            BringToFront();
            Activate();

            // While the modal settings dialog is open it owns the foreground; the card must not
            // pull focus away from it.
            if (!_suppressHide && !NativeMethods.ActivateForeground(Handle))
            {
                Log.Information("The card could not take the foreground window");
            }
        }

        // Windows can drop the topmost window style, for example when the app is started by
        // Windows at sign-in. Control.TopMost ignores a repeated assignment while the property
        // still reads true, so the style has to be checked and re-applied directly instead.
        public void EnsureTopMost()
        {
            if (!_pinned || !IsHandleCreated) return;
            if (NativeMethods.HasTopMostStyle(Handle)) return;
            Log.Information("The card lost its always-on-top window style; restoring it");
            NativeMethods.ApplyTopMost(Handle);
        }

        private void ShowCardMenu()
        {
            _menuOpen = true;
            _pinMenuItem.Checked = _pinned;
            _cardMenu.Show(_menuButton, new Point(0, _menuButton.Height), ToolStripDropDownDirection.BelowLeft);
        }

        // Both menus keep the card open while they are up and hide it when they go away, the
        // same way the card menu always has.
        private void MenuClosed()
        {
            _menuOpen = false;
            if (IsDisposed || Disposing || _pinned || _suppressHide || Form.ActiveForm == this) return;
            try
            {
                BeginInvoke(new Action(delegate
                {
                    if (!IsDisposed && !_pinned && !_suppressHide && Form.ActiveForm != this)
                    {
                        HideCard();
                    }
                }));
            }
            catch
            {
            }
        }

        // Controls the two library buttons. A connection without the library scopes is offered a
        // reconnect instead of a click that Spotify would refuse.
        public void SetLibraryState(bool connected, bool canLike, bool canManagePlaylists)
        {
            _connected = connected;
            _canLike = canLike;
            _canManagePlaylists = canManagePlaylists;
            UpdateActionButtons();
        }

        public void SetLikeState(bool? saved)
        {
            _likeState = saved;
            bool filled = saved == true;
            _likeButton.Accent = filled;
            _likeButton.Text = filled ? "\u2665" : "\u2661";
            _likeButton.AccessibleName = filled ? "Saved to Liked Songs" : "Add to Liked Songs";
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

        // The ids of the user's playlists that contain the current track. An empty or null list
        // means "not known to be in a playlist"; the plus keeps its ordinary glyph. At least one
        // id turns the plus into the green circle-check.
        public void SetPlaylistMembership(IReadOnlyList<string> playlistIds)
        {
            var next = new HashSet<string>(StringComparer.Ordinal);
            if (playlistIds != null)
            {
                foreach (string id in playlistIds)
                {
                    if (!string.IsNullOrEmpty(id)) next.Add(id);
                }
            }

            if (_playlistIds.SetEquals(next)) return;
            _playlistIds = next;
            _playlistButton.CircleCheck = next.Count > 0;
            _playlistButton.AccessibleName = next.Count > 0
                ? "In " + next.Count + " of your playlists"
                : "Add to a playlist";
            UpdateActionButtons();
            UpdatePlaylistMenuChecks();
        }

        private void UpdateActionButtons()
        {
            bool session = _info != null && _info.HasSession;
            _likeButton.Enabled = session && _connected && _canLike && !_likeBusy;
            _playlistButton.Enabled = session && _connected && _canManagePlaylists;
            _likeButton.Cursor = _likeButton.Enabled ? Cursors.Hand : Cursors.Default;
            _playlistButton.Cursor = _playlistButton.Enabled ? Cursors.Hand : Cursors.Default;

            string likeHint;
            if (!_connected) likeHint = "Connect Spotify in Settings to like songs";
            else if (!_canLike) likeHint = "Reconnect Spotify in Settings to like songs";
            else if (_likeState == true) likeHint = "Saved to Liked Songs \u2014 click to remove";
            else likeHint = "Add to Liked Songs";
            _toolTip.SetToolTip(_likeButton, likeHint);

            string playlistHint;
            if (!_connected) playlistHint = "Connect Spotify in Settings to use playlists";
            else if (!_canManagePlaylists) playlistHint = "Reconnect Spotify in Settings to use playlists";
            else if (_playlistIds.Count > 0)
            {
                playlistHint = "In " + _playlistIds.Count +
                               (_playlistIds.Count == 1 ? " playlist" : " playlists") +
                               " \u2014 click to see or add";
            }
            else playlistHint = "Add to a playlist";
            _toolTip.SetToolTip(_playlistButton, playlistHint);
        }

        public void ShowPlaylistMenu(IReadOnlyList<PlaylistInfo> playlists)
        {
            if (IsDisposed || !Visible) return;

            PopulatePlaylistMenu(playlists);
            _menuOpen = true;
            _playlistMenu.Show(_playlistButton, new Point(0, _playlistButton.Height),
                ToolStripDropDownDirection.BelowLeft);
        }

        // Split out of ShowPlaylistMenu so the checked state can be tested without showing a
        // window, and so a background membership read can repaint the checks while it is open.
        internal void PopulatePlaylistMenu(IReadOnlyList<PlaylistInfo> playlists)
        {
            _playlistMenu.Items.Clear();
            if (playlists != null && playlists.Count > 0)
            {
                foreach (PlaylistInfo playlist in playlists)
                {
                    PlaylistInfo chosen = playlist;
                    var item = new ToolStripMenuItem(Theme.Truncate(playlist.Name, 48));
                    item.Tag = playlist.Id;
                    item.Checked = _playlistIds.Contains(playlist.Id);
                    item.CheckOnClick = false;
                    item.Click += delegate { RaisePlaylistChosen(chosen); };
                    _playlistMenu.Items.Add(item);
                }
            }
            else
            {
                var empty = new ToolStripMenuItem("No editable playlists");
                empty.Enabled = false;
                _playlistMenu.Items.Add(empty);
            }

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
                bool contains = _playlistIds.Contains(playlistId);
                if (item.Checked == contains) continue;
                item.Checked = contains;
                changed = true;
            }
            if (changed) _playlistMenu.Invalidate();
        }

        private void RaisePlaylistChosen(PlaylistInfo playlist)
        {
            var handler = PlaylistChosen;
            if (handler != null) handler(this, playlist);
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
                artist = string.IsNullOrWhiteSpace(_info.Artist) ? "Unknown artist" : _info.Artist;
                album = _info.Album ?? string.Empty;
                status = (_info.IsPlaying ? "\u25CF  PLAYING" : "\u25CF  PAUSED") +
                         (_info.Source == "api" ? "  \u00B7  API" : "  \u00B7  LOCAL");
            }

            if (_info.Year.HasValue)
            {
                album = string.IsNullOrWhiteSpace(album)
                    ? _info.Year.Value.ToString()
                    : album + "  \u00B7  " + _info.Year.Value;
            }

            SetText(_title, title);
            SetText(_artist, artist);
            SetText(_album, album);
            SetText(_status, status);
            _status.ForeColor = apiProblem
                ? Color.FromArgb(230, 190, 90)
                : (!_info.HasSession
                    ? Theme.Faint
                    : (_info.IsPlaying ? Color.FromArgb(176, Theme.Accent) : Theme.Faint));
            string sourceLabel = _info.Source == "api" ? "Spotify Web API" : "Windows media session";
            _toolTip.SetToolTip(_status, !_info.HasSession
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

        public void RefreshSettings()
        {
            _pinned = _config.PinWindow;
            TopMost = _pinned;
            EnsureTopMost();
            SavePosition();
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
            Rectangle visible = Rectangle.Intersect(SystemInformation.VirtualScreen, rectangle);
            if (visible.Width <= 0 || visible.Height <= 0) return false;
            return visible.Width * visible.Height >= rectangle.Width * rectangle.Height / 2;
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
            if (_progress != null)
            {
                _progress.Location = new Point(0, Math.Max(0, ClientSize.Height - 3));
                _progress.Size = new Size(ClientSize.Width, 3);
            }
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
            float radius = DeviceDpi > 120 ? 18f : 15f;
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
                _cardMenu.Dispose();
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
            _progressAnchorUtc = DateTime.UtcNow;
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

            BeginInvoke(new Action(delegate
            {
                if (_pinned || _suppressHide || _menuOpen) return;
                if (!Visible || Form.ActiveForm == this) return;
                _deactivatedHideUtc = DateTime.UtcNow;
                HideCard();
            }));
        }

        private void OnFormKeyDown(object sender, KeyEventArgs e)
        {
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
                       DeviceDpi > 120 ? 18f : 15f))
            {
                var old = Region;
                Region = new Region(path);
                if (old != null) old.Dispose();
            }
        }

        private void AttachDrag(Control control)
        {
            if (!(control is IconButton) && !(control is TransportButton))
            {
                control.MouseDown += DragMouseDown;
            }

            foreach (Control child in control.Controls)
            {
                AttachDrag(child);
            }
        }

        private void DragMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            NativeMethods.ReleaseCapture();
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

        private void Raise(EventHandler handler)
        {
            if (handler != null) handler(this, EventArgs.Empty);
        }

        private static Image DecodeCover(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0) return null;
            try
            {
                using (var stream = new MemoryStream(bytes))
                using (var image = Image.FromStream(stream))
                {
                    return new Bitmap(image);
                }
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Could not decode the album cover");
                return null;
            }
        }
    }
}
