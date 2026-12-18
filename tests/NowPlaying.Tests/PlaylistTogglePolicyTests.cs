using Xunit;
using NowPlaying.Application.Playlists;
using NowPlaying.Core;

namespace NowPlaying.Tests
{
    public sealed class PlaylistTogglePolicyTests
    {
        // PlaylistMembershipState is internal, so the theory data is passed as its integer value
        // (0 = Unknown, 1 = KnownNotContains, 2 = KnownContains) and cast in the assertion.
        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        public void CheckedItemAlwaysRemovesWhatTheUserSaw(int current)
        {
            Assert.Equal(PlaylistToggleAction.Remove, PlaylistTogglePolicy.Decide(
                PlaylistMembershipState.KnownContains, (PlaylistMembershipState)current));
        }

        [Fact]
        public void KnownUncheckedItemAddsWhileTheTrackIsStillKnownAbsent()
        {
            Assert.Equal(PlaylistToggleAction.Add, PlaylistTogglePolicy.Decide(
                PlaylistMembershipState.KnownNotContains, PlaylistMembershipState.KnownNotContains));
        }

        [Fact]
        public void KnownUncheckedItemDoesNotAddADuplicateIfAScanFoundTheTrack()
        {
            Assert.Equal(PlaylistToggleAction.None, PlaylistTogglePolicy.Decide(
                PlaylistMembershipState.KnownNotContains, PlaylistMembershipState.KnownContains));
        }

        [Fact]
        public void KnownUncheckedItemResolvesInsteadOfAddingAgainstUnknownMembership()
        {
            Assert.Equal(PlaylistToggleAction.Resolve, PlaylistTogglePolicy.Decide(
                PlaylistMembershipState.KnownNotContains, PlaylistMembershipState.Unknown));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        public void UnknownClickResolvesAndNeverAddsOrRemoves(int current)
        {
            Assert.Equal(PlaylistToggleAction.Resolve, PlaylistTogglePolicy.Decide(
                PlaylistMembershipState.Unknown, (PlaylistMembershipState)current));
        }
    }
}
