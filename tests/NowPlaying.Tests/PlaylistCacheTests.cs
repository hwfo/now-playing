using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using Xunit;
using NowPlaying.Core;
using NowPlaying.Infrastructure.Storage;

namespace NowPlaying.Tests
{
    /// <summary>
    /// Exercises playlist-list freshness and persistence using temporary files.
    /// Playlist item membership and Spotify requests are covered separately.
    /// </summary>
    public sealed class PlaylistCacheTests
    {
        private static PlaylistInfo Playlist(string id, string name)
        {
            return new PlaylistInfo
            {
                Id = id,
                Name = name,
                SnapshotId = "snapshot-" + id
            };
        }

        [Fact]
        public void Update_PersistsAcrossInstances()
        {
            using (var temp = new TempDirectory())
            {
                string path = Path.Combine(temp.Path, "playlists.json");
                var first = new PlaylistCache(path);
                first.Update(new List<PlaylistInfo> { Playlist("one", "One"), Playlist("two", "Two") });

                var second = new PlaylistCache(path);
                List<PlaylistInfo> restored = second.Snapshot();

                Assert.Equal(2, restored.Count);
                Assert.Equal("one", restored[0].Id);
                Assert.Equal("One", restored[0].Name);
            }
        }

        [Fact]
        public void Update_PersistsTheSnapshotId()
        {
            using (var temp = new TempDirectory())
            {
                string path = Path.Combine(temp.Path, "playlists.json");
                var cache = new PlaylistCache(path);
                cache.Update(new List<PlaylistInfo>
                {
                    new PlaylistInfo { Id = "one", Name = "One", SnapshotId = "snapshot-1" }
                });

                List<PlaylistInfo> restored = new PlaylistCache(path).Snapshot();

                Assert.Single(restored);
                Assert.Equal("snapshot-1", restored[0].SnapshotId);
            }
        }

        [Fact]
        public void Update_ReplacesThePreviousList()
        {
            using (var temp = new TempDirectory())
            {
                string path = Path.Combine(temp.Path, "playlists.json");
                var cache = new PlaylistCache(path);
                cache.Update(new List<PlaylistInfo> { Playlist("old", "Old") });
                cache.Update(new List<PlaylistInfo> { Playlist("new", "New") });

                List<PlaylistInfo> restored = new PlaylistCache(path).Snapshot();

                Assert.Single(restored);
                Assert.Equal("new", restored[0].Id);
            }
        }

        [Fact]
        public void IsFresh_RequiresAPlaylistListRefreshAfterOneMinute()
        {
            using (var temp = new TempDirectory())
            {
                var cache = new PlaylistCache(Path.Combine(temp.Path, "playlists.json"));
                cache.Update(new List<PlaylistInfo> { Playlist("one", "One") });

                DateTime now = DateTime.UtcNow;
                Assert.True(cache.IsFresh(now));
                Assert.False(cache.IsFresh(now.AddSeconds(61)));
            }
        }

        [Fact]
        public void IsFresh_IsFalseWithoutSnapshotIds()
        {
            using (var temp = new TempDirectory())
            {
                var cache = new PlaylistCache(Path.Combine(temp.Path, "playlists.json"));
                cache.Update(new List<PlaylistInfo>
                {
                    new PlaylistInfo { Id = "old", Name = "Old" }
                });

                Assert.False(cache.IsFresh(DateTime.UtcNow));
            }
        }

        [Fact]
        public void IsFresh_IsFalseWithoutPlaylists()
        {
            using (var temp = new TempDirectory())
            {
                var cache = new PlaylistCache(Path.Combine(temp.Path, "playlists.json"));

                Assert.False(cache.IsFresh(DateTime.UtcNow));
            }
        }

        [Fact]
        public void UpdateSnapshot_PersistsOnlyThatPlaylistsNewSnapshot()
        {
            using (var temp = new TempDirectory())
            {
                string path = Path.Combine(temp.Path, "playlists.json");
                var cache = new PlaylistCache(path);
                cache.Update(new List<PlaylistInfo> { Playlist("one", "One"), Playlist("two", "Two") });

                Assert.True(cache.UpdateSnapshot("one", "snapshot-new"));

                List<PlaylistInfo> restored = new PlaylistCache(path).Snapshot();
                Assert.Equal("snapshot-new", restored.Find(playlist => playlist.Id == "one").SnapshotId);
                Assert.Equal("snapshot-two", restored.Find(playlist => playlist.Id == "two").SnapshotId);
                Assert.True(cache.IsFresh(DateTime.UtcNow));
            }
        }

        [Fact]
        public void UpdateSnapshot_WithEmptySnapshotMakesTheCachedListStale()
        {
            using (var temp = new TempDirectory())
            {
                string path = Path.Combine(temp.Path, "playlists.json");
                var cache = new PlaylistCache(path);
                cache.Update(new List<PlaylistInfo> { Playlist("one", "One"), Playlist("two", "Two") });
                Assert.True(cache.IsFresh(DateTime.UtcNow));

                Assert.True(cache.UpdateSnapshot("one", string.Empty));

                Assert.False(cache.IsFresh(DateTime.UtcNow));
                List<PlaylistInfo> restored = new PlaylistCache(path).Snapshot();
                Assert.Equal(string.Empty, restored.Find(playlist => playlist.Id == "one").SnapshotId);
            }
        }

        [Fact]
        public void UpdateSnapshot_ReturnsFalseForAnUnknownPlaylist()
        {
            using (var temp = new TempDirectory())
            {
                var cache = new PlaylistCache(Path.Combine(temp.Path, "playlists.json"));
                cache.Update(new List<PlaylistInfo> { Playlist("one", "One") });

                Assert.False(cache.UpdateSnapshot("missing", "snapshot-new"));
                Assert.Equal("snapshot-one", cache.Snapshot()[0].SnapshotId);
            }
        }

        [Fact]
        public void Load_IgnoresACorruptFileAndCanBeReplaced()
        {
            using (var temp = new TempDirectory())
            {
                string path = Path.Combine(temp.Path, "playlists.json");
                File.WriteAllText(path, "{not json");

                var cache = new PlaylistCache(path);
                Assert.Empty(cache.Snapshot());
                Assert.True(cache.LoadFailed);

                cache.Update(new List<PlaylistInfo> { Playlist("one", "One") });

                var replaced = new PlaylistCache(path);
                Assert.False(replaced.LoadFailed);
                Assert.Single(replaced.Snapshot());
            }
        }

        [Fact]
        public void Load_MissingFileIsNotALoadFailure()
        {
            using (var temp = new TempDirectory())
            {
                var cache = new PlaylistCache(Path.Combine(temp.Path, "playlists.json"));

                Assert.False(cache.LoadFailed);
                Assert.Empty(cache.Snapshot());
                Assert.Equal(DateTime.MinValue, cache.FetchedUtc);
            }
        }

        [Fact]
        public void Load_ValidEmptyListIsASuccess()
        {
            using (var temp = new TempDirectory())
            {
                string path = Path.Combine(temp.Path, "playlists.json");
                var cache = new PlaylistCache(path);
                cache.Update(new List<PlaylistInfo>());

                var restored = new PlaylistCache(path);

                Assert.False(restored.LoadFailed);
                Assert.Empty(restored.Snapshot());
                Assert.False(restored.IsFresh(DateTime.UtcNow));
            }
        }

        [Fact]
        public void Load_MalformedModelSetsLoadFailed()
        {
            using (var temp = new TempDirectory())
            {
                string path = Path.Combine(temp.Path, "playlists.json");
                File.WriteAllText(path, "{}");

                var cache = new PlaylistCache(path);

                Assert.True(cache.LoadFailed);
                Assert.Empty(cache.Snapshot());
                Assert.Equal(DateTime.MinValue, cache.FetchedUtc);
            }
        }

        [Fact]
        public void Load_RejectsAFutureTimestampSoStaleDataIsNeverFresh()
        {
            using (var temp = new TempDirectory())
            {
                string path = Path.Combine(temp.Path, "playlists.json");
                DateTime future = DateTime.UtcNow.AddHours(2);
                File.WriteAllText(path,
                    "{\"FetchedUtc\":\"" + future.ToString("O", CultureInfo.InvariantCulture) +
                    "\",\"Playlists\":[{\"Id\":\"one\",\"Name\":\"One\",\"SnapshotId\":\"snapshot-one\"}]}");

                var cache = new PlaylistCache(path);

                Assert.False(cache.LoadFailed);
                Assert.Single(cache.Snapshot());
                Assert.Equal(DateTime.MinValue, cache.FetchedUtc);
                Assert.False(cache.IsFresh(DateTime.UtcNow));
                Assert.False(cache.IsFresh(DateTime.UtcNow.AddHours(3)));
            }
        }

        [Fact]
        public void IsFresh_RejectsAClockBeforeTheFetch()
        {
            using (var temp = new TempDirectory())
            {
                var cache = new PlaylistCache(Path.Combine(temp.Path, "playlists.json"));
                cache.Update(new List<PlaylistInfo> { Playlist("one", "One") });

                DateTime now = DateTime.UtcNow;

                Assert.True(cache.IsFresh(now));
                Assert.False(cache.IsFresh(now.AddMinutes(-1)));
            }
        }

        [Fact]
        public void Clear_RemovesMemoryAndDisk()
        {
            using (var temp = new TempDirectory())
            {
                string path = Path.Combine(temp.Path, "playlists.json");
                var cache = new PlaylistCache(path);
                cache.Update(new List<PlaylistInfo> { Playlist("one", "One") });
                Assert.True(File.Exists(path));

                cache.Clear();

                Assert.Empty(cache.Snapshot());
                Assert.Equal(DateTime.MinValue, cache.FetchedUtc);
                Assert.False(cache.IsFresh(DateTime.UtcNow));
                Assert.False(File.Exists(path));
                Assert.False(cache.UpdateSnapshot("one", "snapshot-one"));
                Assert.False(File.Exists(path));
                Assert.Empty(new PlaylistCache(path).Snapshot());
            }
        }

        [Fact]
        public void SnapshotAndUpdate_AreDefensiveCopiesOfTheList()
        {
            using (var temp = new TempDirectory())
            {
                var cache = new PlaylistCache(Path.Combine(temp.Path, "playlists.json"));
                var input = new List<PlaylistInfo> { Playlist("one", "One") };
                cache.Update(input);

                input.Clear();
                Assert.Single(cache.Snapshot());

                List<PlaylistInfo> snapshot = cache.Snapshot();
                snapshot.Clear();
                Assert.Single(cache.Snapshot());
            }
        }

        [Fact]
        public async Task ConcurrentUpdatesAndReads_LeaveACoherentPersistedFile()
        {
            using (var temp = new TempDirectory())
            {
                string path = Path.Combine(temp.Path, "playlists.json");
                var cache = new PlaylistCache(path);
                // Seed the list so the concurrent reader always observes a coherent non-empty
                // snapshot, including before the first writer's Update has run.
                cache.Update(new List<PlaylistInfo> { Playlist("seed", "Seed") });

                Task first = Task.Run(() =>
                {
                    for (int i = 0; i < 20; i++)
                    {
                        cache.Update(new List<PlaylistInfo> { Playlist("a" + i, "A" + i) });
                        cache.UpdateSnapshot("a" + i, "snapshot-a-" + i);
                    }
                }, TestContext.Current.CancellationToken);
                Task second = Task.Run(() =>
                {
                    for (int i = 0; i < 20; i++)
                    {
                        cache.Update(new List<PlaylistInfo> { Playlist("b" + i, "B" + i) });
                        cache.UpdateSnapshot("b" + i, "snapshot-b-" + i);
                    }
                }, TestContext.Current.CancellationToken);
                Task reader = Task.Run(() =>
                {
                    for (int i = 0; i < 100; i++)
                    {
                        List<PlaylistInfo> snapshot = cache.Snapshot();
                        Assert.Single(snapshot);
                        _ = cache.FetchedUtc;
                        _ = cache.IsFresh(DateTime.UtcNow);
                    }
                }, TestContext.Current.CancellationToken);

                await Task.WhenAll(first, second, reader);

                var reloaded = new PlaylistCache(path);
                Assert.False(reloaded.LoadFailed);
                List<PlaylistInfo> final = reloaded.Snapshot();
                Assert.Single(final);
                Assert.True(final[0].Id[0] == 'a' || final[0].Id[0] == 'b');
                Assert.NotEqual(DateTime.MinValue, reloaded.FetchedUtc);
            }
        }
    }
}
