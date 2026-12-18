using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Serilog;
using Serilog.Core;
using Serilog.Debugging;
using Serilog.Events;
using Xunit;
using NowPlaying.Core;
using NowPlaying.Infrastructure.Diagnostics;
using NowPlaying.Infrastructure.Media;
using NowPlaying.Infrastructure.Spotify;
using NowPlaying.Infrastructure.Storage;
using NowPlaying.Presentation.Tray;
using NowPlaying.Properties;

namespace NowPlaying.Tests
{
    /// <summary>
    /// Verifies rolling files, suppression, and the runtime failure paths that write to them.
    /// Provider requests use stub HTTP and persistence uses temporary paths; native UI behavior
    /// is covered separately by the relevant policy tests.
    /// </summary>
    [Collection("Process logger")]
    public sealed class LoggingTests
    {
        private static readonly DateTime Start = new DateTime(2026, 12, 15, 12, 0, 0, DateTimeKind.Utc);

        [Fact]
        public void StartupFault_IsLoggedBeforePropagating()
        {
            using var temp = new TempDirectory();
            using (Logger logger = Logging.Create(temp.Path))
            {
                var failure = new IOException("diagnostic output is not writable");
                Assert.Same(failure, Assert.Throws<IOException>(() =>
                    Logging.RunWithFatalLogging(() => throw failure, logger)));
            }

            string text = File.ReadAllText(SingleLogFile(temp));
            Assert.Contains("[FTL]  Now Playing startup, diagnostic or message loop terminated", text);
            Assert.Contains("diagnostic output is not writable", text);
        }

        [Fact]
        public async Task SpotifyLibraryRead_LogsRetryAndForbiddenStatusAndTreatsMalformedStateAsUnknown()
        {
            using var capture = new ProcessLogCapture();
            const string token = "{\"access_token\":\"synthetic-bearer-secret\"}";
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(token)
                .Enqueue(HttpStatusCode.Unauthorized)
                .EnqueueJson(token)
                .Enqueue(HttpStatusCode.Forbidden, "{\"error\":\"synthetic-response-secret\"}")
                .EnqueueJson("[\"synthetic-payload-secret\"]")
                .EnqueueJson("[false]")
                .EnqueueJson("[\"synthetic-payload-secret\"]");
            var config = new UserSettings { SpotifyClientId = SpotifyClient.ClientId };
            config.SetRefreshToken("synthetic-refresh-secret");
            using var spotify = new SpotifyClient(config, null, handler, new StubTimeProvider(Start));

            Assert.Null(await spotify.IsTrackSavedAsync("test-track"));
            Assert.Null(await spotify.IsTrackSavedAsync("test-track"));
            Assert.False(await spotify.IsTrackSavedAsync("test-track"));
            Assert.Null(await spotify.IsTrackSavedAsync("test-track"));

            string text = capture.Read();
            Assert.Contains("[WRN]  Spotify returned HTTP 401 while reading the Liked Songs state retry", text);
            Assert.Contains("[WRN]  Spotify returned HTTP 403 while reading the Liked Songs state", text);
            Assert.Equal(2, text.Split("Invalid Spotify response while reading the Liked Songs state").Length - 1);
            Assert.DoesNotContain("synthetic-", text);
        }

        [Fact]
        public async Task SpotifyPlayback_LogsMalformedResponseButNotNoActivePlayback()
        {
            using var capture = new ProcessLogCapture();
            var handler = new StubHttpMessageHandler()
                .EnqueueJson("{\"access_token\":\"synthetic-bearer-secret\"}")
                .Enqueue(HttpStatusCode.NoContent)
                .EnqueueJson("{\"item\":17}");
            var config = new UserSettings { SpotifyClientId = SpotifyClient.ClientId };
            config.SetRefreshToken("synthetic-refresh-secret");
            using var spotify = new SpotifyClient(config, null, handler, new StubTimeProvider(Start));

            TrackInfo noPlayback = await spotify.GetNowPlayingAsync();
            Assert.False(noPlayback.HasSession);
            Assert.Empty(capture.Read());

            Assert.Null(await spotify.GetNowPlayingAsync());
            Assert.Contains("[WRN]  Invalid Spotify response while playback state", capture.Read());
        }

        [Fact]
        public async Task MediaCache_LogsAnUnavailableDatabaseButNotACacheMiss()
        {
            using var capture = new ProcessLogCapture();
            using var storage = new TempDirectory();
            var track = new TrackInfo { HasSession = true, Title = "Song" };
            using (var cache = new MediaCache(storage.Path))
            {
                Assert.False(await cache.TryEnrichAsync(track));
                Assert.Empty(capture.Read());
            }

            using var inaccessible = new MediaCache(Path.Combine(storage.Path, "media-cache.db"));
            await inaccessible.PutAsync(track);
            Assert.False(await inaccessible.TryEnrichAsync(track));
            Assert.Contains("[WRN]  Could not open the media cache at", capture.Read());
        }

        [Fact]
        public void PlaylistCache_LogsAnUnreadablePathButNotAnAbsentFile()
        {
            using var capture = new ProcessLogCapture();
            using var storage = new TempDirectory();
            var missing = new PlaylistCache(Path.Combine(storage.Path, "missing.json"));
            Assert.False(missing.LoadFailed);
            Assert.Empty(capture.Read());

            var inaccessible = new PlaylistCache(storage.Path);
            Assert.True(inaccessible.LoadFailed);
            string text = capture.Read();
            Assert.Contains("[WRN]", text);
            Assert.Contains("Reading the cached playlist list at", text);
        }

        [Fact]
        public async Task BackgroundFault_LogsDistinctFailuresAndLogsAgainAfterRecovery()
        {
            using var capture = new ProcessLogCapture();
            var throttle = new LogThrottle(TimeSpan.FromMinutes(1), () => Start);
            const string operation = "saving playlist membership";
            Task Fail(string reason) => TrayAppContext.ObserveBackgroundAsync(
                Task.FromException(new IOException(reason)), operation, throttle);

            await Fail("first failure");
            await Fail("first failure");
            await Fail("different failure");
            await TrayAppContext.ObserveBackgroundAsync(Task.CompletedTask, operation, throttle);
            await Fail("first failure");

            string text = capture.Read();
            Assert.Equal(3, text.Split("[ERR]  Background operation failed while saving playlist membership").Length - 1);
            Assert.Contains("different failure", text);
        }

        [Fact]
        public async Task ReleaseYearLookup_LogsUnexpectedFailureButNotSupersededWork()
        {
            using var capture = new ProcessLogCapture();
            using var canceled = new CancellationTokenSource();
            var track = new TrackInfo { Title = "Test track", HasSession = true };
            using (var lookup = new ReleaseYearLookup(new StubHttpMessageHandler()
                .Enqueue(_ =>
                {
                    canceled.Cancel();
                    throw new OperationCanceledException(canceled.Token);
                }), new MonotonicStubTimeProvider(Start)) { Enabled = true })
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => lookup.LookupAsync(track, canceled.Token));
                Assert.Empty(capture.Read());
            }

            using var unexpected = new ReleaseYearLookup(new StubHttpMessageHandler()
                .Enqueue(_ => throw new HttpRequestException("https://example.test/?q=synthetic-secret")),
                new MonotonicStubTimeProvider(Start)) { Enabled = true };
            Assert.Null(await unexpected.LookupAsync(track, TestContext.Current.CancellationToken));

            string text = capture.Read();
            Assert.Contains("[WRN]  Searching Deezer for a release", text);
            Assert.Contains("HttpRequestException", text);
            Assert.DoesNotContain("synthetic-secret", text);
        }

        /// <summary>Routes application log events to a temporary file for one test.</summary>
        private sealed class ProcessLogCapture : IDisposable
        {
            private readonly TempDirectory _directory = new TempDirectory();
            private readonly ILogger _previous = Log.Logger;
            private readonly Logger _logger;

            public ProcessLogCapture()
            {
                _logger = Logging.Create(_directory.Path);
                Log.Logger = _logger;
            }

            public string Read()
            {
                return string.Concat(Directory.GetFiles(_directory.Path, "nowplaying-*.log")
                    .Select(path =>
                    {
                        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                        using var reader = new StreamReader(stream);
                        return reader.ReadToEnd();
                    }));
            }

            public void Dispose()
            {
                Log.Logger = _previous;
                _logger.Dispose();
                _directory.Dispose();
            }
        }

        /// <summary>Isolates tests that exercise the application's process-global Serilog logger.</summary>
        [CollectionDefinition("Process logger", DisableParallelization = true)]
        public sealed class ProcessLoggerCollection;

        [Fact]
        public void Create_WritesTimestampedDailyLogLineInANewDirectory()
        {
            using (var temp = new TempDirectory())
            {
                string directory = Path.Combine(temp.Path, "NowPlaying");
                using (Logger logger = Logging.Create(directory))
                {
                    logger.Information("Starting tray app (show={ShowOnStart}, settings={OpenSettings})", false, true);
                }

                string file = Assert.Single(Directory.GetFiles(directory, "nowplaying-*.log"));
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
