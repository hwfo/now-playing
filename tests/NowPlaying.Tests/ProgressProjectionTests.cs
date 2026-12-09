using Xunit;

namespace NowPlaying.Tests
{
    public sealed class ProgressProjectionTests
    {
        [Theory]
        [InlineData(0.25, 200000.0, 10000.0, 0.30)]
        [InlineData(0.50, 200000.0, 50000.0, 0.75)]
        [InlineData(0.00, 300000.0, 0.0, 0.00)]
        [InlineData(0.90, 100000.0, 20000.0, 1.00)]
        [InlineData(0.50, 0.0, 50000.0, 0.50)]
        [InlineData(0.50, 200000.0, -250.0, 0.50)]
        [InlineData(0.50, double.NaN, 1000.0, 0.50)]
        [InlineData(double.NaN, 200000.0, 1000.0, 0.0)]
        public void Advance_ProjectsElapsedTimeAndStaysInRange(
            double anchor, double durationMs, double elapsedMs, double expected)
        {
            Assert.Equal(expected, ProgressProjection.Advance(anchor, durationMs, elapsedMs), 6);
        }

        [Theory]
        [InlineData(true, "local", true, 200000.0, true)]
        [InlineData(true, "api", true, 200000.0, false)]
        [InlineData(true, "local", false, 200000.0, false)]
        [InlineData(true, "local", true, 0.0, false)]
        [InlineData(false, "local", true, 200000.0, false)]
        public void Applies_UsesOnlyAPlayingLocalTrackWithAKnownDuration(
            bool hasSession, string source, bool isPlaying, double durationMs, bool expected)
        {
            var info = new TrackInfo
            {
                HasSession = hasSession,
                Source = source,
                IsPlaying = isPlaying,
                DurationMs = durationMs
            };

            Assert.Equal(expected, ProgressProjection.Applies(info));
        }

        [Fact]
        public void Applies_RejectsNull()
        {
            Assert.False(ProgressProjection.Applies(null));
        }
    }
}
