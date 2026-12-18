using System;
using System.Collections.Generic;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using NowPlaying.Core;
using NowPlaying.Infrastructure.Media;
using NowPlaying.Infrastructure.Spotify;

namespace NowPlaying.Tests
{
    /// <summary>
    /// Behavioral tests for the <see cref="ReleaseYearLookup"/> HTTP/clock test seams added in task
    /// 000 and extended in task 015: no socket, no Deezer account and no real cache/settings files
    /// are involved. They pin the request spacing (1100 ms, measured on the monotonic timestamp so
    /// wall-clock jumps cannot bypass it), the cache lifetimes (12 h for a year, 15 min for a miss,
    /// 5 min for an error), cancellation and the cache bound.
    /// </summary>
    public sealed class ReleaseYearLookupHttpTests
    {
        private const string SearchJson =
            "{\"data\":[" +
            "{\"title\":\"Praise The Lord (Da Shine) (feat. Skepta)\"," +
            "\"artist\":{\"name\":\"A$AP Rocky\"}," +
            "\"album\":{\"id\":64182182,\"title\":\"TESTING\"}}," +
            "{\"title\":\"Unrelated Song\",\"artist\":{\"name\":\"Nobody\"}," +
            "\"album\":{\"id\":1,\"title\":\"Nothing\"}}" +
            "]}";

        private const string AlbumJson = "{\"title\":\"TESTING\",\"release_date\":\"2018-05-25\"}";
        private const string NoMatchJson = "{\"data\":[]}";

        private static TrackInfo Track(string title = "Praise The Lord (Da Shine) (feat. Skepta)",
            string artist = "A$AP Rocky", string album = "TESTING")
        {
            return new TrackInfo
            {
                HasSession = true,
                Title = title,
                Artist = artist,
                Album = album
            };
        }

        private static MonotonicStubTimeProvider Clock()
        {
            return new MonotonicStubTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        }

        // xUnit's analyzer requires CancellationToken-accepting calls to pass the test's token;
        // the cancellation tests below pass their own token explicitly instead.
        private static Task<int?> LookupAsync(ReleaseYearLookup lookup, TrackInfo info)
        {
            return lookup.LookupAsync(info, TestContext.Current.CancellationToken);
        }

        [Fact]
        public async Task LookupAsync_WithStubTransport_ReturnsTheAlbumYearAndSendsExpectedRequests()
        {
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(SearchJson)
                .EnqueueJson(AlbumJson);

            using (var lookup = new ReleaseYearLookup(handler, Clock()))
            {
                lookup.Enabled = true;
                Assert.Equal(2018, await LookupAsync(lookup, Track()));
            }

            IReadOnlyList<RecordedRequest> requests = handler.Requests;
            Assert.Equal(2, requests.Count);

            RecordedRequest searchRequest = requests[0];
            Assert.Equal("GET", searchRequest.Method.Method);
            Assert.Equal("api.deezer.com", searchRequest.RequestUri.Host);
            Assert.Equal("/search", searchRequest.RequestUri.AbsolutePath);
            Dictionary<string, string> query = SpotifyClient.ParseQuery(searchRequest.RequestUri.Query);
            Assert.Equal("Praise The Lord (Da Shine) (feat. Skepta) A$AP Rocky", query["q"]);
            Assert.Equal("10", query["limit"]);
            Assert.Equal("NowPlaying/1.0 (Windows tray app)", searchRequest.Headers["User-Agent"]);
            Assert.Equal("application/json", searchRequest.Headers["Accept"]);
            Assert.Equal(string.Empty, searchRequest.Body);

            RecordedRequest albumRequest = requests[1];
            Assert.Equal("GET", albumRequest.Method.Method);
            Assert.Equal("https://api.deezer.com/album/64182182", albumRequest.Url);
            Assert.Equal("NowPlaying/1.0 (Windows tray app)", albumRequest.Headers["User-Agent"]);
            Assert.Equal("application/json", albumRequest.Headers["Accept"]);
        }

        [Fact]
        public async Task LookupAsync_WithArtistlessTrackSearchesByTitleOnlyAndResolvesTheYear()
        {
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(SearchJson)
                .EnqueueJson(AlbumJson);

            using (var lookup = new ReleaseYearLookup(handler, Clock()))
            {
                lookup.Enabled = true;
                Assert.Equal(2018, await LookupAsync(lookup, Track(artist: "")));
            }

            IReadOnlyList<RecordedRequest> requests = handler.Requests;
            Assert.Equal(2, requests.Count);
            Dictionary<string, string> query = SpotifyClient.ParseQuery(requests[0].RequestUri.Query);
            Assert.Equal("Praise The Lord (Da Shine) (feat. Skepta)", query["q"]);
            Assert.Equal("10", query["limit"]);
            Assert.Equal("https://api.deezer.com/album/64182182", requests[1].Url);
        }

        [Fact]
        public async Task LookupAsync_RetriesWithTheTitleAloneWhenTheCombinedQueryReturnsNoMatch()
        {
            const string CombinedResults =
                "{\"data\":[" +
                "{\"title\":\"ADD\",\"artist\":{\"name\":\"bbno$\"}," +
                "\"album\":{\"id\":1,\"title\":\"bbno$\"}}," +
                "{\"title\":\"Check\",\"artist\":{\"name\":\"bbno$\"}," +
                "\"album\":{\"id\":2,\"title\":\"bbno$\"}}" +
                "]}";
            const string TitleResults =
                "{\"data\":[{\"title\":\"1-800\",\"artist\":{\"name\":\"bbno$\"}," +
                "\"album\":{\"id\":810624501,\"title\":\"bbno$\"}}]}";
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(CombinedResults)
                .EnqueueJson(TitleResults)
                .EnqueueJson("{\"title\":\"bbno$\",\"release_date\":\"2025-10-17\"}");

            using (var lookup = new ReleaseYearLookup(handler, Clock()))
            {
                lookup.Enabled = true;
                Assert.Equal(2025, await LookupAsync(lookup, Track("1-800", "bbno$", "bbno$")));
            }

            IReadOnlyList<RecordedRequest> requests = handler.Requests;
            Assert.Equal(3, requests.Count);
            Assert.Equal("1-800 bbno$", SpotifyClient.ParseQuery(requests[0].RequestUri.Query)["q"]);
            Assert.Equal("1-800", SpotifyClient.ParseQuery(requests[1].RequestUri.Query)["q"]);
            Assert.Equal("https://api.deezer.com/album/810624501", requests[2].Url);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("!!!")]
        public async Task LookupAsync_WithBlankTitleMakesNoRequestOrCacheEntry(string title)
        {
            var handler = new StubHttpMessageHandler();

            using (var lookup = new ReleaseYearLookup(handler, Clock()))
            {
                lookup.Enabled = true;
                TrackInfo track = Track();
                track.Title = title;

                Assert.Null(await LookupAsync(lookup, track));
                Assert.Empty(handler.Requests);
                Assert.Equal(0, lookup.CacheCount);
            }
        }

        [Fact]
        public async Task LookupAsync_RequestsTheSpacingDelayWhenTheInjectedClockHasNotAdvanced()
        {
            var clock = Clock();
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(SearchJson)
                .EnqueueJson(AlbumJson);

            using (var lookup = new ReleaseYearLookup(handler, clock))
            {
                lookup.Enabled = true;
                Assert.Equal(2018, await LookupAsync(lookup, Track()));
            }

            // The first request never waits. The album request happens at the same clock instant,
            // so it must ask for the full 1100 ms spacing interval. The monotonic test clock
            // records the requested delay and completes it immediately, so the test does not sleep.
            IReadOnlyList<TimeSpan> delays = clock.ScheduledDelays;
            Assert.Single(delays);
            Assert.Equal(TimeSpan.FromMilliseconds(1100), delays[0]);
        }

        [Fact]
        public async Task LookupAsync_SkipsTheSpacingDelayWhenTheInjectedClockAdvancedBetweenRequests()
        {
            var clock = Clock();
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(SearchJson, onRequest: _ => clock.Advance(TimeSpan.FromMilliseconds(1100)))
                .EnqueueJson(AlbumJson);

            using (var lookup = new ReleaseYearLookup(handler, clock))
            {
                lookup.Enabled = true;
                Assert.Equal(2018, await LookupAsync(lookup, Track()));
            }

            Assert.Equal(2, handler.Requests.Count);
            Assert.Empty(clock.ScheduledDelays);
        }

        [Fact]
        public async Task LookupAsync_KeepsRequestSpacingAcrossDifferentTracks()
        {
            var clock = Clock();
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(NoMatchJson)
                .EnqueueJson(NoMatchJson);

            using (var lookup = new ReleaseYearLookup(handler, clock))
            {
                lookup.Enabled = true;
                Assert.Null(await LookupAsync(lookup, Track("Song A", "Artist", "Album")));
                Assert.Null(await LookupAsync(lookup, Track("Song B", "Artist", "Album")));
            }

            Assert.Equal(2, handler.Requests.Count);
            Assert.Equal(new[] { TimeSpan.FromMilliseconds(1100) }, clock.ScheduledDelays);
        }

        [Fact]
        public async Task LookupAsync_BackwardWallClockJumpDoesNotStretchRequestSpacing()
        {
            var clock = Clock();
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(SearchJson, onRequest: _ => clock.JumpWallClock(TimeSpan.FromDays(-2)))
                .EnqueueJson(AlbumJson);

            using (var lookup = new ReleaseYearLookup(handler, clock))
            {
                lookup.Enabled = true;
                Assert.Equal(2018, await LookupAsync(lookup, Track()));
            }

            Assert.Equal(2, handler.Requests.Count);
            Assert.Equal(new[] { TimeSpan.FromMilliseconds(1100) }, clock.ScheduledDelays);
        }

        [Fact]
        public async Task LookupAsync_WhenCanceledAfterTheSearchSkipsTheAlbumRequestAndCanBeRetried()
        {
            var handler = new StubHttpMessageHandler();
            using (var cts = new CancellationTokenSource())
            using (var lookup = new ReleaseYearLookup(handler, Clock()))
            {
                lookup.Enabled = true;
                handler.EnqueueJson(SearchJson, onRequest: _ => cts.Cancel());

                await Assert.ThrowsAnyAsync<OperationCanceledException>(
                    () => lookup.LookupAsync(Track(), cts.Token));

                Assert.Single(handler.Requests);
                Assert.Equal(0, lookup.CacheCount);

                // Cancellation is not cached as a miss or an error: a live lookup still succeeds.
                handler.EnqueueJson(SearchJson).EnqueueJson(AlbumJson);
                Assert.Equal(2018, await LookupAsync(lookup, Track()));
                Assert.Equal(3, handler.Requests.Count);
            }
        }

        [Fact]
        public async Task LookupAsync_WithAlreadyCanceledTokenMakesNoRequest()
        {
            var handler = new StubHttpMessageHandler();
            using (var cts = new CancellationTokenSource())
            using (var lookup = new ReleaseYearLookup(handler, Clock()))
            {
                lookup.Enabled = true;
                cts.Cancel();

                await Assert.ThrowsAnyAsync<OperationCanceledException>(
                    () => lookup.LookupAsync(Track(), cts.Token));

                Assert.Empty(handler.Requests);
                Assert.Equal(0, lookup.CacheCount);
            }
        }

        [Fact]
        public async Task LookupAsync_KeepsRequestSpacingAfterACanceledSearch()
        {
            var clock = Clock();
            var handler = new StubHttpMessageHandler();
            using (var cts = new CancellationTokenSource())
            using (var lookup = new ReleaseYearLookup(handler, clock))
            {
                lookup.Enabled = true;
                handler.EnqueueJson(SearchJson, onRequest: _ => cts.Cancel());

                await Assert.ThrowsAnyAsync<OperationCanceledException>(
                    () => lookup.LookupAsync(Track("Song A", "Artist", "Album"), cts.Token));
                Assert.Single(handler.Requests);

                handler.EnqueueJson(NoMatchJson);
                Assert.Null(await LookupAsync(lookup, Track("Song B", "Artist", "Album")));
            }

            // The superseded search still counts for the spacing of the next track's request.
            Assert.Equal(2, handler.Requests.Count);
            Assert.Equal(new[] { TimeSpan.FromMilliseconds(1100) }, clock.ScheduledDelays);
        }

        [Fact]
        public async Task LookupAsync_ContainsHttpErrorsAndCachesTheFailureForFiveMinutes()
        {
            var clock = Clock();
            var handler = new StubHttpMessageHandler()
                .Enqueue(HttpStatusCode.TooManyRequests, "{\"error\":{\"code\":4}}")
                .EnqueueJson(SearchJson)
                .EnqueueJson(AlbumJson);

            using (var lookup = new ReleaseYearLookup(handler, clock))
            {
                lookup.Enabled = true;

                Assert.Null(await LookupAsync(lookup, Track()));
                Assert.Single(handler.Requests);

                clock.Advance(TimeSpan.FromMinutes(4));
                Assert.Null(await LookupAsync(lookup, Track()));
                Assert.Single(handler.Requests);

                clock.Advance(TimeSpan.FromMinutes(2));
                Assert.Equal(2018, await LookupAsync(lookup, Track()));
                Assert.Equal(3, handler.Requests.Count);
            }
        }

        [Fact]
        public async Task LookupAsync_ContainsMalformedJsonAndCachesTheFailureForFiveMinutes()
        {
            var clock = Clock();
            var handler = new StubHttpMessageHandler()
                .EnqueueJson("not json")
                .EnqueueJson(SearchJson)
                .EnqueueJson(AlbumJson);

            using (var lookup = new ReleaseYearLookup(handler, clock))
            {
                lookup.Enabled = true;

                Assert.Null(await LookupAsync(lookup, Track()));
                Assert.Single(handler.Requests);
                Assert.Equal(1, lookup.CacheCount);

                clock.Advance(TimeSpan.FromMinutes(4));
                Assert.Null(await LookupAsync(lookup, Track()));
                Assert.Single(handler.Requests);

                clock.Advance(TimeSpan.FromMinutes(2));
                Assert.Equal(2018, await LookupAsync(lookup, Track()));
                Assert.Equal(3, handler.Requests.Count);
            }
        }

        [Fact]
        public async Task LookupAsync_UsesTheInjectedClockForTheCacheLifetime()
        {
            var clock = Clock();
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(SearchJson)
                .EnqueueJson(AlbumJson)
                .EnqueueJson(SearchJson)
                .EnqueueJson("{\"title\":\"TESTING\",\"release_date\":\"2019-01-01\"}");

            using (var lookup = new ReleaseYearLookup(handler, clock))
            {
                lookup.Enabled = true;

                Assert.Equal(2018, await LookupAsync(lookup, Track()));
                Assert.Equal(2, handler.Requests.Count);

                // A found year is cached for 12 hours.
                clock.Advance(TimeSpan.FromHours(11));
                Assert.Equal(2018, await LookupAsync(lookup, Track()));
                Assert.Equal(2, handler.Requests.Count);

                clock.Advance(TimeSpan.FromHours(2));
                Assert.Equal(2019, await LookupAsync(lookup, Track()));
                Assert.Equal(4, handler.Requests.Count);
            }
        }

        [Fact]
        public async Task LookupAsync_CachesAMissingYearForFifteenMinutes()
        {
            var clock = Clock();
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(NoMatchJson)
                .EnqueueJson(NoMatchJson);

            using (var lookup = new ReleaseYearLookup(handler, clock))
            {
                lookup.Enabled = true;

                Assert.Null(await LookupAsync(lookup, Track()));
                Assert.Single(handler.Requests);

                clock.Advance(TimeSpan.FromMinutes(14));
                Assert.Null(await LookupAsync(lookup, Track()));
                Assert.Single(handler.Requests);

                clock.Advance(TimeSpan.FromMinutes(2));
                Assert.Null(await LookupAsync(lookup, Track()));
                Assert.Equal(2, handler.Requests.Count);
            }
        }

        [Fact]
        public async Task LookupAsync_ReclaimsExpiredCacheEntries()
        {
            var clock = Clock();
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(NoMatchJson)
                .EnqueueJson(NoMatchJson)
                .EnqueueJson(NoMatchJson);

            using (var lookup = new ReleaseYearLookup(handler, clock))
            {
                lookup.Enabled = true;

                Assert.Null(await LookupAsync(lookup, Track("Song A", "Artist", "Album")));
                Assert.Equal(1, lookup.CacheCount);

                clock.Advance(TimeSpan.FromMinutes(16));
                Assert.Null(await LookupAsync(lookup, Track("Song B", "Artist", "Album")));
                Assert.Equal(1, lookup.CacheCount);

                Assert.Null(await LookupAsync(lookup, Track("Song A", "Artist", "Album")));
                Assert.Equal(3, handler.Requests.Count);
            }
        }

        [Fact]
        public async Task LookupAsync_BoundsTheCacheAndEvictsTheOldestEntry()
        {
            var clock = Clock();
            var handler = new StubHttpMessageHandler();
            for (int i = 0; i <= ReleaseYearLookup.MaxCacheEntries; i++)
            {
                handler.EnqueueJson(NoMatchJson);
            }

            using (var lookup = new ReleaseYearLookup(handler, clock))
            {
                lookup.Enabled = true;
                for (int i = 0; i <= ReleaseYearLookup.MaxCacheEntries; i++)
                {
                    Assert.Null(await LookupAsync(lookup, Track("Song " + i, "Artist", "Album")));
                }

                Assert.Equal(ReleaseYearLookup.MaxCacheEntries, lookup.CacheCount);
                int requestsAtCap = handler.Requests.Count;
                Assert.Equal(ReleaseYearLookup.MaxCacheEntries + 1, requestsAtCap);

                // The newest entry survived the cap.
                Assert.Null(await LookupAsync(lookup,
                    Track("Song " + ReleaseYearLookup.MaxCacheEntries, "Artist", "Album")));
                Assert.Equal(requestsAtCap, handler.Requests.Count);

                // The oldest entry was evicted, so the next lookup requests it again.
                handler.EnqueueJson(NoMatchJson);
                Assert.Null(await LookupAsync(lookup, Track("Song 0", "Artist", "Album")));
                Assert.Equal(requestsAtCap + 1, handler.Requests.Count);
                Assert.Equal(ReleaseYearLookup.MaxCacheEntries, lookup.CacheCount);
            }
        }

        [Fact]
        public void Dispose_DoesNotDisposeTheCallerOwnedHandler()
        {
            var handler = new StubHttpMessageHandler();

            using (var lookup = new ReleaseYearLookup(handler))
            {
                Assert.False(handler.Disposed);
            }

            Assert.False(handler.Disposed);
        }
    }
}
