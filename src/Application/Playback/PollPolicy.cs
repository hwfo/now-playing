namespace NowPlaying.Application.Playback
{
    // The Spotify Web API is rate limited, so that source keeps the conservative poll: 5 s
    // while the card is visible, a 1 s throttle on event-triggered polls, and dropped events.
    // The Windows media session has no such limit: it polls faster and queues a follow-up poll
    // instead of dropping an event, so a change always shows up without waiting for the timer.
    internal static class PollPolicy
    {
        internal const int ApiVisibleIntervalMs = 5000;
        internal const int ApiHiddenIntervalMs = 10000;
        internal const int LocalVisibleIntervalMs = 1000;
        internal const int LocalHiddenIntervalMs = 5000;
        internal const double ApiEventThrottleMs = 1000;

        internal static int IntervalMs(bool useApi, bool cardVisible)
        {
            if (useApi) return cardVisible ? ApiVisibleIntervalMs : ApiHiddenIntervalMs;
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
