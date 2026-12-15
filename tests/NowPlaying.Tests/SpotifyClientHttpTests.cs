using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Tasks;
using Xunit;

namespace NowPlaying.Tests
{
    /// <summary>
    /// Behavioral tests for the <see cref="SpotifyClient"/> HTTP/clock test seams added in task
    /// 000. Every request goes through <see cref="StubHttpMessageHandler"/>; no socket, Spotify
    /// account, real settings file or cache is touched.
    /// </summary>
    public sealed class SpotifyClientHttpTests
    {
        private const string Token1Json =
            "{\"access_token\":\"access-1\",\"token_type\":\"Bearer\",\"expires_in\":3600}";

        private const string Token2Json =
            "{\"access_token\":\"access-2\",\"token_type\":\"Bearer\",\"expires_in\":3600}";

        private const string PlaybackJson =
            "{\"is_playing\":true,\"progress_ms\":30000,\"currently_playing_type\":\"track\"," +
            "\"device\":{\"name\":\"Desktop\"}," +
            "\"item\":{\"id\":\"track-123\",\"type\":\"track\",\"name\":\"Song\"," +
            "\"duration_ms\":200000,\"artists\":[{\"name\":\"Artist\"}]," +
            "\"album\":{\"name\":\"Album\",\"release_date\":\"2018-05-25\",\"images\":[]}}}";

        private static AppConfig ConnectedConfig()
        {
            var config = new AppConfig
            {
                SpotifyClientId = "client-id",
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
        public async Task GetNowPlayingAsync_SendsTokenRefreshAndPlaybackRequestsThroughTheStub()
        {
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(Token1Json)
                .EnqueueJson(PlaybackJson);

            using (var client = new SpotifyClient(ConnectedConfig(), null, handler, Clock()))
            {
                TrackInfo info = await client.GetNowPlayingAsync();

                Assert.NotNull(info);
                Assert.Equal("Song", info.Title);
                Assert.Equal("Artist", info.Artist);
                Assert.Equal("Album", info.Album);
                Assert.Equal("track-123", info.SpotifyId);
                Assert.Equal("Desktop", info.DeviceName);
                Assert.Equal(2018, info.Year);
                Assert.Equal("api", info.Source);
                Assert.Equal(PlaybackItemKind.Track, info.ItemKind);
                Assert.True(info.SupportsLibraryActions);
                Assert.True(info.IsPlaying);
                Assert.True(info.CanTogglePlayPause);
                Assert.True(info.CanSkipNext);
                Assert.True(info.CanSkipPrevious);
                Assert.Equal(200000d, info.DurationMs);
                Assert.Equal(0.15, info.Progress, 3);
            }

            IReadOnlyList<RecordedRequest> requests = handler.Requests;
            Assert.Equal(2, requests.Count);

            RecordedRequest tokenRequest = requests[0];
            Assert.Equal(HttpMethod.Post, tokenRequest.Method);
            Assert.Equal("https://accounts.spotify.com/api/token", tokenRequest.Url);
            Assert.StartsWith("application/x-www-form-urlencoded",
                tokenRequest.ContentHeaders["Content-Type"]);
            Dictionary<string, string> form = SpotifyClient.ParseQuery(tokenRequest.Body);
            Assert.Equal("refresh_token", form["grant_type"]);
            Assert.Equal("refresh-token", form["refresh_token"]);
            Assert.Equal("client-id", form["client_id"]);
            Assert.False(form.ContainsKey("code"));

            RecordedRequest playbackRequest = requests[1];
            Assert.Equal(HttpMethod.Get, playbackRequest.Method);
            Assert.Equal("https://api.spotify.com/v1/me/player?additional_types=track,episode", playbackRequest.Url);
            Assert.Equal("Bearer access-1", playbackRequest.Headers["Authorization"]);
            Assert.Equal("no-cache", playbackRequest.Headers["Cache-Control"]);
            Assert.Equal("no-cache", playbackRequest.Headers["Pragma"]);
            Assert.Equal("application/json", playbackRequest.Headers["Accept"]);
            Assert.Equal(string.Empty, playbackRequest.Body);
        }

        [Fact]
        public async Task GetNowPlayingAsync_RetriesOnceWithAFreshTokenAfterUnauthorized()
        {
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(Token1Json)
                .Enqueue(HttpStatusCode.Unauthorized)
                .EnqueueJson(Token2Json)
                .EnqueueJson(PlaybackJson);

            using (var client = new SpotifyClient(ConnectedConfig(), null, handler, Clock()))
            {
                TrackInfo info = await client.GetNowPlayingAsync();
                Assert.NotNull(info);
                Assert.Equal("track-123", info.SpotifyId);
            }

            IReadOnlyList<RecordedRequest> requests = handler.Requests;
            Assert.Equal(4, requests.Count);
            Assert.Equal("Bearer access-1", requests[1].Headers["Authorization"]);
            Assert.Equal(HttpMethod.Post, requests[2].Method);
            Assert.Equal("https://accounts.spotify.com/api/token", requests[2].Url);
            Assert.Equal("Bearer access-2", requests[3].Headers["Authorization"]);
            Assert.Equal("https://api.spotify.com/v1/me/player?additional_types=track,episode", requests[3].Url);
        }

        [Fact]
        public async Task GetNowPlayingAsync_UsesTheInjectedClockForTokenExpiry()
        {
            var clock = Clock();
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(Token1Json)
                .EnqueueJson(PlaybackJson)
                .EnqueueJson(PlaybackJson)
                .EnqueueJson(Token2Json)
                .EnqueueJson(PlaybackJson);

            using (var client = new SpotifyClient(ConnectedConfig(), null, handler, clock))
            {
                Assert.NotNull(await client.GetNowPlayingAsync());
                Assert.Equal(2, handler.Requests.Count);

                // A 3600 s token is treated as expiring 60 s early, at t + 3540 s.
                clock.Advance(TimeSpan.FromSeconds(3539));
                Assert.NotNull(await client.GetNowPlayingAsync());
                Assert.Equal(3, handler.Requests.Count);

                clock.Advance(TimeSpan.FromSeconds(2));
                Assert.NotNull(await client.GetNowPlayingAsync());
                Assert.Equal(5, handler.Requests.Count);
            }

            IReadOnlyList<RecordedRequest> requests = handler.Requests;
            Assert.Equal("Bearer access-1", requests[1].Headers["Authorization"]);
            Assert.Equal("Bearer access-1", requests[2].Headers["Authorization"]);
            Assert.Equal(HttpMethod.Post, requests[3].Method);
            Assert.Equal("https://accounts.spotify.com/api/token", requests[3].Url);
            Assert.Equal("Bearer access-2", requests[4].Headers["Authorization"]);
        }

        [Fact]
        public async Task GetNowPlayingAsync_AppliesRetryAfterBackoffToTheInjectedClock()
        {
            var clock = Clock();
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(Token1Json)
                .Enqueue(HttpStatusCode.TooManyRequests, configure: response =>
                    response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(120)));

            using (var client = new SpotifyClient(ConnectedConfig(), null, handler, clock))
            {
                Assert.Null(await client.GetNowPlayingAsync());
                Assert.True(client.IsRateLimited);

                clock.Advance(TimeSpan.FromSeconds(119));
                Assert.True(client.IsRateLimited);

                clock.Advance(TimeSpan.FromSeconds(2));
                Assert.False(client.IsRateLimited);
            }

            Assert.Equal(2, handler.Requests.Count);
        }

        [Fact]
        public async Task SetTrackSavedAsync_UsesTheGenericLibraryEndpoint()
        {
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(Token1Json)
                .Enqueue(HttpStatusCode.NoContent)
                .Enqueue(HttpStatusCode.NoContent);

            using (var client = new SpotifyClient(ConnectedConfig(), null, handler, Clock()))
            {
                Assert.Equal(SpotifyActionOutcome.Accepted,
                    await client.SetTrackSavedAsync("track-123", true));
                Assert.Equal(SpotifyActionOutcome.Accepted,
                    await client.SetTrackSavedAsync("track-123", false));
            }

            IReadOnlyList<RecordedRequest> requests = handler.Requests;
            Assert.Equal(3, requests.Count);

            const string expectedUrl = "https://api.spotify.com/v1/me/library?uris=spotify%3Atrack%3Atrack-123";
            Assert.Equal(HttpMethod.Put, requests[1].Method);
            Assert.Equal(expectedUrl, requests[1].Url);
            Assert.Equal("Bearer access-1", requests[1].Headers["Authorization"]);
            Assert.Equal(string.Empty, requests[1].Body);

            Assert.Equal(HttpMethod.Delete, requests[2].Method);
            Assert.Equal(expectedUrl, requests[2].Url);
            Assert.Equal("Bearer access-1", requests[2].Headers["Authorization"]);
            Assert.Equal(string.Empty, requests[2].Body);
        }

        [Fact]
        public async Task PlaylistAddAndRemove_SendTheDocumentedBodies()
        {
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(Token1Json)
                .Enqueue(HttpStatusCode.Created, "{\"snapshot_id\":\"snap-add\"}")
                .Enqueue(HttpStatusCode.OK, "{\"snapshot_id\":\"snap-remove\"}");

            using (var client = new SpotifyClient(ConnectedConfig(), null, handler, Clock()))
            {
                PlaylistMutationResult add = await client.AddTrackToPlaylistAsync("playlist-1", "track-123");
                PlaylistMutationResult remove = await client.RemoveTrackFromPlaylistAsync("playlist-1", "track-123");

                Assert.Equal(SpotifyActionOutcome.Accepted, add.Outcome);
                Assert.Equal("snap-add", add.SnapshotId);
                Assert.Equal(SpotifyActionOutcome.Accepted, remove.Outcome);
                Assert.Equal("snap-remove", remove.SnapshotId);
            }

            IReadOnlyList<RecordedRequest> requests = handler.Requests;
            Assert.Equal(3, requests.Count);

            const string expectedUrl = "https://api.spotify.com/v1/playlists/playlist-1/items";
            Assert.Equal(HttpMethod.Post, requests[1].Method);
            Assert.Equal(expectedUrl, requests[1].Url);
            Assert.Equal("Bearer access-1", requests[1].Headers["Authorization"]);
            Assert.StartsWith("application/json", requests[1].ContentHeaders["Content-Type"]);
            Assert.Equal("{\"uris\":[\"spotify:track:track-123\"]}", requests[1].Body);

            Assert.Equal(HttpMethod.Delete, requests[2].Method);
            Assert.Equal(expectedUrl, requests[2].Url);
            Assert.StartsWith("application/json", requests[2].ContentHeaders["Content-Type"]);
            Assert.Equal("{\"items\":[{\"uri\":\"spotify:track:track-123\"}]}", requests[2].Body);
        }

        [Fact]
        public void Dispose_DoesNotDisposeTheCallerOwnedHandler()
        {
            var handler = new StubHttpMessageHandler();

            using (var client = new SpotifyClient(ConnectedConfig(), null, handler))
            {
                Assert.False(handler.Disposed);
            }

            Assert.False(handler.Disposed);
        }
    }
}
