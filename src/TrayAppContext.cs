using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;
using Serilog;
using CancellationTokenSource = System.Threading.CancellationTokenSource;

namespace NowPlaying
{
    internal enum TrayClickAction
    {
        None,
        HideCard,
        ShowCard,
        ActivateCard
    }

    internal sealed class TrayAppContext : ApplicationContext
    {
        private readonly AppConfig _config;
        private readonly bool _configLoadFailed;
        private readonly string _configLoadBackupPath;
        private readonly MediaCache _cache;
        private readonly PlaylistCache _playlists;
        private readonly PlaylistMembershipCache _membership;
        private readonly MediaSessionReader _reader;
        private readonly SpotifyClient _spotify;
        private readonly ReleaseYearLookup _yearLookup;
        private CancellationTokenSource _yearLookupCts;
        private string _prefetchedForTrackKey;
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
        private volatile bool _disposed;
        private bool _settingsOpen;
        private bool _aboutOpen;
        private SettingsForm _settingsDialog;
        private AboutForm _aboutDialog;
        private readonly ShutdownGate _shutdownGate = new ShutdownGate();
        private DateTime _apiRetryUtc = DateTime.MinValue;
        private DateTime _lastEventPollUtc = DateTime.MinValue;
        private bool _transportBusy;
        private bool _wasUsingApi;
        private bool _applyingConnectionChange;
        private bool _connectionSyncPending;
        private bool _connectionSyncClearCachesPending;
        private int _connectionSyncQueued;
        // Bumped whenever the account-scoped playlist/membership caches are cleared for a
        // connection/account change. In-flight list reads, membership scans and playlist actions
        // capture it and discard their result when it no longer matches.
        private long _accountCacheEpoch;
        private bool _apiGapHeld;
        private bool _likeBusy;
        private bool _playlistsLoading;
        private bool _membershipLoading;
        private bool _membershipRefreshPending;
        private readonly HashSet<string> _playlistActions = new HashSet<string>(StringComparer.Ordinal);
        private string _resolvingTrackKey;
        private string _scanAfterResolveKey;
        private string _resolveFailedKey;
        private DateTime _resolveRetryUtc = DateTime.MinValue;
        private int _resolveFailures;

        // A large playlist collection is indexed in batches. Opening the menu again continues
        // where the previous batch stopped, because each finished playlist is saved by snapshot.
        private const int MembershipPlaylistsPerRefresh = 40;
        // Inter-request quiet period for playlist membership reads (also kept after failed or
        // truncated reads so a failing playlist cannot cause a 40-request burst).
        internal static readonly TimeSpan MembershipReadDelay = TimeSpan.FromMilliseconds(1500);
        private readonly LikeStateTracker _likeState = new LikeStateTracker();
        private string _resolvedTrackId;
        private string _resolvedTrackKey;
        private string _resolvedTrackSource;
        // Repeated poll and tray-icon failures are throttled so a persistent problem does not
        // write a log line every poll. A successful poll or icon creation resets the state so a
        // later failure is logged promptly again.
        private readonly LogThrottle _pollFailureWarnings = new LogThrottle();
        private readonly LogThrottle _dispatchWarnings = new LogThrottle();
        private readonly LogThrottle _trayIconWarnings = new LogThrottle();

        private enum TransportCommand
        {
            Previous,
            PlayPause,
            Next
        }

        // The ordered cleanup phases. Kept as pure data so the shutdown ordering can be tested
        // without a tray icon, registry or message loop. The final step persists MediaCache
        // recency that was deliberately not written on every poll.
        internal static readonly string[] ShutdownStepOrder =
        {
            "suppress-settings-dialog",
            "close-settings-dialog",
            "close-about-dialog",
            "stop-timer",
            "cancel-year-lookup",
            "unsubscribe-events",
            "hide-notify-icon",
            "dispose-notify-icon",
            "save-position",
            "dispose-form",
            "dispose-tray-menu",
            "dispose-spotify-client",
            "dispose-year-lookup",
            "dispose-timer",
            "dispose-tray-icons",
            "flush-caches"
        };

        // Idempotence gate for the shared ExitApp/Dispose cleanup.
        internal sealed class ShutdownGate
        {
            private int _entered;

            public bool TryEnter()
            {
                return System.Threading.Interlocked.Exchange(ref _entered, 1) == 0;
            }

            public bool HasEntered
            {
                get { return System.Threading.Volatile.Read(ref _entered) != 0; }
            }
        }

        // Callbacks that touch the card, tray icon or dialog state are suppressed once shutdown
        // starts or the card has already been disposed.
        internal static bool SuppressesCallback(bool disposed, bool formDisposed)
        {
            return disposed || formDisposed;
        }

        // Both modal dialogs suppress card activation/showing while they are open, so a tray
        // double-click cannot steal focus from Settings or About.
        internal static bool ShouldSuppressCard(bool settingsOpen, bool aboutOpen)
        {
            return settingsOpen || aboutOpen;
        }

        // Runs the named cleanup steps in order, isolating each step's failure so one broken
        // resource cannot skip the rest. This is the mechanism RunCleanup uses, kept pure so the
        // failure isolation and ordering are testable.
        internal static void RunCleanupSteps(IReadOnlyList<string> order,
            IDictionary<string, Action> steps, Action<string, Exception> onError)
        {
            if (order == null) return;
            foreach (string name in order)
            {
                Action action;
                if (steps == null || !steps.TryGetValue(name, out action) || action == null) continue;
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    if (onError == null) continue;
                    try
                    {
                        onError(name, ex);
                    }
                    catch
                    {
                        // A failing error reporter must not skip the remaining cleanup steps.
                    }
                }
            }
        }

        public TrayAppContext(bool showOnStart, bool openSettings)
        {
            Log.Information("Starting tray app (show={ShowOnStart}, settings={OpenSettings})", showOnStart, openSettings);
            ConfigLoadResult loadedConfig = AppConfig.LoadWithResult();
            _config = loadedConfig.Config;
            _configLoadFailed = loadedConfig.Failed;
            _configLoadBackupPath = loadedConfig.BackupPath;
            if (_configLoadFailed)
            {
                Log.Warning("Settings could not be loaded; running with in-memory defaults and suppressing first-run onboarding");
            }
            _cache = new MediaCache();
            _reader = new MediaSessionReader();
            _spotify = new SpotifyClient(_config, _cache);
            _wasUsingApi = UsingApi;
            Log.Information("Metadata source: {Source}",
                _wasUsingApi ? "Spotify Web API" : "Windows media session");
            _yearLookup = new ReleaseYearLookup { Enabled = _config.LookUpReleaseYear };
            _playlists = new PlaylistCache();
            _membership = new PlaylistMembershipCache();
            if (_playlists.LoadFailed)
            {
                // The startup prune was removed in 003; a corrupt/missing cached list must never
                // clear the membership index. A successful list refresh will prune normally.
                Log.Warning("The cached playlist list could not be read; keeping the cached membership index until a playlist refresh succeeds");
            }
            _form = new NowPlayingForm(_config);
            var formHandle = _form.Handle; // create the window handle so second-instance signals work while hidden
            _form.PreviousRequested += OnPreviousRequested;
            _form.PlayPauseRequested += OnPlayPauseRequested;
            _form.NextRequested += OnNextRequested;
            _form.LikeRequested += OnLikeRequested;
            _form.PlaylistsRequested += OnPlaylistsRequested;
            _form.PlaylistsRefreshRequested += OnPlaylistsRefreshRequested;
            _form.PlaylistChosen += OnPlaylistChosen;
            UpdateLibraryState();
            _reader.Changed += OnReaderChanged;
            _form.VisibilityChanged += OnFormVisibilityChanged;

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
            showItem.Font = Theme.BodyBoldFont;
            showItem.Click += delegate { ShowCardFromTray(); };

            _connectItem = new ToolStripMenuItem("Connect Spotify\u2026");
            _connectItem.Click += delegate { OpenSettings(); };

            _pinItem = new ToolStripMenuItem("Pin window");
            _pinItem.CheckOnClick = true;
            _pinItem.Checked = _config.PinWindow;
            _pinItem.Click += delegate
            {
                if (IsUiSuppressed) return;
                _form.Pinned = _pinItem.Checked;
            };

            _artItem = new ToolStripMenuItem("Album art as tray icon");
            _artItem.CheckOnClick = true;
            _artItem.Checked = _config.UseAlbumArtTrayIcon;
            _artItem.Click += delegate
            {
                if (IsUiSuppressed) return;
                _config.UseAlbumArtTrayIcon = _artItem.Checked;
                if (!_config.TrySave())
                {
                    ShowBalloon("Now Playing",
                        "Could not save settings. The change will apply for now but may not persist.",
                        ToolTipIcon.Warning);
                }
                _trayIconKey = null;
                UpdateTray(_lastInfo);
            };

            var settingsItem = new ToolStripMenuItem("Settings\u2026");
            settingsItem.Click += delegate { OpenSettings(); };

            var refreshItem = new ToolStripMenuItem("Refresh now");
            refreshItem.Click += delegate
            {
                if (IsUiSuppressed) return;
                BeginPoll();
                ShowCardFromTray();
            };

            _startupItem = new ToolStripMenuItem("Start with Windows");
            _startupItem.CheckOnClick = true;
            _startupItem.Checked = StartupManager.IsEnabled();
            _startupItem.Click += delegate
            {
                if (IsUiSuppressed) return;
                try
                {
                    StartupManager.SetEnabled(_startupItem.Checked);
                }
                catch (Exception ex)
                {
                    MessageBox.Show("Could not update the Windows startup entry.\n\n" + ex.Message,
                        "Now Playing", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    if (IsUiSuppressed) return;
                    _startupItem.Checked = StartupManager.IsEnabled();
                }
            };

            var openSpotify = new ToolStripMenuItem("Open Spotify");
            openSpotify.Click += delegate { OpenSpotify(); };

            var aboutItem = new ToolStripMenuItem("About Now Playing\u2026");
            aboutItem.Click += delegate { ShowAbout(); };

            var exitItem = new ToolStripMenuItem("Exit");
            // Defer cleanup until this menu click unwinds, so disposing the tray menu in the
            // shutdown routine cannot happen inside one of its own item handlers.
            exitItem.Click += delegate { RequestExit(); };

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
            _menu.Opening += OnMenuOpening;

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
            _timer.Tick += OnTimerTick;
            ApplyPollInterval();
            _timer.Start();

            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += DisplaySettingsChanged;
            // Login, Disconnect(), a token auth failure and a refresh scope change all raise this
            // from SpotifyClient. It may arrive after the Settings dialog was disposed (or from a
            // background poll thread), so the tray context owns the resync instead of the dialog.
            _spotify.ConnectionChanged += OnSpotifyConnectionChanged;

            BeginPoll();

            // Decide what this launch shows from the config as loaded, before FirstRunDone is
            // touched, then persist the first-run flag once, after the card has been shown.
            ApplyStartupPlan(_config, showOnStart,
                delegate
                {
                    Log.Information("Restoring the card at startup (pinned={Pinned})", _config.PinWindow);
                    ShowCardFromTray();
                },
                delegate
                {
                    if (!_config.TrySave())
                    {
                        // Keep FirstRunDone=true in memory so any later successful save persists it;
                        // if the app exits first, the next launch retries the first-run save.
                        ShowBalloon("Now Playing",
                            "Could not save settings. Check that the settings folder is writable.",
                            ToolTipIcon.Warning);
                    }
                },
                allowFirstRun: !_configLoadFailed);

            if (_configLoadFailed)
            {
                ShowBalloon("Now Playing",
                    string.IsNullOrEmpty(_configLoadBackupPath)
                        ? "Settings could not be read; using defaults. Reconnect Spotify in Settings if needed; the old file was left untouched. See the log for details."
                        : "Settings could not be read; using defaults. Reconnect Spotify in Settings if needed; a copy of the old file was saved. See the log for details.",
                    ToolTipIcon.Warning);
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

        private bool IsUiSuppressed
        {
            get
            {
                return _shutdownGate.HasEntered ||
                       SuppressesCallback(_disposed, _form == null || _form.IsDisposed);
            }
        }

        private void OnPreviousRequested(object sender, EventArgs e)
        {
            RunTransport(TransportCommand.Previous);
        }

        private void OnPlayPauseRequested(object sender, EventArgs e)
        {
            RunTransport(TransportCommand.PlayPause);
        }

        private void OnNextRequested(object sender, EventArgs e)
        {
            RunTransport(TransportCommand.Next);
        }

        private void OnLikeRequested(object sender, EventArgs e)
        {
            ToggleLike();
        }

        private void OnPlaylistsRequested(object sender, EventArgs e)
        {
            ShowPlaylists(false);
        }

        private void OnPlaylistsRefreshRequested(object sender, EventArgs e)
        {
            ShowPlaylists(true);
        }

        private void OnPlaylistChosen(object sender, PlaylistChoice choice)
        {
            TogglePlaylistMembership(choice);
        }

        private void OnFormVisibilityChanged(object sender, EventArgs e)
        {
            ApplyPollInterval();
        }

        private void OnReaderChanged(object sender, EventArgs e)
        {
            if (IsUiSuppressed) return;
            double sinceLast = (DateTime.UtcNow - _lastEventPollUtc).TotalMilliseconds;
            if (PollPolicy.SkipsEventPoll(UsingApi, sinceLast)) return;
            _lastEventPollUtc = DateTime.UtcNow;
            BeginInvoke(BeginPoll, "media session poll");
        }

        private void OnTimerTick(object sender, EventArgs e)
        {
            if (IsUiSuppressed) return;
            _form.EnsureTopMost();
            BeginPoll();
        }

        private void OnMenuOpening(object sender, EventArgs e)
        {
            RefreshMenuChecks();
        }

        public void SignalShow(bool settings)
        {
            if (IsUiSuppressed) return;
            try
            {
                _form.BeginInvoke(new Action(delegate
                {
                    if (IsUiSuppressed) return;
                    if (settings) OpenSettings();
                    else ShowCardFromTray();
                }));
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Could not deliver the show signal");
            }
        }

        private void BeginInvoke(Action action, string operation = "startup Settings")
        {
            if (IsUiSuppressed || action == null) return;
            try
            {
                _form.BeginInvoke(action);
                _dispatchWarnings.ResetCategory(operation);
            }
            catch (InvalidOperationException) when (IsUiSuppressed)
            {
            }
            catch (Exception ex)
            {
                _dispatchWarnings.LogOnce(LogThrottle.FailureKey(operation, ex),
                    () => Log.Warning(ex, "Could not dispatch {Operation} to the tray UI", operation));
            }
        }

        private void BeginPoll()
        {
            ObserveBackground(PollAsync(), "polling the media session");
        }

        private void ObserveBackground(Task task, string operation)
        {
            _ = ObserveBackgroundAsync(task, operation, _dispatchWarnings);
        }

        internal static async Task ObserveBackgroundAsync(Task task, string operation, LogThrottle warnings)
        {
            try
            {
                await task;
                warnings.ResetCategory(operation);
            }
            catch (Exception ex)
            {
                warnings.LogOnce(LogThrottle.FailureKey(operation, ex),
                    () => Log.Error(ex, "Background operation failed while {Operation}", operation));
            }
        }

        // The Web API is rate limited, the local media session is not: the polling cadence and
        // the way events are combined with polls depend on which source is in use.
        private bool UsingApi
        {
            get { return _config.ShouldUseSpotifyApi(_spotify.IsConnected); }
        }

        private void ApplyPollInterval()
        {
            if (IsUiSuppressed || _timer == null || _form == null) return;
            _timer.Interval = PollPolicy.IntervalMs(UsingApi, _form.Visible);
        }

        // What a launch should do. Both decisions are taken from the config as it was loaded,
        // before FirstRunDone is mutated.
        internal sealed class StartupPlan
        {
            public StartupPlan(bool showCard, bool markFirstRunDone)
            {
                ShowCard = showCard;
                MarkFirstRunDone = markFirstRunDone;
            }

            public bool ShowCard { get; }
            public bool MarkFirstRunDone { get; }
        }

        // The first run introduces the card. Later runs restore it when asked to or when it is
        // pinned: leaving a pinned card hidden after sign-in would contradict the pin.
        internal static bool ShouldShowCardAtStartup(AppConfig config, bool showOnStart,
            bool allowFirstRun = true)
        {
            if (config == null) return false;
            if (allowFirstRun && !config.FirstRunDone) return true;
            return showOnStart || config.PinWindow;
        }

        // Decides the launch from the config state before FirstRunDone is changed. A config that
        // failed to load is not a first run: callers that know the load failed should suppress
        // that input rather than pre-setting FirstRunDone.
        internal static StartupPlan PlanStartup(AppConfig config, bool showOnStart,
            bool allowFirstRun = true)
        {
            if (config == null) return new StartupPlan(false, false);
            return new StartupPlan(
                ShouldShowCardAtStartup(config, showOnStart, allowFirstRun),
                allowFirstRun && !config.FirstRunDone);
        }

        // The startup sequence the constructor runs: decide from the pre-mutation config, show
        // the card, and only then mark the first run done and persist it, exactly once. The
        // callbacks keep the real ordering testable without constructing a tray context.
        internal static bool ApplyStartupPlan(AppConfig config, bool showOnStart, Action showCard,
            Action save, bool allowFirstRun = true)
        {
            StartupPlan plan = PlanStartup(config, showOnStart, allowFirstRun);
            if (plan.ShowCard && showCard != null)
            {
                showCard();
            }
            if (plan.MarkFirstRunDone)
            {
                config.FirstRunDone = true;
                if (save != null) save();
            }
            return plan.ShowCard;
        }

        // What a connection/auth change does to the tray session. Every decision is taken from the
        // client's actual state, so a late login after Settings closed, a disconnect and a task-010
        // auth failure all resync the same state the tray handler applies.
        internal sealed class ConnectionSyncPlan
        {
            public ConnectionSyncPlan(bool useApi, bool apiModeChanged, bool recheckLikeState,
                bool clearLikeState, bool showTrayConnect, string trayConnectText, int pollIntervalMs)
            {
                UseApi = useApi;
                ApiModeChanged = apiModeChanged;
                RecheckLikeState = recheckLikeState;
                ClearLikeState = clearLikeState;
                ShowTrayConnect = showTrayConnect;
                TrayConnectText = trayConnectText;
                PollIntervalMs = pollIntervalMs;
            }

            public bool UseApi { get; }
            public bool ApiModeChanged { get; }
            public bool RecheckLikeState { get; }
            public bool ClearLikeState { get; }
            public bool ShowTrayConnect { get; }
            public string TrayConnectText { get; }
            public int PollIntervalMs { get; }
        }

        // The callbacks ApplyConnectionSync invokes. TrayAppContext supplies the real card/tray
        // operations; tests supply fakes, so late-connect propagation and its ordering can be
        // verified without constructing a tray icon or Settings dialog.
        internal sealed class ConnectionSyncEffects
        {
            public Action<bool> SetUsingApi { get; set; }
            public Action<bool> ResetPlaybackSession { get; set; }
            public Action ClearAccountCaches { get; set; }
            public Action UpdateLibraryState { get; set; }
            public Action ClearLikeState { get; set; }
            public Action RecheckLikeState { get; set; }
            public Action RefreshMenu { get; set; }
            public Action<int> SetPollInterval { get; set; }
            public Action BeginPoll { get; set; }
        }

        // A task-010 auth failure and the older scope-only reconnect both need the same reconnect
        // prompt; checking ReconnectRequired first keeps the tray from saying "Connect" when the
        // stored connection needs a fresh login.
        internal static bool ShouldShowTrayConnectItem(bool connected, bool reconnectRequired,
            bool needsReconnect)
        {
            return !connected || reconnectRequired || needsReconnect;
        }

        internal static string TrayConnectItemText(bool reconnectRequired, bool needsReconnect)
        {
            return reconnectRequired || needsReconnect ? "Reconnect Spotify\u2026" : "Connect Spotify\u2026";
        }

        // The like state may only be read (and a track id cached) while connected. SpotifyClient's
        // CanManageLibrary still reports true for an empty scope string (old connections / after a
        // disconnect cleared _grantedScopes), so IsConnected must be checked separately; otherwise
        // a check started before login could return null yet leave a cached id set and suppress the
        // check after login.
        internal static bool CanReadLikeState(bool connected, bool canManageLibrary)
        {
            return connected && canManageLibrary;
        }

        // The playlist plus/menu and membership state likewise require an active connection with
        // playlist permission; a disconnected client (or reconnect-required state, which clears
        // IsConnected) must clear/hide checks rather than resurrect old membership.
        internal static bool CanReadPlaylistMembership(bool connected, bool canManagePlaylists)
        {
            return connected && canManagePlaylists;
        }

        // The card's library buttons show "Reconnect Spotify in Settings" when the stored connection
        // needs a fresh login (task 010) instead of "Connect Spotify". Passing the reconnect flag as
        // "connected" while withholding both permissions keeps the buttons disabled and selects the
        // reconnect tooltip, all through the existing NowPlayingForm.SetLibraryState contract.
        internal sealed class CardLibraryState
        {
            public CardLibraryState(bool connected, bool canLike, bool canManagePlaylists)
            {
                Connected = connected;
                CanLike = canLike;
                CanManagePlaylists = canManagePlaylists;
            }

            public bool Connected { get; }
            public bool CanLike { get; }
            public bool CanManagePlaylists { get; }
        }

        internal static CardLibraryState PlanCardLibraryState(bool isConnected, bool reconnectRequired,
            bool canManageLibrary, bool canManagePlaylists)
        {
            // ReconnectRequired always comes with IsConnected == false from SpotifyClient, but treat
            // it as withholding permission here too so the state is coherent even if both are set.
            bool permissionsAvailable = isConnected && !reconnectRequired;
            return new CardLibraryState(
                isConnected || reconnectRequired,
                permissionsAvailable && canManageLibrary,
                permissionsAvailable && canManagePlaylists);
        }

        internal static ConnectionSyncPlan PlanConnectionSync(bool wasUsingApi, bool isConnected,
            bool reconnectRequired, bool needsReconnect, bool canManageLibrary,
            MetadataSource preferredSource, bool cardVisible)
        {
            // A reconnect-required connection cannot poll the API or read the heart even if a
            // caller supplies both flags; matches PlanCardLibraryState's treatment.
            bool connected = isConnected && !reconnectRequired;
            bool useApi = connected && preferredSource != MetadataSource.Local;
            bool canLike = CanReadLikeState(connected, canManageLibrary);
            return new ConnectionSyncPlan(
                useApi,
                wasUsingApi != useApi,
                canLike,
                !canLike,
                ShouldShowTrayConnectItem(isConnected, reconnectRequired, needsReconnect),
                TrayConnectItemText(reconnectRequired, needsReconnect),
                PollPolicy.IntervalMs(useApi, cardVisible));
        }

        // Applies a connection/auth change in a fixed order: reset the playback session when the
        // effective source changed, refresh library/membership state, clear or recheck the heart,
        // refresh the tray menu, recalculate the poll interval and poll promptly. Returning the plan
        // lets tests assert both the decisions and that every effect ran.
        internal static ConnectionSyncPlan ApplyConnectionSync(bool wasUsingApi, bool isConnected,
            bool reconnectRequired, bool needsReconnect, bool canManageLibrary,
            MetadataSource preferredSource, bool cardVisible, ConnectionSyncEffects effects,
            bool clearAccountCaches = false)
        {
            ConnectionSyncPlan plan = PlanConnectionSync(wasUsingApi, isConnected, reconnectRequired,
                needsReconnect, canManageLibrary, preferredSource, cardVisible);
            // A real connection event clears the previous account's playlist/membership caches
            // before any UI/membership state is refreshed for the new connection. Settings/source
            // resyncs pass false so editing settings never discards the current account's caches.
            if (clearAccountCaches && effects.ClearAccountCaches != null)
            {
                effects.ClearAccountCaches();
            }
            if (plan.ApiModeChanged)
            {
                effects.SetUsingApi(plan.UseApi);
                effects.ResetPlaybackSession(plan.UseApi);
            }
            effects.UpdateLibraryState();
            if (plan.ClearLikeState) effects.ClearLikeState();
            if (plan.RecheckLikeState) effects.RecheckLikeState();
            effects.RefreshMenu();
            effects.SetPollInterval(plan.PollIntervalMs);
            effects.BeginPoll();
            return plan;
        }

        internal enum LikeToggleMode
        {
            Add,
            Remove,
            ReflectSaved
        }

        // Only a known saved heart may remove a track. A first click while the heart state is
        // unknown adds, or reflects saved without a mutation when the pre-click read says it is
        // already saved; it can never remove accidentally.
        internal static LikeToggleMode PlanLikeToggle(bool? displayedState, bool? existingSaved)
        {
            if (displayedState == true) return LikeToggleMode.Remove;
            if (displayedState == false) return LikeToggleMode.Add;
            return existingSaved == true ? LikeToggleMode.ReflectSaved : LikeToggleMode.Add;
        }

        // The identity and access state a like check/toggle belongs to. Key includes the metadata
        // source (so API and local frames never share state); SpotifyId is empty until a local
        // track has been resolved.
        internal sealed class LikeTarget
        {
            public LikeTarget(string key, string spotifyId, bool actionable, bool readable)
            {
                Key = key ?? string.Empty;
                SpotifyId = spotifyId ?? string.Empty;
                Actionable = actionable;
                Readable = readable;
            }

            public string Key { get; }
            public string SpotifyId { get; }
            public bool Actionable { get; }
            public bool Readable { get; }
        }

        internal enum LikeCheckApply
        {
            Stale,
            Unknown,
            Known
        }

        internal sealed class LikeCheckTicket
        {
            public LikeCheckTicket(long generation, string key, string spotifyId)
            {
                Generation = generation;
                Key = key;
                SpotifyId = spotifyId;
            }

            public long Generation { get; }
            public string Key { get; }
            public string SpotifyId { get; }
        }

        internal sealed class LikeToggleTicket
        {
            public LikeToggleTicket(long generation, string key, string spotifyId, bool? displayedState)
            {
                Generation = generation;
                Key = key;
                SpotifyId = spotifyId;
                DisplayedState = displayedState;
            }

            public long Generation { get; }
            public string Key { get; }
            public string SpotifyId { get; internal set; }
            public bool? DisplayedState { get; }
        }

        internal sealed class LikeToggleOutcome
        {
            public LikeToggleOutcome(bool applied, bool stale, bool shouldRecheck,
                bool? knownSaved, string knownSpotifyId)
            {
                Applied = applied;
                Stale = stale;
                ShouldRecheck = shouldRecheck;
                KnownSaved = knownSaved;
                KnownSpotifyId = knownSpotifyId ?? string.Empty;
            }

            public bool Applied { get; }
            public bool Stale { get; }
            public bool ShouldRecheck { get; }
            public bool? KnownSaved { get; }
            public string KnownSpotifyId { get; }
        }

        // Pure like-state machine. It owns the per-target generation/epoch so an asynchronous
        // check or toggle can only change the heart or the cached Spotify id when the current
        // track key/source/id, access state and generation still match. Only a known state caches
        // an id; a null/failed check leaves the state unknown so a later check is allowed.
        internal sealed class LikeStateTracker
        {
            private long _generation;
            private string _key = string.Empty;
            private string _spotifyId = string.Empty;
            private bool _actionable;
            private bool _readable;
            private bool? _knownSaved;
            private string _knownId = string.Empty;
            private bool _busy;
            private long _busyGeneration;
            private string _busyKey = string.Empty;
            private string _busyId = string.Empty;
            private bool _pendingRecheck;
            private long _activeCheckGeneration;

            public long Generation { get { return _generation; } }
            public string Key { get { return _key; } }
            public string SpotifyId { get { return _spotifyId; } }
            public bool Actionable { get { return _actionable; } }
            public bool Readable { get { return _readable; } }
            public bool Busy { get { return _busy; } }
            public bool PendingRecheck { get { return _pendingRecheck; } }
            public bool? KnownSaved { get { return _knownSaved; } }

            // The _likeSpotifyId equivalent: empty unless the current state is known.
            public string KnownSpotifyId { get { return _knownId; } }

            public bool CheckInFlight
            {
                get { return _activeCheckGeneration != 0 && _activeCheckGeneration == _generation; }
            }

            private bool Eligible
            {
                get { return _actionable && _readable && !string.IsNullOrEmpty(_spotifyId); }
            }

            // Registers the current target. A track/source/id or access change bumps the
            // generation and drops the old known state; a busy toggle for the old target remains
            // in flight but can no longer apply to the new one, and a recheck is queued.
            public bool SetTarget(LikeTarget target)
            {
                if (target == null) target = new LikeTarget(string.Empty, string.Empty, false, false);
                bool identityChanged =
                    !string.Equals(_key, target.Key, StringComparison.Ordinal) ||
                    !string.Equals(_spotifyId, target.SpotifyId, StringComparison.Ordinal);
                bool accessChanged = _actionable != target.Actionable || _readable != target.Readable;
                if (!identityChanged && !accessChanged) return false;

                _generation++;
                _key = target.Key;
                _spotifyId = target.SpotifyId;
                _actionable = target.Actionable;
                _readable = target.Readable;
                _knownSaved = null;
                _knownId = string.Empty;
                _activeCheckGeneration = 0;
                _pendingRecheck = _busy && Eligible;
                return true;
            }

            // Connection changes, Settings resyncs and explicit clears invalidate every in-flight
            // check/toggle generation without changing the current target or the busy flag.
            public void InvalidateForResync()
            {
                _generation++;
                _knownSaved = null;
                _knownId = string.Empty;
                _activeCheckGeneration = 0;
                _pendingRecheck = false;
            }

            // Starts a check only when one is needed. While a toggle is busy, checks are deferred
            // and one recheck is queued instead of running against the state being mutated.
            public LikeCheckTicket BeginCheck(bool force)
            {
                if (!Eligible)
                {
                    _pendingRecheck = false;
                    return null;
                }
                if (_busy)
                {
                    if (force || _pendingRecheck || !_knownSaved.HasValue ||
                        !string.Equals(_key, _busyKey, StringComparison.Ordinal) ||
                        !string.Equals(_spotifyId, _busyId, StringComparison.Ordinal))
                    {
                        _pendingRecheck = true;
                    }
                    return null;
                }
                if (!force && !_pendingRecheck)
                {
                    if (_knownSaved.HasValue) return null;
                    if (CheckInFlight) return null;
                }

                _pendingRecheck = false;
                _generation++;
                _activeCheckGeneration = _generation;
                return new LikeCheckTicket(_generation, _key, _spotifyId);
            }

            // Applies a check result only when its generation and current key/id still match and
            // no toggle owns the state. A null result leaves the state unknown (with no cached id);
            // a stale result arriving while busy queues one recheck for the current track.
            public LikeCheckApply ApplyCheckResult(LikeCheckTicket ticket, bool? saved)
            {
                if (ticket == null) return LikeCheckApply.Stale;
                if (ticket.Generation == _activeCheckGeneration) _activeCheckGeneration = 0;

                bool matches = ticket.Generation == _generation &&
                    string.Equals(ticket.Key, _key, StringComparison.Ordinal) &&
                    string.Equals(ticket.SpotifyId, _spotifyId, StringComparison.Ordinal);
                if (!matches)
                {
                    if (_busy && Eligible) _pendingRecheck = true;
                    return LikeCheckApply.Stale;
                }
                if (_busy)
                {
                    if (Eligible) _pendingRecheck = true;
                    return LikeCheckApply.Stale;
                }
                if (!Eligible)
                {
                    _knownSaved = null;
                    _knownId = string.Empty;
                    return LikeCheckApply.Stale;
                }
                if (!saved.HasValue)
                {
                    _knownSaved = null;
                    _knownId = string.Empty;
                    return LikeCheckApply.Unknown;
                }

                _knownSaved = saved;
                _knownId = ticket.SpotifyId;
                return LikeCheckApply.Known;
            }

            // Starts a toggle for the current target (possibly a local track whose id is not known
            // yet). Bumping the generation invalidates any check already in flight; the known
            // displayed state is retained until the toggle resolves.
            public LikeToggleTicket BeginToggle(bool? displayedState)
            {
                if (_busy || !_actionable || !_readable) return null;

                _generation++;
                _activeCheckGeneration = 0;
                _busy = true;
                _busyGeneration = _generation;
                _busyKey = _key;
                _busyId = _spotifyId;
                _pendingRecheck = false;
                return new LikeToggleTicket(_generation, _key, _spotifyId, displayedState);
            }

            // A local-session toggle resolves its Spotify id during the action. Binding it is only
            // valid while the same toggle/target/key is current and the id was not already known to
            // be a different track.
            public bool BindToggleTrackId(LikeToggleTicket ticket, string spotifyId)
            {
                if (ticket == null || string.IsNullOrEmpty(spotifyId) || !_busy ||
                    ticket.Generation != _busyGeneration || ticket.Generation != _generation ||
                    !string.Equals(ticket.Key, _key, StringComparison.Ordinal) ||
                    !string.Equals(ticket.Key, _busyKey, StringComparison.Ordinal) ||
                    !_actionable || !_readable)
                {
                    return false;
                }
                if (!string.IsNullOrEmpty(_spotifyId) &&
                    !string.Equals(_spotifyId, spotifyId, StringComparison.Ordinal))
                {
                    return false;
                }
                if (!string.IsNullOrEmpty(ticket.SpotifyId) &&
                    !string.Equals(ticket.SpotifyId, spotifyId, StringComparison.Ordinal))
                {
                    return false;
                }

                _spotifyId = spotifyId;
                _busyId = spotifyId;
                ticket.SpotifyId = spotifyId;
                return true;
            }

            // True while the toggle still owns the current target (same generation/key/id and
            // still allowed). Used before showing an item-specific failure notification.
            public bool IsToggleCurrent(LikeToggleTicket ticket)
            {
                return ticket != null && _busy &&
                    ticket.Generation == _busyGeneration &&
                    ticket.Generation == _generation &&
                    string.Equals(ticket.Key, _key, StringComparison.Ordinal) &&
                    string.Equals(ticket.SpotifyId, _spotifyId, StringComparison.Ordinal) &&
                    _actionable && _readable;
            }

            // Completes the toggle exactly once. The busy flag is always cleared for the active
            // toggle; known/cached state is applied only if the track key/source/id and access are
            // still current. When the current state is unknown, a refresh was skipped, or a toggle
            // for an old track finished, one recheck is requested for the current track.
            public LikeToggleOutcome CompleteToggle(LikeToggleTicket ticket, bool accepted, bool add)
            {
                if (ticket == null || !_busy || ticket.Generation != _busyGeneration)
                {
                    bool pendingOnStale = _pendingRecheck && Eligible;
                    return new LikeToggleOutcome(false, true, pendingOnStale, _knownSaved, _knownId);
                }

                bool currentMatches = ticket.Generation == _generation &&
                    string.Equals(ticket.Key, _key, StringComparison.Ordinal) &&
                    string.Equals(ticket.SpotifyId, _spotifyId, StringComparison.Ordinal) &&
                    _actionable && _readable;
                bool pendingRefresh = _pendingRecheck;

                _busy = false;
                _busyGeneration = 0;
                _busyKey = string.Empty;
                _busyId = string.Empty;
                _generation++;
                _activeCheckGeneration = 0;

                bool applied = false;
                if (currentMatches && accepted && !string.IsNullOrEmpty(ticket.SpotifyId))
                {
                    _knownSaved = add;
                    _knownId = ticket.SpotifyId;
                    applied = true;
                }

                bool shouldRecheck = Eligible && (pendingRefresh || !_knownSaved.HasValue);
                _pendingRecheck = shouldRecheck;
                return new LikeToggleOutcome(applied, !currentMatches, shouldRecheck,
                    _knownSaved, _knownId);
            }
        }

        private async void RunTransport(TransportCommand command)
        {
            if (_transportBusy || IsUiSuppressed) return;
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

                if (IsUiSuppressed) return;
                if (outcome != PlayerCommandOutcome.Accepted)
                {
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
                if (!IsUiSuppressed) BeginPoll();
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
            if (IsUiSuppressed) return;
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
                            // Windows media session items are treated as local tracks; the API
                            // frame is what identifies episodes, ads and API local files.
                            fallback.ItemKind = PlaybackItemKind.Track;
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
                    if (info.HasSession)
                    {
                        // Windows media session items are treated as local tracks; the API frame is
                        // what identifies episodes, ads and API local files.
                        info.ItemKind = PlaybackItemKind.Track;
                        _cache.TryEnrich(info);
                    }
                }

                if (IsUiSuppressed) return;

                bool sameTrack = _lastInfo != null &&
                                 _lastInfo.Key == info.Key &&
                                 string.Equals(_lastInfo.Source, info.Source, StringComparison.Ordinal);

                // Keep resolved values for the same track and the same source. Never carry a
                // local-session cover into an API frame (or vice versa).
                if (sameTrack)
                {
                    if (!info.Year.HasValue) info.Year = _lastInfo.Year;
                    if (!info.HasCover) info.CoverBytes = _lastInfo.CoverBytes;
                    if (string.IsNullOrEmpty(info.DeviceName)) info.DeviceName = _lastInfo.DeviceName;
                }
                else
                {
                    // A year lookup that is still running belongs to the previous track. Stop it
                    // so it cannot hold the rate gate or fetch an album for a track that is no
                    // longer showing; the 1100 ms request spacing is kept by ReleaseYearLookup.
                    CancelYearLookup();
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
                MaybePrefetchNext(info);

                if (info.HasSession && _config.LookUpReleaseYear && !info.Year.HasValue &&
                    string.Equals(info.Source, "local", StringComparison.Ordinal))
                {
                    QueueYearLookup(info);
                }
                _pollFailureWarnings.Reset();
            }
            catch (Exception ex)
            {
                _pollFailureWarnings.LogOnce(LogThrottle.FailureKey("poll", ex),
                    () => Log.Error(ex, "Polling the media session failed"));
            }
            finally
            {
                _polling = false;
                if (_pollPending && !IsUiSuppressed)
                {
                    _pollPending = false;
                    BeginPoll();
                }
            }
        }

        // The queue supplies the next item's metadata and album art. Prefetching it near the end
        // of the current track removes the cover download from the next track's first poll, while
        // adding at most one Web API request per track. The result is cache-only: it never changes
        // the card or the library state, and failures leave the normal playback path untouched.
        private void MaybePrefetchNext(TrackInfo info)
        {
            if (IsUiSuppressed || info == null) return;
            if (!NextTrackPrefetchPolicy.ShouldPrefetch(UsingApi, info.IsPlaying, info.DurationMs,
                    info.Progress, info.Key, _prefetchedForTrackKey))
            {
                return;
            }

            _prefetchedForTrackKey = info.Key;
            ObserveBackground(PrefetchNextAsync(), "prefetching the next track");
        }

        private async Task PrefetchNextAsync()
        {
            try
            {
                await _spotify.PrefetchNextTrackAsync();
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Could not prefetch the next track");
            }
        }

        private async Task<TrackInfo> HoldAcrossApiGapAsync()
        {
            try
            {
                TrackInfo local = await _reader.ReadAsync();
                if (IsUiSuppressed) return null;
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

        private void QueueYearLookup(TrackInfo info)
        {
            ObserveBackground(LookupYearAsync(info), "applying the release-year lookup");
        }

        private async Task LookupYearAsync(TrackInfo info)
        {
            if (IsUiSuppressed) return;
            string key = info.Key;
            if (!_yearLookup.Begin(key)) return;

            var cts = new CancellationTokenSource();
            CancellationTokenSource previous = System.Threading.Interlocked.Exchange(ref _yearLookupCts, cts);
            CancelYearLookupSource(previous);
            try
            {
                int? year = await _yearLookup.LookupAsync(info, cts.Token);
                if (cts.IsCancellationRequested) return;
                if (year.HasValue && !IsUiSuppressed && _lastInfo != null && _lastInfo.Key == key &&
                    string.Equals(_lastInfo.Source, "local", StringComparison.Ordinal))
                {
                    _lastInfo.Year = year;
                    _cache.Put(_lastInfo);
                    _form.UpdateYear(year);
                }
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested)
            {
                // A newer track superseded this lookup; the newer lookup owns the card state.
            }
            catch (ObjectDisposedException) when (IsUiSuppressed)
            {
            }
            finally
            {
                _yearLookup.End(key);
                System.Threading.Interlocked.CompareExchange(ref _yearLookupCts, null, cts);
                cts.Dispose();
            }
        }

        private void CancelYearLookup()
        {
            CancellationTokenSource current = System.Threading.Interlocked.Exchange(ref _yearLookupCts, null);
            CancelYearLookupSource(current);
        }

        private static void CancelYearLookupSource(CancellationTokenSource source)
        {
            if (source == null) return;
            try
            {
                source.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        private void UpdateTray(TrackInfo info)
        {
            if (IsUiSuppressed || _notifyIcon == null) return;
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
                _trayIconWarnings.Reset();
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
                _trayIconWarnings.Reset();
            }
            catch (Exception ex)
            {
                _trayIconWarnings.LogOnce(LogThrottle.FailureKey("album-art|" + key, ex),
                    () => Log.Error(ex, "Could not create the album-art tray icon"));
            }

            if (icon != null) SetTrayIcon(icon, key);
        }

        private void SetTrayIcon(Icon icon, string key)
        {
            if (icon == null || IsUiSuppressed || _notifyIcon == null) return;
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

        // Decides what a tray click should do. The pin state does not change the single-click
        // toggle: a pinned card hides on click just like an unpinned one (Esc and the tray icon
        // both hide it). WinForms reports a double-click as one MouseClick plus a DoubleClick, so
        // the click has already toggled visibility; the double-click only restores activation
        // for a card that is still visible, because showing it again would hide and immediately
        // re-show it. While a modal dialog owns the foreground (suppressHide) the card must not
        // be shown or activated, while an explicit click that hides a visible card still works.
        // A click that lands after a deactivation hide was the click that caused that hide, so
        // it must not show the card again.
        internal static TrayClickAction DecideTrayClick(bool isLeftButton, bool isDoubleClick,
            bool cardVisible, bool pinned, bool justHiddenByDeactivation, bool suppressHide)
        {
            if (!isLeftButton) return TrayClickAction.None;
            if (isDoubleClick)
            {
                return cardVisible && !suppressHide ? TrayClickAction.ActivateCard : TrayClickAction.None;
            }
            if (cardVisible) return TrayClickAction.HideCard;
            if (justHiddenByDeactivation || suppressHide) return TrayClickAction.None;
            return TrayClickAction.ShowCard;
        }

        private void NotifyMouseClick(object sender, MouseEventArgs e)
        {
            if (IsUiSuppressed) return;
            bool left = e.Button == MouseButtons.Left;
            bool visible = _form.Visible;
            // Only consume the just-hidden marker for a left click on a hidden card; a right
            // click must leave it for the real click.
            bool justHidden = left && !visible && !_form.SuppressHide &&
                              _form.WasJustHiddenByDeactivation();
            RunTrayAction(DecideTrayClick(left, false, visible, _form.Pinned, justHidden,
                _form.SuppressHide));
        }

        // WinForms reports a double-click as one MouseClick plus a DoubleClick, so the click has
        // already toggled the card. The second press also hands the foreground back to the
        // taskbar, so only the activation is restored here: showing the card again would hide it
        // and immediately bring it back (the old flicker).
        private void NotifyMouseDoubleClick(object sender, EventArgs e)
        {
            if (IsUiSuppressed) return;
            RunTrayAction(DecideTrayClick(true, true, _form.Visible, _form.Pinned, false,
                _form.SuppressHide));
        }

        private void RunTrayAction(TrayClickAction action)
        {
            if (IsUiSuppressed) return;
            switch (action)
            {
                case TrayClickAction.HideCard:
                    _form.HideCard();
                    break;
                case TrayClickAction.ShowCard:
                    ShowCardFromTray();
                    break;
                case TrayClickAction.ActivateCard:
                    _form.ActivateCard();
                    break;
            }
        }

        private void ShowCardFromTray()
        {
            if (IsUiSuppressed) return;
            _form.ShowCard();
            RefreshLikeStateNow(_lastInfo);
            BeginPoll();
        }

        // Showing the card or opening the playlist menu is an explicit moment to re-read the
        // heart even when the same track has been playing for a while.
        private void RefreshLikeStateNow(TrackInfo info)
        {
            if (IsUiSuppressed) return;
            if (!CanReadLikeState(_spotify.IsConnected, _spotify.CanManageLibrary))
            {
                SyncLikeTarget(info);
                return;
            }
            if (EnsureLocalTrackIdForLike(info)) return;
            LikeCheckTicket ticket = StartLikeCheck(info, force: true);
            if (ticket != null)
            {
                ObserveBackground(CheckLikeStateAsync(ticket), "checking Liked Songs");
            }
        }

        // Registers the current like target (source/key, resolved id, capability and connection)
        // with the generation-guarded tracker. A target or access change invalidates in-flight
        // results and clears the old heart/cached id so another track's state cannot show through.
        private bool SyncLikeTarget(TrackInfo info)
        {
            string key = info != null && info.HasSession ? TrackStateKey(info) : string.Empty;
            bool actionable = CanUseLibraryActions(info);
            string spotifyId = actionable ? (MembershipTrackId(info) ?? string.Empty) : string.Empty;
            bool readable = CanReadLikeState(_spotify.IsConnected, _spotify.CanManageLibrary);
            bool invalidated = _likeState.SetTarget(new LikeTarget(key, spotifyId, actionable, readable));
            if (invalidated && !IsUiSuppressed && _form.LikeState != null)
            {
                _form.SetLikeState(null);
            }
            return invalidated;
        }

        // Starts a tracked like check for the current target. Returns null when the item is not
        // actionable/readable or has no resolved id, when the known state is still current, or
        // when a toggle is busy (in which case one recheck is queued by the tracker).
        private LikeCheckTicket StartLikeCheck(TrackInfo info, bool force)
        {
            if (IsUiSuppressed) return null;
            SyncLikeTarget(info);
            if (!CanUseLibraryActions(info) ||
                !CanReadLikeState(_spotify.IsConnected, _spotify.CanManageLibrary))
            {
                return null;
            }
            if (string.IsNullOrEmpty(MembershipTrackId(info))) return null;
            LikeCheckTicket ticket = _likeState.BeginCheck(force);
            return ticket;
        }

        // Clears the cached like lookup and the visible heart and invalidates every in-flight
        // check/toggle generation (used for connection loss and explicit resets).
        private void ClearLikeState()
        {
            InvalidateLikeForResync();
        }

        private void InvalidateLikeForResync()
        {
            _likeState.InvalidateForResync();
            if (IsUiSuppressed) return;
            if (_form.LikeState != null) _form.SetLikeState(null);
        }

        // Shared guard for the heart and the playlist plus: only a track Spotify can identify can
        // be liked or added to a playlist. Episodes, ads, API local files and idless API tracks are
        // deliberately non-actionable; only a local-session track uses playback/search resolution.
        internal static bool CanUseLibraryActions(TrackInfo info)
        {
            return info != null && info.SupportsLibraryActions;
        }

        private void UpdateLibraryState()
        {
            if (IsUiSuppressed) return;
            CardLibraryState library = PlanCardLibraryState(_spotify.IsConnected,
                _spotify.ReconnectRequired, _spotify.CanManageLibrary, _spotify.CanManagePlaylists);
            _form.SetLibraryState(library.Connected, library.CanLike, library.CanManagePlaylists);
            // Keep the like target in step with the new connection/permission state. The
            // generation tracker clears the cached id/heart when readability changes and lets the
            // connection sync's clear/recheck effect decide what happens next.
            SyncLikeTarget(_lastInfo);

            if (!CanReadPlaylistMembership(_spotify.IsConnected, _spotify.CanManagePlaylists))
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
            if (IsUiSuppressed) return;
            if (!CanUseLibraryActions(info))
            {
                // Episodes, ads, API local files and idless API tracks have no playlist membership.
                _form.SetPlaylistMembership(null);
                return;
            }
            if (!CanReadPlaylistMembership(_spotify.IsConnected, _spotify.CanManagePlaylists))
            {
                // Without a connected account with playlist permission no cached check may look
                // current; the plus is disabled in this state and all menu entries stay unknown.
                _form.SetPlaylistMembership(null);
                return;
            }
            string trackId = MembershipTrackId(info);
            if (string.IsNullOrEmpty(trackId))
            {
                _form.SetPlaylistMembership(null);
                QueueLocalTrackResolution(info, false);
                return;
            }

            _form.SetPlaylistMembership(_membership.GetStates(_playlists.Snapshot(), trackId));
        }

        // In local-session mode the card has no Spotify id. Resolve it once per track so the
        // heart and playlist signs can be shown without waiting for a click, and keep it while
        // the same track remains current.
        private string MembershipTrackId(TrackInfo info)
        {
            if (!CanUseLibraryActions(info)) return null;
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
            if (IsUiSuppressed || info == null || !info.HasSession) return;
            if (!CanUseLibraryActions(info)) return;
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
                (DateTime.UtcNow < _resolveRetryUtc ||
                 !LocalTrackResolvePolicy.ShouldRetryAutomatically(_resolveFailures)))
            {
                return;
            }

            if (string.Equals(_resolvingTrackKey, key, StringComparison.Ordinal)) return;
            _resolvingTrackKey = key;
            ObserveBackground(ResolveLocalTrackStateAsync(info, scanPlaylists), "resolving a local track");
        }

        private async Task ResolveLocalTrackStateAsync(TrackInfo info, bool immediate)
        {
            if (IsUiSuppressed || !CanUseLibraryActions(info) || !_spotify.IsConnected) return;
            string key = TrackStateKey(info);
            long accountEpoch = GetAccountCacheEpoch();
            try
            {
                if (!immediate)
                {
                    // Skipping several songs in a row must not start a lookup for each skipped
                    // track. Wait briefly and only resolve the track that is still current, so the
                    // API quota is spent on the song the user actually stopped on.
                    await Task.Delay(LocalTrackResolvePolicy.SettleDelay);
                    if (!LocalTrackResolvePolicy.ShouldStartDelayedResolve(IsUiSuppressed,
                            _spotify.IsConnected, IsStillCurrent(info),
                            string.Equals(_resolvingTrackKey, key, StringComparison.Ordinal)) ||
                        accountEpoch != GetAccountCacheEpoch())
                    {
                        return;
                    }
                }

                string trackId = await _spotify.FindTrackIdAsync(info);
                if (IsUiSuppressed || !IsStillCurrent(info)) return;
                if (accountEpoch != GetAccountCacheEpoch() || !_spotify.IsConnected)
                {
                    // The account/connection changed while resolving; do not cache an old account's
                    // track id as the current local track's resolution.
                    return;
                }
                if (string.IsNullOrEmpty(trackId))
                {
                    MarkResolveFailed(key);
                    return;
                }

                _resolveFailedKey = null;
                _resolveFailures = 0;
                _resolveRetryUtc = DateTime.MinValue;
                _resolvedTrackId = trackId;
                _resolvedTrackKey = info.Key;
                _resolvedTrackSource = info.Source;
                info.SpotifyId = trackId;
                _cache.Put(info);
                Log.Information("Resolved local track {Title} to Spotify id {TrackId}",
                    info.Title, trackId);
                UpdateMembershipState(_lastInfo);

                // The resolved id changes the like target (empty -> trackId), invalidating any
                // pre-resolution check and starting a tracked check for the current item.
                LikeCheckTicket likeTicket = StartLikeCheck(info, force: true);
                if (likeTicket != null)
                {
                    await CheckLikeStateAsync(likeTicket);
                }

                if (string.Equals(_scanAfterResolveKey, key, StringComparison.Ordinal) &&
                    !IsUiSuppressed && IsStillCurrent(info) &&
                    accountEpoch == GetAccountCacheEpoch() && _spotify.IsConnected)
                {
                    _scanAfterResolveKey = null;
                    await RefreshMembershipAsync(_playlists.Snapshot());
                }
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Could not resolve the local track for the library state");
                if (accountEpoch == GetAccountCacheEpoch() && !IsUiSuppressed)
                {
                    MarkResolveFailed(key);
                }
            }
            finally
            {
                // A cache clear resets these fields for the new account immediately; an old
                // resolution finishing later must not clear a new resolution's state.
                if (accountEpoch == GetAccountCacheEpoch())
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
        }

        private void MarkResolveFailed(string key)
        {
            if (string.IsNullOrEmpty(key)) return;
            if (!string.Equals(_resolveFailedKey, key, StringComparison.Ordinal))
            {
                _resolveFailedKey = key;
                _resolveFailures = 0;
            }
            _resolveFailures++;
            _resolveRetryUtc = DateTime.UtcNow.Add(LocalTrackResolvePolicy.RetryDelay(
                _spotify.IsRateLimited, _spotify.RateLimitRemaining, _resolveFailures));
        }

        // The heart is only accurate when the Web API supplied a track id. In local-session mode
        // the id is resolved first. A check runs only while the current state is unknown; the
        // tracker invalidates stale results and queues one recheck when a toggle was busy. A
        // null/failed check leaves the state unknown so a later poll or refresh can retry.
        private void UpdateLikeState(TrackInfo info)
        {
            if (IsUiSuppressed) return;
            if (!CanReadLikeState(_spotify.IsConnected, _spotify.CanManageLibrary))
            {
                // Keep the target/access in sync so a stale heart is cleared, but never start a
                // check (or cache an id) while disconnected / lacking library permission.
                SyncLikeTarget(info);
                return;
            }
            if (EnsureLocalTrackIdForLike(info)) return;
            LikeCheckTicket ticket = StartLikeCheck(info, force: false);
            if (ticket != null)
            {
                ObserveBackground(CheckLikeStateAsync(ticket), "checking Liked Songs");
            }
        }

        // A local track needs its Spotify id before the heart can be checked. Resolve it for the
        // like flow independently of playlist permission (UpdateMembershipState intentionally
        // stays unknown/returns without playlist permission); the resolution path starts the
        // tracked like check once the id is known. Returns true when a local unresolved track was
        // handled and no check should be started yet.
        private bool EnsureLocalTrackIdForLike(TrackInfo info)
        {
            if (!CanUseLibraryActions(info)) return false;
            if (!string.IsNullOrEmpty(MembershipTrackId(info))) return false;
            if (!string.Equals(info.Source, "local", StringComparison.Ordinal)) return false;
            QueueLocalTrackResolution(info, false);
            return true;
        }

        private async Task CheckLikeStateAsync(LikeCheckTicket ticket)
        {
            bool? saved = await _spotify.IsTrackSavedAsync(ticket.SpotifyId);
            if (IsUiSuppressed) return;
            try
            {
                ApplyLikeCheckResult(ticket, saved);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Could not apply the Liked Songs state");
            }
        }

        private void ApplyLikeCheckResult(LikeCheckTicket ticket, bool? saved)
        {
            if (IsUiSuppressed) return;
            // Reflect any target/connection change that happened while the request was in flight;
            // that bumps the generation and makes this ticket stale.
            SyncLikeTarget(_lastInfo);
            LikeCheckApply outcome = _likeState.ApplyCheckResult(ticket, saved);
            if (outcome == LikeCheckApply.Stale) return;
            if (outcome == LikeCheckApply.Unknown)
            {
                if (_form.LikeState != null) _form.SetLikeState(null);
                return;
            }
            if (_likeState.KnownSaved.HasValue)
            {
                _form.SetLikeState(_likeState.KnownSaved.Value);
            }
        }

        private async void ToggleLike()
        {
            if (_likeBusy || _likeState.Busy || IsUiSuppressed) return;
            TrackInfo info = _lastInfo;
            if (info == null || !info.HasSession) return;
            if (!CanUseLibraryActions(info))
            {
                // The heart is disabled for non-tracks. Routine actions stay silent; a forced click
                // must not search for or mutate a different track.
                Log.Information("Ignoring a like request for a non-actionable item ({Kind})", info.ItemKind);
                return;
            }

            if (!_spotify.IsConnected || !_spotify.CanManageLibrary)
            {
                // The heart is disabled in this state. Routine library actions never raise a
                // notification; Windows notifications are kept for urgent problems only.
                Log.Information("Ignoring a like request without a connected account with library permissions");
                return;
            }

            // Capture the target and displayed state before any await. The tracker bumps the
            // generation on toggle start, so a check already in flight cannot apply after this
            // action and a toggle for an old track can never write the new card.
            SyncLikeTarget(info);
            LikeToggleTicket ticket = _likeState.BeginToggle(_form.LikeState);
            if (ticket == null) return;
            _likeBusy = true;
            _form.SetLikeBusy(true);
            bool accepted = false;
            bool add = false;
            bool alreadySaved = false;
            bool hasFailure = false;
            SpotifyActionOutcome failure = SpotifyActionOutcome.Rejected;
            Exception error = null;

            try
            {
                string trackId = await _spotify.FindTrackIdAsync(info);
                if (IsUiSuppressed) return;
                if (string.IsNullOrEmpty(trackId))
                {
                    if (_likeState.IsToggleCurrent(ticket))
                    {
                        ShowBalloon("Now Playing", "Couldn't find this song on Spotify.", ToolTipIcon.Warning);
                    }
                    return;
                }
                if (!IsStillCurrent(info)) return;
                if (!_likeState.BindToggleTrackId(ticket, trackId)) return;

                bool? displayed = ticket.DisplayedState;
                bool? existing = null;
                if (displayed == null)
                {
                    // In local-session mode the saved state was never checked. The first click only
                    // adds: a track that turns out to be saved must not be removed by accident.
                    existing = await _spotify.IsTrackSavedAsync(trackId);
                    if (IsUiSuppressed) return;
                    if (!_likeState.IsToggleCurrent(ticket)) return;
                }

                LikeToggleMode mode = PlanLikeToggle(displayed, existing);
                if (mode == LikeToggleMode.ReflectSaved)
                {
                    // Already saved: reflect it without issuing a remove.
                    accepted = true;
                    add = true;
                    alreadySaved = true;
                }
                else
                {
                    add = mode == LikeToggleMode.Add;
                    SpotifyActionOutcome outcome = await _spotify.SetTrackSavedAsync(trackId, add);
                    if (IsUiSuppressed) return;
                    accepted = outcome == SpotifyActionOutcome.Accepted;
                    if (!accepted)
                    {
                        failure = outcome;
                        hasFailure = true;
                    }
                }
            }
            catch (Exception ex)
            {
                error = ex;
                Log.Error(ex, "Liking the current track failed");
            }
            finally
            {
                LikeToggleOutcome outcome = _likeState.CompleteToggle(ticket, accepted, add);
                _likeBusy = _likeState.Busy;
                if (!IsUiSuppressed)
                {
                    try
                    {
                        _form.SetLikeBusy(false);
                        ApplyLikeToggleOutcome(outcome, info, add, alreadySaved, accepted,
                            hasFailure, failure, error);
                    }
                    catch (Exception ex)
                    {
                        Log.Warning(ex, "Could not apply the like toggle result");
                    }
                }
            }
        }

        // Applies a completed toggle only when the tracker says the same target/generation is
        // still current. Success/item-specific logs and failure notifications never describe an
        // old track; after busy clears, one tracked recheck is started when the state is unknown
        // or a refresh was skipped while the toggle was in flight.
        private void ApplyLikeToggleOutcome(LikeToggleOutcome outcome, TrackInfo info, bool add,
            bool alreadySaved, bool accepted, bool hasFailure, SpotifyActionOutcome failure,
            Exception error)
        {
            if (IsUiSuppressed) return;
            if (outcome.Applied)
            {
                if (outcome.KnownSaved.HasValue) _form.SetLikeState(outcome.KnownSaved.Value);
                if (alreadySaved)
                {
                    Log.Information("{Title} is already in Liked Songs", info.Title);
                }
                else
                {
                    Log.Information("{Action} {Title} \u2014 {Artist}", add ? "Liked" : "Unliked",
                        info.Title, info.Artist);
                }
            }
            else if (outcome.Stale)
            {
                Log.Information("Ignoring a stale like result for a previous track or connection");
            }
            else if (error != null)
            {
                ShowBalloon("Spotify", "Could not update Liked Songs.", ToolTipIcon.Warning);
            }
            else if (hasFailure)
            {
                ShowActionFailure(failure);
            }
            else if (accepted)
            {
                // Accepted but not applied (for example the id disappeared with the target); log
                // without attributing a success to an old item.
                Log.Information("Ignoring a stale like result for a previous track or connection");
            }

            if (outcome.ShouldRecheck)
            {
                RefreshLikeStateNow(_lastInfo);
            }
        }

        private async void ShowPlaylists(bool forceRefresh)
        {
            if (_playlistsLoading || IsUiSuppressed) return;
            if (!CanUseLibraryActions(_lastInfo))
            {
                Log.Information("Ignoring a playlist request for a non-actionable item");
                return;
            }
            if (!CanReadPlaylistMembership(_spotify.IsConnected, _spotify.CanManagePlaylists))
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

            long accountEpoch = GetAccountCacheEpoch();
            _playlistsLoading = true;
            try
            {
                List<PlaylistInfo> fetched = await _spotify.GetEditablePlaylistsAsync();
                if (IsUiSuppressed) return;
                if (accountEpoch != GetAccountCacheEpoch() ||
                    !CanReadPlaylistMembership(_spotify.IsConnected, _spotify.CanManagePlaylists))
                {
                    // The account/connection changed while the list was loading. Its result may
                    // belong to the previous account, so drop it instead of repopulating the
                    // caches or pruning membership for the new account.
                    Log.Information("Discarding a playlist list fetched for a previous account or connection");
                    return;
                }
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
                // GetEditablePlaylistsAsync returns null instead of a truncated list, so a
                // non-null result covers every editable playlist and pruning is safe here.
                if (ShouldPruneMembershipFromPlaylists(fetched))
                {
                    _membership.Prune(PlaylistIds(fetched));
                }
                ShowPlaylistMenuAndRefresh(fetched);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Loading the playlists failed");
                if (!IsUiSuppressed && accountEpoch == GetAccountCacheEpoch())
                {
                    ShowBalloon("Now Playing", "Could not load your playlists from Spotify.",
                        ToolTipIcon.Warning);
                }
            }
            finally
            {
                _playlistsLoading = false;
            }
        }

        private void ShowPlaylistMenuAndRefresh(List<PlaylistInfo> playlists)
        {
            if (IsUiSuppressed) return;
            TrackInfo info = _lastInfo;
            if (!CanUseLibraryActions(info))
            {
                // The track changed to a non-actionable item while the list was loading; do not
                // open a playlist menu for it, and clear any stale checks.
                UpdateMembershipState(info);
                return;
            }
            RefreshLikeStateNow(info);
            UpdateMembershipState(info);
            _form.ShowPlaylistMenu(playlists);

            // Show the cached checks immediately, then fill in the playlists whose snapshot_id
            // changed. The menu repaints each check as it arrives.
            if (IsUiSuppressed) return;
            if (!CanReadPlaylistMembership(_spotify.IsConnected, _spotify.CanManagePlaylists)) return;
            if (info == null || !info.HasSession) return;

            if (!string.IsNullOrEmpty(info.SpotifyId))
            {
                ObserveBackground(RefreshMembershipAsync(playlists), "refreshing playlist membership");
                return;
            }

            // The Windows media session does not expose a Spotify track id. Resolve it the same
            // way the heart and the add action do, then fill in the checks and scan changed
            // playlists. If a resolve is already running, it will pick up the scan request.
            if (IsResolvedFor(info))
            {
                ObserveBackground(RefreshMembershipAsync(playlists), "refreshing playlist membership");
            }
            else
            {
                QueueLocalTrackResolution(info, true);
            }
        }

        // The index is global, so a scan keeps going when the track changes. Each playlist is
        // read once per snapshot; after that every track is answered from local data. A read is
        // applied only when it is complete and no local add/remove changed that playlist's
        // generation while it was in flight; the batch is written to disk once at the end. Failed
        // or truncated reads never mark membership complete, and every attempted read is followed
        // by the inter-request delay before the next playlist unless the batch is stopping for UI,
        // authentication or rate-limit reasons.
        private async Task RefreshMembershipAsync(List<PlaylistInfo> playlists)
        {
            if (IsUiSuppressed) return;
            if (!CanReadPlaylistMembership(_spotify.IsConnected, _spotify.CanManagePlaylists)) return;
            if (_membershipLoading)
            {
                // A scan is already running. Run one more batch from the current playlist list
                // when it finishes, so a menu reopened (or a refreshed list) is not left unknown
                // until a later menu open.
                _membershipRefreshPending = true;
                return;
            }
            _membershipLoading = true;
            _membershipRefreshPending = false;
            long accountEpoch = GetAccountCacheEpoch();
            long membershipEpoch = _membership.GetEpoch();
            bool dirty = false;
            MembershipScanResult outcome = null;
            try
            {
                while (true)
                {
                    outcome = await RunMembershipScanAsync(
                        playlists,
                        MembershipPlaylistsPerRefresh,
                        playlist => _membership.HasCompleteData(playlist.Id, playlist.SnapshotId),
                        playlist => _membership.GetGeneration(playlist.Id),
                        playlist => _spotify.GetPlaylistTrackIdsAsync(playlist.Id),
                        (playlist, generation, read) =>
                        {
                            if (accountEpoch != GetAccountCacheEpoch() ||
                                membershipEpoch != _membership.GetEpoch() ||
                                !CanReadPlaylistMembership(_spotify.IsConnected, _spotify.CanManagePlaylists))
                            {
                                // The caches were cleared for another account/connection while this
                                // playlist was being read; never apply the old account's data.
                                return false;
                            }
                            // A local add/remove while this playlist was being read wins: its overlay
                            // stays and a later scan confirms it instead of this stale result erasing
                            // it. Incomplete/truncated reads are filtered out before this callback.
                            if (!_membership.Update(playlist.Id, playlist.SnapshotId, read.TrackIds, generation,
                                    membershipEpoch, persist: false))
                            {
                                return false;
                            }
                            dirty = true;
                            UpdateMembershipState(_lastInfo);
                            return true;
                        },
                        () => ShouldStopMembershipScan() ||
                              !CanReadPlaylistMembership(_spotify.IsConnected, _spotify.CanManagePlaylists) ||
                              accountEpoch != GetAccountCacheEpoch() ||
                              membershipEpoch != _membership.GetEpoch(),
                        delay => Task.Delay(delay));

                    // A rate limit stops the batch without losing its completed playlists. Wait out
                    // the exact backoff Spotify asked for and continue the remaining reads instead
                    // of leaving them unchecked until the menu is opened again.
                    if (outcome == null || !outcome.Stopped) break;
                    if (!ShouldWaitOutMembershipRateLimit(IsUiSuppressed, _spotify.IsConnected,
                            _spotify.ReconnectRequired, _spotify.IsRateLimited))
                    {
                        break;
                    }
                    if (accountEpoch != GetAccountCacheEpoch() ||
                        membershipEpoch != _membership.GetEpoch())
                    {
                        break;
                    }

                    // Wake periodically instead of sleeping for the full Retry-After so a
                    // disconnect, account change or shutdown cancels the wait promptly.
                    bool aborted = false;
                    while (_spotify.IsRateLimited)
                    {
                        TimeSpan slice = _spotify.RateLimitRemaining;
                        if (slice <= TimeSpan.Zero) slice = TimeSpan.FromMilliseconds(250);
                        if (slice > TimeSpan.FromSeconds(1)) slice = TimeSpan.FromSeconds(1);
                        await Task.Delay(slice);
                        if (IsUiSuppressed || !_spotify.IsConnected || _spotify.ReconnectRequired ||
                            accountEpoch != GetAccountCacheEpoch() ||
                            membershipEpoch != _membership.GetEpoch() ||
                            !CanReadPlaylistMembership(_spotify.IsConnected, _spotify.CanManagePlaylists))
                        {
                            aborted = true;
                            break;
                        }
                    }
                    if (aborted) break;
                }
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Refreshing the playlist membership failed");
            }
            finally
            {
                _membershipLoading = false;
                if (dirty)
                {
                    // One write per batch instead of one per playlist, off the UI thread. The
                    // cache serializes writes, so a click that saves while this flush runs cannot
                    // be overwritten by an older snapshot.
                    await Task.Run(() => _membership.Save());
                }
                if (outcome != null && (outcome.Failed > 0 || outcome.Incomplete > 0))
                {
                    Log.Warning(
                        "Playlist membership scan left {Failed} failed and {Incomplete} truncated reads unknown",
                        outcome.Failed, outcome.Incomplete);
                }
                if (_membershipRefreshPending && !IsUiSuppressed && !ShouldStopMembershipScan() &&
                    CanReadPlaylistMembership(_spotify.IsConnected, _spotify.CanManagePlaylists))
                {
                    _membershipRefreshPending = false;
                    ObserveBackground(RefreshMembershipAsync(_playlists.Snapshot()), "refreshing playlist membership");
                }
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

        // A non-null full listing is authoritative: it prunes old entries, including when the
        // account legitimately has no editable playlists (an empty list still prunes). A failed or
        // truncated listing returns null and must never prune the membership index. A corrupt local
        // playlist cache also never reaches this path (the startup prune was removed in 003).
        internal static bool ShouldPruneMembershipFromPlaylists(IReadOnlyList<PlaylistInfo> fetchedPlaylists)
        {
            return fetchedPlaylists != null;
        }

        // A checked playlist menu item removes the current track; an unchecked one adds it. The
        // click carries the state the menu showed, so a background scan cannot invert the user's
        // intent, and membership is resolved first instead of adding against an unknown state.
        private async void TogglePlaylistMembership(PlaylistChoice choice)
        {
            if (choice == null || choice.Playlist == null || IsUiSuppressed) return;
            PlaylistInfo playlist = choice.Playlist;
            TrackInfo info = _lastInfo;
            if (info == null || !info.HasSession) return;
            if (!CanUseLibraryActions(info))
            {
                Log.Information("Ignoring a playlist request for a non-actionable item ({Kind})", info.ItemKind);
                return;
            }
            if (!CanReadPlaylistMembership(_spotify.IsConnected, _spotify.CanManagePlaylists))
            {
                Log.Information("Ignoring a playlist action without a connected account with playlist permissions");
                return;
            }
            if (string.IsNullOrEmpty(playlist.Id)) return;
            long accountEpoch = GetAccountCacheEpoch();
            long membershipEpoch = _membership.GetEpoch();
            // The epoch is part of the in-flight key: an action for the previous account must not
            // block the same playlist id on the new account, and its finally must not remove the
            // new account's guard.
            string actionKey = accountEpoch + "|" + playlist.Id;
            if (!_playlistActions.Add(actionKey)) return;
            try
            {
                string trackId = await _spotify.FindTrackIdAsync(info);
                if (IsUiSuppressed) return;
                if (accountEpoch != GetAccountCacheEpoch() ||
                    membershipEpoch != _membership.GetEpoch() ||
                    !CanReadPlaylistMembership(_spotify.IsConnected, _spotify.CanManagePlaylists))
                {
                    Log.Information("Discarding a playlist action for a previous account or connection");
                    return;
                }
                if (string.IsNullOrEmpty(trackId))
                {
                    ShowBalloon("Now Playing", "Couldn't find this song on Spotify.", ToolTipIcon.Warning);
                    return;
                }
                if (!IsStillCurrent(info)) return;

                PlaylistInfo listed = FindListedPlaylist(playlist.Id) ?? playlist;
                PlaylistMembershipState current =
                    _membership.GetState(listed.Id, listed.SnapshotId, trackId);
                PlaylistToggleAction action = PlaylistTogglePolicy.Decide(choice.State, current);

                if (action == PlaylistToggleAction.Resolve)
                {
                    // The clicked item was unknown (or became unknown before the click arrived).
                    // Read that playlist first; never issue an add against unknown membership.
                    await ResolvePlaylistMembershipAsync(listed);
                    return;
                }
                if (action == PlaylistToggleAction.None)
                {
                    // A scan learned the track is already there after the menu was drawn; do not
                    // add a duplicate. Refresh the menu so it shows the check the user now has.
                    Log.Information("Playlist {Playlist} already contains the current track; not adding a duplicate",
                        playlist.Name);
                    UpdateMembershipState(_lastInfo);
                    return;
                }

                bool remove = action == PlaylistToggleAction.Remove;
                PlaylistMutationResult result = remove
                    ? await _spotify.RemoveTrackFromPlaylistAsync(playlist.Id, trackId)
                    : await _spotify.AddTrackToPlaylistAsync(playlist.Id, trackId);
                if (IsUiSuppressed) return;
                if (accountEpoch != GetAccountCacheEpoch() ||
                    membershipEpoch != _membership.GetEpoch() ||
                    !CanReadPlaylistMembership(_spotify.IsConnected, _spotify.CanManagePlaylists))
                {
                    // The account changed while the add/remove was in flight. Do not write the
                    // old account's result into the cleared/new membership or playlist cache.
                    Log.Information("Discarding a playlist action result for a previous account or connection");
                    return;
                }

                if (result.Outcome == SpotifyActionOutcome.Accepted)
                {
                    if (remove)
                    {
                        _membership.RemoveTrack(playlist.Id, trackId, result.SnapshotId);
                        Log.Information("Removed {Title} from the playlist {Playlist}",
                            info.Title, playlist.Name);
                    }
                    else
                    {
                        _membership.AddTrack(playlist.Id, trackId, result.SnapshotId);
                        Log.Information("Added {Title} to the playlist {Playlist}",
                            info.Title, playlist.Name);
                    }

                    // Keep the playlist list coherent with the snapshot Spotify just reported;
                    // without one, the snapshot is cleared so the next menu open refreshes the
                    // list instead of trusting stale presentation state.
                    _playlists.UpdateSnapshot(playlist.Id, result.SnapshotId);
                    UpdateMembershipState(_lastInfo);
                }
                else
                {
                    ShowActionFailure(result.Outcome);
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Changing the playlist membership failed");
                if (!IsUiSuppressed && accountEpoch == GetAccountCacheEpoch())
                {
                    ShowBalloon("Spotify", "Could not change the playlist.", ToolTipIcon.Warning);
                }
            }
            finally
            {
                // A rapid second click on the same playlist must not issue a second add (or
                // remove) while the first request is still in flight.
                _playlistActions.Remove(actionKey);
            }
        }

        private PlaylistInfo FindListedPlaylist(string playlistId)
        {
            if (string.IsNullOrEmpty(playlistId)) return null;
            foreach (PlaylistInfo playlist in _playlists.Snapshot())
            {
                if (playlist != null && string.Equals(playlist.Id, playlistId, StringComparison.Ordinal))
                {
                    return playlist;
                }
            }
            return null;
        }

        // Reads one playlist and applies the result under the same generation guard as the batch
        // scan. Used when a click arrives with unknown membership instead of issuing a blind add.
        private async Task ResolvePlaylistMembershipAsync(PlaylistInfo playlist)
        {
            if (playlist == null || string.IsNullOrEmpty(playlist.Id) || IsUiSuppressed) return;
            if (!CanReadPlaylistMembership(_spotify.IsConnected, _spotify.CanManagePlaylists)) return;
            if (_membershipLoading)
            {
                // A batch scan is already reading playlists; do not compete for the rate limit.
                // One more batch will run when it finishes and bring the list up to date.
                _membershipRefreshPending = true;
                return;
            }

            long accountEpoch = GetAccountCacheEpoch();
            long membershipEpoch = _membership.GetEpoch();
            _membershipLoading = true;
            try
            {
                long generation = _membership.GetGeneration(playlist.Id);
                PlaylistTrackIdsResult read =
                    await _spotify.GetPlaylistTrackIdsAsync(playlist.Id);
                if (IsUiSuppressed || read == null) return;
                if (accountEpoch != GetAccountCacheEpoch() ||
                    membershipEpoch != _membership.GetEpoch() ||
                    !CanReadPlaylistMembership(_spotify.IsConnected, _spotify.CanManagePlaylists))
                {
                    Log.Information("Discarding a playlist membership read for a previous account or connection");
                    return;
                }
                if (!read.Complete)
                {
                    // A truncated/capped read must not mark membership known-complete; leave the
                    // playlist unknown for a later full read.
                    return;
                }
                if (_membership.Update(playlist.Id, playlist.SnapshotId, read.TrackIds, generation,
                        membershipEpoch))
                {
                    UpdateMembershipState(_lastInfo);
                }
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Refreshing one playlist's membership failed");
            }
            finally
            {
                _membershipLoading = false;
            }
        }

        internal sealed class MembershipScanResult
        {
            public int Attempted { get; set; }
            public int Applied { get; set; }
            public int Failed { get; set; }
            public int Incomplete { get; set; }
            public int Throttled { get; set; }
            public bool Stopped { get; set; }
            public bool Dirty { get; set; }
        }

        // True when a membership batch must stop instead of walking the rest of the playlist list:
        // the UI is going away, the account disconnected/requires reconnect, or a rate limit/token
        // backoff is active. Exposed for tests; the production batch uses it before and after every
        // read.
        internal static bool ShouldStopMembershipScan(bool uiSuppressed, bool isConnected,
            bool reconnectRequired, bool isRateLimited)
        {
            return uiSuppressed || !isConnected || reconnectRequired || isRateLimited;
        }

        private bool ShouldStopMembershipScan()
        {
            return ShouldStopMembershipScan(IsUiSuppressed, _spotify.IsConnected, _spotify.ReconnectRequired,
                _spotify.IsRateLimited);
        }

        // A rate limit is a temporary pause, not a reason to drop the rest of the membership
        // batch. UI teardown, a disconnect or a reconnect requirement still ends the scan.
        internal static bool ShouldWaitOutMembershipRateLimit(bool uiSuppressed, bool isConnected,
            bool reconnectRequired, bool isRateLimited)
        {
            return !uiSuppressed && isConnected && !reconnectRequired && isRateLimited;
        }

        // Testable batch loop for playlist membership reads. Every attempted read (successful,
        // failed or truncated) is followed by MembershipReadDelay before the next pending read,
        // unless the batch stops early (UI suppressed, auth/reconnect/rate-limit) or reaches the
        // playlist cap. Null and incomplete results never call applyRead, so partial data cannot
        // mark membership complete; stopRequested is checked after each read so an auth/rate-limit
        // discovery short-circuits the rest of the batch instead of issuing more requests.
        internal static async Task<MembershipScanResult> RunMembershipScanAsync(
            IReadOnlyList<PlaylistInfo> playlists,
            int maxPlaylists,
            Func<PlaylistInfo, bool> hasCompleteData,
            Func<PlaylistInfo, long> getGeneration,
            Func<PlaylistInfo, Task<PlaylistTrackIdsResult>> readPlaylist,
            Func<PlaylistInfo, long, PlaylistTrackIdsResult, bool> applyRead,
            Func<bool> stopRequested,
            Func<TimeSpan, Task> delayAsync)
        {
            var result = new MembershipScanResult();
            if (playlists == null || maxPlaylists <= 0) return result;

            for (int i = 0; i < playlists.Count; i++)
            {
                PlaylistInfo playlist = playlists[i];
                if (playlist == null || string.IsNullOrEmpty(playlist.Id)) continue;
                if (stopRequested != null && stopRequested())
                {
                    result.Stopped = true;
                    break;
                }
                if (hasCompleteData(playlist)) continue;
                if (result.Attempted >= maxPlaylists) break;

                result.Attempted++;
                long generation = getGeneration(playlist);
                PlaylistTrackIdsResult read = await readPlaylist(playlist);

                if (read == null)
                {
                    result.Failed++;
                }
                else if (!read.Complete)
                {
                    result.Incomplete++;
                }

                // Re-check after the await: this read may have discovered an auth failure or a
                // rate limit, in which case the rest of the batch must not be attempted and a
                // complete result is not applied during teardown/backoff.
                if (stopRequested != null && stopRequested())
                {
                    result.Stopped = true;
                    break;
                }

                if (read != null && read.Complete && applyRead(playlist, generation, read))
                {
                    result.Applied++;
                    result.Dirty = true;
                }

                if (result.Attempted >= maxPlaylists) break;
                if (!HasPendingMembershipRead(playlists, i + 1, hasCompleteData)) break;
                if (delayAsync != null)
                {
                    await delayAsync(MembershipReadDelay);
                    result.Throttled++;
                }
            }

            return result;
        }

        private static bool HasPendingMembershipRead(IReadOnlyList<PlaylistInfo> playlists, int startIndex,
            Func<PlaylistInfo, bool> hasCompleteData)
        {
            for (int i = startIndex; i < playlists.Count; i++)
            {
                PlaylistInfo playlist = playlists[i];
                if (playlist == null || string.IsNullOrEmpty(playlist.Id)) continue;
                if (!hasCompleteData(playlist)) return true;
            }
            return false;
        }

        private bool IsStillCurrent(TrackInfo info)
        {
            return _lastInfo != null &&
                   string.Equals(_lastInfo.Key, info.Key, StringComparison.Ordinal) &&
                   string.Equals(_lastInfo.Source ?? string.Empty, info.Source ?? string.Empty,
                       StringComparison.Ordinal);
        }

        private void ShowActionFailure(SpotifyActionOutcome outcome)
        {
            if (IsUiSuppressed) return;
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

            ShowBalloon("Spotify", message, ToolTipIcon.Warning);
        }

        private void ShowBalloon(string title, string text, ToolTipIcon icon)
        {
            if (IsUiSuppressed || _notifyIcon == null) return;
            _notifyIcon.BalloonTipTitle = title;
            _notifyIcon.BalloonTipText = text;
            _notifyIcon.BalloonTipIcon = icon;
            _notifyIcon.ShowBalloonTip(4000);
        }

        private void OpenSpotify()
        {
            if (IsUiSuppressed) return;
            try
            {
                Process.Start(new ProcessStartInfo("spotify:") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Could not open Spotify");
                MessageBox.Show("Could not open Spotify.\n\n" + ex.Message,
                    "Now Playing", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void OpenSettings()
        {
            if (_settingsOpen || IsUiSuppressed) return;
            _settingsOpen = true;
            UpdateModalSuppression();
            try
            {
                var settings = new SettingsForm(_config, _spotify, SettingsChanged,
                    delegate(int value)
                    {
                        if (!IsUiSuppressed) _form.SetOpacity(value);
                    });
                _settingsDialog = settings;
                using (settings)
                {
                    settings.ShowDialog();
                }
            }
            catch (Exception ex)
            {
                if (IsUiSuppressed)
                {
                    Log.Warning(ex, "Settings dialog ended during shutdown");
                    return;
                }
                Log.Error(ex, "Settings dialog failed");
                MessageBox.Show("Could not open settings.\n\n" + ex.Message,
                    "Now Playing", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                _settingsDialog = null;
                _settingsOpen = false;
                if (!IsUiSuppressed)
                {
                    UpdateModalSuppression();
                    _yearLookup.Enabled = _config.LookUpReleaseYear;
                    _trayIconKey = null;
                    UpdateTray(_lastInfo);
                    BeginPoll();
                }
            }
        }

        private void ShowAbout()
        {
            if (_aboutOpen || IsUiSuppressed) return;
            _aboutOpen = true;
            UpdateModalSuppression();
            try
            {
                var about = new AboutForm();
                _aboutDialog = about;
                using (about)
                {
                    about.ShowDialog();
                }
            }
            catch (Exception ex)
            {
                if (IsUiSuppressed)
                {
                    Log.Warning(ex, "About dialog ended during shutdown");
                    return;
                }
                Log.Error(ex, "About dialog failed");
                MessageBox.Show("Could not open the about dialog.\n\n" + ex.Message,
                    "Now Playing", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                _aboutDialog = null;
                _aboutOpen = false;
                UpdateModalSuppression();
            }
        }

        // Settings and About both suppress card activation while open so a tray double-click
        // cannot steal focus from the modal dialog. Nested dialogs keep suppression until the
        // last one closes.
        private void UpdateModalSuppression()
        {
            if (IsUiSuppressed) return;
            _form.SuppressHide = ShouldSuppressCard(_settingsOpen, _aboutOpen);
        }

        private void SettingsChanged()
        {
            if (IsUiSuppressed) return;
            _yearLookup.Enabled = _config.LookUpReleaseYear;
            _form.SetOpacity(_config.Opacity);
            // Editing settings/source is not an account or connection change: keep the current
            // account's playlist/membership caches.
            RunConnectionSync(clearAccountCaches: false);
        }

        // SpotifyClient raises ConnectionChanged synchronously on the thread that changed the state
        // (login, Disconnect(), a background token auth failure or a refresh scope change), and the
        // Settings dialog may already be disposed. Marshal to the UI thread, coalesce queued
        // background notifications into one run, and never re-enter the sync routine.
        private void OnSpotifyConnectionChanged(object sender, EventArgs e)
        {
            if (IsUiSuppressed) return;
            if (_form.InvokeRequired)
            {
                QueueConnectionSync();
                return;
            }
            RunConnectionSync(clearAccountCaches: true);
        }

        private void QueueConnectionSync()
        {
            if (IsUiSuppressed) return;
            if (System.Threading.Interlocked.CompareExchange(ref _connectionSyncQueued, 1, 0) != 0) return;
            try
            {
                if (IsUiSuppressed)
                {
                    System.Threading.Interlocked.Exchange(ref _connectionSyncQueued, 0);
                    return;
                }
                _form.BeginInvoke(new Action(delegate
                {
                    System.Threading.Interlocked.Exchange(ref _connectionSyncQueued, 0);
                    if (IsUiSuppressed) return;
                    RunConnectionSync(clearAccountCaches: true);
                }));
                _dispatchWarnings.ResetCategory("connection sync");
            }
            catch (InvalidOperationException) when (IsUiSuppressed)
            {
                System.Threading.Interlocked.Exchange(ref _connectionSyncQueued, 0);
            }
            catch (Exception ex)
            {
                System.Threading.Interlocked.Exchange(ref _connectionSyncQueued, 0);
                _dispatchWarnings.Warn("connection sync", "Could not dispatch Spotify connection sync", ex);
            }
        }

        // Runs on the UI thread from ConnectionChanged, a queued background notification, or a
        // Settings close/source change. A change raised while the sync is running is applied once
        // more afterwards instead of recursing into it.
        private void RunConnectionSync(bool clearAccountCaches)
        {
            if (IsUiSuppressed) return;
            if (_applyingConnectionChange)
            {
                _connectionSyncPending = true;
                _connectionSyncClearCachesPending |= clearAccountCaches;
                return;
            }
            _applyingConnectionChange = true;
            bool pendingClear = clearAccountCaches;
            try
            {
                do
                {
                    _connectionSyncPending = false;
                    bool clear = pendingClear || _connectionSyncClearCachesPending;
                    pendingClear = false;
                    _connectionSyncClearCachesPending = false;
                    try
                    {
                        ApplyConnectionChange(clear);
                    }
                    catch (Exception ex)
                    {
                        Log.Error(ex, "Could not apply a Spotify connection change");
                    }
                } while (_connectionSyncPending && !IsUiSuppressed);
            }
            finally
            {
                _applyingConnectionChange = false;
                _connectionSyncClearCachesPending = false;
            }
        }

        // Resyncs the session from the client's actual state. Shared by the ConnectionChanged hook
        // (including a login that completes after Settings closed) and Settings close/source edits.
        private void ApplyConnectionChange(bool clearAccountCaches)
        {
            if (IsUiSuppressed) return;
            _apiRetryUtc = DateTime.MinValue;
            _resolveFailedKey = null;
            _resolveRetryUtc = DateTime.MinValue;
            _resolveFailures = 0;
            // A connection/auth transition (or a Settings resync) invalidates every in-flight
            // like check/toggle generation and clears the old cached state. An in-flight toggle
            // still owns the busy flag until it completes, but its result is rejected as stale.
            InvalidateLikeForResync();

            var effects = new ConnectionSyncEffects
            {
                SetUsingApi = delegate(bool useApi) { _wasUsingApi = useApi; },
                ResetPlaybackSession = ResetPlaybackSession,
                ClearAccountCaches = ClearAccountScopedCaches,
                UpdateLibraryState = UpdateLibraryState,
                ClearLikeState = ClearLikeState,
                RecheckLikeState = delegate { RefreshLikeStateNow(_lastInfo); },
                RefreshMenu = RefreshMenuChecks,
                SetPollInterval = delegate(int interval)
                {
                    if (_timer != null) _timer.Interval = interval;
                },
                BeginPoll = BeginPoll
            };
            ApplyConnectionSync(_wasUsingApi, _spotify.IsConnected, _spotify.ReconnectRequired,
                _spotify.NeedsReconnect, _spotify.CanManageLibrary, _config.PreferredSource,
                _form.Visible, effects, clearAccountCaches);
        }

        private long GetAccountCacheEpoch()
        {
            return System.Threading.Interlocked.Read(ref _accountCacheEpoch);
        }

        // A connection event (login/new account, successful Disconnect, auth failure requiring
        // reconnect, or a scope change) makes the playlist/membership caches account-scoped data
        // that must not leak to the next connection. Clear memory and disk, advance the epoch so
        // in-flight reads/scans/actions from the old connection are discarded, and remove any
        // visible playlist state from the previous account.
        private void ClearAccountScopedCaches()
        {
            if (IsUiSuppressed) return;
            System.Threading.Interlocked.Increment(ref _accountCacheEpoch);
            _membershipRefreshPending = false;
            try
            {
                _playlists.Clear();
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Could not clear the cached playlist list");
            }
            try
            {
                _membership.Clear();
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Could not clear the cached playlist membership");
            }

            // A resolved local track id, a pending resolution/scan and retry state are tied to the
            // previous account's library data. Resolutions already in flight capture the epoch and
            // will not write these fields (or cache their id) after the clear.
            _resolvedTrackId = null;
            _resolvedTrackKey = null;
            _resolvedTrackSource = null;
            _resolvingTrackKey = null;
            _scanAfterResolveKey = null;
            _resolveFailedKey = null;
            _resolveRetryUtc = DateTime.MinValue;
            _resolveFailures = 0;
            _prefetchedForTrackKey = null;

            // Do not leave the previous account's playlist names or checks on screen.
            try
            {
                if (_form.PlaylistMenu != null && _form.PlaylistMenu.Visible)
                {
                    _form.PlaylistMenu.Close();
                }
                // Also drop the old menu items themselves, so the previous account's playlist
                // names are not left in the control even if closing the menu failed.
                _form.PopulatePlaylistMenu(null);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Could not close the playlist menu after an account change");
            }
            _form.SetPlaylistMembership(null);
        }

        // The effective source changed (connect, disconnect, auth failure or a Settings source
        // edit): stop showing the old source's frame and let the next poll fill in the new one.
        private void ResetPlaybackSession(bool useApi)
        {
            if (IsUiSuppressed) return;
            _lastEventPollUtc = DateTime.MinValue;
            _pollPending = false;
            _lastInfo = TrackInfo.Empty();
            _apiGapHeld = false;
            _prefetchedForTrackKey = null;
            _form.UpdateTrack(_lastInfo);
            _form.SetPlaylistMembership(null);
            UpdateTray(_lastInfo);
            Log.Information("Metadata source changed to: {Source}",
                useApi ? "Spotify Web API" : "Windows media session");
        }

        private void RefreshMenuChecks()
        {
            if (IsUiSuppressed) return;
            // Re-apply the card's library state so a non-track item or changed permission cannot
            // leave an enabled heart/plus behind when the tray menu opens.
            CardLibraryState library = PlanCardLibraryState(_spotify.IsConnected,
                _spotify.ReconnectRequired, _spotify.CanManageLibrary, _spotify.CanManagePlaylists);
            _form.SetLibraryState(library.Connected, library.CanLike, library.CanManagePlaylists);
            bool connected = _spotify.IsConnected;
            bool reconnectRequired = _spotify.ReconnectRequired;
            bool needsReconnect = _spotify.NeedsReconnect;
            _connectItem.Visible = ShouldShowTrayConnectItem(connected, reconnectRequired, needsReconnect);
            _connectItem.Text = TrayConnectItemText(reconnectRequired, needsReconnect);
            _pinItem.Checked = _form.Pinned;
            _artItem.Checked = _config.UseAlbumArtTrayIcon;
            _startupItem.Checked = StartupManager.IsEnabled();
        }

        private void DisplaySettingsChanged(object sender, EventArgs e)
        {
            if (IsUiSuppressed) return;
            _form.RevalidateDisplayBounds();
            _form.EnsureTopMost();
        }

        // The tray Exit item runs inside a context-menu item handler. Defer cleanup until that
        // handler unwinds so disposing the menu and notify icon cannot happen inside their own
        // click path. The posted delegate runs on the UI thread, including while a modal dialog's
        // nested message loop is active.
        private void RequestExit()
        {
            if (_disposed || _shutdownGate.HasEntered) return;
            try
            {
                if (_form != null && !_form.IsDisposed && _form.IsHandleCreated)
                {
                    _form.BeginInvoke(new Action(ExitApp));
                    return;
                }
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Could not defer the exit request; exiting now");
            }
            ExitApp();
        }

        // Shared by the tray Exit command and Dispose(bool). Cleanup steps are attempted in order
        // with per-step isolation, so a failure in one resource cannot leave the process without a
        // tray icon or skip Application.Exit. Application.Exit runs only after the state is settled.
        private void ExitApp()
        {
            try
            {
                RunCleanup();
            }
            catch (Exception ex)
            {
                try
                {
                    Log.Error(ex, "Error while shutting down");
                }
                catch
                {
                }
            }
            finally
            {
                // Never leave a failed cleanup path behind a missing tray icon/card: attempt every
                // step (isolated above) and exit only after that attempt has finished.
                Application.Exit();
            }
        }

        private void RunCleanup()
        {
            if (!_shutdownGate.TryEnter()) return;
            _disposed = true;
            Log.Information("Shutting down the tray application");
            var steps = new Dictionary<string, Action>(StringComparer.Ordinal)
            {
                { "suppress-settings-dialog", SuppressSettingsDialogForShutdown },
                { "close-settings-dialog", CloseSettingsDialogForShutdown },
                { "close-about-dialog", CloseAboutDialogForShutdown },
                { "stop-timer", StopTimerForShutdown },
                { "cancel-year-lookup", CancelYearLookup },
                { "unsubscribe-events", UnsubscribeEventsForShutdown },
                { "hide-notify-icon", HideNotifyIconForShutdown },
                { "dispose-notify-icon", DisposeNotifyIconForShutdown },
                { "save-position", SavePositionForShutdown },
                { "dispose-form", DisposeFormForShutdown },
                { "dispose-tray-menu", DisposeTrayMenuForShutdown },
                { "dispose-spotify-client", DisposeSpotifyClientForShutdown },
                { "dispose-year-lookup", DisposeYearLookupForShutdown },
                { "dispose-timer", DisposeTimerForShutdown },
                { "dispose-tray-icons", DisposeTrayIconsForShutdown },
                { "flush-caches", FlushCachesForShutdown }
            };
            RunCleanupSteps(ShutdownStepOrder, steps,
                delegate(string step, Exception ex)
                {
                    Log.Error(ex, "Shutdown step {Step} failed", step);
                });
        }

        private void SuppressSettingsDialogForShutdown()
        {
            SettingsForm settings = _settingsDialog;
            if (settings != null) settings.PrepareForShutdown();
        }

        private void CloseSettingsDialogForShutdown()
        {
            SettingsForm settings = _settingsDialog;
            if (settings != null && !settings.IsDisposed) settings.Close();
        }

        private void CloseAboutDialogForShutdown()
        {
            AboutForm about = _aboutDialog;
            if (about != null && !about.IsDisposed) about.Close();
        }

        private void StopTimerForShutdown()
        {
            Timer timer = _timer;
            if (timer == null) return;
            timer.Stop();
            timer.Tick -= OnTimerTick;
        }

        private void UnsubscribeEventsForShutdown()
        {
            TryUnsubscribe("display settings", delegate
            {
                Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= DisplaySettingsChanged;
            });
            if (_spotify != null)
            {
                TryUnsubscribe("Spotify connection", delegate
                {
                    _spotify.ConnectionChanged -= OnSpotifyConnectionChanged;
                });
            }
            if (_reader != null)
            {
                TryUnsubscribe("media session", delegate { _reader.Changed -= OnReaderChanged; });
            }
            if (_form != null)
            {
                TryUnsubscribe("card events", DetachFormEvents);
            }
            if (_notifyIcon != null)
            {
                TryUnsubscribe("notify icon", delegate
                {
                    _notifyIcon.MouseClick -= NotifyMouseClick;
                    _notifyIcon.DoubleClick -= NotifyMouseDoubleClick;
                });
            }
            if (_menu != null)
            {
                TryUnsubscribe("tray menu", delegate { _menu.Opening -= OnMenuOpening; });
            }
            if (_timer != null)
            {
                TryUnsubscribe("timer", delegate { _timer.Tick -= OnTimerTick; });
            }
        }

        private static void TryUnsubscribe(string name, Action remove)
        {
            try
            {
                remove();
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Could not unsubscribe {Handler} during shutdown", name);
            }
        }

        private void DetachFormEvents()
        {
            NowPlayingForm form = _form;
            if (form == null) return;
            form.PreviousRequested -= OnPreviousRequested;
            form.PlayPauseRequested -= OnPlayPauseRequested;
            form.NextRequested -= OnNextRequested;
            form.LikeRequested -= OnLikeRequested;
            form.PlaylistsRequested -= OnPlaylistsRequested;
            form.PlaylistsRefreshRequested -= OnPlaylistsRefreshRequested;
            form.PlaylistChosen -= OnPlaylistChosen;
            form.VisibilityChanged -= OnFormVisibilityChanged;
        }

        private void HideNotifyIconForShutdown()
        {
            NotifyIcon notify = _notifyIcon;
            if (notify != null) notify.Visible = false;
        }

        private void DisposeNotifyIconForShutdown()
        {
            NotifyIcon notify = _notifyIcon;
            if (notify != null) notify.Dispose();
        }

        private void SavePositionForShutdown()
        {
            NowPlayingForm form = _form;
            if (form != null && !form.IsDisposed) form.SavePosition();
        }

        private void DisposeFormForShutdown()
        {
            // NowPlayingForm.Dispose owns the card's ToolTip, playlist menu, progress timer and
            // cover; the tray ContextMenuStrip is separate and disposed in the next step.
            NowPlayingForm form = _form;
            if (form != null && !form.IsDisposed) form.Dispose();
        }

        private void DisposeTrayMenuForShutdown()
        {
            ContextMenuStrip menu = _menu;
            if (menu == null || menu.IsDisposed) return;
            try
            {
                if (menu.Visible) menu.Close();
            }
            finally
            {
                menu.Dispose();
            }
        }

        private void DisposeSpotifyClientForShutdown()
        {
            SpotifyClient spotify = _spotify;
            if (spotify != null) spotify.Dispose();
        }

        private void DisposeYearLookupForShutdown()
        {
            ReleaseYearLookup lookup = _yearLookup;
            if (lookup != null) lookup.Dispose();
        }

        private void DisposeTimerForShutdown()
        {
            Timer timer = _timer;
            if (timer != null) timer.Dispose();
        }

        private void DisposeTrayIconsForShutdown()
        {
            Icon current = _currentTrayIcon;
            Icon def = _defaultIcon;
            try
            {
                if (current != null && current != def) current.Dispose();
            }
            finally
            {
                try
                {
                    if (def != null) def.Dispose();
                }
                finally
                {
                    _currentTrayIcon = null;
                }
            }
        }

        // Last shutdown step, after all UI, tray and client activity has stopped: persist in-memory
        // recency (and any other dirty MediaCache state) that hits do not write on every poll.
        // RunCleanupSteps isolates a flush failure so it cannot skip the rest of shutdown or exit.
        private void FlushCachesForShutdown()
        {
            FlushMediaCacheForShutdown(_cache);
        }

        // Kept as a pure helper so the exit flush hook can be tested without a tray icon/message loop.
        internal static void FlushMediaCacheForShutdown(MediaCache cache)
        {
            if (cache != null) cache.Flush();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                try
                {
                    RunCleanup();
                }
                catch (Exception ex)
                {
                    try
                    {
                        Log.Error(ex, "Error while disposing the tray application");
                    }
                    catch
                    {
                    }
                }
            }
            base.Dispose(disposing);
        }
    }
}
