using System;
using Xunit;

namespace NowPlaying.Tests
{
    public sealed class TrackInfoTests
    {
        [Fact]
        public void Key_LengthPrefixesTitleArtistAndAlbum()
        {
            var info = new TrackInfo
            {
                Title = "Praise The Lord",
                Artist = "A$AP Rocky",
                Album = "TESTING"
            };

            Assert.Equal("v2:15:Praise The Lord10:A$AP Rocky7:TESTING", info.Key);
        }

        [Fact]
        public void Key_UsesZeroLengthsForNullParts()
        {
            var info = new TrackInfo();

            Assert.Equal("v2:0:0:0:", info.Key);
        }

        [Fact]
        public void Key_DistinguishesTracksThatOnlyDifferByOnePart()
        {
            var first = new TrackInfo { Title = "Song", Artist = "Artist", Album = "Album" };
            var second = new TrackInfo { Title = "Song", Artist = "Artist", Album = "Other Album" };

            Assert.NotEqual(first.Key, second.Key);
        }

        [Fact]
        public void Key_DoesNotCollideWhenAFieldContainsTheOldSeparator()
        {
            var first = new TrackInfo { Title = "Song\u001fArtist", Artist = "Album", Album = string.Empty };
            var second = new TrackInfo { Title = "Song", Artist = "Artist\u001fAlbum", Album = string.Empty };

            // The old raw-separator key made these two different songs identical.
            Assert.Equal(
                first.Title + "\u001f" + first.Artist + "\u001f" + first.Album,
                second.Title + "\u001f" + second.Artist + "\u001f" + second.Album);
            Assert.NotEqual(first.Key, second.Key);
            Assert.False(first.Key.Contains('\u001f'));
            Assert.False(second.Key.Contains('\u001f'));
        }

        [Fact]
        public void Key_IsUnambiguousWhenFieldsContainColonsAndDigits()
        {
            var first = new TrackInfo { Title = "1:a", Artist = "b", Album = "c" };
            var second = new TrackInfo { Title = "1", Artist = "a", Album = "b:c" };

            Assert.NotEqual(first.Key, second.Key);
        }

        [Fact]
        public void Key_IsDisjointFromTheOldRawSeparatorFormat()
        {
            var info = new TrackInfo { Title = "Song", Artist = "Artist", Album = "Album" };
            string oldKey = info.Title + "\u001f" + info.Artist + "\u001f" + info.Album;

            Assert.NotEqual(oldKey, info.Key);
            Assert.False(info.Key.Contains('\u001f'));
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

        [Fact]
        public void IsSameSong_RejectsFramesWithEmptyTitles()
        {
            var empty = new TrackInfo { Title = string.Empty, Artist = "Artist", Album = "Album" };
            var whitespace = new TrackInfo { Title = "   ", Artist = "Artist", Album = "Album" };
            var titled = new TrackInfo { Title = "Song", Artist = "Artist", Album = "Album" };

            Assert.False(empty.IsSameSong(whitespace));
            Assert.False(empty.IsSameSong(empty));
            Assert.False(TrackInfo.Empty().IsSameSong(TrackInfo.Empty()));
            Assert.False(empty.IsSameSong(titled));
            Assert.False(titled.IsSameSong(empty));
        }
    }
}
