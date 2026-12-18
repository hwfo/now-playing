using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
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

    internal enum SpotifyActionOutcome
    {
        Accepted,
        NotConnected,
        MissingPermission,
        RateLimited,
        Rejected
    }

    // Result of adding or removing a track: whether Spotify accepted the change and the playlist
    // snapshot_id its response reported. The snapshot is empty when the response did not include
    // one, in which case the caller must re-read the playlist instead of trusting an old snapshot.
    internal sealed class PlaylistMutationResult
    {
        public PlaylistMutationResult(SpotifyActionOutcome outcome, string snapshotId)
        {
            Outcome = outcome;
            SnapshotId = snapshotId ?? string.Empty;
        }

        public SpotifyActionOutcome Outcome { get; }
        public string SnapshotId { get; }
    }

    // Result of reading one playlist's item list. A null result means the read failed (network,
    // authentication, permission or rate limit). Complete is false when the 400-page/20,000-item
    // guard was reached or a page ended before the server-reported total was read, so callers must
    // not mark the playlist's membership known-complete from partial ids.
    internal sealed class PlaylistTrackIdsResult
    {
        public PlaylistTrackIdsResult(IEnumerable<string> trackIds, bool complete, bool truncated)
        {
            TrackIds = new HashSet<string>(trackIds ?? Array.Empty<string>(), StringComparer.Ordinal);
            Complete = complete;
            Truncated = truncated || !complete;
        }

        public HashSet<string> TrackIds { get; }
        public bool Complete { get; }
        public bool Truncated { get; }
    }

    // Classification of one loopback OAuth callback request; see
    // SpotifyClient.ParseOAuthCallbackRequest.
    internal enum OAuthCallbackKind
    {
        CodeReceived,
        AccessDenied,
        LoginFailed,
        StateMismatch,
        MissingCode,
        WrongMethod,
        WrongPath,
        Malformed,
        TooLarge
    }

    // Pure result of validating a loopback request head against the expected OAuth state. Only a
    // "GET /callback" request is terminal: a valid code is exchanged, while a denied/failed/missing
    // code or mismatched state ends the flow with a clear, non-secret error. Other requests are
    // rejected with 400/404 and the listener keeps waiting.
    internal sealed class OAuthCallbackRequest
    {
        private OAuthCallbackRequest(OAuthCallbackKind kind, string code, bool isTerminal, int statusCode,
            string failureMessage)
        {
            Kind = kind;
            Code = code;
            IsTerminal = isTerminal;
            StatusCode = statusCode;
            FailureMessage = failureMessage;
        }

        public OAuthCallbackKind Kind { get; }

        public string Code { get; }

        public bool IsTerminal { get; }

        // HTTP status for the loopback response: 200 for a terminal /callback page, 400/404 for a
        // rejected request that is not a callback.
        public int StatusCode { get; }

        // Non-secret message for ConnectAsync when IsTerminal is true and Kind is not
        // CodeReceived. It never contains the code, state or verifier.
        public string FailureMessage { get; }

        internal static OAuthCallbackRequest Valid(string code)
        {
            return new OAuthCallbackRequest(OAuthCallbackKind.CodeReceived, code, true, 200, null);
        }

        internal static OAuthCallbackRequest Failure(OAuthCallbackKind kind, string failureMessage)
        {
            return new OAuthCallbackRequest(kind, null, true, 200, failureMessage);
        }

        internal static OAuthCallbackRequest Rejected(OAuthCallbackKind kind, int statusCode)
        {
            return new OAuthCallbackRequest(kind, null, false, statusCode, null);
        }
    }

    // Classification of a failed token-endpoint response; see
    // SpotifyClient.ClassifyTokenFailure.
    internal enum TokenErrorKind
    {
        InvalidGrant,
        InvalidClient,
        UnauthorizedClient,
        RateLimited,
        ServerError,
        Rejected,
        MalformedResponse
    }

    // Carries the classified token-endpoint failure with the response metadata needed for
    // backoff handling. Derives from InvalidOperationException so existing login callers/tests keep
    // receiving a clear non-secret error. It stores no request body, response body or token.
    internal sealed class TokenRequestException : InvalidOperationException
    {
        public TokenRequestException(string message, TokenErrorKind kind, HttpStatusCode statusCode,
            string errorCode, TimeSpan? retryAfter, Exception innerException = null)
            : base(message, innerException)
        {
            Kind = kind;
            StatusCode = statusCode;
            ErrorCode = errorCode ?? string.Empty;
            RetryAfter = retryAfter;
        }

        public TokenErrorKind Kind { get; }

        public HttpStatusCode StatusCode { get; }

        // The Spotify error code (for example "invalid_grant"), or empty when the body had none.
        public string ErrorCode { get; }

        public TimeSpan? RetryAfter { get; }
        public bool AlreadyLogged { get; init; }
    }

    internal sealed class SpotifyClient : IDisposable
    {
        internal const string RedirectUri = "http://127.0.0.1:8765/callback";
        // Runaway guard for a broken or looping playlist "next" link (50 per page). Normal
        // listings follow every page; exceeding this fails the listing rather than truncating it.
        internal const int MaxPlaylistPages = 100;
        // Membership reads are capped at 400 pages x 50 items = 20,000 items. Reaching the cap
        // returns a truncated result (Complete=false) instead of silently marking partial
        // membership complete.
        internal const int MaxPlaylistItemsPages = 400;
        internal const int PlaylistItemsPageSize = 50;
        // Cover downloads are capped at 8 MiB (same order as the media-session thumbnail cap) and
        // may follow at most three validated HTTPS redirects.
        internal const int MaxCoverBytes = 8 * 1024 * 1024;
        internal const int MaxCoverRedirects = 3;
        // Search matching requires a strong combined title/artist/duration/album score; exact
        // titles outrank recognized annotation variants. See EvaluateTrackMatch.
        internal const int MatchScoreThreshold = 115;
        internal const int MaxTrackDurationDifferenceMs = 5000;
        private const string AuthorizeEndpoint = "https://accounts.spotify.com/authorize";
        private const string TokenEndpoint = "https://accounts.spotify.com/api/token";
        private const string ApiEndpoint = "https://api.spotify.com/v1";
        private const string PlayerEndpoint = ApiEndpoint + "/me/player";
        // additional_types is a comma-separated list of item types besides the default track type.
        // Requesting episodes too keeps item populated while a podcast is playing instead of null.
        private const string PlaybackEndpoint = PlayerEndpoint + "?additional_types=track,episode";
        private const string QueueEndpoint = PlayerEndpoint + "/queue";
        private const string Scopes =
            "user-read-currently-playing user-read-playback-state user-modify-playback-state " +
            "user-read-private user-library-read user-library-modify " +
            "playlist-read-private playlist-read-collaborative " +
            "playlist-modify-public playlist-modify-private";

        // Loopback callback limits. The overall timeout covers accepting, reading and validating;
        // the per-connection timeout bounds one idle or slow client. Tests call
        // WaitForCallbackAsync directly with short values instead of waiting for production ones.
        internal static readonly TimeSpan OAuthCallbackTimeout = TimeSpan.FromMinutes(3);
        internal static readonly TimeSpan OAuthConnectionTimeout = TimeSpan.FromSeconds(5);
        internal const int MaxCallbackRequestLineLength = 8 * 1024;
        internal const int MaxCallbackHeaderBytes = 16 * 1024;
        internal const int MaxCallbackHeaderCount = 100;

        // Retry-After is authoritative: short values are honored as sent and long values are only
        // capped at one hour so a hostile or buggy server cannot stall the app indefinitely. When
        // the header is absent the delay doubles from 60 s up to the same one-hour cap. The same
        // rules apply to Web API 429s and token-endpoint 429/5xx backoff.
        internal const int InitialRateLimitBackoffSeconds = 60;
        internal const int MaxRateLimitBackoffSeconds = 3600;

        private const string CallbackHtmlContentType = "text/html; charset=utf-8";
        private const string CallbackTextContentType = "text/plain; charset=utf-8";
        private const string CallbackSuccessHtml =
            "<!doctype html><html><head><meta charset=\"utf-8\"><title>Now Playing</title></head>" +
            "<body style=\"margin:0;background:#111;color:#f5f5f5;font-family:Segoe UI,Arial,sans-serif;" +
            "display:flex;align-items:center;justify-content:center;height:100vh\">" +
            "<div style=\"text-align:center;max-width:420px;padding:32px\">" +
            "<div style=\"width:56px;height:56px;border-radius:50%;background:#1ed760;margin:0 auto 20px\"></div>" +
            "<h1 style=\"font-size:22px;font-weight:600;margin:0 0 10px\">Spotify connected</h1>" +
            "<p style=\"color:#b3b3b3;line-height:1.5\">You can close this tab and return to Now Playing.</p>" +
            "</div></body></html>";
        private const string CallbackFailureHtml =
            "<!doctype html><html><head><meta charset=\"utf-8\"><title>Now Playing</title></head>" +
            "<body style=\"margin:0;background:#111;color:#f5f5f5;font-family:Segoe UI,Arial,sans-serif;" +
            "display:flex;align-items:center;justify-content:center;height:100vh\">" +
            "<div style=\"text-align:center;max-width:420px;padding:32px\">" +
            "<h1 style=\"font-size:22px;font-weight:600;margin:0 0 10px\">Spotify was not connected</h1>" +
            "<p style=\"color:#b3b3b3;line-height:1.5\">Return to Now Playing and try again.</p>" +
            "</div></body></html>";

        // Everything the app uses. An older connection is missing the library and playlist
        // scopes, so the app asks for a reconnect instead of failing on the first click.
        private static readonly string[] RequiredScopes =
        {
            "user-read-currently-playing",
            "user-read-playback-state",
            "user-modify-playback-state",
            "user-read-private",
            "user-library-read",
            "user-library-modify",
            "playlist-read-private",
            "playlist-read-collaborative",
            "playlist-modify-public",
            "playlist-modify-private"
        };

        private readonly AppConfig _config;
        private readonly MediaCache _cache;
        private readonly HttpClient _http;
        private readonly LogThrottle _warnings = new LogThrottle();
        private static readonly LogThrottle CallbackWarnings = new LogThrottle();
        private readonly TimeProvider _timeProvider;
        private readonly SemaphoreSlim _tokenGate = new SemaphoreSlim(1, 1);
        // Cancels a callback wait that is still running when the client is disposed. It is not
        // disposed itself because Dispose can race with ConnectAsync's linked token source, and it
        // holds no unmanaged resources.
        private readonly CancellationTokenSource _disposeCts = new CancellationTokenSource();

        private string _accessToken;
        private DateTime _accessTokenExpiresUtc = DateTime.MinValue;
        // API 429 and token-endpoint backoff are tracked separately so a successful API request
        // can never clear a token backoff (or vice versa). _rateLimitEpoch invalidates older
        // in-flight successes after a newer 429. All four fields are guarded by _rateLimitSync.
        private readonly object _rateLimitSync = new object();
        private DateTime _rateLimitedUntil = DateTime.MinValue;
        private int _rateLimitBackoffSeconds = InitialRateLimitBackoffSeconds;
        private long _rateLimitEpoch;
        private DateTime _tokenBackoffUntilUtc = DateTime.MinValue;
        private int _tokenBackoffSeconds = InitialRateLimitBackoffSeconds;
        private string _cachedCoverUrl;
        private byte[] _cachedCoverBytes;
        private string _grantedScopes;
        // Once Spotify rejects the playlist-items fields filter, every later playlist scan uses
        // the unfiltered request instead of paying a 400 + retry per playlist.
        private volatile bool _playlistItemsUnfiltered;
        private bool _pendingCredentialSave;
        private DateTime _credentialSaveRetryUtc = DateTime.MinValue;
        // volatile: read by UI/status code without taking the token gate.
        private volatile bool _reconnectRequired;
        private volatile string _reconnectReason;

        // Production constructor. Creates and owns its own handler and HttpClient.
        public SpotifyClient(AppConfig config, MediaCache cache = null)
            : this(config, cache, CreateDefaultHandler(), TimeProvider.System, disposeHandler: true)
        {
        }

        // Test seam (task 000; foundation for 004/005/010/017). Drive the client through an
        // in-memory HttpMessageHandler instead of a socket, and optionally control the clock that
        // token expiry, 429 backoff and request spacing read. Example:
        //
        //   var handler = new StubHttpMessageHandler()
        //       .EnqueueJson(tokenJson)
        //       .EnqueueJson(playbackJson);
        //   var clock = new StubTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        //   using (var client = new SpotifyClient(config, null, handler, clock))
        //   {
        //       TrackInfo info = await client.GetNowPlayingAsync();
        //   }
        //
        // Ownership: the caller owns `handler` and must dispose it if it holds resources; this
        // client disposes its HttpClient and semaphore, but never the injected handler.
        // `timeProvider` defaults to TimeProvider.System (real UTC). Endpoints, timeout (15 s),
        // headers and retry behavior are identical to the public constructor.
        internal SpotifyClient(AppConfig config, MediaCache cache, HttpMessageHandler handler,
            TimeProvider timeProvider = null)
            : this(config, cache, handler, timeProvider ?? TimeProvider.System, disposeHandler: false)
        {
        }

        private SpotifyClient(AppConfig config, MediaCache cache, HttpMessageHandler handler,
            TimeProvider timeProvider, bool disposeHandler)
        {
            if (handler == null) throw new ArgumentNullException(nameof(handler));
            _config = config;
            _cache = cache;
            _grantedScopes = config.GrantedScopes ?? string.Empty;
            _timeProvider = timeProvider;
            _http = new HttpClient(handler, disposeHandler);
            _http.Timeout = TimeSpan.FromSeconds(15);
            _http.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json");
        }

        private static HttpMessageHandler CreateDefaultHandler()
        {
            return new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
                // Cover downloads validate every redirect target before following it; automatic
                // redirects could reach a non-HTTPS/private/local target first. The token and Web
                // API requests are unaffected in practice (Spotify's endpoints do not redirect).
                AllowAutoRedirect = false
            };
        }

        private DateTime UtcNow
        {
            get { return _timeProvider.GetUtcNow().UtcDateTime; }
        }

        public bool IsConnected
        {
            get { return _config.HasSpotifyConnection; }
        }

        // True while either a Web API 429 backoff or a token-endpoint 429/5xx backoff is active.
        // API and token backoffs are tracked separately, so a success in one scope never clears
        // the other; a backoff ends at the authoritative Retry-After/deadline.
        public bool IsRateLimited
        {
            get { return IsRateLimitPaused; }
        }

        // Time until the active Web API or token-endpoint backoff ends. Zero when requests are
        // allowed. Callers that resume work after a 429 (the membership scan, local track id
        // resolution) wait for this instead of guessing or polling.
        public TimeSpan RateLimitRemaining
        {
            get
            {
                DateTime now = UtcNow;
                lock (_rateLimitSync)
                {
                    DateTime until = _rateLimitedUntil > _tokenBackoffUntilUtc
                        ? _rateLimitedUntil
                        : _tokenBackoffUntilUtc;
                    TimeSpan remaining = until - now;
                    return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
                }
            }
        }

        // True after an automatic token refresh failed with invalid_grant/invalid_client (or an
        // equivalent unrecoverable auth error). The unusable refresh token has been cleared while
        // the client ID/config are kept, so IsConnected is false and the app falls back to the
        // local media session. Cleared by a successful login (CompleteLoginAsync) or Disconnect().
        public bool ReconnectRequired
        {
            get { return _reconnectRequired; }
        }

        // Non-secret explanation for ReconnectRequired, suitable for a status line; null when
        // reconnect is not required. It never contains a token, code, state or verifier.
        public string ReconnectReason
        {
            get { return _reconnectReason; }
        }

        // Raised after a login, Disconnect() or authentication failure changes the connection/auth
        // state, and when a refresh changes the granted scopes. Handlers run synchronously on the
        // thread that changed the state; marshal to the UI thread if needed. Handler exceptions are
        // logged (type only) and swallowed so they cannot break connection handling.
        public event EventHandler ConnectionChanged;

        // Capability flags imply an active connection. GrantsScope("") still accepts old
        // connections whose granted scopes were never stored, but a disconnected client (for
        // example after Disconnect() cleared the scopes, or an auth failure cleared the token)
        // must never report playback/library/playlist capability.
        public bool CanControlPlayback
        {
            get { return IsConnected && GrantsScope(_grantedScopes, "user-modify-playback-state"); }
        }

        public bool CanManageLibrary
        {
            get
            {
                return IsConnected &&
                       GrantsScope(_grantedScopes, "user-library-read") &&
                       GrantsScope(_grantedScopes, "user-library-modify");
            }
        }

        public bool CanManagePlaylists
        {
            get
            {
                return IsConnected &&
                       GrantsScope(_grantedScopes, "playlist-read-private") &&
                       GrantsScope(_grantedScopes, "playlist-modify-public") &&
                       GrantsScope(_grantedScopes, "playlist-modify-private");
            }
        }

        public bool NeedsReconnect
        {
            get
            {
                if (!IsConnected || string.IsNullOrEmpty(_grantedScopes)) return false;
                foreach (string scope in RequiredScopes)
                {
                    if (!GrantsScope(_grantedScopes, scope)) return true;
                }
                return false;
            }
        }

        // An empty scope string means an old connection whose scopes were never stored; the app
        // behaves as before and lets Spotify reject anything that is really missing.
        internal static bool GrantsScope(string grantedScopes, string scope)
        {
            if (string.IsNullOrEmpty(grantedScopes)) return true;
            foreach (string granted in grantedScopes.Split(' '))
            {
                if (string.Equals(granted, scope, StringComparison.Ordinal)) return true;
            }
            return false;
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

                // The callback page is only rendered after CompleteLoginAsync has exchanged the
                // code and stored the connection; see WaitForCallbackAsync.
                await WaitForCallbackAsync(listener, state,
                    code => CompleteLoginAsync(clientId, code, verifier),
                    OAuthCallbackTimeout, OAuthConnectionTimeout, _disposeCts.Token);
                return true;
            }
            finally
            {
                try
                {
                    listener.Stop();
                }
                catch (Exception ex)
                {
                    CallbackWarnings.WarnSafe("listener stop", "Stopping the Spotify login callback listener", ex);
                }
            }
        }

        // Completes a login after the loopback callback delivered an authorization code: exchange
        // the code, require a refresh token, then store and apply the connection. Internal so tests
        // can drive it through StubHttpMessageHandler without opening a browser. The refresh-token
        // check runs before any config mutation so a response without refresh_token can never clear
        // an existing working token; the caller gets a clear error instead.
        internal async Task CompleteLoginAsync(string clientId, string code, string verifier)
        {
            TokenResponse token = await ExchangeAuthorizationCodeAsync(clientId, code, verifier);
            if (string.IsNullOrEmpty(token.RefreshToken))
            {
                throw new InvalidOperationException("Spotify did not return a refresh token. Try connecting again.");
            }

            // Save before reporting success or applying the new access token. If the settings file
            // cannot be written, restore the previous connection so the UI and the saved token
            // agree and an existing working login is not lost.
            string previousClientId = _config.SpotifyClientId;
            string previousRefreshToken = _config.RefreshTokenProtected;
            string previousScopes = _config.GrantedScopes;
            try
            {
                _config.SpotifyClientId = clientId;
                _config.SetRefreshToken(token.RefreshToken);
                if (!string.IsNullOrEmpty(token.Scope)) _config.GrantedScopes = token.Scope;
                if (!_config.TrySave())
                {
                        throw new InvalidOperationException(
                        "Could not save the Spotify connection to settings. Check that the settings folder is writable and try again.");
                }
            }
            catch
            {
                _config.SpotifyClientId = previousClientId;
                _config.RefreshTokenProtected = previousRefreshToken;
                _config.GrantedScopes = previousScopes;
                throw;
            }

            _pendingCredentialSave = false;
            _credentialSaveRetryUtc = DateTime.MinValue;
            ApplyToken(token);
            ClearRateLimits();
            _reconnectRequired = false;
            _reconnectReason = null;
            OnConnectionChanged();
        }

        // Returns false when the cleared state could not be written. In that case the in-memory
        // connection is restored so the app does not report success while the saved token remains
        // active on disk.
        public bool Disconnect()
        {
            string previousClientId = _config.SpotifyClientId;
            string previousRefreshToken = _config.RefreshTokenProtected;
            string previousScopes = _config.GrantedScopes;
            _config.ClearSpotifyConnection();
            if (!_config.TrySave())
            {
                _config.SpotifyClientId = previousClientId;
                _config.RefreshTokenProtected = previousRefreshToken;
                _config.GrantedScopes = previousScopes;
                Log.Error("Could not save the disconnected Spotify state; keeping the existing connection");
                return false;
            }

            _pendingCredentialSave = false;
            _credentialSaveRetryUtc = DateTime.MinValue;
            _accessToken = null;
            _accessTokenExpiresUtc = DateTime.MinValue;
            ClearRateLimits();
            _reconnectRequired = false;
            _reconnectReason = null;
            _cachedCoverUrl = null;
            _cachedCoverBytes = null;
            _grantedScopes = string.Empty;
            OnConnectionChanged();
            return true;
        }

        // includeCover:false is used for ID-only resolution: it keeps the playback metadata but
        // skips cover cache reads/downloads and cache writes, so an action does not add cover work
        // on top of normal polling. Normal polling always uses the default (true).
        public async Task<TrackInfo> GetNowPlayingAsync(bool includeCover = true)
        {
            if (!IsConnected) return null;
            if (IsRateLimited) return null;

            try
            {
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    if (!await EnsureAccessTokenAsync()) return null;
                    if (IsRateLimited) return null;
                    using (var request = new HttpRequestMessage(HttpMethod.Get, PlaybackEndpoint))
                    {
                        request.Headers.Authorization =
                            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _accessToken);
                        request.Headers.TryAddWithoutValidation("Cache-Control", "no-cache");
                        request.Headers.TryAddWithoutValidation("Pragma", "no-cache");
                        long requestEpoch = CaptureRateLimitEpoch();
                        using (HttpResponseMessage response = await _http.SendAsync(request))
                        {
                            if (response.StatusCode == HttpStatusCode.Unauthorized && attempt == 0)
                            {
                                WarnStatus("playback state retry", response.StatusCode);
                                _accessToken = null;
                                _accessTokenExpiresUtc = DateTime.MinValue;
                                continue;
                            }

                            if (response.StatusCode == HttpStatusCode.NoContent)
                            {
                                ResetWarnings("playback state");
                                ResetRateLimit(requestEpoch);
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
                                WarnStatus("playback state", response.StatusCode);
                                return null;
                            }

                            string json = await response.Content.ReadAsStringAsync();
                            ResetRateLimit(requestEpoch);
                            TrackInfo info = ParseNowPlaying(json, out bool valid);
                            if (!valid)
                            {
                                WarnMalformed("playback state");
                                return null;
                            }
                            ResetWarnings("playback state");
                            info.Source = "api";
                            if (!CanControlPlayback)
                            {
                                info.CanTogglePlayPause = false;
                                info.CanSkipNext = false;
                                info.CanSkipPrevious = false;
                            }
                            if (includeCover)
                            {
                                if (_cache != null) _cache.TryEnrich(info);
                                if (!info.HasCover && !string.IsNullOrEmpty(info.CoverUrl))
                                {
                                    byte[] cached = _cache == null
                                        ? null
                                        : _cache.GetCover(info.Key, info.CoverUrl);
                                    info.CoverBytes = cached ?? await GetCoverAsync(info.CoverUrl);
                                }
                                if (_cache != null) _cache.Put(info);
                            }
                            return info;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                WarnRequestFailure("playback state", ex);
            }

            return null;
        }

        // Reads the queue head into the media cache so the next item's metadata and album art are
        // already available when it starts. This is an optimization only: failures are ignored and
        // never change what the card shows. The queue endpoint returns both tracks and episodes.
        public async Task<TrackInfo> PrefetchNextTrackAsync()
        {
            if (_cache == null || !IsConnected || IsRateLimited) return null;

            TrackInfo next = await GetNextInQueueAsync();
            if (!IsCacheableQueueItem(next)) return null;

            if (!next.HasCover && !string.IsNullOrEmpty(next.CoverUrl))
            {
                // A replay of the same queue entry may already have its cover cached. Otherwise
                // use the normal validated, size-capped download path.
                _cache.TryEnrich(next);
                if (!next.HasCover)
                {
                    byte[] cover = await GetCoverAsync(next.CoverUrl);
                    if (cover != null && cover.Length > 0) next.CoverBytes = cover;
                }
            }

            _cache.Put(next);
            return next;
        }

        private async Task<TrackInfo> GetNextInQueueAsync()
        {
            if (!IsConnected || IsRateLimited) return null;
            long requestEpoch = CaptureRateLimitEpoch();

            try
            {
                using (HttpResponseMessage response = await SendAuthorizedAsync(HttpMethod.Get, QueueEndpoint, "reading the playback queue"))
                {
                    if (response == null || !response.IsSuccessStatusCode)
                    {
                        ClassifyAction(response, "reading the playback queue", requestEpoch);
                        return null;
                    }

                    string json = await response.Content.ReadAsStringAsync();
                    ResetRateLimit(requestEpoch);
                    TrackInfo next = ParseQueueNext(json, out bool valid);
                    if (valid) ResetWarnings("reading the playback queue");
                    else WarnMalformed("reading the playback queue");
                    return next;
                }
            }
            catch (Exception ex)
            {
                WarnRequestFailure("reading the playback queue", ex);
                return null;
            }
        }

        private static bool IsCacheableQueueItem(TrackInfo info)
        {
            if (info == null || !info.HasSession || string.IsNullOrEmpty(info.Title)) return false;
            return info.ItemKind == PlaybackItemKind.Track || info.ItemKind == PlaybackItemKind.Episode;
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
            if (IsRateLimited) return PlayerCommandOutcome.RateLimited;

            try
            {
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    if (!await EnsureAccessTokenAsync()) return PlayerCommandOutcome.RateLimited;
                    if (IsRateLimited) return PlayerCommandOutcome.RateLimited;
                    using (var request = new HttpRequestMessage(method, PlayerEndpoint + "/" + action))
                    {
                        request.Headers.Authorization =
                            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _accessToken);
                        if (method == HttpMethod.Put)
                        {
                            request.Content = new ByteArrayContent(Array.Empty<byte>());
                        }

                        long requestEpoch = CaptureRateLimitEpoch();
                        using (HttpResponseMessage response = await _http.SendAsync(request))
                        {
                            if (response.StatusCode == HttpStatusCode.Unauthorized && attempt == 0)
                            {
                                WarnStatus(action + " retry", response.StatusCode);
                                _accessToken = null;
                                _accessTokenExpiresUtc = DateTime.MinValue;
                                continue;
                            }

                            if ((int)response.StatusCode == 429)
                            {
                                ApplyRateLimit(response);
                                return PlayerCommandOutcome.RateLimited;
                            }

                            PlayerCommandOutcome outcome = ClassifyPlayerCommand(response.StatusCode);
                            if (outcome == PlayerCommandOutcome.Accepted)
                            {
                                ResetWarnings(action);
                                ResetRateLimit(requestEpoch);
                                return outcome;
                            }

                            WarnStatus(action, response.StatusCode, Serilog.Events.LogEventLevel.Error);
                            return outcome;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                WarnRequestFailure(action, ex, Serilog.Events.LogEventLevel.Error);
                return IsRateLimited ? PlayerCommandOutcome.RateLimited : PlayerCommandOutcome.Rejected;
            }

            return PlayerCommandOutcome.Rejected;
        }

        // Shared request path for the library and playlist endpoints. A stale token is refreshed
        // once and the request repeated, like the playback commands do.
        private async Task<HttpResponseMessage> SendAuthorizedAsync(HttpMethod method, string url,
            string operation, string jsonBody = null)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                // A concurrent 429 or token-endpoint backoff may have started after the caller's
                // entry check; fail fast instead of sending another request.
                if (IsRateLimited) return null;
                if (!await EnsureAccessTokenAsync()) return null;
                if (IsRateLimited) return null;
                using (var request = new HttpRequestMessage(method, url))
                {
                    request.Headers.Authorization =
                        new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _accessToken);
                    if (!string.IsNullOrEmpty(jsonBody))
                    {
                        request.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
                    }

                    HttpResponseMessage response = await _http.SendAsync(request);
                    if (response.StatusCode == HttpStatusCode.Unauthorized && attempt == 0)
                    {
                        WarnStatus(operation + " retry", response.StatusCode);
                        response.Dispose();
                        _accessToken = null;
                        _accessTokenExpiresUtc = DateTime.MinValue;
                        continue;
                    }
                    return response;
                }
            }

            return null;
        }

        private SpotifyActionOutcome ClassifyAction(HttpResponseMessage response, string action,
            long requestEpoch, bool mutation = false)
        {
            if (response == null)
            {
                return IsRateLimited ? SpotifyActionOutcome.RateLimited : SpotifyActionOutcome.Rejected;
            }
            if (response.IsSuccessStatusCode)
            {
                _warnings.ResetCategory(action + " status");
                ResetRateLimit(requestEpoch);
                return SpotifyActionOutcome.Accepted;
            }
            if ((int)response.StatusCode == 429)
            {
                ApplyRateLimit(response);
                return SpotifyActionOutcome.RateLimited;
            }
            WarnStatus(action, response.StatusCode,
                mutation ? Serilog.Events.LogEventLevel.Error : Serilog.Events.LogEventLevel.Warning);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                return SpotifyActionOutcome.NotConnected;
            }
            if (response.StatusCode == HttpStatusCode.Forbidden)
            {
                return SpotifyActionOutcome.MissingPermission;
            }
            return SpotifyActionOutcome.Rejected;
        }

        private void WarnStatus(string operation, HttpStatusCode status,
            Serilog.Events.LogEventLevel level = Serilog.Events.LogEventLevel.Warning)
        {
            _warnings.LogOnce(operation + " status|" + (int)status,
                () => Log.Write(level, "Spotify returned HTTP {StatusCode} while {Operation}", (int)status, operation));
        }

        private void WarnMalformed(string operation, string reason = "unexpected response shape")
        {
            _warnings.LogOnce(operation + " malformed|" + reason,
                () => Log.Warning("Invalid Spotify response while {Operation}: {Reason}", operation, reason));
        }

        private void ResetWarnings(string operation)
        {
            _warnings.ResetCategory(operation);
            _warnings.ResetCategory(operation + " status");
            _warnings.ResetCategory(operation + " retry status");
            _warnings.ResetCategory(operation + " malformed");
        }

        private static bool IsAlreadyReportedTokenFailure(Exception ex) =>
            ex is TokenRequestException tokenFailure && tokenFailure.AlreadyLogged;

        private void WarnRequestFailure(string operation, Exception ex,
            Serilog.Events.LogEventLevel level = Serilog.Events.LogEventLevel.Warning)
        {
            if (IsAlreadyReportedTokenFailure(ex) ||
                (_disposeCts.IsCancellationRequested && ex is OperationCanceledException or ObjectDisposedException)) return;
            _warnings.LogOnce(LogThrottle.FailureKey(operation, ex),
                () => SafeFailureLog.Write(level, "Spotify: " + operation, ex));
        }

        // Spotify replaced the per-type save/remove and playlist-track endpoints in February 2026.
        // The old ones (PUT /me/tracks, POST /playlists/{id}/tracks) now answer 403 for apps in
        // development mode; the generic library and playlist-items endpoints work in both quota
        // modes. Keep the Spotify URI, not the bare id, in the query.
        private static string LibraryUri(string trackId)
        {
            return "spotify:track:" + trackId;
        }

        public async Task<bool?> IsTrackSavedAsync(string trackId)
        {
            if (!IsConnected || string.IsNullOrEmpty(trackId)) return null;
            if (IsRateLimited) return null;
            long requestEpoch = CaptureRateLimitEpoch();

            try
            {
                using (HttpResponseMessage response = await SendAuthorizedAsync(HttpMethod.Get,
                           ApiEndpoint + "/me/library/contains?uris=" +
                       Uri.EscapeDataString(LibraryUri(trackId)), "reading the Liked Songs state"))
                {
                    if (response == null || !response.IsSuccessStatusCode)
                    {
                        ClassifyAction(response, "reading the Liked Songs state", requestEpoch);
                        return null;
                    }

                    string json = await response.Content.ReadAsStringAsync();
                    using (JsonDocument document = JsonDocument.Parse(json))
                    {
                        JsonElement root = document.RootElement;
                        if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() == 1 &&
                            root[0].ValueKind is JsonValueKind.True or JsonValueKind.False)
                        {
                            ResetWarnings("reading the Liked Songs state");
                            return root[0].ValueKind == JsonValueKind.True;
                        }
                        WarnMalformed("reading the Liked Songs state");
                    }
                }
            }
            catch (Exception ex)
            {
                WarnRequestFailure("reading the Liked Songs state", ex);
            }

            return null;
        }

        public async Task<SpotifyActionOutcome> SetTrackSavedAsync(string trackId, bool saved)
        {
            if (!IsConnected) return SpotifyActionOutcome.NotConnected;
            if (IsRateLimited) return SpotifyActionOutcome.RateLimited;
            if (string.IsNullOrEmpty(trackId)) return SpotifyActionOutcome.Rejected;
            long requestEpoch = CaptureRateLimitEpoch();

            try
            {
                string url = ApiEndpoint + "/me/library?uris=" +
                             Uri.EscapeDataString(LibraryUri(trackId));
                string operation = saved ? "saving a track" : "removing a saved track";
                using (HttpResponseMessage response = await SendAuthorizedAsync(
                           saved ? HttpMethod.Put : HttpMethod.Delete, url, operation))
                {
                    SpotifyActionOutcome outcome = ClassifyAction(response, operation, requestEpoch, mutation: true);
                    if (outcome == SpotifyActionOutcome.Accepted) ResetWarnings(operation);
                    return outcome;
                }
            }
            catch (Exception ex)
            {
                WarnRequestFailure(saved ? "saving a track" : "removing a saved track", ex, Serilog.Events.LogEventLevel.Error);
                return IsRateLimited ? SpotifyActionOutcome.RateLimited : SpotifyActionOutcome.Rejected;
            }
        }

        // The card only knows a track id when the Web API supplied it. In local-session mode the
        // same playback is normally visible to the API, so its id is used when the title, artist
        // and length agree; otherwise the track is searched for and the best match is taken.
        public async Task<string> FindTrackIdAsync(TrackInfo card)
        {
            if (card == null || !card.SupportsLibraryActions) return null;
            if (!string.IsNullOrEmpty(card.SpotifyId)) return card.SpotifyId;

            // Only the local Windows media session lacks a Spotify id and may be resolved through
            // the playback frame or a search. API local files (is_local) and idless API tracks are
            // deliberately non-actionable in this task: searching their title could like or add a
            // different song, so no fallback is attempted for them.
            if (!string.Equals(card.Source, "local", StringComparison.Ordinal)) return null;

            // Metadata only: ID resolution must not trigger cover cache reads/downloads or writes.
            TrackInfo playing = await GetNowPlayingAsync(includeCover: false);
            if (playing != null && playing.IsTrack && !string.IsNullOrEmpty(playing.SpotifyId) &&
                SameTrack(card, playing))
            {
                // Different releases of a song can share title, artist, album and duration, but
                // only the API knows which release is actually playing. Its release year is the
                // exact one for this playback, so it replaces a year cached for another release.
                if (playing.Year.HasValue) card.Year = playing.Year;
                return playing.SpotifyId;
            }

            // The API may identify the current playback as an episode, ad or local file even though
            // the local media session exposes it as a song-like item. Do not search for a track in
            // that case; it is not something that can be liked or added.
            if (playing != null && playing.HasSession && !playing.IsTrack && SameTitle(card, playing))
            {
                return null;
            }

            return await SearchTrackIdAsync(card);
        }

        private static bool SameTitle(TrackInfo left, TrackInfo right)
        {
            if (left == null || right == null) return false;
            string leftTitle = Theme.Normalize(left.Title);
            string rightTitle = Theme.Normalize(right.Title);
            return leftTitle.Length > 0 && string.Equals(leftTitle, rightTitle, StringComparison.Ordinal);
        }

        private async Task<string> SearchTrackIdAsync(TrackInfo card)
        {
            if (card == null || !card.HasSession || !card.IsTrack) return null;
            if (!string.Equals(card.Source, "local", StringComparison.Ordinal)) return null;
            if (!IsConnected || IsRateLimited) return null;
            string query = BuildSearchQuery(card);
            if (string.IsNullOrEmpty(query)) return null;
            long requestEpoch = CaptureRateLimitEpoch();

            try
            {
                string url = ApiEndpoint + "/search?type=track&limit=10&q=" + Uri.EscapeDataString(query);
                using (HttpResponseMessage response = await SendAuthorizedAsync(HttpMethod.Get, url, "searching for a track"))
                {
                    if (response == null || !response.IsSuccessStatusCode)
                    {
                        ClassifyAction(response, "searching for a track", requestEpoch);
                        return null;
                    }

                    string json = await response.Content.ReadAsStringAsync();
                    List<TrackInfo> tracks = ParseSearchTracks(json, out bool valid);
                    if (valid) ResetWarnings("searching for a track");
                    else WarnMalformed("searching for a track");
                    return PickBestMatch(card, tracks);
                }
            }
            catch (Exception ex)
            {
                WarnRequestFailure("searching for a track", ex);
                return null;
            }
        }

        public async Task<List<PlaylistInfo>> GetEditablePlaylistsAsync()
        {
            if (!IsConnected) return null;
            if (IsRateLimited) return null;
            long requestEpoch = CaptureRateLimitEpoch();

            try
            {
                string userId = await GetUserIdAsync();
                if (string.IsNullOrEmpty(userId)) return null;

                var playlists = new List<PlaylistInfo>();
                var visited = new HashSet<string>(StringComparer.Ordinal);
                string url = ApiEndpoint + "/me/playlists?limit=50";
                while (!string.IsNullOrEmpty(url))
                {
                    if (IsRateLimited) return null;
                    // The Bearer token is only ever sent to the fixed Spotify API host. A tampered
                    // or unexpected "next" URL fails the listing rather than leaking the token or
                    // returning a partial list that could prune membership.
                    if (!IsAllowedSpotifyApiUrl(url))
                    {
                        Log.Warning("Spotify returned a playlist 'next' URL outside the API host; not using a partial list");
                        return null;
                    }

                    // Follow every "next" page so owned/collaborative playlists beyond the first
                    // 200 are not silently dropped. Revisiting a page or exceeding the guard fails
                    // the listing (null) instead of returning a truncated list, so the caller keeps
                    // its cached list and does not prune membership for playlists it did not see.
                    if (!visited.Add(url) || visited.Count > MaxPlaylistPages)
                    {
                        Log.Warning("Spotify returned an invalid playlist pagination chain; not using a partial list");
                        return null;
                    }

                    using (HttpResponseMessage response = await SendAuthorizedAsync(HttpMethod.Get, url, "listing playlists"))
                    {
                        if (response == null || !response.IsSuccessStatusCode)
                        {
                            ClassifyAction(response, "listing playlists", requestEpoch);
                            return null;
                        }

                        string json = await response.Content.ReadAsStringAsync();
                        PlaylistPage parsed = ParsePlaylistPage(json, userId);
                        if (parsed == null || parsed.InvalidRows)
                        {
                            WarnMalformed("listing playlists");
                            return null;
                        }
                        playlists.AddRange(parsed.Items);
                        url = parsed.NextUrl;
                    }
                }

                playlists.Sort(delegate(PlaylistInfo left, PlaylistInfo right)
                {
                    return string.Compare(left.Name, right.Name, StringComparison.CurrentCultureIgnoreCase);
                });
                ResetWarnings("listing playlists");
                return playlists;
            }
            catch (Exception ex)
            {
                WarnRequestFailure("listing playlists", ex);
                return null;
            }
        }

        // Server-provided "next" links are followed with the Bearer token, so only HTTPS on the
        // exact Spotify Web API host (default port, no userinfo) is accepted. The initial listing
        // URL is constructed from ApiEndpoint; this check guards every server-supplied link.
        internal static bool IsAllowedSpotifyApiUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return false;
            if (!Uri.TryCreate(url, UriKind.Absolute, out Uri uri)) return false;
            if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;
            if (!string.Equals(uri.DnsSafeHost, "api.spotify.com", StringComparison.OrdinalIgnoreCase)) return false;
            if (!uri.IsDefaultPort) return false;
            if (!string.IsNullOrEmpty(uri.UserInfo)) return false;
            return true;
        }

        private async Task<string> GetUserIdAsync()
        {
            long requestEpoch = CaptureRateLimitEpoch();
            try
            {
                using (HttpResponseMessage response = await SendAuthorizedAsync(HttpMethod.Get, ApiEndpoint + "/me", "reading the Spotify profile"))
                {
                    if (response == null || !response.IsSuccessStatusCode)
                    {
                        ClassifyAction(response, "reading the Spotify profile", requestEpoch);
                        return null;
                    }

                    string json = await response.Content.ReadAsStringAsync();
                    using (JsonDocument document = JsonDocument.Parse(json))
                    {
                        string id = ReadString(document.RootElement, "id");
                        if (string.IsNullOrEmpty(id)) WarnMalformed("reading the Spotify profile");
                        else ResetWarnings("reading the Spotify profile");
                        return id;
                    }
                }
            }
            catch (Exception ex)
            {
                WarnRequestFailure("reading the Spotify profile", ex);
                return null;
            }
        }

        public async Task<PlaylistMutationResult> AddTrackToPlaylistAsync(string playlistId, string trackId)
        {
            if (!IsConnected) return new PlaylistMutationResult(SpotifyActionOutcome.NotConnected, null);
            if (IsRateLimited) return new PlaylistMutationResult(SpotifyActionOutcome.RateLimited, null);
            if (string.IsNullOrEmpty(playlistId) || string.IsNullOrEmpty(trackId))
            {
                return new PlaylistMutationResult(SpotifyActionOutcome.Rejected, null);
            }
            long requestEpoch = CaptureRateLimitEpoch();

            try
            {
                string body = JsonSerializer.Serialize(new { uris = new[] { LibraryUri(trackId) } });
                using (HttpResponseMessage response = await SendAuthorizedAsync(HttpMethod.Post,
                           ApiEndpoint + "/playlists/" + Uri.EscapeDataString(playlistId) + "/items", "adding a track to a playlist", body))
                {
                    SpotifyActionOutcome outcome = ClassifyAction(response, "adding a track to a playlist",
                        requestEpoch, mutation: true);
                    if (outcome != SpotifyActionOutcome.Accepted)
                    {
                        return new PlaylistMutationResult(outcome, null);
                    }
                    ResetWarnings("adding a track to a playlist");
                    return new PlaylistMutationResult(outcome, await ReadPlaylistSnapshotIdAsync(response));
                }
            }
            catch (Exception ex)
            {
                WarnRequestFailure("adding a track to a playlist", ex, Serilog.Events.LogEventLevel.Error);
                return new PlaylistMutationResult(
                    IsRateLimited ? SpotifyActionOutcome.RateLimited : SpotifyActionOutcome.Rejected, null);
            }
        }

        // The generic playlist-items endpoint replaces the old /tracks one in the same way the
        // add path does. Removing by URI deletes every occurrence of the track in the playlist.
        public async Task<PlaylistMutationResult> RemoveTrackFromPlaylistAsync(string playlistId, string trackId)
        {
            if (!IsConnected) return new PlaylistMutationResult(SpotifyActionOutcome.NotConnected, null);
            if (IsRateLimited) return new PlaylistMutationResult(SpotifyActionOutcome.RateLimited, null);
            if (string.IsNullOrEmpty(playlistId) || string.IsNullOrEmpty(trackId))
            {
                return new PlaylistMutationResult(SpotifyActionOutcome.Rejected, null);
            }
            long requestEpoch = CaptureRateLimitEpoch();

            try
            {
                string body = JsonSerializer.Serialize(new
                {
                    items = new[] { new { uri = LibraryUri(trackId) } }
                });
                using (HttpResponseMessage response = await SendAuthorizedAsync(HttpMethod.Delete,
                           ApiEndpoint + "/playlists/" + Uri.EscapeDataString(playlistId) + "/items", "removing a track from a playlist", body))
                {
                    SpotifyActionOutcome outcome = ClassifyAction(response, "removing a track from a playlist",
                        requestEpoch, mutation: true);
                    if (outcome != SpotifyActionOutcome.Accepted)
                    {
                        return new PlaylistMutationResult(outcome, null);
                    }
                    ResetWarnings("removing a track from a playlist");
                    return new PlaylistMutationResult(outcome, await ReadPlaylistSnapshotIdAsync(response));
                }
            }
            catch (Exception ex)
            {
                WarnRequestFailure("removing a track from a playlist", ex, Serilog.Events.LogEventLevel.Error);
                return new PlaylistMutationResult(
                    IsRateLimited ? SpotifyActionOutcome.RateLimited : SpotifyActionOutcome.Rejected, null);
            }
        }

        // Spotify's playlist-items add/remove responses report the playlist's new snapshot_id.
        // An empty body, a missing field or a malformed body is not an action failure: the change
        // was accepted, but the caller has no new snapshot and must re-read the playlist.
        private async Task<string> ReadPlaylistSnapshotIdAsync(HttpResponseMessage response)
        {
            try
            {
                if (response == null || response.Content == null) return null;
                string json = await response.Content.ReadAsStringAsync();
                if (string.IsNullOrWhiteSpace(json)) return null;
                using (JsonDocument document = JsonDocument.Parse(json))
                {
                    JsonElement root = document.RootElement;
                    if (root.ValueKind != JsonValueKind.Object ||
                        (root.TryGetProperty("snapshot_id", out JsonElement snapshot) &&
                         snapshot.ValueKind is not (JsonValueKind.String or JsonValueKind.Null)))
                    {
                        WarnMalformed("reading a playlist mutation snapshot");
                        return null;
                    }
                    string snapshotId = ReadString(root, "snapshot_id");
                    ResetWarnings("reading a playlist mutation snapshot");
                    return string.IsNullOrEmpty(snapshotId) ? null : snapshotId;
                }
            }
            catch (Exception ex)
            {
                WarnRequestFailure("reading a playlist mutation snapshot", ex);
                return null;
            }
        }

        // Spotify has no endpoint that returns the playlists containing a track, so the card
        // keeps a local index. This method reads one playlist so that index can be refreshed
        // only when the playlist's snapshot_id changes. The fields filter keeps the response to
        // item ids; the unfiltered shape is the fallback for older responses that reject the
        // newer "item" field name.
        public Task<PlaylistTrackIdsResult> GetPlaylistTrackIdsAsync(string playlistId)
        {
            return GetPlaylistTrackIdsAsync(playlistId, MaxPlaylistItemsPages);
        }

        // Overload with an explicit page cap for deterministic cap/truncation tests; production
        // uses MaxPlaylistItemsPages (400 pages x 50 items = 20,000 items).
        internal async Task<PlaylistTrackIdsResult> GetPlaylistTrackIdsAsync(string playlistId, int maxPages)
        {
            if (!IsConnected || string.IsNullOrEmpty(playlistId)) return null;
            if (IsRateLimited) return null;
            if (maxPages <= 0) return null;

            try
            {
                const int pageSize = PlaylistItemsPageSize;
                var ids = new HashSet<string>(StringComparer.Ordinal);
                var scanState = new PlaylistItemsScanState { UseUnfiltered = _playlistItemsUnfiltered };
                int offset = 0;
                bool complete = false;
                bool truncated = false;

                for (int page = 0; page < maxPages; page++)
                {
                    // A concurrent request (or the previous page) may have started a rate limit;
                    // stop promptly instead of reading the rest of the playlist.
                    if (IsRateLimited) return null;

                    PlaylistItemsPage parsed = await GetPlaylistItemsPageAsync(playlistId, offset, pageSize,
                        scanState);
                    if (parsed == null) return null;

                    foreach (string id in parsed.TrackIds) ids.Add(id);

                    bool reachedTotal = parsed.Total >= 0 && offset + parsed.ItemCount >= parsed.Total;
                    if (parsed.ItemCount == 0)
                    {
                        // An empty page is the end unless a known total says items are missing.
                        complete = parsed.Total < 0 || offset >= parsed.Total;
                        truncated = !complete;
                        break;
                    }

                    if (parsed.ItemCount < pageSize)
                    {
                        // A short page ends the list, but a larger known total means the list was
                        // truncated/inconsistent, so membership must not be marked complete.
                        complete = parsed.Total < 0 || reachedTotal;
                        truncated = !complete;
                        break;
                    }

                    if (reachedTotal)
                    {
                        complete = true;
                        break;
                    }

                    offset += parsed.ItemCount;
                    if (page + 1 >= maxPages)
                    {
                        // The page guard was exhausted before the server-reported end was read.
                        truncated = true;
                        break;
                    }

                    // Spotify's development-mode quota is small enough that a long playlist
                    // has to be read slowly, or the regular now-playing poll is starved.
                    await Task.Delay(TimeSpan.FromMilliseconds(1500), _timeProvider);
                }

                if (truncated) WarnMalformed("reading a playlist", "incomplete pagination");
                else if (complete) ResetWarnings("reading a playlist");
                return new PlaylistTrackIdsResult(ids, complete, truncated);
            }
            catch (Exception ex)
            {
                WarnRequestFailure("reading a playlist", ex);
                return null;
            }
        }

        private sealed class PlaylistItemsScanState
        {
            // Once Spotify rejects the fields filter with 400, the rest of this scan uses the
            // unfiltered items request instead of paying a 400 + retry on every page.
            public bool UseUnfiltered;
        }

        private async Task<PlaylistItemsPage> GetPlaylistItemsPageAsync(string playlistId, int offset, int pageSize,
            PlaylistItemsScanState scanState)
        {
            long requestEpoch = CaptureRateLimitEpoch();
            string baseUrl = ApiEndpoint + "/playlists/" + Uri.EscapeDataString(playlistId) +
                             "/items?limit=" + pageSize + "&offset=" + offset;
            string fields = "total," +
                            "items(item(id,type,is_local),track(id,type,is_local))," +
                            "tracks(item(id,type,is_local),track(id,type,is_local))";

            HttpResponseMessage response;
            if (scanState != null && scanState.UseUnfiltered)
            {
                response = await SendAuthorizedAsync(HttpMethod.Get, baseUrl, "reading a playlist");
            }
            else
            {
                response = await SendAuthorizedAsync(HttpMethod.Get,
                    baseUrl + "&fields=" + Uri.EscapeDataString(fields), "reading a playlist");
                if (response != null && response.StatusCode == HttpStatusCode.BadRequest)
                {
                    WarnStatus("reading filtered playlist items; retrying without a fields filter", response.StatusCode);
                    response.Dispose();
                    if (scanState != null) scanState.UseUnfiltered = true;
                    _playlistItemsUnfiltered = true;
                    response = await SendAuthorizedAsync(HttpMethod.Get, baseUrl, "reading a playlist");
                }
            }

            using (response)
            {
                if (response == null || !response.IsSuccessStatusCode)
                {
                    ClassifyAction(response, "reading a playlist", requestEpoch);
                    return null;
                }

                string json = await response.Content.ReadAsStringAsync();
                PlaylistItemsPage page = ParsePlaylistItemsPage(json);
                if (page != null && !page.InvalidRows) return page;
                WarnMalformed("reading a playlist");
                return null;
            }
        }

        internal sealed class PlaylistItemsPage
        {
            public int Total { get; set; } = -1;
            public int ItemCount { get; set; }
            public bool InvalidRows { get; set; }
            public List<string> TrackIds { get; } = new List<string>();
        }

        // New responses use "item"; older ones used "track". Both are understood so the local
        // index keeps working if Spotify changes the field name back for some accounts.
        internal static PlaylistItemsPage ParsePlaylistItemsPage(string json)
        {
            if (string.IsNullOrEmpty(json)) return null;

            using (JsonDocument document = JsonDocument.Parse(json))
            {
                JsonElement root = document.RootElement;
                var page = new PlaylistItemsPage();
                if (root.ValueKind != JsonValueKind.Object) return null;

                page.Total = ReadInt(root, "total", -1);
                JsonElement items;
                bool hasItemsArray = root.TryGetProperty("items", out items) && items.ValueKind == JsonValueKind.Array;
                bool hasItems = hasItemsArray &&
                                items.GetArrayLength() > 0;
                if (!hasItems)
                {
                    // The pre-2026 response named the array "tracks". Accept it as well, even
                    // when an empty "items" array was returned alongside it, so a playlist is
                    // never mistaken for an empty one.
                    if (!root.TryGetProperty("tracks", out items) ||
                        items.ValueKind != JsonValueKind.Array)
                    {
                        return hasItemsArray || (page.Total == 0 &&
                            !root.TryGetProperty("items", out _) && !root.TryGetProperty("tracks", out _))
                            ? page : null;
                    }
                }

                foreach (JsonElement item in items.EnumerateArray())
                {
                    page.ItemCount++;
                    if (item.ValueKind == JsonValueKind.Null) continue;
                    if (item.ValueKind != JsonValueKind.Object)
                    {
                        page.InvalidRows = true;
                        continue;
                    }

                    JsonElement track;
                    bool found = item.TryGetProperty("item", out track) &&
                                 track.ValueKind == JsonValueKind.Object;
                    if (!found)
                    {
                        found = item.TryGetProperty("track", out track) &&
                                track.ValueKind == JsonValueKind.Object;
                    }
                    if (!found)
                    {
                        if (track.ValueKind != JsonValueKind.Null &&
                            (!item.TryGetProperty("item", out track) || track.ValueKind != JsonValueKind.Null))
                            page.InvalidRows = true;
                        continue;
                    }

                    string id = ReadString(track, "id");
                    if (ReadBool(item, "is_local", false) || ReadBool(track, "is_local", false)) continue;

                    string type = ReadString(track, "type");
                    if (string.IsNullOrEmpty(type)) type = ReadString(item, "type");
                    if (!string.IsNullOrEmpty(type) &&
                        !string.Equals(type, "track", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (string.IsNullOrEmpty(id))
                    {
                        page.InvalidRows = true;
                        continue;
                    }
                    page.TrackIds.Add(id);
                }

                return page;
            }
        }

        internal sealed class PlaylistPage
        {
            public List<PlaylistInfo> Items { get; } = new List<PlaylistInfo>();
            public string NextUrl { get; set; }
            public bool InvalidRows { get; set; }
        }

        // Only playlists the user can add to are kept: their own and collaborative ones.
        // Followed playlists would fail on the first click.
        internal static PlaylistPage ParsePlaylistPage(string json, string userId)
        {
            if (string.IsNullOrEmpty(json)) return null;

            using (JsonDocument document = JsonDocument.Parse(json))
            {
                JsonElement root = document.RootElement;
                var page = new PlaylistPage();
                if (root.ValueKind != JsonValueKind.Object) return null;

                if (root.TryGetProperty("next", out JsonElement next))
                {
                    if (next.ValueKind == JsonValueKind.String) page.NextUrl = next.GetString();
                    else if (next.ValueKind != JsonValueKind.Null) return null;
                }

                if (!root.TryGetProperty("items", out JsonElement items) || items.ValueKind != JsonValueKind.Array)
                {
                    return null;
                }

                foreach (JsonElement playlist in items.EnumerateArray())
                {
                    if (playlist.ValueKind == JsonValueKind.Null) continue;
                    string id = ReadString(playlist, "id");
                    if (string.IsNullOrEmpty(id))
                    {
                        page.InvalidRows = true;
                        continue;
                    }

                    string ownerId = string.Empty;
                    if (playlist.TryGetProperty("owner", out JsonElement owner) &&
                        owner.ValueKind == JsonValueKind.Object)
                    {
                        ownerId = ReadString(owner, "id");
                    }

                    bool collaborative = ReadBool(playlist, "collaborative", false);
                    bool owned = !string.IsNullOrEmpty(userId) &&
                                 string.Equals(ownerId, userId, StringComparison.Ordinal);
                    if (!collaborative && !owned) continue;

                    page.Items.Add(new PlaylistInfo
                    {
                        Id = id,
                        Name = ReadString(playlist, "name"),
                        OwnerId = ownerId,
                        SnapshotId = ReadString(playlist, "snapshot_id"),
                        Collaborative = collaborative
                    });
                }

                return page;
            }
        }

        internal static List<TrackInfo> ParseSearchTracks(string json)
            => ParseSearchTracks(json, out _);

        private static List<TrackInfo> ParseSearchTracks(string json, out bool valid)
        {
            valid = false;
            var tracks = new List<TrackInfo>();
            if (string.IsNullOrEmpty(json)) return tracks;

            using (JsonDocument document = JsonDocument.Parse(json))
            {
                JsonElement root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object ||
                    !root.TryGetProperty("tracks", out JsonElement container) ||
                    container.ValueKind != JsonValueKind.Object ||
                    !container.TryGetProperty("items", out JsonElement items) ||
                    items.ValueKind != JsonValueKind.Array)
                {
                    return tracks;
                }

                valid = true;
                foreach (JsonElement item in items.EnumerateArray())
                {
                    string id = ReadString(item, "id");
                    if (string.IsNullOrEmpty(id))
                    {
                        valid = false;
                        continue;
                    }
                    tracks.Add(new TrackInfo
                    {
                        HasSession = true,
                        ItemKind = PlaybackItemKind.Track,
                        Title = ReadString(item, "name"),
                        Artist = ReadArtists(item),
                        Album = ReadAlbumName(item),
                        DurationMs = ReadInt(item, "duration_ms", 0),
                        SpotifyId = id
                    });
                }
            }

            return tracks;
        }

        private static string ReadAlbumName(JsonElement item)
        {
            if (item.TryGetProperty("album", out JsonElement album) && album.ValueKind == JsonValueKind.Object)
            {
                return ReadString(album, "name");
            }
            return string.Empty;
        }

        // Search results are ranked rather than taking the first hit. A candidate must pass the hard
        // gates and reach MatchScoreThreshold:
        //  - title: exact normalized title, or a recognized annotation variant (feat/remaster/live/…)
        //    with the same normalized base title; arbitrary containment is not a match;
        //  - artist: when the card has an artist, at least one normalized/split artist name must
        //    agree; when the card has no artist, only an exact title plus matching duration or an
        //    exactly matching album is accepted;
        //  - duration: when both durations are known they must agree within
        //    MaxTrackDurationDifferenceMs; an annotation variant without duration needs a matching
        //    album (or an exact artist) to reach the threshold;
        //  - album: an exact (or contained) album adds evidence but a different album does not by
        //    itself reject a same-track single/compilation result.
        // Exact titles outrank annotation variants; then the higher score, closest duration and
        // album evidence break ties. If two different ids remain tied for the top, the result is
        // ambiguous and null is returned.
        internal static string PickBestMatch(TrackInfo card, List<TrackInfo> candidates)
        {
            if (card == null || candidates == null) return null;

            CandidateMatch best = null;
            bool ambiguous = false;
            foreach (TrackInfo candidate in candidates)
            {
                if (candidate == null || string.IsNullOrEmpty(candidate.SpotifyId)) continue;
                CandidateMatch match = EvaluateTrackMatch(card, candidate);
                if (match == null) continue;
                if (best == null)
                {
                    best = match;
                    ambiguous = false;
                    continue;
                }

                int comparison = CompareCandidateRanking(match, best);
                if (comparison < 0)
                {
                    best = match;
                    ambiguous = false;
                }
                else if (comparison == 0 &&
                         !string.Equals(match.SpotifyId, best.SpotifyId, StringComparison.Ordinal))
                {
                    ambiguous = true;
                }
            }

            if (best == null || ambiguous) return null;
            return best.SpotifyId;
        }

        // Pairwise match used for the API-playback metadata match in FindTrackIdAsync. The card is
        // the first argument, so the missing-artist rule reflects the card's metadata.
        internal static bool SameTrack(TrackInfo card, TrackInfo candidate)
        {
            return EvaluateTrackMatch(card, candidate) != null;
        }

        private enum TitleMatchKind
        {
            None,
            Annotation,
            Exact
        }

        private sealed class TitleDescriptor
        {
            public string Full;
            public string Base;
            public HashSet<string> Categories;
            public bool HasAnnotation;
        }

        private sealed class CandidateMatch
        {
            public string SpotifyId;
            public int Score;
            public int TitleRank;
            public int AlbumRank;
            public double DurationDifferenceMs;
        }

        private static CandidateMatch EvaluateTrackMatch(TrackInfo card, TrackInfo candidate)
        {
            if (card == null || candidate == null) return null;

            TitleMatchKind titleMatch = MatchTitle(DescribeTitle(card.Title), DescribeTitle(candidate.Title));
            if (titleMatch == TitleMatchKind.None) return null;

            List<string> cardArtists = ArtistNames(card.Artist);
            List<string> candidateArtists = ArtistNames(candidate.Artist);
            bool cardHasArtist = cardArtists.Count > 0;
            int artistScore = 0;
            if (cardHasArtist)
            {
                if (candidateArtists.Count == 0) return null;
                if (!ArtistSetsOverlap(cardArtists, candidateArtists)) return null;
                artistScore = ArtistSetsEqual(cardArtists, candidateArtists) ? 55 : 30;
            }

            bool durationKnown = card.DurationMs > 0 && candidate.DurationMs > 0;
            double durationDifference = double.MaxValue;
            int durationScore = 0;
            bool durationMatched = false;
            if (durationKnown)
            {
                durationDifference = Math.Abs(card.DurationMs - candidate.DurationMs);
                if (durationDifference > MaxTrackDurationDifferenceMs) return null;
                durationMatched = true;
                durationScore = Math.Max(0, 50 - (int)(durationDifference / 100.0));
            }

            string cardAlbum = Theme.Normalize(card.Album);
            string candidateAlbum = Theme.Normalize(candidate.Album);
            bool albumExact = false;
            int albumRank = 0;
            int albumScore = 0;
            if (cardAlbum.Length > 0 && candidateAlbum.Length > 0)
            {
                if (string.Equals(cardAlbum, candidateAlbum, StringComparison.Ordinal))
                {
                    albumExact = true;
                    albumRank = 2;
                    albumScore = 25;
                }
                else
                {
                    string shorter = cardAlbum.Length <= candidateAlbum.Length ? cardAlbum : candidateAlbum;
                    string longer = cardAlbum.Length <= candidateAlbum.Length ? candidateAlbum : cardAlbum;
                    if (shorter.Length >= 3 && longer.IndexOf(shorter, StringComparison.Ordinal) >= 0)
                    {
                        albumRank = 1;
                        albumScore = 10;
                    }
                }
            }

            if (!cardHasArtist)
            {
                // No artist is not a wildcard: the title must be exact and the duration or an exact
                // album must provide the extra evidence.
                if (titleMatch != TitleMatchKind.Exact) return null;
                if (!durationMatched && !albumExact) return null;
            }

            int titleScore = titleMatch == TitleMatchKind.Exact ? 100 : 60;
            int score = titleScore + artistScore + durationScore + albumScore;
            if (score < MatchScoreThreshold) return null;

            return new CandidateMatch
            {
                SpotifyId = candidate.SpotifyId ?? string.Empty,
                Score = score,
                TitleRank = titleMatch == TitleMatchKind.Exact ? 2 : 1,
                AlbumRank = albumRank,
                DurationDifferenceMs = durationDifference
            };
        }

        private static int CompareCandidateRanking(CandidateMatch left, CandidateMatch right)
        {
            int comparison = right.TitleRank.CompareTo(left.TitleRank);
            if (comparison != 0) return comparison;
            comparison = right.Score.CompareTo(left.Score);
            if (comparison != 0) return comparison;
            comparison = left.DurationDifferenceMs.CompareTo(right.DurationDifferenceMs);
            if (comparison != 0) return comparison;
            return right.AlbumRank.CompareTo(left.AlbumRank);
        }

        private static TitleMatchKind MatchTitle(TitleDescriptor left, TitleDescriptor right)
        {
            if (left == null || right == null) return TitleMatchKind.None;
            if (left.Full.Length == 0 || right.Full.Length == 0) return TitleMatchKind.None;
            if (string.Equals(left.Full, right.Full, StringComparison.Ordinal))
            {
                return TitleMatchKind.Exact;
            }
            if (left.Base.Length == 0 || !string.Equals(left.Base, right.Base, StringComparison.Ordinal))
            {
                // No arbitrary containment: different base titles ("Rain" vs "Raindrops") never
                // match even if one string is a substring of the other.
                return TitleMatchKind.None;
            }
            if (left.Categories.Count > 0 && right.Categories.Count > 0 &&
                !left.Categories.SetEquals(right.Categories))
            {
                // Different meaningful annotations (for example Live vs Remastered) are different
                // versions and must not be treated as the same recording.
                return TitleMatchKind.None;
            }
            if (!left.HasAnnotation && !right.HasAnnotation)
            {
                return TitleMatchKind.None;
            }
            return TitleMatchKind.Annotation;
        }

        private static TitleDescriptor DescribeTitle(string title)
        {
            string raw = title ?? string.Empty;
            var descriptor = new TitleDescriptor
            {
                Full = Theme.Normalize(raw),
                Base = string.Empty,
                Categories = new HashSet<string>(StringComparer.Ordinal),
                HasAnnotation = false
            };

            // Remove recognized parenthetical/bracketed annotation groups ("(feat. …)",
            // "(Remastered 2011)", "[Live]", "(Radio Edit)", …) but keep title phrases such as
            // "(Da Shine)" that contain no annotation keyword.
            var baseBuilder = new StringBuilder();
            for (int i = 0; i < raw.Length; i++)
            {
                char open = raw[i];
                char close = open == '(' ? ')' : open == '[' ? ']' : open == '{' ? '}' : '\0';
                if (close != '\0')
                {
                    int end = FindClosingBracket(raw, i, open, close);
                    if (end > i)
                    {
                        string inner = raw.Substring(i + 1, end - i - 1);
                        if (ClassifyAnnotation(inner, descriptor.Categories))
                        {
                            descriptor.HasAnnotation = true;
                            i = end;
                            continue;
                        }
                    }
                }
                baseBuilder.Append(open);
            }

            // Remove recognized dash-suffix annotations ("The End - Live", "Song - 2011 Remaster").
            string[] dashParts = DashSeparatorRegex.Split(baseBuilder.ToString());
            if (dashParts.Length > 1)
            {
                var kept = new List<string>();
                for (int i = 0; i < dashParts.Length; i++)
                {
                    string part = dashParts[i].Trim();
                    if (part.Length == 0) continue;
                    if (kept.Count > 0 && ClassifyAnnotation(part, descriptor.Categories))
                    {
                        descriptor.HasAnnotation = true;
                        continue;
                    }
                    kept.Add(part);
                }
                baseBuilder.Clear();
                baseBuilder.Append(string.Join(" ", kept));
            }

            // Remove an unparenthesized trailing feature credit ("Song feat. Artist").
            string withoutDashes = baseBuilder.ToString();
            Match feature = TrailingFeatureRegex.Match(withoutDashes);
            if (feature.Success)
            {
                string prefix = feature.Groups["base"].Value;
                if (!string.IsNullOrWhiteSpace(prefix))
                {
                    descriptor.HasAnnotation = true;
                    withoutDashes = prefix;
                }
            }

            descriptor.Base = Theme.Normalize(withoutDashes);
            return descriptor;
        }

        private static int FindClosingBracket(string text, int openIndex, char open, char close)
        {
            int depth = 0;
            for (int i = openIndex; i < text.Length; i++)
            {
                if (text[i] == open) depth++;
                else if (text[i] == close)
                {
                    depth--;
                    if (depth == 0) return i;
                }
            }
            return -1;
        }

        // Recognizes only version/credit annotations that can legitimately differ between two
        // listings of the same track. Any other parenthetical (for example "(Da Shine)") stays in
        // the base title. Feature credits are neutral; other categories must agree when both sides
        // carry an annotation.
        private static bool ClassifyAnnotation(string text, HashSet<string> categories)
        {
            string normalized = Theme.Normalize(text);
            if (normalized.Length == 0) return false;
            bool recognized = false;
            foreach (string token in normalized.Split(' '))
            {
                switch (token)
                {
                    case "feat":
                    case "ft":
                    case "featuring":
                        recognized = true;
                        break;
                    case "live":
                        categories.Add("live");
                        recognized = true;
                        break;
                    case "remaster":
                    case "remastered":
                    case "remastering":
                        categories.Add("remaster");
                        recognized = true;
                        break;
                    case "edit":
                    case "edits":
                        categories.Add("edit");
                        recognized = true;
                        break;
                    case "remix":
                    case "remixes":
                    case "mix":
                    case "mixed":
                        categories.Add("mix");
                        recognized = true;
                        break;
                    case "version":
                    case "versions":
                        categories.Add("version");
                        recognized = true;
                        break;
                    case "edition":
                    case "deluxe":
                    case "bonus":
                        categories.Add("edition");
                        recognized = true;
                        break;
                    case "acoustic":
                    case "acoustics":
                        categories.Add("acoustic");
                        recognized = true;
                        break;
                    case "demo":
                    case "demos":
                        categories.Add("demo");
                        recognized = true;
                        break;
                    case "instrumental":
                    case "instrumentals":
                        categories.Add("instrumental");
                        recognized = true;
                        break;
                    case "mono":
                        categories.Add("mono");
                        recognized = true;
                        break;
                    case "stereo":
                        categories.Add("stereo");
                        recognized = true;
                        break;
                    case "explicit":
                        categories.Add("explicit");
                        recognized = true;
                        break;
                    case "clean":
                        categories.Add("clean");
                        recognized = true;
                        break;
                }
            }
            return recognized;
        }

        internal static List<string> ArtistNames(string artist)
        {
            var names = new List<string>();
            if (string.IsNullOrWhiteSpace(artist)) return names;

            // Strip a trailing feature credit ("feat.", "ft.", "featuring") only when it is a
            // separate credit marker; an artist name such as "The Features" must not be truncated
            // to "The".
            string text = FeatureCreditRegex.Replace(artist, string.Empty);

            foreach (string part in text.Split(new[] { ',', '&', ';', '/' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string name = Theme.Normalize(part);
                if (name.Length > 0) names.Add(name);
            }
            return names;
        }

        private static bool ArtistSetsOverlap(List<string> left, List<string> right)
        {
            foreach (string leftName in left)
            {
                foreach (string rightName in right)
                {
                    if (string.Equals(leftName, rightName, StringComparison.Ordinal)) return true;
                }
            }
            return false;
        }

        private static bool ArtistSetsEqual(List<string> left, List<string> right)
        {
            var leftSet = new HashSet<string>(left, StringComparer.Ordinal);
            var rightSet = new HashSet<string>(right, StringComparer.Ordinal);
            return leftSet.SetEquals(rightSet);
        }

        private static readonly Regex TrailingFeatureRegex = new Regex(
            @"^(?<base>.+?)\s+(?:feat\.?|ft\.?|featuring)\s+.+$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex FeatureCreditRegex = new Regex(
            @"(?:^|[\s(\[])(?:feat\.?|ft\.?|featuring)\s+.*$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex DashSeparatorRegex = new Regex(
            @"\s+[-\u2013\u2014]\s+", RegexOptions.CultureInvariant);

        internal static string BuildSearchQuery(TrackInfo card)
        {
            if (card == null) return string.Empty;
            string title = (card.Title ?? string.Empty).Replace('"', ' ').Trim();
            string artist = (card.Artist ?? string.Empty).Replace('"', ' ').Trim();
            string query = (title + " " + artist).Trim();
            while (query.Contains("  ")) query = query.Replace("  ", " ");
            return query;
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

        // Downloads a cover only from a public HTTPS target (default port, no userinfo). Redirects
        // are followed manually (the default handler disables automatic redirects) and each target
        // is validated before it is requested, so a redirect cannot reach a non-HTTPS or private/local
        // target. No Authorization header is added to cover requests, and the body is streamed with a
        // hard byte cap instead of unbounded ReadAsByteArrayAsync.
        private async Task<byte[]> TryDownloadAsync(string url)
        {
            try
            {
                if (!Uri.TryCreate(url, UriKind.Absolute, out Uri current) || !IsAllowedCoverUri(current))
                {
                    WarnMalformed("downloading a cover", "URL outside allowed public HTTPS hosts");
                    return null;
                }

                for (int redirect = 0; redirect <= MaxCoverRedirects; redirect++)
                {
                    using (var request = new HttpRequestMessage(HttpMethod.Get, current))
                    using (HttpResponseMessage response = await _http.SendAsync(request,
                               HttpCompletionOption.ResponseHeadersRead))
                    {
                        int statusCode = (int)response.StatusCode;
                        if (statusCode == 301 || statusCode == 302 || statusCode == 303 ||
                            statusCode == 307 || statusCode == 308)
                        {
                            Uri location = response.Headers.Location;
                            if (location == null)
                            {
                                WarnMalformed("downloading a cover", "redirect has no target");
                                return null;
                            }
                            if (!location.IsAbsoluteUri)
                            {
                                location = new Uri(current, location);
                            }
                            if (!IsAllowedCoverUri(location))
                            {
                                WarnMalformed("downloading a cover", "redirect outside allowed public HTTPS hosts");
                                return null;
                            }
                            if (redirect == MaxCoverRedirects)
                            {
                                WarnMalformed("downloading a cover", "too many redirects");
                                return null;
                            }
                            current = location;
                            continue;
                        }

                        if (!response.IsSuccessStatusCode)
                        {
                            WarnStatus("downloading a cover", response.StatusCode);
                            return null;
                        }
                        if (response.Content == null)
                        {
                            WarnMalformed("downloading a cover", "missing cover body");
                            return null;
                        }
                        long? length = response.Content.Headers.ContentLength;
                        if (length.HasValue && length.Value > MaxCoverBytes)
                        {
                            WarnMalformed("downloading a cover", "cover exceeds byte limit");
                            return null;
                        }
                        byte[] bytes = await ReadCoverBytesAsync(response.Content);
                        if (bytes == null) WarnMalformed("downloading a cover", "cover exceeds byte limit");
                        else if (bytes.Length == 0) WarnMalformed("downloading a cover", "empty cover body");
                        else ResetWarnings("downloading a cover");
                        return bytes;
                    }
                }
                return null;
            }
            catch (Exception ex)
            {
                WarnRequestFailure("downloading a cover", ex);
                return null;
            }
        }

        // Streams the response body and stops as soon as MaxCoverBytes would be exceeded; the body
        // is never read into an unbounded array.
        private static async Task<byte[]> ReadCoverBytesAsync(HttpContent content)
        {
            using (Stream stream = await content.ReadAsStreamAsync())
            using (var memory = new MemoryStream())
            {
                byte[] buffer = new byte[64 * 1024];
                while (true)
                {
                    int read = await stream.ReadAsync(buffer, 0, buffer.Length);
                    if (read == 0) break;
                    if (memory.Length + read > MaxCoverBytes)
                    {
                        return null;
                    }
                    memory.Write(buffer, 0, read);
                }
                return memory.ToArray();
            }
        }

        internal static bool IsAllowedCoverUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return false;
            return Uri.TryCreate(url, UriKind.Absolute, out Uri uri) && IsAllowedCoverUri(uri);
        }

        // A cover URL must be HTTPS on the default port with no userinfo and a public DNS name or
        // address. Loopback, private, link-local, CGNAT, multicast/reserved and local-suffix hosts
        // are rejected. No DNS lookup is performed: a public name that resolves to a private
        // address (DNS rebinding) remains a documented residual risk; redirects are re-validated.
        private static bool IsAllowedCoverUri(Uri uri)
        {
            if (uri == null) return false;
            if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;
            if (!uri.IsDefaultPort) return false;
            if (!string.IsNullOrEmpty(uri.UserInfo)) return false;
            if (uri.IsLoopback) return false;

            string host = uri.DnsSafeHost;
            if (string.IsNullOrEmpty(host)) return false;
            if (host.EndsWith(".", StringComparison.Ordinal)) host = host.TrimEnd('.');
            if (host.Length == 0) return false;

            if (IPAddress.TryParse(host, out IPAddress address))
            {
                return !IsPrivateOrLocalAddress(address);
            }

            // Single-label names are local/intranet hosts; block common local suffixes too.
            if (host.IndexOf('.') < 0) return false;
            string lower = host.ToLowerInvariant();
            return !lower.EndsWith(".localhost", StringComparison.Ordinal) &&
                   !lower.EndsWith(".local", StringComparison.Ordinal) &&
                   !lower.EndsWith(".localdomain", StringComparison.Ordinal) &&
                   !lower.EndsWith(".internal", StringComparison.Ordinal) &&
                   !lower.EndsWith(".home.arpa", StringComparison.Ordinal) &&
                   !lower.EndsWith(".lan", StringComparison.Ordinal) &&
                   !lower.EndsWith(".corp", StringComparison.Ordinal) &&
                   !lower.EndsWith(".intranet", StringComparison.Ordinal);
        }

        private static bool IsPrivateOrLocalAddress(IPAddress address)
        {
            if (address == null) return true;
            if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
            if (IPAddress.IsLoopback(address)) return true;

            if (address.AddressFamily == AddressFamily.InterNetwork)
            {
                byte[] bytes = address.GetAddressBytes();
                if (bytes[0] == 0) return true; // 0.0.0.0/8
                if (bytes[0] == 10) return true; // 10.0.0.0/8
                if (bytes[0] == 100 && bytes[1] >= 64 && bytes[1] <= 127) return true; // 100.64.0.0/10
                if (bytes[0] == 127) return true; // loopback
                if (bytes[0] == 169 && bytes[1] == 254) return true; // link-local / cloud metadata
                if (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) return true; // 172.16.0.0/12
                if (bytes[0] == 192 && bytes[1] == 0 && bytes[2] == 0) return true; // 192.0.0.0/24
                if (bytes[0] == 192 && bytes[1] == 168) return true; // 192.168.0.0/16
                if (bytes[0] == 198 && (bytes[1] == 18 || bytes[1] == 19)) return true; // benchmarking
                if (bytes[0] >= 224) return true; // multicast/reserved/broadcast
                return false;
            }

            if (address.AddressFamily == AddressFamily.InterNetworkV6)
            {
                if (address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast) return true;
                byte[] bytes = address.GetAddressBytes();
                if ((bytes[0] & 0xfe) == 0xfc) return true; // fc00::/7 unique local
                if (address.Equals(IPAddress.IPv6Any)) return true; // ::
                return false;
            }

            return true;
        }

        // Applies an authoritative Web API 429 backoff. Retry-After (delta or HTTP-date) is honored
        // as sent, clamped only to [1, MaxRateLimitBackoffSeconds]; when the header is absent the
        // exponential delay grows to the same cap. The epoch is bumped so an older in-flight
        // success cannot clear this newer limit.
        private void ApplyRateLimit(HttpResponseMessage response)
        {
            DateTimeOffset now = _timeProvider.GetUtcNow();
            TimeSpan? retryAfter = ReadRetryAfterDelay(response?.Headers?.RetryAfter, now);
            int seconds;
            lock (_rateLimitSync)
            {
                seconds = ComputeBackoffSeconds(retryAfter, ref _rateLimitBackoffSeconds);
                DateTime until = now.UtcDateTime.AddSeconds(seconds);
                if (until > _rateLimitedUntil) _rateLimitedUntil = until;
                _rateLimitEpoch++;
            }
            Log.Warning("Spotify rate limit reached; backing off for {Seconds} seconds", seconds);
        }

        // Clears the API limit/backoff only when no newer 429 has been applied since the request
        // that is completing captured its epoch. An older success must not erase a newer limit.
        private void ResetRateLimit(long requestEpoch)
        {
            lock (_rateLimitSync)
            {
                if (requestEpoch != _rateLimitEpoch) return;
                _rateLimitedUntil = DateTime.MinValue;
                _rateLimitBackoffSeconds = InitialRateLimitBackoffSeconds;
            }
        }

        // Used when the connection itself is replaced or removed (login success, Disconnect,
        // authentication failure): both API and token backoff state are cleared and the epoch is
        // bumped so requests started before the change cannot reset limits set afterwards.
        private void ClearRateLimits()
        {
            lock (_rateLimitSync)
            {
                _rateLimitedUntil = DateTime.MinValue;
                _rateLimitBackoffSeconds = InitialRateLimitBackoffSeconds;
                _tokenBackoffUntilUtc = DateTime.MinValue;
                _tokenBackoffSeconds = InitialRateLimitBackoffSeconds;
                _rateLimitEpoch++;
            }
        }

        private long CaptureRateLimitEpoch()
        {
            lock (_rateLimitSync)
            {
                return _rateLimitEpoch;
            }
        }

        private bool IsRateLimitPaused
        {
            get
            {
                DateTime now = UtcNow;
                lock (_rateLimitSync)
                {
                    return now < _rateLimitedUntil || now < _tokenBackoffUntilUtc;
                }
            }
        }

        private bool IsTokenBackedOff
        {
            get
            {
                DateTime now = UtcNow;
                lock (_rateLimitSync)
                {
                    return now < _tokenBackoffUntilUtc;
                }
            }
        }

        // Applies token-endpoint backoff (429/5xx/transient rejection) and returns the chosen
        // delay in seconds. Retry-After is authoritative; without it the delay doubles from
        // InitialRateLimitBackoffSeconds to MaxRateLimitBackoffSeconds.
        private int ApplyTokenBackoff(TimeSpan? retryAfter)
        {
            DateTimeOffset now = _timeProvider.GetUtcNow();
            int seconds;
            lock (_rateLimitSync)
            {
                seconds = ComputeBackoffSeconds(retryAfter, ref _tokenBackoffSeconds);
                DateTime until = now.UtcDateTime.AddSeconds(seconds);
                if (until > _tokenBackoffUntilUtc) _tokenBackoffUntilUtc = until;
            }
            return seconds;
        }

        private void ResetTokenBackoff()
        {
            lock (_rateLimitSync)
            {
                _tokenBackoffUntilUtc = DateTime.MinValue;
                _tokenBackoffSeconds = InitialRateLimitBackoffSeconds;
            }
        }

        // Caller must hold _rateLimitSync. A Retry-After value is authoritative: short values are
        // used as sent (minimum 1 s) and long values are capped at MaxRateLimitBackoffSeconds. The
        // exponential state only advances when the header is absent. Comparison happens before the
        // int cast, so a huge or negative header value cannot overflow.
        private static int ComputeBackoffSeconds(TimeSpan? retryAfter, ref int exponentialSeconds)
        {
            if (retryAfter.HasValue)
            {
                double seconds = Math.Ceiling(retryAfter.Value.TotalSeconds);
                if (double.IsNaN(seconds) || seconds <= 0) return 1;
                if (seconds >= MaxRateLimitBackoffSeconds) return MaxRateLimitBackoffSeconds;
                return (int)seconds;
            }

            int delay = exponentialSeconds;
            if (delay < 1) delay = 1;
            if (delay > MaxRateLimitBackoffSeconds) delay = MaxRateLimitBackoffSeconds;
            exponentialSeconds = delay >= MaxRateLimitBackoffSeconds / 2
                ? MaxRateLimitBackoffSeconds
                : delay * 2;
            return delay;
        }

        private TimeSpan? ReadRetryAfterDelay(RetryConditionHeaderValue retryAfter, DateTimeOffset now)
        {
            if (retryAfter == null) return null;
            if (retryAfter.Delta.HasValue) return retryAfter.Delta.Value;
            if (retryAfter.Date.HasValue) return retryAfter.Date.Value - now;
            return null;
        }

        private async Task<bool> EnsureAccessTokenAsync()
        {
            if (!string.IsNullOrEmpty(_accessToken) && UtcNow < _accessTokenExpiresUtc)
            {
                if (!RetryPendingCredentialSave())
                {
                    throw new InvalidOperationException(
                        "Spotify credentials could not be saved. Check that the settings folder is writable and try again.");
                }
                return true;
            }

            TokenRequestException failure = null;
            bool notifyConnectionChanged = false;

            await _tokenGate.WaitAsync();
            try
            {
                if (!string.IsNullOrEmpty(_accessToken) && UtcNow < _accessTokenExpiresUtc)
                {
                    if (!RetryPendingCredentialSave())
                    {
                        throw new InvalidOperationException(
                            "Spotify credentials could not be saved. Check that the settings folder is writable and try again.");
                    }
                    return true;
                }

                // Another caller may have hit a token-endpoint 429/5xx while this one waited for the
                // gate; fail fast instead of sending another token request.
                if (IsTokenBackedOff)
                {
                    return false;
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

                TokenResponse token = null;
                try
                {
                    token = await PostTokenRequestAsync(form);
                }
                catch (TokenRequestException ex)
                {
                    if (IsAuthenticationFailure(ex.Kind))
                    {
                        string reason = ReconnectMessageFor(ex.Kind);
                        MarkReconnectRequired(reason);
                        Log.Warning("Spotify refresh token was rejected ({Kind}, HTTP {StatusCode}); cleared it and require reconnect",
                            ex.Kind, (int)ex.StatusCode);
                        notifyConnectionChanged = true;
                        failure = new TokenRequestException(reason, ex.Kind, ex.StatusCode, ex.ErrorCode, null) { AlreadyLogged = true };
                    }
                    else
                    {
                        int seconds = ApplyTokenBackoff(ex.RetryAfter);
                        Log.Warning("Spotify login request failed ({Kind}, HTTP {StatusCode}); backing off for {Seconds} seconds",
                            ex.Kind, (int)ex.StatusCode, seconds);
                        failure = new TokenRequestException(RefreshFailureMessage(ex), ex.Kind, ex.StatusCode,
                            ex.ErrorCode, ex.RetryAfter) { AlreadyLogged = true };
                    }
                }
                catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException || ex is IOException)
                {
                    if (ex is OperationCanceledException && _disposeCts.IsCancellationRequested) throw;
                    int seconds = ApplyTokenBackoff(null);
                    SafeFailureLog.Write(Serilog.Events.LogEventLevel.Warning,
                        $"Refreshing Spotify login; backing off for {seconds} seconds", ex);
                    throw new TokenRequestException("Could not reach Spotify to refresh the login. Retrying later.",
                        TokenErrorKind.Rejected, 0, string.Empty, null, ex) { AlreadyLogged = true };
                }

                if (failure == null)
                {
                    bool rotated = !string.IsNullOrEmpty(token.RefreshToken);
                    bool scopeChanged = !string.IsNullOrEmpty(token.Scope) &&
                        !string.Equals(_config.GrantedScopes, token.Scope, StringComparison.Ordinal);
                    if (rotated) _config.SetRefreshToken(token.RefreshToken);
                    if (scopeChanged) _config.GrantedScopes = token.Scope;

                    if (rotated || scopeChanged || _pendingCredentialSave)
                    {
                        if (!_config.TrySave())
                        {
                            // The previous refresh token may already be invalid, so keep the rotated
                            // token and scopes in memory and retry the write on later token use/dispose.
                            _pendingCredentialSave = true;
                            _credentialSaveRetryUtc = DateTime.MinValue;
                            ApplyToken(token);
                            Log.Error("Could not save refreshed Spotify credentials; keeping them in memory and retrying");
                            throw new InvalidOperationException(
                                "Spotify refreshed the login, but the settings file could not be saved. Check that the settings folder is writable and try again.");
                        }
                        _pendingCredentialSave = false;
                    }
                    bool appliedScopeChange = ApplyToken(token);
                    ResetTokenBackoff();
                    if (appliedScopeChange || _reconnectRequired)
                    {
                        _reconnectRequired = false;
                        _reconnectReason = null;
                        notifyConnectionChanged = true;
                    }
                }
            }
            finally
            {
                _tokenGate.Release();
            }

            if (notifyConnectionChanged) OnConnectionChanged();
            if (failure != null) throw failure;
            return true;
        }

        // Clears the unusable refresh token while preserving the client ID/config, persists that
        // state (or schedules a retry via the 009 pending-save contract), and records the
        // reconnect-required state for the UI. Called only after an unrecoverable refresh failure.
        private void MarkReconnectRequired(string reason)
        {
            _accessToken = null;
            _accessTokenExpiresUtc = DateTime.MinValue;
            _config.SetRefreshToken(string.Empty);
            if (_config.TrySave())
            {
                _pendingCredentialSave = false;
                _credentialSaveRetryUtc = DateTime.MinValue;
            }
            else
            {
                // Keep the cleared state in memory and retry the write later (Dispose or the next
                // token use); the app still falls back locally and reports reconnect-required.
                _pendingCredentialSave = true;
                _credentialSaveRetryUtc = DateTime.MinValue;
                Log.Warning("Could not save the cleared Spotify credentials; will retry");
            }
            ClearRateLimits();
            _reconnectRequired = true;
            _reconnectReason = reason;
        }

        internal static bool IsAuthenticationFailure(TokenErrorKind kind)
        {
            return kind == TokenErrorKind.InvalidGrant ||
                   kind == TokenErrorKind.InvalidClient ||
                   kind == TokenErrorKind.UnauthorizedClient;
        }

        internal static TokenErrorKind ClassifyTokenFailure(HttpStatusCode statusCode, string errorCode)
        {
            int code = (int)statusCode;
            if (code == 429) return TokenErrorKind.RateLimited;
            if (code >= 500 && code <= 599) return TokenErrorKind.ServerError;
            if (string.Equals(errorCode, "invalid_grant", StringComparison.OrdinalIgnoreCase))
            {
                return TokenErrorKind.InvalidGrant;
            }
            if (string.Equals(errorCode, "invalid_client", StringComparison.OrdinalIgnoreCase))
            {
                return TokenErrorKind.InvalidClient;
            }
            if (string.Equals(errorCode, "unauthorized_client", StringComparison.OrdinalIgnoreCase))
            {
                return TokenErrorKind.UnauthorizedClient;
            }
            if (code == 401 && string.IsNullOrEmpty(errorCode)) return TokenErrorKind.InvalidClient;
            return TokenErrorKind.Rejected;
        }

        private static string ReconnectMessageFor(TokenErrorKind kind)
        {
            if (kind == TokenErrorKind.InvalidGrant)
            {
                return "Spotify login has expired or was revoked. Reconnect Spotify in Settings.";
            }
            return "Spotify rejected this app's client ID. Check the Client ID in Settings and reconnect.";
        }

        private static string RefreshFailureMessage(TokenRequestException failure)
        {
            switch (failure.Kind)
            {
                case TokenErrorKind.RateLimited:
                    return "Spotify rate limited the login refresh. Retrying later.";
                case TokenErrorKind.ServerError:
                    return "Spotify could not refresh the login right now. Retrying later.";
                case TokenErrorKind.MalformedResponse:
                    return "Spotify returned an unreadable login refresh response. Retrying later.";
                default:
                    return "Spotify could not refresh the login. Retrying later.";
            }
        }

        private void OnConnectionChanged()
        {
            EventHandler handler = ConnectionChanged;
            if (handler == null) return;
            try
            {
                handler(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                SafeFailureLog.Write(Serilog.Events.LogEventLevel.Warning,
                    "Notifying a Spotify connection-change handler", ex);
            }
        }

        private bool RetryPendingCredentialSave(bool force = false)
        {
            if (!_pendingCredentialSave) return true;
            if (!force && UtcNow < _credentialSaveRetryUtc) return false;
            if (_config.TrySave())
            {
                _pendingCredentialSave = false;
                _credentialSaveRetryUtc = DateTime.MinValue;
                Log.Information("Saved the pending Spotify credential update");
                return true;
            }

            // Do not retry on every poll: a broken settings path would otherwise write a failing
            // temp file and a log entry every few seconds. Operations keep failing until the
            // credential update is actually persisted.
            _credentialSaveRetryUtc = UtcNow.AddSeconds(30);
            Log.Warning("Could not save the pending Spotify credential update; will retry");
            return false;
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
                    string errorCode = ReadSpotifyErrorCode(json);
                    TokenErrorKind kind = ClassifyTokenFailure(response.StatusCode, errorCode);
                    TimeSpan? retryAfter = ReadRetryAfterDelay(response.Headers.RetryAfter, _timeProvider.GetUtcNow());
                    string errorText = kind switch
                    {
                        TokenErrorKind.InvalidGrant => "invalid_grant",
                        TokenErrorKind.InvalidClient => "invalid_client",
                        TokenErrorKind.UnauthorizedClient => "unauthorized_client",
                        _ => "HTTP " + (int)response.StatusCode
                    };
                    throw new TokenRequestException("Spotify rejected the login: " + errorText,
                        kind, response.StatusCode, errorCode, retryAfter);
                }

                try
                {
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
                            throw new TokenRequestException("Spotify did not return an access token.",
                                TokenErrorKind.MalformedResponse, response.StatusCode, string.Empty, null);
                        }
                        return token;
                    }
                }
                catch (JsonException ex)
                {
                    throw new TokenRequestException("Spotify returned an unreadable token response.",
                        TokenErrorKind.MalformedResponse, response.StatusCode, string.Empty, null, ex);
                }
            }
        }

        // Applies the access token and records granted-scope changes in memory. Persistence is the
        // callers' job so a failed config save can be reported before success is claimed; returns
        // true when the granted scopes changed in memory.
        private bool ApplyToken(TokenResponse token)
        {
            _accessToken = token.AccessToken;
            int seconds = token.ExpiresIn > 120 ? token.ExpiresIn - 60 : token.ExpiresIn;
            _accessTokenExpiresUtc = UtcNow.AddSeconds(Math.Max(30, seconds));

            bool scopeChanged = false;
            if (!string.IsNullOrEmpty(token.Scope) &&
                !string.Equals(_grantedScopes, token.Scope, StringComparison.Ordinal))
            {
                _grantedScopes = token.Scope;
                scopeChanged = true;
                if (!string.Equals(_config.GrantedScopes, token.Scope, StringComparison.Ordinal))
                {
                    _config.GrantedScopes = token.Scope;
                }
            }
            return scopeChanged;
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

        // Accepts loopback connections until a terminal /callback request arrives or the overall
        // deadline expires. Non-callback requests (wrong path/method, malformed or oversized
        // heads) and idle connections are rejected and the loop keeps accepting, so a browser
        // preconnect or local probe cannot consume the login. A valid code is exchanged through
        // onCodeReceived BEFORE the success page is written; if the exchange throws, the browser
        // gets the failure page and the exception is rethrown. Tests call this directly with a
        // listener on an ephemeral loopback port and short timeouts; ConnectAsync passes the
        // production deadlines and _disposeCts.Token.
        internal static async Task<string> WaitForCallbackAsync(TcpListener listener, string expectedState,
            Func<string, Task> onCodeReceived, TimeSpan overallTimeout, TimeSpan connectionTimeout,
            CancellationToken cancellationToken = default)
        {
            if (listener == null) throw new ArgumentNullException(nameof(listener));
            if (onCodeReceived == null) throw new ArgumentNullException(nameof(onCodeReceived));

            using (var overallCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                overallCts.CancelAfter(overallTimeout);
                CancellationToken overallToken = overallCts.Token;

                while (true)
                {
                    if (overallToken.IsCancellationRequested)
                    {
                        throw LoginCallbackStopped(cancellationToken);
                    }

                    TcpClient client;
                    try
                    {
                        client = await listener.AcceptTcpClientAsync(overallToken);
                    }
                    catch (OperationCanceledException)
                    {
                        throw LoginCallbackStopped(cancellationToken);
                    }
                    catch (ObjectDisposedException) when (overallToken.IsCancellationRequested)
                    {
                        throw LoginCallbackStopped(cancellationToken);
                    }
                    catch (SocketException)
                    {
                        if (overallToken.IsCancellationRequested || cancellationToken.IsCancellationRequested)
                        {
                            throw LoginCallbackStopped(cancellationToken);
                        }
                        throw;
                    }

                    using (client)
                    {
                        string code = await HandleCallbackClientAsync(client, expectedState, onCodeReceived,
                            overallToken, connectionTimeout, cancellationToken);
                        if (code != null)
                        {
                            return code;
                        }
                    }
                }
            }
        }

        // A cancelled token means the client/window is going away; otherwise the overall deadline
        // expired. Both are non-secret and leave the configuration untouched.
        private static Exception LoginCallbackStopped(CancellationToken cancellationToken)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return new OperationCanceledException("Spotify login was cancelled. Nothing was changed.", cancellationToken);
            }
            return new InvalidOperationException("Spotify login timed out. Nothing was changed.");
        }

        // Handles one accepted connection. Returns the authorization code only after the exchange
        // succeeded and the success page was written; returns null for non-terminal requests and
        // idle connections so the caller keeps accepting; throws for terminal failures and
        // exchange failures (after writing the failure page).
        private static async Task<string> HandleCallbackClientAsync(TcpClient client, string expectedState,
            Func<string, Task> onCodeReceived, CancellationToken overallToken, TimeSpan connectionTimeout,
            CancellationToken cancellationToken)
        {
            using (NetworkStream stream = client.GetStream())
            {
                string head;
                using (var readCts = CancellationTokenSource.CreateLinkedTokenSource(overallToken))
                {
                    readCts.CancelAfter(connectionTimeout);
                    try
                    {
                        head = await ReadCallbackRequestHeadAsync(stream, readCts.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        if (overallToken.IsCancellationRequested)
                        {
                            throw LoginCallbackStopped(cancellationToken);
                        }

                        // The client was idle or too slow on this connection. Reject it and keep
                        // waiting for the real callback.
                        CallbackWarnings.LogOnce("callback read|timeout",
                            () => Log.Warning("Timed out reading a Spotify login callback connection"));
                        await TryWriteCallbackResponseAsync(stream, 400, "Bad request.",
                            CallbackTextContentType, connectionTimeout, cancellationToken);
                        return null;
                    }
                    catch (IOException ex)
                    {
                        CallbackWarnings.WarnSafe("callback read", "Reading the Spotify login callback", ex);
                        return null;
                    }
                    catch (SocketException ex)
                    {
                        CallbackWarnings.WarnSafe("callback read", "Reading the Spotify login callback", ex);
                        return null;
                    }
                }

                if (head == null)
                {
                    // The client closed before sending a complete request, or the request line or
                    // headers exceeded the limits. A best-effort 400 is harmless when it is gone.
                    CallbackWarnings.LogOnce("callback read|incomplete",
                        () => Log.Warning("Ignored an incomplete or oversized Spotify login callback request"));
                    await TryWriteCallbackResponseAsync(stream, 400, "Bad request.",
                        CallbackTextContentType, connectionTimeout, cancellationToken);
                    return null;
                }

                OAuthCallbackRequest request = ParseOAuthCallbackRequest(head, expectedState);
                if (!request.IsTerminal)
                {
                    if (request.StatusCode == 400)
                        CallbackWarnings.LogOnce("callback parse|rejected",
                            () => Log.Warning("Rejected a malformed or mismatched Spotify login callback request"));
                    string rejection = request.StatusCode == 404 ? "Not found." : "Bad request.";
                    await TryWriteCallbackResponseAsync(stream, request.StatusCode, rejection,
                        CallbackTextContentType, connectionTimeout, cancellationToken);
                    return null;
                }

                CallbackWarnings.ResetCategory("callback read");
                CallbackWarnings.ResetCategory("callback parse");
                if (request.Kind != OAuthCallbackKind.CodeReceived)
                {
                    await TryWriteCallbackResponseAsync(stream, 200, CallbackFailureHtml,
                        CallbackHtmlContentType, connectionTimeout, cancellationToken);
                    throw new InvalidOperationException(request.FailureMessage);
                }

                try
                {
                    await onCodeReceived(request.Code);
                }
                catch
                {
                    await TryWriteCallbackResponseAsync(stream, 200, CallbackFailureHtml,
                        CallbackHtmlContentType, connectionTimeout, cancellationToken);
                    throw;
                }

                await TryWriteCallbackResponseAsync(stream, 200, CallbackSuccessHtml,
                    CallbackHtmlContentType, connectionTimeout, cancellationToken);
                return request.Code;
            }
        }

        // Reads an HTTP request head (request line + header lines) within the callback limits. It
        // never buffers more than the configured request-line/header limits and stops at the blank
        // line, so a client that sends nothing or an unbounded line cannot hold the login. Returns
        // null when the client closes early or a limit is exceeded.
        internal static async Task<string> ReadCallbackRequestHeadAsync(Stream stream, CancellationToken cancellationToken)
        {
            byte[] buffer = new byte[1024];
            var line = new StringBuilder();
            string requestLine = null;
            var headers = new List<string>();
            int headerBytes = 0;

            while (true)
            {
                int read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken);
                if (read == 0)
                {
                    return null;
                }

                for (int i = 0; i < read; i++)
                {
                    byte value = buffer[i];
                    if (value == (byte)'\n')
                    {
                        string text = line.ToString();
                        if (text.EndsWith("\r", StringComparison.Ordinal))
                        {
                            text = text.Substring(0, text.Length - 1);
                        }
                        line.Clear();

                        if (requestLine == null)
                        {
                            if (text.Length == 0 || text.Length > MaxCallbackRequestLineLength) return null;
                            requestLine = text;
                            continue;
                        }

                        if (text.Length == 0)
                        {
                            var head = new StringBuilder(requestLine.Length + headerBytes + headers.Count);
                            head.Append(requestLine);
                            foreach (string header in headers)
                            {
                                head.Append('\n');
                                head.Append(header);
                            }
                            return head.ToString();
                        }

                        if (headers.Count >= MaxCallbackHeaderCount) return null;
                        headerBytes += text.Length;
                        if (headerBytes > MaxCallbackHeaderBytes) return null;
                        headers.Add(text);
                        continue;
                    }

                    line.Append((char)value);
                    if (requestLine == null)
                    {
                        if (line.Length > MaxCallbackRequestLineLength) return null;
                    }
                    else if (line.Length + headerBytes > MaxCallbackHeaderBytes)
                    {
                        return null;
                    }
                }
            }
        }

        // Pure validation of one loopback request head against the expected OAuth state. It is
        // called after the bounded read above and directly by tests. Only "GET /callback" can end
        // the flow: a matching code/state is exchanged, while error=access_denied, any other error,
        // a missing code or a state mismatch fails cleanly. Wrong methods/paths, malformed request
        // lines and oversized heads are rejected without ending the flow. Nothing here logs or
        // echoes the code, state or verifier.
        internal static OAuthCallbackRequest ParseOAuthCallbackRequest(string requestHead, string expectedState)
        {
            if (string.IsNullOrEmpty(requestHead))
            {
                return OAuthCallbackRequest.Rejected(OAuthCallbackKind.Malformed, 400);
            }

            if (requestHead.Length > MaxCallbackRequestLineLength + MaxCallbackHeaderBytes +
                (MaxCallbackHeaderCount * 2) + 4)
            {
                return OAuthCallbackRequest.Rejected(OAuthCallbackKind.TooLarge, 400);
            }

            string[] lines = requestHead.Replace("\r\n", "\n").Split('\n');
            string requestLine = lines[0];
            if (requestLine.Length > MaxCallbackRequestLineLength)
            {
                return OAuthCallbackRequest.Rejected(OAuthCallbackKind.TooLarge, 400);
            }

            int headerBytes = 0;
            int headerCount = 0;
            for (int i = 1; i < lines.Length; i++)
            {
                string header = lines[i];
                if (header.Length == 0) break;
                headerCount++;
                if (headerCount > MaxCallbackHeaderCount)
                {
                    return OAuthCallbackRequest.Rejected(OAuthCallbackKind.TooLarge, 400);
                }
                headerBytes += header.Length;
                if (headerBytes > MaxCallbackHeaderBytes)
                {
                    return OAuthCallbackRequest.Rejected(OAuthCallbackKind.TooLarge, 400);
                }
            }

            string[] parts = requestLine.Split(' ');
            if (parts.Length != 3 || parts[0].Length == 0 || parts[1].Length == 0 ||
                !parts[2].StartsWith("HTTP/", StringComparison.Ordinal))
            {
                return OAuthCallbackRequest.Rejected(OAuthCallbackKind.Malformed, 400);
            }

            if (!string.Equals(parts[0], "GET", StringComparison.Ordinal))
            {
                return OAuthCallbackRequest.Rejected(OAuthCallbackKind.WrongMethod, 400);
            }

            string target = parts[1];
            if (target[0] != '/')
            {
                return OAuthCallbackRequest.Rejected(OAuthCallbackKind.Malformed, 400);
            }

            int queryStart = target.IndexOf('?');
            string path = queryStart >= 0 ? target.Substring(0, queryStart) : target;
            if (!string.Equals(path, "/callback", StringComparison.Ordinal))
            {
                return OAuthCallbackRequest.Rejected(OAuthCallbackKind.WrongPath, 404);
            }

            string queryText = queryStart >= 0 ? target.Substring(queryStart + 1) : string.Empty;
            Dictionary<string, string> query;
            try
            {
                query = ParseQuery(queryText);
            }
            catch (UriFormatException)
            {
                return OAuthCallbackRequest.Rejected(OAuthCallbackKind.Malformed, 400);
            }

            query.TryGetValue("state", out string state);
            if (string.IsNullOrEmpty(expectedState) || string.IsNullOrEmpty(state) ||
                !string.Equals(state, expectedState, StringComparison.Ordinal))
            {
                return OAuthCallbackRequest.Failure(OAuthCallbackKind.StateMismatch,
                    "The Spotify login callback did not match this login attempt. Nothing was changed.");
            }

            query.TryGetValue("error", out string error);
            if (!string.IsNullOrEmpty(error))
            {
                if (string.Equals(error, "access_denied", StringComparison.OrdinalIgnoreCase))
                {
                    return OAuthCallbackRequest.Failure(OAuthCallbackKind.AccessDenied,
                        "Spotify login was denied. Nothing was changed.");
                }
                return OAuthCallbackRequest.Failure(OAuthCallbackKind.LoginFailed,
                    "Spotify login failed. Nothing was changed.");
            }

            query.TryGetValue("code", out string code);
            if (string.IsNullOrEmpty(code))
            {
                return OAuthCallbackRequest.Failure(OAuthCallbackKind.MissingCode,
                    "Spotify did not return an authorization code. Nothing was changed.");
            }

            return OAuthCallbackRequest.Valid(code);
        }

        // Writes a callback response with its own short deadline. Network failures and timeouts are
        // swallowed because the browser may already be gone; they must never replace the login
        // result or stall the accept loop. Any other exception still propagates.
        private static async Task TryWriteCallbackResponseAsync(Stream stream, int statusCode, string body,
            string contentType, TimeSpan timeout, CancellationToken cancellationToken)
        {
            try
            {
                using (var writeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    writeCts.CancelAfter(timeout);
                    await WriteCallbackResponseAsync(stream, statusCode, body, contentType, writeCts.Token);
                    if (statusCode == 200) CallbackWarnings.ResetCategory("callback write");
                }
            }
            catch (Exception ex) when (cancellationToken.IsCancellationRequested &&
                                       ex is OperationCanceledException or ObjectDisposedException)
            {
            }
            catch (Exception ex) when (ex is IOException || ex is SocketException ||
                                       ex is OperationCanceledException || ex is ObjectDisposedException)
            {
                CallbackWarnings.WarnSafe("callback write", "Writing the Spotify login callback response", ex);
            }
        }

        private static async Task WriteCallbackResponseAsync(Stream stream, int statusCode, string body,
            string contentType, CancellationToken cancellationToken)
        {
            string reason = statusCode == 200 ? "OK" :
                statusCode == 400 ? "Bad Request" :
                statusCode == 404 ? "Not Found" : "Error";
            byte[] payload = Encoding.UTF8.GetBytes(body ?? string.Empty);
            string responseHeaders =
                "HTTP/1.1 " + statusCode + " " + reason + "\r\n" +
                "Content-Type: " + contentType + "\r\n" +
                "Content-Length: " + payload.Length + "\r\n" +
                "Cache-Control: no-store\r\n" +
                "Connection: close\r\n\r\n";
            byte[] headerBytes = Encoding.ASCII.GetBytes(responseHeaders);
            await stream.WriteAsync(headerBytes, 0, headerBytes.Length, cancellationToken);
            if (payload.Length > 0)
            {
                await stream.WriteAsync(payload, 0, payload.Length, cancellationToken);
            }
            await stream.FlushAsync(cancellationToken);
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

        internal static TrackInfo ParseNowPlaying(string json) => ParseNowPlaying(json, out _);

        private static TrackInfo ParseNowPlaying(string json, out bool valid)
        {
            valid = false;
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
                        valid = true;
                        return new TrackInfo
                        {
                            HasSession = true,
                            ItemKind = PlaybackItemKind.Advertisement,
                            Source = "api",
                            Title = "Advertisement",
                            Artist = "Spotify",
                            Album = string.Empty,
                            SpotifyId = string.Empty,
                            IsPlaying = isPlaying,
                            Progress = 0,
                            DeviceName = deviceName,
                            CanTogglePlayPause = true,
                            CanSkipNext = true,
                            CanSkipPrevious = true
                        };
                    }
                    valid = item.ValueKind == JsonValueKind.Null;
                    return TrackInfo.Empty();
                }

                TrackInfo info = ParseItem(item, playingType);
                valid = !string.IsNullOrEmpty(info.Title);
                double progress = info.DurationMs > 0
                    ? Math.Max(0, Math.Min(1, (double)progressMs / info.DurationMs))
                    : 0;

                bool disallowPausing = IsDisallowed(root, "pausing");
                bool disallowResuming = IsDisallowed(root, "resuming");
                bool disallowNext = IsDisallowed(root, "skipping_next");
                bool disallowPrevious = IsDisallowed(root, "skipping_prev");

                info.IsPlaying = isPlaying;
                info.Progress = progress;
                info.DeviceName = deviceName;
                info.CanTogglePlayPause = isPlaying ? !disallowPausing : !disallowResuming;
                info.CanSkipNext = !disallowNext;
                info.CanSkipPrevious = !disallowPrevious;
                return info;
            }
        }

        // Reads the next item from the user's queue. Only the queue head can be the next item;
        // a malformed head is not skipped in favor of a later entry because queue order would
        // then no longer describe what plays next.
        internal static TrackInfo ParseQueueNext(string json) => ParseQueueNext(json, out _);

        private static TrackInfo ParseQueueNext(string json, out bool valid)
        {
            valid = false;
            if (string.IsNullOrEmpty(json)) return null;
            using (JsonDocument document = JsonDocument.Parse(json))
            {
                JsonElement root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return null;
                if (!root.TryGetProperty("queue", out JsonElement queue) ||
                    queue.ValueKind != JsonValueKind.Array)
                {
                    return null;
                }
                if (queue.GetArrayLength() == 0)
                {
                    valid = true;
                    return null;
                }

                JsonElement item = queue[0];
                if (item.ValueKind != JsonValueKind.Object) return null;
                TrackInfo next = ParseItem(item, string.Empty);
                valid = !string.IsNullOrEmpty(next.Title);
                return valid ? next : null;
            }
        }

        // Shared item metadata for the currently playing item and queue entries. Playback-only
        // state (progress, device, control permissions) is filled in by ParseNowPlaying.
        private static TrackInfo ParseItem(JsonElement item, string playingType)
        {
            string title = ReadString(item, "name");
            string artist = ReadArtists(item);
            string albumName = string.Empty;
            string releaseDate = string.Empty;
            string coverUrl = string.Empty;
            bool hasShow = false;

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
                hasShow = true;
                albumName = ReadString(show, "name");
                coverUrl = BestImage(show);
                if (string.IsNullOrEmpty(artist)) artist = ReadString(show, "publisher");
            }

            int durationMs = ReadInt(item, "duration_ms", 0);

            // Only playable tracks can be saved or added to a playlist. Episodes, ads, API
            // local files and unknown items carry no usable track id.
            string itemId = ReadString(item, "id");
            string itemType = ReadString(item, "type");
            bool isLocal = ReadBool(item, "is_local", false);
            PlaybackItemKind itemKind = ClassifyItemKind(itemType, playingType, isLocal, hasShow);
            string spotifyId = itemKind == PlaybackItemKind.Track &&
                               string.Equals(itemType, "track", StringComparison.OrdinalIgnoreCase)
                ? itemId
                : string.Empty;

            return new TrackInfo
            {
                HasSession = true,
                ItemKind = itemKind,
                Source = "api",
                Title = title,
                Artist = artist,
                Album = albumName,
                Year = ReleaseYearLookup.ParseDateYear(releaseDate),
                DurationMs = durationMs,
                SpotifyId = spotifyId,
                CoverUrl = coverUrl
            };
        }

        // Only the item's own type is authoritative when present. Some older responses and fixtures
        // omit the type, so the show shape identifies an episode and everything else falls back to
        // a track (a local file still carries is_local). An unrecognised explicit type stays Unknown
        // so it is never treated as an actionable track.
        private static PlaybackItemKind ClassifyItemKind(string itemType, string playingType,
            bool isLocal, bool hasShow)
        {
            if (string.Equals(playingType, "ad", StringComparison.OrdinalIgnoreCase))
            {
                return PlaybackItemKind.Advertisement;
            }

            string type = string.IsNullOrEmpty(itemType) ? playingType : itemType;
            if (!string.IsNullOrEmpty(type))
            {
                if (string.Equals(type, "track", StringComparison.OrdinalIgnoreCase))
                {
                    return isLocal ? PlaybackItemKind.LocalFile : PlaybackItemKind.Track;
                }
                if (string.Equals(type, "episode", StringComparison.OrdinalIgnoreCase))
                {
                    return PlaybackItemKind.Episode;
                }
                if (string.Equals(type, "ad", StringComparison.OrdinalIgnoreCase))
                {
                    return PlaybackItemKind.Advertisement;
                }
                return PlaybackItemKind.Unknown;
            }

            if (hasShow) return PlaybackItemKind.Episode;
            if (isLocal) return PlaybackItemKind.LocalFile;
            return PlaybackItemKind.Track;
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

        // The machine-readable Spotify error code (for example "invalid_grant"). Kept separate from
        // the human-readable description so classification never depends on server wording, and
        // so diagnostics can log the code without logging arbitrary response text.
        private string ReadSpotifyErrorCode(string json)
        {
            try
            {
                using (JsonDocument document = JsonDocument.Parse(json))
                {
                    JsonElement root = document.RootElement;
                    if (root.ValueKind == JsonValueKind.Object)
                    {
                        string code = ReadString(root, "error");
                        if (!string.IsNullOrEmpty(code)) return code;
                    }
                }
            }
            catch (JsonException ex)
            {
                WarnRequestFailure("reading a token error response", ex);
                return string.Empty;
            }
            WarnMalformed("reading a token error response");
            return string.Empty;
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
            if (_pendingCredentialSave) RetryPendingCredentialSave(force: true);
            _disposeCts.Cancel();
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
