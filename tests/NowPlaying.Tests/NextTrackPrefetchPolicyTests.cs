using Xunit;
using NowPlaying.Application.Playback;

namespace NowPlaying.Tests
{
    public sealed class NextTrackPrefetchPolicyTests
    {
        [Theory]
        [InlineData(true, true, 200000.0, 0.95, true)]
        [InlineData(true, true, 200000.0, 0.89, false)]
        [InlineData(false, true, 200000.0, 0.99, false)]
        [InlineData(true, false, 200000.0, 0.99, false)]
        [InlineData(true, true, 0.0, 0.99, false)]
        [InlineData(true, true, 10000.0, 0.0, true)]
        public void ShouldPrefetch_OnlyNearTheEndOfAPlayingApiTrack(bool useApi, bool isPlaying,
            double durationMs, double progress, bool expected)
        {
            Assert.Equal(expected, NextTrackPrefetchPolicy.ShouldPrefetch(useApi, isPlaying,
                durationMs, progress, "track-key", null));
        }

        [Theory]
        [InlineData("track-a", "track-a", false)]
        [InlineData("track-a", "track-b", true)]
        [InlineData(null, null, false)]
        [InlineData("", "track-a", false)]
        public void ShouldPrefetch_AttemptsAtMostOncePerTrackKey(string currentKey,
            string lastPrefetchKey, bool expected)
        {
            Assert.Equal(expected, NextTrackPrefetchPolicy.ShouldPrefetch(true, true, 200000.0, 0.95,
                currentKey, lastPrefetchKey));
        }
    }
}
