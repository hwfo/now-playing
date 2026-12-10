using System;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace NowPlaying.Tests
{
    public sealed class PlaylistMembershipCacheTests
    {
        private static PlaylistInfo Playlist(string id)
        {
            return new PlaylistInfo { Id = id, Name = id, Editable = true };
        }

        [Fact]
        public void Update_PersistsTheTrackIdsAcrossInstances()
        {
            using (var temp = new TempDirectory())
            {
                string path = Path.Combine(temp.Path, "playlist-membership.json");
                var first = new PlaylistMembershipCache(path);
                first.Update("one", "snapshot-1", new[] { "track-a", "track-b" });

                var second = new PlaylistMembershipCache(path);

                Assert.True(second.HasCompleteData("one", "snapshot-1"));
                Assert.True(second.Contains("one", "track-a"));
                Assert.True(second.Contains("one", "track-b"));
                Assert.False(second.Contains("one", "track-c"));
            }
        }

        [Fact]
        public void HasCompleteData_RequiresTheSameSnapshot()
        {
            using (var temp = new TempDirectory())
            {
                var cache = new PlaylistMembershipCache(Path.Combine(temp.Path, "playlist-membership.json"));
                cache.Update("one", "snapshot-1", new[] { "track-a" });

                Assert.True(cache.HasCompleteData("one", "snapshot-1"));
                Assert.False(cache.HasCompleteData("one", "snapshot-2"));
                Assert.False(cache.HasCompleteData("one", string.Empty));
                Assert.False(cache.HasCompleteData("two", "snapshot-1"));
            }
        }

        [Fact]
        public void AddTrack_IsVisibleBeforeTheFullPlaylistIsRead()
        {
            using (var temp = new TempDirectory())
            {
                string path = Path.Combine(temp.Path, "playlist-membership.json");
                var cache = new PlaylistMembershipCache(path);
                cache.AddTrack("one", "track-a");

                Assert.True(cache.Contains("one", "track-a"));
                Assert.False(cache.HasCompleteData("one", "snapshot-1"));

                var restored = new PlaylistMembershipCache(path);
                Assert.True(restored.Contains("one", "track-a"));
            }
        }

        [Fact]
        public void Update_ReplacesAnIncompleteAdd()
        {
            using (var temp = new TempDirectory())
            {
                var cache = new PlaylistMembershipCache(Path.Combine(temp.Path, "playlist-membership.json"));
                cache.AddTrack("one", "track-a");
                cache.Update("one", "snapshot-1", new[] { "track-b" });

                Assert.False(cache.Contains("one", "track-a"));
                Assert.True(cache.Contains("one", "track-b"));
                Assert.True(cache.HasCompleteData("one", "snapshot-1"));
            }
        }

        [Fact]
        public void RemoveTrack_UpdatesTheChecksAndPersists()
        {
            using (var temp = new TempDirectory())
            {
                string path = Path.Combine(temp.Path, "playlist-membership.json");
                var cache = new PlaylistMembershipCache(path);
                cache.Update("one", "snapshot-1", new[] { "track-a", "track-b" });

                cache.RemoveTrack("one", "track-a");

                Assert.False(cache.Contains("one", "track-a"));
                Assert.True(cache.Contains("one", "track-b"));
                Assert.True(cache.HasCompleteData("one", "snapshot-1"));

                var restored = new PlaylistMembershipCache(path);
                Assert.False(restored.Contains("one", "track-a"));
                Assert.True(restored.Contains("one", "track-b"));
            }
        }

        [Fact]
        public void RemoveTrack_IgnoresAnUnknownPlaylistOrTrack()
        {
            using (var temp = new TempDirectory())
            {
                var cache = new PlaylistMembershipCache(Path.Combine(temp.Path, "playlist-membership.json"));
                cache.AddTrack("one", "track-a");

                cache.RemoveTrack("two", "track-a");
                cache.RemoveTrack("one", "track-b");

                Assert.True(cache.Contains("one", "track-a"));
                Assert.False(cache.Contains("one", "track-b"));
            }
        }

        [Fact]
        public void PlaylistsContaining_OnlyReturnsPlaylistsFromTheCurrentList()
        {
            using (var temp = new TempDirectory())
            {
                var cache = new PlaylistMembershipCache(Path.Combine(temp.Path, "playlist-membership.json"));
                cache.Update("one", "snapshot-1", new[] { "track-a" });
                cache.Update("two", "snapshot-1", new[] { "track-a" });
                cache.Update("gone", "snapshot-1", new[] { "track-a" });

                List<string> containing = cache.PlaylistsContaining(
                    new[] { Playlist("one"), Playlist("two") }, "track-a");

                Assert.Equal(new[] { "one", "two" }, containing);
            }
        }

        [Fact]
        public void Prune_RemovesPlaylistsThatAreNoLongerListed()
        {
            using (var temp = new TempDirectory())
            {
                string path = Path.Combine(temp.Path, "playlist-membership.json");
                var cache = new PlaylistMembershipCache(path);
                cache.Update("one", "snapshot-1", new[] { "track-a" });
                cache.Update("gone", "snapshot-1", new[] { "track-a" });

                cache.Prune(new[] { "one" });

                var restored = new PlaylistMembershipCache(path);
                Assert.True(restored.Contains("one", "track-a"));
                Assert.False(restored.Contains("gone", "track-a"));
            }
        }

        [Fact]
        public void Load_IgnoresACorruptFile()
        {
            using (var temp = new TempDirectory())
            {
                string path = Path.Combine(temp.Path, "playlist-membership.json");
                File.WriteAllText(path, "{not json");

                var cache = new PlaylistMembershipCache(path);

                Assert.Empty(cache.PlaylistsContaining(new[] { Playlist("one") }, "track-a"));
            }
        }
    }
}
