using System;
using Xunit;

namespace NowPlaying.Tests
{
    public sealed class TrackInfoTests
    {
        [Fact]
        public void Key_CombinesTitleArtistAndAlbumWithUnitSeparator()
        {
            var info = new TrackInfo
            {
                Title = "Praise The Lord",
                Artist = "A$AP Rocky",
                Album = "TESTING"
            };

            Assert.Equal("Praise The Lord\u001fA$AP Rocky\u001fTESTING", info.Key);
        }

        [Fact]
        public void Key_UsesEmptyStringsForNullParts()
        {
            var info = new TrackInfo();

            Assert.Equal("\u001f\u001f", info.Key);
        }

        [Fact]
        public void Key_DistinguishesTracksThatOnlyDifferByOnePart()
        {
            var first = new TrackInfo { Title = "Song", Artist = "Artist", Album = "Album" };
            var second = new TrackInfo { Title = "Song", Artist = "Artist", Album = "Other Album" };

            Assert.NotEqual(first.Key, second.Key);
        }

        [Theory]
        [InlineData(null, false)]
        [InlineData(new byte[0], false)]
        [InlineData(new byte[] { 1 }, true)]
        public void HasCover_RequiresNonEmptyBytes(byte[] bytes, bool expected)
        {
            var info = new TrackInfo { CoverBytes = bytes };

            Assert.Equal(expected, info.HasCover);
        }

        [Fact]
        public void Empty_ClearsPlaybackStateAndSession()
        {
            DateTime before = DateTime.UtcNow;

            TrackInfo info = TrackInfo.Empty();

            Assert.False(info.HasSession);
            Assert.Equal(string.Empty, info.Title);
            Assert.Equal(string.Empty, info.Artist);
            Assert.Equal(string.Empty, info.Album);
            Assert.Equal(0, info.Progress);
            Assert.Equal(0, info.DurationMs);
            Assert.False(info.CanTogglePlayPause);
            Assert.False(info.CanSkipNext);
            Assert.False(info.CanSkipPrevious);
            Assert.False(info.HasCover);
            Assert.InRange(info.ReadAtUtc, before, DateTime.UtcNow);
        }

        [Fact]
        public void IsSameSong_IgnoresAlbumCaseAndOuterWhitespace()
        {
            var fromApi = new TrackInfo
            {
                Title = " Game Changer ",
                Artist = "Hysta, X-Pander",
                Album = "Game Changer"
            };
            var fromDesktop = new TrackInfo
            {
                Title = "game changer",
                Artist = "hysta, x-pander",
                Album = string.Empty
            };

            Assert.True(fromApi.IsSameSong(fromDesktop));
        }

        [Fact]
        public void IsSameSong_RejectsADifferentTitleOrArtist()
        {
            var playing = new TrackInfo { Title = "Game Changer", Artist = "Hysta, X-Pander" };

            Assert.False(playing.IsSameSong(new TrackInfo { Title = "Partycrasher", Artist = "Hysta, X-Pander" }));
            Assert.False(playing.IsSameSong(new TrackInfo { Title = "Game Changer", Artist = "Runeforce" }));
        }

        [Fact]
        public void IsSameSong_AcceptsAMissingArtistOnEitherSide()
        {
            var withArtist = new TrackInfo { Title = "Game Changer", Artist = "Hysta, X-Pander" };
            var withoutArtist = new TrackInfo { Title = "Game Changer", Artist = string.Empty };

            Assert.True(withArtist.IsSameSong(withoutArtist));
            Assert.True(withoutArtist.IsSameSong(withArtist));
        }

        [Fact]
        public void IsSameSong_RejectsNull()
        {
            var info = new TrackInfo { Title = "Game Changer", Artist = "Hysta, X-Pander" };

            Assert.False(info.IsSameSong(null));
        }
    }
}
