using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Xunit;
using NowPlaying.Core;
using NowPlaying.Infrastructure.Spotify;
using NowPlaying.Presentation.Tray;
using NowPlaying.Models;

namespace NowPlaying.Tests
{
    /// <summary>
    /// Tests for task 017's membership scan helper in TrayAppContext. TrayAppContext owns the real
    /// tray/UI and Spotify client, so the batch loop is driven through its delegates: no WinForms,
    /// network, Spotify account, config or real sleeps are involved.
    /// </summary>
    public sealed class MembershipScanTests
    {
        private static PlaylistInfo Playlist(string id)
        {
            return new PlaylistInfo { Id = id, Name = id, SnapshotId = "snap-" + id };
        }

        private static PlaylistTrackIdsResult Complete(params string[] ids)
        {
            return new PlaylistTrackIdsResult(ids, complete: true, truncated: false);
        }

        private static PlaylistTrackIdsResult Incomplete(params string[] ids)
        {
            return new PlaylistTrackIdsResult(ids, complete: false, truncated: true);
        }

        [Theory]
        [InlineData(true, true, false, false, true)] // UI suppressed
        [InlineData(false, false, false, false, true)] // disconnected
        [InlineData(false, true, true, false, true)] // reconnect required
        [InlineData(false, true, false, true, true)] // rate limit / token backoff
        [InlineData(false, true, false, false, false)]
        public void ShouldStopMembershipScan_StopsForUiAuthReconnectOrRateLimit(bool uiSuppressed,
            bool isConnected, bool reconnectRequired, bool isRateLimited, bool expected)
        {
            Assert.Equal(expected,
                TrayAppContext.ShouldStopMembershipScan(uiSuppressed, isConnected, reconnectRequired,
                    isRateLimited));
        }

        [Theory]
        [InlineData(true, true, false, true, false)] // UI tear-down must not wait
        [InlineData(false, false, false, true, false)] // disconnected
        [InlineData(false, true, true, true, false)] // reconnect required
        [InlineData(false, true, false, false, false)] // not rate limited
        [InlineData(false, true, false, true, true)] // pause and resume after the backoff
        public void ShouldWaitOutMembershipRateLimit_OnlyPausesForATemporaryRateLimit(
            bool uiSuppressed, bool isConnected, bool reconnectRequired, bool isRateLimited,
            bool expected)
        {
            Assert.Equal(expected, TrayAppContext.ShouldWaitOutMembershipRateLimit(uiSuppressed,
                isConnected, reconnectRequired, isRateLimited));
        }

        [Fact]
        public async Task RunMembershipScanAsync_FailedReadIsStillFollowedByTheInterRequestDelay()
        {
            var playlists = new List<PlaylistInfo> { Playlist("a"), Playlist("b"), Playlist("c") };
            var reads = new List<string>();
            var applied = new List<string>();
            var delays = new List<TimeSpan>();

            MembershipScanResult outcome = await TrayAppContext.RunMembershipScanAsync(
                playlists,
                maxPlaylists: 40,
                hasCompleteData: _ => false,
                getGeneration: _ => 0,
                readPlaylist: playlist =>
                {
                    reads.Add(playlist.Id);
                    if (playlist.Id == "a") return Task.FromResult<PlaylistTrackIdsResult>(null);
                    return Task.FromResult(Complete(playlist.Id + "-track"));
                },
                applyRead: (playlist, generation, read) =>
                {
                    applied.Add(playlist.Id);
                    return true;
                },
                stopRequested: () => false,
                delayAsync: duration =>
                {
                    delays.Add(duration);
                    return Task.CompletedTask;
                });

            Assert.Equal(new[] { "a", "b", "c" }, reads);
            Assert.Equal(new[] { "b", "c" }, applied);
            Assert.Equal(3, outcome.Attempted);
            Assert.Equal(1, outcome.Failed);
            Assert.Equal(2, outcome.Applied);
            Assert.Equal(2, outcome.Throttled);
            Assert.False(outcome.Stopped);
            Assert.True(outcome.Dirty);
            // The failed read must still be followed by the full 1.5 s pacing before "b"; the
            // last successful read does not need a trailing delay.
            Assert.Equal(2, delays.Count);
            Assert.All(delays, delay => Assert.Equal(TrayAppContext.MembershipReadDelay, delay));
            Assert.Equal(TimeSpan.FromMilliseconds(1500), TrayAppContext.MembershipReadDelay);
        }

        [Fact]
        public async Task RunMembershipScanAsync_TruncatedReadIsNotAppliedButIsStillThrottled()
        {
            var playlists = new List<PlaylistInfo> { Playlist("a"), Playlist("b") };
            var applied = new List<string>();
            var delays = new List<TimeSpan>();

            MembershipScanResult outcome = await TrayAppContext.RunMembershipScanAsync(
                playlists,
                maxPlaylists: 40,
                hasCompleteData: _ => false,
                getGeneration: _ => 0,
                readPlaylist: playlist => Task.FromResult(
                    playlist.Id == "a" ? Incomplete("partial") : Complete("b-track")),
                applyRead: (playlist, generation, read) =>
                {
                    applied.Add(playlist.Id);
                    return true;
                },
                stopRequested: () => false,
                delayAsync: duration =>
                {
                    delays.Add(duration);
                    return Task.CompletedTask;
                });

            // Partial ids must never reach applyRead; the playlist stays unknown/incomplete.
            Assert.Equal(new[] { "b" }, applied);
            Assert.Equal(2, outcome.Attempted);
            Assert.Equal(1, outcome.Incomplete);
            Assert.Equal(0, outcome.Failed);
            Assert.Equal(1, outcome.Applied);
            Assert.True(outcome.Dirty);
            Assert.Single(delays);
            Assert.Equal(TrayAppContext.MembershipReadDelay, delays[0]);
        }

        [Fact]
        public async Task RunMembershipScanAsync_StopsOnRateLimitOrAuthFailureWithoutThrottling()
        {
            var playlists = new List<PlaylistInfo> { Playlist("a"), Playlist("b") };
            bool stop = false;
            var reads = new List<string>();
            var delays = new List<TimeSpan>();

            MembershipScanResult outcome = await TrayAppContext.RunMembershipScanAsync(
                playlists,
                maxPlaylists: 40,
                hasCompleteData: _ => false,
                getGeneration: _ => 0,
                readPlaylist: playlist =>
                {
                    reads.Add(playlist.Id);
                    // Simulate the read discovering a 429 or an auth failure: the next
                    // stopRequested check must end the batch instead of walking the rest of it.
                    stop = true;
                    return Task.FromResult<PlaylistTrackIdsResult>(null);
                },
                applyRead: (playlist, generation, read) => true,
                stopRequested: () => stop,
                delayAsync: duration =>
                {
                    delays.Add(duration);
                    return Task.CompletedTask;
                });

            Assert.Equal(new[] { "a" }, reads);
            Assert.Equal(1, outcome.Attempted);
            Assert.Equal(1, outcome.Failed);
            Assert.Equal(0, outcome.Applied);
            Assert.Equal(0, outcome.Throttled);
            Assert.True(outcome.Stopped);
            Assert.Empty(delays);
        }

        [Fact]
        public async Task RunMembershipScanAsync_StopsBeforeAnyReadWhenAlreadyStopped()
        {
            var playlists = new List<PlaylistInfo> { Playlist("a"), Playlist("b") };
            var reads = new List<string>();

            MembershipScanResult outcome = await TrayAppContext.RunMembershipScanAsync(
                playlists,
                maxPlaylists: 40,
                hasCompleteData: _ => false,
                getGeneration: _ => 0,
                readPlaylist: playlist =>
                {
                    reads.Add(playlist.Id);
                    return Task.FromResult(Complete("track"));
                },
                applyRead: (playlist, generation, read) => true,
                stopRequested: () => true,
                delayAsync: _ => Task.CompletedTask);

            Assert.Empty(reads);
            Assert.Equal(0, outcome.Attempted);
            Assert.True(outcome.Stopped);
        }

        [Fact]
        public async Task RunMembershipScanAsync_SkipsCompletePlaylistsAndHonorsTheBatchLimit()
        {
            var playlists = new List<PlaylistInfo>
            {
                Playlist("complete"), Playlist("a"), Playlist("b"), Playlist("c")
            };
            var reads = new List<string>();
            var delays = new List<TimeSpan>();

            MembershipScanResult outcome = await TrayAppContext.RunMembershipScanAsync(
                playlists,
                maxPlaylists: 2,
                hasCompleteData: playlist => playlist.Id == "complete",
                getGeneration: _ => 0,
                readPlaylist: playlist =>
                {
                    reads.Add(playlist.Id);
                    return Task.FromResult(Complete(playlist.Id + "-track"));
                },
                applyRead: (playlist, generation, read) => true,
                stopRequested: () => false,
                delayAsync: duration =>
                {
                    delays.Add(duration);
                    return Task.CompletedTask;
                });

            Assert.Equal(new[] { "a", "b" }, reads);
            Assert.Equal(2, outcome.Attempted);
            Assert.Equal(2, outcome.Applied);
            Assert.Equal(1, outcome.Throttled);
            Assert.Single(delays);
        }

        [Fact]
        public async Task RunMembershipScanAsync_StaleApplyDoesNotMarkTheBatchDirty()
        {
            var playlists = new List<PlaylistInfo> { Playlist("a") };

            MembershipScanResult outcome = await TrayAppContext.RunMembershipScanAsync(
                playlists,
                maxPlaylists: 40,
                hasCompleteData: _ => false,
                getGeneration: _ => 5,
                readPlaylist: _ => Task.FromResult(Complete("track")),
                applyRead: (playlist, generation, read) => false,
                stopRequested: () => false,
                delayAsync: _ => Task.CompletedTask);

            Assert.Equal(1, outcome.Attempted);
            Assert.Equal(0, outcome.Applied);
            Assert.False(outcome.Dirty);
        }
    }
}
