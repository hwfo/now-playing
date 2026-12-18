using System;
using System.Collections.Generic;
using Serilog;
using Serilog.Events;
using NowPlaying.Properties;

namespace NowPlaying.Infrastructure.Diagnostics
{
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
        internal static TimeSpan DefaultInterval => RuntimeOptions.Defaults.Logging.ThrottleInterval;

        // Bounds memory if a failure path produces many distinct keys (for example exception
        // messages containing dynamic data). The oldest tracking entry is evicted first.
        internal static int MaxTrackedKeys => RuntimeOptions.Defaults.Logging.MaxTrackedKeys;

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

        public void Warn(string category, string message, Exception ex)
        {
            LogOnce(FailureKey(category, ex), () => Log.Warning(ex, "{Failure}", message));
        }

        public void WarnSafe(string category, string operation, Exception ex)
        {
            LogOnce(FailureKey(category, ex),
                () => SafeFailureLog.Write(LogEventLevel.Warning, operation, ex));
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
