using System;
using NowPlaying.Properties;

namespace NowPlaying.Application.Playback
{
    // The queue request is only worth its extra Web API call when the current track is nearly
    // over. Attempt at most once per track key so polling during the last seconds of a track
    // cannot repeat the request every five or ten seconds.
    internal static class NextTrackPrefetchPolicy
    {
        internal static double PrefetchWindowMs => RuntimeOptions.Defaults.Playback.PrefetchWindowMs;

        internal static bool ShouldPrefetch(bool useApi, bool isPlaying, double durationMs,
            double progress, string currentKey, string lastPrefetchKey)
        {
            if (!useApi || !isPlaying || durationMs <= 0) return false;
            if (string.IsNullOrEmpty(currentKey)) return false;
            if (string.Equals(currentKey, lastPrefetchKey, StringComparison.Ordinal)) return false;

            double remainingMs = durationMs * (1.0 - Math.Clamp(progress, 0.0, 1.0));
            return remainingMs <= PrefetchWindowMs;
        }
    }
}
