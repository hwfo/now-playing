using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Xunit;
using NowPlaying.Infrastructure.Spotify;
using NowPlaying.Properties;
using NowPlaying.Presentation.Controls;
using NowPlaying.Presentation.Forms;
using WinFormsApplication = System.Windows.Forms.Application;

namespace NowPlaying.Tests
{
    public sealed class SettingsFormTests
    {
        private const string FullScopes =
            "user-read-currently-playing user-read-playback-state user-modify-playback-state " +
            "user-read-private user-library-read user-library-modify playlist-read-private " +
            "playlist-read-collaborative playlist-modify-public playlist-modify-private";

        private const string LoginTokenJson =
            "{\"access_token\":\"access-1\",\"refresh_token\":\"rotated-refresh\",\"token_type\":\"Bearer\"," +
            "\"expires_in\":3600,\"scope\":\"" + FullScopes + "\"}";

        private static StubTimeProvider Clock()
        {
            return new StubTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        }

        private static string TokenErrorJson(string errorCode)
        {
            return "{\"error\":\"" + errorCode + "\",\"error_description\":\"test\"}";
        }

        private static UserSettings ConnectedConfig(string path, string clientId = "client-id",
            string refreshToken = "refresh-token", string scopes = FullScopes)
        {
            UserSettings config = TestSettingsFile.Load(path);
            config.SpotifyClientId = clientId;
            config.GrantedScopes = scopes;
            config.SetRefreshToken(refreshToken);
            return config;
        }

        private static Button ConnectButton(SettingsForm form)
        {
            return form.Controls.OfType<Button>().Single(button =>
                button.Text == "Connect Spotify" || button.Text == "Reconnect Spotify");
        }

        private static Button DisconnectButton(SettingsForm form)
        {
            return form.Controls.OfType<Button>().Single(button => button.Text == "Disconnect");
        }

        private static TextBox ClientIdBox(SettingsForm form)
        {
            return form.Controls.OfType<TextBox>().Single(box => !box.ReadOnly);
        }

        private static Label StatusLabel(SettingsForm form)
        {
            // The connection status label keeps its 96-DPI slot (286, 329); there is one of them.
            return form.Controls.OfType<Label>().Single(label => label.Left == 286 && label.Top == 329);
        }

        private static string StatusText(SettingsForm form)
        {
            return StatusLabel(form).Text;
        }

        private static Color StatusColor(SettingsForm form)
        {
            return StatusLabel(form).ForeColor;
        }

        private static DarkSegmentedControl SourcePicker(SettingsForm form)
        {
            return form.Controls.OfType<DarkSegmentedControl>().Single();
        }

        private static DarkCheckBox StartupCheck(SettingsForm form)
        {
            return form.Controls.OfType<DarkCheckBox>().Single(check =>
                check.Text.StartsWith("Start with Windows", StringComparison.Ordinal));
        }

        // ---------- Existing layout and save behavior (tasks 001/009) ----------

        [Fact]
        public void SettingsForm_KeepsItsLayoutAt96Dpi()
        {
            using (var host = new SettingsHost(96))
            {
                SettingsForm form = host.Form;
                Assert.Equal(new Size(560, 680), form.ClientSize);

                Label heading = form.Controls.OfType<Label>().Single(label => label.Text == "Settings");
                Assert.Equal(new Rectangle(20, 20, 520, 34), heading.Bounds);

                Button close = form.Controls.OfType<Button>().Single(button => button.Text == "Close");
                Assert.Equal(new Rectangle(438, 632, 102, 34), close.Bounds);
                Assert.Equal(20, form.ClientSize.Width - close.Right);
                Assert.Equal(14, form.ClientSize.Height - close.Bottom);
            }
        }

        [Theory]
        [InlineData(120)]
        [InlineData(144)]
        [InlineData(192)]
        public void SettingsForm_ChildControlsScaleWithTheForm(int simulatedDpi)
        {
            using (var baselineHost = new SettingsHost(96))
            using (var scaledHost = new SettingsHost(simulatedDpi))
            {
                SettingsForm baseline = baselineHost.Form;
                SettingsForm scaled = scaledHost.Form;

                // A top-level Form cannot exceed SystemInformation.MaxWindowTrackSize. On a
                // 1920x1200 display the 192-DPI 560x680 dialog (1120x1360) is clamped by the OS to a
                // 1181-px client height, so compare against the clamped expectation instead of
                // pretending the display can host the unclamped size. On displays tall enough for
                // the scaled dialog this is exactly the scaled size.
                var requestedClient = new Size(Scaled(560, simulatedDpi), Scaled(680, simulatedDpi));
                Size maxWindow = SystemInformation.MaxWindowTrackSize;
                int nonClientWidth = scaled.Width - scaled.ClientSize.Width;
                int nonClientHeight = scaled.Height - scaled.ClientSize.Height;
                var expectedClient = new Size(
                    Math.Min(requestedClient.Width, Math.Max(0, maxWindow.Width - nonClientWidth)),
                    Math.Min(requestedClient.Height, Math.Max(0, maxWindow.Height - nonClientHeight)));
                bool clampedByDisplay = expectedClient != requestedClient;

                Assert.Equal(expectedClient.Width, scaled.ClientSize.Width);
                Assert.Equal(expectedClient.Height, scaled.ClientSize.Height);
                Assert.Equal(baseline.Controls.Count, scaled.Controls.Count);

                for (int i = 0; i < baseline.Controls.Count; i++)
                {
                    Control expected = baseline.Controls[i];
                    Control actual = scaled.Controls[i];
                    Assert.Equal(expected.GetType(), actual.GetType());
                    Assert.Equal(Scaled(expected.Left, simulatedDpi), actual.Left);
                    Assert.Equal(Scaled(expected.Top, simulatedDpi), actual.Top);

                    if (expected is TextBox)
                    {
                        // A single-line TextBox scales its client area; its 1 px border on each
                        // side stays fixed. AutoSize takes the height from the font and host DPI.
                        Assert.Equal(Scaled(expected.Width - 2, simulatedDpi) + 2, actual.Width);
                        Assert.Equal(expected.Height, actual.Height);
                    }
                    else
                    {
                        Assert.Equal(Scaled(expected.Width, simulatedDpi), actual.Width);
                        if (expected.AutoSize)
                        {
                            // TrackBar auto-sizes its height from the host rendering, not the
                            // simulated layout scale, so both forms report the same height.
                            Assert.Equal(expected.Height, actual.Height);
                        }
                        else
                        {
                            Assert.Equal(Scaled(expected.Height, simulatedDpi), actual.Height);
                        }
                    }
                }

                Button close = scaled.Controls.OfType<Button>().Single(button => button.Text == "Close");
                Assert.Equal(new Rectangle(Scaled(438, simulatedDpi), Scaled(632, simulatedDpi),
                    Scaled(102, simulatedDpi), Scaled(34, simulatedDpi)), close.Bounds);
                // The bottom gap only exists while the display is tall enough for the dialogs
                // scaled height; when the OS clamps the form, the scaled Close button legitimately
                // extends past the clamped client area, while the control-scaling loop above still
                // proves the dialog scaled its children rather than leaving them at 96 DPI.
                if (!clampedByDisplay)
                {
                    Assert.InRange(scaled.ClientSize.Width - close.Right,
                        Scaled(20, simulatedDpi) - 1, Scaled(20, simulatedDpi) + 1);
                    Assert.InRange(scaled.ClientSize.Height - close.Bottom,
                        Scaled(14, simulatedDpi) - 1, Scaled(14, simulatedDpi) + 1);
                }
            }
        }

        private static int Scaled(int value, int simulatedDpi)
        {
            return (int)Math.Round(value * (simulatedDpi / 96f));
        }

        // Every Control constructor installs a WindowsFormsSynchronizationContext on the current
        // thread. The tray app's UI thread runs a message loop, but an xUnit worker thread does not,
        // so an await that is genuinely pending (an open browser login waiting on a
        // TaskCompletionSource) would post its continuation into a queue nothing drains. Run those
        // UI scenarios on a dedicated STA thread with a message loop, exactly like the real app,
        // and exit the loop when the scenario finishes. No sleeps or polling are involved.
        private static void RunOnUiThread(Func<Task> scenario)
        {
            Exception failure = null;
            var thread = new Thread(delegate()
            {
                try
                {
                    var context = new WindowsFormsSynchronizationContext();
                    SynchronizationContext.SetSynchronizationContext(context);
                    context.Post(async delegate
                    {
                        try
                        {
                            await scenario();
                        }
                        catch (Exception ex)
                        {
                            failure = ex;
                        }
                        finally
                        {
                            WinFormsApplication.ExitThread();
                        }
                    }, null);
                    WinFormsApplication.Run();
                }
                catch (Exception ex)
                {
                    failure = failure ?? ex;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground = true;
            thread.Start();
            if (!thread.Join(TimeSpan.FromSeconds(30)))
            {
                throw new TimeoutException(
                    "The UI scenario did not finish; a continuation may be waiting for its message loop.");
            }
            if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
        }

        [Fact]
        public void TryPersistSettings_SavesTheDialogValues()
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                UserSettings config = TestSettingsFile.Load(path);
                config.SpotifyClientId = "old-client";
                using (var host = new SettingsHost(config, 96))
                {
                    SettingsForm form = host.Form;
                    DarkCheckBox art = form.Controls.OfType<DarkCheckBox>()
                        .Single(check => check.Text.IndexOf("album art", StringComparison.OrdinalIgnoreCase) >= 0);
                    DarkCheckBox year = form.Controls.OfType<DarkCheckBox>()
                        .Single(check => check.Text.IndexOf("release year", StringComparison.OrdinalIgnoreCase) >= 0);
                    TextBox clientId = form.Controls.OfType<TextBox>().Single(box => !box.ReadOnly);
                    art.Checked = false;
                    year.Checked = false;
                    clientId.Text = "  client-id  ";

                    Assert.True(form.TryPersistSettings());
                }

                ConfigLoadResult reloaded = TestSettingsFile.LoadWithResult(path);
                Assert.Equal(ConfigLoadStatus.Loaded, reloaded.Status);
                Assert.Equal("client-id", reloaded.Config.SpotifyClientId);
                Assert.False(reloaded.Config.UseAlbumArtTrayIcon);
                Assert.False(reloaded.Config.LookUpReleaseYear);
            }
        }

        [Fact]
        public void HandleClosing_WhenSaveSucceeds_ClosesWithoutPromptAndAppliesChanges()
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                UserSettings config = TestSettingsFile.Load(path);
                using (var host = new SettingsHost(config, 96,
                    () => throw new InvalidOperationException("No warning should be shown")))
                {
                    var args = new FormClosingEventArgs(CloseReason.UserClosing, false);

                    Assert.True(host.Form.HandleClosing(args));

                    Assert.False(args.Cancel);
                    Assert.Equal(1, host.OnChangedCount);
                    Assert.Equal(ConfigLoadStatus.Loaded, TestSettingsFile.LoadWithResult(path).Status);
                }
            }
        }

        [Fact]
        public void HandleClosing_WhenSaveFails_KeepsTheDialogOpenWhenTheUserDeclinesToCloseAnyway()
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                Directory.CreateDirectory(path); // target is a directory, so saving fails
                UserSettings config = TestSettingsFile.Load(path);
                int prompts = 0;
                using (var host = new SettingsHost(config, 96,
                    delegate { prompts++; return DialogResult.No; }))
                {
                    SettingsForm form = host.Form;
                    DarkCheckBox art = form.Controls.OfType<DarkCheckBox>()
                        .Single(check => check.Text.IndexOf("album art", StringComparison.OrdinalIgnoreCase) >= 0);
                    art.Checked = false;
                    var args = new FormClosingEventArgs(CloseReason.UserClosing, false);

                    Assert.False(form.HandleClosing(args));

                    Assert.True(args.Cancel);
                    Assert.Equal(1, prompts);
                    Assert.Equal(0, host.OnChangedCount);
                    Assert.False(form.IsDisposed);
                    Assert.False(art.Checked); // the dialog's state is preserved
                    Assert.False(config.UseAlbumArtTrayIcon); // the in-memory config still has the change
                    Assert.True(Directory.Exists(path));
                }
            }
        }

        [Fact]
        public void HandleClosing_WhenSaveFailsAndUserClosesAnyway_ClosesAndAppliesInMemoryChanges()
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                Directory.CreateDirectory(path);
                UserSettings config = TestSettingsFile.Load(path);
                int prompts = 0;
                using (var host = new SettingsHost(config, 96,
                    delegate { prompts++; return DialogResult.Yes; }))
                {
                    var args = new FormClosingEventArgs(CloseReason.UserClosing, false);

                    Assert.True(host.Form.HandleClosing(args));

                    Assert.False(args.Cancel);
                    Assert.Equal(1, prompts);
                    Assert.Equal(1, host.OnChangedCount);
                    Assert.True(Directory.Exists(path));
                    Assert.False(File.Exists(path));
                }
            }
        }

        // ---------- Task 012: connection/auth state and the Settings dialog ----------

        [Fact]
        public async Task AuthFailureAndReconnect_WhileOpen_UpdateStatusButtonAndClientId()
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                UserSettings config = ConnectedConfig(path);
                var handler = new StubHttpMessageHandler()
                    .EnqueueJson(TokenErrorJson("invalid_grant"), HttpStatusCode.BadRequest)
                    .EnqueueJson(LoginTokenJson);
                using (var client = new SpotifyClient(config, null, handler, Clock()))
                using (var host = new SettingsHost(config, 96, spotify: client))
                {
                    SettingsForm form = host.Form;
                    Assert.Equal("Connected \u00B7 web + phone", StatusText(form));
                    Assert.Equal(Theme.Accent, StatusColor(form));
                    Assert.Equal("Connect Spotify", ConnectButton(form).Text);
                    Assert.True(DisconnectButton(form).Enabled);
                    Assert.Equal("client-id", ClientIdBox(form).Text);

                    // A background token refresh is rejected: the client clears the unusable token
                    // and raises ConnectionChanged, which the open dialog must reflect.
                    Assert.Null(await client.GetNowPlayingAsync());
                    Assert.True(client.ReconnectRequired);

                    Assert.Equal("Reconnect required \u00B7 login expired", StatusText(form));
                    Assert.Equal(Theme.Warning, StatusColor(form));
                    Assert.Equal("Reconnect Spotify", ConnectButton(form).Text);
                    Assert.False(DisconnectButton(form).Enabled);
                    Assert.Equal("client-id", ClientIdBox(form).Text);
                    Assert.Equal(client.ReconnectReason, StatusLabel(form).AccessibleDescription);
                    Assert.DoesNotContain("Not connected", StatusText(form));

                    // Reconnecting clears the auth-failure state and restores the connected UI.
                    await client.CompleteLoginAsync("client-id", "code-123", "verifier-456");
                    Assert.False(client.ReconnectRequired);
                    Assert.True(client.IsConnected);

                    Assert.Equal("Connected \u00B7 web + phone", StatusText(form));
                    Assert.Equal(Theme.Accent, StatusColor(form));
                    Assert.Equal("Connect Spotify", ConnectButton(form).Text);
                    Assert.True(DisconnectButton(form).Enabled);
                    Assert.Equal("client-id", ClientIdBox(form).Text);
                    Assert.Equal(string.Empty, StatusLabel(form).AccessibleDescription);
                    Assert.Equal(2, handler.Requests.Count); // failed refresh, token exchange
                }
            }
        }

        [Fact]
        public async Task SettingsOpenedInReconnectState_ShowsReconnectWordingAndKeepsClientId()
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                UserSettings config = ConnectedConfig(path);
                var handler = new StubHttpMessageHandler()
                    .EnqueueJson(TokenErrorJson("invalid_client"), HttpStatusCode.Unauthorized);
                using (var client = new SpotifyClient(config, null, handler, Clock()))
                {
                    Assert.Null(await client.GetNowPlayingAsync());
                    Assert.True(client.ReconnectRequired);

                    using (var host = new SettingsHost(config, 96, spotify: client))
                    {
                        SettingsForm form = host.Form;

                        Assert.Equal("Reconnect required \u00B7 check Client ID", StatusText(form));
                        Assert.Equal(Theme.Warning, StatusColor(form));
                        Assert.Equal("Reconnect Spotify", ConnectButton(form).Text);
                        Assert.False(DisconnectButton(form).Enabled);
                        Assert.Equal("client-id", ClientIdBox(form).Text);
                        Assert.Equal(client.ReconnectReason, StatusLabel(form).AccessibleDescription);
                    }
                }
            }
        }

        [Fact]
        public async Task Connect_WhileOpen_AppliesTheConnectionAndUpdatesTheDialog()
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                UserSettings config = TestSettingsFile.Load(path);
                var handler = new StubHttpMessageHandler().EnqueueJson(LoginTokenJson);
                using (var client = new SpotifyClient(config, null, handler, Clock()))
                using (var host = new SettingsHost(config, 96, spotify: client,
                    connectAsync: async delegate(string clientId)
                    {
                        await client.CompleteLoginAsync(clientId, "code-123", "verifier-456");
                        return true;
                    }))
                {
                    SettingsForm form = host.Form;
                    Assert.Equal("Not connected.", StatusText(form));
                    Assert.Equal(Theme.Muted, StatusColor(form));
                    Assert.Equal("Connect Spotify", ConnectButton(form).Text);
                    Assert.False(DisconnectButton(form).Enabled);
                    ClientIdBox(form).Text = "  new-client  ";

                    await form.RunConnectAsync();

                    Assert.True(client.IsConnected);
                    Assert.False(client.NeedsReconnect);
                    Assert.Equal("new-client", config.SpotifyClientId);
                    Assert.Equal("rotated-refresh", config.GetRefreshToken());
                    Assert.Equal(FullScopes, config.GrantedScopes);
                    Assert.Equal("new-client", ClientIdBox(form).Text);
                    Assert.Equal("Connected \u00B7 web + phone", StatusText(form));
                    Assert.Equal(Theme.Accent, StatusColor(form));
                    Assert.Equal("Connect Spotify", ConnectButton(form).Text);
                    Assert.True(DisconnectButton(form).Enabled);
                    Assert.True(ConnectButton(form).Enabled);
                    Assert.True(ClientIdBox(form).Enabled);
                    Assert.True(SourcePicker(form).Enabled);
                    Assert.Equal(0, host.OnChangedCount); // propagation uses ConnectionChanged, not the close callback
                    Assert.Single(handler.Requests);
                    Assert.Contains("accounts.spotify.com/api/token", handler.Requests[0].Url);
                }
            }
        }

        [Fact]
        public void Connect_WhilePending_OptionsStayInteractiveAndOnlyConnectionInputsAreDisabled()
        {
            RunOnUiThread(async delegate
            {
                using (var temp = new TempDirectory())
                {
                    string path = temp.File("config.json");
                    UserSettings config = TestSettingsFile.Load(path);
                    config.Opacity = 90;
                    var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    using (var client = new SpotifyClient(config, null, new StubHttpMessageHandler(), Clock()))
                    using (var host = new SettingsHost(config, 96, spotify: client,
                        connectAsync: delegate(string clientId) { return pending.Task; }))
                    {
                        SettingsForm form = host.Form;
                        ClientIdBox(form).Text = "client-id";
                        Task connect = form.RunConnectAsync();

                        Assert.False(ConnectButton(form).Enabled);
                        Assert.False(DisconnectButton(form).Enabled);
                        Assert.False(ClientIdBox(form).Enabled);
                        Assert.False(SourcePicker(form).Enabled);
                        Assert.Equal("Waiting for Spotify login in your browser\u2026", StatusText(form));
                        Assert.Equal(Theme.Muted, StatusColor(form));
                        Assert.Equal(0, host.PreviewCount);

                        // The task-012 bug: these used to be silently ignored by a shared _loading flag.
                        TrackBar slider = form.Controls.OfType<TrackBar>().Single();
                        slider.Value = 55;
                        Assert.Equal(55, config.Opacity);
                        Assert.Equal(1, host.PreviewCount);
                        Assert.Equal(55, host.LastPreviewValue);

                        DarkCheckBox startup = StartupCheck(form);
                        startup.Checked = true;
                        Assert.True(host.StartupEnabled);
                        Assert.Equal(1, host.StartupWrites);

                        // The source picker is visibly disabled and its handler also ignores events.
                        SourcePicker(form).SelectedIndex = 1;
                        Assert.Equal(MetadataSource.Auto, config.PreferredSource);

                        pending.SetResult(false);
                        await connect;

                        Assert.True(ConnectButton(form).Enabled);
                        Assert.True(ClientIdBox(form).Enabled);
                        Assert.True(SourcePicker(form).Enabled);
                        Assert.Equal("Not connected.", StatusText(form));
                        Assert.Equal(Theme.Muted, StatusColor(form));
                    }
                }
            });
        }

        [Fact]
        public async Task FailedReconnect_WithOldConnectionActive_ShowsTheRealConnectedState()
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                UserSettings config = ConnectedConfig(path);
                var handler = new StubHttpMessageHandler();
                using (var client = new SpotifyClient(config, null, handler, Clock()))
                using (var host = new SettingsHost(config, 96, spotify: client,
                    connectAsync: delegate(string clientId)
                    {
                        throw new InvalidOperationException("Login was cancelled.");
                    }))
                {
                    SettingsForm form = host.Form;
                    Assert.Equal("Connected \u00B7 web + phone", StatusText(form));

                    await form.RunConnectAsync();

                    // The old connection is still active. The dialog must not claim "Not connected."
                    Assert.True(client.IsConnected);
                    Assert.Equal("client-id", config.SpotifyClientId);
                    Assert.Equal("refresh-token", config.GetRefreshToken());
                    Assert.Equal("Connected \u00B7 web + phone", StatusText(form));
                    Assert.Equal(Theme.Accent, StatusColor(form));
                    Assert.Equal("Connect Spotify", ConnectButton(form).Text);
                    Assert.True(DisconnectButton(form).Enabled);
                    Assert.Equal("client-id", ClientIdBox(form).Text);
                    Assert.Equal("Login was cancelled.", Assert.Single(host.FailurePrompts));
                    Assert.Empty(handler.Requests);
                }
            }
        }

        [Fact]
        public async Task FailedReconnect_WithMissingScopes_KeepsThePermissionReconnectState()
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                UserSettings config = ConnectedConfig(path, scopes: "user-read-currently-playing");
                using (var client = new SpotifyClient(config, null, new StubHttpMessageHandler(), Clock()))
                using (var host = new SettingsHost(config, 96, spotify: client,
                    connectAsync: delegate(string clientId)
                    {
                        throw new InvalidOperationException("Could not open your web browser for Spotify login.");
                    }))
                {
                    SettingsForm form = host.Form;
                    Assert.Equal("Reconnect to grant the new permissions", StatusText(form));
                    Assert.Equal("Reconnect Spotify", ConnectButton(form).Text);

                    await form.RunConnectAsync();

                    Assert.True(client.IsConnected);
                    Assert.True(client.NeedsReconnect);
                    Assert.Equal("Reconnect to grant the new permissions", StatusText(form));
                    Assert.Equal(Theme.Warning, StatusColor(form));
                    Assert.Equal("Reconnect Spotify", ConnectButton(form).Text);
                    Assert.True(DisconnectButton(form).Enabled);
                    Assert.Equal("client-id", ClientIdBox(form).Text);
                    Assert.Equal("Could not open your web browser for Spotify login.",
                        Assert.Single(host.FailurePrompts));
                }
            }
        }

        [Fact]
        public async Task FailedReconnect_WhileReconnectRequired_KeepsAuthFailureStateAndReasonInPrompt()
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                UserSettings config = ConnectedConfig(path);
                var handler = new StubHttpMessageHandler()
                    .EnqueueJson(TokenErrorJson("invalid_grant"), HttpStatusCode.BadRequest);
                using (var client = new SpotifyClient(config, null, handler, Clock()))
                {
                    Assert.Null(await client.GetNowPlayingAsync());
                    Assert.True(client.ReconnectRequired);
                    string reason = client.ReconnectReason;

                    using (var host = new SettingsHost(config, 96, spotify: client,
                        connectAsync: delegate(string clientId)
                        {
                            throw new InvalidOperationException("The login window was closed.");
                        }))
                    {
                        SettingsForm form = host.Form;
                        Assert.Equal("Reconnect required \u00B7 login expired", StatusText(form));

                        await form.RunConnectAsync();

                        Assert.True(client.ReconnectRequired);
                        Assert.False(client.IsConnected);
                        Assert.Equal("Reconnect required \u00B7 login expired", StatusText(form));
                        Assert.Equal(Theme.Warning, StatusColor(form));
                        Assert.Equal("Reconnect Spotify", ConnectButton(form).Text);
                        Assert.False(DisconnectButton(form).Enabled);
                        Assert.Equal("client-id", ClientIdBox(form).Text);
                        string detail = Assert.Single(host.FailurePrompts);
                        Assert.Contains("The login window was closed.", detail);
                        Assert.Contains(reason, detail);
                    }
                }
            }
        }

        [Fact]
        public async Task FailedConnect_WhileDisconnected_KeepsTypedClientIdAndShowsNotConnected()
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                UserSettings config = TestSettingsFile.Load(path);
                using (var client = new SpotifyClient(config, null, new StubHttpMessageHandler(), Clock()))
                using (var host = new SettingsHost(config, 96, spotify: client,
                    connectAsync: delegate(string clientId)
                    {
                        throw new InvalidOperationException("Paste the Client ID from your Spotify app.");
                    }))
                {
                    SettingsForm form = host.Form;
                    ClientIdBox(form).Text = "typed-client";

                    await form.RunConnectAsync();

                    Assert.False(client.IsConnected);
                    Assert.Equal("Not connected.", StatusText(form));
                    Assert.Equal(Theme.Muted, StatusColor(form));
                    Assert.Equal("Connect Spotify", ConnectButton(form).Text);
                    Assert.False(DisconnectButton(form).Enabled);
                    Assert.Equal("typed-client", ClientIdBox(form).Text); // the edit is preserved
                    Assert.Equal("Paste the Client ID from your Spotify app.",
                        Assert.Single(host.FailurePrompts));

                    // With no stored token there is nothing for the typed ID to mismatch, so closing
                    // keeps it as a convenience for the next attempt.
                    Assert.True(form.TryPersistSettings());
                    Assert.Equal("typed-client", config.SpotifyClientId);
                    Assert.Null(config.GetRefreshToken());
                }
            }
        }

        [Fact]
        public void ApplyDisconnect_ClearsClientIdStatusAndCloseDoesNotReseedIt()
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                UserSettings config = ConnectedConfig(path);
                using (var client = new SpotifyClient(config, null, new StubHttpMessageHandler(), Clock()))
                using (var host = new SettingsHost(config, 96, spotify: client))
                {
                    SettingsForm form = host.Form;
                    Assert.True(DisconnectButton(form).Enabled);
                    Assert.Equal("client-id", ClientIdBox(form).Text);

                    Assert.True(form.ApplyDisconnect());

                    Assert.False(client.IsConnected);
                    Assert.False(client.ReconnectRequired);
                    Assert.Equal(string.Empty, config.SpotifyClientId);
                    Assert.Null(config.GetRefreshToken());
                    Assert.True(string.IsNullOrEmpty(config.GrantedScopes));
                    Assert.Equal(string.Empty, ClientIdBox(form).Text);
                    Assert.Equal("Connect Spotify", ConnectButton(form).Text);
                    Assert.Equal("Not connected.", StatusText(form));
                    Assert.Equal(Theme.Muted, StatusColor(form));
                    Assert.False(DisconnectButton(form).Enabled);

                    // Closing the dialog must not write the cleared client ID or token back.
                    var args = new FormClosingEventArgs(CloseReason.UserClosing, false);
                    Assert.True(form.HandleClosing(args));
                    Assert.Equal(1, host.OnChangedCount);
                }

                ConfigLoadResult reloaded = TestSettingsFile.LoadWithResult(path);
                Assert.Equal(ConfigLoadStatus.Loaded, reloaded.Status);
                Assert.Equal(string.Empty, reloaded.Config.SpotifyClientId);
                Assert.Null(reloaded.Config.GetRefreshToken());
                Assert.True(string.IsNullOrEmpty(reloaded.Config.GrantedScopes));
                Assert.False(reloaded.Config.HasSpotifyConnection);
            }
        }

        [Fact]
        public void ApplyDisconnect_WhenSaveFails_KeepsTheConnectionAndConnectedState()
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                Directory.CreateDirectory(path); // target is a directory, so saving fails
                UserSettings config = ConnectedConfig(path);
                using (var client = new SpotifyClient(config, null, new StubHttpMessageHandler(), Clock()))
                using (var host = new SettingsHost(config, 96, spotify: client))
                {
                    SettingsForm form = host.Form;
                    Assert.True(client.IsConnected);

                    Assert.False(form.ApplyDisconnect());

                    Assert.True(client.IsConnected);
                    Assert.Equal("client-id", config.SpotifyClientId);
                    Assert.Equal("refresh-token", config.GetRefreshToken());
                    Assert.Equal("client-id", ClientIdBox(form).Text);
                    Assert.Equal("Connected \u00B7 web + phone", StatusText(form));
                    Assert.Equal(Theme.Accent, StatusColor(form));
                    Assert.Equal("Connect Spotify", ConnectButton(form).Text);
                    Assert.True(DisconnectButton(form).Enabled);
                }
            }
        }

        [Fact]
        public void TryPersistSettings_WhileConnected_DoesNotReplaceClientIdWithAnUnlinkedEdit()
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                UserSettings config = ConnectedConfig(path);
                using (var client = new SpotifyClient(config, null, new StubHttpMessageHandler(), Clock()))
                using (var host = new SettingsHost(config, 96, spotify: client))
                {
                    SettingsForm form = host.Form;
                    ClientIdBox(form).Text = "different-client";

                    Assert.True(form.TryPersistSettings());

                    // The stored refresh token belongs to the stored client ID; persisting the edit
                    // would pair the old token with a different app.
                    Assert.Equal("client-id", config.SpotifyClientId);
                    Assert.Equal("refresh-token", config.GetRefreshToken());
                    Assert.Equal("client-id", ClientIdBox(form).Text);
                }

                ConfigLoadResult reloaded = TestSettingsFile.LoadWithResult(path);
                Assert.Equal("client-id", reloaded.Config.SpotifyClientId);
                Assert.Equal("refresh-token", reloaded.Config.GetRefreshToken());
            }
        }

        [Fact]
        public void LoginCompletingAfterSettingsClosed_StillConnectsAndRaisesConnectionChanged()
        {
            RunOnUiThread(async delegate
            {
                using (var temp = new TempDirectory())
                {
                    string path = temp.File("config.json");
                    UserSettings config = TestSettingsFile.Load(path);
                    var handler = new StubHttpMessageHandler().EnqueueJson(LoginTokenJson);
                    var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    using (var client = new SpotifyClient(config, null, handler, Clock()))
                    using (var host = new SettingsHost(config, 96, spotify: client,
                        connectAsync: async delegate(string clientId)
                        {
                            if (!await pending.Task) return false;
                            await client.CompleteLoginAsync(clientId, "code-123", "verifier-456");
                            return true;
                        }))
                    {
                        int events = 0;
                        client.ConnectionChanged += delegate { events++; };
                        SettingsForm form = host.Form;
                        ClientIdBox(form).Text = "late-client";
                        Task connect = form.RunConnectAsync();
                        Assert.False(ConnectButton(form).Enabled);

                        // The user closes Settings while the browser login is still pending.
                        form.Dispose();
                        pending.SetResult(true);
                        await connect;

                        // The client finishes the login and raises the connection change that the tray
                        // context subscribes to even though the dialog is gone.
                        Assert.True(client.IsConnected);
                        Assert.Equal("late-client", config.SpotifyClientId);
                        Assert.Equal("rotated-refresh", config.GetRefreshToken());
                        Assert.Equal(1, events);
                        Assert.Single(handler.Requests);
                    }
                }
            });
        }

        [Fact]
        public async Task AuthFailure_AfterSettingsDisposed_DoesNotTouchTheDisposedDialog()
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                UserSettings config = ConnectedConfig(path);
                var handler = new StubHttpMessageHandler()
                    .EnqueueJson(TokenErrorJson("invalid_grant"), HttpStatusCode.BadRequest);
                using (var client = new SpotifyClient(config, null, handler, Clock()))
                using (var host = new SettingsHost(config, 96, spotify: client))
                {
                    int events = 0;
                    client.ConnectionChanged += delegate { events++; };
                    SettingsForm form = host.Form;
                    form.Dispose();

                    Assert.Null(await client.GetNowPlayingAsync());

                    Assert.True(client.ReconnectRequired);
                    Assert.Equal(1, events);
                }
            }
        }

        [Fact]
        public void CopyRedirectUri_WhenClipboardWorks_ReportsSuccessInTheStatusLine()
        {
            string copied = null;
            using (var host = new SettingsHost(new UserSettings(), 96,
                clipboardWriter: delegate(string text)
                {
                    copied = text;
                    return true;
                }))
            {
                SettingsForm form = host.Form;
                form.CopyRedirectUri();

                Assert.Equal(SpotifyClient.RedirectUri, copied);
                Assert.Equal("Redirect URI copied.", StatusText(form));
                Assert.Equal(Theme.Muted, StatusColor(form));
            }
        }

        [Fact]
        public void CopyRedirectUri_WhenClipboardIsUnavailable_ShowsNonBlockingFailure()
        {
            using (var host = new SettingsHost(new UserSettings(), 96,
                clipboardWriter: delegate { return false; }))
            {
                SettingsForm form = host.Form;
                form.CopyRedirectUri();

                Assert.Equal("Could not copy the Redirect URI.", StatusText(form));
                Assert.Equal(Theme.Warning, StatusColor(form));
                Assert.Contains("clipboard", StatusLabel(form).AccessibleDescription,
                    StringComparison.OrdinalIgnoreCase);

                // The copy message is temporary; the real connection status can replace it.
                form.RefreshConnectionUi();
                Assert.Equal("Not connected.", StatusText(form));
            }
        }

        [Fact]
        public void CopyRedirectUri_WhenClipboardThrows_ReportsFailureInsteadOfCrashing()
        {
            using (var host = new SettingsHost(new UserSettings(), 96,
                clipboardWriter: delegate
                {
                    throw new InvalidOperationException("Clipboard is busy.");
                }))
            {
                SettingsForm form = host.Form;

                form.CopyRedirectUri();

                Assert.Equal("Could not copy the Redirect URI.", StatusText(form));
                Assert.Equal(Theme.Warning, StatusColor(form));
            }
        }

        // ---------- Task 011: shutdown while the dialog is open ----------

        [Fact]
        public void PrepareForShutdown_SavesBestEffortWithoutPromptOrOnChanged()
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                UserSettings config = TestSettingsFile.Load(path);
                int prompts = 0;
                using (var host = new SettingsHost(config, 96,
                    delegate { prompts++; return DialogResult.No; }))
                {
                    SettingsForm form = host.Form;
                    DarkCheckBox art = form.Controls.OfType<DarkCheckBox>()
                        .Single(check => check.Text.IndexOf("album art", StringComparison.OrdinalIgnoreCase) >= 0);
                    art.Checked = false;
                    form.PrepareForShutdown();
                    var args = new FormClosingEventArgs(CloseReason.UserClosing, false);

                    Assert.True(form.HandleClosing(args));

                    Assert.False(args.Cancel);
                    Assert.Equal(0, prompts);
                    Assert.Equal(0, host.OnChangedCount);
                    Assert.False(form.IsDisposed);
                }

                ConfigLoadResult reloaded = TestSettingsFile.LoadWithResult(path);
                Assert.Equal(ConfigLoadStatus.Loaded, reloaded.Status);
                Assert.False(reloaded.Config.UseAlbumArtTrayIcon);
            }
        }

        [Fact]
        public void PrepareForShutdown_WithFailingSave_ClosesWithoutPromptOrOnChanged()
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                Directory.CreateDirectory(path); // target is a directory, so saving fails
                UserSettings config = TestSettingsFile.Load(path);
                int prompts = 0;
                using (var host = new SettingsHost(config, 96,
                    delegate { prompts++; return DialogResult.No; }))
                {
                    SettingsForm form = host.Form;
                    form.PrepareForShutdown();
                    var args = new FormClosingEventArgs(CloseReason.UserClosing, false);

                    Assert.True(form.HandleClosing(args));

                    Assert.False(args.Cancel);
                    Assert.Equal(0, prompts);
                    Assert.Equal(0, host.OnChangedCount);
                    Assert.True(Directory.Exists(path));
                }
            }
        }

        [Fact]
        public void PrepareForShutdown_WhileConnectPending_PendingCompletionDoesNotTouchTheDialog()
        {
            RunOnUiThread(async delegate
            {
                using (var temp = new TempDirectory())
                {
                    string path = temp.File("config.json");
                    UserSettings config = TestSettingsFile.Load(path);
                    var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    using (var client = new SpotifyClient(config, null, new StubHttpMessageHandler(), Clock()))
                    using (var host = new SettingsHost(config, 96, spotify: client,
                        connectAsync: delegate(string clientId) { return pending.Task; }))
                    {
                        SettingsForm form = host.Form;
                        ClientIdBox(form).Text = "client-id";
                        Task connect = form.RunConnectAsync();
                        Assert.False(ConnectButton(form).Enabled);
                        string waitingStatus = StatusText(form);

                        form.PrepareForShutdown();
                        pending.SetException(new InvalidOperationException("login failed during shutdown"));
                        await connect;

                        Assert.Empty(host.FailurePrompts);
                        Assert.Equal(0, host.OnChangedCount);
                        Assert.Equal(waitingStatus, StatusText(form));
                        Assert.False(ConnectButton(form).Enabled);
                    }
                }
            });
        }

        [Fact]
        public void PrepareForShutdown_IgnoresLaterConnectionChanges()
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                UserSettings config = ConnectedConfig(path);
                using (var client = new SpotifyClient(config, null, new StubHttpMessageHandler(), Clock()))
                using (var host = new SettingsHost(config, 96, spotify: client))
                {
                    SettingsForm form = host.Form;
                    string before = StatusText(form);
                    Assert.Equal("Connected \u00B7 web + phone", before);

                    form.PrepareForShutdown();
                    Assert.True(client.Disconnect());

                    // The open dialog is being closed by shutdown; it must not react to a late
                    // connection change (or touch controls that are about to be disposed).
                    Assert.Equal(before, StatusText(form));
                    Assert.Equal("Connected \u00B7 web + phone", StatusText(form));
                }
            }
        }

        // Constructing SettingsForm reads the startup state through the injected seam (the real
        // StartupManager is an in-memory stub here), builds a SpotifyClient, and never shows the
        // form. Tests that need the real client pass it in and own its lifetime.
        private sealed class SettingsHost : IDisposable
        {
            private readonly bool _ownsSpotify;
            private readonly List<string> _failurePrompts = new List<string>();
            private bool _startupEnabled;

            public SettingsHost(int simulatedDpi)
                : this(new UserSettings
                {
                    UseAlbumArtTrayIcon = false,
                    LookUpReleaseYear = false,
                    Opacity = 90
                }, simulatedDpi)
            {
            }

            public SettingsHost(UserSettings config, int simulatedDpi,
                Func<DialogResult> saveFailurePrompt = null, SpotifyClient spotify = null,
                Func<string, Task<bool>> connectAsync = null, Func<string, bool> clipboardWriter = null,
                bool startupEnabled = false, Action<int> onOpacityPreview = null,
                Action<string> connectFailurePrompt = null)
            {
                Config = config;
                Spotify = spotify ?? new SpotifyClient(Config);
                _ownsSpotify = spotify == null;
                _startupEnabled = startupEnabled;
                try
                {
                    Form = new SettingsForm(Config, Spotify,
                        delegate { OnChangedCount++; },
                        onOpacityPreview ?? delegate(int value)
                        {
                            PreviewCount++;
                            LastPreviewValue = value;
                        },
                        simulatedDpi, saveFailurePrompt, connectAsync, clipboardWriter,
                        delegate { return _startupEnabled; },
                        delegate(bool enabled)
                        {
                            _startupEnabled = enabled;
                            StartupWrites++;
                        },
                        delegate(string detail)
                        {
                            _failurePrompts.Add(detail);
                            if (connectFailurePrompt != null) connectFailurePrompt(detail);
                        });
                }
                catch
                {
                    if (_ownsSpotify) Spotify.Dispose();
                    throw;
                }
            }

            public UserSettings Config { get; }
            public SpotifyClient Spotify { get; }
            public SettingsForm Form { get; }
            public int OnChangedCount { get; private set; }
            public int PreviewCount { get; private set; }
            public int LastPreviewValue { get; private set; }
            public int StartupWrites { get; private set; }
            public bool StartupEnabled { get { return _startupEnabled; } }
            public IReadOnlyList<string> FailurePrompts { get { return _failurePrompts; } }

            public void Dispose()
            {
                if (!Form.IsDisposed) Form.Dispose();
                if (_ownsSpotify) Spotify.Dispose();
            }
        }
    }
}
