using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Xunit;

namespace NowPlaying.Tests
{
    public sealed class PlaylistMembershipCacheTests
    {
        private static PlaylistInfo Playlist(string id, string snapshotId = "snapshot-1")
        {
            return new PlaylistInfo { Id = id, Name = id, SnapshotId = snapshotId };
        }

        private static bool Update(PlaylistMembershipCache cache, string playlistId, string snapshotId,
            params string[] trackIds)
        {
            return cache.Update(playlistId, snapshotId, trackIds, cache.GetGeneration(playlistId));
        }

        [Fact]
        public void Update_PersistsTheTrackIdsAcrossInstances()
        {
            using (var temp = new TempDirectory())
            {
                string path = Path.Combine(temp.Path, "playlist-membership.json");
                var first = new PlaylistMembershipCache(path);
                Assert.True(Update(first, "one", "snapshot-1", "track-a", "track-b"));

                var second = new PlaylistMembershipCache(path);

                Assert.True(second.HasCompleteData("one", "snapshot-1"));
                Assert.Equal(PlaylistMembershipState.KnownContains, second.GetState("one", "snapshot-1", "track-a"));
                Assert.Equal(PlaylistMembershipState.KnownContains, second.GetState("one", "snapshot-1", "track-b"));
                Assert.Equal(PlaylistMembershipState.KnownNotContains, second.GetState("one", "snapshot-1", "track-c"));
                Assert.Equal(PlaylistMembershipState.Unknown, second.GetState("one", "snapshot-2", "track-a"));
            }
        }

        [Fact]
        public void HasCompleteData_RequiresTheSameSnapshot()
        {
            using (var temp = new TempDirectory())
            {
                var cache = new PlaylistMembershipCache(Path.Combine(temp.Path, "playlist-membership.json"));
                Update(cache, "one", "snapshot-1", "track-a");

                Assert.True(cache.HasCompleteData("one", "snapshot-1"));
                Assert.False(cache.HasCompleteData("one", "snapshot-2"));
                Assert.False(cache.HasCompleteData("one", string.Empty));
                Assert.False(cache.HasCompleteData("two", "snapshot-1"));
            }
        }

        [Fact]
        public void GetState_IsUnknownForIncompleteStaleOrMissingEntries()
        {
            using (var temp = new TempDirectory())
            {
                var cache = new PlaylistMembershipCache(Path.Combine(temp.Path, "playlist-membership.json"));
                Update(cache, "two", "snapshot-1", "track-a");

                Assert.Equal(PlaylistMembershipState.KnownContains, cache.GetState("two", "snapshot-1", "track-a"));
                Assert.Equal(PlaylistMembershipState.KnownNotContains, cache.GetState("two", "snapshot-1", "track-b"));
                Assert.Equal(PlaylistMembershipState.Unknown, cache.GetState("two", "snapshot-2", "track-a"));
                Assert.Equal(PlaylistMembershipState.Unknown, cache.GetState("two", string.Empty, "track-a"));
                Assert.Equal(PlaylistMembershipState.Unknown, cache.GetState("three", "snapshot-1", "track-a"));
                Assert.Equal(PlaylistMembershipState.Unknown, cache.GetState("two", "snapshot-1", null));
            }
        }

        [Fact]
        public void GetStates_ReportsUnknownForPlaylistsWithoutCompleteCurrentData()
        {
            using (var temp = new TempDirectory())
            {
                var cache = new PlaylistMembershipCache(Path.Combine(temp.Path, "playlist-membership.json"));
                Update(cache, "one", "snapshot-1", "track-a");
                Update(cache, "two", "snapshot-1", "track-b");
                cache.AddTrack("four", "track-a", "snapshot-2");

                Dictionary<string, PlaylistMembershipState> states = cache.GetStates(
                    new[] { Playlist("one"), Playlist("two"), Playlist("three"), Playlist("four", "snapshot-1") },
                    "track-a");

                Assert.Equal(PlaylistMembershipState.KnownContains, states["one"]);
                Assert.Equal(PlaylistMembershipState.KnownNotContains, states["two"]);
                Assert.Equal(PlaylistMembershipState.Unknown, states["three"]);
                // The local overlay answers even while the list still carries an older snapshot.
                Assert.Equal(PlaylistMembershipState.KnownContains, states["four"]);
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

                Assert.Equal(PlaylistMembershipState.KnownContains, cache.GetState("one", "snapshot-1", "track-a"));
                Assert.Equal(PlaylistMembershipState.KnownContains, cache.GetState("one", string.Empty, "track-a"));
                Assert.Equal(PlaylistMembershipState.Unknown, cache.GetState("one", "snapshot-1", "track-b"));
                Assert.False(cache.HasCompleteData("one", "snapshot-1"));

                var restored = new PlaylistMembershipCache(path);
                Assert.Equal(PlaylistMembershipState.KnownContains, restored.GetState("one", "snapshot-1", "track-a"));
                Assert.False(restored.HasCompleteData("one", "snapshot-1"));
            }
        }

        [Fact]
        public void Update_RejectsAScanThatStartedBeforeAddTrack()
        {
            using (var temp = new TempDirectory())
            {
                var cache = new PlaylistMembershipCache(Path.Combine(temp.Path, "playlist-membership.json"));
                Update(cache, "one", "snapshot-1", "track-b");
                long staleGeneration = cache.GetGeneration("one");

                cache.AddTrack("one", "track-a", "snapshot-2");

                Assert.False(cache.Update("one", "snapshot-2", new[] { "track-a", "track-b" }, staleGeneration));
                Assert.Equal(PlaylistMembershipState.KnownContains, cache.GetState("one", "snapshot-2", "track-a"));
                Assert.Equal(PlaylistMembershipState.Unknown, cache.GetState("one", "snapshot-2", "track-b"));
                Assert.False(cache.HasCompleteData("one", "snapshot-2"));

                // A scan started after the mutation confirms the local add and becomes complete.
                Assert.True(Update(cache, "one", "snapshot-2", "track-a", "track-b"));
                Assert.True(cache.HasCompleteData("one", "snapshot-2"));
                Assert.Equal(PlaylistMembershipState.KnownContains, cache.GetState("one", "snapshot-2", "track-a"));
                Assert.Equal(PlaylistMembershipState.KnownContains, cache.GetState("one", "snapshot-2", "track-b"));
                Assert.Equal(PlaylistMembershipState.KnownNotContains, cache.GetState("one", "snapshot-2", "track-c"));
            }
        }

        [Fact]
        public void Update_RejectsAScanThatStartedBeforeRemoveTrack()
        {
            using (var temp = new TempDirectory())
            {
                var cache = new PlaylistMembershipCache(Path.Combine(temp.Path, "playlist-membership.json"));
                Update(cache, "one", "snapshot-1", "track-a", "track-b");
                long staleGeneration = cache.GetGeneration("one");

                cache.RemoveTrack("one", "track-a", "snapshot-2");

                Assert.False(cache.Update("one", "snapshot-2", new[] { "track-a", "track-b" }, staleGeneration));
                Assert.Equal(PlaylistMembershipState.KnownNotContains, cache.GetState("one", "snapshot-2", "track-a"));
                Assert.Equal(PlaylistMembershipState.Unknown, cache.GetState("one", "snapshot-2", "track-b"));
                Assert.False(cache.HasCompleteData("one", "snapshot-2"));

                Assert.True(Update(cache, "one", "snapshot-2", "track-b"));
                Assert.True(cache.HasCompleteData("one", "snapshot-2"));
                Assert.Equal(PlaylistMembershipState.KnownNotContains, cache.GetState("one", "snapshot-2", "track-a"));
                Assert.Equal(PlaylistMembershipState.KnownContains, cache.GetState("one", "snapshot-2", "track-b"));
            }
        }

        [Fact]
        public void Update_RejectsASecondScanThatCapturedTheSameOldGeneration()
        {
            using (var temp = new TempDirectory())
            {
                var cache = new PlaylistMembershipCache(Path.Combine(temp.Path, "playlist-membership.json"));
                long generation = cache.GetGeneration("one");

                Assert.True(cache.Update("one", "snapshot-1", new[] { "track-a" }, generation));
                Assert.False(cache.Update("one", "snapshot-1", new[] { "track-b" }, generation));

                Assert.Equal(PlaylistMembershipState.KnownContains, cache.GetState("one", "snapshot-1", "track-a"));
                Assert.Equal(PlaylistMembershipState.KnownNotContains, cache.GetState("one", "snapshot-1", "track-b"));
            }
        }

        [Fact]
        public void Update_KeepsAPendingAddWhenTheReadHasNotCaughtUpYet()
        {
            using (var temp = new TempDirectory())
            {
                var cache = new PlaylistMembershipCache(Path.Combine(temp.Path, "playlist-membership.json"));
                Update(cache, "one", "snapshot-1", "track-a");
                cache.AddTrack("one", "track-b", "snapshot-2");

                Assert.True(Update(cache, "one", "snapshot-2", "track-a"));
                Assert.False(cache.HasCompleteData("one", "snapshot-2"));
                Assert.Equal(PlaylistMembershipState.KnownContains, cache.GetState("one", "snapshot-2", "track-b"));
                Assert.Equal(PlaylistMembershipState.Unknown, cache.GetState("one", "snapshot-2", "track-a"));

                // The next read has caught up with the add and clears the overlay.
                Assert.True(Update(cache, "one", "snapshot-2", "track-a", "track-b"));
                Assert.True(cache.HasCompleteData("one", "snapshot-2"));
                Assert.Equal(PlaylistMembershipState.KnownContains, cache.GetState("one", "snapshot-2", "track-a"));
                Assert.Equal(PlaylistMembershipState.KnownContains, cache.GetState("one", "snapshot-2", "track-b"));
            }
        }

        [Fact]
        public void Update_KeepsAPendingRemoveWhenTheReadStillContainsTheTrack()
        {
            using (var temp = new TempDirectory())
            {
                var cache = new PlaylistMembershipCache(Path.Combine(temp.Path, "playlist-membership.json"));
                Update(cache, "one", "snapshot-1", "track-a", "track-b");
                cache.RemoveTrack("one", "track-a", "snapshot-2");

                Assert.True(Update(cache, "one", "snapshot-2", "track-a", "track-b"));
                Assert.False(cache.HasCompleteData("one", "snapshot-2"));
                Assert.Equal(PlaylistMembershipState.KnownNotContains, cache.GetState("one", "snapshot-2", "track-a"));
                Assert.Equal(PlaylistMembershipState.Unknown, cache.GetState("one", "snapshot-2", "track-b"));

                Assert.True(Update(cache, "one", "snapshot-2", "track-b"));
                Assert.True(cache.HasCompleteData("one", "snapshot-2"));
                Assert.Equal(PlaylistMembershipState.KnownNotContains, cache.GetState("one", "snapshot-2", "track-a"));
                Assert.Equal(PlaylistMembershipState.KnownContains, cache.GetState("one", "snapshot-2", "track-b"));
            }
        }

        [Fact]
        public void Update_WithAnEmptySnapshotKeepsTheOverlayAndItsKnownState()
        {
            using (var temp = new TempDirectory())
            {
                var cache = new PlaylistMembershipCache(Path.Combine(temp.Path, "playlist-membership.json"));
                Update(cache, "one", "snapshot-1", "track-b");
                cache.AddTrack("one", "track-a", string.Empty);

                // A read without a snapshot cannot confirm completeness. It must not clear the
                // overlay, or the just-added track would become Unknown again.
                Assert.True(Update(cache, "one", string.Empty, "track-a", "track-b"));
                Assert.False(cache.HasCompleteData("one", string.Empty));
                Assert.Equal(PlaylistMembershipState.KnownContains, cache.GetState("one", string.Empty, "track-a"));
                Assert.Equal(PlaylistMembershipState.KnownContains, cache.GetState("one", "snapshot-2", "track-a"));

                Assert.True(Update(cache, "one", "snapshot-2", "track-a", "track-b"));
                Assert.True(cache.HasCompleteData("one", "snapshot-2"));
                Assert.Equal(PlaylistMembershipState.KnownContains, cache.GetState("one", "snapshot-2", "track-a"));
                Assert.Equal(PlaylistMembershipState.KnownContains, cache.GetState("one", "snapshot-2", "track-b"));
            }
        }

        [Fact]
        public void RemoveTrack_InvalidatesCompletenessAndPersistsTheOverlay()
        {
            using (var temp = new TempDirectory())
            {
                string path = Path.Combine(temp.Path, "playlist-membership.json");
                var cache = new PlaylistMembershipCache(path);
                Update(cache, "one", "snapshot-1", "track-a", "track-b");

                cache.RemoveTrack("one", "track-a", "snapshot-2");

                Assert.Equal(PlaylistMembershipState.KnownNotContains, cache.GetState("one", "snapshot-2", "track-a"));
                Assert.Equal(PlaylistMembershipState.Unknown, cache.GetState("one", "snapshot-2", "track-b"));
                Assert.False(cache.HasCompleteData("one", "snapshot-2"));

                var restored = new PlaylistMembershipCache(path);
                Assert.Equal(PlaylistMembershipState.KnownNotContains, restored.GetState("one", "snapshot-2", "track-a"));
                Assert.False(restored.HasCompleteData("one", "snapshot-2"));

                Assert.True(Update(restored, "one", "snapshot-2", "track-b"));
                Assert.True(restored.HasCompleteData("one", "snapshot-2"));
                Assert.Equal(PlaylistMembershipState.KnownNotContains, restored.GetState("one", "snapshot-2", "track-a"));
                Assert.Equal(PlaylistMembershipState.KnownContains, restored.GetState("one", "snapshot-2", "track-b"));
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

                Assert.Equal(PlaylistMembershipState.KnownContains, cache.GetState("one", "snapshot-1", "track-a"));
                // An ignored removal must not turn unknown membership into known-not-contains.
                Assert.Equal(PlaylistMembershipState.Unknown, cache.GetState("one", "snapshot-1", "track-b"));
            }
        }

        [Fact]
        public void AddAndRemoveSaveTheirOverlaysAcrossRestarts()
        {
            using (var temp = new TempDirectory())
            {
                string path = Path.Combine(temp.Path, "playlist-membership.json");
                var cache = new PlaylistMembershipCache(path);
                cache.AddTrack("one", "track-a", "snapshot-2");

                var added = new PlaylistMembershipCache(path);
                Assert.Equal(PlaylistMembershipState.KnownContains, added.GetState("one", "snapshot-2", "track-a"));

                added.RemoveTrack("one", "track-a", "snapshot-2");
                var removed = new PlaylistMembershipCache(path);
                Assert.Equal(PlaylistMembershipState.KnownNotContains, removed.GetState("one", "snapshot-2", "track-a"));
                Assert.False(removed.HasCompleteData("one", "snapshot-2"));
            }
        }

        [Fact]
        public void Generation_IncrementsOnEveryAppliedMutationAndUpdate()
        {
            using (var temp = new TempDirectory())
            {
                var cache = new PlaylistMembershipCache(Path.Combine(temp.Path, "playlist-membership.json"));
                Assert.Equal(0, cache.GetGeneration("one"));

                Assert.True(Update(cache, "one", "snapshot-1", "track-a"));
                Assert.Equal(1, cache.GetGeneration("one"));

                cache.AddTrack("one", "track-b", "snapshot-2");
                Assert.Equal(2, cache.GetGeneration("one"));

                cache.RemoveTrack("one", "track-a", "snapshot-2");
                Assert.Equal(3, cache.GetGeneration("one"));
            }
        }

        [Fact]
        public void Update_WithPersistFalseDefersTheWriteUntilSave()
        {
            using (var temp = new TempDirectory())
            {
                string path = Path.Combine(temp.Path, "playlist-membership.json");
                var cache = new PlaylistMembershipCache(path);
                Assert.True(Update(cache, "one", "snapshot-1", "track-a"));
                Assert.True(File.Exists(path));

                Assert.True(cache.Update("two", "snapshot-1", new[] { "track-b" },
                    cache.GetGeneration("two"), persist: false));
                Assert.True(cache.Update("three", "snapshot-1", new[] { "track-c" },
                    cache.GetGeneration("three"), persist: false));

                var beforeSave = new PlaylistMembershipCache(path);
                Assert.Equal(PlaylistMembershipState.Unknown, beforeSave.GetState("two", "snapshot-1", "track-b"));
                Assert.Equal(PlaylistMembershipState.Unknown, beforeSave.GetState("three", "snapshot-1", "track-c"));
                Assert.Equal(PlaylistMembershipState.KnownContains, cache.GetState("two", "snapshot-1", "track-b"));
                Assert.Equal(PlaylistMembershipState.KnownContains, cache.GetState("three", "snapshot-1", "track-c"));

                cache.Save();
                var afterSave = new PlaylistMembershipCache(path);
                Assert.Equal(PlaylistMembershipState.KnownContains, afterSave.GetState("two", "snapshot-1", "track-b"));
                Assert.Equal(PlaylistMembershipState.KnownContains, afterSave.GetState("three", "snapshot-1", "track-c"));
            }
        }

        [Fact]
        public void PlaylistsContaining_OnlyReturnsPlaylistsFromTheCurrentListAndSnapshot()
        {
            using (var temp = new TempDirectory())
            {
                var cache = new PlaylistMembershipCache(Path.Combine(temp.Path, "playlist-membership.json"));
                Update(cache, "one", "snapshot-1", "track-a");
                Update(cache, "two", "snapshot-1", "track-a");
                Update(cache, "gone", "snapshot-1", "track-a");

                List<string> containing = cache.PlaylistsContaining(
                    new[] { Playlist("one"), Playlist("two") }, "track-a");

                Assert.Equal(new[] { "one", "two" }, containing);
                // The same playlist id under a newer snapshot is Unknown until it is read again.
                Assert.Empty(cache.PlaylistsContaining(new[] { Playlist("one", "snapshot-2") }, "track-a"));
            }
        }

        [Fact]
        public void Prune_RemovesPlaylistsThatAreNoLongerListed()
        {
            using (var temp = new TempDirectory())
            {
                string path = Path.Combine(temp.Path, "playlist-membership.json");
                var cache = new PlaylistMembershipCache(path);
                Update(cache, "one", "snapshot-1", "track-a");
                Update(cache, "gone", "snapshot-1", "track-a");

                cache.Prune(new[] { "one" });

                var restored = new PlaylistMembershipCache(path);
                Assert.Equal(PlaylistMembershipState.KnownContains, restored.GetState("one", "snapshot-1", "track-a"));
                Assert.Equal(PlaylistMembershipState.Unknown, restored.GetState("gone", "snapshot-1", "track-a"));
            }
        }

        [Fact]
        public void Load_MigratesAnIncompleteLocalAddFromTheOlderFormat()
        {
            using (var temp = new TempDirectory())
            {
                string path = Path.Combine(temp.Path, "playlist-membership.json");
                File.WriteAllText(path,
                    "{\"Playlists\":{\"one\":{\"SnapshotId\":\"\",\"Complete\":false,\"TrackIds\":[\"track-a\"]}}}");

                var cache = new PlaylistMembershipCache(path);

                Assert.Equal(PlaylistMembershipState.KnownContains, cache.GetState("one", "snapshot-1", "track-a"));
                Assert.False(cache.HasCompleteData("one", "snapshot-1"));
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
                Assert.Equal(PlaylistMembershipState.Unknown, cache.GetState("one", "snapshot-1", "track-a"));
            }
        }

        [Fact]
        public void Clear_RemovesMemoryAndDiskAndBumpsTheEpoch()
        {
            using (var temp = new TempDirectory())
            {
                string path = Path.Combine(temp.Path, "playlist-membership.json");
                var cache = new PlaylistMembershipCache(path);
                Assert.True(Update(cache, "one", "snapshot-1", "track-a"));
                Assert.True(File.Exists(path));
                long epoch = cache.GetEpoch();

                cache.Clear();

                Assert.Equal(epoch + 1, cache.GetEpoch());
                Assert.Equal(0, cache.GetGeneration("one"));
                Assert.Equal(PlaylistMembershipState.Unknown, cache.GetState("one", "snapshot-1", "track-a"));
                Assert.False(cache.HasCompleteData("one", "snapshot-1"));
                Assert.False(File.Exists(path));
                Assert.Equal(PlaylistMembershipState.Unknown,
                    new PlaylistMembershipCache(path).GetState("one", "snapshot-1", "track-a"));
            }
        }

        [Fact]
        public void Clear_AllowsTheNewEpochToPopulateTheCache()
        {
            using (var temp = new TempDirectory())
            {
                string path = Path.Combine(temp.Path, "playlist-membership.json");
                var cache = new PlaylistMembershipCache(path);
                Assert.True(Update(cache, "old", "snapshot-old", "track-old"));

                cache.Clear();
                long epoch = cache.GetEpoch();

                Assert.True(cache.Update("new", "snapshot-new", new[] { "track-new" },
                    cache.GetGeneration("new"), epoch));
                Assert.True(cache.HasCompleteData("new", "snapshot-new"));
                Assert.Equal(PlaylistMembershipState.KnownContains,
                    cache.GetState("new", "snapshot-new", "track-new"));
                Assert.Equal(PlaylistMembershipState.Unknown,
                    cache.GetState("old", "snapshot-old", "track-old"));

                var reloaded = new PlaylistMembershipCache(path);
                Assert.Equal(PlaylistMembershipState.KnownContains,
                    reloaded.GetState("new", "snapshot-new", "track-new"));
                Assert.Equal(PlaylistMembershipState.Unknown,
                    reloaded.GetState("old", "snapshot-old", "track-old"));
            }
        }

        [Fact]
        public void Update_WithAPreClearEpochIsRejectedEvenWithoutAnEntry()
        {
            using (var temp = new TempDirectory())
            {
                string path = Path.Combine(temp.Path, "playlist-membership.json");
                var cache = new PlaylistMembershipCache(path);
                Assert.True(Update(cache, "old", "snapshot-old", "track-old"));
                long oldEpoch = cache.GetEpoch();
                long oldGeneration = cache.GetGeneration("fresh");
                Assert.Equal(0, oldGeneration);

                cache.Clear();

                // The fresh playlist never had an entry, so its generation was 0 before the clear;
                // the epoch check is what rejects a scan that started for the previous account.
                Assert.False(cache.Update("fresh", "snapshot-fresh", new[] { "track-new" },
                    oldGeneration, oldEpoch, persist: false));
                Assert.Equal(0, cache.GetGeneration("fresh"));
                Assert.Equal(PlaylistMembershipState.Unknown,
                    cache.GetState("fresh", "snapshot-fresh", "track-new"));
                Assert.False(File.Exists(path));
            }
        }

        [Fact]
        public void QueuedSaveAfterClear_CannotWriteThePreClearSnapshot()
        {
            using (var temp = new TempDirectory())
            {
                string path = Path.Combine(temp.Path, "playlist-membership.json");
                var cache = new PlaylistMembershipCache(path);
                Assert.True(Update(cache, "one", "snapshot-1", "track-a"));

                // A batch flush queued behind the clear sees an empty snapshot and must not
                // recreate the old account's file.
                cache.Clear();
                cache.Save();

                Assert.False(File.Exists(path));
                var afterClear = new PlaylistMembershipCache(path);
                Assert.Equal(PlaylistMembershipState.Unknown,
                    afterClear.GetState("one", "snapshot-1", "track-a"));

                // A save that ran first and a clear that followed also leaves no old data.
                Assert.True(Update(cache, "one", "snapshot-1", "track-a"));
                Assert.True(File.Exists(path));
                cache.Save();
                cache.Clear();
                Assert.False(File.Exists(path));
                Assert.Equal(PlaylistMembershipState.Unknown,
                    new PlaylistMembershipCache(path).GetState("one", "snapshot-1", "track-a"));
            }
        }

        [Fact]
        public void Prune_WithAnEmptyListClearsAllMembership()
        {
            using (var temp = new TempDirectory())
            {
                string path = Path.Combine(temp.Path, "playlist-membership.json");
                var cache = new PlaylistMembershipCache(path);
                Assert.True(Update(cache, "one", "snapshot-1", "track-a"));
                cache.AddTrack("two", "track-b", "snapshot-2");
                Assert.True(File.Exists(path));

                // A valid empty playlist listing is authoritative and still prunes everything.
                cache.Prune(new string[0]);

                Assert.Equal(0, cache.GetGeneration("one"));
                Assert.Equal(0, cache.GetGeneration("two"));
                Assert.Equal(PlaylistMembershipState.Unknown, cache.GetState("one", "snapshot-1", "track-a"));
                Assert.Equal(PlaylistMembershipState.Unknown, cache.GetState("two", "snapshot-2", "track-b"));
                Assert.False(File.Exists(path));
                Assert.Equal(PlaylistMembershipState.Unknown,
                    new PlaylistMembershipCache(path).GetState("one", "snapshot-1", "track-a"));
            }
        }

        [Fact]
        public async Task ConcurrentSaveAndClear_NeverLeavesOldAccountData()
        {
            using (var temp = new TempDirectory())
            {
                string path = Path.Combine(temp.Path, "playlist-membership.json");
                var cache = new PlaylistMembershipCache(path);
                for (int i = 0; i < 10; i++)
                {
                    Assert.True(Update(cache, "one", "snapshot-1", "track-a"));
                    Assert.True(File.Exists(path));

                    Task save = Task.Run(() => cache.Save(), TestContext.Current.CancellationToken);
                    Task clear = Task.Run(() => cache.Clear(), TestContext.Current.CancellationToken);
                    await Task.WhenAll(save, clear);

                    Assert.False(File.Exists(path));
                    Assert.Equal(PlaylistMembershipState.Unknown,
                        cache.GetState("one", "snapshot-1", "track-a"));
                    Assert.Equal(PlaylistMembershipState.Unknown,
                        new PlaylistMembershipCache(path).GetState("one", "snapshot-1", "track-a"));
                }
            }
        }
    }
}
