using System;
using System.Diagnostics;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;
using Serilog;

namespace NowPlaying
{
    internal sealed class SettingsForm : Form
    {
        private static readonly MetadataSource[] SourceOrder =
        {
            MetadataSource.Auto,
            MetadataSource.Local
        };

        private static readonly string[] SourceLabels =
        {
            "Spotify API",
            "Local session"
        };

        private readonly AppConfig _config;
        private readonly SpotifyClient _spotify;
        private readonly Action _onChanged;
        private readonly Action<int> _onOpacityPreview;
        private readonly Func<DialogResult> _saveFailurePrompt;
        private readonly Func<string, Task<bool>> _connectAsync;
        private readonly Func<string, bool> _copyToClipboard;
        private readonly Func<bool> _readStartup;
        private readonly Action<bool> _writeStartup;
        private readonly Action<string> _showConnectFailure;
        private readonly TextBox _clientId;
        private readonly Button _connect;
        private readonly Button _disconnect;
        private readonly Label _status;
        private readonly DarkSegmentedControl _sourcePicker;
        private readonly CheckBox _artCheck;
        private readonly CheckBox _yearCheck;
        private readonly CheckBox _startupCheck;
        private readonly Font _codeFont;
        private bool _initializing;
        private bool _connecting;
        private bool _shutdownClose;

        public SettingsForm(AppConfig config, SpotifyClient spotify, Action onChanged,
            Action<int> onOpacityPreview) : this(config, spotify, onChanged, onOpacityPreview, 0)
        {
        }

        // simulatedDpi is a test seam: zero lays the dialog out for the real display, while a
        // value such as 144 or 192 lays it out for that simulated display DPI. Layout stays
        // suspended until every control exists so WinForms scales the dialog and its children
        // together; assigning AutoScaleDimensions before adding the controls scaled the form
        // but left the controls at their unscaled 96-DPI coordinates.
        // The optional delegates are test seams: simulatedDpi, saveFailurePrompt, connectAsync,
        // clipboardWriter, readStartup, writeStartup and connectFailurePrompt let tests drive the
        // dialog's real logic without a browser, a real clipboard, the registry, a modal message
        // box or a real settings file. Production callers use the Spotify client, Clipboard,
        // StartupManager and the app's own config path.
        internal SettingsForm(AppConfig config, SpotifyClient spotify, Action onChanged,
            Action<int> onOpacityPreview, int simulatedDpi, Func<DialogResult> saveFailurePrompt = null,
            Func<string, Task<bool>> connectAsync = null, Func<string, bool> clipboardWriter = null,
            Func<bool> readStartup = null, Action<bool> writeStartup = null,
            Action<string> connectFailurePrompt = null)
        {
            _initializing = true;
            _config = config;
            _spotify = spotify;
            _onChanged = onChanged;
            _onOpacityPreview = onOpacityPreview;
            _saveFailurePrompt = saveFailurePrompt;
            _connectAsync = connectAsync ?? (clientId => _spotify.ConnectAsync(clientId));
            _copyToClipboard = clipboardWriter ?? DefaultCopyToClipboard;
            _readStartup = readStartup ?? StartupManager.IsEnabled;
            _writeStartup = writeStartup ?? StartupManager.SetEnabled;
            _showConnectFailure = connectFailurePrompt ?? DefaultShowConnectFailure;
            _codeFont = new Font("Consolas", 9f, FontStyle.Regular, GraphicsUnit.Point);

            SuspendLayout();
            Text = "Now Playing settings";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(560, 680);
            BackColor = Theme.Background;
            ForeColor = Theme.Text;
            TopMost = true;
            KeyPreview = true;
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = Theme.AutoScaleDimensionsFor(simulatedDpi, CurrentAutoScaleDimensions);

            var heading = MakeLabel("Settings", Theme.HeadingFont, Theme.Text, 20, 20, 520, 34);
            var subtitle = MakeLabel("Now Playing for Spotify", Theme.BodyFont, Theme.Muted, 20, 54, 520, 22);

            var separatorOne = MakeSeparator(20, 86, 520);

            var spotifyHeading = MakeLabel("SPOTIFY CONNECTION", Theme.SectionFont, Theme.Text, 20, 104, 520, 22);
            var description = MakeLabel(
                "Connect Spotify to use the Web API on every device, including the web player and your phone. " +
                "It also adds exact release years, high-resolution covers, Liked Songs and playlist editing.",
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
                    Log.Error(ex, "Could not open the Spotify developer dashboard");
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
                Font = _codeFont
            };
            var copyButton = MakeButton("Copy", 86, false);
            copyButton.Location = new Point(454, 222);
            copyButton.Click += delegate { CopyRedirectUri(); };

            var clientLabel = MakeLabel("Client ID:", Theme.SmallFont, Theme.Text, 20, 260, 100, 20);
            _clientId = new TextBox
            {
                Text = config.SpotifyClientId ?? string.Empty,
                Location = new Point(20, 282),
                Size = new Size(520, 24),
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = Color.FromArgb(32, 32, 32),
                ForeColor = Theme.Text,
                Font = _codeFont
            };

            _connect = MakeButton(ConnectButtonText(_spotify.ReconnectRequired, _spotify.NeedsReconnect), 132, true);
            _connect.Location = new Point(20, 322);
            _connect.Click += ConnectClicked;

            _disconnect = MakeButton("Disconnect", 110, false);
            _disconnect.Location = new Point(162, 322);
            _disconnect.Enabled = _spotify.IsConnected;
            _disconnect.Click += DisconnectClicked;

            ConnectionUiState initialStatus = DescribeConnectionUi(_spotify.ReconnectRequired,
                _spotify.ReconnectReason, _spotify.NeedsReconnect, _spotify.IsConnected,
                _spotify.IsRateLimited, _config.PreferredSource);
            _status = MakeLabel(initialStatus.StatusText, Theme.SmallFont, initialStatus.StatusColor,
                286, 329, 254, 20);
            _status.AccessibleDescription = initialStatus.AccessibleDescription;

            var premiumNote = MakeLabel("Playback controls require Spotify Premium.",
                Theme.TinyFont, Theme.Faint, 20, 354, 320, 16);

            var separatorTwo = MakeSeparator(20, 368, 520);
            var displayHeading = MakeLabel("SOURCE & DISPLAY", Theme.SectionFont, Theme.Text, 20, 384, 140, 22);

            _sourcePicker = new DarkSegmentedControl
            {
                Location = new Point(166, 380),
                Size = new Size(374, 30),
                Options = SourceLabels,
                AccessibleName = "Now-playing source"
            };
            int sourceIndex = Array.IndexOf(SourceOrder, config.PreferredSource);
            _sourcePicker.SelectedIndex = sourceIndex >= 0 ? sourceIndex : 0;
            _sourcePicker.SelectedIndexChanged += SourceChanged;

            var sourceHint = MakeLabel(
                "Local: metadata local; Spotify handles track IDs, likes and playlists on demand when connected.",
                Theme.SmallFont, Theme.Faint, 20, 418, 520, 18);

            var opacityLabel = MakeLabel("Opacity", Theme.SmallFont, Theme.Text,
                20, 448, 120, 20);
            int initialOpacity = Math.Max(0, Math.Min(100, config.Opacity));
            config.Opacity = initialOpacity;
            var opacityValue = MakeLabel(initialOpacity + "%", Theme.SmallFont, Theme.Accent,
                468, 448, 60, 20);
            opacityValue.TextAlign = ContentAlignment.MiddleRight;
            var opacitySlider = new TrackBar
            {
                Location = new Point(150, 440),
                Size = new Size(310, 42),
                Minimum = 0,
                Maximum = 100,
                TickFrequency = 10,
                SmallChange = 1,
                LargeChange = 10,
                Value = initialOpacity,
                TickStyle = TickStyle.BottomRight,
                BackColor = Theme.Background,
                ForeColor = Theme.Text
            };
            var opacityHint = MakeLabel("0% = invisible  ·  100% = fully opaque",
                Theme.TinyFont, Theme.Faint, 150, 482, 300, 16);
            opacitySlider.ValueChanged += delegate
            {
                if (_initializing) return;
                _config.Opacity = opacitySlider.Value;
                opacityValue.Text = opacitySlider.Value + "%";
                if (_onOpacityPreview != null) _onOpacityPreview(opacitySlider.Value);
            };

            _artCheck = new DarkCheckBox
            {
                Text = "Use album art as the tray icon",
                Location = new Point(20, 506),
                Size = new Size(400, 24),
                Checked = config.UseAlbumArtTrayIcon
            };

            _yearCheck = new DarkCheckBox
            {
                Text = "Look up release year online (Deezer)",
                Location = new Point(20, 534),
                Size = new Size(400, 24),
                Checked = config.LookUpReleaseYear
            };

            var privacy = MakeLabel(
                "When enabled, the song title and artist are sent to deezer.com; the album is matched locally. " +
                "No account details are shared, and results are cached.",
                Theme.SmallFont, Theme.Faint, 40, 560, 492, 32);

            _startupCheck = new DarkCheckBox
            {
                Text = "Start with Windows (keeps the app in the tray after sign-in)",
                Location = new Point(20, 598),
                Size = new Size(500, 24),
                Checked = _readStartup()
            };
            _startupCheck.CheckedChanged += StartupChanged;

            var closeButton = MakeButton("Close", 102, false);
            closeButton.Location = new Point(438, 632);
            closeButton.Click += delegate { Close(); };

            var footer = MakeLabel("Tip: drag the small now-playing card to move it.",
                Theme.SmallFont, Theme.Faint, 20, 642, 400, 20);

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
            Controls.Add(_sourcePicker);
            Controls.Add(sourceHint);
            Controls.Add(opacityLabel);
            Controls.Add(opacityValue);
            Controls.Add(opacitySlider);
            Controls.Add(opacityHint);
            Controls.Add(_artCheck);
            Controls.Add(_yearCheck);
            Controls.Add(privacy);
            Controls.Add(_startupCheck);
            Controls.Add(closeButton);
            Controls.Add(footer);
            ResumeLayout(false);

            _initializing = false;
            _spotify.ConnectionChanged += OnSpotifyConnectionChanged;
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

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _shutdownClose = true;
                _spotify.ConnectionChanged -= OnSpotifyConnectionChanged;
            }
            try
            {
                base.Dispose(disposing);
            }
            finally
            {
                if (disposing) _codeFont.Dispose();
            }
        }

        // Applies the dialog's values to the in-memory config and attempts one save. Kept separate
        // from closing so tests can verify the result without showing a message box.
        internal bool TryPersistSettings()
        {
            _config.UseAlbumArtTrayIcon = _artCheck.Checked;
            _config.LookUpReleaseYear = _yearCheck.Checked;
            // A client ID typed while a connection is still stored cannot be applied on its own:
            // the saved refresh token belongs to the old client ID. Only a disconnected state (no
            // refresh token) may adopt the typed ID as a convenience for the next login; Disconnect
            // clears it together with the token, so closing cannot reseed a stale value.
            string typedClientId = _clientId.Text.Trim();
            if (ShouldPersistTypedClientId(_config.RefreshTokenProtected, typedClientId,
                    _config.SpotifyClientId))
            {
                _config.SpotifyClientId = typedClientId;
            }
            else
            {
                _clientId.Text = _config.SpotifyClientId ?? string.Empty;
            }
            var source = _sourcePicker.SelectedIndex;
            if (source >= 0 && source < SourceOrder.Length) _config.PreferredSource = SourceOrder[source];
            return _config.TrySave();
        }

        // A failed save keeps the dialog open (and its controls intact) unless the user explicitly
        // chooses to close without persisting. The prompt is injectable for tests; production uses
        // a warning box whose default button keeps the dialog open.
        internal bool HandleClosing(FormClosingEventArgs e)
        {
            if (_shutdownClose)
            {
                // Shutdown path: persist what can be saved without showing a prompt or invoking
                // TrayAppContext callbacks, then let the dialog close before the tray context
                // disposes the card and notify icon.
                try
                {
                    TryPersistSettings();
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "Could not save settings while closing the settings dialog for shutdown");
                }
                return true;
            }
            if (!TryPersistSettings())
            {
                DialogResult choice = _saveFailurePrompt != null
                    ? _saveFailurePrompt()
                    : MessageBox.Show(this,
                        "Settings could not be saved.\n\nClose anyway without saving? Choose No to keep this dialog open and try again.",
                        "Now Playing", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                        MessageBoxDefaultButton.Button2);
                if (choice != DialogResult.Yes)
                {
                    e.Cancel = true;
                    return false;
                }
            }
            if (_onChanged != null) _onChanged();
            return true;
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!HandleClosing(e)) return;
            base.OnFormClosing(e);
        }

        // Called by TrayAppContext before it closes this dialog during shutdown. The dialog then
        // saves best-effort, skips its prompt and onChanged callback, and ignores in-flight
        // connection/connect completions.
        internal void PrepareForShutdown()
        {
            _shutdownClose = true;
        }

        private async void ConnectClicked(object sender, EventArgs e)
        {
            await RunConnectAsync();
        }

        // The connect flow is separate from the click handler so tests can await it with an
        // injected connectAsync seam (no browser or socket) and observe the connecting state.
        internal async Task RunConnectAsync()
        {
            if (_initializing || _connecting || _shutdownClose) return;
            _connecting = true;
            _connect.Enabled = false;
            _disconnect.Enabled = false;
            _clientId.Enabled = false;
            _sourcePicker.Enabled = false;
            _status.Text = "Waiting for Spotify login in your browser\u2026";
            _status.ForeColor = Theme.Muted;
            _status.AccessibleDescription = string.Empty;

            try
            {
                bool connected = await _connectAsync(_clientId.Text.Trim());
                if (!connected) Log.Error("Spotify login did not complete");
                if (IsDisposed || _shutdownClose) return;
                if (connected) _clientId.Text = _config.SpotifyClientId ?? string.Empty;
            }
            catch (OperationCanceledException) when (_shutdownClose || IsDisposed)
            {
            }
            catch (Exception ex)
            {
                if (ex is TokenRequestException token)
                    Log.Error("Spotify login failed ({Kind}, HTTP {StatusCode})", token.Kind, (int)token.StatusCode);
                else
                    SafeFailureLog.Write(Serilog.Events.LogEventLevel.Error, "Connecting Spotify", ex);
                if (IsDisposed || _shutdownClose) return;
                // Refresh before the prompt so the dialog behind it already shows the real state
                // (old connection still active, disconnected, or reconnect/auth failure).
                RefreshConnectionUi();
                ShowConnectFailure(ex);
            }
            finally
            {
                _connecting = false;
                if (!IsDisposed && !_shutdownClose) RefreshConnectionUi();
            }
        }

        private void ShowConnectFailure(Exception ex)
        {
            if (_shutdownClose || IsDisposed) return;
            // ex.Message is produced by SpotifyClient and never contains tokens, codes or verifiers.
            string detail = ex == null ? string.Empty : ex.Message;
            if (_spotify.ReconnectRequired && !string.IsNullOrEmpty(_spotify.ReconnectReason) &&
                detail.IndexOf(_spotify.ReconnectReason, StringComparison.Ordinal) < 0)
            {
                detail = detail.Length == 0
                    ? _spotify.ReconnectReason
                    : detail + "\n\n" + _spotify.ReconnectReason;
            }
            _showConnectFailure(detail);
        }

        private void DefaultShowConnectFailure(string detail)
        {
            MessageBox.Show(this, detail, "Spotify connection",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        // Applies a disconnect to the client and makes the dialog reflect the real state. Split
        // from the click handler so tests can drive it with a temp config and no message box.
        internal bool ApplyDisconnect()
        {
            if (_initializing || _connecting || _shutdownClose) return false;
            if (!_spotify.Disconnect())
            {
                RefreshConnectionUi();
                return false;
            }
            _clientId.Text = _config.SpotifyClientId ?? string.Empty;
            RefreshConnectionUi();
            return true;
        }

        private void DisconnectClicked(object sender, EventArgs e)
        {
            if (_initializing || _connecting || _shutdownClose) return;
            var answer = MessageBox.Show(this,
                "Disconnect Spotify? The app will fall back to the local Windows media session and release years will use Deezer. Cached album art stays on this PC.",
                "Disconnect Spotify", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (answer != DialogResult.Yes) return;
            if (_shutdownClose) return;

            if (!ApplyDisconnect())
            {
                if (_shutdownClose) return;
                MessageBox.Show(this,
                    "Spotify could not be disconnected because the settings could not be saved. Check that the settings folder is writable and try again.",
                    "Disconnect Spotify", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void SourceChanged(object sender, EventArgs e)
        {
            if (_initializing || _connecting || _shutdownClose) return;
            int index = _sourcePicker.SelectedIndex;
            if (index < 0 || index >= SourceOrder.Length) return;

            _config.PreferredSource = SourceOrder[index];
            if (!_config.TrySave())
            {
                MessageBox.Show(this,
                    "Could not save settings. The selected source will apply for this session but may not persist.",
                    "Now Playing", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            RefreshConnectionUi();
            if (_onChanged != null) _onChanged();
        }

        // Copies the redirect URI and reports either outcome in the status line (no modal prompt
        // for a routine copy, and no silent failure when the clipboard is unavailable).
        internal void CopyRedirectUri()
        {
            if (_shutdownClose || IsDisposed) return;
            bool copied;
            bool logged = false;
            try
            {
                copied = _copyToClipboard(SpotifyClient.RedirectUri);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Could not copy the redirect URI to the clipboard");
                logged = true;
                copied = false;
            }
            if (copied)
            {
                _status.Text = "Redirect URI copied.";
                _status.ForeColor = Theme.Muted;
                _status.AccessibleDescription = string.Empty;
                return;
            }
            if (!logged) Log.Error("Could not copy the redirect URI to the clipboard");
            _status.Text = "Could not copy the Redirect URI.";
            _status.ForeColor = Theme.Warning;
            _status.AccessibleDescription = "Could not copy the Redirect URI to the clipboard.";
        }

        private static bool DefaultCopyToClipboard(string text)
        {
            Clipboard.SetText(text);
            return true;
        }

        // Subscribes to the client's connection/auth-state changes so a background token failure
        // or a disconnect is reflected while the dialog is open. The client may raise the event
        // from a background thread, and the dialog may already be closing or disposed.
        private void OnSpotifyConnectionChanged(object sender, EventArgs e)
        {
            if (_shutdownClose || IsDisposed || Disposing) return;
            if (InvokeRequired)
            {
                try
                {
                    BeginInvoke(new Action(ApplyConnectionEvent));
                }
                catch (InvalidOperationException) when (_shutdownClose || IsDisposed || Disposing)
                {
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "Could not dispatch Spotify connection state to Settings");
                }
                return;
            }
            ApplyConnectionEvent();
        }

        private void ApplyConnectionEvent()
        {
            if (_shutdownClose || IsDisposed || Disposing || _initializing || _connecting) return;
            if (ShouldClearClientId(_spotify.IsConnected, _spotify.ReconnectRequired))
            {
                // Disconnect clears the stored client ID/token; mirror that in the text box so a
                // later close cannot write the old ID back into the config with an empty token.
                _clientId.Text = _config.SpotifyClientId ?? string.Empty;
            }
            RefreshConnectionUi();
        }

        // Applies the pure connection description to the dialog. ConnectionChanged and the
        // connect/disconnect flows both go through here, so the label, colour, button text and
        // enabled state always reflect the client's actual state rather than the last action.
        internal void RefreshConnectionUi()
        {
            if (_shutdownClose || IsDisposed || Disposing) return;
            ConnectionUiState state = DescribeConnectionUi(_spotify.ReconnectRequired,
                _spotify.ReconnectReason, _spotify.NeedsReconnect, _spotify.IsConnected,
                _spotify.IsRateLimited, _config.PreferredSource);
            _status.Text = state.StatusText;
            _status.ForeColor = state.StatusColor;
            _status.AccessibleDescription = state.AccessibleDescription;
            _connect.Text = state.ConnectButtonText;
            if (!_initializing && !_connecting)
            {
                _connect.Enabled = true;
                _disconnect.Enabled = state.DisconnectEnabled;
                _clientId.Enabled = true;
                _sourcePicker.Enabled = true;
            }
        }

        private void StartupChanged(object sender, EventArgs e)
        {
            if (_initializing || _shutdownClose) return;
            try
            {
                _writeStartup(_startupCheck.Checked);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this,
                    "Could not update the Windows startup entry.\n\n" + ex.Message,
                    "Now Playing", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                if (_shutdownClose) return;
                _initializing = true;
                try
                {
                    _startupCheck.Checked = _readStartup();
                }
                finally
                {
                    _initializing = false;
                }
            }
        }

        // ---- Pure connection-display decisions (testable without controls or network) ----

        internal static string ConnectButtonText(bool reconnectRequired, bool needsReconnect)
        {
            return reconnectRequired || needsReconnect ? "Reconnect Spotify" : "Connect Spotify";
        }

        internal static ConnectionUiState DescribeConnectionUi(bool reconnectRequired, string reconnectReason,
            bool needsReconnect, bool connected, bool rateLimited, MetadataSource preferredSource)
        {
            if (reconnectRequired)
            {
                return new ConnectionUiState(ReconnectNoticeText(reconnectReason), Theme.Warning,
                    ConnectButtonText(true, needsReconnect), false, reconnectReason ?? string.Empty);
            }
            if (!connected)
            {
                return new ConnectionUiState("Not connected.", Theme.Muted,
                    ConnectButtonText(false, needsReconnect), false, string.Empty);
            }
            if (needsReconnect)
            {
                return new ConnectionUiState("Reconnect to grant the new permissions", Theme.Warning,
                    ConnectButtonText(false, true), true, string.Empty);
            }
            if (rateLimited)
            {
                // IsRateLimited includes both Web API and token-endpoint backoff; show it as a
                // temporary warning while the connection itself is still stored.
                return new ConnectionUiState("Connected \u00B7 Spotify is limiting requests", Theme.Warning,
                    ConnectButtonText(false, false), true, string.Empty);
            }
            return new ConnectionUiState(
                preferredSource == MetadataSource.Local
                    ? "Connected \u00B7 local source selected"
                    : "Connected \u00B7 web + phone",
                Theme.Accent, ConnectButtonText(false, false), true, string.Empty);
        }

        // A concise status-line wording for the task-010 auth-failure reasons. Unknown reasons
        // still say "Reconnect required." rather than claiming the account is disconnected; the
        // full non-secret reason stays available as the accessible description and in the
        // failed-connect prompt.
        internal static string ReconnectNoticeText(string reconnectReason)
        {
            string reason = reconnectReason ?? string.Empty;
            if (reason.IndexOf("client ID", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return "Reconnect required \u00B7 check Client ID";
            }
            if (reason.IndexOf("expired", StringComparison.OrdinalIgnoreCase) >= 0 ||
                reason.IndexOf("revoked", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return "Reconnect required \u00B7 login expired";
            }
            return "Reconnect required.";
        }

        // A disconnected state with no reconnect-required flag owns no stored client ID, so the
        // text box may be reset to the config (empty after Disconnect) without losing an edit.
        internal static bool ShouldClearClientId(bool connected, bool reconnectRequired)
        {
            return !connected && !reconnectRequired;
        }

        // A typed client ID is only safe to persist when no refresh token is stored (nothing to
        // mismatch) or it matches the stored ID. Otherwise the saved token would belong to a
        // different client, so the edit is discarded and the dialog returns to the stored ID.
        internal static bool ShouldPersistTypedClientId(string storedRefreshTokenProtected,
            string typedClientId, string storedClientId)
        {
            return string.IsNullOrEmpty(storedRefreshTokenProtected) ||
                   string.Equals(typedClientId, storedClientId, StringComparison.Ordinal);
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

    // The pure, user-visible connection state the dialog shows: status text/colour, connect button
    // label, whether Disconnect is available, and the full non-secret reason for screen readers.
    internal sealed class ConnectionUiState
    {
        public ConnectionUiState(string statusText, Color statusColor, string connectButtonText,
            bool disconnectEnabled, string accessibleDescription)
        {
            StatusText = statusText;
            StatusColor = statusColor;
            ConnectButtonText = connectButtonText;
            DisconnectEnabled = disconnectEnabled;
            AccessibleDescription = accessibleDescription;
        }

        public string StatusText { get; }
        public Color StatusColor { get; }
        public string ConnectButtonText { get; }
        public bool DisconnectEnabled { get; }
        public string AccessibleDescription { get; }
    }
}
