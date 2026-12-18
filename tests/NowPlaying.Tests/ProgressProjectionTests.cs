using System;
using Xunit;
using NowPlaying.Core;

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
        // A playing timeline valid 2 s ago at 10 s of a 100 s track reads as 12 s now.
        [InlineData(10000.0, 100000.0, true, 2000.0, 0.12)]
        // A paused session keeps the reported position.
        [InlineData(10000.0, 100000.0, false, 2000.0, 0.10)]
        // A timestamp after the read time (clock skew) does not project backwards.
        [InlineData(10000.0, 100000.0, true, -2000.0, 0.10)]
        // Extrapolation is clamped to the end of the track.
        [InlineData(99000.0, 100000.0, true, 5000.0, 1.0)]
        // A missing timestamp is not treated as decades of playback.
        [InlineData(10000.0, 100000.0, true, 0.0, 0.10)]
        public void FromTimeline_ExtendsAPlayingPositionToTheReadTime(
            double positionMs, double durationMs, bool isPlaying, double elapsedSinceUpdateMs,
            double expected)
        {
            DateTime readAt = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
            DateTime lastUpdated = elapsedSinceUpdateMs == 0.0
                ? DateTime.MinValue
                : readAt.AddMilliseconds(-elapsedSinceUpdateMs);

            Assert.Equal(expected,
                ProgressProjection.FromTimeline(positionMs, durationMs, isPlaying, readAt, lastUpdated), 6);
        }

        [Theory]
        [InlineData(double.NaN, 100000.0)]
        [InlineData(10000.0, 0.0)]
        public void FromTimeline_WithoutAUsableDurationHasNoProgress(double positionMs, double durationMs)
        {
            DateTime readAt = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

            Assert.Equal(0, ProgressProjection.FromTimeline(positionMs, durationMs, true,
                readAt, readAt.AddSeconds(-1)));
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
