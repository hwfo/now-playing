using System;
using System.IO;
using System.Linq;
using Xunit;

namespace NowPlaying.Tests
{
    public sealed class MediaCacheTests
    {
        private static TrackInfo Track(string title = "Song", string artist = "Artist",
            string album = "Album", int? year = null, string coverUrl = null, byte[] cover = null)
        {
            return new TrackInfo
            {
                HasSession = true,
                Source = "local",
                Title = title,
                Artist = artist,
                Album = album,
                Year = year,
                CoverUrl = coverUrl,
                CoverBytes = cover
            };
        }

        [Fact]
        public void Put_CreatesDirectoryAndIndex()
        {
            using (var temp = new TempDirectory())
            {
                string directory = Path.Combine(temp.Path, "cache");
                var cache = new MediaCache(directory);

                cache.Put(Track(year: 2018));

                Assert.True(Directory.Exists(directory));
                Assert.True(File.Exists(Path.Combine(directory, "index.json")));
            }
        }

        [Fact]
        public void TryEnrich_RestoresMetadataAndCover()
        {
            using (var temp = new TempDirectory())
            {
                var cache = new MediaCache(temp.Path);
                byte[] cover = { 1, 2, 3, 4 };
                TrackInfo original = Track(year: 2018, coverUrl: "https://example/cover", cover: cover);
                cache.Put(original);

                var restored = new TrackInfo
                {
                    HasSession = true,
                    Title = original.Title,
                    Artist = original.Artist,
                    Album = original.Album,
                    CoverUrl = original.CoverUrl
                };

                Assert.True(cache.TryEnrich(restored));
                Assert.Equal(2018, restored.Year);
                Assert.Equal(cover, restored.CoverBytes);
                Assert.True(restored.HasCover);
            }
        }

        [Fact]
        public void TryEnrich_DoesNotOverwriteResolvedValues()
        {
            using (var temp = new TempDirectory())
            {
                var cache = new MediaCache(temp.Path);
                cache.Put(Track(year: 2018, coverUrl: "https://example/cover", cover: new byte[] { 1 }));

                var info = Track(year: 2020, coverUrl: "https://example/cover", cover: new byte[] { 9, 9 });
                Assert.True(cache.TryEnrich(info));
                Assert.Equal(2020, info.Year);
                Assert.Equal(new byte[] { 9, 9 }, info.CoverBytes);
            }
        }

        [Fact]
        public void TryEnrich_RestoresTheResolvedSpotifyIdForLocalTracks()
        {
            using (var temp = new TempDirectory())
            {
                var cache = new MediaCache(temp.Path);
                TrackInfo original = Track();
                original.SpotifyId = "5oOZGQnZZToIHI55lw2E97";
                cache.Put(original);

                var restored = Track();

                Assert.True(cache.TryEnrich(restored));
                Assert.Equal("5oOZGQnZZToIHI55lw2E97", restored.SpotifyId);
            }
        }

        [Fact]
        public void TryEnrich_DoesNotPutALocalSpotifyIdOnAnApiFrame()
        {
            using (var temp = new TempDirectory())
            {
                var cache = new MediaCache(temp.Path);
                TrackInfo original = Track();
                original.SpotifyId = "local-id";
                cache.Put(original);

                var api = Track();
                api.Source = "api";

                Assert.True(cache.TryEnrich(api));
                Assert.Equal(string.Empty, api.SpotifyId ?? string.Empty);
            }
        }

        [Fact]
        public void Cache_PersistsTheResolvedSpotifyId()
        {
            using (var temp = new TempDirectory())
            {
                var first = new MediaCache(temp.Path);
                TrackInfo original = Track();
                original.SpotifyId = "track-id";
                first.Put(original);

                var second = new MediaCache(temp.Path);
                var restored = Track();

                Assert.True(second.TryEnrich(restored));
                Assert.Equal("track-id", restored.SpotifyId);
            }
        }

        [Fact]
        public void Put_KeepsTheResolvedSpotifyIdWhenTheFrameHasNone()
        {
            using (var temp = new TempDirectory())
            {
                var cache = new MediaCache(temp.Path);
                TrackInfo withId = Track();
                withId.SpotifyId = "track-id";
                cache.Put(withId);
                cache.Put(Track());

                var restored = Track();

                Assert.True(cache.TryEnrich(restored));
                Assert.Equal("track-id", restored.SpotifyId);
            }
        }

        [Fact]
        public void TryEnrich_UnknownKeyReturnsFalse()
        {
            using (var temp = new TempDirectory())
            {
                var cache = new MediaCache(temp.Path);

                Assert.False(cache.TryEnrich(Track()));
            }
        }

        [Fact]
        public void TryEnrich_WithNullReturnsFalse()
        {
            using (var temp = new TempDirectory())
            {
                var cache = new MediaCache(temp.Path);

                Assert.False(cache.TryEnrich(null));
            }
        }

        [Fact]
        public void Put_WithoutSessionIsIgnored()
        {
            using (var temp = new TempDirectory())
            {
                var cache = new MediaCache(temp.Path);

                cache.Put(TrackInfo.Empty());

                Assert.False(File.Exists(Path.Combine(temp.Path, "index.json")));
            }
        }

        [Fact]
        public void GetCover_RequiresMatchingKeyAndUrl()
        {
            using (var temp = new TempDirectory())
            {
                var cache = new MediaCache(temp.Path);
                TrackInfo info = Track(coverUrl: "https://example/cover", cover: new byte[] { 1, 2 });
                cache.Put(info);

                Assert.Equal(new byte[] { 1, 2 }, cache.GetCover(info.Key, "https://example/cover"));
                Assert.Null(cache.GetCover(info.Key, "https://example/other"));
                Assert.Null(cache.GetCover("unknown", "https://example/cover"));
                Assert.Null(cache.GetCover(null, "https://example/cover"));
            }
        }

        [Fact]
        public void Cache_PersistsAcrossInstances()
        {
            using (var temp = new TempDirectory())
            {
                var first = new MediaCache(temp.Path);
                first.Put(Track(year: 1999));

                var second = new MediaCache(temp.Path);
                var info = Track();

                Assert.True(second.TryEnrich(info));
                Assert.Equal(1999, info.Year);
            }
        }

        [Fact]
        public void Remove_DeletesEntryAndCoverFile()
        {
            using (var temp = new TempDirectory())
            {
                var cache = new MediaCache(temp.Path);
                TrackInfo info = Track(coverUrl: "https://example/cover", cover: new byte[] { 1, 2, 3 });
                cache.Put(info);
                Assert.Single(Directory.GetFiles(temp.Path, "*.img"));

                cache.Remove(info.Key);

                Assert.Null(cache.GetCover(info.Key, "https://example/cover"));
                Assert.False(cache.TryEnrich(Track()));
                Assert.Empty(Directory.GetFiles(temp.Path, "*.img"));
            }
        }

        [Fact]
        public void Remove_UnknownKeyDoesNotThrow()
        {
            using (var temp = new TempDirectory())
            {
                var cache = new MediaCache(temp.Path);

                cache.Remove("missing");
                cache.Remove(null);
            }
        }

        [Fact]
        public void Load_DropsReferenceToMissingCoverFile()
        {
            using (var temp = new TempDirectory())
            {
                var first = new MediaCache(temp.Path);
                TrackInfo info = Track(coverUrl: "https://example/cover", cover: new byte[] { 1, 2 });
                first.Put(info);
                File.Delete(Directory.GetFiles(temp.Path, "*.img").Single());

                var second = new MediaCache(temp.Path);
                var restored = Track(coverUrl: "https://example/cover");

                Assert.True(second.TryEnrich(restored));
                Assert.Null(restored.CoverBytes);
            }
        }

        [Fact]
        public void Put_ReplacingCoverDeletesTheOldCoverFile()
        {
            using (var temp = new TempDirectory())
            {
                var cache = new MediaCache(temp.Path);
                TrackInfo first = Track(coverUrl: "https://example/one", cover: new byte[] { 1 });
                TrackInfo second = Track(coverUrl: "https://example/two", cover: new byte[] { 2 });
                cache.Put(first);
                cache.Put(second);

                Assert.Single(Directory.GetFiles(temp.Path, "*.img"));
                Assert.Null(cache.GetCover(second.Key, first.CoverUrl));
                Assert.Equal(new byte[] { 2 }, cache.GetCover(second.Key, second.CoverUrl));
            }
        }

        [Fact]
        public void Put_KeepsExistingCoverWhenNewFrameHasNone()
        {
            using (var temp = new TempDirectory())
            {
                var cache = new MediaCache(temp.Path);
                TrackInfo withCover = Track(coverUrl: "https://example/cover", cover: new byte[] { 5, 6 });
                cache.Put(withCover);
                cache.Put(Track(coverUrl: "https://example/cover"));

                var restored = Track(coverUrl: "https://example/cover");
                Assert.True(cache.TryEnrich(restored));
                Assert.Equal(new byte[] { 5, 6 }, restored.CoverBytes);
            }
        }

        [Fact]
        public void Put_StoresSeparateEntriesPerTrack()
        {
            using (var temp = new TempDirectory())
            {
                var cache = new MediaCache(temp.Path);
                cache.Put(Track("First Song", year: 2001));
                cache.Put(Track("Second Song", year: 2002));

                var first = Track("First Song");
                var second = Track("Second Song");
                Assert.True(cache.TryEnrich(first));
                Assert.True(cache.TryEnrich(second));
                Assert.Equal(2001, first.Year);
                Assert.Equal(2002, second.Year);
            }
        }
    }
}
