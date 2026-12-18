using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NowPlaying.Core;
using NowPlaying.Infrastructure.Diagnostics;
using NowPlaying.Presentation.Controls;
using NowPlaying.Properties;

namespace NowPlaying.Infrastructure.Media
{
    internal sealed partial class ReleaseYearLookup : IDisposable
    {
        private const string SearchEndpoint = "https://api.deezer.com/search";
        private const string AlbumEndpoint = "https://api.deezer.com/album/";
        private const string UserAgent = "NowPlaying/1.0 (Windows tray app)";

        // A partial title, album or artist match must be a whole token run of at least this many
        // normalized characters: "I", "Up", "Us" or "Art" must not match "I Will Always Love
        // You", "Up in the Air", "Usher" or "Heart".
        private static int MinPartialMatchLength => RuntimeOptions.Defaults.ReleaseYear.MinPartialMatchLength;

        // Ranking prefers an exact title over an annotated one, then an exact artist, then an
        // exact album. An exact title (8) still outranks an annotated title with both an exact
        // artist and an exact album (4 + 2), so the strongest signal always wins.
        private static int ScoreTitleExact => RuntimeOptions.Defaults.ReleaseYear.ScoreTitleExact;
        private static int ScoreArtistExact => RuntimeOptions.Defaults.ReleaseYear.ScoreArtistExact;
        private static int ScoreAlbumExact => RuntimeOptions.Defaults.ReleaseYear.ScoreAlbumExact;

        internal static int MaxCacheEntries => RuntimeOptions.Defaults.ReleaseYear.MaxCacheEntries;
        private static TimeSpan RequestSpacing => RuntimeOptions.Defaults.ReleaseYear.RequestSpacing;
        private static TimeSpan SuccessCacheLifetime => RuntimeOptions.Defaults.ReleaseYear.SuccessCacheLifetime;
        private static TimeSpan MissCacheLifetime => RuntimeOptions.Defaults.ReleaseYear.MissCacheLifetime;
        private static TimeSpan ErrorCacheLifetime => RuntimeOptions.Defaults.ReleaseYear.ErrorCacheLifetime;

        private readonly HttpClient _http;
        private readonly LogThrottle _warnings = new LogThrottle();
        private readonly TimeProvider _timeProvider;
        private readonly object _sync = new object();
        private readonly Dictionary<string, CacheEntry> _cache = new Dictionary<string, CacheEntry>(StringComparer.Ordinal);
        private readonly HashSet<string> _inFlight = new HashSet<string>(StringComparer.Ordinal);
        private readonly SemaphoreSlim _rateGate = new SemaphoreSlim(1, 1);
        private long _lastRequestTimestamp;
        private bool _hasRequested;
        private long _cacheSequence;

        public bool Enabled { get; set; }

        // Production constructor. Creates and owns its own handler and HttpClient.
        public ReleaseYearLookup()
            : this(CreateDefaultHandler(), TimeProvider.System, disposeHandler: true)
        {
        }

        // Test seam (task 000; foundation for 015). Drive lookups through an in-memory
        // HttpMessageHandler and control the clock used for the request spacing and the cache
        // lifetimes. Example:
        //
        //   var handler = new StubHttpMessageHandler()
        //       .EnqueueJson(searchJson)
        //       .EnqueueJson(albumJson);
        //   var clock = new StubTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        //   using (var lookup = new ReleaseYearLookup(handler, clock))
        //   {
        //       lookup.Enabled = true;
        //       int? year = await lookup.LookupAsync(track);
        //       clock.Advance(TimeSpan.FromHours(13)); // lets the 12-hour cache expire
        //   }
        //
        // Ownership: the caller owns `handler` and must dispose it if it holds resources; this
        // lookup disposes its HttpClient and semaphore, but never the injected handler.
        // `timeProvider` defaults to TimeProvider.System (real UTC). Endpoints, timeout (8 s),
        // headers and cache lifetimes are identical to the public constructor. The 1100 ms
        // request spacing uses the provider's monotonic timestamp (GetTimestamp/GetElapsedTime),
        // not its wall clock, so an injected test provider must advance its timestamp together
        // with its UTC clock (see MonotonicStubTimeProvider). The static parsing helpers accept an
        // explicit `utcNow` where the current year matters. LookupAsync also accepts a
        // CancellationToken so a lookup superseded by a newer track stops before the album
        // request.
        internal ReleaseYearLookup(HttpMessageHandler handler, TimeProvider timeProvider = null)
            : this(handler, timeProvider ?? TimeProvider.System, disposeHandler: false)
        {
        }

        private ReleaseYearLookup(HttpMessageHandler handler, TimeProvider timeProvider, bool disposeHandler)
        {
            if (handler == null) throw new ArgumentNullException(nameof(handler));
            _timeProvider = timeProvider;
            _http = new HttpClient(handler, disposeHandler);
            _http.Timeout = TimeSpan.FromSeconds(8);
            _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", UserAgent);
            _http.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json");
        }

        private static HttpMessageHandler CreateDefaultHandler()
        {
            return new HttpClientHandler
            {
                AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate
            };
        }

        private DateTime UtcNow
        {
            get { return _timeProvider.GetUtcNow().UtcDateTime; }
        }

        internal int CacheCount
        {
            get
            {
                lock (_sync)
                {
                    return _cache.Count;
                }
            }
        }

        public bool Begin(string key)
        {
            if (string.IsNullOrEmpty(key)) return false;
            lock (_sync)
            {
                if (_inFlight.Contains(key)) return false;
                _inFlight.Add(key);
                return true;
            }
        }

        public void End(string key)
        {
            if (string.IsNullOrEmpty(key)) return;
            lock (_sync)
            {
                _inFlight.Remove(key);
            }
        }

        public async Task<int?> LookupAsync(TrackInfo info, CancellationToken cancellationToken = default)
        {
            if (!Enabled || info == null || !info.HasSession) return null;
            string key = info.Key;
            if (string.IsNullOrEmpty(key)) return null;

            // A blank or punctuation-only title cannot identify a release. Do not send Deezer an
            // empty query and do not cache the frame: the title may still arrive on the next poll.
            if (Theme.Normalize(info.Title).Length == 0) return null;

            cancellationToken.ThrowIfCancellationRequested();

            lock (_sync)
            {
                if (_cache.TryGetValue(key, out CacheEntry cached))
                {
                    if (cached.ExpiresUtc > UtcNow) return cached.Year;
                    _cache.Remove(key);
                }
            }

            string operation = "Searching Deezer for a release";
            try
            {
                await _rateGate.WaitAsync(cancellationToken);
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string searchUrl = SearchEndpoint + "?q=" +
                                       Uri.EscapeDataString(BuildSearchQuery(info)) + "&limit=10";
                    using JsonDocument search = await GetJsonAsync(searchUrl, cancellationToken);
                    JsonElement rows = SearchRows(search.RootElement);
                    string albumId = FindAlbumId(rows, info);
                    if (string.IsNullOrEmpty(albumId) && HasSearchResults(rows))
                    {
                        // Deezer's relevance ranking can push the matching track out of the top
                        // results when the title is combined with a popular artist name (for
                        // example "1-800 bbno$" returns only the artist's other tracks). When the
                        // combined query returned results but none matched, retry with the title
                        // alone; the artist and album are still matched locally by FindAlbumId.
                        string titleQuery = BuildTitleQuery(info);
                        if (!string.IsNullOrEmpty(titleQuery) &&
                            !string.Equals(titleQuery, BuildSearchQuery(info), StringComparison.Ordinal))
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            string titleUrl = SearchEndpoint + "?q=" +
                                              Uri.EscapeDataString(titleQuery) + "&limit=10";
                            using JsonDocument titleSearch = await GetJsonAsync(titleUrl, cancellationToken);
                            albumId = FindAlbumId(SearchRows(titleSearch.RootElement), info);
                        }
                    }
                    _warnings.ResetCategory(operation);
                    if (string.IsNullOrEmpty(albumId))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        Cache(key, null, MissCacheLifetime);
                        return null;
                    }

                    // A new track may have started while the search was in flight. Do not spend
                    // another rate-limited request on a track that is no longer current.
                    cancellationToken.ThrowIfCancellationRequested();
                    operation = "Reading Deezer album details";
                    using JsonDocument album = await GetJsonAsync(
                        AlbumEndpoint + Uri.EscapeDataString(albumId), cancellationToken);
                    JsonElement root = album.RootElement;
                    if (root.ValueKind != JsonValueKind.Object || root.TryGetProperty("error", out _))
                        throw new InvalidDataException("Invalid Deezer album response");
                    int? year = ParseDateYear(ReadString(root, "release_date"), UtcNow);
                    if (!year.HasValue && root.TryGetProperty("release_date", out JsonElement date) &&
                        date.ValueKind != JsonValueKind.Null &&
                        (date.ValueKind != JsonValueKind.String || !string.IsNullOrEmpty(date.GetString())))
                        throw new InvalidDataException("Invalid Deezer release date");
                    Cache(key, year, year.HasValue ? SuccessCacheLifetime : MissCacheLifetime);
                    _warnings.ResetCategory(operation);
                    return year;
                }
                finally
                {
                    _rateGate.Release();
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Superseded by a newer track: do not cache this as a miss or an error.
                throw;
            }
            catch (Exception ex)
            {
                _warnings.WarnSafe(operation, operation, ex);
                Cache(key, null, ErrorCacheLifetime);
                return null;
            }
        }

        private void Cache(string key, int? year, TimeSpan lifetime)
        {
            lock (_sync)
            {
                DateTime now = UtcNow;
                RemoveExpiredLocked(now);
                _cache[key] = new CacheEntry(year, now.Add(lifetime), ++_cacheSequence);
                while (_cache.Count > MaxCacheEntries)
                {
                    string oldestKey = null;
                    long oldestSequence = long.MaxValue;
                    foreach (KeyValuePair<string, CacheEntry> entry in _cache)
                    {
                        if (entry.Value.Sequence < oldestSequence)
                        {
                            oldestSequence = entry.Value.Sequence;
                            oldestKey = entry.Key;
                        }
                    }
                    if (oldestKey == null) break;
                    _cache.Remove(oldestKey);
                }
            }
        }

        private void RemoveExpiredLocked(DateTime now)
        {
            List<string> expired = null;
            foreach (KeyValuePair<string, CacheEntry> entry in _cache)
            {
                if (entry.Value.ExpiresUtc <= now)
                {
                    if (expired == null) expired = new List<string>();
                    expired.Add(entry.Key);
                }
            }
            if (expired == null) return;
            foreach (string key in expired) _cache.Remove(key);
        }

        private async Task<JsonDocument> GetJsonAsync(string url, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TimeSpan wait = NextRequestDelay();
            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait, _timeProvider, cancellationToken);
            }
            cancellationToken.ThrowIfCancellationRequested();
            _lastRequestTimestamp = _timeProvider.GetTimestamp();
            _hasRequested = true;
            string json = await _http.GetStringAsync(url, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return JsonDocument.Parse(json);
        }

        // The spacing is measured with the provider's monotonic timestamp: changing the wall
        // clock (forward or backward) neither skips the spacing nor stretches it, and the delay
        // stays a TimeSpan rather than an int conversion that could overflow.
        private TimeSpan NextRequestDelay()
        {
            if (!_hasRequested) return TimeSpan.Zero;
            TimeSpan elapsed = _timeProvider.GetElapsedTime(_lastRequestTimestamp);
            if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;
            TimeSpan wait = RequestSpacing - elapsed;
            return wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
        }

        internal static string BuildSearchQuery(TrackInfo info)
        {
            if (info == null) return string.Empty;
            string title = BuildTitleQuery(info);
            if (title.Length == 0) return string.Empty;
            string artist = (info.Artist ?? string.Empty).Trim();
            return artist.Length == 0 ? title : title + " " + artist;
        }

        internal static string BuildTitleQuery(TrackInfo info)
        {
            if (info == null) return string.Empty;
            string title = (info.Title ?? string.Empty).Trim();
            return Theme.Normalize(title).Length == 0 ? string.Empty : title;
        }

        private static JsonElement SearchRows(JsonElement root)
        {
            if (root.ValueKind != JsonValueKind.Object || root.TryGetProperty("error", out _) ||
                !root.TryGetProperty("data", out JsonElement rows) || rows.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("Invalid Deezer search response");
            return rows;
        }

        private static bool HasSearchResults(JsonElement rows)
        {
            foreach (JsonElement row in rows.EnumerateArray())
                if (row.ValueKind == JsonValueKind.Object) return true;
            return false;
        }

        internal static string FindAlbumId(string json, TrackInfo info)
        {
            if (string.IsNullOrEmpty(json) || info == null) return null;
            using (JsonDocument document = JsonDocument.Parse(json))
            {
                JsonElement root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object ||
                    !root.TryGetProperty("data", out JsonElement rows) ||
                    rows.ValueKind != JsonValueKind.Array)
                {
                    return null;
                }
                return FindAlbumId(rows, info);
            }
        }

        private static string FindAlbumId(JsonElement rows, TrackInfo info)
        {
            string wantedTitle = Theme.Normalize(info.Title);
            string wantedArtist = Theme.Normalize(info.Artist);
            string wantedAlbum = Theme.Normalize(info.Album);

            string bestId = null;
            int bestScore = -1;
            foreach (JsonElement row in rows.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Object) continue;

                string candidateTitle = Theme.Normalize(ReadString(row, "title"));
                if (!TitleMatches(wantedTitle, candidateTitle)) continue;

                string candidateArtist = string.Empty;
                if (row.TryGetProperty("artist", out JsonElement artist) &&
                    artist.ValueKind == JsonValueKind.Object)
                {
                    candidateArtist = Theme.Normalize(ReadString(artist, "name"));
                }

                // An artistless local track is a wildcard: skip the artist filter, but do not
                // award artist points for the missing field.
                bool artistExact = false;
                if (wantedArtist.Length > 0)
                {
                    if (!ArtistMatches(wantedArtist, candidateArtist)) continue;
                    artistExact = candidateArtist == wantedArtist;
                }

                if (!row.TryGetProperty("album", out JsonElement album) ||
                    album.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                // The album is optional. A missing album on either side is not a mismatch and
                // is not worth points; two present albums still have to match.
                bool albumExact = false;
                string candidateAlbum = Theme.Normalize(ReadString(album, "title"));
                if (wantedAlbum.Length > 0 && candidateAlbum.Length > 0)
                {
                    if (!TitleMatches(wantedAlbum, candidateAlbum)) continue;
                    albumExact = candidateAlbum == wantedAlbum;
                }

                string id = ReadString(album, "id");
                if (string.IsNullOrEmpty(id)) continue;

                int score = 0;
                if (candidateTitle == wantedTitle) score += ScoreTitleExact;
                if (artistExact) score += ScoreArtistExact;
                if (albumExact) score += ScoreAlbumExact;
                if (score > bestScore)
                {
                    bestScore = score;
                    bestId = id;
                }
            }
            return bestId;
        }

        internal static int? ParseAlbumYear(string json, DateTime? utcNow = null)
        {
            if (string.IsNullOrEmpty(json)) return null;
            using (JsonDocument document = JsonDocument.Parse(json))
            {
                JsonElement root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return null;
                return ParseDateYear(ReadString(root, "release_date"), utcNow);
            }
        }

        private static bool TitleMatches(string wanted, string candidate)
        {
            if (wanted.Length == 0 || candidate.Length == 0) return false;
            if (string.Equals(wanted, candidate, StringComparison.Ordinal)) return true;
            return HasTokenAlignedContainment(wanted, candidate);
        }

        private static bool ArtistMatches(string wanted, string candidate)
        {
            if (wanted.Length == 0) return true;
            if (candidate.Length == 0) return false;
            if (string.Equals(wanted, candidate, StringComparison.Ordinal)) return true;
            return HasTokenAlignedContainment(wanted, candidate);
        }

        // Annotation handling: one side may be a whole-token run of the other, for example
        // "song" in "song live" or "song remastered 2011". The shorter side must be long enough
        // to identify a title and must start and end on token boundaries, so "song" does not
        // match "songs", "songbird" or a substring in the middle of another word.
        private static bool HasTokenAlignedContainment(string left, string right)
        {
            string shorter = left.Length <= right.Length ? left : right;
            string longer = left.Length <= right.Length ? right : left;
            if (shorter.Length < MinPartialMatchLength) return false;
            int index = longer.IndexOf(shorter, StringComparison.Ordinal);
            while (index >= 0)
            {
                int end = index + shorter.Length;
                bool startsAtBoundary = index == 0 || longer[index - 1] == ' ';
                bool endsAtBoundary = end == longer.Length || longer[end] == ' ';
                if (startsAtBoundary && endsAtBoundary) return true;
                index = longer.IndexOf(shorter, index + 1, StringComparison.Ordinal);
            }
            return false;
        }

        private static string ReadString(JsonElement parent, string key)
        {
            if (parent.ValueKind != JsonValueKind.Object ||
                !parent.TryGetProperty(key, out JsonElement value))
            {
                return string.Empty;
            }
            if (value.ValueKind == JsonValueKind.String) return value.GetString() ?? string.Empty;
            if (value.ValueKind == JsonValueKind.Number) return value.ToString();
            return string.Empty;
        }

        internal static int? ParseDateYear(string date, DateTime? utcNow = null)
        {
            if (string.IsNullOrEmpty(date) || date.Length < 4) return null;
            if (!int.TryParse(date.Substring(0, 4), out int year)) return null;
            int max = (utcNow ?? DateTime.UtcNow).Year + 1;
            if (year < 1900 || year > max) return null;
            return year;
        }

        public void Dispose()
        {
            _http.Dispose();
            _rateGate.Dispose();
        }
    }
}
