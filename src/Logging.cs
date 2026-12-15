using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using Serilog;
using Serilog.Core;
using Serilog.Debugging;
using Serilog.Events;

namespace NowPlaying
{
    internal static class Logging
    {
        // One file per day, rolling again when a file reaches the per-file cap. Serilog inserts
        // the date before the extension, turning "nowplaying-.log" into "nowplaying-20261201.log",
        // and appends "_001", "_002", ... for size rolls. Retention is by file count, not by day:
        // at most RetainedFileCount files are kept in total, including the current one, so seven
        // files can cover less than seven days when a busy day rolls by size.
        internal const string FileNamePattern = "nowplaying-.log";

        internal const RollingInterval DefaultRollingInterval = RollingInterval.Day;

        // 10 MB per file. An individual event is written in full even when it pushes the file
        // past the cap, so a file can exceed this by at most one event.
        internal const long DefaultFileSizeLimitBytes = 10L * 1024 * 1024;

        internal const bool DefaultRollOnFileSizeLimit = true;

        // Diagnostics, previews and second launches also call Initialize() while the tray app is
        // running. A shared sink lets them append to the same current file. Serilog serializes
        // shared writes with a named OS mutex and flushes each event, which is slower than the
        // exclusive sink but fine for this app's low log volume. The exclusive sink made a second
        // process roll to "_001" instead, splitting the log.
        internal const bool DefaultShared = true;

        // At most this many log files are kept in total (the current file included), so the log
        // directory stays bounded even when repeated errors roll a single day into many files.
        internal const int RetainedFileCount = 7;

        internal const string OutputTemplate =
            "{Timestamp:yyyy-MM-dd HH:mm:ss.fff}  [{Level:u3}]  {Message:lj}{NewLine}{Exception}";

        private static int _selfLogRegistered;

        public static string DirectoryPath
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "NowPlaying");
            }
        }

        public static string FilePattern
        {
            get { return Path.Combine(DirectoryPath, FileNamePattern); }
        }

        public static void Initialize()
        {
            EnableSelfLog();
            try
            {
                Directory.CreateDirectory(DirectoryPath);
                Log.Logger = Create(DirectoryPath);
            }
            catch (Exception ex)
            {
                // Logging must never take the app down.
                WriteSelfLog("Could not initialize logging: " + ex);
            }
        }

        public static void Shutdown()
        {
            try
            {
                Log.CloseAndFlush();
            }
            catch (Exception ex)
            {
                // Logging must never take the app down.
                WriteSelfLog("Could not flush logging: " + ex);
            }
        }

        // Serilog reports sink failures through SelfLog instead of throwing into the caller.
        // Send them to trace output (debugger/DebugView/ETW) so an unwritable or failing log file
        // is diagnosable without a second log file. SelfLog messages carry the failing sink, a
        // description and the exception, not the logged event payloads, so this adds no token or
        // track detail. Registration replaces the handler and is guarded, so it is idempotent and
        // never throws into app code.
        internal static void EnableSelfLog()
        {
            if (Interlocked.Exchange(ref _selfLogRegistered, 1) != 0) return;
            try
            {
                SelfLog.Enable(WriteSelfLog);
            }
            catch
            {
                // Logging must never take the app down.
                Interlocked.Exchange(ref _selfLogRegistered, 0);
            }
        }

        internal static void WriteSelfLog(string message)
        {
            if (string.IsNullOrEmpty(message)) return;
            try
            {
                Trace.WriteLine("NowPlaying logging: " + message);
            }
            catch
            {
                // A third-party trace listener must not take the app down.
            }
        }

        internal static Logger Create(
            string directory,
            LogEventLevel minimumLevel = LogEventLevel.Information,
            RollingInterval rollingInterval = DefaultRollingInterval,
            int retainedFileCount = RetainedFileCount,
            long? fileSizeLimitBytes = DefaultFileSizeLimitBytes,
            bool rollOnFileSizeLimit = DefaultRollOnFileSizeLimit,
            bool shared = DefaultShared)
        {
            return new LoggerConfiguration()
                .MinimumLevel.Is(minimumLevel)
                .WriteTo.File(
                    path: Path.Combine(directory, FileNamePattern),
                    rollingInterval: rollingInterval,
                    retainedFileCountLimit: retainedFileCount,
                    fileSizeLimitBytes: fileSizeLimitBytes,
                    rollOnFileSizeLimit: rollOnFileSizeLimit,
                    shared: shared,
                    outputTemplate: OutputTemplate,
                    encoding: new UTF8Encoding(false))
                .CreateLogger();
        }
    }

    // Suppresses repeated identical non-fatal log messages within a time window. The first
    // occurrence of a key is always written, identical repeats inside the interval are skipped,
    // and a different key (for example a different exception type or message) is written
    // immediately. Callers reset the throttle or its category when the failure state ends, so a
    // later recurrence is written promptly instead of waiting out the interval. Fatal errors must
    // be logged directly, never through this helper.
    internal sealed class LogThrottle
    {
        // Polls run as often as once a second; one identical warning per minute keeps first
        // occurrences and real state transitions while removing poll-cadence spam.
        internal static readonly TimeSpan DefaultInterval = TimeSpan.FromMinutes(1);

        // Bounds memory if a failure path produces many distinct keys (for example exception
        // messages containing dynamic data). The oldest tracking entry is evicted first.
        internal const int MaxTrackedKeys = 64;

        private readonly object _sync = new object();
        private readonly Dictionary<string, DateTime> _lastLoggedUtc =
            new Dictionary<string, DateTime>(StringComparer.Ordinal);
        private readonly TimeSpan _interval;
        private readonly Func<DateTime> _utcNow;

        public LogThrottle()
            : this(DefaultInterval, null)
        {
        }

        public LogThrottle(TimeSpan interval, Func<DateTime> utcNow = null)
        {
            if (interval < TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(interval),
                    "The throttle interval cannot be negative.");
            }
            _interval = interval;
            _utcNow = utcNow ?? delegate { return DateTime.UtcNow; };
        }

        // Returns true when the key should be logged now. An identical key inside the interval is
        // suppressed; a different key is always considered new. A clock that moves backwards is
        // treated as a new occurrence instead of suppressing until it catches up.
        public bool ShouldLog(string key)
        {
            key = key ?? string.Empty;
            lock (_sync)
            {
                DateTime now = _utcNow();
                DateTime last;
                if (_lastLoggedUtc.TryGetValue(key, out last))
                {
                    TimeSpan elapsed = now - last;
                    if (elapsed >= TimeSpan.Zero && elapsed < _interval) return false;
                }
                else if (_lastLoggedUtc.Count >= MaxTrackedKeys)
                {
                    RemoveOldest();
                }

                _lastLoggedUtc[key] = now;
                return true;
            }
        }

        // Runs writeLog and returns true only when ShouldLog allows the key. The dedupe key is
        // never passed to writeLog, so failure signatures used for suppression cannot leak into
        // the log output.
        public bool LogOnce(string key, Action writeLog)
        {
            if (writeLog == null) throw new ArgumentNullException(nameof(writeLog));
            if (!ShouldLog(key)) return false;
            writeLog();
            return true;
        }

        // The failure state ended (for example a poll or a topmost check succeeded): the next
        // occurrence of any key logs immediately.
        public void Reset()
        {
            lock (_sync)
            {
                _lastLoggedUtc.Clear();
            }
        }

        // Clears only the keys belonging to one category, e.g. "playback-status", so a recovered
        // subsystem logs its next failure promptly without making other warnings repeat.
        public void ResetCategory(string category)
        {
            if (string.IsNullOrEmpty(category))
            {
                Reset();
                return;
            }

            string prefix = category + "|";
            lock (_sync)
            {
                List<string> matches = null;
                foreach (string key in _lastLoggedUtc.Keys)
                {
                    if (!key.StartsWith(prefix, StringComparison.Ordinal)) continue;
                    if (matches == null) matches = new List<string>();
                    matches.Add(key);
                }
                if (matches == null) return;
                foreach (string match in matches)
                {
                    _lastLoggedUtc.Remove(match);
                }
            }
        }

        // A dedupe key must distinguish exception types and messages so genuinely different
        // failures are not hidden. Keys are used for suppression only and are never written to the
        // log. The category prefix lets a recovered subsystem reset just its own warnings.
        public static string FailureKey(string category, Exception exception)
        {
            string prefix = category ?? string.Empty;
            if (exception == null) return prefix;
            string typeName = exception.GetType().FullName ?? exception.GetType().Name;
            return prefix + "|" + typeName + "|" + (exception.Message ?? string.Empty);
        }

        private void RemoveOldest()
        {
            bool found = false;
            string oldestKey = null;
            DateTime oldestUtc = DateTime.MaxValue;
            foreach (KeyValuePair<string, DateTime> pair in _lastLoggedUtc)
            {
                if (found && pair.Value >= oldestUtc) continue;
                oldestKey = pair.Key;
                oldestUtc = pair.Value;
                found = true;
            }
            if (found) _lastLoggedUtc.Remove(oldestKey);
        }
    }
}
