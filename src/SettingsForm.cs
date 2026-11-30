using System;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace NowPlaying
{
    internal sealed class SettingsForm : Form
    {
        private readonly AppConfig _config;
        private readonly SpotifyClient _spotify;
        private readonly Action _onChanged;
        private readonly Action<int> _onTransparencyPreview;
        private readonly TextBox _clientId;
        private readonly Button _connect;
        private readonly Button _disconnect;
        private readonly Label _status;
        private readonly CheckBox _artCheck;
        private readonly CheckBox _yearCheck;
        private readonly CheckBox _startupCheck;
        private bool _loading;

        public SettingsForm(AppConfig config, SpotifyClient spotify, Action onChanged,
            Action<int> onTransparencyPreview)
        {
            _config = config;
            _spotify = spotify;
            _onChanged = onChanged;
            _onTransparencyPreview = onTransparencyPreview;

            Text = "Now Playing settings";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(560, 640);
            BackColor = Theme.Background;
            ForeColor = Theme.Text;
            TopMost = true;
            KeyPreview = true;
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96f, 96f);

            var heading = MakeLabel("Settings", Theme.HeadingFont, Theme.Text, 20, 20, 520, 34);
            var subtitle = MakeLabel("Now Playing for Spotify", Theme.BodyFont, Theme.Muted, 20, 54, 520, 22);

            var separatorOne = MakeSeparator(20, 86, 520);

            var spotifyHeading = MakeLabel("SPOTIFY CONNECTION", Theme.SectionFont, Theme.Text, 20, 104, 520, 22);
            var description = MakeLabel(
                "Connect Spotify to use the Web API on every device, including the web player and your phone. " +
                "It also adds exact release years and high-resolution covers.",
                Theme.SmallFont, Theme.Muted, 20, 130, 520, 40);

            var dashboardLink = new LinkLabel
            {
                Text = "Open Spotify Developer Dashboard \u2197",
                Location = new Point(20, 174),
                Size = new Size(300, 20),
                Font = Theme.SmallFont,
                LinkColor = Theme.Accent,
                ActiveLinkColor = Color.White,
                VisitedLinkColor = Theme.Accent,
                BackColor = Color.Transparent
            };
            dashboardLink.LinkClicked += delegate
            {
                try
                {
                    Process.Start(new ProcessStartInfo("https://developer.spotify.com/dashboard")
                    {
                        UseShellExecute = true
                    });
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "Could not open the browser.\n\n" + ex.Message,
                        "Now Playing", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            };

            var redirectLabel = MakeLabel("Redirect URI \u2014 add this to your Spotify app:", Theme.SmallFont,
                Theme.Text, 20, 202, 420, 20);
            var redirectBox = new TextBox
            {
                Text = SpotifyClient.RedirectUri,
                Location = new Point(20, 224),
                Size = new Size(420, 24),
                ReadOnly = true,
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = Color.FromArgb(32, 32, 32),
                ForeColor = Theme.Muted,
                Font = new Font("Consolas", 9f, FontStyle.Regular, GraphicsUnit.Point)
            };
            var copyButton = MakeButton("Copy", 86, false);
            copyButton.Location = new Point(454, 222);
            copyButton.Click += delegate
            {
                try
                {
                    Clipboard.SetText(SpotifyClient.RedirectUri);
                    _status.Text = "Redirect URI copied.";
                    _status.ForeColor = Theme.Muted;
                }
                catch
                {
                }
            };

            var clientLabel = MakeLabel("Client ID:", Theme.SmallFont, Theme.Text, 20, 260, 100, 20);
            _clientId = new TextBox
            {
                Text = config.SpotifyClientId ?? string.Empty,
                Location = new Point(20, 282),
                Size = new Size(520, 24),
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = Color.FromArgb(32, 32, 32),
                ForeColor = Theme.Text,
                Font = new Font("Consolas", 9f, FontStyle.Regular, GraphicsUnit.Point)
            };

            _connect = MakeButton("Connect Spotify", 132, true);
            _connect.Location = new Point(20, 322);
            _connect.Click += ConnectClicked;
            if (_spotify.NeedsReconnect) _connect.Text = "Reconnect Spotify";

            _disconnect = MakeButton("Disconnect", 110, false);
            _disconnect.Location = new Point(162, 322);
            _disconnect.Enabled = _spotify.IsConnected;
            _disconnect.Click += DisconnectClicked;

            _status = MakeLabel(
                _spotify.NeedsReconnect
                    ? "Read-only \u00B7 reconnect for controls"
                    : (_spotify.IsConnected ? "Connected \u00B7 web + phone" : "Not connected."),
                Theme.SmallFont,
                _spotify.NeedsReconnect ? Color.FromArgb(230, 190, 90) :
                    (_spotify.IsConnected ? Theme.Accent : Theme.Muted),
                286, 329, 254, 20);

            var premiumNote = MakeLabel("Playback controls require Spotify Premium.",
                Theme.TinyFont, Theme.Faint, 20, 354, 320, 16);

            var separatorTwo = MakeSeparator(20, 368, 520);
            var displayHeading = MakeLabel("DISPLAY & DATA", Theme.SectionFont, Theme.Text, 20, 384, 520, 22);

            var transparencyLabel = MakeLabel("Transparency", Theme.SmallFont, Theme.Text,
                20, 414, 120, 20);
            int initialTransparency = Math.Max(10, Math.Min(100, config.Transparency));
            config.Transparency = initialTransparency;
            var transparencyValue = MakeLabel(initialTransparency + "%", Theme.SmallFont, Theme.Accent,
                468, 414, 60, 20);
            transparencyValue.TextAlign = ContentAlignment.MiddleRight;
            var transparencySlider = new TrackBar
            {
                Location = new Point(150, 406),
                Size = new Size(310, 42),
                Minimum = 10,
                Maximum = 100,
                TickFrequency = 10,
                SmallChange = 1,
                LargeChange = 10,
                Value = initialTransparency,
                TickStyle = TickStyle.BottomRight,
                BackColor = Theme.Background,
                ForeColor = Theme.Text
            };
            var transparencyHint = MakeLabel("10% minimum  ·  100% = invisible",
                Theme.TinyFont, Theme.Faint, 150, 448, 300, 16);
            transparencySlider.ValueChanged += delegate
            {
                if (_loading) return;
                _config.Transparency = transparencySlider.Value;
                transparencyValue.Text = transparencySlider.Value + "%";
                if (_onTransparencyPreview != null) _onTransparencyPreview(transparencySlider.Value);
            };

            _artCheck = new CheckBox
            {
                Text = "Use album art as the tray icon",
                Location = new Point(20, 470),
                Size = new Size(400, 24),
                Checked = config.UseAlbumArtTrayIcon,
                FlatStyle = FlatStyle.Flat,
                ForeColor = Theme.Text,
                BackColor = Color.Transparent,
                Font = Theme.SmallFont
            };

            _yearCheck = new CheckBox
            {
                Text = "Look up release year online (Deezer)",
                Location = new Point(20, 498),
                Size = new Size(400, 24),
                Checked = config.LookUpReleaseYear,
                FlatStyle = FlatStyle.Flat,
                ForeColor = Theme.Text,
                BackColor = Color.Transparent,
                Font = Theme.SmallFont
            };

            var privacy = MakeLabel(
                "When enabled, the song title, artist and album are sent to deezer.com. " +
                "No account details are shared, and results are cached.",
                Theme.SmallFont, Theme.Faint, 40, 524, 492, 32);

            _startupCheck = new CheckBox
            {
                Text = "Start with Windows (keeps the app in the tray after sign-in)",
                Location = new Point(20, 562),
                Size = new Size(500, 24),
                Checked = StartupManager.IsEnabled(),
                FlatStyle = FlatStyle.Flat,
                ForeColor = Theme.Text,
                BackColor = Color.Transparent,
                Font = Theme.SmallFont
            };
            _startupCheck.CheckedChanged += StartupChanged;

            var closeButton = MakeButton("Close", 102, false);
            closeButton.Location = new Point(438, 596);
            closeButton.Click += delegate { Close(); };

            var footer = MakeLabel("Tip: drag the small now-playing card to move it.",
                Theme.SmallFont, Theme.Faint, 20, 606, 400, 20);

            Controls.Add(heading);
            Controls.Add(subtitle);
            Controls.Add(separatorOne);
            Controls.Add(spotifyHeading);
            Controls.Add(description);
            Controls.Add(dashboardLink);
            Controls.Add(redirectLabel);
            Controls.Add(redirectBox);
            Controls.Add(copyButton);
            Controls.Add(clientLabel);
            Controls.Add(_clientId);
            Controls.Add(_connect);
            Controls.Add(_disconnect);
            Controls.Add(_status);
            Controls.Add(premiumNote);
            Controls.Add(separatorTwo);
            Controls.Add(displayHeading);
            Controls.Add(transparencyLabel);
            Controls.Add(transparencyValue);
            Controls.Add(transparencySlider);
            Controls.Add(transparencyHint);
            Controls.Add(_artCheck);
            Controls.Add(_yearCheck);
            Controls.Add(privacy);
            Controls.Add(_startupCheck);
            Controls.Add(closeButton);
            Controls.Add(footer);

            _loading = false;
            KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Escape) Close();
            };
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            NativeMethods.EnableDarkTitleBar(Handle);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            _config.UseAlbumArtTrayIcon = _artCheck.Checked;
            _config.LookUpReleaseYear = _yearCheck.Checked;
            _config.SpotifyClientId = _clientId.Text.Trim();
            _config.Save();
            if (_onChanged != null) _onChanged();
            base.OnFormClosing(e);
        }

        private async void ConnectClicked(object sender, EventArgs e)
        {
            _loading = true;
            _connect.Enabled = false;
            _disconnect.Enabled = false;
            _clientId.Enabled = false;
            _status.Text = "Waiting for Spotify login in your browser\u2026";
            _status.ForeColor = Theme.Muted;

            try
            {
                await _spotify.ConnectAsync(_clientId.Text.Trim());
                if (IsDisposed) return;
                _clientId.Text = _config.SpotifyClientId;
                _status.Text = _spotify.NeedsReconnect
                    ? "Read-only \u00B7 reconnect for controls"
                    : "Connected \u00B7 web + phone";
                _status.ForeColor = _spotify.NeedsReconnect ? Color.FromArgb(230, 190, 90) : Theme.Accent;
                _disconnect.Enabled = true;
                if (_onChanged != null) _onChanged();
            }
            catch (Exception ex)
            {
                if (IsDisposed) return;
                _status.Text = "Not connected.";
                _status.ForeColor = Color.FromArgb(255, 128, 128);
                MessageBox.Show(this, ex.Message, "Spotify connection",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                _loading = false;
                if (!IsDisposed)
                {
                    _connect.Enabled = true;
                    _clientId.Enabled = true;
                    _connect.Text = _spotify.NeedsReconnect ? "Reconnect Spotify" : "Connect Spotify";
                    if (!_disconnect.Enabled) _disconnect.Enabled = _spotify.IsConnected;
                }
            }
        }

        private void DisconnectClicked(object sender, EventArgs e)
        {
            var answer = MessageBox.Show(this,
                "Disconnect Spotify? The app will fall back to the local Windows media session, release years will use Deezer, and high-resolution covers will be removed.",
                "Disconnect Spotify", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (answer != DialogResult.Yes) return;

            _spotify.Disconnect();
            _status.Text = "Not connected.";
            _status.ForeColor = Theme.Muted;
            _disconnect.Enabled = false;
            if (_onChanged != null) _onChanged();
        }

        private void StartupChanged(object sender, EventArgs e)
        {
            if (_loading) return;
            try
            {
                StartupManager.SetEnabled(_startupCheck.Checked);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this,
                    "Could not update the Windows startup entry.\n\n" + ex.Message,
                    "Now Playing", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                _loading = true;
                _startupCheck.Checked = StartupManager.IsEnabled();
                _loading = false;
            }
        }

        private static Label MakeLabel(string text, Font font, Color color,
            int x, int y, int width, int height)
        {
            return new Label
            {
                Text = text,
                Location = new Point(x, y),
                Size = new Size(width, height),
                Font = font,
                ForeColor = color,
                BackColor = Color.Transparent,
                AutoSize = false
            };
        }

        private static Label MakeSeparator(int x, int y, int width)
        {
            return new Label
            {
                Location = new Point(x, y),
                Size = new Size(width, 1),
                BackColor = Theme.Border,
                AutoSize = false
            };
        }

        private static Button MakeButton(string text, int width, bool accent)
        {
            var button = new Button
            {
                Text = text,
                Size = new Size(width, 34),
                FlatStyle = FlatStyle.Flat,
                Font = Theme.SmallFont,
                BackColor = accent ? Theme.Accent : Color.FromArgb(36, 36, 36),
                ForeColor = accent ? Color.FromArgb(8, 35, 18) : Theme.Text,
                Cursor = Cursors.Hand,
                UseVisualStyleBackColor = false
            };
            button.FlatAppearance.BorderColor = accent ? Theme.Accent : Theme.Border;
            button.FlatAppearance.BorderSize = 1;
            button.FlatAppearance.MouseOverBackColor = accent ? Theme.AccentDim : Color.FromArgb(48, 48, 48);
            button.FlatAppearance.MouseDownBackColor = accent ? Theme.AccentDim : Color.FromArgb(56, 56, 56);
            return button;
        }
    }
}
