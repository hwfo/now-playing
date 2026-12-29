using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Xunit;
using NowPlaying.Core;
using NowPlaying.Infrastructure.Spotify;
using NowPlaying.Properties;

namespace NowPlaying.Tests
{
    /// <summary>
    /// HTTP-level tests for episode playback parsing and track-id resolution through the stub
    /// transport seam. No socket, Spotify account or real cache/settings file is involved.
    /// </summary>
    public sealed class SpotifyTrackResolutionTests
    {
        private const string TokenJson =
            "{\"access_token\":\"access-1\",\"token_type\":\"Bearer\",\"expires_in\":3600}";

        private const string TrackPlaybackJson =
            "{\"is_playing\":true,\"progress_ms\":0,\"currently_playing_type\":\"track\"," +
            "\"item\":{\"id\":\"track-123\",\"type\":\"track\",\"name\":\"Song\",\"duration_ms\":200000," +
            "\"artists\":[{\"name\":\"Artist\"}],\"album\":{\"name\":\"Album\"," +
            "\"release_date\":\"2015-02-04\"," +
            "\"images\":[{\"url\":\"https://i.scdn.co/image/cover\",\"width\":300}]}}}";

        private const string EpisodePlaybackJson =
            "{\"is_playing\":true,\"progress_ms\":60000,\"currently_playing_type\":\"episode\"," +
            "\"item\":{\"id\":\"episode-id\",\"type\":\"episode\",\"name\":\"Episode 12\"," +
            "\"duration_ms\":120000,\"show\":{\"name\":\"A Podcast\",\"publisher\":\"Podcast Publisher\"," +
            "\"images\":[{\"url\":\"https://i.scdn.co/image/show\",\"width\":300}]}}}";

        private const string OtherTrackPlaybackJson =
            "{\"is_playing\":true,\"progress_ms\":0,\"currently_playing_type\":\"track\"," +
            "\"item\":{\"id\":\"other-track-1\",\"type\":\"track\",\"name\":\"Other Song\"," +
            "\"duration_ms\":200000,\"artists\":[{\"name\":\"Other Artist\"}]," +
            "\"album\":{\"name\":\"Other Album\",\"images\":[]}}}";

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

        private static TrackInfo LocalTrack(string title = "Song", string artist = "Artist")
        {
            return new TrackInfo
            {
                HasSession = true,
                Source = "local",
                Title = title,
                Artist = artist,
                DurationMs = 200000
            };
        }

        [Fact]
        public async Task GetNowPlayingAsync_RequestsEpisodesAndReturnsEpisodeMetadataAndCover()
        {
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(TokenJson)
                .EnqueueJson(EpisodePlaybackJson)
                .Enqueue(_ => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(new byte[] { 1, 2, 3 })
                });

            using (var client = new SpotifyClient(ConnectedConfig(), null, handler, Clock()))
            {
                TrackInfo info = await client.GetNowPlayingAsync();

                Assert.NotNull(info);
                Assert.True(info.HasSession);
                Assert.Equal(PlaybackItemKind.Episode, info.ItemKind);
                Assert.False(info.IsTrack);
                Assert.False(info.SupportsLibraryActions);
                Assert.Equal(string.Empty, info.SpotifyId);
                Assert.Equal("Episode 12", info.Title);
                Assert.Equal("Podcast Publisher", info.Artist);
                Assert.Equal("A Podcast", info.Album);
                Assert.Equal("https://i.scdn.co/image/show", info.CoverUrl);
                Assert.Equal(3, info.CoverBytes.Length);
            }

            IReadOnlyList<RecordedRequest> requests = handler.Requests;
            Assert.Equal(3, requests.Count);
            Assert.Equal("https://api.spotify.com/v1/me/player?additional_types=track,episode", requests[1].Url);
            Assert.Equal("https://i.scdn.co/image/show", requests[2].Url);
        }

        [Fact]
        public async Task FindTrackIdAsync_ApiTrackWithIdReturnsItWithoutNetwork()
        {
            var handler = new StubHttpMessageHandler();
            var card = new TrackInfo
            {
                HasSession = true,
                Source = "api",
                ItemKind = PlaybackItemKind.Track,
                SpotifyId = "track-123",
                Title = "Song",
                Artist = "Artist"
            };

            using (var client = new SpotifyClient(ConnectedConfig(), null, handler, Clock()))
            {
                Assert.Equal("track-123", await client.FindTrackIdAsync(card));
            }

            Assert.Empty(handler.Requests);
        }

        [Theory]
        [InlineData(1)] // API track without a usable id
        [InlineData(2)] // episode
        [InlineData(3)] // advertisement
        [InlineData(4)] // API local file
        [InlineData(5)] // unknown item type
        public async Task FindTrackIdAsync_NonActionableApiCardsDoNotFetchOrSearch(int kind)
        {
            var handler = new StubHttpMessageHandler();
            var card = new TrackInfo
            {
                HasSession = true,
                Source = "api",
                ItemKind = (PlaybackItemKind)kind,
                SpotifyId = kind == (int)PlaybackItemKind.Track ? string.Empty : "item-id",
                Title = "Song",
                Artist = "Artist"
            };

            using (var client = new SpotifyClient(ConnectedConfig(), null, handler, Clock()))
            {
                Assert.Null(await client.FindTrackIdAsync(card));
            }

            Assert.Empty(handler.Requests);
        }

        [Fact]
        public async Task FindTrackIdAsync_LocalTrackMatchesTheMetadataPlaybackWithoutCoverWork()
        {
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(TokenJson)
                .EnqueueJson(TrackPlaybackJson);

            using (var client = new SpotifyClient(ConnectedConfig(), null, handler, Clock()))
            {
                Assert.Equal("track-123", await client.FindTrackIdAsync(LocalTrack()));
            }

            IReadOnlyList<RecordedRequest> requests = handler.Requests;
            Assert.Equal(2, requests.Count);
            Assert.Equal("https://api.spotify.com/v1/me/player?additional_types=track,episode", requests[1].Url);
            Assert.DoesNotContain(requests, request => request.Url.Contains("i.scdn.co"));
        }

        [Fact]
        public async Task RecordingReleases_ChecksLikedSongsForTheSavedReleaseOfTheSameRecording()
        {
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(TokenJson)
                .EnqueueJson("""
                    {"tracks":{"items":[
                        {"id":"other-recording","name":"Song","external_ids":{"isrc":"FRABC0400002"}},
                        {"id":"saved-release","name":"Song","external_ids":{"isrc":"FRABC0400001"}},
                        {"id":"playing-release","name":"Song","external_ids":{"isrc":"FRABC0400001"}}
                    ]}}
                    """)
                .EnqueueJson("[false,true]");
            using var client = new SpotifyClient(ConnectedConfig(), null, handler, Clock());

            string[] releases = await client.GetRecordingReleasesAsync("playing-release", "FRABC0400001");
            var result = await client.ReadSavedReleaseAsync(releases);

            Assert.Equal(new[] { "playing-release", "saved-release" }, releases);
            Assert.Equal((true, "saved-release"), result);
            Assert.EndsWith("/search?type=track&limit=10&q=isrc%3AFRABC0400001", handler.Requests[1].Url);
            Assert.EndsWith("/me/library/contains?uris=spotify%3Atrack%3Aplaying-release,spotify%3Atrack%3Asaved-release",
                handler.Requests[2].Url);
        }

        [Fact]
        public async Task GetRecordingCodeAsync_ReturnsTheCodeWithoutSearchingTheCatalog()
        {
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(TokenJson)
                .EnqueueJson("""{"external_ids":{"isrc":"frabc0400001"}}""");
            using var client = new SpotifyClient(ConnectedConfig(), null, handler, Clock());

            string code = await client.GetRecordingCodeAsync("playing-release");

            Assert.Equal("FRABC0400001", code);
            Assert.Equal(2, handler.Requests.Count);
            Assert.EndsWith("/tracks/playing-release", handler.Requests[1].Url);
        }

        [Fact]
        public async Task ReadSavedReleaseAsync_PrefersThePlayingIdWhenBothReleasesAreSaved()
        {
            var handler = new StubHttpMessageHandler().EnqueueJson(TokenJson).EnqueueJson("[true,true]");
            using var client = new SpotifyClient(ConnectedConfig(), null, handler, Clock());

            var result = await client.ReadSavedReleaseAsync(new[] { "playing-release", "alternate-release" });

            Assert.Equal((true, "playing-release"), result);
        }

        [Fact]
        public async Task FindTrackIdAsync_LocalTrackUsesTheMatchedPlaybacksReleaseYear()
        {
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(TokenJson)
                .EnqueueJson(TrackPlaybackJson);
            TrackInfo card = LocalTrack();
            card.Year = 2023;

            using (var client = new SpotifyClient(ConnectedConfig(), null, handler, Clock()))
            {
                Assert.Equal("track-123", await client.FindTrackIdAsync(card));
            }

            Assert.Equal(2015, card.Year);
        }

        [Fact]
        public async Task FindTrackIdAsync_LocalTrackShowsEveryArtistWithoutChangingItsIdentity()
        {
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(TokenJson)
                .EnqueueJson(TrackPlaybackJson.Replace(
                    "{\"name\":\"Artist\"}", "{\"name\":\"Artist\"},{\"name\":\"Guest\"}"));
            TrackInfo card = LocalTrack();
            string key = card.Key;

            using (var client = new SpotifyClient(ConnectedConfig(), null, handler, Clock()))
            {
                Assert.Equal("track-123", await client.FindTrackIdAsync(card));
            }

            Assert.Equal("Artist, Guest", card.DisplayArtist);
            Assert.Equal(key, card.Key);
        }

        [Fact]
        public async Task FindTrackIdAsync_LocalTrackDoesNotTrustAnIdUnconfirmedByCurrentPlayback()
        {
            var handler = new StubHttpMessageHandler().EnqueueJson(TokenJson).Enqueue(HttpStatusCode.NoContent);
            TrackInfo card = LocalTrack();
            card.SpotifyId = "track-123";

            using (var client = new SpotifyClient(ConnectedConfig(), null, handler, Clock()))
            {
                Assert.Null(await client.FindTrackIdAsync(card));
            }

            Assert.Equal(2, handler.Requests.Count);
        }

        [Fact]
        public async Task FindTrackIdAsync_LocalTrackStaysUnknownWhenPlaybackIsEmpty()
        {
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(TokenJson)
                .Enqueue(HttpStatusCode.NoContent);

            using (var client = new SpotifyClient(ConnectedConfig(), null, handler, Clock()))
            {
                Assert.Null(await client.FindTrackIdAsync(LocalTrack()));
            }

            IReadOnlyList<RecordedRequest> requests = handler.Requests;
            Assert.Equal(2, requests.Count);
            Assert.Equal("https://api.spotify.com/v1/me/player?additional_types=track,episode", requests[1].Url);
        }

        [Fact]
        public async Task FindTrackIdAsync_LocalTrackWaitsUntilSpotifyReportsTheSameTrack()
        {
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(TokenJson)
                .EnqueueJson(OtherTrackPlaybackJson)
                .EnqueueJson(TrackPlaybackJson);

            using (var client = new SpotifyClient(ConnectedConfig(), null, handler, Clock()))
            {
                TrackInfo card = LocalTrack();
                Assert.Null(await client.FindTrackIdAsync(card));
                Assert.Equal("track-123", await client.FindTrackIdAsync(card));
            }

            IReadOnlyList<RecordedRequest> requests = handler.Requests;
            Assert.Equal(3, requests.Count);
            Assert.Equal(requests[1].Url, requests[2].Url);
        }

        [Fact]
        public async Task FindTrackIdAsync_LocalTrackDoesNotSearchWhenApiReportsAnEpisode()
        {
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(TokenJson)
                .EnqueueJson(EpisodePlaybackJson);

            using (var client = new SpotifyClient(ConnectedConfig(), null, handler, Clock()))
            {
                Assert.Null(await client.FindTrackIdAsync(
                    LocalTrack("Episode 12", "Podcast Publisher")));
            }

            IReadOnlyList<RecordedRequest> requests = handler.Requests;
            Assert.Equal(2, requests.Count);
            Assert.DoesNotContain(requests, request => request.Url.Contains("/search"));
        }
    }
}
