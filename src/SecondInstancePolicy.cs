namespace NowPlaying
{
    internal enum SecondInstanceAction
    {
        ExitSignaled,
        BecomePrimary,
        Retry,
        GiveUp
    }

    internal static class SecondInstancePolicy
    {
        internal const int RetryDelayMs = 100;
        internal const int MaxRetries = 50;
        internal const int SignalTakeoverGraceMs = 1500;

        internal static int RetryWindowMs => RetryDelayMs * MaxRetries;

        internal static SecondInstanceAction PlanAttempt(bool signalDelivered, bool mutexAcquired,
            int retriesRemaining)
        {
            if (mutexAcquired) return SecondInstanceAction.BecomePrimary;
            if (signalDelivered) return SecondInstanceAction.ExitSignaled;
            return retriesRemaining > 0 ? SecondInstanceAction.Retry : SecondInstanceAction.GiveUp;
        }

        internal static bool ShowOnStartAfterTakeover(bool showRequested, bool settingsRequested)
        {
            if (settingsRequested) return showRequested;
            return true;
        }
    }
}
