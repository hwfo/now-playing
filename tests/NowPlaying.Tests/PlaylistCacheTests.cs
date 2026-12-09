using System;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace NowPlaying.Tests
{
    public sealed class PlaylistCacheTests
    {
        private static PlaylistInfo Playlist(string id, string name)
        {
            return new PlaylistInfo
            {
                Id = id,
                Name = name,
                SnapshotId = "snapshot-" + id,
                Editable = true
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
                    new PlaylistInfo { Id = "one", Name = "One", SnapshotId = "snapshot-1", Editable = true }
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
        public void IsFresh_ExpiresAfterTheMaxAge()
        {
            using (var temp = new TempDirectory())
            {
                var cache = new PlaylistCache(Path.Combine(temp.Path, "playlists.json"));
                cache.Update(new List<PlaylistInfo> { Playlist("one", "One") });

                Assert.True(cache.IsFresh(DateTime.UtcNow));
                Assert.False(cache.IsFresh(DateTime.UtcNow.AddMinutes(PlaylistCache.MaxAgeMinutes + 1)));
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
                    new PlaylistInfo { Id = "old", Name = "Old", Editable = true }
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
        public void Load_IgnoresACorruptFileAndCanBeReplaced()
        {
            using (var temp = new TempDirectory())
            {
                string path = Path.Combine(temp.Path, "playlists.json");
                File.WriteAllText(path, "{not json");

                var cache = new PlaylistCache(path);
                Assert.Empty(cache.Snapshot());

                cache.Update(new List<PlaylistInfo> { Playlist("one", "One") });

                Assert.Single(new PlaylistCache(path).Snapshot());
            }
        }
    }
}
