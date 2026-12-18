using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Xunit;
using NowPlaying.Core;
using NowPlaying.Infrastructure.Spotify;
using NowPlaying.Infrastructure.Storage;
using NowPlaying.Presentation.Tray;
using NowPlaying.Properties;
using NowPlaying.Models;

namespace NowPlaying.Tests
{
    /// <summary>
    /// Task 020 account-scoped playlist/membership cache behavior and connection-event clearing.
    /// TrayAppContext itself needs a real tray/icon/form, so the connection sync ordering is
    /// exercised through ApplyConnectionSync with fake effects that clear real TempDirectory-backed
    /// caches; the scan loop is exercised through RunMembershipScanAsync. No real Spotify, config,
    /// registry, media session or desktop is involved.
    /// </summary>
    public sealed class AccountCacheScopeTests
    {
        private static PlaylistInfo Playlist(string id, string snapshotId = "snapshot-one")
        {
            return new PlaylistInfo { Id = id, Name = id, SnapshotId = snapshotId };
        }

        private static PlaylistCache SeedPlaylistCache(string path)
        {
            var cache = new PlaylistCache(path);
            cache.Update(new List<PlaylistInfo> { Playlist("one") });
            return cache;
        }

        private static PlaylistMembershipCache SeedMembershipCache(string path)
        {
            var cache = new PlaylistMembershipCache(path);
            Assert.True(cache.Update("one", "snapshot-one", new[] { "track-a" },
                cache.GetGeneration("one")));
            return cache;
        }

        private static TrayAppContext.ConnectionSyncEffects RecordingEffects(List<string> calls,
            Action clearAccountCaches)
        {
            return new TrayAppContext.ConnectionSyncEffects
            {
                SetUsingApi = value => calls.Add("set-using-api:" + value),
                ResetPlaybackSession = value => calls.Add("reset-session:" + value),
                ClearAccountCaches = () =>
                {
                    calls.Add("clear-account-caches");
                    clearAccountCaches();
                },
                UpdateLibraryState = () => calls.Add("update-library"),
                ClearLikeState = () => calls.Add("clear-like"),
                RecheckLikeState = () => calls.Add("recheck-like"),
                RefreshMenu = () => calls.Add("refresh-menu"),
                SetPollInterval = value => calls.Add("poll:" + value),
                BeginPoll = () => calls.Add("begin-poll")
            };
        }

        private static void AssertCleared(PlaylistCache playlists, PlaylistMembershipCache membership,
            string playlistPath, string membershipPath)
        {
            Assert.Empty(playlists.Snapshot());
            Assert.Equal(DateTime.MinValue, playlists.FetchedUtc);
            Assert.Equal(PlaylistMembershipState.Unknown,
                membership.GetState("one", "snapshot-one", "track-a"));
            Assert.Equal(PlaylistMembershipState.Unknown,
                membership.GetStates(new[] { Playlist("one") }, "track-a")["one"]);
            Assert.False(File.Exists(playlistPath));
            Assert.False(File.Exists(membershipPath));
            Assert.Empty(new PlaylistCache(playlistPath).Snapshot());
            Assert.Equal(PlaylistMembershipState.Unknown,
                new PlaylistMembershipCache(membershipPath).GetState("one", "snapshot-one", "track-a"));
        }

        [Fact]
        public void NewLogin_WhileAlreadyConnected_ClearsOldAccountCachesBeforeRefreshingState()
        {
            using (var temp = new TempDirectory())
            {
                string playlistPath = Path.Combine(temp.Path, "playlists.json");
                string membershipPath = Path.Combine(temp.Path, "playlist-membership.json");
                PlaylistCache playlists = SeedPlaylistCache(playlistPath);
                PlaylistMembershipCache membership = SeedMembershipCache(membershipPath);
                var calls = new List<string>();

                ConnectionSyncPlan plan = TrayAppContext.ApplyConnectionSync(
                    wasUsingApi: true, isConnected: true, reconnectRequired: false, needsReconnect: false,
                    canManageLibrary: true, preferredSource: MetadataSource.Auto, cardVisible: true,
                    effects: RecordingEffects(calls, () =>
                    {
                        playlists.Clear();
                        membership.Clear();
                    }),
                    clearAccountCaches: true);

                // Already in API mode (e.g. a different account connected while connected), yet the
                // connection event still clears the previous account's caches before UI refresh.
                Assert.True(plan.UseApi);
                Assert.False(plan.ApiModeChanged);
                Assert.Equal(new[]
                {
                    "clear-account-caches",
                    "update-library",
                    "recheck-like",
                    "refresh-menu",
                    "poll:5000",
                    "begin-poll"
                }, calls);
                AssertCleared(playlists, membership, playlistPath, membershipPath);
            }
        }

        [Theory]
        [InlineData(false, "Connect Spotify\u2026")] // Disconnect()
        [InlineData(true, "Reconnect Spotify\u2026")] // auth failure requiring reconnect
        public void DisconnectOrAuthFailure_ClearsOldAccountCachesBeforeRefreshingState(
            bool reconnectRequired, string expectedConnectText)
        {
            using (var temp = new TempDirectory())
            {
                string playlistPath = Path.Combine(temp.Path, "playlists.json");
                string membershipPath = Path.Combine(temp.Path, "playlist-membership.json");
                PlaylistCache playlists = SeedPlaylistCache(playlistPath);
                PlaylistMembershipCache membership = SeedMembershipCache(membershipPath);
                var calls = new List<string>();

                ConnectionSyncPlan plan = TrayAppContext.ApplyConnectionSync(
                    wasUsingApi: true, isConnected: false, reconnectRequired: reconnectRequired,
                    needsReconnect: false, canManageLibrary: true,
                    preferredSource: MetadataSource.Auto, cardVisible: true,
                    effects: RecordingEffects(calls, () =>
                    {
                        playlists.Clear();
                        membership.Clear();
                    }),
                    clearAccountCaches: true);

                Assert.False(plan.UseApi);
                Assert.True(plan.ApiModeChanged);
                Assert.True(plan.ClearLikeState);
                Assert.False(plan.RecheckLikeState);
                Assert.True(plan.ShowTrayConnect);
                Assert.Equal(expectedConnectText, plan.TrayConnectText);
                Assert.Equal(new[]
                {
                    "clear-account-caches",
                    "set-using-api:False",
                    "reset-session:False",
                    "update-library",
                    "clear-like",
                    "refresh-menu",
                    "poll:1000",
                    "begin-poll"
                }, calls);
                AssertCleared(playlists, membership, playlistPath, membershipPath);
            }
        }

        [Fact]
        public void SettingsOrSourceResync_DoesNotClearTheCurrentAccountsCaches()
        {
            using (var temp = new TempDirectory())
            {
                string playlistPath = Path.Combine(temp.Path, "playlists.json");
                string membershipPath = Path.Combine(temp.Path, "playlist-membership.json");
                PlaylistCache playlists = SeedPlaylistCache(playlistPath);
                PlaylistMembershipCache membership = SeedMembershipCache(membershipPath);
                var calls = new List<string>();
                bool cleared = false;

                // SettingsChanged() passes clearAccountCaches:false even when it changes the source
                // (and therefore resets the playback session).
                ConnectionSyncPlan plan = TrayAppContext.ApplyConnectionSync(
                    wasUsingApi: true, isConnected: true, reconnectRequired: false, needsReconnect: false,
                    canManageLibrary: true, preferredSource: MetadataSource.Local, cardVisible: true,
                    effects: RecordingEffects(calls, () =>
                    {
                        cleared = true;
                        playlists.Clear();
                        membership.Clear();
                    }),
                    clearAccountCaches: false);

                Assert.False(cleared);
                Assert.DoesNotContain("clear-account-caches", calls);
                Assert.True(plan.ApiModeChanged);
                Assert.Equal(new[]
                {
                    "set-using-api:False",
                    "reset-session:False",
                    "update-library",
                    "recheck-like",
                    "refresh-menu",
                    "poll:1000",
                    "begin-poll"
                }, calls);
                Assert.Single(playlists.Snapshot());
                Assert.Equal("one", playlists.Snapshot()[0].Id);
                Assert.Equal(PlaylistMembershipState.KnownContains,
                    membership.GetState("one", "snapshot-one", "track-a"));
                Assert.True(File.Exists(playlistPath));
                Assert.True(File.Exists(membershipPath));
            }
        }

        [Theory]
        [InlineData(false, false, false)]
        [InlineData(false, true, false)]
        [InlineData(true, false, false)]
        [InlineData(true, true, true)]
        public void CanReadPlaylistMembership_RequiresBothConnectionAndPermission(bool connected,
            bool canManagePlaylists, bool expected)
        {
            Assert.Equal(expected,
                TrayAppContext.CanReadPlaylistMembership(connected, canManagePlaylists));
        }

        [Fact]
        public void ShouldPruneMembership_OnlyForANonNullFullListing()
        {
            Assert.False(TrayAppContext.ShouldPruneMembershipFromPlaylists(
                (IReadOnlyList<PlaylistInfo>)null));
            Assert.True(TrayAppContext.ShouldPruneMembershipFromPlaylists(
                new List<PlaylistInfo>()));
            Assert.True(TrayAppContext.ShouldPruneMembershipFromPlaylists(
                new List<PlaylistInfo> { Playlist("one") }));
        }

        [Fact]
        public void CorruptPlaylistCache_ReportsLoadFailureAndKeepsMembership_ValidEmptyListStillPrunes()
        {
            using (var temp = new TempDirectory())
            {
                string playlistPath = Path.Combine(temp.Path, "playlists.json");
                string membershipPath = Path.Combine(temp.Path, "playlist-membership.json");
                PlaylistMembershipCache membership = SeedMembershipCache(membershipPath);
                // Simulate a corrupt/unreadable playlists.json at startup. No startup prune runs,
                // so the membership index must survive.
                File.WriteAllText(playlistPath, "{not json");

                var playlists = new PlaylistCache(playlistPath);

                Assert.True(playlists.LoadFailed);
                Assert.Empty(playlists.Snapshot());
                Assert.Equal(PlaylistMembershipState.KnownContains,
                    membership.GetState("one", "snapshot-one", "track-a"));
                Assert.True(File.Exists(membershipPath));

                // A valid empty list fetched from Spotify is authoritative and still prunes.
                var fetched = new List<PlaylistInfo>();
                Assert.True(TrayAppContext.ShouldPruneMembershipFromPlaylists(fetched));
                membership.Prune(new List<string>());

                Assert.Equal(PlaylistMembershipState.Unknown,
                    membership.GetState("one", "snapshot-one", "track-a"));
                Assert.False(File.Exists(membershipPath));
            }
        }

        [Fact]
        public async Task MembershipScan_StoppedByAccountEpochClear_DoesNotApplyOrRepopulate()
        {
            using (var temp = new TempDirectory())
            {
                string membershipPath = Path.Combine(temp.Path, "playlist-membership.json");
                PlaylistMembershipCache cache = SeedMembershipCache(membershipPath);
                long epoch = cache.GetEpoch();
                var playlists = new List<PlaylistInfo> { Playlist("two", "snapshot-two") };
                bool readReturned = false;

                MembershipScanResult outcome = await TrayAppContext.RunMembershipScanAsync(
                    playlists,
                    maxPlaylists: 40,
                    hasCompleteData: playlist => cache.HasCompleteData(playlist.Id, playlist.SnapshotId),
                    getGeneration: playlist => cache.GetGeneration(playlist.Id),
                    readPlaylist: playlist =>
                    {
                        // The account/connection clear arrives while this HTTP read is in flight.
                        cache.Clear();
                        readReturned = true;
                        return Task.FromResult(new PlaylistTrackIdsResult(
                            new[] { "track-b" }, complete: true, truncated: false));
                    },
                    applyRead: (playlist, generation, read) =>
                        cache.Update(playlist.Id, playlist.SnapshotId, read.TrackIds, generation,
                            epoch, persist: false),
                    stopRequested: () => cache.GetEpoch() != epoch,
                    delayAsync: null);

                Assert.True(readReturned);
                Assert.True(outcome.Stopped);
                Assert.Equal(1, outcome.Attempted);
                Assert.Equal(0, outcome.Applied);
                Assert.False(outcome.Dirty);
                Assert.Equal(0, cache.GetGeneration("two"));
                Assert.Equal(PlaylistMembershipState.Unknown,
                    cache.GetState("two", "snapshot-two", "track-b"));
                Assert.Equal(PlaylistMembershipState.Unknown,
                    cache.GetState("one", "snapshot-one", "track-a"));
                Assert.False(File.Exists(membershipPath));
            }
        }
    }
}
