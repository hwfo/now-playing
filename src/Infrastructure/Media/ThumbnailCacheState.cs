using System;
using NowPlaying.Properties;

namespace NowPlaying.Infrastructure.Media
{
    /// <summary>
    /// Decides when the reader may read a media-session thumbnail and remembers the cover bytes.
    /// A key is only cached after non-empty bytes were read; failed or empty reads are retried
    /// after a bounded exponential backoff instead of suppressing reads for the rest of the
    /// track. Time is passed in by the caller so the schedule is deterministic in tests.
    /// </summary>
    internal sealed class ThumbnailCacheState
    {
        private static TimeSpan InitialRetryDelay => RuntimeOptions.Defaults.Media.ThumbnailInitialRetryDelay;
        private static TimeSpan MaxRetryDelay => RuntimeOptions.Defaults.Media.ThumbnailMaxRetryDelay;
        private static int MaxTrackedFailures => RuntimeOptions.Defaults.Media.MaxTrackedThumbnailFailures;

        private string _key;
        private byte[] _cover;
        private int _failedReads;
        private DateTime _retryAfterUtc;

        /// <summary>
        /// Records the current track key and returns whether the thumbnail should be read now.
        /// <paramref name="cover"/> receives the cached cover for this key, or null when there is none.
        /// </summary>
        internal bool ShouldReadThumbnail(string key, bool thumbnailAvailable, DateTime nowUtc, out byte[] cover)
        {
            if (!string.Equals(key, _key, StringComparison.Ordinal))
            {
                _key = key;
                _cover = null;
                _failedReads = 0;
                _retryAfterUtc = DateTime.MinValue;
            }

            cover = _cover;
            if (_cover != null) return false;
            if (!thumbnailAvailable) return false;
            if (_failedReads == 0) return true;
            return nowUtc >= _retryAfterUtc;
        }

        /// <summary>
        /// Records the result of a read started for <paramref name="key"/>. Null or empty bytes
        /// (for example an empty stream) count as a failed attempt and are retried after the
        /// backoff; non-empty bytes are cached until the track key changes.
        /// </summary>
        internal byte[] CompleteRead(string key, byte[] bytes, DateTime nowUtc)
        {
            if (!string.Equals(key, _key, StringComparison.Ordinal)) return null;

            if (bytes == null || bytes.Length == 0)
            {
                RecordFailure(key, nowUtc);
                return null;
            }

            _cover = bytes;
            _failedReads = 0;
            _retryAfterUtc = DateTime.MinValue;
            return _cover;
        }

        /// <summary>
        /// Records a read that threw for <paramref name="key"/> so the next attempt waits for the
        /// current backoff. Failures for an older key are ignored.
        /// </summary>
        internal void RecordFailure(string key, DateTime nowUtc)
        {
            if (!string.Equals(key, _key, StringComparison.Ordinal)) return;

            _failedReads = Math.Min(_failedReads + 1, MaxTrackedFailures);
            _retryAfterUtc = nowUtc + RetryDelay(_failedReads);
        }

        private TimeSpan RetryDelay(int failedReads)
        {
            double delayMs = InitialRetryDelay.TotalMilliseconds * Math.Pow(2, failedReads - 1);
            if (delayMs >= MaxRetryDelay.TotalMilliseconds) return MaxRetryDelay;
            return TimeSpan.FromMilliseconds(delayMs);
        }
    }
}
