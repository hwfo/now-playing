using System;
using Xunit;
using NowPlaying.Presentation.Tray;
using NowPlaying.Models;

namespace NowPlaying.Tests
{
    /// <summary>
    /// Covers refresh timing and race guards for the Liked Songs state machine using a fake clock.
    /// Spotify's library requests and the card's rendering are covered separately.
    /// </summary>
    public sealed class LikeStateTrackerTests
    {
        private static LikeTarget Target(string key = "api|Song", string id = "track-1",
            bool actionable = true, bool readable = true)
        {
            return new LikeTarget(key, id, actionable, readable);
        }

        private static TrayAppContext.LikeStateTracker NewTracker(string key = "api|Song",
            string id = "track-1", bool actionable = true, bool readable = true)
        {
            var tracker = new TrayAppContext.LikeStateTracker();
            tracker.SetTarget(Target(key, id, actionable, readable));
            return tracker;
        }

        [Theory]
        [InlineData(null, null, 0)] // unknown + failed/unknown read: only add
        [InlineData(null, false, 0)] // unknown + confirmed not saved: add
        [InlineData(null, true, 2)] // unknown + already saved: reflect saved, do not remove
        [InlineData(false, null, 0)]
        [InlineData(false, true, 2)]
        [InlineData(true, null, 1)]
        [InlineData(true, true, 1)]
        public void PlanLikeToggle_FirstClickOnUnknownNeverRemovesOrFlipsSaved(
            bool? displayedState, bool? existingSaved, int expectedMode)
        {
            Assert.Equal((LikeToggleMode)expectedMode,
                TrayAppContext.PlanLikeToggle(displayedState, existingSaved));
        }

        [Fact]
        public void BeginCheck_DoesNotCacheAnIdOrStateBeforeTheResultIsKnown()
        {
            TrayAppContext.LikeStateTracker tracker = NewTracker();

            LikeCheckTicket ticket = tracker.BeginCheck(false);

            Assert.NotNull(ticket);
            Assert.Equal("track-1", ticket.SpotifyId);
            Assert.Null(tracker.KnownSaved);
            Assert.Equal(string.Empty, tracker.KnownSpotifyId);
            Assert.True(tracker.CheckInFlight);
        }

        [Fact]
        public void InFlightCheck_IsNotDuplicatedByTheNextPoll()
        {
            var clock = new StubTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
            var tracker = new TrayAppContext.LikeStateTracker(clock);
            tracker.SetTarget(Target());
            LikeCheckTicket first = tracker.BeginCheck(false);
            Assert.NotNull(first);

            Assert.Null(tracker.BeginCheck(false));
            Assert.Equal(LikeCheckApply.Unknown, tracker.ApplyCheckResult(first, null));
            Assert.False(tracker.CheckInFlight);

            // A failed/null check must not suppress later checks.
            clock.Advance(TimeSpan.FromSeconds(2));
            LikeCheckTicket second = tracker.BeginCheck(false);
            Assert.NotNull(second);
            Assert.NotEqual(first.Generation, second.Generation);
        }

        [Fact]
        public void FailedChecks_BackOffUntilForcedOrTheTargetChanges()
        {
            var clock = new StubTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
            var tracker = new TrayAppContext.LikeStateTracker(clock);
            tracker.SetTarget(Target());
            tracker.ApplyCheckResult(tracker.BeginCheck(false), null);
            clock.Advance(TimeSpan.FromSeconds(2));
            tracker.ApplyCheckResult(tracker.BeginCheck(false), null);

            clock.Advance(TimeSpan.FromSeconds(3));
            Assert.Null(tracker.BeginCheck(false));
            clock.Advance(TimeSpan.FromSeconds(1));
            tracker.ApplyCheckResult(tracker.BeginCheck(false), null);

            Assert.Null(tracker.BeginCheck(false));
            tracker.ApplyCheckResult(tracker.BeginCheck(true), null);
            tracker.SetTarget(Target("api|Next", "track-2"));
            Assert.NotNull(tracker.BeginCheck(false));
        }

        [Fact]
        public void VisibleCard_RechecksLikedSongsAfterOneMinuteWithoutChangingTracks()
        {
            var clock = new StubTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
            var tracker = new TrayAppContext.LikeStateTracker(clock);
            tracker.SetTarget(Target());
            tracker.ApplyCheckResult(tracker.BeginCheck(false), false);

            clock.Advance(TimeSpan.FromSeconds(59));
            Assert.Null(tracker.BeginCheck(false, refreshKnown: true));

            clock.Advance(TimeSpan.FromSeconds(1));
            Assert.Null(tracker.BeginCheck(false));
            LikeCheckTicket refresh = Assert.IsType<LikeCheckTicket>(tracker.BeginCheck(false, refreshKnown: true));
            Assert.Null(tracker.BeginCheck(false, refreshKnown: true));
            Assert.Equal(LikeCheckApply.Known, tracker.ApplyCheckResult(refresh, true));
            Assert.True(tracker.KnownSaved);
        }

        [Fact]
        public void LocalLikeToggle_UsesTheTrackIdLearnedWhileResolving()
        {
            TrayAppContext.LikeStateTracker tracker = NewTracker("local|Song", string.Empty);
            LikeToggleTicket toggle = tracker.BeginToggle(null);

            tracker.SetTarget(Target("local|Song", "track-9"));

            Assert.False(tracker.BindToggleTrackId(toggle, "different-release"));
            Assert.True(tracker.BindToggleTrackId(toggle, "track-9"));
            Assert.True(tracker.CompleteToggle(toggle, accepted: true, add: true).Applied);
            Assert.Equal("track-9", tracker.KnownSpotifyId);
        }

        [Fact]
        public void KnownSpotifyId_IsOnlyCachedAfterAKnownCheckOrAcceptedToggle()
        {
            var clock = new StubTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
            var tracker = new TrayAppContext.LikeStateTracker(clock);
            tracker.SetTarget(Target());
            Assert.Equal(string.Empty, tracker.KnownSpotifyId);

            LikeCheckTicket check = tracker.BeginCheck(false);
            Assert.Equal(string.Empty, tracker.KnownSpotifyId);
            Assert.Equal(LikeCheckApply.Unknown, tracker.ApplyCheckResult(check, null));
            Assert.Equal(string.Empty, tracker.KnownSpotifyId);

            clock.Advance(TimeSpan.FromSeconds(2));
            LikeCheckTicket knownCheck = tracker.BeginCheck(false);
            Assert.Equal(LikeCheckApply.Known, tracker.ApplyCheckResult(knownCheck, true));
            Assert.Equal("track-1", tracker.KnownSpotifyId);

            tracker.InvalidateForResync();
            Assert.Equal(string.Empty, tracker.KnownSpotifyId);

            LikeToggleTicket rejected = tracker.BeginToggle(null);
            Assert.Equal(string.Empty, tracker.KnownSpotifyId);
            tracker.CompleteToggle(rejected, accepted: false, add: true);
            Assert.Equal(string.Empty, tracker.KnownSpotifyId);

            LikeToggleTicket accepted = tracker.BeginToggle(null);
            tracker.CompleteToggle(accepted, accepted: true, add: true);
            Assert.Equal("track-1", tracker.KnownSpotifyId);
        }

        [Fact]
        public void ForcedRefreshWithNullResult_ClearsKnownStateAndAllowsRecheck()
        {
            var clock = new StubTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
            var tracker = new TrayAppContext.LikeStateTracker(clock);
            tracker.SetTarget(Target());
            LikeCheckTicket initial = tracker.BeginCheck(false);
            Assert.Equal(LikeCheckApply.Known, tracker.ApplyCheckResult(initial, false));
            Assert.True(tracker.KnownSaved.HasValue && !tracker.KnownSaved.Value);
            Assert.Equal("track-1", tracker.KnownSpotifyId);

            LikeCheckTicket refresh = tracker.BeginCheck(true);
            Assert.NotNull(refresh);
            Assert.True(tracker.KnownSaved.HasValue); // retained until the refresh resolves

            Assert.Equal(LikeCheckApply.Unknown, tracker.ApplyCheckResult(refresh, null));
            Assert.Null(tracker.KnownSaved);
            Assert.Equal(string.Empty, tracker.KnownSpotifyId);

            clock.Advance(TimeSpan.FromSeconds(2));
            LikeCheckTicket recheck = tracker.BeginCheck(false);
            Assert.NotNull(recheck);
            Assert.Equal(LikeCheckApply.Known, tracker.ApplyCheckResult(recheck, true));
            Assert.True(tracker.KnownSaved.HasValue && tracker.KnownSaved.Value);
            Assert.Equal("track-1", tracker.KnownSpotifyId);
        }

        [Fact]
        public void StaleCheckAfterToggleCompletion_CannotRevertTheToggle()
        {
            TrayAppContext.LikeStateTracker tracker = NewTracker();
            LikeCheckTicket check = tracker.BeginCheck(false);
            Assert.NotNull(check);
            LikeToggleTicket toggle = tracker.BeginToggle(null);
            Assert.NotNull(toggle);
            LikeToggleOutcome outcome = tracker.CompleteToggle(toggle, accepted: true, add: true);
            Assert.True(outcome.Applied);
            Assert.True(tracker.KnownSaved.HasValue && tracker.KnownSaved.Value);
            Assert.Equal("track-1", tracker.KnownSpotifyId);

            // The pre-toggle check resolves after the toggle: it must not clear the heart/id.
            Assert.Equal(LikeCheckApply.Stale, tracker.ApplyCheckResult(check, false));
            Assert.True(tracker.KnownSaved.HasValue && tracker.KnownSaved.Value);
            Assert.Equal("track-1", tracker.KnownSpotifyId);
            Assert.False(tracker.PendingRecheck);
        }

        [Fact]
        public void StaleCheckWhileBusy_IsIgnoredAndQueuesOneRecheck()
        {
            TrayAppContext.LikeStateTracker tracker = NewTracker();
            LikeCheckTicket check = tracker.BeginCheck(false);
            LikeToggleTicket toggle = tracker.BeginToggle(null);

            Assert.Equal(LikeCheckApply.Stale, tracker.ApplyCheckResult(check, true));
            Assert.Null(tracker.KnownSaved);
            Assert.Equal(string.Empty, tracker.KnownSpotifyId);
            Assert.True(tracker.PendingRecheck);
            Assert.True(tracker.IsToggleCurrent(toggle));

            LikeToggleOutcome outcome = tracker.CompleteToggle(toggle, accepted: true, add: true);
            Assert.True(outcome.Applied);
            Assert.True(outcome.ShouldRecheck);
            Assert.True(tracker.PendingRecheck);
            Assert.True(tracker.KnownSaved.HasValue && tracker.KnownSaved.Value);

            LikeCheckTicket recheck = tracker.BeginCheck(false);
            Assert.NotNull(recheck);
            Assert.False(tracker.PendingRecheck);
            Assert.Equal(LikeCheckApply.Known, tracker.ApplyCheckResult(recheck, false));
            Assert.True(tracker.KnownSaved.HasValue && !tracker.KnownSaved.Value);
        }

        [Fact]
        public void RefreshWhileBusy_DoesNotInvalidateTheToggleAndRechecksOnceAfter()
        {
            TrayAppContext.LikeStateTracker tracker = NewTracker();
            LikeToggleTicket toggle = tracker.BeginToggle(null);
            long generation = tracker.Generation;

            // Opening the card/menu forces a refresh, but the in-flight toggle still owns this
            // target; the refresh is deferred instead of staling the toggle.
            Assert.Null(tracker.BeginCheck(true));
            Assert.Equal(generation, tracker.Generation);
            Assert.True(tracker.PendingRecheck);
            Assert.True(tracker.IsToggleCurrent(toggle));

            LikeToggleOutcome outcome = tracker.CompleteToggle(toggle, accepted: true, add: true);
            Assert.True(outcome.Applied);
            Assert.True(outcome.ShouldRecheck);
            Assert.True(tracker.PendingRecheck);

            LikeCheckTicket recheck = tracker.BeginCheck(false);
            Assert.NotNull(recheck);
            Assert.False(tracker.PendingRecheck);
            Assert.Equal(LikeCheckApply.Known, tracker.ApplyCheckResult(recheck, true));
            Assert.True(tracker.KnownSaved.HasValue && tracker.KnownSaved.Value);
        }

        [Fact]
        public void RefreshWhileBusy_WithKnownState_RechecksAfterARejectedToggle()
        {
            TrayAppContext.LikeStateTracker tracker = NewTracker();
            LikeCheckTicket initial = tracker.BeginCheck(false);
            Assert.Equal(LikeCheckApply.Known, tracker.ApplyCheckResult(initial, false));
            Assert.Equal("track-1", tracker.KnownSpotifyId);

            LikeToggleTicket toggle = tracker.BeginToggle(false);
            long generation = tracker.Generation;
            Assert.Null(tracker.BeginCheck(true));
            Assert.Equal(generation, tracker.Generation);
            Assert.True(tracker.PendingRecheck);

            LikeToggleOutcome outcome = tracker.CompleteToggle(toggle, accepted: false, add: true);
            Assert.False(outcome.Applied);
            Assert.False(outcome.Stale);
            Assert.True(outcome.ShouldRecheck);
            Assert.True(tracker.KnownSaved.HasValue && !tracker.KnownSaved.Value);
            Assert.Equal("track-1", tracker.KnownSpotifyId);

            LikeCheckTicket recheck = tracker.BeginCheck(false);
            Assert.NotNull(recheck);
            Assert.False(tracker.PendingRecheck);
            Assert.Equal(LikeCheckApply.Known, tracker.ApplyCheckResult(recheck, true));
            Assert.True(tracker.KnownSaved.HasValue && tracker.KnownSaved.Value);
        }

        [Fact]
        public void ToggleSuccessAfterTrackChange_DoesNotWriteTheNewTrack()
        {
            TrayAppContext.LikeStateTracker tracker = NewTracker();
            LikeToggleTicket toggle = tracker.BeginToggle(null);
            Assert.NotNull(toggle);

            Assert.True(tracker.SetTarget(Target("api|Other", "track-2")));
            Assert.True(tracker.Busy);
            Assert.Null(tracker.KnownSaved);
            Assert.Equal(string.Empty, tracker.KnownSpotifyId);
            Assert.True(tracker.PendingRecheck);
            Assert.Null(tracker.BeginCheck(false));

            LikeToggleOutcome outcome = tracker.CompleteToggle(toggle, accepted: true, add: true);
            Assert.False(outcome.Applied);
            Assert.True(outcome.Stale);
            Assert.True(outcome.ShouldRecheck);
            Assert.False(tracker.Busy);
            Assert.Null(tracker.KnownSaved);
            Assert.Equal(string.Empty, tracker.KnownSpotifyId);

            LikeCheckTicket recheck = tracker.BeginCheck(false);
            Assert.NotNull(recheck);
            Assert.Equal("track-2", recheck.SpotifyId);
            Assert.Equal(LikeCheckApply.Known, tracker.ApplyCheckResult(recheck, true));
            Assert.True(tracker.KnownSaved.HasValue && tracker.KnownSaved.Value);
            Assert.Equal("track-2", tracker.KnownSpotifyId);
        }

        [Fact]
        public void ToggleRejected_WithUnknownState_QueuesOneRecheck()
        {
            TrayAppContext.LikeStateTracker tracker = NewTracker();
            LikeToggleTicket toggle = tracker.BeginToggle(null);

            LikeToggleOutcome outcome = tracker.CompleteToggle(toggle, accepted: false, add: true);

            Assert.False(outcome.Applied);
            Assert.False(outcome.Stale);
            Assert.True(outcome.ShouldRecheck);
            Assert.Null(tracker.KnownSaved);
            Assert.Equal(string.Empty, tracker.KnownSpotifyId);
            Assert.True(tracker.PendingRecheck);

            LikeCheckTicket recheck = tracker.BeginCheck(false);
            Assert.NotNull(recheck);
            Assert.Equal(LikeCheckApply.Known, tracker.ApplyCheckResult(recheck, true));
            Assert.True(tracker.KnownSaved.HasValue && tracker.KnownSaved.Value);
        }

        [Fact]
        public void ToggleRejected_WithKnownState_KeepsTheKnownHeartWithoutRecheck()
        {
            TrayAppContext.LikeStateTracker tracker = NewTracker();
            LikeCheckTicket initial = tracker.BeginCheck(false);
            Assert.Equal(LikeCheckApply.Known, tracker.ApplyCheckResult(initial, false));
            Assert.Equal("track-1", tracker.KnownSpotifyId);

            LikeToggleTicket toggle = tracker.BeginToggle(false);
            LikeToggleOutcome outcome = tracker.CompleteToggle(toggle, accepted: false, add: true);

            Assert.False(outcome.Applied);
            Assert.False(outcome.Stale);
            Assert.False(outcome.ShouldRecheck);
            Assert.True(tracker.KnownSaved.HasValue && !tracker.KnownSaved.Value);
            Assert.Equal("track-1", tracker.KnownSpotifyId);
            Assert.False(tracker.PendingRecheck);
            Assert.Null(tracker.BeginCheck(false));
        }

        [Fact]
        public void TrackChange_ClearsKnownStateAndRejectsTheOldCheck()
        {
            TrayAppContext.LikeStateTracker tracker = NewTracker();
            LikeCheckTicket oldCheck = tracker.BeginCheck(false);

            Assert.True(tracker.SetTarget(Target("api|B", "track-2")));
            Assert.True(tracker.Generation > oldCheck.Generation);
            Assert.Equal(LikeCheckApply.Stale, tracker.ApplyCheckResult(oldCheck, true));
            Assert.Null(tracker.KnownSaved);
            Assert.Equal(string.Empty, tracker.KnownSpotifyId);
            Assert.False(tracker.PendingRecheck);

            LikeCheckTicket newCheck = tracker.BeginCheck(false);
            Assert.NotNull(newCheck);
            Assert.Equal("track-2", newCheck.SpotifyId);
            Assert.Equal(LikeCheckApply.Known, tracker.ApplyCheckResult(newCheck, true));
            Assert.Equal("track-2", tracker.KnownSpotifyId);
        }

        [Fact]
        public void SourceAndIdChanges_BumpGenerationAndRejectStaleChecks()
        {
            TrayAppContext.LikeStateTracker tracker = NewTracker();
            LikeCheckTicket initial = tracker.BeginCheck(false);
            Assert.Equal(LikeCheckApply.Known, tracker.ApplyCheckResult(initial, true));
            long knownGeneration = tracker.Generation;

            // Same key text, different Spotify id (for example a local track that resolves).
            Assert.True(tracker.SetTarget(Target("api|Song", "track-2")));
            Assert.True(tracker.Generation > knownGeneration);
            Assert.Null(tracker.KnownSaved);
            Assert.Equal(string.Empty, tracker.KnownSpotifyId);

            LikeCheckTicket check = tracker.BeginCheck(false);
            // Same id, different source: the key includes the source, so this is a new target.
            Assert.True(tracker.SetTarget(Target("local|Song", "track-2")));
            Assert.True(tracker.Generation > check.Generation);
            Assert.Equal(LikeCheckApply.Stale, tracker.ApplyCheckResult(check, false));
            Assert.Null(tracker.KnownSaved);
            Assert.Equal(string.Empty, tracker.KnownSpotifyId);
        }

        [Fact]
        public void SameTarget_PreservesKnownStateAndGeneration()
        {
            TrayAppContext.LikeStateTracker tracker = NewTracker();
            LikeCheckTicket check = tracker.BeginCheck(false);
            Assert.Equal(LikeCheckApply.Known, tracker.ApplyCheckResult(check, true));
            long generation = tracker.Generation;

            Assert.False(tracker.SetTarget(Target()));
            Assert.Equal(generation, tracker.Generation);
            Assert.True(tracker.KnownSaved.HasValue && tracker.KnownSaved.Value);
            Assert.Equal("track-1", tracker.KnownSpotifyId);
            Assert.Null(tracker.BeginCheck(false));
        }

        [Fact]
        public void UnreadableOrNonActionableTarget_ClearsStateAndRefusesChecksAndToggles()
        {
            TrayAppContext.LikeStateTracker tracker = NewTracker();
            LikeCheckTicket check = tracker.BeginCheck(false);
            Assert.Equal(LikeCheckApply.Known, tracker.ApplyCheckResult(check, true));
            Assert.Equal("track-1", tracker.KnownSpotifyId);

            Assert.True(tracker.SetTarget(Target(readable: false)));
            Assert.Null(tracker.KnownSaved);
            Assert.Equal(string.Empty, tracker.KnownSpotifyId);
            Assert.Null(tracker.BeginCheck(false));
            Assert.Null(tracker.BeginToggle(null));
            Assert.False(tracker.Busy);

            Assert.True(tracker.SetTarget(Target("api|Episode", string.Empty, actionable: false, readable: true)));
            Assert.Null(tracker.BeginCheck(false));
            Assert.Null(tracker.BeginToggle(null));
            Assert.False(tracker.Busy);
        }

        [Fact]
        public void LocalUnresolvedTrack_CanToggleAndBindsTheResolvedId()
        {
            TrayAppContext.LikeStateTracker tracker = NewTracker("local|Song", string.Empty);
            Assert.Null(tracker.BeginCheck(false));

            LikeToggleTicket toggle = tracker.BeginToggle(null);
            Assert.NotNull(toggle);
            Assert.Equal(string.Empty, toggle.SpotifyId);
            Assert.Equal(string.Empty, tracker.KnownSpotifyId);

            Assert.True(tracker.BindToggleTrackId(toggle, "track-9"));
            Assert.Equal("track-9", tracker.SpotifyId);
            Assert.Equal("track-9", toggle.SpotifyId);
            Assert.True(tracker.IsToggleCurrent(toggle));

            LikeToggleOutcome outcome = tracker.CompleteToggle(toggle, accepted: true, add: true);
            Assert.True(outcome.Applied);
            Assert.True(tracker.KnownSaved.HasValue && tracker.KnownSaved.Value);
            Assert.Equal("track-9", tracker.KnownSpotifyId);
        }

        [Fact]
        public void DifferentResolvedId_InvalidatesTheInFlightToggle()
        {
            TrayAppContext.LikeStateTracker tracker = NewTracker("local|Song", "track-1");
            LikeToggleTicket toggle = tracker.BeginToggle(null);

            Assert.True(tracker.SetTarget(Target("local|Song", "track-9")));
            Assert.True(tracker.Busy);
            Assert.False(tracker.BindToggleTrackId(toggle, "track-9"));
            Assert.False(tracker.IsToggleCurrent(toggle));

            LikeToggleOutcome outcome = tracker.CompleteToggle(toggle, accepted: true, add: true);
            Assert.False(outcome.Applied);
            Assert.True(outcome.Stale);
            Assert.True(outcome.ShouldRecheck);
            Assert.False(tracker.Busy);
            Assert.Null(tracker.KnownSaved);
            Assert.Equal(string.Empty, tracker.KnownSpotifyId);

            LikeCheckTicket recheck = tracker.BeginCheck(false);
            Assert.NotNull(recheck);
            Assert.Equal("track-9", recheck.SpotifyId);
        }

        [Fact]
        public void BindToggleTrackId_RejectsADifferentResolvedId()
        {
            TrayAppContext.LikeStateTracker tracker = NewTracker();
            LikeToggleTicket toggle = tracker.BeginToggle(null);

            Assert.False(tracker.BindToggleTrackId(toggle, "track-2"));
            Assert.Equal("track-1", tracker.SpotifyId);
            Assert.True(tracker.IsToggleCurrent(toggle));

            LikeToggleOutcome outcome = tracker.CompleteToggle(toggle, accepted: true, add: true);
            Assert.True(outcome.Applied);
            Assert.Equal("track-1", tracker.KnownSpotifyId);
        }

        [Fact]
        public void ConnectionResync_InvalidatesInFlightChecksAndClearsKnownState()
        {
            TrayAppContext.LikeStateTracker tracker = NewTracker();
            LikeCheckTicket knownCheck = tracker.BeginCheck(false);
            Assert.Equal(LikeCheckApply.Known, tracker.ApplyCheckResult(knownCheck, true));
            Assert.Equal("track-1", tracker.KnownSpotifyId);

            tracker.InvalidateForResync();

            Assert.Null(tracker.KnownSaved);
            Assert.Equal(string.Empty, tracker.KnownSpotifyId);
            Assert.False(tracker.Busy);

            LikeCheckTicket check = tracker.BeginCheck(false);
            Assert.NotNull(check);
            tracker.InvalidateForResync();
            Assert.Equal(LikeCheckApply.Stale, tracker.ApplyCheckResult(check, true));
            Assert.Null(tracker.KnownSaved);
            Assert.Equal(string.Empty, tracker.KnownSpotifyId);
        }

        [Fact]
        public void ConnectionResyncWhileBusy_StalesTheToggleAndRechecksAfterCompletion()
        {
            TrayAppContext.LikeStateTracker tracker = NewTracker();
            LikeToggleTicket toggle = tracker.BeginToggle(null);

            tracker.InvalidateForResync();

            Assert.True(tracker.Busy);
            Assert.Null(tracker.KnownSaved);
            Assert.Equal(string.Empty, tracker.KnownSpotifyId);
            Assert.False(tracker.IsToggleCurrent(toggle));

            LikeToggleOutcome outcome = tracker.CompleteToggle(toggle, accepted: true, add: true);
            Assert.False(outcome.Applied);
            Assert.True(outcome.Stale);
            Assert.False(tracker.Busy);
            Assert.True(outcome.ShouldRecheck);
            Assert.True(tracker.PendingRecheck);
            Assert.Null(tracker.KnownSaved);
            Assert.Equal(string.Empty, tracker.KnownSpotifyId);

            LikeCheckTicket recheck = tracker.BeginCheck(false);
            Assert.NotNull(recheck);
        }

        [Fact]
        public void ReadableChangeWhileBusy_StalesTheToggleWithoutARecheck()
        {
            TrayAppContext.LikeStateTracker tracker = NewTracker();
            LikeToggleTicket toggle = tracker.BeginToggle(null);

            Assert.True(tracker.SetTarget(Target(readable: false)));
            Assert.True(tracker.Busy);
            Assert.False(tracker.IsToggleCurrent(toggle));

            LikeToggleOutcome outcome = tracker.CompleteToggle(toggle, accepted: true, add: true);
            Assert.False(outcome.Applied);
            Assert.True(outcome.Stale);
            Assert.False(outcome.ShouldRecheck);
            Assert.False(tracker.Busy);
            Assert.False(tracker.PendingRecheck);
            Assert.Null(tracker.KnownSaved);
            Assert.Equal(string.Empty, tracker.KnownSpotifyId);
        }

        [Fact]
        public void ForcedRefresh_SupersedesAnInFlightCheck()
        {
            TrayAppContext.LikeStateTracker tracker = NewTracker();
            LikeCheckTicket first = tracker.BeginCheck(false);
            LikeCheckTicket second = tracker.BeginCheck(true);

            Assert.NotNull(second);
            Assert.True(second.Generation > first.Generation);
            Assert.Equal(LikeCheckApply.Stale, tracker.ApplyCheckResult(first, true));
            Assert.Null(tracker.KnownSaved);
            Assert.Equal(LikeCheckApply.Known, tracker.ApplyCheckResult(second, false));
            Assert.True(tracker.KnownSaved.HasValue && !tracker.KnownSaved.Value);
            Assert.Equal("track-1", tracker.KnownSpotifyId);
        }

        [Fact]
        public void ToggleStartAndCompletion_BumpTheGeneration()
        {
            TrayAppContext.LikeStateTracker tracker = NewTracker();
            long initial = tracker.Generation;
            LikeCheckTicket check = tracker.BeginCheck(false);
            long afterCheckStart = tracker.Generation;
            Assert.True(afterCheckStart > initial);

            LikeToggleTicket toggle = tracker.BeginToggle(null);
            long afterToggleStart = tracker.Generation;
            Assert.True(afterToggleStart > afterCheckStart);
            Assert.Equal(afterToggleStart, toggle.Generation);

            tracker.CompleteToggle(toggle, accepted: true, add: true);
            Assert.True(tracker.Generation > afterToggleStart);
            Assert.Equal(LikeCheckApply.Stale, tracker.ApplyCheckResult(check, true));
        }

        [Fact]
        public void ToggleFromKnownState_KeepsTheKnownIdWhileBusy()
        {
            TrayAppContext.LikeStateTracker tracker = NewTracker();
            LikeCheckTicket check = tracker.BeginCheck(false);
            Assert.Equal(LikeCheckApply.Known, tracker.ApplyCheckResult(check, true));

            LikeToggleTicket toggle = tracker.BeginToggle(true);
            Assert.NotNull(toggle);
            Assert.True(tracker.KnownSaved.HasValue && tracker.KnownSaved.Value);
            Assert.Equal("track-1", tracker.KnownSpotifyId);
            Assert.True(tracker.Busy);
        }
    }
}
