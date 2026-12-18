using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Tasks;
using Xunit;
using NowPlaying.Core;
using NowPlaying.Infrastructure.Spotify;
using NowPlaying.Infrastructure.Storage;
using NowPlaying.Properties;

namespace NowPlaying.Tests
{
    /// <summary>
    /// Covers queue parsing and prefetch using stub Spotify HTTP and a temporary media cache.
    /// Artwork reconciliation is covered separately by MediaCacheTests.
    /// </summary>
    public sealed class SpotifyQueuePrefetchTests
    {
        private const string TokenJson =
            "{\"access_token\":\"access-1\",\"token_type\":\"Bearer\",\"expires_in\":3600}";

        private const string NextItemJson =
            "{\"id\":\"next-456\",\"type\":\"track\",\"name\":\"Next Song\"," +
            "\"duration_ms\":180000,\"artists\":[{\"name\":\"Next Artist\"}]," +
            "\"album\":{\"name\":\"Next Album\",\"release_date\":\"2020-02-02\"," +
            "\"images\":[{\"url\":\"https://i.scdn.co/image/next-cover\",\"width\":640}]}}";

        private const string NextQueueJson =
            "{\"currently_playing\":{\"id\":\"current-123\",\"type\":\"track\",\"name\":\"Current\"}," +
            "\"queue\":[" + NextItemJson +
            ",{\"id\":\"other-789\",\"type\":\"track\",\"name\":\"Other Song\"}]}";

        private static readonly byte[] CoverBytes = { 0xFF, 0xD8, 0xFF, 0xE0, 0x01, 0x02 };

        private static string NextPlaybackJson()
        {
            return "{\"is_playing\":true,\"progress_ms\":0,\"currently_playing_type\":\"track\"," +
                   "\"item\":" + NextItemJson + "}";
        }

        private static UserSettings ConnectedConfig()
        {
            var config = new UserSettings
            {
                SpotifyClientId = SpotifyClient.ClientId,
                GrantedScopes =
                    "user-read-currently-playing user-read-playback-state user-modify-playback-state " +
                    "user-read-private user-library-read user-library-modify " +
                    "playlist-read-private playlist-read-collaborative " +
                    "playlist-modify-public playlist-modify-private"
            };
            config.SetRefreshToken("refresh-token");
            return config;
        }

        private static StubTimeProvider Clock()
        {
            return new StubTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        }

        [Fact]
        public void ParseQueueNext_ReadsTheHeadTrackAndIgnoresLaterEntries()
        {
            TrackInfo info = SpotifyClient.ParseQueueNext(NextQueueJson);

            Assert.NotNull(info);
            Assert.True(info.HasSession);
            Assert.Equal("api", info.Source);
            Assert.Equal(PlaybackItemKind.Track, info.ItemKind);
            Assert.Equal("Next Song", info.Title);
            Assert.Equal("Next Artist", info.Artist);
            Assert.Equal("Next Album", info.Album);
            Assert.Equal(2020, info.Year);
            Assert.Equal(180000d, info.DurationMs);
            Assert.Equal("next-456", info.SpotifyId);
            Assert.Equal("https://i.scdn.co/image/next-cover", info.CoverUrl);
            Assert.False(info.IsPlaying);
            Assert.Equal(0, info.Progress);
        }

        [Fact]
        public void ParseQueueNext_ReadsAPodcastEpisode()
        {
            const string json =
                "{\"queue\":[{\"id\":\"episode-1\",\"type\":\"episode\",\"name\":\"Episode 12\"," +
                "\"duration_ms\":120000,\"show\":{\"name\":\"A Podcast\",\"publisher\":\"Publisher\"," +
                "\"images\":[{\"url\":\"https://i.scdn.co/image/show\",\"width\":300}]}}]}";

            TrackInfo info = SpotifyClient.ParseQueueNext(json);

            Assert.NotNull(info);
            Assert.Equal(PlaybackItemKind.Episode, info.ItemKind);
            Assert.Equal("Episode 12", info.Title);
            Assert.Equal("Publisher", info.Artist);
            Assert.Equal("A Podcast", info.Album);
            Assert.Equal("https://i.scdn.co/image/show", info.CoverUrl);
            Assert.Equal(string.Empty, info.SpotifyId ?? string.Empty);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("{}")]
        [InlineData("{\"queue\":[]}")]
        [InlineData("{\"queue\":[null]}")]
        [InlineData("[]")]
        public void ParseQueueNext_WithoutAQueueHeadReturnsNull(string json)
        {
            Assert.Null(SpotifyClient.ParseQueueNext(json));
        }

        [Fact]
        public async Task PrefetchNextTrackAsync_CachesTheQueueHeadMetadataAndCover()
        {
            using (var temp = new TempDirectory())
            {
                using var cache = new MediaCache(temp.Path);
                var handler = new StubHttpMessageHandler()
                    .EnqueueJson(TokenJson)
                    .EnqueueJson(NextQueueJson)
                    .Enqueue(request => new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new ByteArrayContent(CoverBytes)
                    });

                TrackInfo prefetched;
                using (var client = new SpotifyClient(ConnectedConfig(), cache, handler, Clock()))
                {
                    prefetched = await client.PrefetchNextTrackAsync();
                }

                Assert.NotNull(prefetched);
                Assert.Equal("Next Song", prefetched.Title);
                Assert.True(prefetched.HasCover);
                Assert.Equal(CoverBytes, prefetched.CoverBytes);
                Assert.Equal(3, handler.Requests.Count);
                Assert.Equal("https://api.spotify.com/v1/me/player/queue", handler.Requests[1].Url);
                Assert.Equal(HttpMethod.Get, handler.Requests[1].Method);
                Assert.Equal("Bearer access-1", handler.Requests[1].Headers["Authorization"]);
                Assert.Equal("https://i.scdn.co/image/next-cover", handler.Requests[2].Url);
                Assert.False(handler.Requests[2].Headers.ContainsKey("Authorization"));

                // A fresh cache instance and client must find the preloaded data on disk, so the
                // first playback poll needs only the API response and no cover download.
                cache.Dispose();
                using var restoredCache = new MediaCache(temp.Path);
                var playbackHandler = new StubHttpMessageHandler()
                    .EnqueueJson(TokenJson)
                    .EnqueueJson(NextPlaybackJson());
                using (var client = new SpotifyClient(ConnectedConfig(), restoredCache,
                           playbackHandler, Clock()))
                {
                    TrackInfo playing = await client.GetNowPlayingAsync();

                    Assert.NotNull(playing);
                    Assert.Equal("Next Song", playing.Title);
                    Assert.Equal("next-456", playing.SpotifyId);
                    Assert.Equal(2020, playing.Year);
                    Assert.True(playing.HasCover);
                    Assert.Equal(CoverBytes, playing.CoverBytes);
                }

                Assert.Equal(2, playbackHandler.Requests.Count);
            }
        }

        [Fact]
        public async Task PrefetchNextTrackAsync_WithAnEmptyQueueMakesNoCoverRequest()
        {
            using (var temp = new TempDirectory())
            {
                using var cache = new MediaCache(temp.Path);
                var handler = new StubHttpMessageHandler()
                    .EnqueueJson(TokenJson)
                    .EnqueueJson("{\"queue\":[]}");

                using (var client = new SpotifyClient(ConnectedConfig(), cache, handler, Clock()))
                {
                    Assert.Null(await client.PrefetchNextTrackAsync());
                }

                Assert.Equal(2, handler.Requests.Count);
            }
        }

        [Fact]
        public async Task PrefetchNextTrackAsync_DoesNotCacheALocalFile()
        {
            using (var temp = new TempDirectory())
            {
                const string json =
                    "{\"queue\":[{\"id\":\"local-1\",\"type\":\"track\",\"is_local\":true," +
                    "\"name\":\"Local Song\",\"duration_ms\":180000," +
                    "\"artists\":[{\"name\":\"Artist\"}]," +
                    "\"album\":{\"name\":\"Album\",\"images\":[{\"url\":\"" +
                    "https://i.scdn.co/image/local\",\"width\":640}]}}]}";
                using var cache = new MediaCache(temp.Path);
                var handler = new StubHttpMessageHandler()
                    .EnqueueJson(TokenJson)
                    .EnqueueJson(json);

                using (var client = new SpotifyClient(ConnectedConfig(), cache, handler, Clock()))
                {
                    Assert.Null(await client.PrefetchNextTrackAsync());
                }

                Assert.Equal(2, handler.Requests.Count);
                TrackInfo local = SpotifyClient.ParseQueueNext(json);
                Assert.NotNull(local);
                Assert.False(await cache.TryEnrichAsync(local));
            }
        }

        [Fact]
        public async Task PrefetchNextTrackAsync_WithoutMediaCacheMakesNoRequest()
        {
            var handler = new StubHttpMessageHandler();
            using (var client = new SpotifyClient(ConnectedConfig(), null, handler, Clock()))
            {
                Assert.Null(await client.PrefetchNextTrackAsync());
            }

            Assert.Empty(handler.Requests);
        }

        [Fact]
        public async Task PrefetchNextTrackAsync_HonorsARateLimitResponse()
        {
            using (var temp = new TempDirectory())
            {
                using var cache = new MediaCache(temp.Path);
                var handler = new StubHttpMessageHandler()
                    .EnqueueJson(TokenJson)
                    .Enqueue(HttpStatusCode.TooManyRequests, string.Empty,
                        configure: response =>
                            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(30)));

                using (var client = new SpotifyClient(ConnectedConfig(), cache, handler, Clock()))
                {
                    Assert.Null(await client.PrefetchNextTrackAsync());
                    Assert.True(client.IsRateLimited);
                }

                Assert.Equal(2, handler.Requests.Count);
            }
        }
    }
}
