using System;
using NowPlaying.Properties;

namespace NowPlaying.Application.Playback
{
    // The Spotify Web API is rate limited, so that source keeps the conservative poll: 5 s
    // while the card is visible, a 1 s throttle on event-triggered polls, and dropped events.
    // The Windows media session has no such limit: it polls faster and queues a follow-up poll
    // instead of dropping an event, so a change always shows up without waiting for the timer.
    internal static class PollPolicy
    {
        internal static int ApiVisibleIntervalMs => RuntimeOptions.Defaults.Playback.ApiVisibleIntervalMs;
        internal static int ApiHiddenIntervalMs => RuntimeOptions.Defaults.Playback.ApiHiddenIntervalMs;
        internal static int ApiIdleIntervalMs => RuntimeOptions.Defaults.Playback.ApiIdleIntervalMs;
        internal static TimeSpan ApiIdleAfter => RuntimeOptions.Defaults.Playback.ApiIdleAfter;
        internal static int LocalVisibleIntervalMs => RuntimeOptions.Defaults.Playback.LocalVisibleIntervalMs;
        internal static int LocalHiddenIntervalMs => RuntimeOptions.Defaults.Playback.LocalHiddenIntervalMs;
        internal static double ApiEventThrottleMs => RuntimeOptions.Defaults.Playback.ApiEventThrottleMs;

        internal static int IntervalMs(bool useApi, bool cardVisible, TimeSpan idleFor = default)
        {
            if (useApi)
            {
                if (cardVisible) return ApiVisibleIntervalMs;
                return idleFor >= ApiIdleAfter ? ApiIdleIntervalMs : ApiHiddenIntervalMs;
            }
            return cardVisible ? LocalVisibleIntervalMs : LocalHiddenIntervalMs;
        }

        internal static bool SkipsEventPoll(bool useApi, double millisecondsSinceLastEventPoll)
        {
            if (!useApi) return false;
            return millisecondsSinceLastEventPoll < ApiEventThrottleMs;
        }

        internal static bool QueuesFollowUp(bool useApi)
        {
            return !useApi;
        }
    }
}
