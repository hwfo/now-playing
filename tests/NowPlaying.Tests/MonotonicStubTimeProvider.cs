using System;
using System.Collections.Generic;
using System.Threading;

namespace NowPlaying.Tests
{
    /// <summary>
    /// Time provider for release-year tests. It wraps <see cref="StubTimeProvider"/> so timers
    /// still complete immediately and record their requested delay, and exposes a monotonic
    /// timestamp derived from the fake clock (the same shape as <see cref="TimeProvider.System"/>,
    /// whose timestamp is Stopwatch-based and unaffected by wall-clock changes).
    ///
    /// <see cref="Advance"/> moves both the wall clock and the monotonic timestamp, like normal
    /// time passing. <see cref="JumpWallClock"/> moves only the wall clock, simulating an NTP or
    /// manual clock change that must not affect request spacing.
    /// </summary>
    internal sealed class MonotonicStubTimeProvider : TimeProvider
    {
        private readonly StubTimeProvider _clock;
        private TimeSpan _wallClockOffset;

        public MonotonicStubTimeProvider(DateTimeOffset startUtc)
        {
            _clock = new StubTimeProvider(startUtc);
        }

        public override DateTimeOffset GetUtcNow()
        {
            return _clock.GetUtcNow() + _wallClockOffset;
        }

        public override long TimestampFrequency
        {
            get { return TimeSpan.TicksPerSecond; }
        }

        public override long GetTimestamp()
        {
            return _clock.GetUtcNow().UtcTicks;
        }

        public override ITimer CreateTimer(TimerCallback callback, object state, TimeSpan dueTime, TimeSpan period)
        {
            return _clock.CreateTimer(callback, state, dueTime, period);
        }

        public void Advance(TimeSpan delta)
        {
            _clock.Advance(delta);
        }

        public void JumpWallClock(TimeSpan delta)
        {
            _wallClockOffset += delta;
        }

        public IReadOnlyList<TimeSpan> ScheduledDelays
        {
            get { return _clock.ScheduledDelays; }
        }
    }
}
