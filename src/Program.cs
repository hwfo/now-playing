using System;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using Serilog;

namespace NowPlaying
{
    internal enum StartupMode
    {
        Tray,
        Preview,
        Compare,
        SettingsPreview,
        AboutPreview
    }

    // Parsed command line. Kept pure and side-effect free so argument handling can be tested
    // without the mutex, events, config, cache or any window.
    internal sealed class StartupOptions
    {
        public StartupOptions(StartupMode mode, string outputPath, bool sample, bool lookupYear,
            bool forcePlaying, bool useApi, bool show, bool settings)
        {
            Mode = mode;
            OutputPath = outputPath;
            Sample = sample;
            LookupYear = lookupYear;
            ForcePlaying = forcePlaying;
            UseApi = useApi;
            Show = show;
            Settings = settings;
        }

        public StartupMode Mode { get; }
        public string OutputPath { get; }
        public bool Sample { get; }
        public bool LookupYear { get; }
        public bool ForcePlaying { get; }
        public bool UseApi { get; }
        public bool Show { get; }
        public bool Settings { get; }

        public bool IsDiagnostic
        {
            get { return Mode != StartupMode.Tray; }
        }

        public string DiagnosticFlag
        {
            get
            {
                switch (Mode)
                {
                    case StartupMode.Preview: return "--preview";
                    case StartupMode.Compare: return "--compare";
                    case StartupMode.SettingsPreview: return "--settings-preview";
                    case StartupMode.AboutPreview: return "--about-preview";
                    default: return string.Empty;
                }
            }
        }
    }

    internal enum SecondInstanceAction
    {
        ExitSignaled,
        BecomePrimary,
        Retry,
        GiveUp
    }

    internal static class SecondInstancePolicy
    {
        // Up to 50 retries after the first attempt, 100 ms apart: about 5 s after which a launch
        // that cannot reach the running instance gives up with a clear message instead of
        // silently doing nothing (the old code gave up after 1.5 s with no message).
        internal const int RetryDelayMs = 100;
        internal const int MaxRetries = 50;
        // Once a signal is delivered, give a first instance that is shutting down this long to
        // release the lock; if it does, this process takes over instead of vanishing.
        internal const int SignalTakeoverGraceMs = 1500;

        internal static int RetryWindowMs
        {
            get { return RetryDelayMs * MaxRetries; }
        }

        // Decides what to do after one attempt. We first ask the running tray app to show the
        // card or open Settings; when its events are gone (it is exiting, or a diagnostic holds
        // the lock) we try to acquire the mutex and take over. Failed attempts retry within the
        // budget and then give up with a logged reason, never silently.
        internal static SecondInstanceAction PlanAttempt(bool signalDelivered, bool mutexAcquired,
            int retriesRemaining)
        {
            if (mutexAcquired) return SecondInstanceAction.BecomePrimary;
            if (signalDelivered) return SecondInstanceAction.ExitSignaled;
            return retriesRemaining > 0 ? SecondInstanceAction.Retry : SecondInstanceAction.GiveUp;
        }

        // A launch that could not signal the running instance still meant "show the card" (a
        // plain second launch) or "open Settings" (--settings). Taking over as the running
        // instance must preserve that intent, or the launch would silently stay in the tray.
        internal static bool ShowOnStartAfterTakeover(bool showRequested, bool settingsRequested)
        {
            if (settingsRequested) return showRequested;
            return true;
        }
    }

    internal static class Program
    {
        private const string MutexName = @"Local\NowPlaying.SingleInstance";
        private const string ShowEventName = @"Local\NowPlaying.Show";
        private const string SettingsEventName = @"Local\NowPlaying.Settings";

        internal const int ExitCodeSuccess = 0;
        internal const int ExitCodeInstanceBusy = 2;

        private const int ListenerJoinTimeoutMs = 5000;

        // Read by the listener thread; written before it starts and cleared after it is joined.
        internal static volatile TrayAppContext Context;

        [STAThread]
        private static int Main(string[] args)
        {
            Logging.Initialize();
            UnhandledExceptionEventHandler domainHandler = (_, e) =>
                Log.Fatal(e.ExceptionObject as Exception, "Unhandled application exception");
            ThreadExceptionEventHandler uiHandler = (_, e) =>
                Log.Fatal(e.Exception, "Unhandled UI exception");
            try
            {
                AppDomain.CurrentDomain.UnhandledException += domainHandler;
                Application.ThreadException += uiHandler;
                return RunWithFatalLogging(() => MainCore(args), Log.Logger);
            }
            finally
            {
                Application.ThreadException -= uiHandler;
                AppDomain.CurrentDomain.UnhandledException -= domainHandler;
                Logging.Shutdown();
            }
        }

        internal static int RunWithFatalLogging(Func<int> run, ILogger logger)
        {
            try
            {
                return run();
            }
            catch (Exception ex)
            {
                logger.Fatal(ex, "Now Playing startup, diagnostic or message loop terminated");
                throw;
            }
        }

        private static int MainCore(string[] args)
        {
            StartupOptions options = ParseArguments(args, AppContext.BaseDirectory);

            // The diagnostic modes stay in the build and use the same single-instance mutex as the
            // tray app. They construct SpotifyClient/MediaCache and can refresh tokens, save config
            // and write the cache index (and a corrupt config produces a backup), so serializing
            // them with the tray app and with each other is simpler and safer than trying to keep
            // a separate read-only mode in sync with every write path. A diagnostic started while
            // the tray app or another diagnostic holds the mutex exits with a clear message before
            // loading any config, token, cache or UI.
            if (options.IsDiagnostic)
            {
                return RunDiagnostic(options);
            }

            using (var instance = new SingleInstanceLock(MutexName, out bool createdNew))
            {
                if (createdNew)
                {
                    return RunPrimary(options, takeover: false);
                }

                return ActivateExistingOrTakeOver(instance, options);
            }
        }

        // Parses the command line explicitly. Diagnostic modes keep the precedence the old
        // if-chain had: preview, then compare, then settings-preview, then about-preview. A mode's
        // optional output path is only the token immediately after that mode and only when it does
        // not start with "--", so "--preview --sample" uses the default preview path instead of
        // creating a file named "--sample". Every other flag is order-insensitive.
        internal static StartupOptions ParseArguments(string[] args, string baseDirectory)
        {
            string[] tokens = args ?? Array.Empty<string>();
            string root = string.IsNullOrEmpty(baseDirectory) ? AppContext.BaseDirectory : baseDirectory;

            bool sample = HasFlag(tokens, "--sample");
            bool lookupYear = HasFlag(tokens, "--year");
            bool forcePlaying = HasFlag(tokens, "--playing");
            bool useApi = HasFlag(tokens, "--api");
            bool show = HasFlag(tokens, "--show");
            bool settings = HasFlag(tokens, "--settings");

            int preview = Array.IndexOf(tokens, "--preview");
            if (preview >= 0)
            {
                return new StartupOptions(StartupMode.Preview,
                    PathAfterMode(tokens, preview, Path.Combine(root, "preview.png")),
                    sample, lookupYear, forcePlaying, useApi, show, settings);
            }

            int compare = Array.IndexOf(tokens, "--compare");
            if (compare >= 0)
            {
                return new StartupOptions(StartupMode.Compare,
                    PathAfterMode(tokens, compare, Path.Combine(root, "compare.txt")),
                    sample, lookupYear, forcePlaying, useApi, show, settings);
            }

            int settingsPreview = Array.IndexOf(tokens, "--settings-preview");
            if (settingsPreview >= 0)
            {
                return new StartupOptions(StartupMode.SettingsPreview,
                    PathAfterMode(tokens, settingsPreview, Path.Combine(root, "settings.png")),
                    sample, lookupYear, forcePlaying, useApi, show, settings);
            }

            int aboutPreview = Array.IndexOf(tokens, "--about-preview");
            if (aboutPreview >= 0)
            {
                return new StartupOptions(StartupMode.AboutPreview,
                    PathAfterMode(tokens, aboutPreview, Path.Combine(root, "about.png")),
                    sample, lookupYear, forcePlaying, useApi, show, settings);
            }

            return new StartupOptions(StartupMode.Tray, null, sample, lookupYear, forcePlaying,
                useApi, show, settings);
        }

        private static bool HasFlag(string[] args, string flag)
        {
            return Array.IndexOf(args, flag) >= 0;
        }

        // The first argument after a mode is its output path only when it is present and is not
        // another flag. An empty argument is treated as absent rather than as a path.
        private static string PathAfterMode(string[] args, int modeIndex, string defaultPath)
        {
            int pathIndex = modeIndex + 1;
            if (pathIndex >= args.Length) return defaultPath;
            string candidate = args[pathIndex];
            if (string.IsNullOrWhiteSpace(candidate)) return defaultPath;
            if (candidate.StartsWith("--", StringComparison.Ordinal)) return defaultPath;
            return candidate;
        }

        private static int RunDiagnostic(StartupOptions options)
        {
            using (var instance = new SingleInstanceLock(MutexName, out bool createdNew))
            {
                if (!createdNew && !instance.TryAcquire(0))
                {
                    string message = "Now Playing is already running, so " + options.DiagnosticFlag +
                                     " was not started. Close the running Now Playing app or wait for " +
                                     "the other diagnostic command to finish, then try again.";
                    Log.Warning(message);
                    WriteError(message);
                    return ExitCodeInstanceBusy;
                }

                Log.Information("Running {Diagnostic} diagnostic (output: {OutputPath})",
                    options.DiagnosticFlag, options.OutputPath);
                switch (options.Mode)
                {
                    case StartupMode.Preview:
                        RenderPreview(options.OutputPath, options.Sample, options.LookupYear,
                            options.ForcePlaying, options.UseApi);
                        break;
                    case StartupMode.Compare:
                        WriteComparison(options.OutputPath);
                        break;
                    case StartupMode.SettingsPreview:
                        RenderSettingsPreview(options.OutputPath);
                        break;
                    case StartupMode.AboutPreview:
                        RenderAboutPreview(options.OutputPath);
                        break;
                    default:
                        break;
                }
                return ExitCodeSuccess;
            }
        }

        // Another process holds the mutex. Ask the running tray app to show the card or open
        // Settings. If its events are gone (it is exiting, or a diagnostic holds the mutex), try
        // to acquire the mutex and take over as the running instance instead of giving up
        // silently. Retries are bounded and the final failure is logged and reported.
        private static int ActivateExistingOrTakeOver(SingleInstanceLock instance, StartupOptions options)
        {
            int retriesRemaining = SecondInstancePolicy.MaxRetries;
            while (true)
            {
                bool signalDelivered = TrySignalExisting(options.Settings);
                // After a delivered signal the first instance may still be shutting down and exit
                // before it acts on the request. Waiting briefly for the mutex lets this process
                // take over instead of leaving the user with no running app.
                bool mutexAcquired = instance.TryAcquire(signalDelivered
                    ? SecondInstancePolicy.SignalTakeoverGraceMs
                    : 0);
                SecondInstanceAction action = SecondInstancePolicy.PlanAttempt(
                    signalDelivered, mutexAcquired, retriesRemaining);
                switch (action)
                {
                    case SecondInstanceAction.BecomePrimary:
                        Log.Information("The previous instance is exiting; taking over as the running instance");
                        return RunPrimary(options, takeover: true);
                    case SecondInstanceAction.ExitSignaled:
                        Log.Information("Asked the running instance to {Request}",
                            options.Settings ? "open Settings" : "show the card");
                        return ExitCodeSuccess;
                    case SecondInstanceAction.Retry:
                        retriesRemaining--;
                        Thread.Sleep(SecondInstancePolicy.RetryDelayMs);
                        break;
                    default:
                        return GiveUpSecondInstance();
                }
            }
        }

        // The mutex is held, but the running process never answered. Report it instead of
        // exiting silently. The message box is only used for a normal launch; diagnostics report
        // their conflict on stderr and in the log.
        private static int GiveUpSecondInstance()
        {
            string message = "Now Playing could not reach the running instance. Another Now Playing " +
                             "process (for example a diagnostic command) is holding the single-instance " +
                             "lock. Wait for it to finish, then try again.";
            Log.Warning("Could not activate the running instance after {WindowMs} ms; giving up. {Reason}",
                SecondInstancePolicy.RetryWindowMs, message);
            WriteError(message);
            try
            {
                MessageBox.Show(message, "Now Playing", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            catch (Exception ex)
            {
                try
                {
                    Log.Warning(ex, "Could not show the startup message");
                }
                catch
                {
                }
            }
            return ExitCodeInstanceBusy;
        }

        private static void WriteError(string message)
        {
            try
            {
                Console.Error.WriteLine(message);
            }
            catch (IOException ex)
            {
                Log.Warning(ex, "Could not write a diagnostic to standard error");
            }
        }

        // Runs the tray app as the single instance. The named events exist before the context is
        // constructed and the listener starts only after Context is assigned: a signal sent during
        // startup stays set on the auto-reset event and is delivered once the listener runs, and
        // the listener can never observe a null Context. On shutdown the listener is stopped and
        // joined before the events are disposed.
        private static int RunPrimary(StartupOptions options, bool takeover)
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            bool showOnStart = takeover
                ? SecondInstancePolicy.ShowOnStartAfterTakeover(options.Show, options.Settings)
                : options.Show;
            bool openSettings = options.Settings;

            using (var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName))
            using (var settingsEvent = new EventWaitHandle(false, EventResetMode.AutoReset, SettingsEventName))
            using (var stopEvent = new ManualResetEvent(false))
            {
                var context = new TrayAppContext(showOnStart, openSettings);
                Context = context;

                Thread listener = null;
                try
                {
                    listener = StartListener(showEvent, settingsEvent, stopEvent);
                    Application.Run(context);
                }
                finally
                {
                    try
                    {
                        if (!stopEvent.Set()) Log.Warning("Could not signal the second-instance listener to stop");
                    }
                    catch (Exception ex)
                    {
                        Log.Warning(ex, "Could not signal the second-instance listener to stop");
                    }
                    finally
                    {
                        JoinListener(listener);
                        Context = null;
                    }
                }
            }
            return ExitCodeSuccess;
        }

        private static Thread StartListener(EventWaitHandle showEvent, EventWaitHandle settingsEvent,
            WaitHandle stopEvent)
        {
            var handles = new WaitHandle[] { showEvent, settingsEvent, stopEvent };
            var listener = new Thread(delegate()
            {
                while (true)
                {
                    int index;
                    try
                    {
                        index = WaitHandle.WaitAny(handles);
                    }
                    catch (ObjectDisposedException)
                    {
                        return;
                    }
                    catch (Exception ex)
                    {
                        Log.Warning(ex, "The second-instance listener stopped unexpectedly");
                        return;
                    }

                    if (index == 2) return; // stopEvent: the tray app has finished
                    TrayAppContext context = Context;
                    if (context == null) return; // defensive: Context is cleared only after JoinListener
                    try
                    {
                        context.SignalShow(index == 1);
                    }
                    catch (Exception ex)
                    {
                        Log.Warning(ex, "Could not deliver a second-instance signal");
                    }
                }
            });
            listener.IsBackground = true;
            listener.Name = "NowPlaying second-instance listener";
            listener.Start();
            return listener;
        }

        private static void JoinListener(Thread listener)
        {
            if (listener == null) return;
            try
            {
                if (!listener.Join(ListenerJoinTimeoutMs))
                {
                    Log.Warning("The second-instance listener did not stop within {TimeoutMs} ms; it will stop when the process exits",
                        ListenerJoinTimeoutMs);
                }
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Could not stop the second-instance listener");
            }
        }

        private static void RenderPreview(string path, bool sample, bool lookupYear, bool forcePlaying, bool useApi)
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            var config = AppConfig.Load();
            using var cache = new MediaCache();
            TrackInfo info;
            string source;
            using (var spotify = new SpotifyClient(config, cache))
            {
                if (useApi && spotify.IsConnected)
                {
                    info = spotify.GetNowPlayingAsync().GetAwaiter().GetResult();
                    if (info == null) info = TrackInfo.Empty();
                    source = "api";
                }
                else
                {
                    info = new MediaSessionReader().ReadAsync().GetAwaiter().GetResult();
                    source = "windows-media-session";
                }
            }

            if (lookupYear && info.HasSession && !info.Year.HasValue && source != "api")
            {
                using (var lookup = new ReleaseYearLookup { Enabled = true })
                {
                    info.Year = lookup.LookupAsync(info).GetAwaiter().GetResult();
                }
            }
            if (forcePlaying && info.HasSession)
            {
                info.IsPlaying = true;
                info.Progress = Math.Max(0.35, info.Progress);
            }
            if (sample)
            {
                info.HasSession = true;
                info.Source = "api";
                info.Title = "Praise The Lord (Da Shine) (feat. Skepta)";
                info.Artist = "A$AP Rocky, Skepta";
                info.Album = "TESTING";
                info.Year = 2018;
                info.IsPlaying = true;
                info.Progress = 0.43;
            }

            using (var form = new NowPlayingForm(config))
            {
                form.CreateControl();
                form.UpdateTrack(info);
                // The preview shows the card as a connected account sees it.
                form.SetLibraryState(true, true, true);
                form.SetLikeState(false);
                form.Show();
                Application.DoEvents();

                using (var captured = new System.Drawing.Bitmap(form.Width, form.Height))
                {
                    form.DrawToBitmap(captured, new System.Drawing.Rectangle(0, 0, form.Width, form.Height));
                    using (var output = new System.Drawing.Bitmap(form.Width, form.Height,
                               System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                    using (var graphics = System.Drawing.Graphics.FromImage(output))
                    {
                        graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                        graphics.Clear(System.Drawing.Color.Transparent);
                        float scale = form.DeviceDpi / 96f;
                        using (var clip = Theme.RoundedRect(
                                   new System.Drawing.RectangleF(0, 0, form.Width, form.Height), 15f * scale))
                        {
                            graphics.SetClip(clip);
                            graphics.DrawImage(captured, 0, 0);
                        }
                        output.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                    }
                }

                string details = "source=" + source + Environment.NewLine +
                                 "session=" + info.HasSession + Environment.NewLine +
                                 "title=" + info.Title + Environment.NewLine +
                                 "artist=" + info.Artist + Environment.NewLine +
                                 "album=" + info.Album + Environment.NewLine +
                                 "year=" + (info.Year.HasValue ? info.Year.Value.ToString() : "null") + Environment.NewLine +
                                 "device=" + info.DeviceName + Environment.NewLine +
                                 "playing=" + info.IsPlaying + Environment.NewLine +
                                 "canPlayPause=" + info.CanTogglePlayPause + Environment.NewLine +
                                 "canPrevious=" + info.CanSkipPrevious + Environment.NewLine +
                                 "canNext=" + info.CanSkipNext + Environment.NewLine +
                                 "coverBytes=" + (info.CoverBytes == null ? 0 : info.CoverBytes.Length) + Environment.NewLine +
                                 "form=" + form.Width + "x" + form.Height;
                System.IO.File.WriteAllText(System.IO.Path.ChangeExtension(path, ".txt"), details);
                form.Hide();
            }
        }

        private static void WriteComparison(string path)
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            var config = AppConfig.Load();
            using var cache = new MediaCache();
            TrackInfo apiInfo = null;
            TrackInfo localInfo = new MediaSessionReader().ReadAsync().GetAwaiter().GetResult();
            bool connected;
            using (var spotify = new SpotifyClient(config, cache))
            {
                connected = spotify.IsConnected;
                if (connected)
                {
                    apiInfo = spotify.GetNowPlayingAsync().GetAwaiter().GetResult();
                }
            }

            var builder = new System.Text.StringBuilder();
            builder.AppendLine("spotifyConnected=" + connected);
            builder.AppendLine("api=" + Describe(apiInfo));
            builder.AppendLine("local=" + Describe(localInfo));
            System.IO.File.WriteAllText(path, builder.ToString());
        }

        private static string Describe(TrackInfo info)
        {
            if (info == null) return "null";
            return "session=" + info.HasSession +
                   " | title=" + info.Title +
                   " | artist=" + info.Artist +
                   " | album=" + info.Album +
                   " | year=" + (info.Year.HasValue ? info.Year.Value.ToString() : "null") +
                   " | playing=" + info.IsPlaying +
                   " | device=" + info.DeviceName +
                   " | coverUrl=" + info.CoverUrl +
                   " | coverBytes=" + (info.CoverBytes == null ? 0 : info.CoverBytes.Length);
        }

        private static void RenderSettingsPreview(string path)
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            var config = AppConfig.Load();
            using (var spotify = new SpotifyClient(config))
            using (var form = new SettingsForm(config, spotify, delegate { }, delegate { }))
            {
                form.CreateControl();
                form.Show();
                Application.DoEvents();
                using (var bitmap = new System.Drawing.Bitmap(form.Width, form.Height))
                {
                    form.DrawToBitmap(bitmap, new System.Drawing.Rectangle(0, 0, form.Width, form.Height));
                    bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                }
                form.Hide();
            }
        }

        private static void RenderAboutPreview(string path)
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            using (var form = new AboutForm())
            {
                form.CreateControl();
                form.Show();
                Application.DoEvents();
                using (var bitmap = new System.Drawing.Bitmap(form.Width, form.Height))
                {
                    form.DrawToBitmap(bitmap, new System.Drawing.Rectangle(0, 0, form.Width, form.Height));
                    bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                }
                form.Hide();
            }
        }

        private static bool TrySignalExisting(bool settings)
        {
            string name = settings ? SettingsEventName : ShowEventName;
            try
            {
                using (var handle = EventWaitHandle.OpenExisting(name))
                {
                    if (handle.Set()) return true;
                    Log.Warning("Could not set the second-instance event for {Request}", settings ? "Settings" : "the card");
                    return false;
                }
            }
            catch (WaitHandleCannotBeOpenedException)
            {
                return false;
            }
            catch (ObjectDisposedException)
            {
                return false;
            }
            catch (UnauthorizedAccessException ex)
            {
                Log.Warning(ex, "Could not access the second-instance event");
                return false;
            }
            catch (IOException ex)
            {
                Log.Warning(ex, "Could not signal the second-instance event");
                return false;
            }
        }

        // Owns the mutex for the lifetime of the run. Disposing releases ownership only after the
        // event handles created inside RunPrimary have been disposed, so a launch that takes over
        // never inherits stale events.
        private sealed class SingleInstanceLock : IDisposable
        {
            private readonly Mutex _mutex;
            private bool _owned;

            public SingleInstanceLock(string name, out bool createdNew)
            {
                _mutex = new Mutex(true, name, out createdNew);
                _owned = createdNew;
            }

            // Tries to take over the mutex from a previous owner. A zero timeout is a poll; a
            // positive timeout gives a shutting-down instance time to release it.
            public bool TryAcquire(int timeoutMs)
            {
                if (_owned) return true;
                try
                {
                    if (!_mutex.WaitOne(timeoutMs)) return false;
                    _owned = true;
                    return true;
                }
                catch (AbandonedMutexException ex)
                {
                    // The previous owner exited without releasing the mutex; ownership is now ours.
                    _owned = true;
                    Log.Warning(ex, "Recovered the abandoned single-instance lock");
                    return true;
                }
            }

            public void Dispose()
            {
                if (_owned)
                {
                    try
                    {
                        _mutex.ReleaseMutex();
                    }
                    catch (ApplicationException ex)
                    {
                        Log.Warning(ex, "Could not release the single-instance lock");
                    }
                }
                _mutex.Dispose();
            }
        }
    }
}
