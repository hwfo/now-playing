using System;
using NowPlaying.Properties;

namespace NowPlaying.Application.Playback
{
    // Scheduling rules for resolving a local-session track to its Spotify id.
    //
    // Skipping several songs quickly must not launch one Web API lookup (and then one like check)
    // for every skipped track: those requests are wasted and consume the same rolling quota the
    // playlist membership scan needs. A short settle delay lets only the track that actually
    // stays current start a lookup. A failed lookup is retried soon (with exponential backoff)
    // instead of being suppressed for two minutes, because most failures are transient playback
    // lag or a short rate-limit window; the resolve is also what supplies the current track id
    // for the heart and playlist checks.
    internal static class LocalTrackResolvePolicy
    {
        internal static TimeSpan SettleDelay => RuntimeOptions.Defaults.Playback.SettleDelay;
        internal static TimeSpan InitialRetryDelay => RuntimeOptions.Defaults.Playback.InitialRetryDelay;
        internal static TimeSpan MaxRetryDelay => RuntimeOptions.Defaults.Playback.MaxRetryDelay;
        internal static TimeSpan RateLimitBuffer => RuntimeOptions.Defaults.Playback.RateLimitBuffer;
        internal static int MaxAutomaticAttempts => RuntimeOptions.Defaults.Playback.MaxAutomaticAttempts;

        // A delayed automatic resolve runs only if the card is still alive, connected, the track
        // is still the current one and no newer track has taken over the resolve slot.
        public static bool ShouldStartDelayedResolve(bool uiSuppressed, bool isConnected,
            bool isStillCurrent, bool isLatestResolve)
        {
            return !uiSuppressed && isConnected && isStillCurrent && isLatestResolve;
        }

        // A track that still cannot be resolved after several automatic attempts is left unknown
        // until the track changes or the playlist menu explicitly asks again, instead of polling
        // the Web API for the rest of the song.
        public static bool ShouldRetryAutomatically(int consecutiveFailures)
        {
            return consecutiveFailures < MaxAutomaticAttempts;
        }

        // When Spotify gave a rate-limit deadline, wait out exactly that window (plus a small
        // buffer) before the next attempt. Otherwise retry quickly and back off on repeated
        // failures up to MaxRetryDelay so a persistently failing lookup stays cheap.
        public static TimeSpan RetryDelay(bool rateLimited, TimeSpan rateLimitRemaining,
            int consecutiveFailures)
        {
            if (rateLimited)
            {
                return rateLimitRemaining > TimeSpan.Zero
                    ? rateLimitRemaining + RateLimitBuffer
                    : RateLimitBuffer;
            }

            int failures = consecutiveFailures < 1 ? 1 : consecutiveFailures;
            double seconds = InitialRetryDelay.TotalSeconds *
                             Math.Pow(2, Math.Min(failures - 1, 5));
            var delay = TimeSpan.FromSeconds(seconds);
            return delay > MaxRetryDelay ? MaxRetryDelay : delay;
        }
    }
}
