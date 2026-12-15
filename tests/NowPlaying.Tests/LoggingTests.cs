using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using Serilog;
using Serilog.Core;
using Serilog.Debugging;
using Serilog.Events;
using Xunit;

namespace NowPlaying.Tests
{
    public sealed class LoggingTests
    {
        private static readonly DateTime Start = new DateTime(2026, 12, 15, 12, 0, 0, DateTimeKind.Utc);

        [Fact]
        public void Create_WritesTimestampedDailyLogLine()
        {
            using (var temp = new TempDirectory())
            {
                using (Logger logger = Logging.Create(temp.Path))
                {
                    logger.Information("Starting tray app (show={ShowOnStart}, settings={OpenSettings})", false, true);
                }

                string file = SingleLogFile(temp);
                Assert.Matches(@"nowplaying-\d{8}\.log$", file);
                string text = File.ReadAllText(file);
                Assert.Matches(
                    @"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3}  \[INF\]  Starting tray app \(show=false, settings=true\)\r?\n$",
                    text);
            }
        }

        [Fact]
        public void Create_AppendsRatherThanOverwrites()
        {
            using (var temp = new TempDirectory())
            {
                using (Logger first = Logging.Create(temp.Path))
                {
                    first.Information("first");
                }
                using (Logger second = Logging.Create(temp.Path))
                {
                    second.Information("second");
                }

                string text = File.ReadAllText(SingleLogFile(temp));
                Assert.Contains("first", text);
                Assert.Contains("second", text);
            }
        }

        [Fact]
        public void Create_IncludesExceptionDetails()
        {
            using (var temp = new TempDirectory())
            {
                using (Logger logger = Logging.Create(temp.Path))
                {
                    logger.Error(new InvalidOperationException("boom"), "failure");
                }

                string text = File.ReadAllText(SingleLogFile(temp));
                Assert.Contains("[ERR]  failure", text);
                Assert.Contains("System.InvalidOperationException", text);
                Assert.Contains("boom", text);
            }
        }

        [Fact]
        public void Create_KeepsOnlyTheRequestedNumberOfLogFiles()
        {
            using (var temp = new TempDirectory())
            {
                using (Logger logger = Logging.Create(
                           temp.Path,
                           rollingInterval: RollingInterval.Infinite,
                           retainedFileCount: 7,
                           fileSizeLimitBytes: 1024,
                           rollOnFileSizeLimit: true))
                {
                    for (int index = 0; index < 30; index++)
                    {
                        logger.Information("record {Index} {Payload}", index, new string('x', 600));
                    }
                }

                string[] files = Directory.GetFiles(temp.Path, "nowplaying*");
                Assert.Equal(7, files.Length);
            }
        }

        [Fact]
        public void ProductionDefaults_CapRollShareAndRetain()
        {
            Assert.Equal(RollingInterval.Day, Logging.DefaultRollingInterval);
            Assert.Equal(7, Logging.RetainedFileCount);
            Assert.Equal(10L * 1024 * 1024, Logging.DefaultFileSizeLimitBytes);
            Assert.True(Logging.DefaultFileSizeLimitBytes > 0);
            Assert.True(Logging.DefaultRollOnFileSizeLimit);
            Assert.True(Logging.DefaultShared);
            Assert.Equal(TimeSpan.FromMinutes(1), LogThrottle.DefaultInterval);
        }

        [Fact]
        public void Create_DefaultsToTheProductionFileSinkSettings()
        {
            MethodInfo create = typeof(Logging).GetMethod("Create",
                BindingFlags.Static | BindingFlags.NonPublic);
            Assert.NotNull(create);
            ParameterInfo[] parameters = create.GetParameters();

            // The production cap is 10 MB, so this verifies the defaults wired into Create without
            // writing 10 MB; the small-cap test below exercises the roll/retention behavior.
            Assert.Equal((object)Logging.DefaultRollingInterval, DefaultOf(parameters, "rollingInterval"));
            Assert.Equal((object)Logging.RetainedFileCount, DefaultOf(parameters, "retainedFileCount"));
            Assert.Equal((object)Logging.DefaultFileSizeLimitBytes, DefaultOf(parameters, "fileSizeLimitBytes"));
            Assert.Equal((object)Logging.DefaultRollOnFileSizeLimit, DefaultOf(parameters, "rollOnFileSizeLimit"));
            Assert.Equal((object)Logging.DefaultShared, DefaultOf(parameters, "shared"));
        }

        [Fact]
        public void Create_WithDailyRollingAndSmallCap_RollsBySizeAndRetainsNewestFiles()
        {
            using (var temp = new TempDirectory())
            {
                using (Logger logger = Logging.Create(
                           temp.Path,
                           retainedFileCount: 3,
                           fileSizeLimitBytes: 256,
                           rollOnFileSizeLimit: true))
                {
                    for (int index = 0; index < 12; index++)
                    {
                        logger.Information("record {Index} {Payload}", index, new string('x', 400));
                    }
                }

                string[] files = Directory.GetFiles(temp.Path, "nowplaying*");
                Assert.Equal(3, files.Length);
                var keptRecords = new List<string>();
                foreach (string file in files)
                {
                    string name = Path.GetFileName(file);
                    // With a 256-byte cap and a ~440-byte event every file rolls after one record
                    // and later sequence numbers replace the oldest files.
                    Assert.Matches(@"^nowplaying-\d{8}(_\d{3})?\.log$", name);
                    Assert.True(new FileInfo(file).Length < 1024,
                        "A size-rolled file must stay near the small cap: " + name);
                    string line = Assert.Single(File.ReadAllLines(file));
                    Assert.Contains("record ", line);
                    keptRecords.Add(line);
                }

                Assert.Contains(files, file => Path.GetFileName(file).Contains("_"));
                // Retention keeps the newest three files (records 9, 10 and 11), not the first.
                string all = string.Join("\n", keptRecords);
                Assert.Contains("record 9 ", all);
                Assert.Contains("record 10 ", all);
                Assert.Contains("record 11 ", all);
                Assert.DoesNotContain("record 8 ", all);
            }
        }

        [Fact]
        public void Create_UsesASharedFileForTwoConcurrentLoggers()
        {
            using (var temp = new TempDirectory())
            {
                using (Logger first = Logging.Create(temp.Path))
                using (Logger second = Logging.Create(temp.Path))
                {
                    for (int index = 0; index < 5; index++)
                    {
                        first.Information("first {Index}", index);
                        second.Information("second {Index}", index);
                    }
                }

                // The default shared sink lets both loggers append to today's file. With the old
                // exclusive sink the second writer rolled to a "_001" file instead.
                string file = SingleLogFile(temp);
                Assert.Matches(@"^nowplaying-\d{8}\.log$", Path.GetFileName(file));
                string text = File.ReadAllText(file);
                for (int index = 0; index < 5; index++)
                {
                    Assert.Contains("first " + index, text);
                    Assert.Contains("second " + index, text);
                }
            }
        }

        [Fact]
        public void EnableSelfLog_IsIdempotentAndWritesSinkDiagnosticsToTrace()
        {
            var listener = new CollectingTraceListener();
            Trace.Listeners.Add(listener);
            try
            {
                Logging.EnableSelfLog();
                Logging.EnableSelfLog();
                string marker = "self-log-probe-" + Guid.NewGuid().ToString("N");
                SelfLog.WriteLine("{0}", marker);
                Logging.WriteSelfLog(null);
                Logging.WriteSelfLog(string.Empty);
                Trace.Flush();

                string[] matches = listener.Snapshot().Where(line => line.Contains(marker)).ToArray();
                string match = Assert.Single(matches);
                Assert.Contains("NowPlaying logging:", match);
                Assert.Contains(marker, match);
            }
            finally
            {
                Trace.Listeners.Remove(listener);
            }
        }

        [Fact]
        public void WriteSelfLog_SwallowsAFailingTraceListener()
        {
            var listener = new ThrowingTraceListener();
            Trace.Listeners.Add(listener);
            try
            {
                Logging.WriteSelfLog("probe");
            }
            finally
            {
                Trace.Listeners.Remove(listener);
            }
        }

        [Fact]
        public void LogOnce_LogsFirstOccurrenceAndSuppressesRepeatsWithinInterval()
        {
            DateTime now = Start;
            var throttle = new LogThrottle(TimeSpan.FromMinutes(1), () => now);
            var written = new List<string>();
            string key = LogThrottle.FailureKey("poll", new InvalidOperationException("boom"));

            Assert.True(throttle.LogOnce(key, () => written.Add("first")));
            now = Start.AddSeconds(59.999);
            Assert.False(throttle.LogOnce(key, () => written.Add("repeat")));
            Assert.Equal(new[] { "first" }, written);
        }

        [Fact]
        public void LogOnce_LogsAgainOnceTheIntervalElapsed()
        {
            DateTime now = Start;
            var throttle = new LogThrottle(TimeSpan.FromMinutes(1), () => now);
            int writes = 0;

            Assert.True(throttle.LogOnce("key", () => writes++));
            now = Start.AddSeconds(59);
            Assert.False(throttle.LogOnce("key", () => writes++));
            now = Start.AddMinutes(1);
            Assert.True(throttle.LogOnce("key", () => writes++));
            now = Start.AddMinutes(1).AddSeconds(30);
            Assert.False(throttle.LogOnce("key", () => writes++));
            Assert.Equal(2, writes);
        }

        [Fact]
        public void LogOnce_TreatsDistinctFailuresAsDifferentKeys()
        {
            DateTime now = Start;
            var throttle = new LogThrottle(TimeSpan.FromMinutes(1), () => now);
            var written = new List<string>();
            string sameTypeOne = LogThrottle.FailureKey("poll", new InvalidOperationException("one"));
            string sameTypeTwo = LogThrottle.FailureKey("poll", new InvalidOperationException("two"));
            string otherTypeOne = LogThrottle.FailureKey("poll", new ArgumentException("one"));
            string otherCategory = LogThrottle.FailureKey("tray-icon", new InvalidOperationException("one"));

            Assert.True(throttle.LogOnce(sameTypeOne, () => written.Add("one")));
            Assert.False(throttle.LogOnce(sameTypeOne, () => written.Add("one-repeat")));
            Assert.True(throttle.LogOnce(sameTypeTwo, () => written.Add("two")));
            Assert.True(throttle.LogOnce(otherTypeOne, () => written.Add("other-type")));
            Assert.True(throttle.LogOnce(otherCategory, () => written.Add("other-category")));
            Assert.Equal(new[] { "one", "two", "other-type", "other-category" }, written);
        }

        [Fact]
        public void Reset_LogsTheNextOccurrenceImmediately()
        {
            DateTime now = Start;
            var throttle = new LogThrottle(TimeSpan.FromMinutes(1), () => now);
            int writes = 0;

            Assert.True(throttle.LogOnce("poll|failure", () => writes++));
            now = Start.AddSeconds(10);
            Assert.False(throttle.LogOnce("poll|failure", () => writes++));
            throttle.Reset();
            Assert.True(throttle.LogOnce("poll|failure", () => writes++));
            now = Start.AddSeconds(20);
            Assert.False(throttle.LogOnce("poll|failure", () => writes++));
            Assert.Equal(2, writes);
        }

        [Fact]
        public void ResetCategory_ClearsOnlyThatCategory()
        {
            DateTime now = Start;
            var throttle = new LogThrottle(TimeSpan.FromMinutes(1), () => now);
            var written = new List<string>();
            string playback = LogThrottle.FailureKey("playback-status", new InvalidOperationException("boom"));
            string timeline = LogThrottle.FailureKey("timeline", new InvalidOperationException("boom"));
            string timelineOther = LogThrottle.FailureKey("timeline", new ArgumentException("other"));

            Assert.True(throttle.LogOnce(playback, () => written.Add("playback")));
            Assert.True(throttle.LogOnce(timeline, () => written.Add("timeline")));
            Assert.True(throttle.LogOnce(timelineOther, () => written.Add("timeline-other")));

            now = Start.AddSeconds(30);
            throttle.ResetCategory("playback-status");

            Assert.True(throttle.LogOnce(playback, () => written.Add("playback-again")));
            Assert.False(throttle.LogOnce(timeline, () => written.Add("timeline-repeat")));
            Assert.False(throttle.LogOnce(timelineOther, () => written.Add("timeline-other-repeat")));
            Assert.Equal(new[] { "playback", "timeline", "timeline-other", "playback-again" }, written);
        }

        [Fact]
        public void FailureKey_DistinguishesExceptionTypesAndMessages()
        {
            string first = LogThrottle.FailureKey("poll", new InvalidOperationException("one"));
            string same = LogThrottle.FailureKey("poll", new InvalidOperationException("one"));
            string otherMessage = LogThrottle.FailureKey("poll", new InvalidOperationException("two"));
            string otherType = LogThrottle.FailureKey("poll", new ArgumentException("one"));
            string otherCategory = LogThrottle.FailureKey("album-art", new InvalidOperationException("one"));

            Assert.Equal(first, same);
            Assert.NotEqual(first, otherMessage);
            Assert.NotEqual(first, otherType);
            Assert.NotEqual(first, otherCategory);
            Assert.StartsWith("poll|", first);
            Assert.Contains("System.InvalidOperationException", first);
            Assert.Equal("poll", LogThrottle.FailureKey("poll", null));
            Assert.Equal(string.Empty, LogThrottle.FailureKey(null, null));
        }

        [Fact]
        public void LogOnce_DoesNotWriteItsDedupeKeyToTheLog()
        {
            // The album-art dedupe key carries the current track/cover state so a new track can
            // log promptly. That state can contain track metadata (or in this test a token-like
            // marker); the helper must only run the caller's log action, never emit the key.
            const string tokenLike = "BQ_token-like-test-value_9f3a7c";
            var written = new List<string>();
            var throttle = new LogThrottle(TimeSpan.FromMinutes(1), () => Start);
            string key = LogThrottle.FailureKey("album-art|" + tokenLike,
                new InvalidOperationException("icon failed"));

            Assert.True(throttle.LogOnce(key, () => written.Add("Could not create the album-art tray icon")));
            Assert.Equal(new[] { "Could not create the album-art tray icon" }, written);
            Assert.DoesNotContain(tokenLike, string.Join(Environment.NewLine, written));
        }

        [Fact]
        public void LogOnce_BoundsTrackedKeysByEvictingTheOldest()
        {
            DateTime now = Start;
            var throttle = new LogThrottle(TimeSpan.FromMinutes(1), () => now);
            int writes = 0;
            for (int index = 0; index < LogThrottle.MaxTrackedKeys; index++)
            {
                now = Start.AddMilliseconds(index);
                Assert.True(throttle.LogOnce("key-" + index, () => writes++));
            }

            now = Start.AddMilliseconds(LogThrottle.MaxTrackedKeys);
            Assert.True(throttle.LogOnce("fresh-key", () => writes++));

            // The oldest key was evicted to keep the tracked set bounded; the next-oldest remains
            // suppressed within the interval.
            now = Start.AddMilliseconds(LogThrottle.MaxTrackedKeys + 1);
            Assert.False(throttle.LogOnce("key-1", () => writes++));
            Assert.True(throttle.LogOnce("key-0", () => writes++));
            Assert.Equal(LogThrottle.MaxTrackedKeys + 2, writes);
        }

        [Fact]
        public void LogThrottle_RejectsANegativeInterval()
        {
            Assert.Throws<ArgumentOutOfRangeException>(
                () => new LogThrottle(TimeSpan.FromSeconds(-1)));
        }

        [Fact]
        public void DirectoryPath_IsTheSettingsFolderAndFilePatternIsDated()
        {
            Assert.EndsWith("NowPlaying", Logging.DirectoryPath);
            Assert.Equal(Path.Combine(Logging.DirectoryPath, "nowplaying-.log"), Logging.FilePattern);
        }

        private static string SingleLogFile(TempDirectory temp)
        {
            string[] files = Directory.GetFiles(temp.Path, "nowplaying*");
            return Assert.Single(files);
        }

        private static object DefaultOf(ParameterInfo[] parameters, string name)
        {
            foreach (ParameterInfo parameter in parameters)
            {
                if (!string.Equals(parameter.Name, name, StringComparison.Ordinal)) continue;
                Assert.True(parameter.HasDefaultValue, "Parameter " + name + " has no default value");
                return parameter.DefaultValue;
            }
            throw new InvalidOperationException("Parameter not found: " + name);
        }

        private sealed class CollectingTraceListener : TraceListener
        {
            private readonly object _sync = new object();
            private readonly List<string> _messages = new List<string>();

            public override void Write(string message)
            {
                lock (_sync)
                {
                    _messages.Add(message);
                }
            }

            public override void WriteLine(string message)
            {
                lock (_sync)
                {
                    _messages.Add(message + Environment.NewLine);
                }
            }

            public string[] Snapshot()
            {
                lock (_sync)
                {
                    return _messages.ToArray();
                }
            }
        }

        private sealed class ThrowingTraceListener : TraceListener
        {
            public override void Write(string message)
            {
                throw new InvalidOperationException("trace listener failure");
            }

            public override void WriteLine(string message)
            {
                throw new InvalidOperationException("trace listener failure");
            }
        }
    }
}
