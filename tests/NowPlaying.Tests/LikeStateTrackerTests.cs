using System;
using Xunit;

namespace NowPlaying.Tests
{
    /// <summary>
    /// Pure race tests for task 016. TrayAppContext owns the real tray/UI and API clients, so the
    /// generation-guarded like state machine (<see cref="TrayAppContext.LikeStateTracker"/>) and
    /// the first-click add/remove decision are exercised directly. No Spotify, UI, desktop,
    /// registry or real settings file is involved.
    /// </summary>
    public sealed class LikeStateTrackerTests
    {
        private static TrayAppContext.LikeTarget Target(string key = "api|Song", string id = "track-1",
            bool actionable = true, bool readable = true)
        {
            return new TrayAppContext.LikeTarget(key, id, actionable, readable);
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
        [InlineData(false, true, 0)]
        [InlineData(true, null, 1)]
        [InlineData(true, true, 1)]
        public void PlanLikeToggle_FirstClickOnUnknownNeverRemovesOrFlipsSaved(
            bool? displayedState, bool? existingSaved, int expectedMode)
        {
            Assert.Equal((TrayAppContext.LikeToggleMode)expectedMode,
                TrayAppContext.PlanLikeToggle(displayedState, existingSaved));
        }

        [Fact]
        public void BeginCheck_DoesNotCacheAnIdOrStateBeforeTheResultIsKnown()
        {
            TrayAppContext.LikeStateTracker tracker = NewTracker();

            TrayAppContext.LikeCheckTicket ticket = tracker.BeginCheck(false);

            Assert.NotNull(ticket);
            Assert.Equal("track-1", ticket.SpotifyId);
            Assert.Null(tracker.KnownSaved);
            Assert.Equal(string.Empty, tracker.KnownSpotifyId);
            Assert.True(tracker.CheckInFlight);
        }

        [Fact]
        public void InFlightCheck_IsNotDuplicatedByTheNextPoll()
        {
            TrayAppContext.LikeStateTracker tracker = NewTracker();
            TrayAppContext.LikeCheckTicket first = tracker.BeginCheck(false);
            Assert.NotNull(first);

            Assert.Null(tracker.BeginCheck(false));
            Assert.Equal(TrayAppContext.LikeCheckApply.Unknown, tracker.ApplyCheckResult(first, null));
            Assert.False(tracker.CheckInFlight);

            // A failed/null check must not suppress the next check.
            TrayAppContext.LikeCheckTicket second = tracker.BeginCheck(false);
            Assert.NotNull(second);
            Assert.NotEqual(first.Generation, second.Generation);
        }

        [Fact]
        public void KnownSpotifyId_IsOnlyCachedAfterAKnownCheckOrAcceptedToggle()
        {
            TrayAppContext.LikeStateTracker tracker = NewTracker();
            Assert.Equal(string.Empty, tracker.KnownSpotifyId);

            TrayAppContext.LikeCheckTicket check = tracker.BeginCheck(false);
            Assert.Equal(string.Empty, tracker.KnownSpotifyId);
            Assert.Equal(TrayAppContext.LikeCheckApply.Unknown, tracker.ApplyCheckResult(check, null));
            Assert.Equal(string.Empty, tracker.KnownSpotifyId);

            TrayAppContext.LikeCheckTicket knownCheck = tracker.BeginCheck(false);
            Assert.Equal(TrayAppContext.LikeCheckApply.Known, tracker.ApplyCheckResult(knownCheck, true));
            Assert.Equal("track-1", tracker.KnownSpotifyId);

            tracker.InvalidateForResync();
            Assert.Equal(string.Empty, tracker.KnownSpotifyId);

            TrayAppContext.LikeToggleTicket rejected = tracker.BeginToggle(null);
            Assert.Equal(string.Empty, tracker.KnownSpotifyId);
            tracker.CompleteToggle(rejected, accepted: false, add: true);
            Assert.Equal(string.Empty, tracker.KnownSpotifyId);

            TrayAppContext.LikeToggleTicket accepted = tracker.BeginToggle(null);
            tracker.CompleteToggle(accepted, accepted: true, add: true);
            Assert.Equal("track-1", tracker.KnownSpotifyId);
        }

        [Fact]
        public void NullCheck_LeavesStateUnknownAndAllowsASuccessfulRecheck()
        {
            TrayAppContext.LikeStateTracker tracker = NewTracker();
            TrayAppContext.LikeCheckTicket first = tracker.BeginCheck(false);

            Assert.Equal(TrayAppContext.LikeCheckApply.Unknown, tracker.ApplyCheckResult(first, null));
            Assert.Null(tracker.KnownSaved);
            Assert.Equal(string.Empty, tracker.KnownSpotifyId);

            TrayAppContext.LikeCheckTicket second = tracker.BeginCheck(false);
            Assert.NotNull(second);
            Assert.Equal(TrayAppContext.LikeCheckApply.Known, tracker.ApplyCheckResult(second, true));
            Assert.True(tracker.KnownSaved.HasValue && tracker.KnownSaved.Value);
            Assert.Equal("track-1", tracker.KnownSpotifyId);
        }

        [Fact]
        public void ForcedRefreshWithNullResult_ClearsKnownStateAndAllowsRecheck()
        {
            TrayAppContext.LikeStateTracker tracker = NewTracker();
            TrayAppContext.LikeCheckTicket initial = tracker.BeginCheck(false);
            Assert.Equal(TrayAppContext.LikeCheckApply.Known, tracker.ApplyCheckResult(initial, false));
            Assert.True(tracker.KnownSaved.HasValue && !tracker.KnownSaved.Value);
            Assert.Equal("track-1", tracker.KnownSpotifyId);

            TrayAppContext.LikeCheckTicket refresh = tracker.BeginCheck(true);
            Assert.NotNull(refresh);
            Assert.True(tracker.KnownSaved.HasValue); // retained until the refresh resolves

            Assert.Equal(TrayAppContext.LikeCheckApply.Unknown, tracker.ApplyCheckResult(refresh, null));
            Assert.Null(tracker.KnownSaved);
            Assert.Equal(string.Empty, tracker.KnownSpotifyId);

            TrayAppContext.LikeCheckTicket recheck = tracker.BeginCheck(false);
            Assert.NotNull(recheck);
            Assert.Equal(TrayAppContext.LikeCheckApply.Known, tracker.ApplyCheckResult(recheck, true));
            Assert.True(tracker.KnownSaved.HasValue && tracker.KnownSaved.Value);
            Assert.Equal("track-1", tracker.KnownSpotifyId);
        }

        [Fact]
        public void StaleCheckAfterToggleCompletion_CannotRevertTheToggle()
        {
            TrayAppContext.LikeStateTracker tracker = NewTracker();
            TrayAppContext.LikeCheckTicket check = tracker.BeginCheck(false);
            Assert.NotNull(check);
            TrayAppContext.LikeToggleTicket toggle = tracker.BeginToggle(null);
            Assert.NotNull(toggle);
            TrayAppContext.LikeToggleOutcome outcome = tracker.CompleteToggle(toggle, accepted: true, add: true);
            Assert.True(outcome.Applied);
            Assert.True(tracker.KnownSaved.HasValue && tracker.KnownSaved.Value);
            Assert.Equal("track-1", tracker.KnownSpotifyId);

            // The pre-toggle check resolves after the toggle: it must not clear the heart/id.
            Assert.Equal(TrayAppContext.LikeCheckApply.Stale, tracker.ApplyCheckResult(check, false));
            Assert.True(tracker.KnownSaved.HasValue && tracker.KnownSaved.Value);
            Assert.Equal("track-1", tracker.KnownSpotifyId);
            Assert.False(tracker.PendingRecheck);
        }

        [Fact]
        public void StaleCheckWhileBusy_IsIgnoredAndQueuesOneRecheck()
        {
            TrayAppContext.LikeStateTracker tracker = NewTracker();
            TrayAppContext.LikeCheckTicket check = tracker.BeginCheck(false);
            TrayAppContext.LikeToggleTicket toggle = tracker.BeginToggle(null);

            Assert.Equal(TrayAppContext.LikeCheckApply.Stale, tracker.ApplyCheckResult(check, true));
            Assert.Null(tracker.KnownSaved);
            Assert.Equal(string.Empty, tracker.KnownSpotifyId);
            Assert.True(tracker.PendingRecheck);
            Assert.True(tracker.IsToggleCurrent(toggle));

            TrayAppContext.LikeToggleOutcome outcome = tracker.CompleteToggle(toggle, accepted: true, add: true);
            Assert.True(outcome.Applied);
            Assert.True(outcome.ShouldRecheck);
            Assert.True(tracker.PendingRecheck);
            Assert.True(tracker.KnownSaved.HasValue && tracker.KnownSaved.Value);

            TrayAppContext.LikeCheckTicket recheck = tracker.BeginCheck(false);
            Assert.NotNull(recheck);
            Assert.False(tracker.PendingRecheck);
            Assert.Equal(TrayAppContext.LikeCheckApply.Known, tracker.ApplyCheckResult(recheck, false));
            Assert.True(tracker.KnownSaved.HasValue && !tracker.KnownSaved.Value);
        }

        [Fact]
        public void RefreshWhileBusy_DoesNotInvalidateTheToggleAndRechecksOnceAfter()
        {
            TrayAppContext.LikeStateTracker tracker = NewTracker();
            TrayAppContext.LikeToggleTicket toggle = tracker.BeginToggle(null);
            long generation = tracker.Generation;

            // Opening the card/menu forces a refresh, but the in-flight toggle still owns this
            // target; the refresh is deferred instead of staling the toggle.
            Assert.Null(tracker.BeginCheck(true));
            Assert.Equal(generation, tracker.Generation);
            Assert.True(tracker.PendingRecheck);
            Assert.True(tracker.IsToggleCurrent(toggle));

            TrayAppContext.LikeToggleOutcome outcome = tracker.CompleteToggle(toggle, accepted: true, add: true);
            Assert.True(outcome.Applied);
            Assert.True(outcome.ShouldRecheck);
            Assert.True(tracker.PendingRecheck);

            TrayAppContext.LikeCheckTicket recheck = tracker.BeginCheck(false);
            Assert.NotNull(recheck);
            Assert.False(tracker.PendingRecheck);
            Assert.Equal(TrayAppContext.LikeCheckApply.Known, tracker.ApplyCheckResult(recheck, true));
            Assert.True(tracker.KnownSaved.HasValue && tracker.KnownSaved.Value);
        }

        [Fact]
        public void RefreshWhileBusy_WithKnownState_RechecksAfterARejectedToggle()
        {
            TrayAppContext.LikeStateTracker tracker = NewTracker();
            TrayAppContext.LikeCheckTicket initial = tracker.BeginCheck(false);
            Assert.Equal(TrayAppContext.LikeCheckApply.Known, tracker.ApplyCheckResult(initial, false));
            Assert.Equal("track-1", tracker.KnownSpotifyId);

            TrayAppContext.LikeToggleTicket toggle = tracker.BeginToggle(false);
            long generation = tracker.Generation;
            Assert.Null(tracker.BeginCheck(true));
            Assert.Equal(generation, tracker.Generation);
            Assert.True(tracker.PendingRecheck);

            TrayAppContext.LikeToggleOutcome outcome = tracker.CompleteToggle(toggle, accepted: false, add: true);
            Assert.False(outcome.Applied);
            Assert.False(outcome.Stale);
            Assert.True(outcome.ShouldRecheck);
            Assert.True(tracker.KnownSaved.HasValue && !tracker.KnownSaved.Value);
            Assert.Equal("track-1", tracker.KnownSpotifyId);

            TrayAppContext.LikeCheckTicket recheck = tracker.BeginCheck(false);
            Assert.NotNull(recheck);
            Assert.False(tracker.PendingRecheck);
            Assert.Equal(TrayAppContext.LikeCheckApply.Known, tracker.ApplyCheckResult(recheck, true));
            Assert.True(tracker.KnownSaved.HasValue && tracker.KnownSaved.Value);
        }

        [Fact]
        public void ToggleSuccessAfterTrackChange_DoesNotWriteTheNewTrack()
        {
            TrayAppContext.LikeStateTracker tracker = NewTracker();
            TrayAppContext.LikeToggleTicket toggle = tracker.BeginToggle(null);
            Assert.NotNull(toggle);

            Assert.True(tracker.SetTarget(Target("api|Other", "track-2")));
            Assert.True(tracker.Busy);
            Assert.Null(tracker.KnownSaved);
            Assert.Equal(string.Empty, tracker.KnownSpotifyId);
            Assert.True(tracker.PendingRecheck);
            Assert.Null(tracker.BeginCheck(false));

            TrayAppContext.LikeToggleOutcome outcome = tracker.CompleteToggle(toggle, accepted: true, add: true);
            Assert.False(outcome.Applied);
            Assert.True(outcome.Stale);
            Assert.True(outcome.ShouldRecheck);
            Assert.False(tracker.Busy);
            Assert.Null(tracker.KnownSaved);
            Assert.Equal(string.Empty, tracker.KnownSpotifyId);

            TrayAppContext.LikeCheckTicket recheck = tracker.BeginCheck(false);
            Assert.NotNull(recheck);
            Assert.Equal("track-2", recheck.SpotifyId);
            Assert.Equal(TrayAppContext.LikeCheckApply.Known, tracker.ApplyCheckResult(recheck, true));
            Assert.True(tracker.KnownSaved.HasValue && tracker.KnownSaved.Value);
            Assert.Equal("track-2", tracker.KnownSpotifyId);
        }

        [Fact]
        public void ToggleRejected_WithUnknownState_QueuesOneRecheck()
        {
            TrayAppContext.LikeStateTracker tracker = NewTracker();
            TrayAppContext.LikeToggleTicket toggle = tracker.BeginToggle(null);

            TrayAppContext.LikeToggleOutcome outcome = tracker.CompleteToggle(toggle, accepted: false, add: true);

            Assert.False(outcome.Applied);
            Assert.False(outcome.Stale);
            Assert.True(outcome.ShouldRecheck);
            Assert.Null(tracker.KnownSaved);
            Assert.Equal(string.Empty, tracker.KnownSpotifyId);
            Assert.True(tracker.PendingRecheck);

            TrayAppContext.LikeCheckTicket recheck = tracker.BeginCheck(false);
            Assert.NotNull(recheck);
            Assert.Equal(TrayAppContext.LikeCheckApply.Known, tracker.ApplyCheckResult(recheck, true));
            Assert.True(tracker.KnownSaved.HasValue && tracker.KnownSaved.Value);
        }

        [Fact]
        public void ToggleRejected_WithKnownState_KeepsTheKnownHeartWithoutRecheck()
        {
            TrayAppContext.LikeStateTracker tracker = NewTracker();
            TrayAppContext.LikeCheckTicket initial = tracker.BeginCheck(false);
            Assert.Equal(TrayAppContext.LikeCheckApply.Known, tracker.ApplyCheckResult(initial, false));
            Assert.Equal("track-1", tracker.KnownSpotifyId);

            TrayAppContext.LikeToggleTicket toggle = tracker.BeginToggle(false);
            TrayAppContext.LikeToggleOutcome outcome = tracker.CompleteToggle(toggle, accepted: false, add: true);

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
            TrayAppContext.LikeCheckTicket oldCheck = tracker.BeginCheck(false);

            Assert.True(tracker.SetTarget(Target("api|B", "track-2")));
            Assert.True(tracker.Generation > oldCheck.Generation);
            Assert.Equal(TrayAppContext.LikeCheckApply.Stale, tracker.ApplyCheckResult(oldCheck, true));
            Assert.Null(tracker.KnownSaved);
            Assert.Equal(string.Empty, tracker.KnownSpotifyId);
            Assert.False(tracker.PendingRecheck);

            TrayAppContext.LikeCheckTicket newCheck = tracker.BeginCheck(false);
            Assert.NotNull(newCheck);
            Assert.Equal("track-2", newCheck.SpotifyId);
            Assert.Equal(TrayAppContext.LikeCheckApply.Known, tracker.ApplyCheckResult(newCheck, true));
            Assert.Equal("track-2", tracker.KnownSpotifyId);
        }

        [Fact]
        public void SourceAndIdChanges_BumpGenerationAndRejectStaleChecks()
        {
            TrayAppContext.LikeStateTracker tracker = NewTracker();
            TrayAppContext.LikeCheckTicket initial = tracker.BeginCheck(false);
            Assert.Equal(TrayAppContext.LikeCheckApply.Known, tracker.ApplyCheckResult(initial, true));
            long knownGeneration = tracker.Generation;

            // Same key text, different Spotify id (for example a local track that resolves).
            Assert.True(tracker.SetTarget(Target("api|Song", "track-2")));
            Assert.True(tracker.Generation > knownGeneration);
            Assert.Null(tracker.KnownSaved);
            Assert.Equal(string.Empty, tracker.KnownSpotifyId);

            TrayAppContext.LikeCheckTicket check = tracker.BeginCheck(false);
            // Same id, different source: the key includes the source, so this is a new target.
            Assert.True(tracker.SetTarget(Target("local|Song", "track-2")));
            Assert.True(tracker.Generation > check.Generation);
            Assert.Equal(TrayAppContext.LikeCheckApply.Stale, tracker.ApplyCheckResult(check, false));
            Assert.Null(tracker.KnownSaved);
            Assert.Equal(string.Empty, tracker.KnownSpotifyId);
        }

        [Fact]
        public void SameTarget_PreservesKnownStateAndGeneration()
        {
            TrayAppContext.LikeStateTracker tracker = NewTracker();
            TrayAppContext.LikeCheckTicket check = tracker.BeginCheck(false);
            Assert.Equal(TrayAppContext.LikeCheckApply.Known, tracker.ApplyCheckResult(check, true));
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
            TrayAppContext.LikeCheckTicket check = tracker.BeginCheck(false);
            Assert.Equal(TrayAppContext.LikeCheckApply.Known, tracker.ApplyCheckResult(check, true));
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

            TrayAppContext.LikeToggleTicket toggle = tracker.BeginToggle(null);
            Assert.NotNull(toggle);
            Assert.Equal(string.Empty, toggle.SpotifyId);
            Assert.Equal(string.Empty, tracker.KnownSpotifyId);

            Assert.True(tracker.BindToggleTrackId(toggle, "track-9"));
            Assert.Equal("track-9", tracker.SpotifyId);
            Assert.Equal("track-9", toggle.SpotifyId);
            Assert.True(tracker.IsToggleCurrent(toggle));

            TrayAppContext.LikeToggleOutcome outcome = tracker.CompleteToggle(toggle, accepted: true, add: true);
            Assert.True(outcome.Applied);
            Assert.True(tracker.KnownSaved.HasValue && tracker.KnownSaved.Value);
            Assert.Equal("track-9", tracker.KnownSpotifyId);
        }

        [Fact]
        public void LocalResolutionThatChangesTheTarget_InvalidatesTheInFlightToggle()
        {
            TrayAppContext.LikeStateTracker tracker = NewTracker("local|Song", string.Empty);
            TrayAppContext.LikeToggleTicket toggle = tracker.BeginToggle(null);

            // The resolve path registers the newly learned id while the toggle is still in flight.
            Assert.True(tracker.SetTarget(Target("local|Song", "track-9")));
            Assert.True(tracker.Busy);
            Assert.False(tracker.BindToggleTrackId(toggle, "track-9"));
            Assert.False(tracker.IsToggleCurrent(toggle));

            TrayAppContext.LikeToggleOutcome outcome = tracker.CompleteToggle(toggle, accepted: true, add: true);
            Assert.False(outcome.Applied);
            Assert.True(outcome.Stale);
            Assert.True(outcome.ShouldRecheck);
            Assert.False(tracker.Busy);
            Assert.Null(tracker.KnownSaved);
            Assert.Equal(string.Empty, tracker.KnownSpotifyId);

            TrayAppContext.LikeCheckTicket recheck = tracker.BeginCheck(false);
            Assert.NotNull(recheck);
            Assert.Equal("track-9", recheck.SpotifyId);
        }

        [Fact]
        public void BindToggleTrackId_RejectsADifferentResolvedId()
        {
            TrayAppContext.LikeStateTracker tracker = NewTracker();
            TrayAppContext.LikeToggleTicket toggle = tracker.BeginToggle(null);

            Assert.False(tracker.BindToggleTrackId(toggle, "track-2"));
            Assert.Equal("track-1", tracker.SpotifyId);
            Assert.True(tracker.IsToggleCurrent(toggle));

            TrayAppContext.LikeToggleOutcome outcome = tracker.CompleteToggle(toggle, accepted: true, add: true);
            Assert.True(outcome.Applied);
            Assert.Equal("track-1", tracker.KnownSpotifyId);
        }

        [Fact]
        public void ConnectionResync_InvalidatesInFlightChecksAndClearsKnownState()
        {
            TrayAppContext.LikeStateTracker tracker = NewTracker();
            TrayAppContext.LikeCheckTicket knownCheck = tracker.BeginCheck(false);
            Assert.Equal(TrayAppContext.LikeCheckApply.Known, tracker.ApplyCheckResult(knownCheck, true));
            Assert.Equal("track-1", tracker.KnownSpotifyId);

            tracker.InvalidateForResync();

            Assert.Null(tracker.KnownSaved);
            Assert.Equal(string.Empty, tracker.KnownSpotifyId);
            Assert.False(tracker.Busy);

            TrayAppContext.LikeCheckTicket check = tracker.BeginCheck(false);
            Assert.NotNull(check);
            tracker.InvalidateForResync();
            Assert.Equal(TrayAppContext.LikeCheckApply.Stale, tracker.ApplyCheckResult(check, true));
            Assert.Null(tracker.KnownSaved);
            Assert.Equal(string.Empty, tracker.KnownSpotifyId);
        }

        [Fact]
        public void ConnectionResyncWhileBusy_StalesTheToggleAndRechecksAfterCompletion()
        {
            TrayAppContext.LikeStateTracker tracker = NewTracker();
            TrayAppContext.LikeToggleTicket toggle = tracker.BeginToggle(null);

            tracker.InvalidateForResync();

            Assert.True(tracker.Busy);
            Assert.Null(tracker.KnownSaved);
            Assert.Equal(string.Empty, tracker.KnownSpotifyId);
            Assert.False(tracker.IsToggleCurrent(toggle));

            TrayAppContext.LikeToggleOutcome outcome = tracker.CompleteToggle(toggle, accepted: true, add: true);
            Assert.False(outcome.Applied);
            Assert.True(outcome.Stale);
            Assert.False(tracker.Busy);
            Assert.True(outcome.ShouldRecheck);
            Assert.True(tracker.PendingRecheck);
            Assert.Null(tracker.KnownSaved);
            Assert.Equal(string.Empty, tracker.KnownSpotifyId);

            TrayAppContext.LikeCheckTicket recheck = tracker.BeginCheck(false);
            Assert.NotNull(recheck);
        }

        [Fact]
        public void ReadableChangeWhileBusy_StalesTheToggleWithoutARecheck()
        {
            TrayAppContext.LikeStateTracker tracker = NewTracker();
            TrayAppContext.LikeToggleTicket toggle = tracker.BeginToggle(null);

            Assert.True(tracker.SetTarget(Target(readable: false)));
            Assert.True(tracker.Busy);
            Assert.False(tracker.IsToggleCurrent(toggle));

            TrayAppContext.LikeToggleOutcome outcome = tracker.CompleteToggle(toggle, accepted: true, add: true);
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
            TrayAppContext.LikeCheckTicket first = tracker.BeginCheck(false);
            TrayAppContext.LikeCheckTicket second = tracker.BeginCheck(true);

            Assert.NotNull(second);
            Assert.True(second.Generation > first.Generation);
            Assert.Equal(TrayAppContext.LikeCheckApply.Stale, tracker.ApplyCheckResult(first, true));
            Assert.Null(tracker.KnownSaved);
            Assert.Equal(TrayAppContext.LikeCheckApply.Known, tracker.ApplyCheckResult(second, false));
            Assert.True(tracker.KnownSaved.HasValue && !tracker.KnownSaved.Value);
            Assert.Equal("track-1", tracker.KnownSpotifyId);
        }

        [Fact]
        public void ToggleStartAndCompletion_BumpTheGeneration()
        {
            TrayAppContext.LikeStateTracker tracker = NewTracker();
            long initial = tracker.Generation;
            TrayAppContext.LikeCheckTicket check = tracker.BeginCheck(false);
            long afterCheckStart = tracker.Generation;
            Assert.True(afterCheckStart > initial);

            TrayAppContext.LikeToggleTicket toggle = tracker.BeginToggle(null);
            long afterToggleStart = tracker.Generation;
            Assert.True(afterToggleStart > afterCheckStart);
            Assert.Equal(afterToggleStart, toggle.Generation);

            tracker.CompleteToggle(toggle, accepted: true, add: true);
            Assert.True(tracker.Generation > afterToggleStart);
            Assert.Equal(TrayAppContext.LikeCheckApply.Stale, tracker.ApplyCheckResult(check, true));
        }

        [Fact]
        public void ToggleFromKnownState_KeepsTheKnownIdWhileBusy()
        {
            TrayAppContext.LikeStateTracker tracker = NewTracker();
            TrayAppContext.LikeCheckTicket check = tracker.BeginCheck(false);
            Assert.Equal(TrayAppContext.LikeCheckApply.Known, tracker.ApplyCheckResult(check, true));

            TrayAppContext.LikeToggleTicket toggle = tracker.BeginToggle(true);
            Assert.NotNull(toggle);
            Assert.True(tracker.KnownSaved.HasValue && tracker.KnownSaved.Value);
            Assert.Equal("track-1", tracker.KnownSpotifyId);
            Assert.True(tracker.Busy);
        }
    }
}
