using System;
using System.IO;
using System.Threading.Tasks;
using Xunit;
using NowPlaying.Core;
using NowPlaying.Infrastructure.Storage;

namespace NowPlaying.Tests
{
    /// <summary>
    /// Covers media cache persistence and artwork precedence using SQLite in a temporary directory.
    /// Spotify's reuse of cached artwork is covered separately by SpotifyQueuePrefetchTests.
    /// </summary>
    public sealed class MediaCacheTests
    {
        private const string ApiCover = "https://i.scdn.co/image/cover";

        private static TrackInfo Track(string title = "Song", int? year = null, string coverUrl = null, byte[] cover = null)
        {
            return new TrackInfo
            {
                HasSession = true,
                Title = title,
                Artist = "Artist",
                Album = "Album",
                Year = year,
                CoverUrl = coverUrl,
                CoverBytes = cover
            };
        }

        [Fact]
        public async Task Reopen_RestoresYearAndCoverButNotSpotifyId()
        {
            using var temp = new TempDirectory();
            byte[] cover = [1, 2, 3];
            using (var cache = new MediaCache(temp.Path))
            {
                TrackInfo original = Track(year: 2018, coverUrl: ApiCover, cover: cover);
                original.SpotifyId = "other-release";
                await cache.PutAsync(original);
            }

            using var reopened = new MediaCache(temp.Path);
            TrackInfo restored = Track(coverUrl: ApiCover);
            Assert.True(await reopened.TryEnrichAsync(restored));
            Assert.Equal(2018, restored.Year);
            Assert.Equal(cover, restored.CoverBytes);
            Assert.Null(restored.SpotifyId);
        }

        [Fact]
        public async Task TryEnrichAsync_DoesNotOverwriteResolvedValues()
        {
            using var temp = new TempDirectory();
            using var cache = new MediaCache(temp.Path);
            await cache.PutAsync(Track(year: 2018, coverUrl: ApiCover, cover: [1]));

            TrackInfo resolved = Track(year: 2020, coverUrl: ApiCover, cover: [9]);
            Assert.True(await cache.TryEnrichAsync(resolved));
            Assert.Equal(2020, resolved.Year);
            Assert.Equal(new byte[] { 9 }, resolved.CoverBytes);
        }

        [Fact]
        public async Task PutAsync_DoesNotCacheFramesWithoutASession()
        {
            using var temp = new TempDirectory();
            using var cache = new MediaCache(temp.Path);
            TrackInfo frame = Track(year: 2018, cover: [1]);
            frame.HasSession = false;
            await cache.PutAsync(frame);

            Assert.False(await cache.TryEnrichAsync(Track()));
        }

        [Fact]
        public async Task PutAsync_DoesNotServeAnOldCoverUnderANewUrl()
        {
            using var temp = new TempDirectory();
            using var cache = new MediaCache(temp.Path);
            await cache.PutAsync(Track(coverUrl: ApiCover, cover: [1]));

            TrackInfo changed = Track(coverUrl: ApiCover + "-new");
            Assert.True(await cache.TryEnrichAsync(changed));
            Assert.False(changed.HasCover);
            await cache.PutAsync(changed);

            Assert.True(await cache.TryEnrichAsync(changed));
            Assert.False(changed.HasCover);
        }

        [Fact]
        public async Task PutAsync_PreservesTheApiCoverAndUpdatesTheYearDuringLocalPlayback()
        {
            using var temp = new TempDirectory();
            using var cache = new MediaCache(temp.Path);
            await cache.PutAsync(Track(year: 2018, coverUrl: ApiCover, cover: [1, 2, 3]));
            await cache.PutAsync(Track(year: 2020, cover: [4]));

            TrackInfo api = Track(coverUrl: ApiCover);
            Assert.True(await cache.TryEnrichAsync(api));
            Assert.Equal(2020, api.Year);
            Assert.Equal(new byte[] { 1, 2, 3 }, api.CoverBytes);
        }

        [Theory]
        [InlineData(null)]
        [InlineData(ApiCover)]
        public async Task PutAsync_ReplacesArtworkWhenTheBytesChange(string coverUrl)
        {
            using var temp = new TempDirectory();
            using var cache = new MediaCache(temp.Path);
            await cache.PutAsync(Track(year: 2018, coverUrl: coverUrl, cover: [1]));
            await cache.PutAsync(Track(coverUrl: coverUrl, cover: [2]));

            TrackInfo restored = Track(coverUrl: coverUrl);
            Assert.True(await cache.TryEnrichAsync(restored));
            Assert.Equal(2018, restored.Year);
            Assert.Equal(new byte[] { 2 }, restored.CoverBytes);
        }

        [Fact]
        public async Task PutAsync_FillsMissingApiArtworkFromALocalFrame()
        {
            using var temp = new TempDirectory();
            using var cache = new MediaCache(temp.Path);
            await cache.PutAsync(Track(coverUrl: ApiCover));
            await cache.PutAsync(Track(cover: [4]));
            await cache.PutAsync(Track());

            TrackInfo restored = Track(coverUrl: ApiCover);
            Assert.True(await cache.TryEnrichAsync(restored));
            Assert.Equal(new byte[] { 4 }, restored.CoverBytes);
        }

        [Theory]
        [InlineData(1, false)]
        [InlineData(0, true)]
        public async Task PruneAsync_RemovesOnlyEntriesOlderThanTheLifetime(int lifetimeDays, bool removed)
        {
            using var temp = new TempDirectory();
            using (var cache = new MediaCache(temp.Path))
            {
                await cache.PutAsync(Track(year: 2001));
                await cache.PruneAsync(TimeSpan.FromDays(lifetimeDays));
            }

            using var reopened = new MediaCache(temp.Path);
            Assert.Equal(!removed, await reopened.TryEnrichAsync(Track()));
        }

        [Fact]
        public async Task Reopen_RetainsTracksPastTheFormerLimit()
        {
            using var temp = new TempDirectory();
            using (var cache = new MediaCache(temp.Path))
            {
                for (int i = 0; i <= 300; i++)
                {
                    await cache.PutAsync(Track(title: $"Track {i}", year: 2000 + i % 21));
                }
            }

            using var reopened = new MediaCache(temp.Path);
            TrackInfo first = Track(title: "Track 0");
            TrackInfo last = Track(title: "Track 300");
            Assert.True(await reopened.TryEnrichAsync(first));
            Assert.True(await reopened.TryEnrichAsync(last));
            Assert.Equal(2000, first.Year);
            Assert.Equal(2006, last.Year);
        }

        [Fact]
        public async Task PutAsync_RebuildsWithoutImportingOrChangingLegacyFiles()
        {
            using var temp = new TempDirectory();
            string index = Path.Combine(temp.Path, "index.json");
            string cover = Path.Combine(temp.Path, "old-cover.jpg");
            string json = $$"""[{"Key":"{{Track().Key}}","Year":1999,"CoverFile":"old-cover.jpg"}]""";
            byte[] coverBytes = [7, 8, 9];
            File.WriteAllText(index, json);
            File.WriteAllBytes(cover, coverBytes);

            using (var cache = new MediaCache(temp.Path))
            {
                Assert.False(await cache.TryEnrichAsync(Track()));
                await cache.PutAsync(Track(year: 2020));
            }

            Assert.Equal(json, File.ReadAllText(index));
            Assert.Equal(coverBytes, File.ReadAllBytes(cover));
        }
    }
}
