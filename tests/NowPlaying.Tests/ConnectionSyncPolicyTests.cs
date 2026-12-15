using System;
using System.Collections.Generic;
using Xunit;

namespace NowPlaying.Tests
{
    /// <summary>
    /// Task 012 connection propagation on the tray side. TrayAppContext itself needs a real tray
    /// icon, timer and settings file, so the sync decisions and the callback ordering live in
    /// PlanConnectionSync/ApplyConnectionSync and are exercised here with fake effects. This covers
    /// a late login after Settings closed, disconnect, task-010 auth failure and scope changes.
    /// </summary>
    public sealed class ConnectionSyncPolicyTests
    {
        private static TrayAppContext.ConnectionSyncEffects Recording(List<string> calls)
        {
            return new TrayAppContext.ConnectionSyncEffects
            {
                SetUsingApi = value => calls.Add("set-using-api:" + value),
                ResetPlaybackSession = value => calls.Add("reset-session:" + value),
                UpdateLibraryState = () => calls.Add("update-library"),
                ClearLikeState = () => calls.Add("clear-like"),
                RecheckLikeState = () => calls.Add("recheck-like"),
                RefreshMenu = () => calls.Add("refresh-menu"),
                SetPollInterval = value => calls.Add("poll:" + value),
                BeginPoll = () => calls.Add("begin-poll")
            };
        }

        [Fact]
        public void LateConnect_AfterSettingsClosed_ResetsTheSessionAndRechecksEverything()
        {
            var calls = new List<string>();
            TrayAppContext.ConnectionSyncEffects effects = Recording(calls);

            // Settings is already closed when the browser login completes: the tray context starts
            // in local mode and the new connection raises ConnectionChanged.
            TrayAppContext.ConnectionSyncPlan plan = TrayAppContext.ApplyConnectionSync(
                wasUsingApi: false, isConnected: true, reconnectRequired: false, needsReconnect: false,
                canManageLibrary: true, preferredSource: MetadataSource.Auto, cardVisible: true,
                effects: effects);

            Assert.True(plan.UseApi);
            Assert.True(plan.ApiModeChanged);
            Assert.True(plan.RecheckLikeState);
            Assert.False(plan.ClearLikeState);
            Assert.False(plan.ShowTrayConnect);
            Assert.Equal("Connect Spotify\u2026", plan.TrayConnectText);
            Assert.Equal(5000, plan.PollIntervalMs);
            Assert.Equal(new[]
            {
                "set-using-api:True",
                "reset-session:True",
                "update-library",
                "recheck-like",
                "refresh-menu",
                "poll:5000",
                "begin-poll"
            }, calls);
        }

        [Fact]
        public void LateConnect_WithHiddenCard_UsesTheHiddenApiInterval()
        {
            var calls = new List<string>();

            TrayAppContext.ConnectionSyncPlan plan = TrayAppContext.ApplyConnectionSync(
                wasUsingApi: false, isConnected: true, reconnectRequired: false, needsReconnect: false,
                canManageLibrary: true, preferredSource: MetadataSource.Auto, cardVisible: false,
                effects: Recording(calls));

            Assert.Equal(10000, plan.PollIntervalMs);
            Assert.Contains("poll:10000", calls);
        }

        [Fact]
        public void LateConnect_WithLocalSourceSelected_RechecksLikeStateButStaysLocal()
        {
            var calls = new List<string>();

            TrayAppContext.ConnectionSyncPlan plan = TrayAppContext.ApplyConnectionSync(
                wasUsingApi: false, isConnected: true, reconnectRequired: false, needsReconnect: false,
                canManageLibrary: true, preferredSource: MetadataSource.Local, cardVisible: true,
                effects: Recording(calls));

            Assert.False(plan.UseApi);
            Assert.False(plan.ApiModeChanged);
            Assert.True(plan.RecheckLikeState);
            Assert.False(plan.ClearLikeState);
            Assert.Equal(1000, plan.PollIntervalMs);
            Assert.Equal(new[]
            {
                "update-library",
                "recheck-like",
                "refresh-menu",
                "poll:1000",
                "begin-poll"
            }, calls);
        }

        [Fact]
        public void Disconnect_FromApiMode_ResetsTheSessionAndClearsTheHeart()
        {
            var calls = new List<string>();

            TrayAppContext.ConnectionSyncPlan plan = TrayAppContext.ApplyConnectionSync(
                wasUsingApi: true, isConnected: false, reconnectRequired: false, needsReconnect: false,
                canManageLibrary: true, preferredSource: MetadataSource.Auto, cardVisible: true,
                effects: Recording(calls));

            Assert.False(plan.UseApi);
            Assert.True(plan.ApiModeChanged);
            Assert.False(plan.RecheckLikeState);
            Assert.True(plan.ClearLikeState);
            Assert.True(plan.ShowTrayConnect);
            Assert.Equal("Connect Spotify\u2026", plan.TrayConnectText);
            Assert.Equal(1000, plan.PollIntervalMs);
            Assert.Equal(new[]
            {
                "set-using-api:False",
                "reset-session:False",
                "update-library",
                "clear-like",
                "refresh-menu",
                "poll:1000",
                "begin-poll"
            }, calls);
        }

        [Fact]
        public void AuthFailure_FromApiMode_FallsBackToLocalAndOffersReconnect()
        {
            var calls = new List<string>();

            TrayAppContext.ConnectionSyncPlan plan = TrayAppContext.ApplyConnectionSync(
                wasUsingApi: true, isConnected: false, reconnectRequired: true, needsReconnect: false,
                canManageLibrary: true, preferredSource: MetadataSource.Auto, cardVisible: true,
                effects: Recording(calls));

            Assert.False(plan.UseApi);
            Assert.True(plan.ApiModeChanged);
            Assert.True(plan.ClearLikeState);
            Assert.False(plan.RecheckLikeState);
            Assert.True(plan.ShowTrayConnect);
            Assert.Equal("Reconnect Spotify\u2026", plan.TrayConnectText);
            Assert.Equal(1000, plan.PollIntervalMs);
            Assert.Equal(new[]
            {
                "set-using-api:False",
                "reset-session:False",
                "update-library",
                "clear-like",
                "refresh-menu",
                "poll:1000",
                "begin-poll"
            }, calls);
        }

        [Fact]
        public void AuthFailure_WhileLocalSourceSelected_KeepsLocalModeAndClearsTheHeart()
        {
            var calls = new List<string>();

            TrayAppContext.ConnectionSyncPlan plan = TrayAppContext.ApplyConnectionSync(
                wasUsingApi: false, isConnected: false, reconnectRequired: true, needsReconnect: false,
                canManageLibrary: true, preferredSource: MetadataSource.Local, cardVisible: true,
                effects: Recording(calls));

            Assert.False(plan.UseApi);
            Assert.False(plan.ApiModeChanged);
            Assert.True(plan.ClearLikeState);
            Assert.False(plan.RecheckLikeState);
            Assert.Equal("Reconnect Spotify\u2026", plan.TrayConnectText);
            Assert.Equal(1000, plan.PollIntervalMs);
            Assert.Equal(new[]
            {
                "update-library",
                "clear-like",
                "refresh-menu",
                "poll:1000",
                "begin-poll"
            }, calls);
        }

        [Fact]
        public void ScopeReconnect_KeepsTheConnectionButClearsTheUnavailableHeart()
        {
            var calls = new List<string>();

            TrayAppContext.ConnectionSyncPlan plan = TrayAppContext.ApplyConnectionSync(
                wasUsingApi: true, isConnected: true, reconnectRequired: false, needsReconnect: true,
                canManageLibrary: false, preferredSource: MetadataSource.Auto, cardVisible: true,
                effects: Recording(calls));

            Assert.True(plan.UseApi);
            Assert.False(plan.ApiModeChanged);
            Assert.False(plan.RecheckLikeState);
            Assert.True(plan.ClearLikeState);
            Assert.True(plan.ShowTrayConnect);
            Assert.Equal("Reconnect Spotify\u2026", plan.TrayConnectText);
            Assert.Equal(5000, plan.PollIntervalMs);
            Assert.Equal(new[]
            {
                "update-library",
                "clear-like",
                "refresh-menu",
                "poll:5000",
                "begin-poll"
            }, calls);
        }

        [Fact]
        public void ScopeRefreshGrantingLibrary_RechecksTheHeartWithoutResettingTheSession()
        {
            var calls = new List<string>();

            TrayAppContext.ConnectionSyncPlan plan = TrayAppContext.ApplyConnectionSync(
                wasUsingApi: true, isConnected: true, reconnectRequired: false, needsReconnect: false,
                canManageLibrary: true, preferredSource: MetadataSource.Auto, cardVisible: true,
                effects: Recording(calls));

            Assert.True(plan.UseApi);
            Assert.False(plan.ApiModeChanged);
            Assert.True(plan.RecheckLikeState);
            Assert.False(plan.ClearLikeState);
            Assert.False(plan.ShowTrayConnect);
            Assert.Equal(new[]
            {
                "update-library",
                "recheck-like",
                "refresh-menu",
                "poll:5000",
                "begin-poll"
            }, calls);
        }

        [Fact]
        public void Disconnect_WhileAlreadyLocal_DoesNotResetThePlaybackSession()
        {
            var calls = new List<string>();

            TrayAppContext.ConnectionSyncPlan plan = TrayAppContext.ApplyConnectionSync(
                wasUsingApi: false, isConnected: false, reconnectRequired: false, needsReconnect: false,
                canManageLibrary: false, preferredSource: MetadataSource.Local, cardVisible: true,
                effects: Recording(calls));

            Assert.False(plan.UseApi);
            Assert.False(plan.ApiModeChanged);
            Assert.True(plan.ClearLikeState);
            Assert.False(plan.RecheckLikeState);
            Assert.True(plan.ShowTrayConnect);
            Assert.Equal("Connect Spotify\u2026", plan.TrayConnectText);
            Assert.Equal(new[]
            {
                "update-library",
                "clear-like",
                "refresh-menu",
                "poll:1000",
                "begin-poll"
            }, calls);
        }

        [Theory]
        [InlineData(false, false, false, true, "Connect Spotify\u2026")]
        [InlineData(true, false, false, false, "Connect Spotify\u2026")]
        [InlineData(false, false, true, true, "Reconnect Spotify\u2026")]
        [InlineData(true, true, false, true, "Reconnect Spotify\u2026")]
        [InlineData(true, true, true, true, "Reconnect Spotify\u2026")]
        public void TrayConnectPrompt_ShowsForDisconnectedOrReconnectRequired(bool connected,
            bool reconnectRequired, bool needsReconnect, bool visible, string text)
        {
            Assert.Equal(visible,
                TrayAppContext.ShouldShowTrayConnectItem(connected, reconnectRequired, needsReconnect));
            Assert.Equal(text,
                TrayAppContext.TrayConnectItemText(reconnectRequired, needsReconnect));
        }

        [Theory]
        // GrantsScope("") keeps old empty-scope connections compatible, but SpotifyClient's
        // capability flags also require IsConnected; the pure like gate must still treat a
        // disconnected client (or a missing permission) as unreadable.
        [InlineData(false, true, false)]
        [InlineData(false, false, false)]
        [InlineData(true, false, false)]
        [InlineData(true, true, true)]
        public void CanReadLikeState_RequiresBothConnectedAndLibraryPermission(bool connected,
            bool canManageLibrary, bool expected)
        {
            Assert.Equal(expected, TrayAppContext.CanReadLikeState(connected, canManageLibrary));
        }

        [Fact]
        public void CardLibraryState_DisconnectedKeepsButtonsDisabledAndOffersConnect()
        {
            TrayAppContext.CardLibraryState state = TrayAppContext.PlanCardLibraryState(
                isConnected: false, reconnectRequired: false, canManageLibrary: true,
                canManagePlaylists: true);

            Assert.False(state.Connected);
            Assert.False(state.CanLike);
            Assert.False(state.CanManagePlaylists);
        }

        [Fact]
        public void CardLibraryState_AuthFailureOffersReconnectInsteadOfConnect()
        {
            TrayAppContext.CardLibraryState state = TrayAppContext.PlanCardLibraryState(
                isConnected: false, reconnectRequired: true, canManageLibrary: true,
                canManagePlaylists: true);

            // No permissions are granted while the card is told to show the reconnect prompt, so
            // both buttons stay disabled and their tooltips say "Reconnect Spotify in Settings".
            Assert.True(state.Connected);
            Assert.False(state.CanLike);
            Assert.False(state.CanManagePlaylists);
        }

        [Theory]
        [InlineData(true, false, true, true, true, true, true)]
        [InlineData(true, false, true, false, true, true, false)]
        [InlineData(true, false, false, true, true, false, true)]
        [InlineData(true, true, true, true, true, false, false)]
        public void CardLibraryState_ConnectedUsesTheGrantedScopes(bool isConnected,
            bool reconnectRequired, bool canManageLibrary, bool canManagePlaylists,
            bool expectedConnected, bool expectedCanLike, bool expectedCanManagePlaylists)
        {
            TrayAppContext.CardLibraryState state = TrayAppContext.PlanCardLibraryState(
                isConnected, reconnectRequired, canManageLibrary, canManagePlaylists);

            Assert.Equal(expectedConnected, state.Connected);
            Assert.Equal(expectedCanLike, state.CanLike);
            Assert.Equal(expectedCanManagePlaylists, state.CanManagePlaylists);
        }
    }
}
