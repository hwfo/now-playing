using System;
using System.Collections.Generic;
using System.Net;
using System.Threading.Tasks;
using Xunit;
using NowPlaying.Core;
using NowPlaying.Infrastructure.Spotify;
using NowPlaying.Properties;

namespace NowPlaying.Tests
{
    /// <summary>
    /// Pure search matching/ranking tests for task 017. No network, Spotify account or settings
    /// file is involved; the FindTrackIdAsync cases use the stub HTTP transport seam.
    /// </summary>
    public sealed class SpotifySearchMatchingTests
    {
        private const string TokenJson =
            "{\"access_token\":\"access-1\",\"token_type\":\"Bearer\",\"expires_in\":3600}";

        private static TrackInfo Track(string title, string artist = "Artist", double durationMs = 0,
            string album = "", string id = null)
        {
            return new TrackInfo
            {
                HasSession = true,
                ItemKind = PlaybackItemKind.Track,
                Source = "local",
                Title = title,
                Artist = artist,
                Album = album,
                DurationMs = durationMs,
                SpotifyId = id
            };
        }

        private static AppConfig ConnectedConfig()
        {
            var config = new AppConfig
            {
                SpotifyClientId = "client-id",
                GrantedScopes = "user-read-currently-playing user-library-read user-library-modify"
            };
            config.SetRefreshToken("refresh-token");
            return config;
        }

        private static StubTimeProvider Clock()
        {
            return new StubTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        }

        // ---------- Title rules ----------

        [Fact]
        public void SameTrack_DoesNotUseArbitraryTitleContainment()
        {
            Assert.False(SpotifyClient.SameTrack(
                Track("Rain", "Artist", 200000),
                Track("Raindrops", "Artist", 200000)));
            Assert.False(SpotifyClient.SameTrack(
                Track("Song", "Artist", 200000),
                Track("Song (Da Shine)", "Artist", 200000)));
            Assert.False(SpotifyClient.SameTrack(
                Track("The End", "Artist"),
                Track("The End Part 2", "Artist")));
        }

        [Fact]
        public void SameTrack_AcceptsRecognizedFeatureRemasterAndLiveAnnotations()
        {
            Assert.True(SpotifyClient.SameTrack(
                Track("Praise The Lord (Da Shine)", "A$AP Rocky"),
                Track("Praise The Lord (Da Shine) (feat. Skepta)", "A$AP Rocky")));
            Assert.True(SpotifyClient.SameTrack(
                Track("Song", "Artist", 200000),
                Track("Song (Remastered 2011)", "Artist", 200000)));
            Assert.True(SpotifyClient.SameTrack(
                Track("The End", "Artist", 200000),
                Track("The End (Live)", "Artist", 200000)));
            Assert.True(SpotifyClient.SameTrack(
                Track("Song", "Artist", 200000),
                Track("Song - Live", "Artist", 200000)));
            Assert.True(SpotifyClient.SameTrack(
                Track("Song", "Artist", 200000),
                Track("Song (Radio Edit)", "Artist", 200000)));
        }

        [Fact]
        public void SameTrack_RejectsConflictingAnnotations()
        {
            Assert.False(SpotifyClient.SameTrack(
                Track("Song (Live)", "Artist", 200000),
                Track("Song (Remastered)", "Artist", 200000)));
            Assert.False(SpotifyClient.SameTrack(
                Track("Song (Live)", "Artist", 200000),
                Track("Song (Acoustic)", "Artist", 200000)));
        }

        // ---------- Artist rules ----------

        [Fact]
        public void SameTrack_RequiresArtistAgreementWhenTheCardHasAnArtist()
        {
            Assert.False(SpotifyClient.SameTrack(
                Track("Song", "Artist", 200000),
                Track("Song", string.Empty, 200000)));
            Assert.False(SpotifyClient.SameTrack(
                Track("Song", "Artist", 200000),
                Track("Song", "Other Artist", 200000)));
            Assert.False(SpotifyClient.SameTrack(
                Track("Song", "Artist", 200000),
                Track("Song (Live)", "Other Artist", 200000)));
            // "Features" must not be mistaken for a "feat." credit and truncated to "The".
            Assert.False(SpotifyClient.SameTrack(
                Track("Song", "The Features", 200000),
                Track("Song", "The", 200000)));
        }

        [Fact]
        public void SameTrack_UsesSplitArtistNamesForOverlap()
        {
            Assert.True(SpotifyClient.SameTrack(
                Track("Song", "Artist, Featured", 200000),
                Track("Song", "Artist", 200000)));
            Assert.True(SpotifyClient.SameTrack(
                Track("Song", "A$AP Rocky, Skepta", 200000),
                Track("Song", "A$AP Rocky", 200000)));
            Assert.True(SpotifyClient.SameTrack(
                Track("Song", "Artist feat. Guest", 200000),
                Track("Song", "Artist", 200000)));
        }

        [Fact]
        public void SameTrack_MissingArtistNeedsStrongerEvidence()
        {
            // Title alone is not enough with no artist.
            Assert.False(SpotifyClient.SameTrack(
                Track("Song", string.Empty),
                Track("Song", "Artist")));
            // Matching duration is enough evidence for an exact title.
            Assert.True(SpotifyClient.SameTrack(
                Track("Song", string.Empty, 200000),
                Track("Song", "Artist", 200000)));
            // A known, matching album is enough evidence when duration is missing.
            Assert.True(SpotifyClient.SameTrack(
                Track("Song", string.Empty, 0, "Album"),
                Track("Song", "Artist", 0, "Album")));
            Assert.False(SpotifyClient.SameTrack(
                Track("Song", string.Empty, 0, "Album"),
                Track("Song", "Artist", 0, "Other Album")));
            // An annotation variant is too weak without an artist.
            Assert.False(SpotifyClient.SameTrack(
                Track("Song", string.Empty),
                Track("Song (Live)", "Artist", 200000)));
            Assert.True(SpotifyClient.SameTrack(
                Track("Song (Live)", string.Empty, 200000),
                Track("Song (Live)", "Artist", 200000)));
        }

        // ---------- Duration rules ----------

        [Fact]
        public void SameTrack_DurationBoundaryIsFiveSeconds()
        {
            Assert.True(SpotifyClient.SameTrack(
                Track("Song", "Artist", 200000),
                Track("Song", "Artist", 205000)));
            Assert.False(SpotifyClient.SameTrack(
                Track("Song", "Artist", 200000),
                Track("Song", "Artist", 205001)));
        }

        [Fact]
        public void SameTrack_MissingDurationIsConservative()
        {
            // Exact title + exact artist is still accepted when one duration is missing.
            Assert.True(SpotifyClient.SameTrack(
                Track("Song", "Artist"),
                Track("Song", "Artist", 200000)));
            // Annotation variant + only partial artist overlap + no duration is too weak.
            Assert.False(SpotifyClient.SameTrack(
                Track("Song", "Artist, Featured"),
                Track("Song (Live)", "Artist")));
            // Annotation variant + exact artist + no duration is accepted (existing behavior).
            Assert.True(SpotifyClient.SameTrack(
                Track("Song", "Artist"),
                Track("Song (Live)", "Artist")));
        }

        // ---------- Ranking ----------

        [Fact]
        public void PickBestMatch_PrefersExactTitleOverAnnotationRegardlessOfOrder()
        {
            var card = Track("Song", "Artist", 200000);
            var candidates = new List<TrackInfo>
            {
                Track("Song (Live)", "Artist", 200000, id: "live"),
                Track("Song", "Artist", 200000, id: "exact")
            };
            Assert.Equal("exact", SpotifyClient.PickBestMatch(card, candidates));

            candidates.Reverse();
            Assert.Equal("exact", SpotifyClient.PickBestMatch(card, candidates));
        }

        [Fact]
        public void PickBestMatch_ExactTitleOutranksAnnotationEvenWithWorseDuration()
        {
            var card = Track("Song", "Artist", 200000);
            var candidates = new List<TrackInfo>
            {
                Track("Song (Live)", "Artist", 200000, id: "live"),
                Track("Song", "Artist", 204000, id: "exact")
            };

            Assert.Equal("exact", SpotifyClient.PickBestMatch(card, candidates));
        }

        [Fact]
        public void PickBestMatch_PrefersClosestDurationOverCandidateOrder()
        {
            var card = Track("Song", "Artist", 200000);
            var candidates = new List<TrackInfo>
            {
                Track("Song", "Artist", 204000, id: "far"),
                Track("Song", "Artist", 200100, id: "close"),
                Track("Song", "Artist", 201500, id: "middle")
            };

            Assert.Equal("close", SpotifyClient.PickBestMatch(card, candidates));
        }

        [Fact]
        public void PickBestMatch_UsesAlbumEvidenceToRankCandidates()
        {
            var card = Track("Song", "Artist", 200000, "Album A");
            var candidates = new List<TrackInfo>
            {
                Track("Song", "Artist", 200000, "Album B", id: "album-b"),
                Track("Song", "Artist", 200000, "Album A", id: "album-a")
            };

            Assert.Equal("album-a", SpotifyClient.PickBestMatch(card, candidates));
        }

        [Fact]
        public void PickBestMatch_ReturnsNullForAmbiguousTopCandidates()
        {
            var card = Track("Song", "Artist", 200000, "Album");
            var candidates = new List<TrackInfo>
            {
                Track("Song", "Artist", 200000, "Album", id: "one"),
                Track("Song", "Artist", 200000, "Album", id: "two")
            };

            Assert.Null(SpotifyClient.PickBestMatch(card, candidates));
        }

        [Fact]
        public void PickBestMatch_ReturnsNullForWeakOrContainedTitles()
        {
            // Exact title, but no artist on the card and no duration/album evidence.
            Assert.Null(SpotifyClient.PickBestMatch(
                Track("Song", string.Empty),
                new List<TrackInfo> { Track("Song", "Artist", id: "candidate") }));

            // "Rain" must not match "Raindrops".
            Assert.Null(SpotifyClient.PickBestMatch(
                Track("Rain", "Artist", 200000),
                new List<TrackInfo> { Track("Raindrops", "Artist", 200000, id: "candidate") }));
        }

        [Fact]
        public void PickBestMatch_IgnoresCandidatesWithoutAnId()
        {
            var card = Track("Song", "Artist", 200000);
            var candidates = new List<TrackInfo>
            {
                Track("Song", "Artist", 200000),
                Track("Song", "Artist", 200000, id: "with-id")
            };

            Assert.Equal("with-id", SpotifyClient.PickBestMatch(card, candidates));
        }

        // ---------- Search response parsing and FindTrackIdAsync ----------

        [Fact]
        public void ParseSearchTracks_ReadsAlbumNameForRanking()
        {
            const string json =
                "{\"tracks\":{\"items\":[{\"id\":\"abc\",\"name\":\"Song\",\"duration_ms\":200000," +
                "\"artists\":[{\"name\":\"Artist\"}],\"album\":{\"name\":\"Album\"}}]}}";

            List<TrackInfo> tracks = SpotifyClient.ParseSearchTracks(json);

            Assert.Single(tracks);
            Assert.Equal("Album", tracks[0].Album);
        }

        [Fact]
        public async Task FindTrackIdAsync_LocalTrackWithoutArtistCanResolveByTitleAndDuration()
        {
            const string searchJson =
                "{\"tracks\":{\"items\":[{\"id\":\"track-1\",\"name\":\"Song\",\"duration_ms\":200000," +
                "\"artists\":[{\"name\":\"Artist\"}]}]}}";
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(TokenJson)
                .Enqueue(HttpStatusCode.NoContent)
                .EnqueueJson(searchJson);
            var card = new TrackInfo
            {
                HasSession = true,
                Source = "local",
                ItemKind = PlaybackItemKind.Track,
                Title = "Song",
                Artist = string.Empty,
                DurationMs = 200000
            };

            using (var client = new SpotifyClient(ConnectedConfig(), null, handler, Clock()))
            {
                Assert.Equal("track-1", await client.FindTrackIdAsync(card));
            }

            Assert.Equal(3, handler.Requests.Count);
            Assert.DoesNotContain(handler.Requests, request => request.Url.Contains("i.scdn.co"));
        }

        [Fact]
        public async Task FindTrackIdAsync_LocalTrackWithoutArtistDoesNotAcceptAWeakSearchMatch()
        {
            const string searchJson =
                "{\"tracks\":{\"items\":[{\"id\":\"track-1\",\"name\":\"Song\"," +
                "\"artists\":[{\"name\":\"Artist\"}]}]}}";
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(TokenJson)
                .Enqueue(HttpStatusCode.NoContent)
                .EnqueueJson(searchJson);
            var card = new TrackInfo
            {
                HasSession = true,
                Source = "local",
                ItemKind = PlaybackItemKind.Track,
                Title = "Song",
                Artist = string.Empty,
                DurationMs = 0
            };

            using (var client = new SpotifyClient(ConnectedConfig(), null, handler, Clock()))
            {
                Assert.Null(await client.FindTrackIdAsync(card));
            }
        }
    }
}
