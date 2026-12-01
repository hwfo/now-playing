using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Serilog;

namespace NowPlaying
{
    internal enum PlayerCommandOutcome
    {
        Accepted,
        PremiumRequired,
        NoActiveDevice,
        RateLimited,
        Rejected
    }

    internal sealed class SpotifyClient : IDisposable
    {
        internal const string RedirectUri = "http://127.0.0.1:8765/callback";
        private const string AuthorizeEndpoint = "https://accounts.spotify.com/authorize";
        private const string TokenEndpoint = "https://accounts.spotify.com/api/token";
        private const string PlayerEndpoint = "https://api.spotify.com/v1/me/player";
        private const string PlaybackEndpoint = PlayerEndpoint + "?additional_types=track";
        private const string Scopes =
            "user-read-currently-playing user-read-playback-state user-modify-playback-state";

        private readonly AppConfig _config;
        private readonly MediaCache _cache;
        private readonly HttpClient _http;
        private readonly SemaphoreSlim _tokenGate = new SemaphoreSlim(1, 1);

        private string _accessToken;
        private DateTime _accessTokenExpiresUtc = DateTime.MinValue;
        private DateTime _rateLimitedUntil = DateTime.MinValue;
        private int _rateLimitBackoffSeconds = 60;
        private string _cachedCoverUrl;
        private byte[] _cachedCoverBytes;
        private string _grantedScopes;

        public SpotifyClient(AppConfig config, MediaCache cache = null)
        {
            _config = config;
            _cache = cache;
            _grantedScopes = config.GrantedScopes ?? string.Empty;
            var handler = new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
            };
            _http = new HttpClient(handler);
            _http.Timeout = TimeSpan.FromSeconds(15);
            _http.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json");
        }

        public bool IsConnected
        {
            get { return _config.HasSpotifyConnection; }
        }

        public bool IsRateLimited
        {
            get { return DateTime.UtcNow < _rateLimitedUntil; }
        }

        public bool CanControlPlayback
        {
            get
            {
                if (string.IsNullOrEmpty(_grantedScopes)) return true;
                return _grantedScopes.IndexOf("user-modify-playback-state", StringComparison.Ordinal) >= 0;
            }
        }

        public bool NeedsReconnect
        {
            get { return IsConnected && !string.IsNullOrEmpty(_grantedScopes) && !CanControlPlayback; }
        }

        public async Task<bool> ConnectAsync(string clientId)
        {
            clientId = (clientId ?? string.Empty).Trim();
            if (clientId.Length < 16 || clientId.Length > 128)
            {
                throw new InvalidOperationException("Paste the Client ID from your Spotify app (it is usually 32 characters).");
            }

            string verifier = CreateCodeVerifier();
            string challenge = CreateCodeChallenge(verifier);
            string state = CreateCodeVerifier();
            string authorizeUrl = BuildAuthorizeUrl(clientId, challenge, state);

            var listener = new TcpListener(IPAddress.Loopback, 8765);
            try
            {
                listener.Start();
            }
            catch (SocketException ex)
            {
                throw new InvalidOperationException(
                    "Port 8765 is already in use, so the Spotify login callback cannot start. Close the other program using that port and try again.",
                    ex);
            }

            try
            {
                try
                {
                    Process.Start(new ProcessStartInfo(authorizeUrl) { UseShellExecute = true });
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException("Could not open your web browser for Spotify login.", ex);
                }

                string code = await WaitForCallbackAsync(listener, state);
                if (string.IsNullOrEmpty(code))
                {
                    throw new InvalidOperationException("Spotify login was not completed. Nothing was changed.");
                }

                TokenResponse token = await ExchangeAuthorizationCodeAsync(clientId, code, verifier);
                _config.SpotifyClientId = clientId;
                _config.SetRefreshToken(token.RefreshToken);
                _config.Save();
                ApplyToken(token);
                _rateLimitedUntil = DateTime.MinValue;
                return true;
            }
            finally
            {
                listener.Stop();
            }
        }

        public void Disconnect()
        {
            _config.ClearSpotifyConnection();
            _config.Save();
            _accessToken = null;
            _accessTokenExpiresUtc = DateTime.MinValue;
            _rateLimitedUntil = DateTime.MinValue;
            _rateLimitBackoffSeconds = 60;
            _cachedCoverUrl = null;
            _cachedCoverBytes = null;
            _grantedScopes = string.Empty;
        }

        public async Task<TrackInfo> GetNowPlayingAsync()
        {
            if (!IsConnected) return null;
            if (DateTime.UtcNow < _rateLimitedUntil) return null;

            try
            {
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    await EnsureAccessTokenAsync();
                    using (var request = new HttpRequestMessage(HttpMethod.Get, PlaybackEndpoint))
                    {
                        request.Headers.Authorization =
                            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _accessToken);
                        request.Headers.TryAddWithoutValidation("Cache-Control", "no-cache");
                        request.Headers.TryAddWithoutValidation("Pragma", "no-cache");
                        using (HttpResponseMessage response = await _http.SendAsync(request))
                        {
                            if (response.StatusCode == HttpStatusCode.Unauthorized && attempt == 0)
                            {
                                _accessToken = null;
                                _accessTokenExpiresUtc = DateTime.MinValue;
                                continue;
                            }

                            if (response.StatusCode == HttpStatusCode.NoContent)
                            {
                                ResetRateLimit();
                                var empty = TrackInfo.Empty();
                                empty.Source = "api";
                                empty.StatusMessage = "NO ACTIVE PLAYBACK";
                                return empty;
                            }

                            if ((int)response.StatusCode == 429)
                            {
                                ApplyRateLimit(response);
                                return null;
                            }

                            if (!response.IsSuccessStatusCode)
                            {
                                Log.Warning("Spotify returned HTTP {StatusCode} for playback state", (int)response.StatusCode);
                                return null;
                            }

                            string json = await response.Content.ReadAsStringAsync();
                            ResetRateLimit();
                            TrackInfo info = ParseNowPlaying(json);
                            if (info == null) return TrackInfo.Empty();
                            info.Source = "api";
                            if (_cache != null) _cache.TryEnrich(info);
                            if (!CanControlPlayback)
                            {
                                info.CanTogglePlayPause = false;
                                info.CanSkipNext = false;
                                info.CanSkipPrevious = false;
                            }
                            if (!info.HasCover && !string.IsNullOrEmpty(info.CoverUrl))
                            {
                                byte[] cached = _cache == null
                                    ? null
                                    : _cache.GetCover(info.Key, info.CoverUrl);
                                info.CoverBytes = cached ?? await GetCoverAsync(info.CoverUrl);
                            }
                            if (_cache != null) _cache.Put(info);
                            return info;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Spotify currently-playing request failed");
            }

            return null;
        }

        public Task<PlayerCommandOutcome> TogglePlayPauseAsync(bool isPlaying)
        {
            return SendPlayerCommandAsync(HttpMethod.Put, isPlaying ? "pause" : "play");
        }

        public Task<PlayerCommandOutcome> SkipNextAsync()
        {
            return SendPlayerCommandAsync(HttpMethod.Post, "next");
        }

        public Task<PlayerCommandOutcome> SkipPreviousAsync()
        {
            return SendPlayerCommandAsync(HttpMethod.Post, "previous");
        }

        private async Task<PlayerCommandOutcome> SendPlayerCommandAsync(HttpMethod method, string action)
        {
            if (!IsConnected) return PlayerCommandOutcome.Rejected;
            if (DateTime.UtcNow < _rateLimitedUntil) return PlayerCommandOutcome.RateLimited;

            try
            {
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    await EnsureAccessTokenAsync();
                    using (var request = new HttpRequestMessage(method, PlayerEndpoint + "/" + action))
                    {
                        request.Headers.Authorization =
                            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _accessToken);
                        if (method == HttpMethod.Put)
                        {
                            request.Content = new ByteArrayContent(Array.Empty<byte>());
                        }

                        using (HttpResponseMessage response = await _http.SendAsync(request))
                        {
                            if (response.StatusCode == HttpStatusCode.Unauthorized && attempt == 0)
                            {
                                _accessToken = null;
                                _accessTokenExpiresUtc = DateTime.MinValue;
                                continue;
                            }

                            if ((int)response.StatusCode == 429)
                            {
                                ApplyRateLimit(response);
                                Log.Warning("Spotify rate limited the {Command} command", action);
                                return PlayerCommandOutcome.RateLimited;
                            }

                            PlayerCommandOutcome outcome = ClassifyPlayerCommand(response.StatusCode);
                            if (outcome == PlayerCommandOutcome.Accepted)
                            {
                                ResetRateLimit();
                                return outcome;
                            }

                            Log.Warning("Spotify returned HTTP {StatusCode} for the {Command} command: {Detail} ({Outcome})",
                                (int)response.StatusCode, action, await ReadCommandErrorAsync(response), outcome);
                            return outcome;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Spotify playback command failed");
            }

            return PlayerCommandOutcome.Rejected;
        }

        internal static PlayerCommandOutcome ClassifyPlayerCommand(HttpStatusCode status)
        {
            int code = (int)status;
            if (code >= 200 && code < 300) return PlayerCommandOutcome.Accepted;
            switch (code)
            {
                case 403:
                    return PlayerCommandOutcome.PremiumRequired;
                case 404:
                    return PlayerCommandOutcome.NoActiveDevice;
                case 429:
                    return PlayerCommandOutcome.RateLimited;
                default:
                    return PlayerCommandOutcome.Rejected;
            }
        }

        private static async Task<string> ReadCommandErrorAsync(HttpResponseMessage response)
        {
            try
            {
                string json = await response.Content.ReadAsStringAsync();
                if (string.IsNullOrWhiteSpace(json)) return "no details";

                using (JsonDocument document = JsonDocument.Parse(json))
                {
                    JsonElement root = document.RootElement;
                    if (root.ValueKind == JsonValueKind.Object &&
                        root.TryGetProperty("error", out JsonElement error))
                    {
                        if (error.ValueKind == JsonValueKind.Object)
                        {
                            string message = ReadString(error, "message");
                            string reason = ReadString(error, "reason");
                            if (!string.IsNullOrEmpty(message) && !string.IsNullOrEmpty(reason))
                            {
                                return message + " (" + reason + ")";
                            }
                            if (!string.IsNullOrEmpty(message)) return message;
                            if (!string.IsNullOrEmpty(reason)) return reason;
                        }
                        else if (error.ValueKind == JsonValueKind.String)
                        {
                            return error.GetString() ?? "no details";
                        }
                    }
                }
            }
            catch
            {
            }
            return "no details";
        }

        private async Task<byte[]> GetCoverAsync(string url)
        {
            if (string.Equals(url, _cachedCoverUrl, StringComparison.Ordinal) && _cachedCoverBytes != null)
            {
                return _cachedCoverBytes;
            }

            byte[] bytes = await TryDownloadAsync(url);
            if (bytes != null && bytes.Length > 0)
            {
                _cachedCoverUrl = url;
                _cachedCoverBytes = bytes;
            }
            return bytes;
        }

        private async Task<byte[]> TryDownloadAsync(string url)
        {
            try
            {
                using (HttpResponseMessage response = await _http.GetAsync(url))
                {
                    if (!response.IsSuccessStatusCode) return null;
                    return await response.Content.ReadAsByteArrayAsync();
                }
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Could not download the Spotify cover");
                return null;
            }
        }

        private void ApplyRateLimit(HttpResponseMessage response)
        {
            int seconds = 60;
            var retryAfter = response.Headers.RetryAfter;
            if (retryAfter != null)
            {
                if (retryAfter.Delta.HasValue)
                {
                    seconds = (int)Math.Ceiling(retryAfter.Delta.Value.TotalSeconds);
                }
                else if (retryAfter.Date.HasValue)
                {
                    seconds = (int)Math.Ceiling((retryAfter.Date.Value - DateTimeOffset.UtcNow).TotalSeconds);
                }
            }

            seconds = Math.Max(seconds, _rateLimitBackoffSeconds);
            seconds = Math.Max(60, Math.Min(300, seconds));
            _rateLimitedUntil = DateTime.UtcNow.AddSeconds(seconds);
            _rateLimitBackoffSeconds = Math.Min(300, Math.Max(60, _rateLimitBackoffSeconds * 2));
            Log.Warning("Spotify rate limit reached; backing off for {Seconds} seconds", seconds);
        }

        private void ResetRateLimit()
        {
            _rateLimitedUntil = DateTime.MinValue;
            _rateLimitBackoffSeconds = 60;
        }

        private async Task EnsureAccessTokenAsync()
        {
            if (!string.IsNullOrEmpty(_accessToken) && DateTime.UtcNow < _accessTokenExpiresUtc)
            {
                return;
            }

            await _tokenGate.WaitAsync();
            try
            {
                if (!string.IsNullOrEmpty(_accessToken) && DateTime.UtcNow < _accessTokenExpiresUtc)
                {
                    return;
                }

                string refreshToken = _config.GetRefreshToken();
                if (string.IsNullOrEmpty(refreshToken))
                {
                    throw new InvalidOperationException("Spotify is not connected. Open Settings and connect your account.");
                }

                var form = new Dictionary<string, string>
                {
                    { "grant_type", "refresh_token" },
                    { "refresh_token", refreshToken },
                    { "client_id", _config.SpotifyClientId }
                };

                TokenResponse token = await PostTokenRequestAsync(form);
                ApplyToken(token);
                if (!string.IsNullOrEmpty(token.RefreshToken))
                {
                    _config.SetRefreshToken(token.RefreshToken);
                    _config.Save();
                }
            }
            finally
            {
                _tokenGate.Release();
            }
        }

        private async Task<TokenResponse> ExchangeAuthorizationCodeAsync(string clientId, string code, string verifier)
        {
            var form = new Dictionary<string, string>
            {
                { "grant_type", "authorization_code" },
                { "code", code },
                { "redirect_uri", RedirectUri },
                { "client_id", clientId },
                { "code_verifier", verifier }
            };
            return await PostTokenRequestAsync(form);
        }

        private async Task<TokenResponse> PostTokenRequestAsync(Dictionary<string, string> form)
        {
            using (var content = new FormUrlEncodedContent(form))
            using (HttpResponseMessage response = await _http.PostAsync(TokenEndpoint, content))
            {
                string json = await response.Content.ReadAsStringAsync();
                if (!response.IsSuccessStatusCode)
                {
                    throw new InvalidOperationException("Spotify rejected the login: " + ReadSpotifyError(json));
                }

                using (JsonDocument document = JsonDocument.Parse(json))
                {
                    JsonElement root = document.RootElement;
                    var token = new TokenResponse
                    {
                        AccessToken = ReadString(root, "access_token"),
                        RefreshToken = ReadString(root, "refresh_token"),
                        ExpiresIn = ReadInt(root, "expires_in", 3600),
                        Scope = ReadString(root, "scope")
                    };
                    if (string.IsNullOrEmpty(token.AccessToken))
                    {
                        throw new InvalidOperationException("Spotify did not return an access token.");
                    }
                    return token;
                }
            }
        }

        private void ApplyToken(TokenResponse token)
        {
            _accessToken = token.AccessToken;
            int seconds = token.ExpiresIn > 120 ? token.ExpiresIn - 60 : token.ExpiresIn;
            _accessTokenExpiresUtc = DateTime.UtcNow.AddSeconds(Math.Max(30, seconds));

            if (!string.IsNullOrEmpty(token.Scope) &&
                !string.Equals(_grantedScopes, token.Scope, StringComparison.Ordinal))
            {
                _grantedScopes = token.Scope;
                _config.GrantedScopes = token.Scope;
                _config.Save();
            }
        }

        internal static string BuildAuthorizeUrl(string clientId, string challenge, string state)
        {
            return AuthorizeEndpoint +
                   "?client_id=" + Uri.EscapeDataString(clientId) +
                   "&response_type=code" +
                   "&redirect_uri=" + Uri.EscapeDataString(RedirectUri) +
                   "&scope=" + Uri.EscapeDataString(Scopes) +
                   "&code_challenge_method=S256" +
                   "&code_challenge=" + Uri.EscapeDataString(challenge) +
                   "&state=" + Uri.EscapeDataString(state);
        }

        internal static string CreateCodeVerifier()
        {
            byte[] bytes = new byte[64];
            using (var rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(bytes);
            }
            return Base64Url(bytes);
        }

        internal static string CreateCodeChallenge(string verifier)
        {
            using (var sha = SHA256.Create())
            {
                return Base64Url(sha.ComputeHash(Encoding.ASCII.GetBytes(verifier)));
            }
        }

        internal static string Base64Url(byte[] bytes)
        {
            return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        private static async Task<string> WaitForCallbackAsync(TcpListener listener, string expectedState)
        {
            Task<TcpClient> acceptTask = listener.AcceptTcpClientAsync();
            Task timeoutTask = Task.Delay(TimeSpan.FromMinutes(3));
            Task completed = await Task.WhenAny(acceptTask, timeoutTask);
            if (completed != acceptTask)
            {
                _ = acceptTask.ContinueWith(t => { _ = t.Exception; },
                    TaskContinuationOptions.OnlyOnFaulted);
                return null;
            }

            using (TcpClient client = await acceptTask)
            using (NetworkStream stream = client.GetStream())
            {
                var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, true);
                string requestLine = await reader.ReadLineAsync();
                string header;
                while (!string.IsNullOrEmpty(header = await reader.ReadLineAsync()))
                {
                }

                if (string.IsNullOrEmpty(requestLine))
                {
                    return null;
                }

                string[] parts = requestLine.Split(' ');
                if (parts.Length < 2)
                {
                    return null;
                }

                if (!Uri.TryCreate("http://127.0.0.1" + parts[1], UriKind.Absolute, out Uri requestUri))
                {
                    return null;
                }

                Dictionary<string, string> query = ParseQuery(requestUri.Query);
                query.TryGetValue("code", out string code);
                query.TryGetValue("state", out string state);
                query.TryGetValue("error", out string error);

                bool success = string.IsNullOrEmpty(error) &&
                               !string.IsNullOrEmpty(code) &&
                               string.Equals(state, expectedState, StringComparison.Ordinal);

                string body = success
                    ? "<!doctype html><html><head><meta charset=\"utf-8\"><title>Now Playing</title></head>" +
                      "<body style=\"margin:0;background:#111;color:#f5f5f5;font-family:Segoe UI,Arial,sans-serif;" +
                      "display:flex;align-items:center;justify-content:center;height:100vh\">" +
                      "<div style=\"text-align:center;max-width:420px;padding:32px\">" +
                      "<div style=\"width:56px;height:56px;border-radius:50%;background:#1ed760;margin:0 auto 20px\"></div>" +
                      "<h1 style=\"font-size:22px;font-weight:600;margin:0 0 10px\">Spotify connected</h1>" +
                      "<p style=\"color:#b3b3b3;line-height:1.5\">You can close this tab and return to Now Playing.</p>" +
                      "</div></body></html>"
                    : "<!doctype html><html><head><meta charset=\"utf-8\"><title>Now Playing</title></head>" +
                      "<body style=\"margin:0;background:#111;color:#f5f5f5;font-family:Segoe UI,Arial,sans-serif;" +
                      "display:flex;align-items:center;justify-content:center;height:100vh\">" +
                      "<div style=\"text-align:center;max-width:420px;padding:32px\">" +
                      "<h1 style=\"font-size:22px;font-weight:600;margin:0 0 10px\">Spotify was not connected</h1>" +
                      "<p style=\"color:#b3b3b3;line-height:1.5\">Return to Now Playing and try again.</p>" +
                      "</div></body></html>";

                byte[] payload = Encoding.UTF8.GetBytes(body);
                string responseHeaders =
                    "HTTP/1.1 200 OK\r\n" +
                    "Content-Type: text/html; charset=utf-8\r\n" +
                    "Content-Length: " + payload.Length + "\r\n" +
                    "Connection: close\r\n\r\n";
                byte[] headerBytes = Encoding.ASCII.GetBytes(responseHeaders);
                await stream.WriteAsync(headerBytes, 0, headerBytes.Length);
                await stream.WriteAsync(payload, 0, payload.Length);
                await stream.FlushAsync();

                return success ? code : null;
            }
        }

        internal static Dictionary<string, string> ParseQuery(string query)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            if (string.IsNullOrEmpty(query)) return result;
            string text = query.TrimStart('?');
            foreach (string part in text.Split('&'))
            {
                if (part.Length == 0) continue;
                int equals = part.IndexOf('=');
                string key = equals >= 0 ? part.Substring(0, equals) : part;
                string value = equals >= 0 ? part.Substring(equals + 1) : string.Empty;
                key = Uri.UnescapeDataString(key.Replace("+", " "));
                value = Uri.UnescapeDataString(value.Replace("+", " "));
                result[key] = value;
            }
            return result;
        }

        internal static TrackInfo ParseNowPlaying(string json)
        {
            if (string.IsNullOrEmpty(json)) return null;
            using (JsonDocument document = JsonDocument.Parse(json))
            {
                JsonElement root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return TrackInfo.Empty();

                bool isPlaying = ReadBool(root, "is_playing", false);
                int progressMs = ReadInt(root, "progress_ms", 0);
                string playingType = ReadString(root, "currently_playing_type");
                string deviceName = string.Empty;
                if (root.TryGetProperty("device", out JsonElement device) &&
                    device.ValueKind == JsonValueKind.Object)
                {
                    deviceName = ReadString(device, "name");
                }

                JsonElement item = default;
                if (!root.TryGetProperty("item", out item) ||
                    item.ValueKind == JsonValueKind.Null ||
                    item.ValueKind != JsonValueKind.Object)
                {
                    if (string.Equals(playingType, "ad", StringComparison.OrdinalIgnoreCase))
                    {
                        return new TrackInfo
                        {
                            HasSession = true,
                            Source = "api",
                            Title = "Advertisement",
                            Artist = "Spotify",
                            Album = string.Empty,
                            IsPlaying = isPlaying,
                            Progress = 0,
                            DeviceName = deviceName,
                            CanTogglePlayPause = true,
                            CanSkipNext = true,
                            CanSkipPrevious = true
                        };
                    }
                    return TrackInfo.Empty();
                }

                string title = ReadString(item, "name");
                string artist = ReadArtists(item);
                string albumName = string.Empty;
                string releaseDate = string.Empty;
                string coverUrl = string.Empty;

                if (item.TryGetProperty("album", out JsonElement album) &&
                    album.ValueKind == JsonValueKind.Object)
                {
                    albumName = ReadString(album, "name");
                    releaseDate = ReadString(album, "release_date");
                    coverUrl = BestImage(album);
                }
                else if (item.TryGetProperty("show", out JsonElement show) &&
                         show.ValueKind == JsonValueKind.Object)
                {
                    albumName = ReadString(show, "name");
                    coverUrl = BestImage(show);
                    if (string.IsNullOrEmpty(artist)) artist = ReadString(show, "publisher");
                }

                int durationMs = ReadInt(item, "duration_ms", 0);
                double progress = durationMs > 0
                    ? Math.Max(0, Math.Min(1, (double)progressMs / durationMs))
                    : 0;

                bool disallowPausing = IsDisallowed(root, "pausing");
                bool disallowResuming = IsDisallowed(root, "resuming");
                bool disallowNext = IsDisallowed(root, "skipping_next");
                bool disallowPrevious = IsDisallowed(root, "skipping_prev");

                return new TrackInfo
                {
                    HasSession = true,
                    Source = "api",
                    Title = title,
                    Artist = artist,
                    Album = albumName,
                    Year = ReleaseYearLookup.ParseDateYear(releaseDate),
                    IsPlaying = isPlaying,
                    Progress = progress,
                    DeviceName = deviceName,
                    CoverUrl = coverUrl,
                    CanTogglePlayPause = isPlaying ? !disallowPausing : !disallowResuming,
                    CanSkipNext = !disallowNext,
                    CanSkipPrevious = !disallowPrevious
                };
            }
        }

        private static string ReadArtists(JsonElement item)
        {
            if (!item.TryGetProperty("artists", out JsonElement artists) ||
                artists.ValueKind != JsonValueKind.Array)
            {
                return string.Empty;
            }

            var names = new List<string>();
            foreach (JsonElement artist in artists.EnumerateArray())
            {
                string name = ReadString(artist, "name");
                if (!string.IsNullOrEmpty(name)) names.Add(name);
            }
            return string.Join(", ", names);
        }

        private static string BestImage(JsonElement parent)
        {
            if (!parent.TryGetProperty("images", out JsonElement images) ||
                images.ValueKind != JsonValueKind.Array)
            {
                return string.Empty;
            }

            string bestUrl = string.Empty;
            int bestWidth = -1;
            foreach (JsonElement image in images.EnumerateArray())
            {
                string url = ReadString(image, "url");
                int width = ReadInt(image, "width", 0);
                if (!string.IsNullOrEmpty(url) && width > bestWidth)
                {
                    bestWidth = width;
                    bestUrl = url;
                }
            }
            return bestUrl;
        }

        private static bool IsDisallowed(JsonElement root, string action)
        {
            if (!root.TryGetProperty("actions", out JsonElement actions) ||
                actions.ValueKind != JsonValueKind.Object ||
                !actions.TryGetProperty("disallows", out JsonElement disallows) ||
                disallows.ValueKind != JsonValueKind.Object)
            {
                return false;
            }
            if (!disallows.TryGetProperty(action, out JsonElement value)) return false;
            return value.ValueKind == JsonValueKind.True;
        }

        private static string ReadSpotifyError(string json)
        {
            try
            {
                using (JsonDocument document = JsonDocument.Parse(json))
                {
                    JsonElement root = document.RootElement;
                    string description = ReadString(root, "error_description");
                    if (!string.IsNullOrEmpty(description)) return description;
                    string error = ReadString(root, "error");
                    if (!string.IsNullOrEmpty(error)) return error;
                }
            }
            catch
            {
            }
            return "unknown error";
        }

        private static string ReadString(JsonElement parent, string key)
        {
            if (parent.ValueKind != JsonValueKind.Object ||
                !parent.TryGetProperty(key, out JsonElement value) ||
                value.ValueKind != JsonValueKind.String)
            {
                return string.Empty;
            }
            return value.GetString() ?? string.Empty;
        }

        private static int ReadInt(JsonElement parent, string key, int fallback)
        {
            if (parent.ValueKind != JsonValueKind.Object ||
                !parent.TryGetProperty(key, out JsonElement value))
            {
                return fallback;
            }
            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int parsed)) return parsed;
            int result;
            return int.TryParse(value.ToString(), out result) ? result : fallback;
        }

        private static bool ReadBool(JsonElement parent, string key, bool fallback)
        {
            if (parent.ValueKind != JsonValueKind.Object ||
                !parent.TryGetProperty(key, out JsonElement value))
            {
                return fallback;
            }
            if (value.ValueKind == JsonValueKind.True) return true;
            if (value.ValueKind == JsonValueKind.False) return false;
            return fallback;
        }

        public void Dispose()
        {
            _http.Dispose();
            _tokenGate.Dispose();
        }

        private sealed class TokenResponse
        {
            public string AccessToken;
            public string RefreshToken;
            public int ExpiresIn;
            public string Scope;
        }
    }
}
