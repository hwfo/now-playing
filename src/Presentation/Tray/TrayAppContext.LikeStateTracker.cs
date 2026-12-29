using System;
using NowPlaying.Application.Playback;
using NowPlaying.Models;
using NowPlaying.Properties;

namespace NowPlaying.Presentation.Tray
{
    internal sealed partial class TrayAppContext
    {
        // Pure like-state machine. It owns the per-target generation/epoch so an asynchronous
        // check or toggle can only change the heart or the cached Spotify id when the current
        // track key/source/id, access state and generation still match. Only a known state caches
        // an id; a null/failed check leaves the state unknown so a later check is allowed.
        internal sealed class LikeStateTracker
        {
            private static TimeSpan RefreshInterval => RuntimeOptions.Defaults.Tray.LikeRefreshInterval;
            private readonly TimeProvider _clock;
            private DateTimeOffset _lastConfirmedUtc;
            private long _generation;
            private string _key = string.Empty;
            private string _spotifyId = string.Empty;
            private bool _actionable;
            private bool _readable;
            private bool? _knownSaved;
            private string _knownId = string.Empty;
            private bool _busy;
            private long _busyGeneration;
            private string _busyKey = string.Empty;
            private string _busyId = string.Empty;
            private bool _pendingRecheck;
            private long _activeCheckGeneration;
            private int _failedChecks;
            private DateTimeOffset _retryAfterUtc;

            public LikeStateTracker(TimeProvider clock = null)
            {
                _clock = clock ?? TimeProvider.System;
            }

            public long Generation { get { return _generation; } }
            public string Key { get { return _key; } }
            public string SpotifyId { get { return _spotifyId; } }
            public bool Actionable { get { return _actionable; } }
            public bool Readable { get { return _readable; } }
            public bool Busy { get { return _busy; } }
            public bool PendingRecheck { get { return _pendingRecheck; } }
            public bool? KnownSaved { get { return _knownSaved; } }

            // The _likeSpotifyId equivalent: empty unless the current state is known.
            public string KnownSpotifyId { get { return _knownId; } }

            public bool CheckInFlight
            {
                get { return _activeCheckGeneration != 0 && _activeCheckGeneration == _generation; }
            }

            private bool Eligible
            {
                get { return _actionable && _readable && !string.IsNullOrEmpty(_spotifyId); }
            }

            // Registers the current target. A track/source/id or access change bumps the
            // generation and drops the old known state; a busy toggle for the old target remains
            // in flight but can no longer apply to the new one, and a recheck is queued.
            public bool SetTarget(LikeTarget target)
            {
                if (target == null) target = new LikeTarget(string.Empty, string.Empty, false, false);
                bool keyChanged = !string.Equals(_key, target.Key, StringComparison.Ordinal);
                bool idChanged = !string.Equals(_spotifyId, target.SpotifyId, StringComparison.Ordinal);
                bool accessChanged = _actionable != target.Actionable || _readable != target.Readable;
                if (!keyChanged && !idChanged && !accessChanged) return false;
                if (!keyChanged && !accessChanged && _busy && _generation == _busyGeneration &&
                    string.IsNullOrEmpty(_spotifyId) && !string.IsNullOrEmpty(target.SpotifyId))
                {
                    _spotifyId = target.SpotifyId;
                    _busyId = target.SpotifyId;
                    return false;
                }

                _generation++;
                _key = target.Key;
                _spotifyId = target.SpotifyId;
                _actionable = target.Actionable;
                _readable = target.Readable;
                _knownSaved = null;
                _knownId = string.Empty;
                _activeCheckGeneration = 0;
                _pendingRecheck = _busy && Eligible;
                ResetBackoff();
                return true;
            }

            // Connection changes, Settings resyncs and explicit clears invalidate every in-flight
            // check/toggle generation without changing the current target or the busy flag.
            public void InvalidateForResync()
            {
                _generation++;
                _knownSaved = null;
                _knownId = string.Empty;
                _activeCheckGeneration = 0;
                _pendingRecheck = false;
                ResetBackoff();
            }

            private void ResetBackoff()
            {
                _failedChecks = 0;
                _retryAfterUtc = DateTimeOffset.MinValue;
            }

            // Starts a check only when one is needed. While a toggle is busy, checks are deferred
            // and one recheck is queued instead of running against the state being mutated.
            public LikeCheckTicket BeginCheck(bool force, bool refreshKnown = false)
            {
                if (!Eligible)
                {
                    _pendingRecheck = false;
                    return null;
                }
                if (_busy)
                {
                    if (force || _pendingRecheck || !_knownSaved.HasValue ||
                        !string.Equals(_key, _busyKey, StringComparison.Ordinal) ||
                        !string.Equals(_spotifyId, _busyId, StringComparison.Ordinal))
                    {
                        _pendingRecheck = true;
                    }
                    return null;
                }
                if (!force && !_pendingRecheck)
                {
                    if (_knownSaved.HasValue &&
                        (!refreshKnown || _clock.GetUtcNow() - _lastConfirmedUtc < RefreshInterval)) return null;
                    if (CheckInFlight) return null;
                    if (_clock.GetUtcNow() < _retryAfterUtc) return null;
                }

                _pendingRecheck = false;
                _generation++;
                _activeCheckGeneration = _generation;
                return new LikeCheckTicket(_generation, _key, _spotifyId);
            }

            // Applies a check result only when its generation and current key/id still match and
            // no toggle owns the state. A null result leaves the state unknown (with no cached id);
            // a stale result arriving while busy queues one recheck for the current track.
            public LikeCheckApply ApplyCheckResult(LikeCheckTicket ticket, bool? saved)
            {
                if (ticket == null) return LikeCheckApply.Stale;
                if (ticket.Generation == _activeCheckGeneration) _activeCheckGeneration = 0;

                bool matches = ticket.Generation == _generation &&
                    string.Equals(ticket.Key, _key, StringComparison.Ordinal) &&
                    string.Equals(ticket.SpotifyId, _spotifyId, StringComparison.Ordinal);
                if (!matches)
                {
                    if (_busy && Eligible) _pendingRecheck = true;
                    return LikeCheckApply.Stale;
                }
                if (_busy)
                {
                    if (Eligible) _pendingRecheck = true;
                    return LikeCheckApply.Stale;
                }
                if (!Eligible)
                {
                    _knownSaved = null;
                    _knownId = string.Empty;
                    return LikeCheckApply.Stale;
                }
                if (!saved.HasValue)
                {
                    _knownSaved = null;
                    _knownId = string.Empty;
                    _failedChecks++;
                    _retryAfterUtc = _clock.GetUtcNow() +
                        LocalTrackResolvePolicy.RetryDelay(false, TimeSpan.Zero, _failedChecks);
                    return LikeCheckApply.Unknown;
                }

                ResetBackoff();
                _knownSaved = saved;
                _knownId = ticket.SpotifyId;
                _lastConfirmedUtc = _clock.GetUtcNow();
                return LikeCheckApply.Known;
            }

            // Starts a toggle for the current target (possibly a local track whose id is not known
            // yet). Bumping the generation invalidates any check already in flight; the known
            // displayed state is retained until the toggle resolves.
            public LikeToggleTicket BeginToggle(bool? displayedState)
            {
                if (_busy || !_actionable || !_readable) return null;

                _generation++;
                _activeCheckGeneration = 0;
                _busy = true;
                _busyGeneration = _generation;
                _busyKey = _key;
                _busyId = _spotifyId;
                _pendingRecheck = false;
                ResetBackoff();
                return new LikeToggleTicket(_generation, _key, _spotifyId, displayedState);
            }

            // A local-session toggle resolves its Spotify id during the action. Binding it is only
            // valid while the same toggle/target/key is current and the id was not already known to
            // be a different track.
            public bool BindToggleTrackId(LikeToggleTicket ticket, string spotifyId)
            {
                if (ticket == null || string.IsNullOrEmpty(spotifyId) || !_busy ||
                    ticket.Generation != _busyGeneration || ticket.Generation != _generation ||
                    !string.Equals(ticket.Key, _key, StringComparison.Ordinal) ||
                    !string.Equals(ticket.Key, _busyKey, StringComparison.Ordinal) ||
                    !_actionable || !_readable)
                {
                    return false;
                }
                if (!string.IsNullOrEmpty(_spotifyId) &&
                    !string.Equals(_spotifyId, spotifyId, StringComparison.Ordinal))
                {
                    return false;
                }
                if (!string.IsNullOrEmpty(ticket.SpotifyId) &&
                    !string.Equals(ticket.SpotifyId, spotifyId, StringComparison.Ordinal))
                {
                    return false;
                }

                _spotifyId = spotifyId;
                _busyId = spotifyId;
                ticket.SpotifyId = spotifyId;
                return true;
            }

            // True while the toggle still owns the current target (same generation/key/id and
            // still allowed). Used before showing an item-specific failure notification.
            public bool IsToggleCurrent(LikeToggleTicket ticket)
            {
                return ticket != null && _busy &&
                    ticket.Generation == _busyGeneration &&
                    ticket.Generation == _generation &&
                    string.Equals(ticket.Key, _key, StringComparison.Ordinal) &&
                    string.Equals(ticket.SpotifyId, _spotifyId, StringComparison.Ordinal) &&
                    _actionable && _readable;
            }

            // Completes the toggle exactly once. The busy flag is always cleared for the active
            // toggle; known/cached state is applied only if the track key/source/id and access are
            // still current. When the current state is unknown, a refresh was skipped, or a toggle
            // for an old track finished, one recheck is requested for the current track.
            public LikeToggleOutcome CompleteToggle(LikeToggleTicket ticket, bool accepted, bool add)
            {
                if (ticket == null || !_busy || ticket.Generation != _busyGeneration)
                {
                    bool pendingOnStale = _pendingRecheck && Eligible;
                    return new LikeToggleOutcome(false, true, pendingOnStale, _knownSaved, _knownId);
                }

                bool currentMatches = ticket.Generation == _generation &&
                    string.Equals(ticket.Key, _key, StringComparison.Ordinal) &&
                    string.Equals(ticket.SpotifyId, _spotifyId, StringComparison.Ordinal) &&
                    _actionable && _readable;
                bool pendingRefresh = _pendingRecheck;

                _busy = false;
                _busyGeneration = 0;
                _busyKey = string.Empty;
                _busyId = string.Empty;
                _generation++;
                _activeCheckGeneration = 0;

                bool applied = false;
                if (currentMatches && accepted && !string.IsNullOrEmpty(ticket.SpotifyId))
                {
                    _knownSaved = add;
                    _knownId = ticket.SpotifyId;
                    _lastConfirmedUtc = _clock.GetUtcNow();
                    applied = true;
                }

                bool shouldRecheck = Eligible && (pendingRefresh || !_knownSaved.HasValue);
                _pendingRecheck = shouldRecheck;
                return new LikeToggleOutcome(applied, !currentMatches, shouldRecheck,
                    _knownSaved, _knownId);
            }
        }
    }
}
