using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace NowPlaying.Tests
{
    /// <summary>
    /// Deterministic clock/<see cref="TimeProvider"/> for tests. <see cref="Advance"/> moves UTC
    /// time forward, which drives token expiry, rate-limit backoff, release-year cache expiry and
    /// request spacing.
    ///
    /// Timers created through <see cref="CreateTimer"/> (for example
    /// <c>Task.Delay(TimeSpan, TimeProvider)</c>) complete immediately on the thread pool and
    /// record their requested due time, so tests never wait in real time. When a delay itself is
    /// the behavior under test (such as the release-year request spacing), assert on
    /// <see cref="ScheduledDelays"/>; when only the clock matters, call <see cref="Advance"/>.
    ///
    /// Usage:
    ///   var clock = new StubTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
    ///   using (var client = new SpotifyClient(config, null, handler, clock)) { ... }
    ///   clock.Advance(TimeSpan.FromSeconds(120));
    /// </summary>
    internal sealed class StubTimeProvider : TimeProvider
    {
        private readonly object _sync = new object();
        private readonly List<TimeSpan> _scheduledDelays = new List<TimeSpan>();
        private DateTimeOffset _utcNow;

        public StubTimeProvider(DateTimeOffset startUtc)
        {
            _utcNow = startUtc.ToUniversalTime();
        }

        public override DateTimeOffset GetUtcNow()
        {
            lock (_sync)
            {
                return _utcNow;
            }
        }

        /// <summary>Moves the clock forward by <paramref name="delta"/>.</summary>
        public void Advance(TimeSpan delta)
        {
            if (delta < TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(delta));
            }
            lock (_sync)
            {
                _utcNow = _utcNow.Add(delta);
            }
        }

        /// <summary>Due times requested through <see cref="CreateTimer"/>, in scheduling order.</summary>
        public IReadOnlyList<TimeSpan> ScheduledDelays
        {
            get
            {
                lock (_sync)
                {
                    return _scheduledDelays.ToArray();
                }
            }
        }

        public override ITimer CreateTimer(TimerCallback callback, object state, TimeSpan dueTime,
            TimeSpan period)
        {
            if (callback == null) throw new ArgumentNullException(nameof(callback));

            if (dueTime != Timeout.InfiniteTimeSpan)
            {
                lock (_sync)
                {
                    _scheduledDelays.Add(dueTime);
                }

                // Complete the timer right away so tests stay fast and deterministic. Real
                // DateTime-based behavior is still asserted through GetUtcNow/Advance.
                ThreadPool.QueueUserWorkItem(_ => callback(state));
            }

            return new StubTimer();
        }

        private sealed class StubTimer : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                return true;
            }

            public void Dispose()
            {
            }

            public ValueTask DisposeAsync()
            {
                return ValueTask.CompletedTask;
            }
        }
    }
}
