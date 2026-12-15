using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace NowPlaying.Tests
{
    /// <summary>
    /// In-memory <see cref="HttpMessageHandler"/> for tests. It records every request (method,
    /// absolute URL, request/content headers and body text) and answers from a queue of prepared
    /// responses, so no socket or real network call is ever made. A request with no queued
    /// response fails the test with an <see cref="InvalidOperationException"/>.
    ///
    /// Usage:
    ///   var handler = new StubHttpMessageHandler()
    ///       .EnqueueJson(tokenJson)
    ///       .EnqueueJson(playbackJson);
    ///   using (var client = new SpotifyClient(config, null, handler))
    ///   {
    ///       TrackInfo info = await client.GetNowPlayingAsync();
    ///   }
    ///   RecordedRequest first = handler.Requests[0];
    ///
    /// The handler is owned by the caller; the clients' internal test constructors do not dispose
    /// it. It holds no unmanaged resources, so disposing it is optional.
    /// </summary>
    internal sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly object _sync = new object();
        private readonly Queue<Func<HttpRequestMessage, Task<HttpResponseMessage>>> _responses =
            new Queue<Func<HttpRequestMessage, Task<HttpResponseMessage>>>();
        private readonly List<RecordedRequest> _requests = new List<RecordedRequest>();

        public bool Disposed { get; private set; }

        /// <summary>Snapshot of every request handled so far, in send order.</summary>
        public IReadOnlyList<RecordedRequest> Requests
        {
            get
            {
                lock (_sync)
                {
                    return _requests.ToArray();
                }
            }
        }

        /// <summary>
        /// Queues a response with the given status, body and content type. Use
        /// <paramref name="configure"/> for response headers such as Retry-After.
        /// </summary>
        public StubHttpMessageHandler Enqueue(HttpStatusCode statusCode, string body = "",
            string contentType = "application/json", Action<HttpResponseMessage> configure = null)
        {
            return Enqueue(request =>
            {
                var response = new HttpResponseMessage(statusCode)
                {
                    Content = new StringContent(body ?? string.Empty, Encoding.UTF8, contentType)
                };
                configure?.Invoke(response);
                return response;
            });
        }

        /// <summary>
        /// Queues a JSON response. <paramref name="onRequest"/> runs after the request has been
        /// recorded and before the response is returned, for example to advance a fake clock.
        /// </summary>
        public StubHttpMessageHandler EnqueueJson(string json,
            HttpStatusCode statusCode = HttpStatusCode.OK, Action<HttpRequestMessage> onRequest = null)
        {
            return Enqueue(request =>
            {
                onRequest?.Invoke(request);
                return JsonResponse(json, statusCode);
            });
        }

        /// <summary>Queues a custom responder; it may inspect the request and return any response.</summary>
        public StubHttpMessageHandler Enqueue(Func<HttpRequestMessage, HttpResponseMessage> responder)
        {
            if (responder == null) throw new ArgumentNullException(nameof(responder));
            return EnqueueAsync(request => Task.FromResult(responder(request)));
        }

        /// <summary>
        /// Queues an asynchronous responder, for example one that waits on a gate so tests can
        /// control the order in which concurrent requests complete.
        /// </summary>
        public StubHttpMessageHandler EnqueueAsync(Func<HttpRequestMessage, Task<HttpResponseMessage>> responder)
        {
            if (responder == null) throw new ArgumentNullException(nameof(responder));
            lock (_sync)
            {
                _responses.Enqueue(responder);
            }
            return this;
        }

        internal static HttpResponseMessage JsonResponse(string json,
            HttpStatusCode statusCode = HttpStatusCode.OK)
        {
            return new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(json ?? string.Empty, Encoding.UTF8, "application/json")
            };
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            // Snapshot the request before returning: the caller disposes it in a using block right
            // after the response is handled.
            string body = request.Content == null
                ? string.Empty
                : await request.Content.ReadAsStringAsync();
            // NonValidated keeps header values exactly as sent (for example
            // "NowPlaying/1.0 (Windows tray app)") instead of re-formatting parsed values such as
            // User-Agent into a comma-separated product list.
            var recorded = new RecordedRequest(
                request.Method,
                request.RequestUri,
                CopyHeaders(request.Headers.NonValidated),
                request.Content == null
                    ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    : CopyHeaders(request.Content.Headers.NonValidated),
                body);

            Func<HttpRequestMessage, Task<HttpResponseMessage>> responder;
            lock (_sync)
            {
                _requests.Add(recorded);
                if (_responses.Count == 0)
                {
                    throw new InvalidOperationException(
                        "No stub response was queued for " + request.Method + " " + request.RequestUri);
                }
                responder = _responses.Dequeue();
            }

            return await responder(request);
        }

        private static Dictionary<string, string> CopyHeaders(HttpHeadersNonValidated headers)
        {
            var copy = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, HeaderStringValues> header in headers)
            {
                copy[header.Key] = string.Join(", ", header.Value);
            }
            return copy;
        }

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }

    /// <summary>A read-only snapshot of one request seen by <see cref="StubHttpMessageHandler"/>.</summary>
    internal sealed class RecordedRequest
    {
        public RecordedRequest(HttpMethod method, Uri requestUri,
            Dictionary<string, string> headers, Dictionary<string, string> contentHeaders, string body)
        {
            Method = method;
            RequestUri = requestUri;
            Headers = headers;
            ContentHeaders = contentHeaders;
            Body = body;
        }

        public HttpMethod Method { get; }

        public Uri RequestUri { get; }

        /// <summary>The absolute request URL, or an empty string when no URI was supplied.</summary>
        public string Url
        {
            get { return RequestUri == null ? string.Empty : RequestUri.AbsoluteUri; }
        }

        /// <summary>Request headers, case-insensitive.</summary>
        public Dictionary<string, string> Headers { get; }

        /// <summary>Content headers (for example Content-Type), case-insensitive.</summary>
        public Dictionary<string, string> ContentHeaders { get; }

        public string Body { get; }

        public string Header(string name)
        {
            return Headers.TryGetValue(name, out string value) ? value : null;
        }
    }
}
