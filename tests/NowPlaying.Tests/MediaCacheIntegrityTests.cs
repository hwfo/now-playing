using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xunit;

namespace NowPlaying.Tests
{
    public sealed class MediaCacheIntegrityTests
    {
        private static readonly DateTime Start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        private static readonly byte[] Png = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4 };
        private static readonly byte[] Jpeg = { 0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4, 5, 6, 7, 8 };
        private static readonly byte[] Png2 = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 5, 6, 7, 8 };
        private static readonly byte[] LocalThumb = { 0xFF, 0xD8, 0xFF, 0xE1, 9, 9, 9, 9 };
        private const string ApiCoverUrl = "https://i.scdn.co/image/cover";

        [Fact]
        public void Options_DefaultTo300EntriesAnd200Mb()
        {
            var options = new MediaCacheOptions();

            Assert.Equal(300, options.MaxEntries);
            Assert.Equal(200L * 1024 * 1024, options.MaxBytes);
            Assert.Same(TimeProvider.System, options.Clock);
        }

        // ---- Fast path: missing files and changed bytes -------------------------------------

        [Fact]
        public void Put_MissingCoverFileAtRuntime_RewritesTheCover()
        {
            using (var temp = new TempDirectory())
            {
                var cache = new MediaCache(temp.Path, new MediaCacheOptions { Clock = Clock() });
                TrackInfo info = Track(coverUrl: ApiCoverUrl, cover: Png);
                cache.Put(info);

                string coverPath = Path.Combine(temp.Path, GeneratedName(Png));
                Assert.True(File.Exists(coverPath));
                File.Delete(coverPath);

                cache.Put(Track(coverUrl: ApiCoverUrl, cover: Png));

                Assert.True(File.Exists(coverPath));
                Assert.Equal(Png, File.ReadAllBytes(coverPath));
                Assert.Equal(Png, cache.GetCover(info.Key, ApiCoverUrl));
            }
        }

        [Fact]
        public void Put_SameKeyAndUrlChangedBytes_ReplacesTheStoredCover()
        {
            using (var temp = new TempDirectory())
            {
                var cache = new MediaCache(temp.Path, new MediaCacheOptions { Clock = Clock() });
                TrackInfo original = Track(coverUrl: ApiCoverUrl, cover: Png);
                cache.Put(original);

                // Png and Png2 have the same length, so a length-only fast path would miss this.
                cache.Put(Track(coverUrl: ApiCoverUrl, cover: Png2));

                Assert.Equal(Png2, cache.GetCover(original.Key, ApiCoverUrl));
                Assert.Equal(new[] { GeneratedName(Png2) }, CoverFiles(temp.Path));
            }
        }

        [Fact]
        public void Put_SameKeyChangedLocalBytes_ReplacesTheStoredCover()
        {
            using (var temp = new TempDirectory())
            {
                var cache = new MediaCache(temp.Path, new MediaCacheOptions { Clock = Clock() });
                TrackInfo original = Track(cover: Png);
                cache.Put(original);

                cache.Put(Track(cover: Png2));

                Assert.Equal(Png2, cache.GetCover(original.Key, string.Empty));
                Assert.Equal(new[] { GeneratedName(Png2) }, CoverFiles(temp.Path));
            }
        }

        // ---- Recency, Flush and eviction ------------------------------------------------------

        [Fact]
        public void Put_HitRefreshesRecencyInMemoryWithoutWritingTheIndexUntilFlush()
        {
            using (var temp = new TempDirectory())
            {
                StubTimeProvider clock = Clock();
                var cache = new MediaCache(temp.Path,
                    new MediaCacheOptions { MaxEntries = 2, Clock = clock });
                TrackInfo first = Track("First", cover: Png);
                cache.Put(first);
                cache.Put(Track("Second", cover: Jpeg));

                string indexPath = Path.Combine(temp.Path, "index.json");
                string beforeHit = File.ReadAllText(indexPath);
                clock.Advance(TimeSpan.FromMinutes(10));

                cache.Put(Track("First", cover: Png));

                // A hit updates recency in memory only: polling does not rewrite the index.
                Assert.Equal(beforeHit, File.ReadAllText(indexPath));

                cache.Flush();

                List<CacheIndexEntry> saved = ReadIndex(temp.Path);
                Assert.Equal(Start.AddMinutes(10), saved.Single(e => e.Key == first.Key).LastSeenUtc);
                Assert.Equal(Start, saved.Single(e => e.Title == "Second").LastSeenUtc);
            }
        }

        [Fact]
        public void TryEnrich_HitRefreshesRecencyAndPersistsOnFlush()
        {
            using (var temp = new TempDirectory())
            {
                TrackInfo first = Track("First");
                TrackInfo second = Track("Second");
                WriteIndex(temp.Path,
                    EntryFor(first, CoverFile(temp.Path, Png), contentAddressed: true, lastSeen: Start),
                    EntryFor(second, CoverFile(temp.Path, Jpeg), contentAddressed: true, lastSeen: Start.AddMinutes(1)));

                StubTimeProvider clock = Clock(Start.AddMinutes(10));
                var cache = new MediaCache(temp.Path,
                    new MediaCacheOptions { MaxEntries = 2, Clock = clock });
                string indexPath = Path.Combine(temp.Path, "index.json");
                string beforeHit = File.ReadAllText(indexPath);

                TrackInfo probe = Track("First");
                Assert.True(cache.TryEnrich(probe));
                Assert.Equal(Png, probe.CoverBytes);
                Assert.Equal(beforeHit, File.ReadAllText(indexPath));
                cache.Flush();

                List<CacheIndexEntry> saved = ReadIndex(temp.Path);
                Assert.Equal(Start.AddMinutes(10), saved.Single(e => e.Key == first.Key).LastSeenUtc);
                Assert.Equal(Start.AddMinutes(1), saved.Single(e => e.Key == second.Key).LastSeenUtc);
            }
        }

        [Fact]
        public void FlushMediaCacheForShutdown_PersistsRecencyAndToleratesAMissingCache()
        {
            using (var temp = new TempDirectory())
            {
                StubTimeProvider clock = Clock();
                var cache = new MediaCache(temp.Path, new MediaCacheOptions { Clock = clock });
                cache.Put(Track("Song", cover: Png));
                string indexPath = Path.Combine(temp.Path, "index.json");
                string beforeHit = File.ReadAllText(indexPath);
                clock.Advance(TimeSpan.FromMinutes(5));
                cache.Put(Track("Song", cover: Png));

                Assert.Equal(beforeHit, File.ReadAllText(indexPath));

                TrayAppContext.FlushMediaCacheForShutdown(cache);

                Assert.Equal(Start.AddMinutes(5), Assert.Single(ReadIndex(temp.Path)).LastSeenUtc);
                TrayAppContext.FlushMediaCacheForShutdown(null);
            }
        }

        [Fact]
        public void ReplayRecencySurvivesRestartAndEvictsTheOlderTrack()
        {
            using (var temp = new TempDirectory())
            {
                StubTimeProvider clock = Clock();
                var first = new MediaCache(temp.Path, new MediaCacheOptions { MaxEntries = 2, Clock = clock });
                TrackInfo a = Track("A", cover: Png);
                TrackInfo b = Track("B", cover: Jpeg);
                TrackInfo c = Track("C", cover: Png2);
                first.Put(a);
                clock.Advance(TimeSpan.FromMinutes(1));
                first.Put(b);
                clock.Advance(TimeSpan.FromMinutes(1));

                // A replay-only session: only the unchanged A frame is seen again.
                first.Put(Track("A", cover: Png));
                clock.Advance(TimeSpan.FromMinutes(1));
                first.Flush();

                var second = new MediaCache(temp.Path, new MediaCacheOptions { MaxEntries = 2, Clock = clock });
                Assert.Equal(2, second.EntryCount);
                clock.Advance(TimeSpan.FromMinutes(1));
                second.Put(c);

                Assert.Equal(2, second.EntryCount);
                Assert.False(second.TryEnrich(Track("B")));
                Assert.True(second.TryEnrich(Track("A")));
                Assert.True(second.TryEnrich(Track("C")));
                Assert.True(File.Exists(Path.Combine(temp.Path, GeneratedName(Png))));
                Assert.True(File.Exists(Path.Combine(temp.Path, GeneratedName(Png2))));
                Assert.False(File.Exists(Path.Combine(temp.Path, GeneratedName(Jpeg))));
            }
        }

        [Fact]
        public void Put_EvictsTheOldestEntryAtTheInjectedEntryCap()
        {
            using (var temp = new TempDirectory())
            {
                StubTimeProvider clock = Clock();
                var cache = new MediaCache(temp.Path,
                    new MediaCacheOptions { MaxEntries = 2, Clock = clock });
                cache.Put(Track("A", cover: Png));
                clock.Advance(TimeSpan.FromMinutes(1));
                cache.Put(Track("B", cover: Jpeg));
                clock.Advance(TimeSpan.FromMinutes(1));
                cache.Put(Track("C", cover: Png2));

                Assert.Equal(2, cache.EntryCount);
                Assert.False(cache.TryEnrich(Track("A")));
                Assert.True(cache.TryEnrich(Track("B")));
                Assert.True(cache.TryEnrich(Track("C")));
                Assert.False(File.Exists(Path.Combine(temp.Path, GeneratedName(Png))));
            }
        }

        [Fact]
        public void Put_EnforcesTheInjectedByteCapAndCountsSharedCoversOnce()
        {
            using (var temp = new TempDirectory())
            {
                StubTimeProvider clock = Clock();
                // Each cover is 12 bytes; Png and Jpeg are different images of equal size.
                var cache = new MediaCache(temp.Path,
                    new MediaCacheOptions { MaxEntries = 10, MaxBytes = 12, Clock = clock });
                TrackInfo a = Track("A", cover: Png);
                TrackInfo b = Track("B", cover: Png);
                cache.Put(a);
                clock.Advance(TimeSpan.FromMinutes(1));
                cache.Put(b);

                // One shared file counts once, so both tracks fit under the 12-byte cap.
                Assert.Equal(2, cache.EntryCount);
                Assert.Equal(new[] { GeneratedName(Png) }, CoverFiles(temp.Path));
                Assert.Equal(Png, cache.GetCover(a.Key, string.Empty));
                Assert.Equal(Png, cache.GetCover(b.Key, string.Empty));

                clock.Advance(TimeSpan.FromMinutes(1));
                TrackInfo c = Track("C", cover: Jpeg);
                cache.Put(c);

                // C plus either shared-cover track would need 24 bytes; only C fits.
                Assert.Equal(1, cache.EntryCount);
                Assert.Equal(new[] { GeneratedName(Jpeg) }, CoverFiles(temp.Path));
                Assert.False(cache.TryEnrich(Track("A")));
                Assert.False(cache.TryEnrich(Track("B")));
                Assert.True(cache.TryEnrich(Track("C")));
            }
        }

        // ---- Load: caps, sweeps, corrupt/missing indexes -------------------------------------

        [Fact]
        public void Load_TrimsAnOversizedIndexAndRemovesEvictedCovers()
        {
            using (var temp = new TempDirectory())
            {
                var entries = new List<CacheIndexEntry>();
                byte[] coverA = CoverBytes(1);
                byte[] coverB = CoverBytes(2);
                byte[] coverC = CoverBytes(3);
                byte[] coverD = CoverBytes(4);
                byte[] coverE = CoverBytes(5);
                entries.Add(EntryFor(Track("A"), CoverFile(temp.Path, coverA), true, Start));
                entries.Add(EntryFor(Track("B"), CoverFile(temp.Path, coverB), true, Start.AddMinutes(1)));
                entries.Add(EntryFor(Track("C"), CoverFile(temp.Path, coverC), true, Start.AddMinutes(2)));
                entries.Add(EntryFor(Track("D"), CoverFile(temp.Path, coverD), true, Start.AddMinutes(3)));
                entries.Add(EntryFor(Track("E"), CoverFile(temp.Path, coverE), true, Start.AddMinutes(4)));
                WriteIndex(temp.Path, entries.ToArray());

                var cache = new MediaCache(temp.Path,
                    new MediaCacheOptions { MaxEntries = 3, Clock = Clock() });

                Assert.Equal(3, cache.EntryCount);
                Assert.Equal(new[] { "C", "D", "E" }, ReadIndex(temp.Path).Select(e => e.Title).OrderBy(t => t));
                Assert.False(File.Exists(Path.Combine(temp.Path, GeneratedName(coverA))));
                Assert.False(File.Exists(Path.Combine(temp.Path, GeneratedName(coverB))));
                Assert.True(File.Exists(Path.Combine(temp.Path, GeneratedName(coverC))));
                Assert.True(File.Exists(Path.Combine(temp.Path, GeneratedName(coverD))));
                Assert.True(File.Exists(Path.Combine(temp.Path, GeneratedName(coverE))));
                Assert.False(cache.TryEnrich(Track("A")));
                Assert.False(cache.TryEnrich(Track("B")));
                Assert.True(cache.TryEnrich(Track("C")));
            }
        }

        [Fact]
        public void Load_EnforcesTheInjectedByteCap()
        {
            using (var temp = new TempDirectory())
            {
                byte[] coverA = CoverBytes(1, 8);
                byte[] coverB = CoverBytes(2, 8);
                byte[] coverC = CoverBytes(3, 8);
                WriteIndex(temp.Path,
                    EntryFor(Track("A"), CoverFile(temp.Path, coverA), true, Start),
                    EntryFor(Track("B"), CoverFile(temp.Path, coverB), true, Start.AddMinutes(1)),
                    EntryFor(Track("C"), CoverFile(temp.Path, coverC), true, Start.AddMinutes(2)));

                var cache = new MediaCache(temp.Path,
                    new MediaCacheOptions { MaxEntries = 10, MaxBytes = 16, Clock = Clock() });

                Assert.Equal(2, cache.EntryCount);
                Assert.Equal(new[] { "B", "C" }, ReadIndex(temp.Path).Select(e => e.Title).OrderBy(t => t));
                Assert.False(File.Exists(Path.Combine(temp.Path, GeneratedName(coverA))));
                Assert.True(File.Exists(Path.Combine(temp.Path, GeneratedName(coverB))));
                Assert.True(File.Exists(Path.Combine(temp.Path, GeneratedName(coverC))));
            }
        }

        [Fact]
        public void Load_SweepsOrphanCoversAndTempFilesButLeavesUnrelatedFiles()
        {
            using (var temp = new TempDirectory())
            {
                var writer = new MediaCache(temp.Path, new MediaCacheOptions { Clock = Clock() });
                TrackInfo track = Track("A", cover: Png);
                writer.Put(track);

                string orphanGenerated = GeneratedName(CoverBytes(9));
                File.WriteAllBytes(Path.Combine(temp.Path, orphanGenerated), CoverBytes(9));
                File.WriteAllBytes(Path.Combine(temp.Path, "old.jpg"), Jpeg);
                File.WriteAllText(Path.Combine(temp.Path, "index.json.tmp"), "stale");
                File.WriteAllText(Path.Combine(temp.Path, orphanGenerated + ".tmp"), "partial");
                File.WriteAllText(Path.Combine(temp.Path, "notes.txt"), "keep me");

                var cache = new MediaCache(temp.Path, new MediaCacheOptions { Clock = Clock() });

                Assert.False(File.Exists(Path.Combine(temp.Path, orphanGenerated)));
                Assert.False(File.Exists(Path.Combine(temp.Path, "old.jpg")));
                Assert.False(File.Exists(Path.Combine(temp.Path, "index.json.tmp")));
                Assert.False(File.Exists(Path.Combine(temp.Path, orphanGenerated + ".tmp")));
                Assert.True(File.Exists(Path.Combine(temp.Path, "notes.txt")));
                Assert.True(File.Exists(Path.Combine(temp.Path, GeneratedName(Png))));
                Assert.True(cache.TryEnrich(Track("A")));
            }
        }

        [Fact]
        public void Load_ValidEmptyIndexSweepsUnreferencedCoversAndTemps()
        {
            using (var temp = new TempDirectory())
            {
                WriteIndex(temp.Path);
                string generated = GeneratedName(CoverBytes(7));
                File.WriteAllBytes(Path.Combine(temp.Path, generated), CoverBytes(7));
                File.WriteAllBytes(Path.Combine(temp.Path, "old.png"), Png);
                File.WriteAllText(Path.Combine(temp.Path, "index.json.tmp"), "stale");
                File.WriteAllText(Path.Combine(temp.Path, "notes.txt"), "keep me");

                var cache = new MediaCache(temp.Path, new MediaCacheOptions { Clock = Clock() });

                Assert.Equal(0, cache.EntryCount);
                Assert.False(File.Exists(Path.Combine(temp.Path, generated)));
                Assert.False(File.Exists(Path.Combine(temp.Path, "old.png")));
                Assert.False(File.Exists(Path.Combine(temp.Path, "index.json.tmp")));
                Assert.True(File.Exists(Path.Combine(temp.Path, "notes.txt")));
            }
        }

        [Fact]
        public void Load_CorruptIndexPreservesCoversAndTemps()
        {
            using (var temp = new TempDirectory())
            {
                string generated = GeneratedName(CoverBytes(6));
                File.WriteAllBytes(Path.Combine(temp.Path, generated), CoverBytes(6));
                File.WriteAllBytes(Path.Combine(temp.Path, "old.png"), Png);
                File.WriteAllText(Path.Combine(temp.Path, "index.json.tmp"), "stale");
                File.WriteAllText(Path.Combine(temp.Path, "index.json"), "{ this is not valid json");

                var cache = new MediaCache(temp.Path, new MediaCacheOptions { Clock = Clock() });

                Assert.Equal(0, cache.EntryCount);
                Assert.True(File.Exists(Path.Combine(temp.Path, generated)));
                Assert.True(File.Exists(Path.Combine(temp.Path, "old.png")));
                Assert.True(File.Exists(Path.Combine(temp.Path, "index.json.tmp")));
                Assert.True(File.Exists(Path.Combine(temp.Path, "index.json")));
            }
        }

        [Fact]
        public void Load_MissingIndexPreservesCoversAndTemps()
        {
            using (var temp = new TempDirectory())
            {
                string generated = GeneratedName(CoverBytes(5));
                File.WriteAllBytes(Path.Combine(temp.Path, generated), CoverBytes(5));
                File.WriteAllBytes(Path.Combine(temp.Path, "old.png"), Png);
                File.WriteAllText(Path.Combine(temp.Path, "index.json.tmp"), "stale");

                var cache = new MediaCache(temp.Path, new MediaCacheOptions { Clock = Clock() });

                Assert.Equal(0, cache.EntryCount);
                Assert.True(File.Exists(Path.Combine(temp.Path, generated)));
                Assert.True(File.Exists(Path.Combine(temp.Path, "old.png")));
                Assert.True(File.Exists(Path.Combine(temp.Path, "index.json.tmp")));
            }
        }

        [Fact]
        public void Load_IndexWithOnlyUnusableEntriesPreservesCovers()
        {
            using (var temp = new TempDirectory())
            {
                File.WriteAllBytes(Path.Combine(temp.Path, "orphan.png"), Png);
                WriteIndex(temp.Path,
                    new CacheIndexEntry { Key = string.Empty, Title = "NoKey", CoverFile = "orphan.png" },
                    new CacheIndexEntry
                    {
                        Key = Track("Bad", coverUrl: "https://example/bad").Key,
                        Title = "Bad",
                        CoverFile = ".." + Path.DirectorySeparatorChar + "outside.png"
                    });

                var cache = new MediaCache(temp.Path, new MediaCacheOptions { Clock = Clock() });

                Assert.Equal(0, cache.EntryCount);
                Assert.True(File.Exists(Path.Combine(temp.Path, "orphan.png")));
            }
        }

        // ---- Path validation ----------------------------------------------------------------

        [Fact]
        public void Load_RejectsUnsafeCoverFilesWithoutTouchingOutsideFiles()
        {
            using (var temp = new TempDirectory())
            {
                string cacheDirectory = Path.Combine(temp.Path, "cache");
                Directory.CreateDirectory(cacheDirectory);
                byte[] outsideBytes = { 0xAA, 0xBB, 0xCC, 0xDD };
                string outside = Path.Combine(temp.Path, "outside.jpg");
                File.WriteAllBytes(outside, outsideBytes);

                File.WriteAllBytes(Path.Combine(cacheDirectory, "legacy.img"), Png);
                string generatedName = GeneratedName(Jpeg);
                File.WriteAllBytes(Path.Combine(cacheDirectory, generatedName), Jpeg);

                TrackInfo badParent = Track("BadParent");
                TrackInfo badAbsolute = Track("BadAbsolute");
                TrackInfo badSlash = Track("BadSlash");
                TrackInfo badSubdirectory = Track("BadSubdirectory");
                TrackInfo badIndex = Track("BadIndex");
                TrackInfo badTemp = Track("BadTemp");
                TrackInfo badText = Track("BadText");
                TrackInfo badNoExtension = Track("BadNoExtension");
                TrackInfo badDotDot = Track("BadDotDot");
                TrackInfo goodLegacy = Track("GoodLegacy");
                TrackInfo goodGenerated = Track("GoodGenerated");

                WriteIndex(cacheDirectory,
                    EntryFor(badParent, ".." + Path.DirectorySeparatorChar + "outside.jpg"),
                    EntryFor(badAbsolute, outside),
                    EntryFor(badSlash, "../outside.jpg"),
                    EntryFor(badSubdirectory, "sub" + Path.DirectorySeparatorChar + "cover.jpg"),
                    EntryFor(badIndex, "index.json"),
                    EntryFor(badTemp, "cover.jpg.tmp"),
                    EntryFor(badText, "cover.txt"),
                    EntryFor(badNoExtension, "legacy"),
                    EntryFor(badDotDot, ".."),
                    EntryFor(goodLegacy, "legacy.img", contentAddressed: false),
                    EntryFor(goodGenerated, generatedName, contentAddressed: true));

                var cache = new MediaCache(cacheDirectory, new MediaCacheOptions { Clock = Clock() });

                // Nothing outside the cache directory was read, moved or deleted.
                Assert.True(File.Exists(outside));
                Assert.Equal(outsideBytes, File.ReadAllBytes(outside));
                Assert.False(File.Exists(Path.Combine(cacheDirectory, GeneratedName(outsideBytes))));

                foreach (TrackInfo bad in new[]
                         {
                             badParent, badAbsolute, badSlash, badSubdirectory, badIndex, badTemp, badText,
                             badNoExtension, badDotDot
                         })
                {
                    Assert.False(cache.TryEnrich(bad));
                    Assert.Null(cache.GetCover(bad.Key, string.Empty));
                }

                TrackInfo legacyProbe = Track("GoodLegacy");
                Assert.True(cache.TryEnrich(legacyProbe));
                Assert.Equal(Png, legacyProbe.CoverBytes);
                TrackInfo generatedProbe = Track("GoodGenerated");
                Assert.True(cache.TryEnrich(generatedProbe));
                Assert.Equal(Jpeg, generatedProbe.CoverBytes);

                // The rejected entries are dropped; the two valid entries (and their covers) remain.
                Assert.Equal(2, cache.EntryCount);
                Assert.Equal(2, ReadIndex(cacheDirectory).Count);
                Assert.True(File.Exists(Path.Combine(cacheDirectory, GeneratedName(Png))));
                Assert.True(File.Exists(Path.Combine(cacheDirectory, generatedName)));
                Assert.False(File.Exists(Path.Combine(cacheDirectory, "legacy.img")));
            }
        }

        // ---- Safe legacy migration ----------------------------------------------------------

        [Fact]
        public void Load_LegacyMigrationOnlyDeletesTheOldFileAfterTheIndexIsSaved()
        {
            using (var temp = new TempDirectory())
            {
                File.WriteAllBytes(Path.Combine(temp.Path, "legacy.img"), Png);
                WriteIndex(temp.Path, EntryFor(Track("Song"), "legacy.img", contentAddressed: false, lastSeen: Start));
                string indexPath = Path.Combine(temp.Path, "index.json");
                string legacyPath = Path.Combine(temp.Path, "legacy.img");
                string generatedPath = Path.Combine(temp.Path, GeneratedName(Png));

                MediaCache cache;
                using (var hold = new FileStream(indexPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    // The index cannot be replaced while it is held open without delete sharing.
                    cache = new MediaCache(temp.Path, new MediaCacheOptions { Clock = Clock() });

                    // The migrated copy exists and is usable in memory, but the old file and the
                    // old on-disk index survive the failed save.
                    Assert.True(File.Exists(generatedPath));
                    Assert.True(File.Exists(legacyPath));
                    Assert.Contains("legacy.img", File.ReadAllText(indexPath));
                    TrackInfo probe = Track("Song");
                    Assert.True(cache.TryEnrich(probe));
                    Assert.Equal(Png, probe.CoverBytes);
                }

                cache.Flush();

                // Once the index has been persisted, the legacy file is removed and the saved
                // index references the content-addressed copy.
                Assert.False(File.Exists(legacyPath));
                Assert.True(File.Exists(generatedPath));
                CacheIndexEntry saved = Assert.Single(ReadIndex(temp.Path));
                Assert.Equal(GeneratedName(Png), saved.CoverFile);
                Assert.True(saved.ContentAddressed);

                var reloaded = new MediaCache(temp.Path, new MediaCacheOptions { Clock = Clock() });
                TrackInfo restored = Track("Song");
                Assert.True(reloaded.TryEnrich(restored));
                Assert.Equal(Png, restored.CoverBytes);
            }
        }

        [Fact]
        public void Load_MigratesAGeneratedShapedLegacyCoverNameToTheBytesHash()
        {
            using (var temp = new TempDirectory())
            {
                // Old builds named covers after hash(key + "\u001f" + coverUrl); that name has the
                // generated shape but does not hash the image bytes.
                string legacyName = new string('a', 64) + ".img";
                File.WriteAllBytes(Path.Combine(temp.Path, legacyName), Png);
                WriteIndex(temp.Path, EntryFor(Track("Song"), legacyName, contentAddressed: false, lastSeen: Start));

                var cache = new MediaCache(temp.Path, new MediaCacheOptions { Clock = Clock() });

                TrackInfo probe = Track("Song");
                Assert.True(cache.TryEnrich(probe));
                Assert.Equal(Png, probe.CoverBytes);
                Assert.False(File.Exists(Path.Combine(temp.Path, legacyName)));
                Assert.True(File.Exists(Path.Combine(temp.Path, GeneratedName(Png))));
                CacheIndexEntry entry = Assert.Single(ReadIndex(temp.Path));
                Assert.Equal(GeneratedName(Png), entry.CoverFile);
                Assert.True(entry.ContentAddressed);
            }
        }

        [Fact]
        public void Put_SaveFailureKeepsTheOldCoverUntilASuccessfulFlush()
        {
            using (var temp = new TempDirectory())
            {
                StubTimeProvider clock = Clock();
                var cache = new MediaCache(temp.Path, new MediaCacheOptions { Clock = clock });
                TrackInfo original = Track("Song", cover: Png);
                cache.Put(original);
                clock.Advance(TimeSpan.FromMinutes(1));

                string indexPath = Path.Combine(temp.Path, "index.json");
                string oldCover = Path.Combine(temp.Path, GeneratedName(Png));
                string newCover = Path.Combine(temp.Path, GeneratedName(Jpeg));
                using (var hold = new FileStream(indexPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    cache.Put(Track("Song", cover: Jpeg));

                    // The new cover is written and used in memory, but the old cover is kept until
                    // the index that stops naming it can be saved.
                    Assert.True(File.Exists(oldCover));
                    Assert.True(File.Exists(newCover));
                    CacheIndexEntry stillOld = Assert.Single(ReadIndex(temp.Path));
                    Assert.Equal(GeneratedName(Png), stillOld.CoverFile);
                    TrackInfo probe = Track("Song");
                    Assert.True(cache.TryEnrich(probe));
                    Assert.Equal(Jpeg, probe.CoverBytes);
                }

                cache.Flush();

                Assert.False(File.Exists(oldCover));
                Assert.True(File.Exists(newCover));
                CacheIndexEntry saved = Assert.Single(ReadIndex(temp.Path));
                Assert.Equal(GeneratedName(Jpeg), saved.CoverFile);
            }
        }

        // ---- API / local cover preservation --------------------------------------------------

        [Fact]
        public void Put_ApiToLocalToApi_RetainsApiCoverUrlAndHighResolutionBytes()
        {
            using (var temp = new TempDirectory())
            {
                var cache = new MediaCache(temp.Path, new MediaCacheOptions { Clock = Clock() });
                TrackInfo api = Track("Song", coverUrl: ApiCoverUrl, cover: Png, source: "api");
                cache.Put(api);

                TrackInfo local = Track("Song", cover: LocalThumb);
                cache.Put(local);

                // The local thumbnail did not rewrite or delete the high-resolution API cover.
                Assert.Equal(new[] { GeneratedName(Png) }, CoverFiles(temp.Path));
                Assert.Equal(Png, cache.GetCover(api.Key, ApiCoverUrl));
                CacheIndexEntry stored = Assert.Single(ReadIndex(temp.Path));
                Assert.Equal(ApiCoverUrl, stored.CoverUrl);
                Assert.Equal(GeneratedName(Png), stored.CoverFile);

                TrackInfo localProbe = Track("Song");
                Assert.True(cache.TryEnrich(localProbe));
                Assert.Equal(Png, localProbe.CoverBytes);

                TrackInfo apiBack = Track("Song", coverUrl: ApiCoverUrl, source: "api");
                Assert.True(cache.TryEnrich(apiBack));
                Assert.Equal(Png, apiBack.CoverBytes);
            }
        }

        [Fact]
        public void Put_ApiFrameWithSameUrlAndChangedBytes_ReplacesTheRetainedCover()
        {
            using (var temp = new TempDirectory())
            {
                var cache = new MediaCache(temp.Path, new MediaCacheOptions { Clock = Clock() });
                TrackInfo api = Track("Song", coverUrl: ApiCoverUrl, cover: Png, source: "api");
                cache.Put(api);
                cache.Put(Track("Song", cover: LocalThumb));
                cache.Put(Track("Song", coverUrl: ApiCoverUrl, cover: Png2, source: "api"));

                Assert.Equal(Png2, cache.GetCover(api.Key, ApiCoverUrl));
                Assert.Equal(new[] { GeneratedName(Png2) }, CoverFiles(temp.Path));
                Assert.Equal(GeneratedName(Png2), Assert.Single(ReadIndex(temp.Path)).CoverFile);
            }
        }

        [Fact]
        public void Put_LocalFrameAfterApiFrameWithoutCover_CachesLocalBytesUnderThePreservedUrl()
        {
            using (var temp = new TempDirectory())
            {
                var cache = new MediaCache(temp.Path, new MediaCacheOptions { Clock = Clock() });
                TrackInfo api = Track("Song", coverUrl: ApiCoverUrl, source: "api");
                cache.Put(api);

                cache.Put(Track("Song", cover: Png));

                CacheIndexEntry stored = Assert.Single(ReadIndex(temp.Path));
                Assert.Equal(ApiCoverUrl, stored.CoverUrl);
                Assert.Equal(GeneratedName(Png), stored.CoverFile);
                Assert.Equal(Png, cache.GetCover(api.Key, ApiCoverUrl));
            }
        }

        [Fact]
        public void Put_LocalFrameAfterMissingApiCover_CachesLocalBytes()
        {
            using (var temp = new TempDirectory())
            {
                var cache = new MediaCache(temp.Path, new MediaCacheOptions { Clock = Clock() });
                TrackInfo api = Track("Song", coverUrl: ApiCoverUrl, cover: Png, source: "api");
                cache.Put(api);
                File.Delete(Path.Combine(temp.Path, GeneratedName(Png)));

                cache.Put(Track("Song", cover: LocalThumb));

                CacheIndexEntry stored = Assert.Single(ReadIndex(temp.Path));
                Assert.Equal(ApiCoverUrl, stored.CoverUrl);
                Assert.Equal(GeneratedName(LocalThumb), stored.CoverFile);
                Assert.Equal(LocalThumb, cache.GetCover(api.Key, ApiCoverUrl));
            }
        }

        [Fact]
        public void Put_LocalFrameWithResolvedYear_UpdatesTheYearAndKeepsTheApiCover()
        {
            using (var temp = new TempDirectory())
            {
                var cache = new MediaCache(temp.Path, new MediaCacheOptions { Clock = Clock() });
                TrackInfo api = Track("Song", coverUrl: ApiCoverUrl, cover: Png, source: "api");
                cache.Put(api);

                cache.Put(Track("Song", cover: LocalThumb, year: 2001));

                CacheIndexEntry stored = Assert.Single(ReadIndex(temp.Path));
                Assert.Equal(2001, stored.Year);
                Assert.Equal(ApiCoverUrl, stored.CoverUrl);
                Assert.Equal(GeneratedName(Png), stored.CoverFile);
                Assert.Equal(new[] { GeneratedName(Png) }, CoverFiles(temp.Path));
            }
        }

        [Fact]
        public void Put_LocalFrameWithNoPreviousEntry_CachesLocalBytes()
        {
            using (var temp = new TempDirectory())
            {
                var cache = new MediaCache(temp.Path, new MediaCacheOptions { Clock = Clock() });
                TrackInfo local = Track("Song", cover: Png);
                cache.Put(local);

                TrackInfo probe = Track("Song");
                Assert.True(cache.TryEnrich(probe));
                Assert.Equal(Png, probe.CoverBytes);
                Assert.Equal(Png, cache.GetCover(local.Key, string.Empty));
                CacheIndexEntry stored = Assert.Single(ReadIndex(temp.Path));
                Assert.Equal(string.Empty, stored.CoverUrl);
                Assert.Equal(GeneratedName(Png), stored.CoverFile);
            }
        }

        // ---- Old-format keys remain inert ----------------------------------------------------

        [Fact]
        public void Load_OldKeyEntryRemainsInertButItsCoverIsPreserved()
        {
            using (var temp = new TempDirectory())
            {
                string oldKey = "Song\u001fArtist\u001fAlbum";
                File.WriteAllBytes(Path.Combine(temp.Path, "legacy.img"), Png);
                WriteIndex(temp.Path, new CacheIndexEntry
                {
                    Key = oldKey,
                    Title = "Song",
                    Artist = "Artist",
                    Album = "Album",
                    CoverUrl = string.Empty,
                    SpotifyId = string.Empty,
                    CoverFile = "legacy.img",
                    ContentAddressed = false,
                    LastSeenUtc = Start
                });

                var cache = new MediaCache(temp.Path, new MediaCacheOptions { Clock = Clock() });

                // The new length-prefixed key misses the old entry once; the old entry and its
                // migrated cover are kept, not corrupted or swept.
                Assert.Equal(1, cache.EntryCount);
                Assert.False(cache.TryEnrich(Track("Song")));
                Assert.True(File.Exists(Path.Combine(temp.Path, GeneratedName(Png))));
                CacheIndexEntry oldEntry = Assert.Single(ReadIndex(temp.Path));
                Assert.Equal(oldKey, oldEntry.Key);
                Assert.Equal(GeneratedName(Png), oldEntry.CoverFile);

                // The new key caches normally and shares the same content-addressed cover file.
                cache.Put(Track("Song", cover: Png));
                Assert.Equal(2, cache.EntryCount);
                Assert.True(cache.TryEnrich(Track("Song")));
                Assert.Equal(new[] { GeneratedName(Png) }, CoverFiles(temp.Path));

                cache.Remove(oldKey);
                Assert.Equal(1, cache.EntryCount);
                Assert.True(File.Exists(Path.Combine(temp.Path, GeneratedName(Png))));
            }
        }

        // ---- Disk read reduction -------------------------------------------------------------

        [Fact]
        public void TryEnrich_RereadsTheCoverOnlyWhenTheFileChanges()
        {
            using (var temp = new TempDirectory())
            {
                var writer = new MediaCache(temp.Path, new MediaCacheOptions { Clock = Clock() });
                writer.Put(Track("Song", cover: Png));

                var cache = new MediaCache(temp.Path, new MediaCacheOptions { Clock = Clock() });
                TrackInfo first = Track("Song");
                Assert.True(cache.TryEnrich(first));
                Assert.Equal(Png, first.CoverBytes);
                Assert.Equal(1, cache.CoverFileReadCount);

                TrackInfo second = Track("Song");
                Assert.True(cache.TryEnrich(second));
                Assert.Equal(Png, second.CoverBytes);
                Assert.Equal(1, cache.CoverFileReadCount);

                string coverPath = Path.Combine(temp.Path, GeneratedName(Png));
                File.Delete(coverPath);
                TrackInfo missing = Track("Song");
                Assert.True(cache.TryEnrich(missing));
                Assert.Null(missing.CoverBytes);
                Assert.Equal(1, cache.CoverFileReadCount);

                File.WriteAllBytes(coverPath, Png);
                TrackInfo restored = Track("Song");
                Assert.True(cache.TryEnrich(restored));
                Assert.Equal(Png, restored.CoverBytes);
                Assert.Equal(2, cache.CoverFileReadCount);
            }
        }

        // ---- Helpers -------------------------------------------------------------------------

        private static StubTimeProvider Clock(DateTime? start = null)
        {
            return new StubTimeProvider(new DateTimeOffset(start ?? Start));
        }

        private static TrackInfo Track(string title = "Song", string artist = "Artist", string album = "Album",
            int? year = null, string coverUrl = null, byte[] cover = null, string source = "local",
            string spotifyId = null)
        {
            return new TrackInfo
            {
                HasSession = true,
                Source = source,
                Title = title,
                Artist = artist,
                Album = album,
                Year = year,
                CoverUrl = coverUrl,
                CoverBytes = cover,
                SpotifyId = spotifyId
            };
        }

        private static CacheIndexEntry EntryFor(TrackInfo track, string coverFile = null,
            bool contentAddressed = false, DateTime? lastSeen = null)
        {
            return new CacheIndexEntry
            {
                Key = track.Key,
                Title = track.Title,
                Artist = track.Artist,
                Album = track.Album,
                Year = track.Year,
                CoverUrl = track.CoverUrl ?? string.Empty,
                SpotifyId = track.SpotifyId ?? string.Empty,
                CoverFile = coverFile,
                ContentAddressed = contentAddressed,
                LastSeenUtc = lastSeen ?? Start
            };
        }

        private static void WriteIndex(string directory, params CacheIndexEntry[] entries)
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "index.json"), JsonSerializer.Serialize(entries));
        }

        private static List<CacheIndexEntry> ReadIndex(string directory)
        {
            return JsonSerializer.Deserialize<List<CacheIndexEntry>>(
                File.ReadAllText(Path.Combine(directory, "index.json")));
        }

        private static byte[] CoverBytes(byte seed, int length = 4)
        {
            var bytes = new byte[length];
            bytes[0] = seed;
            for (int i = 1; i < bytes.Length; i++) bytes[i] = (byte)(seed + i);
            return bytes;
        }

        private static string CoverFile(string directory, byte[] bytes)
        {
            Directory.CreateDirectory(directory);
            string name = GeneratedName(bytes);
            File.WriteAllBytes(Path.Combine(directory, name), bytes);
            return name;
        }

        private static string[] CoverFiles(string directory)
        {
            if (!Directory.Exists(directory)) return Array.Empty<string>();
            return Directory.GetFiles(directory)
                .Select(path => Path.GetFileName(path))
                .Where(name => !string.Equals(name, "index.json", StringComparison.Ordinal) &&
                               !name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray();
        }

        // Mirrors MediaCache's content-addressed naming for test setup and assertions.
        private static string GeneratedName(byte[] bytes)
        {
            string extension = ".img";
            if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
            {
                extension = ".jpg";
            }
            else if (bytes.Length >= 8 &&
                     bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47 &&
                     bytes[4] == 0x0D && bytes[5] == 0x0A && bytes[6] == 0x1A && bytes[7] == 0x0A)
            {
                extension = ".png";
            }

            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(bytes);
                var builder = new StringBuilder(hash.Length * 2);
                foreach (byte b in hash) builder.Append(b.ToString("x2"));
                return builder.ToString() + extension;
            }
        }
    }

    internal sealed class CacheIndexEntry
    {
        public CacheIndexEntry()
        {
        }

        public string Key { get; set; }
        public string Title { get; set; }
        public string Artist { get; set; }
        public string Album { get; set; }
        public int? Year { get; set; }
        public string CoverUrl { get; set; }
        public string SpotifyId { get; set; }
        public string CoverFile { get; set; }
        public bool ContentAddressed { get; set; }
        public DateTime LastSeenUtc { get; set; }
    }
}
