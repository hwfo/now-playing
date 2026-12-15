using System;
using System.Text.Json;
using Xunit;

namespace NowPlaying.Tests
{
    public sealed class SpotifyParsingTests
    {
        private const string TrackJson =
            "{\"is_playing\":true,\"progress_ms\":43000,\"currently_playing_type\":\"track\"," +
            "\"device\":{\"name\":\"Phone\"}," +
            "\"actions\":{\"disallows\":{\"skipping_next\":true}}," +
            "\"item\":{\"name\":\"Praise The Lord (Da Shine) (feat. Skepta)\",\"duration_ms\":200000," +
            "\"artists\":[{\"name\":\"A$AP Rocky\"},{\"name\":\"Skepta\"}]," +
            "\"album\":{\"name\":\"TESTING\",\"release_date\":\"2018-05-25\"," +
            "\"images\":[{\"url\":\"https://i.scdn.co/image/medium\",\"width\":300,\"height\":300}," +
            "{\"url\":\"https://i.scdn.co/image/large\",\"width\":640,\"height\":640}," +
            "{\"url\":\"https://i.scdn.co/image/small\",\"width\":64,\"height\":64}]}}}";

        [Fact]
        public void ParseNowPlaying_ReadsAllTrackMetadata()
        {
            TrackInfo info = SpotifyClient.ParseNowPlaying(TrackJson);

            Assert.NotNull(info);
            Assert.True(info.HasSession);
            Assert.Equal("api", info.Source);
            Assert.Equal(PlaybackItemKind.Track, info.ItemKind);
            Assert.True(info.IsTrack);
            Assert.Equal("Praise The Lord (Da Shine) (feat. Skepta)", info.Title);
            Assert.Equal("A$AP Rocky, Skepta", info.Artist);
            Assert.Equal("TESTING", info.Album);
            Assert.Equal(2018, info.Year);
            Assert.Equal("https://i.scdn.co/image/large", info.CoverUrl);
            Assert.True(info.IsPlaying);
            Assert.Equal("Phone", info.DeviceName);
            Assert.Equal(0.215, info.Progress, 6);
            Assert.True(info.CanTogglePlayPause);
            Assert.False(info.CanSkipNext);
            Assert.True(info.CanSkipPrevious);
        }

        [Theory]
        [InlineData(250000, 1.0)]
        [InlineData(-5000, 0.0)]
        [InlineData(0, 0.0)]
        [InlineData(100000, 0.5)]
        public void ParseNowPlaying_ClampsProgress(int progressMs, double expected)
        {
            string json =
                "{\"is_playing\":true,\"progress_ms\":" + progressMs +
                ",\"item\":{\"name\":\"Song\",\"duration_ms\":200000," +
                "\"artists\":[{\"name\":\"Artist\"}],\"album\":{\"name\":\"Album\"}}}";

            TrackInfo info = SpotifyClient.ParseNowPlaying(json);

            Assert.Equal(expected, info.Progress, 6);
        }

        [Fact]
        public void ParseNowPlaying_WithoutDurationHasZeroProgress()
        {
            const string json =
                "{\"is_playing\":true,\"progress_ms\":43000,\"item\":{\"name\":\"Song\"," +
                "\"artists\":[{\"name\":\"Artist\"}],\"album\":{\"name\":\"Album\"}}}";

            TrackInfo info = SpotifyClient.ParseNowPlaying(json);

            Assert.Equal(0, info.Progress);
        }

        [Fact]
        public void ParseNowPlaying_PausedUsesResumingPermission()
        {
            const string json =
                "{\"is_playing\":false,\"actions\":{\"disallows\":{\"pausing\":true,\"resuming\":true}}," +
                "\"item\":{\"name\":\"Song\",\"duration_ms\":1000," +
                "\"artists\":[{\"name\":\"Artist\"}],\"album\":{\"name\":\"Album\"}}}";

            TrackInfo info = SpotifyClient.ParseNowPlaying(json);

            Assert.False(info.IsPlaying);
            Assert.False(info.CanTogglePlayPause);
        }

        [Fact]
        public void ParseNowPlaying_PausedWithoutResumingDisallowCanPlay()
        {
            const string json =
                "{\"is_playing\":false,\"actions\":{\"disallows\":{\"pausing\":true}}," +
                "\"item\":{\"name\":\"Song\",\"duration_ms\":1000," +
                "\"artists\":[{\"name\":\"Artist\"}],\"album\":{\"name\":\"Album\"}}}";

            TrackInfo info = SpotifyClient.ParseNowPlaying(json);

            Assert.True(info.CanTogglePlayPause);
        }

        [Fact]
        public void ParseNowPlaying_WithoutDisallowsEnablesAllControls()
        {
            const string json =
                "{\"is_playing\":true,\"item\":{\"name\":\"Song\",\"duration_ms\":1000," +
                "\"artists\":[{\"name\":\"Artist\"}],\"album\":{\"name\":\"Album\"}}}";

            TrackInfo info = SpotifyClient.ParseNowPlaying(json);

            Assert.True(info.CanTogglePlayPause);
            Assert.True(info.CanSkipNext);
            Assert.True(info.CanSkipPrevious);
        }

        [Fact]
        public void ParseNowPlaying_ReadsPodcastShowMetadata()
        {
            const string json =
                "{\"is_playing\":true,\"progress_ms\":60000,\"device\":{\"name\":\"Desktop\"}," +
                "\"item\":{\"name\":\"Episode 12\",\"duration_ms\":120000," +
                "\"show\":{\"name\":\"A Podcast\",\"publisher\":\"Podcast Publisher\"," +
                "\"images\":[{\"url\":\"https://i.scdn.co/image/show\",\"width\":300}]}}}";

            TrackInfo info = SpotifyClient.ParseNowPlaying(json);

            Assert.True(info.HasSession);
            Assert.Equal(PlaybackItemKind.Episode, info.ItemKind);
            Assert.False(info.IsTrack);
            Assert.False(info.SupportsLibraryActions);
            Assert.Equal(string.Empty, info.SpotifyId);
            Assert.Equal("Episode 12", info.Title);
            Assert.Equal("Podcast Publisher", info.Artist);
            Assert.Equal("A Podcast", info.Album);
            Assert.Equal("https://i.scdn.co/image/show", info.CoverUrl);
            Assert.Null(info.Year);
            Assert.Equal(0.5, info.Progress, 6);
        }

        [Fact]
        public void ParseNowPlaying_AdvertisementHasSessionAndFullControls()
        {
            const string json =
                "{\"is_playing\":true,\"currently_playing_type\":\"ad\",\"device\":{\"name\":\"Phone\"}}";

            TrackInfo info = SpotifyClient.ParseNowPlaying(json);

            Assert.True(info.HasSession);
            Assert.Equal(PlaybackItemKind.Advertisement, info.ItemKind);
            Assert.False(info.IsTrack);
            Assert.False(info.SupportsLibraryActions);
            Assert.Equal("Advertisement", info.Title);
            Assert.Equal("Spotify", info.Artist);
            Assert.Equal(string.Empty, info.Album);
            Assert.Equal(string.Empty, info.SpotifyId);
            Assert.Equal("Phone", info.DeviceName);
            Assert.True(info.CanTogglePlayPause);
            Assert.True(info.CanSkipNext);
            Assert.True(info.CanSkipPrevious);
        }

        [Fact]
        public void ParseNowPlaying_KeepsTheTrackIdAndDuration()
        {
            const string json =
                "{\"is_playing\":true,\"progress_ms\":0,\"item\":{\"id\":\"4uLU6hMCjMI75M1A2tKUQC\"," +
                "\"type\":\"track\",\"is_local\":false,\"name\":\"Song\",\"duration_ms\":200000," +
                "\"artists\":[{\"name\":\"Artist\"}],\"album\":{\"name\":\"Album\"}}}";

            TrackInfo info = SpotifyClient.ParseNowPlaying(json);

            Assert.Equal(PlaybackItemKind.Track, info.ItemKind);
            Assert.True(info.IsTrack);
            Assert.True(info.SupportsLibraryActions);
            Assert.Equal("4uLU6hMCjMI75M1A2tKUQC", info.SpotifyId);
            Assert.Equal(200000, info.DurationMs);
        }

        [Fact]
        public void ParseNowPlaying_ClassifiesApiTrackWithoutIdAsNonActionable()
        {
            const string json =
                "{\"is_playing\":true,\"item\":{\"type\":\"track\",\"name\":\"Song\"," +
                "\"duration_ms\":1000,\"artists\":[{\"name\":\"Artist\"}],\"album\":{\"name\":\"Album\"}}}";

            TrackInfo info = SpotifyClient.ParseNowPlaying(json);

            Assert.Equal(PlaybackItemKind.Track, info.ItemKind);
            Assert.True(info.HasSession);
            Assert.False(info.SupportsLibraryActions);
        }

        [Fact]
        public void ParseNowPlaying_ClassifiesApiLocalFileAsNonActionable()
        {
            const string json =
                "{\"is_playing\":true,\"item\":{\"id\":\"file-id\",\"type\":\"track\",\"is_local\":true," +
                "\"name\":\"Local Song\",\"duration_ms\":1000," +
                "\"artists\":[{\"name\":\"Artist\"}],\"album\":{\"name\":\"Album\"}}}";

            TrackInfo info = SpotifyClient.ParseNowPlaying(json);

            Assert.Equal(PlaybackItemKind.LocalFile, info.ItemKind);
            Assert.True(info.HasSession);
            Assert.False(info.IsTrack);
            Assert.False(info.SupportsLibraryActions);
            Assert.Equal(string.Empty, info.SpotifyId);
            Assert.Equal("Local Song", info.Title);
        }

        [Fact]
        public void ParseNowPlaying_ClassifiesEpisodeFromTypeAsNonActionable()
        {
            const string json =
                "{\"is_playing\":true,\"currently_playing_type\":\"episode\",\"item\":{" +
                "\"id\":\"episode-id\",\"type\":\"episode\",\"name\":\"Episode 12\",\"duration_ms\":120000," +
                "\"show\":{\"name\":\"A Podcast\",\"publisher\":\"Podcast Publisher\"," +
                "\"images\":[{\"url\":\"https://i.scdn.co/image/show\",\"width\":300}]}}}";

            TrackInfo info = SpotifyClient.ParseNowPlaying(json);

            Assert.Equal(PlaybackItemKind.Episode, info.ItemKind);
            Assert.True(info.HasSession);
            Assert.False(info.IsTrack);
            Assert.False(info.SupportsLibraryActions);
            Assert.Equal(string.Empty, info.SpotifyId);
            Assert.Equal("Episode 12", info.Title);
            Assert.Equal("Podcast Publisher", info.Artist);
            Assert.Equal("A Podcast", info.Album);
            Assert.Equal("https://i.scdn.co/image/show", info.CoverUrl);
        }

        [Fact]
        public void ParseNowPlaying_ClassifiesUnknownTypeAsNonActionable()
        {
            const string json =
                "{\"is_playing\":true,\"item\":{\"id\":\"item-id\",\"type\":\"unknown\"," +
                "\"name\":\"Something\",\"duration_ms\":1000}}";

            TrackInfo info = SpotifyClient.ParseNowPlaying(json);

            Assert.Equal(PlaybackItemKind.Unknown, info.ItemKind);
            Assert.True(info.HasSession);
            Assert.False(info.IsTrack);
            Assert.False(info.SupportsLibraryActions);
            Assert.Equal(string.Empty, info.SpotifyId);
        }

        [Fact]
        public void LocalSessionTrack_DefaultsToAnActionableTrack()
        {
            var info = new TrackInfo { HasSession = true, Source = "local", Title = "Song", Artist = "Artist" };

            Assert.Equal(PlaybackItemKind.Track, info.ItemKind);
            Assert.True(info.IsTrack);
            Assert.True(info.SupportsLibraryActions);
        }

        [Fact]
        public void Empty_HasNoItemKindOrLibraryCapability()
        {
            TrackInfo info = TrackInfo.Empty();

            Assert.Equal(PlaybackItemKind.None, info.ItemKind);
            Assert.False(info.IsTrack);
            Assert.False(info.SupportsLibraryActions);
        }

        [Theory]
        [InlineData("\"id\":\"file-id\",\"type\":\"track\",\"is_local\":true")]
        [InlineData("\"id\":\"episode-id\",\"type\":\"episode\"")]
        [InlineData("\"type\":\"track\"")]
        public void ParseNowPlaying_IgnoresIdsThatCannotBeSaved(string itemFields)
        {
            string json =
                "{\"is_playing\":true,\"item\":{" + itemFields +
                ",\"name\":\"Song\",\"duration_ms\":1000," +
                "\"artists\":[{\"name\":\"Artist\"}],\"album\":{\"name\":\"Album\"}}}";

            TrackInfo info = SpotifyClient.ParseNowPlaying(json);

            Assert.Equal(string.Empty, info.SpotifyId ?? string.Empty);
        }

        [Theory]
        [InlineData("{\"is_playing\":false}")]
        [InlineData("{\"is_playing\":true,\"currently_playing_type\":\"track\"}")]
        [InlineData("{\"item\":null}")]
        public void ParseNowPlaying_WithoutPlayableItemReturnsEmpty(string json)
        {
            TrackInfo info = SpotifyClient.ParseNowPlaying(json);

            Assert.False(info.HasSession);
            Assert.Equal(string.Empty, info.Title);
        }

        [Fact]
        public void ParseNowPlaying_NullOrEmptyJsonReturnsNull()
        {
            Assert.Null(SpotifyClient.ParseNowPlaying(null));
            Assert.Null(SpotifyClient.ParseNowPlaying(string.Empty));
        }

        [Fact]
        public void ParseNowPlaying_ArrayRootReturnsEmpty()
        {
            TrackInfo info = SpotifyClient.ParseNowPlaying("[]");

            Assert.False(info.HasSession);
        }

        [Fact]
        public void ParseNowPlaying_MissingArtistsLeavesArtistEmpty()
        {
            const string json =
                "{\"is_playing\":true,\"item\":{\"name\":\"Song\",\"duration_ms\":1000," +
                "\"album\":{\"name\":\"Album\"}}}";

            TrackInfo info = SpotifyClient.ParseNowPlaying(json);

            Assert.Equal(string.Empty, info.Artist);
            Assert.Equal("Song", info.Title);
        }

        [Fact]
        public void ParseNowPlaying_IgnoresEmptyArtistNames()
        {
            const string json =
                "{\"is_playing\":true,\"item\":{\"name\":\"Song\",\"duration_ms\":1000," +
                "\"artists\":[{\"name\":\"First\"},{\"name\":\"\"},{\"name\":\"Second\"}]," +
                "\"album\":{\"name\":\"Album\"}}}";

            TrackInfo info = SpotifyClient.ParseNowPlaying(json);

            Assert.Equal("First, Second", info.Artist);
        }

        [Fact]
        public void ParseNowPlaying_InvalidReleaseDateLeavesYearEmpty()
        {
            const string json =
                "{\"is_playing\":true,\"item\":{\"name\":\"Song\",\"duration_ms\":1000," +
                "\"artists\":[{\"name\":\"Artist\"}]," +
                "\"album\":{\"name\":\"Album\",\"release_date\":\"unknown\"}}}";

            TrackInfo info = SpotifyClient.ParseNowPlaying(json);

            Assert.Null(info.Year);
        }

        [Fact]
        public void ParseNowPlaying_WithoutImagesHasNoCoverUrl()
        {
            const string json =
                "{\"is_playing\":true,\"item\":{\"name\":\"Song\",\"duration_ms\":1000," +
                "\"artists\":[{\"name\":\"Artist\"}],\"album\":{\"name\":\"Album\"}}}";

            TrackInfo info = SpotifyClient.ParseNowPlaying(json);

            Assert.Equal(string.Empty, info.CoverUrl);
        }

        [Fact]
        public void ParseNowPlaying_MalformedJsonThrows()
        {
            Assert.ThrowsAny<JsonException>(() => SpotifyClient.ParseNowPlaying("{\"item\":"));
        }
    }
}
