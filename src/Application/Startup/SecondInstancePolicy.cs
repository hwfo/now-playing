using NowPlaying.Properties;

namespace NowPlaying.Application.Startup
{
    internal static class SecondInstancePolicy
    {
        internal static int RetryDelayMs => RuntimeOptions.Defaults.Startup.RetryDelayMs;
        internal static int MaxRetries => RuntimeOptions.Defaults.Startup.MaxRetries;
        internal static int SignalTakeoverGraceMs => RuntimeOptions.Defaults.Startup.SignalTakeoverGraceMs;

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
