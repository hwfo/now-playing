using System;
using System.IO;
using System.Threading.Tasks;
using Xunit;
using NowPlaying.Infrastructure.Media;

namespace NowPlaying.Tests
{
    public sealed class MediaSessionReaderTests
    {
        private static readonly DateTime Start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        private static readonly byte[] Cover = { 1, 2, 3, 4 };

        [Fact]
        public void ShouldReadThumbnail_NullThumbnailThenAvailable_RetriesAndCaches()
        {
            var state = new ThumbnailCacheState();

            Assert.False(state.ShouldReadThumbnail("track", thumbnailAvailable: false, Start, out byte[] cover));
            Assert.Null(cover);

            // The thumbnail appearing for the same key is picked up without waiting for a backoff.
            Assert.True(state.ShouldReadThumbnail("track", thumbnailAvailable: true, Start.AddSeconds(1), out cover));
            Assert.Null(cover);

            Assert.Same(Cover, state.CompleteRead("track", Cover, Start.AddSeconds(1)));

            Assert.False(state.ShouldReadThumbnail("track", thumbnailAvailable: true, Start.AddSeconds(2), out cover));
            Assert.Same(Cover, cover);
        }

        [Fact]
        public void ShouldReadThumbnail_FailedRead_WaitsForBackoffThenRetries()
        {
            var state = new ThumbnailCacheState();

            Assert.True(state.ShouldReadThumbnail("track", thumbnailAvailable: true, Start, out _));
            // ReadAsync records a read that threw through RecordFailure; the attempt is not cached.
            state.RecordFailure("track", Start);

            // The failed attempt is not cached: polls inside the backoff skip the read, then retry.
            Assert.False(state.ShouldReadThumbnail("track", true, Start.AddMilliseconds(1999), out byte[] cover));
            Assert.Null(cover);
            Assert.True(state.ShouldReadThumbnail("track", true, Start.AddSeconds(2), out cover));
            Assert.Null(cover);

            byte[] read = { 9, 9 };
            Assert.Same(read, state.CompleteRead("track", read, Start.AddSeconds(2)));
            Assert.False(state.ShouldReadThumbnail("track", true, Start.AddSeconds(3), out cover));
            Assert.Same(read, cover);
        }

        [Theory]
        [InlineData(null)]
        [InlineData(new byte[0])]
        public void ShouldReadThumbnail_NullOrEmptyBytes_AreTreatedLikeAFailure(byte[] bytes)
        {
            var state = new ThumbnailCacheState();

            Assert.True(state.ShouldReadThumbnail("track", true, Start, out _));
            Assert.Null(state.CompleteRead("track", bytes, Start));

            Assert.False(state.ShouldReadThumbnail("track", true, Start.AddSeconds(1), out byte[] cover));
            Assert.Null(cover);
            Assert.True(state.ShouldReadThumbnail("track", true, Start.AddSeconds(2), out cover));
            Assert.Null(cover);
        }

        [Fact]
        public void ShouldReadThumbnail_Success_DoesNotRereadForTheSameKey()
        {
            var state = new ThumbnailCacheState();

            Assert.True(state.ShouldReadThumbnail("track", true, Start, out _));
            state.CompleteRead("track", Cover, Start);

            foreach (int second in new[] { 1, 2, 5, 30, 120 })
            {
                Assert.False(state.ShouldReadThumbnail("track", true, Start.AddSeconds(second), out byte[] cover));
                Assert.Same(Cover, cover);
            }

            // A cached cover stays in use even when Windows stops reporting a thumbnail.
            Assert.False(state.ShouldReadThumbnail("track", false, Start.AddSeconds(121), out byte[] unavailable));
            Assert.Same(Cover, unavailable);
        }

        [Fact]
        public void ShouldReadThumbnail_KeyChange_ResetsCacheAndPermitsANewRead()
        {
            var state = new ThumbnailCacheState();

            Assert.True(state.ShouldReadThumbnail("first", true, Start, out _));
            state.CompleteRead("first", Cover, Start);

            Assert.True(state.ShouldReadThumbnail("second", true, Start.AddSeconds(1), out byte[] cover));
            Assert.Null(cover);

            byte[] second = { 7, 8 };
            Assert.Same(second, state.CompleteRead("second", second, Start.AddSeconds(1)));
            Assert.False(state.ShouldReadThumbnail("second", true, Start.AddSeconds(2), out cover));
            Assert.Same(second, cover);

            // Returning to the earlier track is another key change, so its old bytes are gone.
            Assert.True(state.ShouldReadThumbnail("first", true, Start.AddSeconds(3), out cover));
            Assert.Null(cover);
        }

        [Fact]
        public void ShouldReadThumbnail_KeyChange_DropsThePreviousBackoff()
        {
            var state = new ThumbnailCacheState();

            Assert.True(state.ShouldReadThumbnail("first", true, Start, out _));
            state.RecordFailure("first", Start);
            Assert.False(state.ShouldReadThumbnail("first", true, Start.AddSeconds(1), out _));

            Assert.True(state.ShouldReadThumbnail("second", true, Start.AddSeconds(1), out byte[] cover));
            Assert.Null(cover);
        }

        [Fact]
        public void ShouldReadThumbnail_AbsentThumbnail_IsNeverReadEvenWhenTheBackoffHasElapsed()
        {
            var state = new ThumbnailCacheState();

            Assert.True(state.ShouldReadThumbnail("track", true, Start, out _));
            state.RecordFailure("track", Start);

            Assert.False(state.ShouldReadThumbnail("track", false, Start.AddSeconds(10), out _));
            Assert.True(state.ShouldReadThumbnail("track", true, Start.AddSeconds(10), out _));
        }

        [Fact]
        public void ShouldReadThumbnail_FailedReads_BackOffExponentiallyUpToTheCap()
        {
            var state = new ThumbnailCacheState();
            DateTime now = Start;

            Assert.True(state.ShouldReadThumbnail("track", true, now, out _));
            state.RecordFailure("track", now);

            // 2s, 4s, 8s, 16s, then the 30s cap.
            foreach (double expectedDelaySeconds in new[] { 2.0, 4.0, 8.0, 16.0, 30.0, 30.0 })
            {
                DateTime retryAt = now.AddSeconds(expectedDelaySeconds);
                Assert.False(state.ShouldReadThumbnail("track", true, retryAt.AddTicks(-1), out _));
                Assert.True(state.ShouldReadThumbnail("track", true, retryAt, out _));
                now = retryAt;
                state.RecordFailure("track", now);
            }
        }

        [Fact]
        public void CompleteRead_ForAnOlderKey_DoesNotReplaceTheCurrentTracksCover()
        {
            var state = new ThumbnailCacheState();

            Assert.True(state.ShouldReadThumbnail("first", true, Start, out _));
            Assert.True(state.ShouldReadThumbnail("second", true, Start, out _));

            byte[] second = { 2 };
            Assert.Same(second, state.CompleteRead("second", second, Start));
            Assert.Null(state.CompleteRead("first", Cover, Start));

            Assert.False(state.ShouldReadThumbnail("second", true, Start.AddSeconds(1), out byte[] cover));
            Assert.Same(second, cover);
        }

        [Fact]
        public async Task ReadThumbnailBytesAsync_ReadsAllBytesUpToTheCap()
        {
            byte[] expected = { 1, 2, 3, 4, 5, 6, 7, 8 };
            using (var stream = new MemoryStream(expected))
            {
                Assert.Equal(expected, await MediaSessionReader.ReadThumbnailBytesAsync(stream, expected.Length));
            }
        }

        [Fact]
        public async Task ReadThumbnailBytesAsync_RejectsCoverBytesLargerThanTheCap()
        {
            using (var stream = new MemoryStream(new byte[9]))
            {
                await Assert.ThrowsAsync<InvalidDataException>(
                    () => MediaSessionReader.ReadThumbnailBytesAsync(stream, 8));
            }
        }

        [Fact]
        public async Task ReadThumbnailBytesAsync_EmptyStreamReturnsNoBytes()
        {
            using (var stream = new MemoryStream())
            {
                Assert.Empty(await MediaSessionReader.ReadThumbnailBytesAsync(stream, 8));
            }
        }
    }
}
