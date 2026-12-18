using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using NowPlaying.Infrastructure.Spotify;
using NowPlaying.Properties;

namespace NowPlaying.Tests
{
    /// <summary>
    /// Tests for the hardened OAuth loopback callback (task 004). The parser/reader tests are pure
    /// or in-memory; the accept-loop tests use an ephemeral 127.0.0.1 listener and an in-memory
    /// <see cref="StubHttpMessageHandler"/> only. No browser, real Spotify endpoint, real settings
    /// file or cache is involved.
    /// </summary>
    public sealed class SpotifyOAuthCallbackTests
    {
        private const string ValidRequest =
            "GET /callback?code=code-1&state=state-1 HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n";

        private static readonly TimeSpan TestOverallTimeout = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan TestConnectionTimeout = TimeSpan.FromSeconds(2);

        private static TcpListener StartListener(out int port)
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            port = ((IPEndPoint)listener.LocalEndpoint).Port;
            return listener;
        }

        private static async Task WriteRequestAsync(NetworkStream stream, string request)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(request);
            await stream.WriteAsync(bytes, 0, bytes.Length);
            await stream.FlushAsync();
        }

        private static async Task<string> ReadResponseAsync(NetworkStream stream)
        {
            using (var reader = new StreamReader(stream, Encoding.UTF8, false, 1024, leaveOpen: true))
            using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
            {
                return await reader.ReadToEndAsync(cts.Token);
            }
        }

        // ---------- Pure request-head validation ----------

        [Fact]
        public void ParseOAuthCallbackRequest_AcceptsGetCallbackWithMatchingState()
        {
            OAuthCallbackRequest request = SpotifyClient.ParseOAuthCallbackRequest(
                "GET /callback?code=code-123&state=state-1 HTTP/1.1\r\n" +
                "Host: 127.0.0.1:8765\r\n" +
                "User-Agent: test\r\n\r\n",
                "state-1");

            Assert.Equal(OAuthCallbackKind.CodeReceived, request.Kind);
            Assert.Equal("code-123", request.Code);
            Assert.True(request.IsTerminal);
            Assert.Equal(200, request.StatusCode);
            Assert.Null(request.FailureMessage);
        }

        [Fact]
        public void ParseOAuthCallbackRequest_DecodesPercentEncodedCodeAndState()
        {
            OAuthCallbackRequest request = SpotifyClient.ParseOAuthCallbackRequest(
                "GET /callback?code=a%2Fb%2Bc&state=state%2D1 HTTP/1.1\n\n",
                "state-1");

            Assert.Equal(OAuthCallbackKind.CodeReceived, request.Kind);
            Assert.Equal("a/b+c", request.Code);
        }

        [Theory]
        [InlineData("GET /favicon.ico HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n")]
        [InlineData("GET /callback/extra?code=code-123&state=state-1 HTTP/1.1\r\n\r\n")]
        [InlineData("GET /?code=code-123&state=state-1 HTTP/1.1\r\n\r\n")]
        [InlineData("GET /callbackx?code=code-123&state=state-1 HTTP/1.1\r\n\r\n")]
        public void ParseOAuthCallbackRequest_RejectsOtherPathsWithoutEndingTheFlow(string head)
        {
            OAuthCallbackRequest request = SpotifyClient.ParseOAuthCallbackRequest(head, "state-1");

            Assert.Equal(OAuthCallbackKind.WrongPath, request.Kind);
            Assert.False(request.IsTerminal);
            Assert.Equal(404, request.StatusCode);
            Assert.Null(request.Code);
        }

        [Theory]
        [InlineData("POST /callback?code=code-123&state=state-1 HTTP/1.1\r\n\r\n")]
        [InlineData("HEAD /callback?code=code-123&state=state-1 HTTP/1.1\r\n\r\n")]
        [InlineData("get /callback?code=code-123&state=state-1 HTTP/1.1\r\n\r\n")]
        public void ParseOAuthCallbackRequest_RejectsOtherMethodsWithoutEndingTheFlow(string head)
        {
            OAuthCallbackRequest request = SpotifyClient.ParseOAuthCallbackRequest(head, "state-1");

            Assert.Equal(OAuthCallbackKind.WrongMethod, request.Kind);
            Assert.False(request.IsTerminal);
            Assert.Equal(400, request.StatusCode);
        }

        [Theory]
        [InlineData("")]
        [InlineData("GET")]
        [InlineData("GET /callback")]
        [InlineData("GET /callback HTTP/1.1 extra")]
        [InlineData("GET /callback?code=code-123&state=state-1 NOTHTTP")]
        [InlineData("GET http://127.0.0.1:8765/callback?code=code-123&state=state-1 HTTP/1.1")]
        [InlineData("GET  /callback?code=code-123&state=state-1 HTTP/1.1")]
        [InlineData("BROKEN\r\n\r\n")]
        public void ParseOAuthCallbackRequest_RejectsMalformedRequestLines(string head)
        {
            OAuthCallbackRequest request = SpotifyClient.ParseOAuthCallbackRequest(head, "state-1");

            Assert.Equal(OAuthCallbackKind.Malformed, request.Kind);
            Assert.False(request.IsTerminal);
            Assert.Equal(400, request.StatusCode);
        }

        [Fact]
        public void ParseOAuthCallbackRequest_RejectsOversizedRequestLine()
        {
            string head = "GET /callback?state=state-1&code=" +
                          new string('a', SpotifyClient.MaxCallbackRequestLineLength) + " HTTP/1.1\r\n\r\n";

            OAuthCallbackRequest request = SpotifyClient.ParseOAuthCallbackRequest(head, "state-1");

            Assert.Equal(OAuthCallbackKind.TooLarge, request.Kind);
            Assert.False(request.IsTerminal);
            Assert.Equal(400, request.StatusCode);
        }

        [Fact]
        public void ParseOAuthCallbackRequest_RejectsOversizedHeaders()
        {
            string head = "GET /callback?code=code-123&state=state-1 HTTP/1.1\r\n" +
                          "X-Pad: " + new string('a', SpotifyClient.MaxCallbackHeaderBytes) + "\r\n\r\n";

            OAuthCallbackRequest request = SpotifyClient.ParseOAuthCallbackRequest(head, "state-1");

            Assert.Equal(OAuthCallbackKind.TooLarge, request.Kind);
            Assert.False(request.IsTerminal);
            Assert.Equal(400, request.StatusCode);
        }

        [Fact]
        public void ParseOAuthCallbackRequest_RejectsTooManyHeaderLines()
        {
            var builder = new StringBuilder("GET /callback?code=code-123&state=state-1 HTTP/1.1\r\n");
            for (int i = 0; i <= SpotifyClient.MaxCallbackHeaderCount; i++)
            {
                builder.Append("X-N: 1\r\n");
            }
            builder.Append("\r\n");

            OAuthCallbackRequest request = SpotifyClient.ParseOAuthCallbackRequest(builder.ToString(), "state-1");

            Assert.Equal(OAuthCallbackKind.TooLarge, request.Kind);
            Assert.False(request.IsTerminal);
            Assert.Equal(400, request.StatusCode);
        }

        [Fact]
        public void ParseOAuthCallbackRequest_AcceptsHeadersWithinTheLimit()
        {
            var builder = new StringBuilder("GET /callback?code=code-123&state=state-1 HTTP/1.1\r\n");
            for (int i = 0; i < SpotifyClient.MaxCallbackHeaderCount; i++)
            {
                builder.Append("X-N: 1\r\n");
            }
            builder.Append("\r\n");

            OAuthCallbackRequest request = SpotifyClient.ParseOAuthCallbackRequest(builder.ToString(), "state-1");

            Assert.Equal(OAuthCallbackKind.CodeReceived, request.Kind);
            Assert.Equal("code-123", request.Code);
        }

        [Theory]
        [InlineData("code=code-123")]
        [InlineData("code=code-123&state=")]
        [InlineData("code=code-123&state=wrong")]
        [InlineData("error=access_denied&state=wrong")]
        public void ParseOAuthCallbackRequest_RejectsMissingOrIncorrectState(string query)
        {
            OAuthCallbackRequest request = SpotifyClient.ParseOAuthCallbackRequest(
                "GET /callback?" + query + " HTTP/1.1\r\n\r\n", "state-1");

            Assert.Equal(OAuthCallbackKind.StateMismatch, request.Kind);
            Assert.True(request.IsTerminal);
            Assert.Equal(200, request.StatusCode);
            Assert.Contains("did not match", request.FailureMessage);
            Assert.DoesNotContain("code-123", request.FailureMessage);
            Assert.DoesNotContain("state-1", request.FailureMessage);
        }

        [Theory]
        [InlineData("error=access_denied")]
        [InlineData("error=access_denied&code=code-123")]
        [InlineData("error=access_denied&error_description=User+denied+access")]
        public void ParseOAuthCallbackRequest_ClassifiesAccessDeniedAsTerminalFailure(string query)
        {
            OAuthCallbackRequest request = SpotifyClient.ParseOAuthCallbackRequest(
                "GET /callback?" + query + "&state=state-1 HTTP/1.1\r\n\r\n", "state-1");

            Assert.Equal(OAuthCallbackKind.AccessDenied, request.Kind);
            Assert.True(request.IsTerminal);
            Assert.Equal(200, request.StatusCode);
            Assert.Contains("denied", request.FailureMessage);
            Assert.Null(request.Code);
        }

        [Fact]
        public void ParseOAuthCallbackRequest_ClassifiesOtherErrorsWithoutEchoingThem()
        {
            OAuthCallbackRequest request = SpotifyClient.ParseOAuthCallbackRequest(
                "GET /callback?error=server_error&state=state-1 HTTP/1.1\r\n\r\n", "state-1");

            Assert.Equal(OAuthCallbackKind.LoginFailed, request.Kind);
            Assert.True(request.IsTerminal);
            Assert.Equal(200, request.StatusCode);
            Assert.Contains("Spotify login failed", request.FailureMessage);
            Assert.DoesNotContain("server_error", request.FailureMessage);
        }

        [Theory]
        [InlineData("state=state-1")]
        [InlineData("state=state-1&code=")]
        public void ParseOAuthCallbackRequest_RejectsMissingCode(string query)
        {
            OAuthCallbackRequest request = SpotifyClient.ParseOAuthCallbackRequest(
                "GET /callback?" + query + " HTTP/1.1\r\n\r\n", "state-1");

            Assert.Equal(OAuthCallbackKind.MissingCode, request.Kind);
            Assert.True(request.IsTerminal);
            Assert.Equal(200, request.StatusCode);
            Assert.Contains("authorization code", request.FailureMessage);
        }

        // ---------- Bounded request reader ----------

        [Fact]
        public async Task ReadCallbackRequestHeadAsync_ReadsRequestLineAndHeaders()
        {
            string raw = "GET /callback?code=code-1&state=state-1 HTTP/1.1\r\n" +
                         "Host: 127.0.0.1\r\n" +
                         "User-Agent: test\r\n\r\n";
            using (var stream = new MemoryStream(Encoding.ASCII.GetBytes(raw)))
            {
                string head = await SpotifyClient.ReadCallbackRequestHeadAsync(stream, CancellationToken.None);

                Assert.Equal(
                    "GET /callback?code=code-1&state=state-1 HTTP/1.1\nHost: 127.0.0.1\nUser-Agent: test",
                    head);
            }
        }

        [Fact]
        public async Task ReadCallbackRequestHeadAsync_RejectsAnOversizedRequestLine()
        {
            string raw = "GET /callback?state=state-1&code=" +
                         new string('a', SpotifyClient.MaxCallbackRequestLineLength + 10) + " HTTP/1.1\r\n\r\n";
            using (var stream = new MemoryStream(Encoding.ASCII.GetBytes(raw)))
            {
                Assert.Null(await SpotifyClient.ReadCallbackRequestHeadAsync(stream, CancellationToken.None));
            }
        }

        [Fact]
        public async Task ReadCallbackRequestHeadAsync_RejectsOversizedHeaders()
        {
            string raw = "GET /callback?code=code-1&state=state-1 HTTP/1.1\r\n" +
                         "X-Pad: " + new string('a', SpotifyClient.MaxCallbackHeaderBytes + 10) + "\r\n\r\n";
            using (var stream = new MemoryStream(Encoding.ASCII.GetBytes(raw)))
            {
                Assert.Null(await SpotifyClient.ReadCallbackRequestHeadAsync(stream, CancellationToken.None));
            }
        }

        [Fact]
        public async Task ReadCallbackRequestHeadAsync_RejectsTooManyHeaderLines()
        {
            var builder = new StringBuilder("GET /callback?code=code-1&state=state-1 HTTP/1.1\r\n");
            for (int i = 0; i <= SpotifyClient.MaxCallbackHeaderCount; i++)
            {
                builder.Append("X-N: 1\r\n");
            }
            builder.Append("\r\n");
            using (var stream = new MemoryStream(Encoding.ASCII.GetBytes(builder.ToString())))
            {
                Assert.Null(await SpotifyClient.ReadCallbackRequestHeadAsync(stream, CancellationToken.None));
            }
        }

        [Fact]
        public async Task ReadCallbackRequestHeadAsync_ReturnsNullForAnIncompleteOrClosedConnection()
        {
            string partial = "GET /callback?code=code-1&state=state-1 HTTP/1.1\r\nHost: 127.0.0.1\r\n";
            using (var stream = new MemoryStream(Encoding.ASCII.GetBytes(partial)))
            {
                Assert.Null(await SpotifyClient.ReadCallbackRequestHeadAsync(stream, CancellationToken.None));
            }
            using (var closed = new MemoryStream())
            {
                Assert.Null(await SpotifyClient.ReadCallbackRequestHeadAsync(closed, CancellationToken.None));
            }
        }

        // ---------- Accept loop over a bounded loopback socket ----------

        [Fact]
        public async Task WaitForCallbackAsync_RejectsAnIdleConnectionAndStillAcceptsTheRealCallback()
        {
            TcpListener listener = StartListener(out int port);
            string receivedCode = null;
            Task<string> callbackTask = SpotifyClient.WaitForCallbackAsync(
                listener, "state-1",
                code => { receivedCode = code; return Task.CompletedTask; },
                TestOverallTimeout, TimeSpan.FromMilliseconds(300), TestContext.Current.CancellationToken);

            try
            {
                using (var idle = new TcpClient())
                {
                    await idle.ConnectAsync(IPAddress.Loopback, port, TestContext.Current.CancellationToken);
                    NetworkStream idleStream = idle.GetStream();

                    // Send nothing: the per-connection read timeout must reject this probe rather
                    // than consume the only callback.
                    string idleResponse = await ReadResponseAsync(idleStream);
                    Assert.StartsWith("HTTP/1.1 400 Bad Request", idleResponse);
                }

                using (var browser = new TcpClient())
                {
                    await browser.ConnectAsync(IPAddress.Loopback, port, TestContext.Current.CancellationToken);
                    NetworkStream stream = browser.GetStream();
                    await WriteRequestAsync(stream, ValidRequest);
                    string response = await ReadResponseAsync(stream);
                    Assert.StartsWith("HTTP/1.1 200 OK", response);
                    Assert.Contains("Spotify connected", response);
                }

                Assert.Equal("code-1", await callbackTask);
                Assert.Equal("code-1", receivedCode);
            }
            finally
            {
                listener.Stop();
                try { await callbackTask; } catch { }
            }
        }

        [Fact]
        public async Task WaitForCallbackAsync_RejectsOtherPathsAndMethodsWithoutEndingTheFlow()
        {
            TcpListener listener = StartListener(out int port);
            int exchangeCalls = 0;
            Task<string> callbackTask = SpotifyClient.WaitForCallbackAsync(
                listener, "state-1",
                _ => { exchangeCalls++; return Task.CompletedTask; },
                TestOverallTimeout, TestConnectionTimeout, TestContext.Current.CancellationToken);

            try
            {
                using (var probe = new TcpClient())
                {
                    await probe.ConnectAsync(IPAddress.Loopback, port, TestContext.Current.CancellationToken);
                    NetworkStream stream = probe.GetStream();
                    await WriteRequestAsync(stream, "GET /favicon.ico HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n");
                    string response = await ReadResponseAsync(stream);
                    Assert.StartsWith("HTTP/1.1 404 Not Found", response);
                }

                using (var wrongMethod = new TcpClient())
                {
                    await wrongMethod.ConnectAsync(IPAddress.Loopback, port, TestContext.Current.CancellationToken);
                    NetworkStream stream = wrongMethod.GetStream();
                    await WriteRequestAsync(stream,
                        "POST /callback?code=code-1&state=state-1 HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n");
                    string response = await ReadResponseAsync(stream);
                    Assert.StartsWith("HTTP/1.1 400 Bad Request", response);
                }

                using (var browser = new TcpClient())
                {
                    await browser.ConnectAsync(IPAddress.Loopback, port, TestContext.Current.CancellationToken);
                    NetworkStream stream = browser.GetStream();
                    await WriteRequestAsync(stream, ValidRequest);
                    string response = await ReadResponseAsync(stream);
                    Assert.StartsWith("HTTP/1.1 200 OK", response);
                    Assert.Contains("Spotify connected", response);
                }

                Assert.Equal("code-1", await callbackTask);
                Assert.Equal(1, exchangeCalls);
            }
            finally
            {
                listener.Stop();
                try { await callbackTask; } catch { }
            }
        }

        [Fact]
        public async Task WaitForCallbackAsync_IgnoresAConnectionThatClosesWithoutARequest()
        {
            TcpListener listener = StartListener(out int port);
            string receivedCode = null;
            Task<string> callbackTask = SpotifyClient.WaitForCallbackAsync(
                listener, "state-1",
                code => { receivedCode = code; return Task.CompletedTask; },
                TestOverallTimeout, TestConnectionTimeout, TestContext.Current.CancellationToken);

            try
            {
                using (var stray = new TcpClient())
                {
                    await stray.ConnectAsync(IPAddress.Loopback, port, TestContext.Current.CancellationToken);
                }

                using (var browser = new TcpClient())
                {
                    await browser.ConnectAsync(IPAddress.Loopback, port, TestContext.Current.CancellationToken);
                    NetworkStream stream = browser.GetStream();
                    await WriteRequestAsync(stream, ValidRequest);
                    string response = await ReadResponseAsync(stream);
                    Assert.StartsWith("HTTP/1.1 200 OK", response);
                    Assert.Contains("Spotify connected", response);
                }

                Assert.Equal("code-1", await callbackTask);
                Assert.Equal("code-1", receivedCode);
            }
            finally
            {
                listener.Stop();
                try { await callbackTask; } catch { }
            }
        }

        [Fact]
        public async Task WaitForCallbackAsync_TimesOutWhenNoCallbackArrives()
        {
            TcpListener listener = StartListener(out _);
            try
            {
                var started = Stopwatch.StartNew();
                InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    SpotifyClient.WaitForCallbackAsync(listener, "state-1", _ => Task.CompletedTask,
                        TimeSpan.FromMilliseconds(150), TestConnectionTimeout,
                        TestContext.Current.CancellationToken));

                Assert.Contains("timed out", error.Message);
                Assert.True(started.Elapsed < TimeSpan.FromSeconds(5));
            }
            finally
            {
                listener.Stop();
            }
        }

        [Fact]
        public async Task WaitForCallbackAsync_OverallDeadlineAlsoBoundsAnIdleConnection()
        {
            TcpListener listener = StartListener(out int port);
            using (var idle = new TcpClient())
            {
                await idle.ConnectAsync(IPAddress.Loopback, port, TestContext.Current.CancellationToken);
                NetworkStream stream = idle.GetStream();
                Task<string> callbackTask = SpotifyClient.WaitForCallbackAsync(
                    listener, "state-1", _ => Task.CompletedTask,
                    TimeSpan.FromMilliseconds(300), TimeSpan.FromSeconds(5),
                    TestContext.Current.CancellationToken);
                try
                {
                    InvalidOperationException error =
                        await Assert.ThrowsAsync<InvalidOperationException>(() => callbackTask);
                    Assert.Contains("timed out", error.Message);

                    // The accepted connection is disposed when the overall deadline expires.
                    using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2)))
                    {
                        byte[] buffer = new byte[16];
                        int read = await stream.ReadAsync(buffer, cts.Token);
                        Assert.Equal(0, read);
                    }
                }
                finally
                {
                    listener.Stop();
                    try { await callbackTask; } catch { }
                }
            }
        }

        [Fact]
        public async Task WaitForCallbackAsync_StopsWhenCancelled()
        {
            TcpListener listener = StartListener(out _);
            using (var cts = new CancellationTokenSource())
            {
                Task<string> callbackTask = SpotifyClient.WaitForCallbackAsync(
                    listener, "state-1", _ => Task.CompletedTask,
                    TimeSpan.FromSeconds(10), TestConnectionTimeout, cts.Token);
                try
                {
                    cts.Cancel();
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => callbackTask);
                }
                finally
                {
                    listener.Stop();
                    try { await callbackTask; } catch { }
                }
            }
        }

        [Theory]
        [InlineData("GET /callback?code=code-1&state=wrong HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n", "did not match")]
        [InlineData("GET /callback?error=access_denied&state=state-1 HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n", "denied")]
        [InlineData("GET /callback?state=state-1 HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n", "authorization code")]
        public async Task WaitForCallbackAsync_FailsCleanlyAndShowsFailurePageForTerminalErrors(
            string request, string expectedMessage)
        {
            TcpListener listener = StartListener(out int port);
            int exchangeCalls = 0;
            Task<string> callbackTask = SpotifyClient.WaitForCallbackAsync(
                listener, "state-1",
                _ => { exchangeCalls++; return Task.CompletedTask; },
                TestOverallTimeout, TestConnectionTimeout, TestContext.Current.CancellationToken);

            try
            {
                using (var browser = new TcpClient())
                {
                    await browser.ConnectAsync(IPAddress.Loopback, port, TestContext.Current.CancellationToken);
                    NetworkStream stream = browser.GetStream();
                    await WriteRequestAsync(stream, request);
                    string response = await ReadResponseAsync(stream);
                    Assert.StartsWith("HTTP/1.1 200 OK", response);
                    Assert.Contains("Spotify was not connected", response);
                    Assert.DoesNotContain("Spotify connected", response);
                }

                InvalidOperationException error =
                    await Assert.ThrowsAsync<InvalidOperationException>(() => callbackTask);
                Assert.Contains(expectedMessage, error.Message);
                Assert.DoesNotContain("code-1", error.Message);
                Assert.DoesNotContain("state-1", error.Message);
                Assert.Equal(0, exchangeCalls);
            }
            finally
            {
                listener.Stop();
                try { await callbackTask; } catch { }
            }
        }

        [Fact]
        public async Task WaitForCallbackAsync_WritesTheSuccessPageOnlyAfterTheExchangeCompletes()
        {
            TcpListener listener = StartListener(out int port);
            var exchangeStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var finishExchange = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            string exchangedCode = null;
            Task<string> callbackTask = SpotifyClient.WaitForCallbackAsync(
                listener, "state-1",
                async code =>
                {
                    exchangedCode = code;
                    exchangeStarted.TrySetResult(true);
                    await finishExchange.Task;
                },
                TestOverallTimeout, TestConnectionTimeout, TestContext.Current.CancellationToken);

            try
            {
                using (var browser = new TcpClient())
                {
                    await browser.ConnectAsync(IPAddress.Loopback, port, TestContext.Current.CancellationToken);
                    NetworkStream stream = browser.GetStream();
                    await WriteRequestAsync(stream, ValidRequest);
                    await exchangeStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

                    // The exchange is still in flight: no success page may have been sent yet.
                    await Task.Delay(150, TestContext.Current.CancellationToken);
                    Assert.Equal(0, browser.Client.Available);

                    finishExchange.TrySetResult(true);
                    string response = await ReadResponseAsync(stream);
                    Assert.StartsWith("HTTP/1.1 200 OK", response);
                    Assert.Contains("Spotify connected", response);
                }

                Assert.Equal("code-1", await callbackTask);
                Assert.Equal("code-1", exchangedCode);
            }
            finally
            {
                listener.Stop();
                finishExchange.TrySetResult(true);
                try { await callbackTask; } catch { }
            }
        }

        [Fact]
        public async Task WaitForCallbackAsync_ShowsFailurePageAndRethrowsWhenTheExchangeFails()
        {
            TcpListener listener = StartListener(out int port);
            var exchangeFailure = new InvalidOperationException("Spotify rejected the login: invalid_grant");
            int exchangeCalls = 0;
            Task<string> callbackTask = SpotifyClient.WaitForCallbackAsync(
                listener, "state-1",
                _ => { exchangeCalls++; return Task.FromException(exchangeFailure); },
                TestOverallTimeout, TestConnectionTimeout, TestContext.Current.CancellationToken);

            try
            {
                using (var browser = new TcpClient())
                {
                    await browser.ConnectAsync(IPAddress.Loopback, port, TestContext.Current.CancellationToken);
                    NetworkStream stream = browser.GetStream();
                    await WriteRequestAsync(stream, ValidRequest);
                    string response = await ReadResponseAsync(stream);
                    Assert.StartsWith("HTTP/1.1 200 OK", response);
                    Assert.Contains("Spotify was not connected", response);
                    Assert.DoesNotContain("Spotify connected", response);
                }

                InvalidOperationException error =
                    await Assert.ThrowsAsync<InvalidOperationException>(() => callbackTask);
                Assert.Equal(exchangeFailure.Message, error.Message);
                Assert.Equal(1, exchangeCalls);
            }
            finally
            {
                listener.Stop();
                try { await callbackTask; } catch { }
            }
        }

        // ---------- Token exchange and refresh-token presence ----------

        [Fact]
        public async Task CompleteLoginAsync_WithoutRefreshTokenThrowsAndKeepsTheExistingToken()
        {
            var config = new UserSettings
            {
                SpotifyClientId = SpotifyClient.ClientId,
                GrantedScopes = "user-read-currently-playing"
            };
            config.SetRefreshToken("existing-refresh-token");

            var handler = new StubHttpMessageHandler()
                .EnqueueJson("{\"access_token\":\"new-access\",\"token_type\":\"Bearer\",\"expires_in\":3600}");
            var clock = new StubTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
            using (var client = new SpotifyClient(config, null, handler, clock))
            {
                InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
                    () => client.CompleteLoginAsync("code-123", "verifier-456"));

                Assert.Contains("refresh token", error.Message);
                Assert.DoesNotContain("code-123", error.Message);
                Assert.DoesNotContain("verifier-456", error.Message);
                Assert.Equal("existing-refresh-token", config.GetRefreshToken());
                Assert.Equal(SpotifyClient.ClientId, config.SpotifyClientId);
                Assert.True(client.IsConnected);
            }

            IReadOnlyList<RecordedRequest> requests = handler.Requests;
            Assert.Single(requests);
            Assert.Equal(HttpMethod.Post, requests[0].Method);
            Assert.Equal("https://accounts.spotify.com/api/token", requests[0].Url);
            Dictionary<string, string> form = SpotifyClient.ParseQuery(requests[0].Body);
            Assert.Equal("authorization_code", form["grant_type"]);
            Assert.Equal("code-123", form["code"]);
            Assert.Equal("verifier-456", form["code_verifier"]);
            Assert.Equal(SpotifyClient.ClientId, form["client_id"]);
            Assert.Equal(SpotifyClient.RedirectUri, form["redirect_uri"]);
        }
    }
}
