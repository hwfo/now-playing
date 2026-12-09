using System;

namespace NowPlaying
{
    // Playback position advances between polls, but the media session raises no event for it.
    // Without projection the progress line only moves once per poll, which reads as a stutter.
    // Projection is only used for the local source: the Web API path keeps its sampled value.
    internal static class ProgressProjection
    {
        internal static bool Applies(TrackInfo info)
        {
            return info != null &&
                   info.HasSession &&
                   info.IsPlaying &&
                   info.DurationMs > 0 &&
                   string.Equals(info.Source, "local", StringComparison.Ordinal);
        }

        internal static double Advance(double anchor, double durationMs, double elapsedMs)
        {
            // A sample that is not a number is never projected: the next poll corrects it.
            if (!IsUsable(anchor)) return 0;
            if (!IsUsable(durationMs) || durationMs <= 0) return Clamp(anchor);
            if (!IsUsable(elapsedMs) || elapsedMs <= 0) return Clamp(anchor);
            return Clamp(anchor + elapsedMs / durationMs);
        }

        private static bool IsUsable(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }

        private static double Clamp(double value)
        {
            return Math.Max(0, Math.Min(1, value));
        }
    }
}
