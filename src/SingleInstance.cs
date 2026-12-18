using System;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using Serilog;

namespace NowPlaying
{
    internal sealed class SingleInstance
    {
        private const string MutexName = @"Local\NowPlaying.SingleInstance";
        private const string ShowEventName = @"Local\NowPlaying.Show";
        private const string SettingsEventName = @"Local\NowPlaying.Settings";
        private const int ListenerJoinTimeoutMs = 5000;

        internal const int ExitCodeSuccess = 0;
        internal const int ExitCodeInstanceBusy = 2;

        private volatile TrayAppContext _context;

        public int RunTray(StartupOptions options)
        {
            using var instance = new SingleInstanceLock(MutexName, out bool createdNew);
            return createdNew ? RunPrimary(options, takeover: false) : ActivateExistingOrTakeOver(instance, options);
        }

        public int RunDiagnostic(StartupOptions options, Action run)
        {
            using var instance = new SingleInstanceLock(MutexName, out bool createdNew);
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
            InitializeWinForms();
            run();
            return ExitCodeSuccess;
        }

        private int ActivateExistingOrTakeOver(SingleInstanceLock instance, StartupOptions options)
        {
            int retriesRemaining = SecondInstancePolicy.MaxRetries;
            while (true)
            {
                bool signalDelivered = TrySignalExisting(options.Settings);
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

        private int RunPrimary(StartupOptions options, bool takeover)
        {
            InitializeWinForms();

            bool showOnStart = takeover
                ? SecondInstancePolicy.ShowOnStartAfterTakeover(options.Show, options.Settings)
                : options.Show;

            using (var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName))
            using (var settingsEvent = new EventWaitHandle(false, EventResetMode.AutoReset, SettingsEventName))
            using (var stopEvent = new ManualResetEvent(false))
            {
                var context = new TrayAppContext(showOnStart, options.Settings);
                _context = context;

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
                        _context = null;
                    }
                }
            }
            return ExitCodeSuccess;
        }

        private static void InitializeWinForms()
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
        }

        private Thread StartListener(EventWaitHandle showEvent, EventWaitHandle settingsEvent,
            WaitHandle stopEvent)
        {
            var handles = new WaitHandle[] { showEvent, settingsEvent, stopEvent };
            var listener = new Thread(() =>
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

                    if (index == 2) return;
                    TrayAppContext context = _context;
                    if (context == null) return;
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

        private sealed class SingleInstanceLock : IDisposable
        {
            private readonly Mutex _mutex;
            private bool _owned;

            public SingleInstanceLock(string name, out bool createdNew)
            {
                _mutex = new Mutex(true, name, out createdNew);
                _owned = createdNew;
            }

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
