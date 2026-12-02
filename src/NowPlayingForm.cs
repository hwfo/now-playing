using System;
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
        private readonly ContextMenuStrip _cardMenu;
        private readonly ToolStripMenuItem _pinMenuItem;
        private readonly ToolTip _toolTip;
        private TrackInfo _info;
        private string _coverKey;
        private int _coverLength = -1;
        private bool _pinned;
        private bool _suppressHide;
        private bool _menuOpen;
        private bool _positioning;
        private bool _userMoved;
        private DateTime _lastTrayClickUtc = DateTime.MinValue;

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
            var settingsItem = new ToolStripMenuItem("Settings\u2026");
            settingsItem.Click += delegate { Raise(SettingsRequested); };
            _cardMenu.Items.Add(_pinMenuItem);
            _cardMenu.Items.Add(settingsItem);
            _cardMenu.Opening += delegate { _pinMenuItem.Checked = _pinned; };
            _cardMenu.Closed += delegate { CardMenuClosed(); };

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

            _toolTip = new ToolTip();
            _toolTip.SetToolTip(_previousButton, "Previous track");
            _toolTip.SetToolTip(_playPauseButton, "Play / pause");
            _toolTip.SetToolTip(_nextButton, "Next track");
            _toolTip.SetToolTip(_menuButton, "More options");
            _toolTip.SetToolTip(_cover, "Album cover");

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
        public event EventHandler PreviousRequested;
        public event EventHandler PlayPauseRequested;
        public event EventHandler NextRequested;
        public event EventHandler VisibilityChanged;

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

        public void NotifyTrayClick()
        {
            _lastTrayClickUtc = DateTime.UtcNow;
        }

        public void ShowCard()
        {
            if (!Visible)
            {
                if (_userMoved) RestorePosition();
                else PositionNearTray();
                Show();
            }
            TopMost = _pinned;
            EnsureTopMost();
            BringToFront();
            Activate();
            Log.Information("Showing the card (pinned={Pinned})", _pinned);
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

        private void CardMenuClosed()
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
                _cardMenu.Dispose();
                _toolTip.Dispose();
                _cover.Dispose();
            }
            base.Dispose(disposing);
        }

        private void OnFormDeactivate(object sender, EventArgs e)
        {
            if (_pinned || _suppressHide || _menuOpen) return;
            if ((DateTime.UtcNow - _lastTrayClickUtc).TotalMilliseconds < 450) return;

            BeginInvoke(new Action(delegate
            {
                if (!_pinned && !_suppressHide && Form.ActiveForm != this)
                {
                    HideCard();
                }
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
