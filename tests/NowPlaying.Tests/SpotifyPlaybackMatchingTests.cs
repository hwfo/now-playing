using Xunit;
using NowPlaying.Core;
using NowPlaying.Infrastructure.Spotify;

namespace NowPlaying.Tests
{
    /// <summary>
    /// Covers metadata agreement between Windows and Spotify playback frames without network or UI access.
    /// The HTTP track-ID resolution contract is tested separately.
    /// </summary>
    public sealed class SpotifyPlaybackMatchingTests
    {
        private static TrackInfo Track(string title, string artist = "Artist", double durationMs = 0,
            string album = "")
        {
            return new TrackInfo
            {
                HasSession = true,
                ItemKind = PlaybackItemKind.Track,
                Source = "local",
                Title = title,
                Artist = artist,
                Album = album,
                DurationMs = durationMs
            };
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

    }
}
