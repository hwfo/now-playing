using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using NowPlaying.Core;
using NowPlaying.Infrastructure.Spotify;
using NowPlaying.Properties;

namespace NowPlaying.Tests
{
    /// <summary>
    /// HTTP-level hardening tests for task 017: JSON bodies, server URL validation, cover download
    /// validation/redirects/size cap, playlist-membership completeness and the fields fallback.
    /// Every request goes through the stub transport; no network, DNS, Spotify account or real
    /// settings/cache file is involved.
    /// </summary>
    public sealed class SpotifyApiHardeningTests
    {
        private const string TokenJson =
            "{\"access_token\":\"access-1\",\"token_type\":\"Bearer\",\"expires_in\":3600}";

        private static UserSettings ConnectedConfig()
        {
            var config = new UserSettings
            {
                SpotifyClientId = SpotifyClient.ClientId,
                GrantedScopes =
                    "user-read-currently-playing user-read-playback-state user-read-private " +
                    "user-library-read user-library-modify playlist-read-private " +
                    "playlist-modify-public playlist-modify-private"
            };
            config.SetRefreshToken("refresh-token");
            return config;
        }

        private static StubTimeProvider Clock()
        {
            return new StubTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        }

        private static string PlaybackJsonWithCover(string coverUrl)
        {
            return "{\"is_playing\":true,\"progress_ms\":0,\"currently_playing_type\":\"track\"," +
                   "\"item\":{\"id\":\"track-123\",\"type\":\"track\",\"name\":\"Song\"," +
                   "\"duration_ms\":200000,\"artists\":[{\"name\":\"Artist\"}]," +
                   "\"album\":{\"name\":\"Album\",\"images\":[{\"url\":\"" + coverUrl +
                   "\",\"width\":640}]}}}";
        }

        private static string PlaylistItemsJson(int start, int count, int total)
        {
            var builder = new StringBuilder();
            builder.Append("{\"total\":").Append(total).Append(",\"items\":[");
            for (int i = 0; i < count; i++)
            {
                if (i > 0) builder.Append(',');
                builder.Append("{\"item\":{\"id\":\"track-").Append(start + i)
                    .Append("\",\"type\":\"track\"}}");
            }
            builder.Append("]}");
            return builder.ToString();
        }

        private static HttpResponseMessage Redirect(string location)
        {
            var response = new HttpResponseMessage(HttpStatusCode.Found);
            response.Headers.Location = new Uri(location, UriKind.RelativeOrAbsolute);
            return response;
        }

        [Fact]
        public async Task GetPlaylistTrackIdsAsync_CollectsRecordingCodesFromBothRowShapes()
        {
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(TokenJson)
                .EnqueueJson("""
                    {"total":4,"items":[
                        {"item":{"id":"current","type":"track","external_ids":{"isrc":"frabc0400001"}}},
                        {"track":{"id":"older","type":"track","external_ids":{"isrc":"FRABC0400002"}}},
                        {"item":{"id":"local","type":"track","is_local":true,"external_ids":{"isrc":"FRABC0400003"}}},
                        {"item":{"id":"without-code","type":"track","external_ids":{"isrc":"invalid"}}}
                    ]}
                    """);
            using var client = new SpotifyClient(ConnectedConfig(), null, handler, Clock());

            var result = await client.GetPlaylistTrackIdsAsync("playlist-1");

            Assert.True(result.Complete);
            Assert.Contains("without-code", result.TrackIds);
            Assert.Equal(2, result.RecordingCodes.Count);
            Assert.Equal("FRABC0400001", result.RecordingCodes["current"]);
            Assert.Equal("FRABC0400002", result.RecordingCodes["older"]);
            Assert.Contains("external_ids(isrc)", Uri.UnescapeDataString(handler.Requests[1].Url));
        }

        private static HttpResponseMessage Bytes(byte[] bytes)
        {
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(bytes)
            };
        }

        // ---------- JSON request bodies ----------

        // ---------- Server-provided next URLs ----------

        [Theory]
        [InlineData("https://api.spotify.com/v1/me/playlists?offset=50&limit=50", true)]
        [InlineData("HTTPS://API.SPOTIFY.COM/v1/me/playlists?offset=50", true)]
        [InlineData("https://api.spotify.com:443/v1/me/playlists?offset=50", true)]
        [InlineData("http://api.spotify.com/v1/me/playlists?offset=50", false)]
        [InlineData("https://api.spotify.com.evil.example/v1/me/playlists", false)]
        [InlineData("https://evil.example/v1/me/playlists", false)]
        [InlineData("https://api.spotify.com:8443/v1/me/playlists", false)]
        [InlineData("https://user@api.spotify.com/v1/me/playlists", false)]
        [InlineData("https://api.spotify.com./v1/me/playlists", false)]
        [InlineData("/v1/me/playlists?offset=50", false)]
        [InlineData("not a url", false)]
        [InlineData(null, false)]
        public void IsAllowedSpotifyApiUrl_AcceptsOnlyHttpsApiSpotifyCom(string url, bool expected)
        {
            Assert.Equal(expected, SpotifyClient.IsAllowedSpotifyApiUrl(url));
        }

        [Theory]
        [InlineData("https://evil.example/v1/me/playlists?offset=50")]
        [InlineData("http://api.spotify.com/v1/me/playlists?offset=50")]
        [InlineData("https://api.spotify.com:8443/v1/me/playlists?offset=50")]
        [InlineData("https://api.spotify.com.evil.example/v1/me/playlists?offset=50")]
        public async Task GetEditablePlaylistsAsync_StopsOnANextUrlOutsideTheApiHost(string nextUrl)
        {
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(TokenJson)
                .EnqueueJson("{\"id\":\"me\"}")
                .EnqueueJson("{\"next\":\"" + nextUrl + "\",\"items\":[" +
                             "{\"id\":\"p1\",\"name\":\"P1\",\"snapshot_id\":\"s1\"," +
                             "\"owner\":{\"id\":\"me\"},\"collaborative\":false}]}");

            using (var client = new SpotifyClient(ConnectedConfig(), null, handler, Clock()))
            {
                Assert.Null(await client.GetEditablePlaylistsAsync());
            }

            Assert.Equal(3, handler.Requests.Count); // token, /me, first page only
            Assert.DoesNotContain(handler.Requests, request => request.Url.Contains("evil") ||
                                                               request.Url.StartsWith("http://api.spotify.com"));
        }

        // ---------- Cover URL validation ----------

        [Theory]
        [InlineData("https://i.scdn.co/image/abc", true)]
        [InlineData("https://mosaic.scdn.co/640/abc", true)]
        [InlineData("https://image-cdn-ak.spotifycdn.com/image/abc", true)]
        [InlineData("http://i.scdn.co/image/abc", false)]
        [InlineData("https://127.0.0.1/cover.jpg", false)]
        [InlineData("https://localhost/cover.jpg", false)]
        [InlineData("https://[::1]/cover.jpg", false)]
        [InlineData("https://10.0.0.1/cover.jpg", false)]
        [InlineData("https://192.168.1.5/cover.jpg", false)]
        [InlineData("https://172.16.0.1/cover.jpg", false)]
        [InlineData("https://169.254.169.254/latest/meta-data", false)]
        [InlineData("https://0.0.0.0/cover.jpg", false)]
        [InlineData("https://100.64.0.1/cover.jpg", false)]
        [InlineData("https://[fc00::1]/cover.jpg", false)]
        [InlineData("https://foo.local/cover.jpg", false)]
        [InlineData("https://foo.internal/cover.jpg", false)]
        [InlineData("https://intranet/cover.jpg", false)]
        [InlineData("https://i.scdn.co:8443/image/abc", false)]
        [InlineData("https://user:pass@i.scdn.co/image/abc", false)]
        [InlineData("ftp://i.scdn.co/image/abc", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        public void IsAllowedCoverUrl_AcceptsOnlyPublicHttpsTargets(string url, bool expected)
        {
            Assert.Equal(expected, SpotifyClient.IsAllowedCoverUrl(url));
        }

        [Fact]
        public async Task GetNowPlayingAsync_DownloadsAPublicHttpsCoverWithoutBearerToken()
        {
            byte[] cover = { 1, 2, 3, 4 };
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(TokenJson)
                .EnqueueJson(PlaybackJsonWithCover("https://i.scdn.co/image/cover"))
                .Enqueue(request => Bytes(cover));

            using (var client = new SpotifyClient(ConnectedConfig(), null, handler, Clock()))
            {
                TrackInfo info = await client.GetNowPlayingAsync();

                Assert.NotNull(info);
                Assert.Equal(cover, info.CoverBytes);
            }

            IReadOnlyList<RecordedRequest> requests = handler.Requests;
            Assert.Equal(3, requests.Count);
            Assert.Equal("https://i.scdn.co/image/cover", requests[2].Url);
            Assert.False(requests[2].Headers.ContainsKey("Authorization"));
        }

        [Theory]
        [InlineData("http://i.scdn.co/image/cover")]
        [InlineData("https://127.0.0.1/cover.jpg")]
        [InlineData("https://localhost/cover.jpg")]
        [InlineData("https://10.0.0.1/cover.jpg")]
        public async Task GetNowPlayingAsync_RejectsNonHttpsOrPrivateCoverUrlsWithoutRequestingThem(string coverUrl)
        {
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(TokenJson)
                .EnqueueJson(PlaybackJsonWithCover(coverUrl));

            using (var client = new SpotifyClient(ConnectedConfig(), null, handler, Clock()))
            {
                TrackInfo info = await client.GetNowPlayingAsync();

                Assert.NotNull(info);
                Assert.Null(info.CoverBytes);
            }

            Assert.Equal(2, handler.Requests.Count); // token + playback; the cover URL is never fetched
        }

        [Fact]
        public async Task GetNowPlayingAsync_RetriesAFailedCoverOnlyAfterABackoff()
        {
            const string url = "https://i.scdn.co/image/flaky";
            byte[] cover = { 1, 2, 3, 4 };
            var clock = Clock();
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(TokenJson)
                .EnqueueJson(PlaybackJsonWithCover(url))
                .Enqueue(request => new HttpResponseMessage(HttpStatusCode.NotFound))
                .EnqueueJson(PlaybackJsonWithCover(url))
                .EnqueueJson(PlaybackJsonWithCover(url))
                .Enqueue(request => Bytes(cover));
            using var client = new SpotifyClient(ConnectedConfig(), null, handler, clock);

            await client.GetNowPlayingAsync();
            TrackInfo withinBackoff = await client.GetNowPlayingAsync();
            clock.Advance(TimeSpan.FromSeconds(2));
            TrackInfo afterBackoff = await client.GetNowPlayingAsync();

            Assert.Null(withinBackoff.CoverBytes);
            Assert.Equal(cover, afterBackoff.CoverBytes);
            Assert.Equal(2, handler.Requests.Count(request => request.Url == url));
        }

        [Fact]
        public async Task GetNowPlayingAsync_CapsAnOversizedCoverBody()
        {
            byte[] oversized = new byte[SpotifyClient.MaxCoverBytes + 1];
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(TokenJson)
                .EnqueueJson(PlaybackJsonWithCover("https://i.scdn.co/image/huge"))
                .Enqueue(request => Bytes(oversized));

            using (var client = new SpotifyClient(ConnectedConfig(), null, handler, Clock()))
            {
                TrackInfo info = await client.GetNowPlayingAsync();

                Assert.NotNull(info);
                Assert.Null(info.CoverBytes);
            }

            Assert.Equal(3, handler.Requests.Count); // the oversized cover was requested and rejected
        }

        [Fact]
        public async Task GetNowPlayingAsync_CapsAnOversizedStreamedCoverWithUnknownLength()
        {
            long length = SpotifyClient.MaxCoverBytes + 1000000L;
            var content = new GeneratedCoverContent(length);
            Assert.Null(content.Headers.ContentLength); // forces the streaming cap, not the length check
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(TokenJson)
                .EnqueueJson(PlaybackJsonWithCover("https://i.scdn.co/image/streamed"))
                .Enqueue(request => new HttpResponseMessage(HttpStatusCode.OK) { Content = content });

            using (var client = new SpotifyClient(ConnectedConfig(), null, handler, Clock()))
            {
                TrackInfo info = await client.GetNowPlayingAsync();

                Assert.NotNull(info);
                Assert.Null(info.CoverBytes);
            }

            Assert.True(content.BytesRead > SpotifyClient.MaxCoverBytes);
            Assert.True(content.BytesRead < length); // the stream was cut off at the cap, not read fully
        }

        [Fact]
        public async Task GetNowPlayingAsync_FollowsAValidatedHttpsCoverRedirect()
        {
            byte[] cover = { 9, 8, 7 };
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(TokenJson)
                .EnqueueJson(PlaybackJsonWithCover("https://i.scdn.co/image/start"))
                .Enqueue(request => Redirect("https://i.scdn.co/image/final"))
                .Enqueue(request => Bytes(cover));

            using (var client = new SpotifyClient(ConnectedConfig(), null, handler, Clock()))
            {
                TrackInfo info = await client.GetNowPlayingAsync();

                Assert.NotNull(info);
                Assert.Equal(cover, info.CoverBytes);
            }

            IReadOnlyList<RecordedRequest> requests = handler.Requests;
            Assert.Equal(4, requests.Count);
            Assert.Equal("https://i.scdn.co/image/start", requests[2].Url);
            Assert.Equal("https://i.scdn.co/image/final", requests[3].Url);
            Assert.False(requests[3].Headers.ContainsKey("Authorization"));
        }

        [Theory]
        [InlineData("http://127.0.0.1/secret.jpg")]
        [InlineData("https://127.0.0.1/secret.jpg")]
        [InlineData("https://localhost/secret.jpg")]
        [InlineData("https://10.0.0.1/secret.jpg")]
        [InlineData("http://i.scdn.co/image/final")]
        public async Task GetNowPlayingAsync_RejectsACoverRedirectToANonPublicOrNonHttpsTarget(string location)
        {
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(TokenJson)
                .EnqueueJson(PlaybackJsonWithCover("https://i.scdn.co/image/start"))
                .Enqueue(request => Redirect(location));

            using (var client = new SpotifyClient(ConnectedConfig(), null, handler, Clock()))
            {
                TrackInfo info = await client.GetNowPlayingAsync();

                Assert.NotNull(info);
                Assert.Null(info.CoverBytes);
            }

            Assert.Equal(3, handler.Requests.Count); // token, playback, first cover request; no redirect fetch
        }

        [Fact]
        public async Task GetNowPlayingAsync_RejectsACoverRedirectChainLongerThanTheLimit()
        {
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(TokenJson)
                .EnqueueJson(PlaybackJsonWithCover("https://i.scdn.co/image/0"))
                .Enqueue(request => Redirect("https://i.scdn.co/image/1"))
                .Enqueue(request => Redirect("https://i.scdn.co/image/2"))
                .Enqueue(request => Redirect("https://i.scdn.co/image/3"))
                .Enqueue(request => Redirect("https://i.scdn.co/image/4"))
                .Enqueue(request => Bytes(new byte[] { 1 }));

            using (var client = new SpotifyClient(ConnectedConfig(), null, handler, Clock()))
            {
                TrackInfo info = await client.GetNowPlayingAsync();

                Assert.NotNull(info);
                Assert.Null(info.CoverBytes);
            }

            Assert.Equal(3 + SpotifyClient.MaxCoverRedirects, handler.Requests.Count);
        }

        // ---------- Playlist membership completeness and fields fallback ----------

        [Fact]
        public async Task GetPlaylistTrackIdsAsync_ReusesUnfilteredRequestsAfterTheFieldsFallback()
        {
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(TokenJson)
                .EnqueueJson("{}", HttpStatusCode.BadRequest)
                .EnqueueJson(PlaylistItemsJson(0, 50, 100))
                .EnqueueJson(PlaylistItemsJson(50, 50, 100));

            PlaylistTrackIdsResult result;
            using (var client = new SpotifyClient(ConnectedConfig(), null, handler, Clock()))
            {
                result = await client.GetPlaylistTrackIdsAsync("playlist-1");
            }

            Assert.NotNull(result);
            Assert.True(result.Complete);
            Assert.False(result.Truncated);
            Assert.Equal(100, result.TrackIds.Count);

            IReadOnlyList<RecordedRequest> requests = handler.Requests;
            Assert.Equal(4, requests.Count); // token, filtered 400, unfiltered page 0, unfiltered page 1
            Assert.Contains("fields=", requests[1].Url);
            Assert.DoesNotContain("fields=", requests[2].Url);
            Assert.DoesNotContain("fields=", requests[3].Url);
            Assert.Contains("offset=0", requests[2].Url);
            Assert.Contains("offset=50", requests[3].Url);
        }

        [Fact]
        public async Task GetPlaylistTrackIdsAsync_RemembersTheFieldsFallbackForLaterScans()
        {
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(TokenJson)
                .EnqueueJson("{}", HttpStatusCode.BadRequest)
                .EnqueueJson(PlaylistItemsJson(0, 50, 50))
                .EnqueueJson(PlaylistItemsJson(0, 50, 50));

            using (var client = new SpotifyClient(ConnectedConfig(), null, handler, Clock()))
            {
                PlaylistTrackIdsResult first = await client.GetPlaylistTrackIdsAsync("playlist-1");
                PlaylistTrackIdsResult second = await client.GetPlaylistTrackIdsAsync("playlist-2");

                Assert.True(first.Complete);
                Assert.True(second.Complete);
                Assert.Equal(50, first.TrackIds.Count);
                Assert.Equal(50, second.TrackIds.Count);
            }

            IReadOnlyList<RecordedRequest> requests = handler.Requests;
            Assert.Equal(4, requests.Count); // token, filtered 400, unfiltered playlist-1, unfiltered playlist-2
            Assert.Contains("fields=", requests[1].Url);
            Assert.DoesNotContain("fields=", requests[2].Url);
            Assert.DoesNotContain("fields=", requests[3].Url);
            Assert.Contains("playlist-2", requests[3].Url);
        }

        [Fact]
        public async Task GetPlaylistTrackIdsAsync_ReportsTruncatedAtThePageCap()
        {
            Assert.Equal(400, SpotifyClient.MaxPlaylistItemsPages);
            Assert.Equal(50, SpotifyClient.PlaylistItemsPageSize);

            var handler = new StubHttpMessageHandler()
                .EnqueueJson(TokenJson)
                .EnqueueJson(PlaylistItemsJson(0, 50, 500))
                .EnqueueJson(PlaylistItemsJson(50, 50, 500));

            PlaylistTrackIdsResult result;
            using (var client = new SpotifyClient(ConnectedConfig(), null, handler, Clock()))
            {
                result = await client.GetPlaylistTrackIdsAsync("playlist-1", maxPages: 2);
            }

            Assert.NotNull(result);
            Assert.False(result.Complete);
            Assert.True(result.Truncated);
            Assert.Equal(100, result.TrackIds.Count);
            Assert.Equal(3, handler.Requests.Count); // token + two pages; the cap stopped the scan
        }

        [Fact]
        public async Task GetPlaylistTrackIdsAsync_ReportsTruncatedWhenAShortPageMissesTheKnownTotal()
        {
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(TokenJson)
                .EnqueueJson(PlaylistItemsJson(0, 50, 100))
                .EnqueueJson(PlaylistItemsJson(50, 30, 100));

            PlaylistTrackIdsResult result;
            using (var client = new SpotifyClient(ConnectedConfig(), null, handler, Clock()))
            {
                result = await client.GetPlaylistTrackIdsAsync("playlist-1");
            }

            Assert.NotNull(result);
            Assert.False(result.Complete);
            Assert.True(result.Truncated);
            Assert.Equal(80, result.TrackIds.Count);
            Assert.Equal(3, handler.Requests.Count);
        }

        [Fact]
        public async Task GetPlaylistTrackIdsAsync_ReportsCompleteForAnEmptyPlaylist()
        {
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(TokenJson)
                .EnqueueJson("{\"total\":0,\"items\":[]}");

            PlaylistTrackIdsResult result;
            using (var client = new SpotifyClient(ConnectedConfig(), null, handler, Clock()))
            {
                result = await client.GetPlaylistTrackIdsAsync("playlist-1");
            }

            Assert.NotNull(result);
            Assert.True(result.Complete);
            Assert.False(result.Truncated);
            Assert.Empty(result.TrackIds);
        }

        // A streaming HttpContent without Content-Length so the cover-size test exercises the
        // bounded stream read instead of the early Content-Length check.
        private sealed class GeneratedCoverContent : HttpContent
        {
            private readonly long _length;

            public GeneratedCoverContent(long length)
            {
                _length = length;
            }

            public long BytesRead { get; private set; }

            protected override Task<Stream> CreateContentReadStreamAsync()
            {
                return Task.FromResult<Stream>(new GeneratedStream(this, _length));
            }

            protected override Task SerializeToStreamAsync(Stream stream, TransportContext context)
            {
                throw new NotSupportedException();
            }

            protected override bool TryComputeLength(out long length)
            {
                length = 0;
                return false;
            }

            private sealed class GeneratedStream : Stream
            {
                private readonly GeneratedCoverContent _owner;
                private long _remaining;

                public GeneratedStream(GeneratedCoverContent owner, long length)
                {
                    _owner = owner;
                    _remaining = length;
                }

                public override bool CanRead
                {
                    get { return true; }
                }

                public override bool CanSeek
                {
                    get { return false; }
                }

                public override bool CanWrite
                {
                    get { return false; }
                }

                public override long Length
                {
                    get { throw new NotSupportedException(); }
                }

                public override long Position
                {
                    get { throw new NotSupportedException(); }
                    set { throw new NotSupportedException(); }
                }

                public override void Flush()
                {
                }

                public override int Read(byte[] buffer, int offset, int count)
                {
                    if (_remaining <= 0) return 0;
                    int take = (int)Math.Min(count, _remaining);
                    _remaining -= take;
                    _owner.BytesRead += take;
                    return take;
                }

                public override Task<int> ReadAsync(byte[] buffer, int offset, int count,
                    CancellationToken cancellationToken)
                {
                    return Task.FromResult(Read(buffer, offset, count));
                }

                public override long Seek(long offset, SeekOrigin origin)
                {
                    throw new NotSupportedException();
                }

                public override void SetLength(long value)
                {
                    throw new NotSupportedException();
                }

                public override void Write(byte[] buffer, int offset, int count)
                {
                    throw new NotSupportedException();
                }
            }
        }
    }
}
