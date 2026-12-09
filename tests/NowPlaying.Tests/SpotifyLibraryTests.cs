using System.Collections.Generic;
using Xunit;

namespace NowPlaying.Tests
{
    public sealed class SpotifyLibraryTests
    {
        [Fact]
        public void ParsePlaylistPage_KeepsOwnedAndCollaborativePlaylists()
        {
            const string json =
                "{\"next\":\"https://api.spotify.com/v1/me/playlists?offset=50\"," +
                "\"items\":[" +
                "{\"id\":\"mine\",\"name\":\"Mine\",\"snapshot_id\":\"snap-mine\",\"owner\":{\"id\":\"me\"},\"collaborative\":false}," +
                "{\"id\":\"shared\",\"name\":\"Shared\",\"snapshot_id\":\"snap-shared\",\"owner\":{\"id\":\"me\"},\"collaborative\":true}," +
                "{\"id\":\"collab\",\"name\":\"Collab\",\"snapshot_id\":\"snap-collab\",\"owner\":{\"id\":\"friend\"},\"collaborative\":true}," +
                "{\"id\":\"followed\",\"name\":\"Followed\",\"owner\":{\"id\":\"someone\"},\"collaborative\":false}," +
                "{\"name\":\"No id\",\"owner\":{\"id\":\"me\"}}" +
                "]}";

            SpotifyClient.PlaylistPage page = SpotifyClient.ParsePlaylistPage(json, "me");

            Assert.Equal("https://api.spotify.com/v1/me/playlists?offset=50", page.NextUrl);
            Assert.Equal(3, page.Items.Count);
            Assert.Contains(page.Items, playlist => playlist.Id == "mine");
            Assert.Contains(page.Items, playlist => playlist.Id == "shared");
            Assert.Contains(page.Items, playlist => playlist.Id == "collab");
            Assert.DoesNotContain(page.Items, playlist => playlist.Id == "followed");
            Assert.Equal("snap-mine", page.Items.Find(playlist => playlist.Id == "mine").SnapshotId);
        }

        [Fact]
        public void ParsePlaylistPage_WithoutUserIdKeepsOnlyCollaborativePlaylists()
        {
            const string json =
                "{\"items\":[" +
                "{\"id\":\"mine\",\"name\":\"Mine\",\"owner\":{\"id\":\"me\"}}," +
                "{\"id\":\"collab\",\"name\":\"Collab\",\"owner\":{\"id\":\"friend\"},\"collaborative\":true}]}";

            SpotifyClient.PlaylistPage page = SpotifyClient.ParsePlaylistPage(json, null);

            Assert.Single(page.Items);
            Assert.Equal("collab", page.Items[0].Id);
        }

        [Fact]
        public void ParseSearchTracks_ReadsIdNameArtistsAndDuration()
        {
            const string json =
                "{\"tracks\":{\"items\":[" +
                "{\"id\":\"abc\",\"name\":\"Song\",\"duration_ms\":200000," +
                "\"artists\":[{\"name\":\"One\"},{\"name\":\"Two\"}]}," +
                "{\"name\":\"No id\",\"artists\":[{\"name\":\"One\"}]}" +
                "]}}";

            List<TrackInfo> tracks = SpotifyClient.ParseSearchTracks(json);

            Assert.Single(tracks);
            Assert.Equal("abc", tracks[0].SpotifyId);
            Assert.Equal("Song", tracks[0].Title);
            Assert.Equal("One, Two", tracks[0].Artist);
            Assert.Equal(200000, tracks[0].DurationMs);
        }

        [Fact]
        public void PickBestMatch_RequiresTheSameSong()
        {
            var card = new TrackInfo
            {
                Title = "Praise The Lord (Da Shine)",
                Artist = "A$AP Rocky, Skepta",
                DurationMs = 200000
            };
            var candidates = new List<TrackInfo>
            {
                new TrackInfo
                {
                    SpotifyId = "wrong-artist",
                    Title = "Praise The Lord (Da Shine)",
                    Artist = "Some Cover Band",
                    DurationMs = 200000
                },
                new TrackInfo
                {
                    SpotifyId = "wrong-length",
                    Title = "Praise The Lord (Da Shine)",
                    Artist = "A$AP Rocky, Skepta",
                    DurationMs = 260000
                },
                new TrackInfo
                {
                    SpotifyId = "right",
                    Title = "Praise The Lord (Da Shine) (feat. Skepta)",
                    Artist = "A$AP Rocky",
                    DurationMs = 200500
                }
            };

            Assert.Equal("right", SpotifyClient.PickBestMatch(card, candidates));
        }

        [Fact]
        public void PickBestMatch_WithoutAMatchReturnsNull()
        {
            var card = new TrackInfo { Title = "Song", Artist = "Artist", DurationMs = 100000 };
            var candidates = new List<TrackInfo>
            {
                new TrackInfo
                {
                    SpotifyId = "other",
                    Title = "Different",
                    Artist = "Artist",
                    DurationMs = 100000
                }
            };

            Assert.Null(SpotifyClient.PickBestMatch(card, candidates));
        }

        [Fact]
        public void SameTrack_IgnoresCasePunctuationAndFeatureSuffixes()
        {
            Assert.True(SpotifyClient.SameTrack(
                new TrackInfo { Title = "Praise The Lord (Da Shine)", Artist = "A$AP Rocky" },
                new TrackInfo { Title = "praise the lord da shine", Artist = "aap rocky" }));

            Assert.True(SpotifyClient.SameTrack(
                new TrackInfo { Title = "Praise The Lord (Da Shine)", Artist = "A$AP Rocky" },
                new TrackInfo { Title = "Praise The Lord (Da Shine) (feat. Skepta)", Artist = "A$AP Rocky" }));
        }

        [Fact]
        public void SameTrack_RejectsADifferentSong()
        {
            Assert.False(SpotifyClient.SameTrack(
                new TrackInfo { Title = "Song One", Artist = "Artist" },
                new TrackInfo { Title = "Song Two", Artist = "Artist" }));

            Assert.False(SpotifyClient.SameTrack(
                new TrackInfo { Title = "Song", Artist = "Artist" },
                new TrackInfo { Title = "Song", Artist = "Different Artist" }));
        }

        [Fact]
        public void BuildSearchQuery_CollapsesWhitespace()
        {
            var card = new TrackInfo { Title = "  Song  ", Artist = "Artist  " };

            Assert.Equal("Song Artist", SpotifyClient.BuildSearchQuery(card));
        }

        [Fact]
        public void ParsePlaylistItemsPage_ReadsTheNewItemField()
        {
            const string json =
                "{\"total\":3,\"items\":[" +
                "{\"item\":{\"id\":\"track-a\",\"type\":\"track\"}}," +
                "{\"item\":{\"id\":\"episode-b\",\"type\":\"episode\"}}," +
                "{\"item\":null}" +
                "]}";

            SpotifyClient.PlaylistItemsPage page = SpotifyClient.ParsePlaylistItemsPage(json);

            Assert.Equal(3, page.Total);
            Assert.Equal(3, page.ItemCount);
            Assert.Equal(new[] { "track-a" }, page.TrackIds);
        }

        [Fact]
        public void ParsePlaylistItemsPage_ReadsTheOlderTrackField()
        {
            const string json =
                "{\"total\":3,\"items\":[" +
                "{\"track\":{\"id\":\"track-a\",\"type\":\"track\"}}," +
                "{\"track\":{\"id\":\"local-b\",\"type\":\"track\",\"is_local\":true}}," +
                "{\"is_local\":true,\"track\":{\"id\":\"local-c\",\"type\":\"track\"}}" +
                "]}";

            SpotifyClient.PlaylistItemsPage page = SpotifyClient.ParsePlaylistItemsPage(json);

            Assert.Equal(3, page.ItemCount);
            Assert.Equal(new[] { "track-a" }, page.TrackIds);
        }

        [Fact]
        public void ParsePlaylistItemsPage_ReadsTheOlderTopLevelTracksArray()
        {
            const string json =
                "{\"total\":1,\"tracks\":[" +
                "{\"track\":{\"id\":\"track-a\",\"type\":\"track\"}}" +
                "]}";

            SpotifyClient.PlaylistItemsPage page = SpotifyClient.ParsePlaylistItemsPage(json);

            Assert.Equal(1, page.ItemCount);
            Assert.Equal(new[] { "track-a" }, page.TrackIds);
        }

        [Fact]
        public void ParsePlaylistItemsPage_FallsBackToTracksWhenItemsIsEmpty()
        {
            const string json =
                "{\"total\":1,\"items\":[],\"tracks\":[" +
                "{\"track\":{\"id\":\"track-a\",\"type\":\"track\"}}" +
                "]}";

            SpotifyClient.PlaylistItemsPage page = SpotifyClient.ParsePlaylistItemsPage(json);

            Assert.Equal(1, page.ItemCount);
            Assert.Equal(new[] { "track-a" }, page.TrackIds);
        }

        [Fact]
        public void ParsePlaylistItemsPage_WithoutItemsReturnsAnEmptyPage()
        {
            SpotifyClient.PlaylistItemsPage page = SpotifyClient.ParsePlaylistItemsPage("{\"total\":0}");

            Assert.Equal(0, page.Total);
            Assert.Equal(0, page.ItemCount);
            Assert.Empty(page.TrackIds);
        }

        [Fact]
        public void ParsePlaylistItemsPage_EmptyJsonReturnsNull()
        {
            Assert.Null(SpotifyClient.ParsePlaylistItemsPage(null));
            Assert.Null(SpotifyClient.ParsePlaylistItemsPage(string.Empty));
        }
    }
}
