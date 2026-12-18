using System;
using Xunit;
using NowPlaying.Application.Playback;

namespace NowPlaying.Tests
{
    public sealed class LocalTrackResolvePolicyTests
    {
        [Theory]
        [InlineData(true, true, true, true, false)] // shutting down
        [InlineData(false, false, true, true, false)] // disconnected
        [InlineData(false, true, false, true, false)] // track was skipped
        [InlineData(false, true, true, false, false)] // a newer resolve owns the slot
        [InlineData(false, true, true, true, true)]
        public void ShouldStartDelayedResolve_OnlyStartsForTheStillCurrentTrack(bool uiSuppressed,
            bool isConnected, bool isStillCurrent, bool isLatestResolve, bool expected)
        {
            Assert.Equal(expected, LocalTrackResolvePolicy.ShouldStartDelayedResolve(
                uiSuppressed, isConnected, isStillCurrent, isLatestResolve));
        }

        [Fact]
        public void RetryDelay_HonorsTheRateLimitDeadlineWithABuffer()
        {
            Assert.Equal(
                TimeSpan.FromSeconds(10) + LocalTrackResolvePolicy.RateLimitBuffer,
                LocalTrackResolvePolicy.RetryDelay(rateLimited: true,
                    rateLimitRemaining: TimeSpan.FromSeconds(10), consecutiveFailures: 3));
            Assert.Equal(
                LocalTrackResolvePolicy.RateLimitBuffer,
                LocalTrackResolvePolicy.RetryDelay(rateLimited: true,
                    rateLimitRemaining: TimeSpan.Zero, consecutiveFailures: 1));
        }

        [Fact]
        public void RetryDelay_WithoutARateLimitBacksOffExponentiallyUpToTheCap()
        {
            Assert.Equal(TimeSpan.FromSeconds(2),
                LocalTrackResolvePolicy.RetryDelay(false, TimeSpan.Zero, 0));
            Assert.Equal(TimeSpan.FromSeconds(2),
                LocalTrackResolvePolicy.RetryDelay(false, TimeSpan.Zero, 1));
            Assert.Equal(TimeSpan.FromSeconds(4),
                LocalTrackResolvePolicy.RetryDelay(false, TimeSpan.Zero, 2));
            Assert.Equal(TimeSpan.FromSeconds(16),
                LocalTrackResolvePolicy.RetryDelay(false, TimeSpan.Zero, 4));
            Assert.Equal(LocalTrackResolvePolicy.MaxRetryDelay,
                LocalTrackResolvePolicy.RetryDelay(false, TimeSpan.Zero, 20));
        }

        [Fact]
        public void ShouldRetryAutomatically_StopsAfterTheConfiguredAttemptCount()
        {
            Assert.True(LocalTrackResolvePolicy.ShouldRetryAutomatically(0));
            Assert.True(LocalTrackResolvePolicy.ShouldRetryAutomatically(
                LocalTrackResolvePolicy.MaxAutomaticAttempts - 1));
            Assert.False(LocalTrackResolvePolicy.ShouldRetryAutomatically(
                LocalTrackResolvePolicy.MaxAutomaticAttempts));
            Assert.False(LocalTrackResolvePolicy.ShouldRetryAutomatically(20));
        }
    }
}
