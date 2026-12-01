using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Serilog;

namespace NowPlaying
{
    internal sealed class ReleaseYearLookup : IDisposable
    {
        private const string SearchEndpoint = "https://api.deezer.com/search";
        private const string AlbumEndpoint = "https://api.deezer.com/album/";
        private const string UserAgent = "NowPlaying/1.0 (Windows tray app)";

        private readonly HttpClient _http;
        private readonly object _sync = new object();
        private readonly Dictionary<string, CacheEntry> _cache = new Dictionary<string, CacheEntry>(StringComparer.Ordinal);
        private readonly HashSet<string> _inFlight = new HashSet<string>(StringComparer.Ordinal);
        private readonly SemaphoreSlim _rateGate = new SemaphoreSlim(1, 1);
        private DateTime _lastRequestUtc = DateTime.MinValue;

        public bool Enabled { get; set; }

        public ReleaseYearLookup()
        {
            var handler = new HttpClientHandler
            {
                AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate
            };
            _http = new HttpClient(handler);
            _http.Timeout = TimeSpan.FromSeconds(8);
            _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", UserAgent);
            _http.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json");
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

        public async Task<int?> LookupAsync(TrackInfo info)
        {
            if (!Enabled || info == null || !info.HasSession) return null;
            string key = info.Key;
            if (string.IsNullOrEmpty(key)) return null;

            lock (_sync)
            {
                if (_cache.TryGetValue(key, out CacheEntry cached) && cached.ExpiresUtc > DateTime.UtcNow)
                {
                    return cached.Year;
                }
            }

            try
            {
                await _rateGate.WaitAsync();
                try
                {
                    string searchUrl = SearchEndpoint + "?q=" +
                                       Uri.EscapeDataString(BuildSearchQuery(info)) + "&limit=10";
                    string searchJson = await GetJsonAsync(searchUrl);
                    string albumId = FindAlbumId(searchJson, info);
                    if (string.IsNullOrEmpty(albumId))
                    {
                        Cache(key, null, TimeSpan.FromMinutes(15));
                        return null;
                    }

                    string albumJson = await GetJsonAsync(AlbumEndpoint + Uri.EscapeDataString(albumId));
                    int? year = ParseAlbumYear(albumJson);
                    Cache(key, year, year.HasValue ? TimeSpan.FromHours(12) : TimeSpan.FromMinutes(15));
                    return year;
                }
                finally
                {
                    _rateGate.Release();
                }
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Release-year lookup failed");
                Cache(key, null, TimeSpan.FromMinutes(5));
                return null;
            }
        }

        private void Cache(string key, int? year, TimeSpan lifetime)
        {
            lock (_sync)
            {
                _cache[key] = new CacheEntry(year, DateTime.UtcNow.Add(lifetime));
            }
        }

        private async Task<string> GetJsonAsync(string url)
        {
            double waitMs = 1100 - (DateTime.UtcNow - _lastRequestUtc).TotalMilliseconds;
            if (waitMs > 0)
            {
                await Task.Delay((int)waitMs);
            }
            _lastRequestUtc = DateTime.UtcNow;
            return await _http.GetStringAsync(url);
        }

        internal static string BuildSearchQuery(TrackInfo info)
        {
            string title = (info.Title ?? string.Empty).Trim();
            string artist = (info.Artist ?? string.Empty).Trim();
            return title + " " + artist;
        }

        internal static string FindAlbumId(string json, TrackInfo info)
        {
            if (string.IsNullOrEmpty(json)) return null;
            using (JsonDocument document = JsonDocument.Parse(json))
            {
                JsonElement root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object ||
                    !root.TryGetProperty("data", out JsonElement rows) ||
                    rows.ValueKind != JsonValueKind.Array)
                {
                    return null;
                }

                string wantedTitle = Theme.Normalize(info.Title);
                string wantedArtist = Theme.Normalize(info.Artist);
                string wantedAlbum = Theme.Normalize(info.Album);

                string bestId = null;
                int bestScore = -1;
                foreach (JsonElement row in rows.EnumerateArray())
                {
                    if (row.ValueKind != JsonValueKind.Object) continue;
                    string candidateTitle = Theme.Normalize(ReadString(row, "title"));
                    if (!Matches(wantedTitle, candidateTitle)) continue;

                    string candidateArtist = string.Empty;
                    if (row.TryGetProperty("artist", out JsonElement artist) &&
                        artist.ValueKind == JsonValueKind.Object)
                    {
                        candidateArtist = Theme.Normalize(ReadString(artist, "name"));
                    }
                    if (!Matches(wantedArtist, candidateArtist)) continue;

                    if (!row.TryGetProperty("album", out JsonElement album) ||
                        album.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    string candidateAlbum = Theme.Normalize(ReadString(album, "title"));
                    if (wantedAlbum.Length > 0 && candidateAlbum.Length > 0 &&
                        !Matches(wantedAlbum, candidateAlbum))
                    {
                        continue;
                    }

                    string id = ReadString(album, "id");
                    if (string.IsNullOrEmpty(id)) continue;

                    int score = 0;
                    if (candidateTitle == wantedTitle) score += 2;
                    if (candidateArtist == wantedArtist) score += 2;
                    if (candidateAlbum == wantedAlbum) score += 3;
                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestId = id;
                    }
                }
                return bestId;
            }
        }

        internal static int? ParseAlbumYear(string json)
        {
            if (string.IsNullOrEmpty(json)) return null;
            using (JsonDocument document = JsonDocument.Parse(json))
            {
                JsonElement root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return null;
                return ParseDateYear(ReadString(root, "release_date"));
            }
        }

        private static bool Matches(string wanted, string candidate)
        {
            if (wanted.Length == 0 || candidate.Length == 0) return false;
            return wanted == candidate || wanted.Contains(candidate) || candidate.Contains(wanted);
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

        internal static int? ParseDateYear(string date)
        {
            if (string.IsNullOrEmpty(date) || date.Length < 4) return null;
            if (!int.TryParse(date.Substring(0, 4), out int year)) return null;
            int max = DateTime.UtcNow.Year + 1;
            if (year < 1900 || year > max) return null;
            return year;
        }

        public void Dispose()
        {
            _http.Dispose();
            _rateGate.Dispose();
        }

        private sealed class CacheEntry
        {
            public readonly int? Year;
            public readonly DateTime ExpiresUtc;

            public CacheEntry(int? year, DateTime expiresUtc)
            {
                Year = year;
                ExpiresUtc = expiresUtc;
            }
        }
    }
}
