using System;

namespace NowPlaying.Infrastructure.Media
{
    internal sealed partial class ReleaseYearLookup
    {
        private sealed class CacheEntry
        {
            public readonly int? Year;
            public readonly DateTime ExpiresUtc;
            public readonly long Sequence;

            public CacheEntry(int? year, DateTime expiresUtc, long sequence)
            {
                Year = year;
                ExpiresUtc = expiresUtc;
                Sequence = sequence;
            }
        }
    }
}
