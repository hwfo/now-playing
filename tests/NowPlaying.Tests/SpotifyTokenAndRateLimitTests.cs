using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace NowPlaying.Tests
{
    /// <summary>
    /// Tests for task 010: token-endpoint failure classification, reconnect-required state,
    /// token 429/5xx backoff, authoritative Retry-After handling, and epoch-safe API rate limits.
    /// Everything goes through <see cref="StubHttpMessageHandler"/> and a fake clock; no socket,
    /// browser, Spotify account or real settings file is involved.
    /// </summary>
    public sealed class SpotifyTokenAndRateLimitTests
    {
        private const string ConfigScope = "user-read-currently-playing";

        private const string TokenJson =
            "{\"access_token\":\"access-1\",\"token_type\":\"Bearer\",\"expires_in\":3600}";

        private const string RotatedTokenJson =
            "{\"access_token\":\"access-2\",\"refresh_token\":\"rotated-refresh\"," +
            "\"token_type\":\"Bearer\",\"expires_in\":3600,\"scope\":\"" + ConfigScope + "\"}";

        private const string PlaybackJson =
            "{\"is_playing\":true,\"progress_ms\":0,\"currently_playing_type\":\"track\"," +
            "\"item\":{\"id\":\"track-123\",\"type\":\"track\",\"name\":\"Song\"," +
            "\"duration_ms\":200000,\"artists\":[{\"name\":\"Artist\"}]," +
            "\"album\":{\"name\":\"Album\",\"images\":[]}}}";

        private static string TokenErrorJson(string errorCode)
        {
            return "{\"error\":\"" + errorCode + "\",\"error_description\":\"test\"}";
        }

        private static AppConfig ConnectedConfig(string path = null)
        {
            AppConfig config = string.IsNullOrEmpty(path) ? new AppConfig() : AppConfig.Load(path);
            config.SpotifyClientId = "client-id";
            config.GrantedScopes = ConfigScope;
            config.SetRefreshToken("refresh-token");
            return config;
        }

        private static StubTimeProvider Clock()
        {
            return new StubTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        }

        private static HttpResponseMessage RateLimited(TimeSpan? retryAfter)
        {
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests)
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json")
            };
            if (retryAfter.HasValue)
            {
                response.Headers.RetryAfter = new RetryConditionHeaderValue(retryAfter.Value);
            }
            return response;
        }

        private static HttpResponseMessage RateLimitedUntil(DateTimeOffset date)
        {
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests)
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json")
            };
            response.Headers.RetryAfter = new RetryConditionHeaderValue(date);
            return response;
        }

        private static string PlaylistItemsJson(int itemCount, int total)
        {
            var builder = new StringBuilder();
            builder.Append("{\"total\":").Append(total).Append(",\"items\":[");
            for (int i = 0; i < itemCount; i++)
            {
                if (i > 0) builder.Append(',');
                builder.Append("{\"item\":{\"id\":\"track-").Append(i).Append("\",\"type\":\"track\"}}");
            }
            builder.Append("]}");
            return builder.ToString();
        }

        // ---------- Classification ----------

        [Theory]
        [InlineData(400, "invalid_grant", (int)TokenErrorKind.InvalidGrant)]
        [InlineData(401, "invalid_client", (int)TokenErrorKind.InvalidClient)]
        [InlineData(400, "unauthorized_client", (int)TokenErrorKind.UnauthorizedClient)]
        [InlineData(429, "", (int)TokenErrorKind.RateLimited)]
        [InlineData(503, "invalid_grant", (int)TokenErrorKind.ServerError)]
        [InlineData(500, "", (int)TokenErrorKind.ServerError)]
        [InlineData(400, "invalid_request", (int)TokenErrorKind.Rejected)]
        [InlineData(403, "invalid_scope", (int)TokenErrorKind.Rejected)]
        [InlineData(401, "", (int)TokenErrorKind.InvalidClient)]
        public void ClassifyTokenFailure_UsesStatusAndErrorCode(int statusCode, string errorCode,
            int expected)
        {
            Assert.Equal((TokenErrorKind)expected,
                SpotifyClient.ClassifyTokenFailure((HttpStatusCode)statusCode, errorCode));
        }

        [Theory]
        [InlineData((int)TokenErrorKind.InvalidGrant, true)]
        [InlineData((int)TokenErrorKind.InvalidClient, true)]
        [InlineData((int)TokenErrorKind.UnauthorizedClient, true)]
        [InlineData((int)TokenErrorKind.RateLimited, false)]
        [InlineData((int)TokenErrorKind.ServerError, false)]
        [InlineData((int)TokenErrorKind.Rejected, false)]
        [InlineData((int)TokenErrorKind.MalformedResponse, false)]
        public void IsAuthenticationFailure_IdentifiesOnlyUnrecoverableAuthErrors(int kind,
            bool expected)
        {
            Assert.Equal(expected, SpotifyClient.IsAuthenticationFailure((TokenErrorKind)kind));
        }

        // ---------- Reconnect state and token error handling ----------

        [Theory]
        [InlineData(400, "invalid_grant", "expired or was revoked")]
        [InlineData(401, "invalid_client", "client ID")]
        [InlineData(400, "unauthorized_client", "client ID")]
        public async Task GetNowPlayingAsync_RefreshAuthFailureClearsTokenKeepsClientIdAndRequiresReconnect(
            int statusCode, string errorCode, string expectedReason)
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                AppConfig config = ConnectedConfig(path);
                var handler = new StubHttpMessageHandler()
                    .EnqueueJson(TokenErrorJson(errorCode), (HttpStatusCode)statusCode);
                var clock = Clock();

                using (var client = new SpotifyClient(config, null, handler, clock))
                {
                    int notifications = 0;
                    client.ConnectionChanged += (sender, args) => notifications++;
                    Assert.False(client.ReconnectRequired);
                    Assert.Null(client.ReconnectReason);
                    Assert.True(client.IsConnected);

                    Assert.Null(await client.GetNowPlayingAsync());

                    Assert.True(client.ReconnectRequired);
                    Assert.Contains(expectedReason, client.ReconnectReason);
                    Assert.DoesNotContain("refresh-token", client.ReconnectReason);
                    Assert.False(client.IsConnected);
                    Assert.False(client.IsRateLimited);
                    Assert.False(config.ShouldUseSpotifyApi(client.IsConnected));
                    Assert.Null(config.GetRefreshToken());
                    Assert.Equal("client-id", config.SpotifyClientId);
                    Assert.Equal(ConfigScope, config.GrantedScopes);
                    Assert.Equal(1, notifications);
                    Assert.Single(handler.Requests); // token refresh only, no playback request

                    // A later poll must fail fast locally: no repeated token or API request.
                    Assert.Null(await client.GetNowPlayingAsync());
                    Assert.Single(handler.Requests);
                    Assert.Equal(1, notifications);
                }

                ConfigLoadResult reloaded = AppConfig.LoadWithResult(path);
                Assert.Equal(ConfigLoadStatus.Loaded, reloaded.Status);
                Assert.Equal("client-id", reloaded.Config.SpotifyClientId);
                Assert.Null(reloaded.Config.GetRefreshToken());
                Assert.False(reloaded.Config.HasSpotifyConnection);
            }
        }

        [Fact]
        public async Task GetNowPlayingAsync_AfterAuthFailure_CompleteLoginRecoversAndNotifies()
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                AppConfig config = ConnectedConfig(path);
                var handler = new StubHttpMessageHandler()
                    .EnqueueJson(TokenErrorJson("invalid_grant"), HttpStatusCode.BadRequest)
                    .EnqueueJson(RotatedTokenJson)
                    .EnqueueJson(PlaybackJson);

                using (var client = new SpotifyClient(config, null, handler, Clock()))
                {
                    int notifications = 0;
                    client.ConnectionChanged += (sender, args) => notifications++;

                    Assert.Null(await client.GetNowPlayingAsync());
                    Assert.True(client.ReconnectRequired);
                    Assert.Equal(1, notifications);

                    await client.CompleteLoginAsync("client-id", "code-123", "verifier-456");

                    Assert.False(client.ReconnectRequired);
                    Assert.Null(client.ReconnectReason);
                    Assert.True(client.IsConnected);
                    Assert.Equal("rotated-refresh", config.GetRefreshToken());
                    Assert.Equal(2, notifications);

                    TrackInfo info = await client.GetNowPlayingAsync();
                    Assert.NotNull(info);
                    Assert.Equal("track-123", info.SpotifyId);
                }

                Assert.Equal(3, handler.Requests.Count); // failed refresh, token exchange, playback
            }
        }

        [Fact]
        public async Task Disconnect_AfterAuthFailure_ClearsReconnectStateAndNotifies()
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                AppConfig config = ConnectedConfig(path);
                var handler = new StubHttpMessageHandler()
                    .EnqueueJson(TokenErrorJson("invalid_grant"), HttpStatusCode.BadRequest);

                using (var client = new SpotifyClient(config, null, handler, Clock()))
                {
                    int notifications = 0;
                    client.ConnectionChanged += (sender, args) => notifications++;

                    Assert.Null(await client.GetNowPlayingAsync());
                    Assert.True(client.ReconnectRequired);
                    Assert.Equal(1, notifications);

                    Assert.True(client.Disconnect());

                    Assert.False(client.ReconnectRequired);
                    Assert.Null(client.ReconnectReason);
                    Assert.False(client.IsConnected);
                    Assert.Equal(2, notifications);
                    Assert.Equal(string.Empty, config.SpotifyClientId);
                }
            }
        }

        [Fact]
        public async Task GetNowPlayingAsync_RefreshScopeChangeRaisesConnectionChanged()
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                AppConfig config = ConnectedConfig(path);
                config.GrantedScopes = "old-scope";
                var handler = new StubHttpMessageHandler()
                    .EnqueueJson(RotatedTokenJson)
                    .EnqueueJson(PlaybackJson);

                using (var client = new SpotifyClient(config, null, handler, Clock()))
                {
                    int notifications = 0;
                    client.ConnectionChanged += (sender, args) => notifications++;

                    Assert.NotNull(await client.GetNowPlayingAsync());

                    Assert.Equal(1, notifications);
                    Assert.Equal(ConfigScope, config.GrantedScopes);
                    Assert.True(client.IsConnected);
                }
            }
        }

        [Fact]
        public async Task GetNowPlayingAsync_TokenInvalidRequest_BacksOffWithoutClearingTheToken()
        {
            var clock = Clock();
            AppConfig config = ConnectedConfig();
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(TokenErrorJson("invalid_request"), HttpStatusCode.BadRequest)
                .EnqueueJson(TokenJson)
                .EnqueueJson(PlaybackJson);

            using (var client = new SpotifyClient(config, null, handler, clock))
            {
                Assert.Null(await client.GetNowPlayingAsync());
                Assert.Single(handler.Requests);
                Assert.True(client.IsRateLimited);
                Assert.False(client.ReconnectRequired);
                Assert.True(client.IsConnected);
                Assert.Equal("refresh-token", config.GetRefreshToken());

                clock.Advance(TimeSpan.FromSeconds(59));
                Assert.True(client.IsRateLimited);
                Assert.Single(handler.Requests);

                clock.Advance(TimeSpan.FromSeconds(2));
                Assert.False(client.IsRateLimited);
                TrackInfo info = await client.GetNowPlayingAsync();
                Assert.NotNull(info);
                Assert.Equal(3, handler.Requests.Count);
            }
        }

        // ---------- Token endpoint 429 / 5xx backoff ----------

        [Fact]
        public async Task GetNowPlayingAsync_TokenRateLimit_HonorsRetryAfterAndStopsRetrying()
        {
            var clock = Clock();
            AppConfig config = ConnectedConfig();
            var handler = new StubHttpMessageHandler()
                .EnqueueAsync(request => Task.FromResult(RateLimited(TimeSpan.FromSeconds(120))))
                .EnqueueJson(TokenJson)
                .EnqueueJson(PlaybackJson);

            using (var client = new SpotifyClient(config, null, handler, clock))
            {
                Assert.Null(await client.GetNowPlayingAsync());
                Assert.Single(handler.Requests);
                Assert.True(client.IsRateLimited);
                Assert.False(client.ReconnectRequired);
                Assert.True(client.IsConnected);

                clock.Advance(TimeSpan.FromSeconds(119));
                Assert.Null(await client.GetNowPlayingAsync());
                Assert.Single(handler.Requests); // no token retry or API request during backoff

                clock.Advance(TimeSpan.FromSeconds(2));
                TrackInfo info = await client.GetNowPlayingAsync();
                Assert.NotNull(info);
                Assert.Equal(3, handler.Requests.Count);
            }
        }

        [Fact]
        public async Task GetNowPlayingAsync_TokenRateLimit_ShortRetryAfterIsNotRaisedToSixtySeconds()
        {
            var clock = Clock();
            AppConfig config = ConnectedConfig();
            var handler = new StubHttpMessageHandler()
                .EnqueueAsync(request => Task.FromResult(RateLimited(TimeSpan.FromSeconds(5))))
                .EnqueueJson(TokenJson)
                .EnqueueJson(PlaybackJson);

            using (var client = new SpotifyClient(config, null, handler, clock))
            {
                Assert.Null(await client.GetNowPlayingAsync());
                Assert.True(client.IsRateLimited);

                clock.Advance(TimeSpan.FromSeconds(4));
                Assert.True(client.IsRateLimited);

                clock.Advance(TimeSpan.FromSeconds(2));
                Assert.False(client.IsRateLimited);
                Assert.NotNull(await client.GetNowPlayingAsync());
                Assert.Equal(3, handler.Requests.Count);
            }
        }

        [Fact]
        public async Task GetNowPlayingAsync_TokenRateLimit_WithHttpDateRetryAfterIsHonored()
        {
            var clock = Clock();
            AppConfig config = ConnectedConfig();
            var retryAt = new DateTimeOffset(2026, 1, 1, 0, 1, 30, TimeSpan.Zero);
            var handler = new StubHttpMessageHandler()
                .EnqueueAsync(request => Task.FromResult(RateLimitedUntil(retryAt)))
                .EnqueueJson(TokenJson)
                .EnqueueJson(PlaybackJson);

            using (var client = new SpotifyClient(config, null, handler, clock))
            {
                Assert.Null(await client.GetNowPlayingAsync());
                Assert.True(client.IsRateLimited);

                clock.Advance(TimeSpan.FromSeconds(89));
                Assert.True(client.IsRateLimited);

                clock.Advance(TimeSpan.FromSeconds(2));
                Assert.False(client.IsRateLimited);
                Assert.NotNull(await client.GetNowPlayingAsync());
                Assert.Equal(3, handler.Requests.Count);
            }
        }

        [Fact]
        public async Task GetNowPlayingAsync_TokenServerError_UsesExponentialBackoffWhenRetryAfterIsAbsent()
        {
            var clock = Clock();
            AppConfig config = ConnectedConfig();
            var handler = new StubHttpMessageHandler()
                .Enqueue(HttpStatusCode.ServiceUnavailable, "unavailable")
                .Enqueue(HttpStatusCode.BadGateway, "bad gateway")
                .EnqueueJson(TokenJson)
                .EnqueueJson(PlaybackJson);

            using (var client = new SpotifyClient(config, null, handler, clock))
            {
                // First 5xx: 60 s backoff with no Retry-After header.
                Assert.Null(await client.GetNowPlayingAsync());
                Assert.Single(handler.Requests);
                Assert.True(client.IsRateLimited);
                Assert.False(client.ReconnectRequired);
                Assert.True(client.IsConnected);

                clock.Advance(TimeSpan.FromSeconds(59));
                Assert.True(client.IsRateLimited);
                Assert.Single(handler.Requests);

                clock.Advance(TimeSpan.FromSeconds(2));
                Assert.False(client.IsRateLimited);

                // Second 5xx: exponential state doubles to 120 s.
                Assert.Null(await client.GetNowPlayingAsync());
                Assert.Equal(2, handler.Requests.Count);
                Assert.True(client.IsRateLimited);

                clock.Advance(TimeSpan.FromSeconds(119));
                Assert.True(client.IsRateLimited);
                Assert.Equal(2, handler.Requests.Count);

                clock.Advance(TimeSpan.FromSeconds(2));
                Assert.False(client.IsRateLimited);
                Assert.NotNull(await client.GetNowPlayingAsync());
                Assert.Equal(4, handler.Requests.Count); // token 503, token 502, token OK, playback
            }
        }

        // ---------- Authoritative API Retry-After ----------

        [Fact]
        public async Task GetNowPlayingAsync_RetryAfterDeltaShort_IsNotRaisedToSixtySeconds()
        {
            var clock = Clock();
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(TokenJson)
                .EnqueueAsync(request => Task.FromResult(RateLimited(TimeSpan.FromSeconds(5))))
                .EnqueueJson(PlaybackJson);

            using (var client = new SpotifyClient(ConnectedConfig(), null, handler, clock))
            {
                Assert.Null(await client.GetNowPlayingAsync());
                Assert.True(client.IsRateLimited);

                clock.Advance(TimeSpan.FromSeconds(4));
                Assert.True(client.IsRateLimited);

                clock.Advance(TimeSpan.FromSeconds(2));
                Assert.False(client.IsRateLimited);

                Assert.NotNull(await client.GetNowPlayingAsync());
                Assert.Equal(3, handler.Requests.Count);
            }
        }

        [Fact]
        public async Task GetNowPlayingAsync_RetryAfterLong_IsCappedAtOneHour()
        {
            var clock = Clock();
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(TokenJson)
                .EnqueueAsync(request => Task.FromResult(RateLimited(TimeSpan.FromSeconds(7200))));

            using (var client = new SpotifyClient(ConnectedConfig(), null, handler, clock))
            {
                Assert.Null(await client.GetNowPlayingAsync());
                Assert.True(client.IsRateLimited);

                clock.Advance(TimeSpan.FromSeconds(SpotifyClient.MaxRateLimitBackoffSeconds - 1));
                Assert.True(client.IsRateLimited);

                clock.Advance(TimeSpan.FromSeconds(2));
                Assert.False(client.IsRateLimited);
            }
        }

        [Fact]
        public async Task GetNowPlayingAsync_RetryAfterHttpDate_IsHonored()
        {
            var clock = Clock();
            var retryAt = new DateTimeOffset(2026, 1, 1, 0, 1, 30, TimeSpan.Zero);
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(TokenJson)
                .EnqueueAsync(request => Task.FromResult(RateLimitedUntil(retryAt)))
                .EnqueueJson(PlaybackJson);

            using (var client = new SpotifyClient(ConnectedConfig(), null, handler, clock))
            {
                Assert.Null(await client.GetNowPlayingAsync());
                Assert.True(client.IsRateLimited);

                clock.Advance(TimeSpan.FromSeconds(89));
                Assert.True(client.IsRateLimited);

                clock.Advance(TimeSpan.FromSeconds(2));
                Assert.False(client.IsRateLimited);
                Assert.NotNull(await client.GetNowPlayingAsync());
                Assert.Equal(3, handler.Requests.Count);
            }
        }

        [Fact]
        public async Task GetNowPlayingAsync_RetryAfterAbsent_UsesExponentialBackoff()
        {
            var clock = Clock();
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(TokenJson)
                .EnqueueAsync(request => Task.FromResult(RateLimited(null)))
                .EnqueueAsync(request => Task.FromResult(RateLimited(null)))
                .EnqueueJson(PlaybackJson);

            using (var client = new SpotifyClient(ConnectedConfig(), null, handler, clock))
            {
                // First 429 without Retry-After: 60 s.
                Assert.Null(await client.GetNowPlayingAsync());
                Assert.True(client.IsRateLimited);

                clock.Advance(TimeSpan.FromSeconds(59));
                Assert.True(client.IsRateLimited);

                clock.Advance(TimeSpan.FromSeconds(2));
                Assert.False(client.IsRateLimited);

                // Second 429 without Retry-After: 120 s.
                Assert.Null(await client.GetNowPlayingAsync());
                Assert.True(client.IsRateLimited);

                clock.Advance(TimeSpan.FromSeconds(119));
                Assert.True(client.IsRateLimited);

                clock.Advance(TimeSpan.FromSeconds(2));
                Assert.False(client.IsRateLimited);

                Assert.NotNull(await client.GetNowPlayingAsync());
                Assert.Equal(4, handler.Requests.Count); // token + three playback requests
            }
        }

        // ---------- Rate-limit epoch and in-flight concurrency ----------

        [Fact]
        public async Task GetNowPlayingAsync_OlderSuccessDoesNotClearANewerRateLimit()
        {
            var clock = Clock();
            var firstStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var firstResponse = new TaskCompletionSource<HttpResponseMessage>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(TokenJson)
                .EnqueueAsync(request =>
                {
                    firstStarted.TrySetResult(true);
                    return firstResponse.Task;
                })
                .EnqueueAsync(request => Task.FromResult(RateLimited(TimeSpan.FromSeconds(120))));

            using (var client = new SpotifyClient(ConnectedConfig(), null, handler, clock))
            {
                Task<TrackInfo> first = client.GetNowPlayingAsync();
                await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

                // A second request hits a 429 while the first request is still in flight.
                Assert.Null(await client.GetNowPlayingAsync());
                Assert.True(client.IsRateLimited);
                Assert.Equal(3, handler.Requests.Count); // token, first playback, second playback

                // The older request now succeeds; it started before the 429, so it must not clear it.
                firstResponse.TrySetResult(StubHttpMessageHandler.JsonResponse(PlaybackJson));
                TrackInfo info = await first;
                Assert.NotNull(info);
                Assert.Equal("track-123", info.SpotifyId);
                Assert.True(client.IsRateLimited);

                clock.Advance(TimeSpan.FromSeconds(119));
                Assert.True(client.IsRateLimited);

                clock.Advance(TimeSpan.FromSeconds(2));
                Assert.False(client.IsRateLimited);
            }
        }

        // ---------- Pagination honors a limit set by a concurrent request ----------

        [Fact]
        public async Task GetEditablePlaylistsAsync_StopsPaginationWhenAnotherRequestSetsRateLimit()
        {
            var clock = Clock();
            var pageOneStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var releasePageOne = new TaskCompletionSource<HttpResponseMessage>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(TokenJson)
                .EnqueueJson("{\"id\":\"me\"}")
                .EnqueueAsync(request =>
                {
                    pageOneStarted.TrySetResult(true);
                    return releasePageOne.Task;
                })
                .EnqueueAsync(request => Task.FromResult(RateLimited(TimeSpan.FromSeconds(120))));

            using (var client = new SpotifyClient(ConnectedConfig(), null, handler, clock))
            {
                Task<List<PlaylistInfo>> listing = client.GetEditablePlaylistsAsync();
                await pageOneStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

                // Another request hits a 429 while the first playlist page is still in flight.
                Assert.Null(await client.GetNowPlayingAsync());
                Assert.True(client.IsRateLimited);

                releasePageOne.TrySetResult(StubHttpMessageHandler.JsonResponse(
                    "{\"next\":\"https://api.spotify.com/v1/me/playlists?offset=50&limit=50\"," +
                    "\"items\":[{\"id\":\"p1\",\"name\":\"P1\",\"snapshot_id\":\"s1\"," +
                    "\"owner\":{\"id\":\"me\"}}]}"));

                Assert.Null(await listing);
                Assert.True(client.IsRateLimited);
                Assert.Equal(4, handler.Requests.Count); // token, /me, page 1, playback 429
                Assert.DoesNotContain(handler.Requests, request => request.Url.Contains("offset=50"));
            }
        }

        [Fact]
        public async Task GetPlaylistTrackIdsAsync_StopsPaginationWhenRateLimitedDuringTheDelay()
        {
            var clock = Clock();
            var time = new GatedTimeProvider(clock);
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(TokenJson)
                .EnqueueJson(PlaylistItemsJson(50, 100))
                .EnqueueAsync(request => Task.FromResult(RateLimited(TimeSpan.FromSeconds(120))));

            using (var client = new SpotifyClient(ConnectedConfig(), null, handler, time))
            {
                Task<PlaylistTrackIdsResult> scan = client.GetPlaylistTrackIdsAsync("playlist-1");
                await time.TimerStarted.Task.WaitAsync(TimeSpan.FromSeconds(5),
                    TestContext.Current.CancellationToken);

                // Another request sets the limit while the pagination delay is still pending.
                Assert.Null(await client.GetNowPlayingAsync());
                Assert.True(client.IsRateLimited);

                time.ReleaseTimer.TrySetResult(true);

                Assert.Null(await scan);
                Assert.True(client.IsRateLimited);
                Assert.Equal(3, handler.Requests.Count); // token, page 1, playback 429
                Assert.DoesNotContain(handler.Requests, request => request.Url.Contains("offset=50"));
            }
        }

        [Fact]
        public async Task IsTrackSavedAsync_StopsRetryingAfterUnauthorizedWhenAnotherRequestSetsRateLimit()
        {
            var clock = Clock();
            var libraryStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var library401 = new TaskCompletionSource<HttpResponseMessage>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(TokenJson)
                .EnqueueAsync(request =>
                {
                    libraryStarted.TrySetResult(true);
                    return library401.Task;
                })
                .EnqueueAsync(request => Task.FromResult(RateLimited(TimeSpan.FromSeconds(120))));

            using (var client = new SpotifyClient(ConnectedConfig(), null, handler, clock))
            {
                Task<bool?> saved = client.IsTrackSavedAsync("track-123");
                await libraryStarted.Task.WaitAsync(TimeSpan.FromSeconds(5),
                    TestContext.Current.CancellationToken);

                // Another request gets a 429 while the library request is waiting for its 401.
                Assert.Null(await client.GetNowPlayingAsync());
                Assert.True(client.IsRateLimited);

                // The 401 would normally trigger a token refresh and one retry; the active limit
                // must stop that before another token or library request is sent.
                library401.TrySetResult(StubHttpMessageHandler.JsonResponse("{}", HttpStatusCode.Unauthorized));
                Assert.Null(await saved);
                Assert.True(client.IsRateLimited);
                Assert.Equal(3, handler.Requests.Count); // token, library request, playback 429
                Assert.Single(handler.Requests, request => request.Url.Contains("/me/library/contains"));
            }
        }

        // ---------- 401 refresh-once and token rotation are preserved ----------

        [Fact]
        public async Task GetNowPlayingAsync_UnauthorizedStillRefreshesOnceAndPersistsTheRotatedToken()
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                AppConfig config = ConnectedConfig(path);
                var handler = new StubHttpMessageHandler()
                    .EnqueueJson(TokenJson)
                    .Enqueue(HttpStatusCode.Unauthorized)
                    .EnqueueJson(RotatedTokenJson)
                    .EnqueueJson(PlaybackJson);

                using (var client = new SpotifyClient(config, null, handler, Clock()))
                {
                    TrackInfo info = await client.GetNowPlayingAsync();
                    Assert.NotNull(info);
                    Assert.Equal("track-123", info.SpotifyId);
                }

                Assert.Equal(4, handler.Requests.Count);
                Assert.Equal("Bearer access-1", handler.Requests[1].Headers["Authorization"]);
                Assert.Equal("Bearer access-2", handler.Requests[3].Headers["Authorization"]);
                Dictionary<string, string> refreshForm =
                    SpotifyClient.ParseQuery(handler.Requests[2].Body);
                Assert.Equal("refresh_token", refreshForm["grant_type"]);
                Assert.Equal("refresh-token", refreshForm["refresh_token"]);

                ConfigLoadResult reloaded = AppConfig.LoadWithResult(path);
                Assert.Equal(ConfigLoadStatus.Loaded, reloaded.Status);
                Assert.Equal("rotated-refresh", reloaded.Config.GetRefreshToken());
                Assert.Equal(ConfigScope, reloaded.Config.GrantedScopes);
            }
        }

        // Waits for the pagination delay timer and lets the test release it on demand, so a
        // concurrent 429 can be applied while the playlist scan is between pages.
        private sealed class GatedTimeProvider : TimeProvider
        {
            private readonly StubTimeProvider _clock;

            public GatedTimeProvider(StubTimeProvider clock)
            {
                _clock = clock;
            }

            public TaskCompletionSource<bool> TimerStarted { get; } =
                new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            public TaskCompletionSource<bool> ReleaseTimer { get; } =
                new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            public override DateTimeOffset GetUtcNow()
            {
                return _clock.GetUtcNow();
            }

            public override ITimer CreateTimer(TimerCallback callback, object state, TimeSpan dueTime,
                TimeSpan period)
            {
                TimerStarted.TrySetResult(true);
                _ = ReleaseTimer.Task.ContinueWith(_ => callback(state),
                    TestContext.Current.CancellationToken, TaskContinuationOptions.None,
                    TaskScheduler.Default);
                return new NoopTimer();
            }

            private sealed class NoopTimer : ITimer
            {
                public bool Change(TimeSpan dueTime, TimeSpan period)
                {
                    return true;
                }

                public void Dispose()
                {
                }

                public ValueTask DisposeAsync()
                {
                    return ValueTask.CompletedTask;
                }
            }
        }
    }
}
