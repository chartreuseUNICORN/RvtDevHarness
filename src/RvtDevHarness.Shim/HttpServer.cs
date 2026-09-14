using System;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// A loopback-only HTTP transport for the shim (design §4), structured exactly like
    /// <see cref="PipeServer"/>: one background accept thread, a loop that never throws out, and
    /// Start/Stop. It is a SECOND transport, never a second dispatch path — every request is handed to
    /// the SAME router the pipe uses (<c>ShimApp.RouteRequest</c>), which is the only thing that decides
    /// whether a request reaches the loaded core, the one <see cref="RequestDispatcher"/>, or neither.
    /// There is still one work-item slot, one ExternalEvent, and one transaction-gate decision (made
    /// type-side in <see cref="CommandInvoker.Invoke"/>).
    ///
    /// Security posture:
    /// * Bound to <c>http://127.0.0.1:&lt;port&gt;/</c> only (see <see cref="HttpRouting.PrefixFor"/>).
    ///   Never a wildcard prefix, so the listener is unreachable from off-box; a non-loopback caller
    ///   is additionally refused in <see cref="Handle"/> as defence in depth.
    /// * There is no authentication, by design and by the same reasoning as the named pipe: this is a
    ///   developer harness whose trust boundary is "anything already running as this user". Any local
    ///   process running as this user can already drive the pipe, hot-load a DLL, or attach a
    ///   debugger to Revit. The controls that matter are the human-only transaction gate and
    ///   save/sync guard, and neither is reachable over any transport.
    /// * Request bodies are hard-capped at <see cref="HttpRouting.MaxBodyBytes"/>, enforced while
    ///   reading rather than from the Content-Length header alone (a chunked request reports -1).
    /// * The URL path — not the JSON body — decides the op.
    ///
    /// Response convention (identical to the pipe): a dispatch outcome always travels as HTTP 200
    /// with the protocol JSON in the body; <c>type:"error"</c> plus <c>code</c> is the contract, not
    /// the HTTP status. Non-200 statuses are reserved for requests that never reached the
    /// dispatcher (413 too large, 400 malformed/version, 403 non-loopback, 404 unknown route).
    /// </summary>
    public sealed class HttpServer
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        private readonly Func<PingResultResponse> _pingFactory;
        private readonly Func<string, string, Action?, PipeResponse> _routeRequest;

        private HttpListener? _listener;
        private Thread? _thread;
        private volatile bool _stop;

        /// <summary>The bound loopback port, or 0 when the listener could not bind (HTTP disabled).</summary>
        public int BoundPort { get; private set; }

        /// <summary>
        /// Both collaborators are injected factories owned by <see cref="ShimApp"/>, for the same reason:
        /// a transport that built its own ping payload — or decided for itself where a request goes —
        /// could drift from the other transport's answer. This class decides nothing but bytes.
        /// </summary>
        public HttpServer(Func<PingResultResponse> pingFactory, Func<string, string, Action?, PipeResponse> routeRequest)
        {
            _pingFactory = pingFactory ?? throw new ArgumentNullException(nameof(pingFactory));
            _routeRequest = routeRequest ?? throw new ArgumentNullException(nameof(routeRequest));
        }

        /// <summary>
        /// Probes for a free loopback port and, on success, starts the accept loop. A failure to bind
        /// is NOT fatal: it is logged and the shim runs pipe-only with <see cref="BoundPort"/> 0.
        /// </summary>
        public void Start()
        {
            BoundPort = HttpPortProbe.TryBind(
                () => new HttpListener(),
                HttpRouting.BasePort,
                HttpRouting.PortAttempts,
                (message, ex) => ShimLog.Debug(message, ex),
                out var listener);

            if (BoundPort == 0 || listener == null)
            {
                BoundPort = 0;
                ShimLog.Error(
                    "HTTP listener could not bind any port in " + HttpRouting.BasePort + "-" +
                    (HttpRouting.BasePort + HttpRouting.PortAttempts - 1) +
                    "; HTTP transport disabled (pipe still works).");
                return;
            }

            _listener = listener;
            _thread = new Thread(() => RunLoop(listener))
            {
                IsBackground = true,
                Name = "RvtDevHarness.HttpServer",
            };
            _thread.Start();
            ShimLog.Info("HttpServer started on " + HttpRouting.PrefixFor(BoundPort));
        }

        /// <summary>Signals shutdown, closes the listener (which unblocks GetContext), then joins the thread.</summary>
        public void Stop()
        {
            _stop = true;

            var listener = _listener;
            if (listener != null)
            {
                try
                {
                    listener.Stop();
                }
                catch (Exception ex)
                {
                    ShimLog.Debug("HttpServer listener stop failed (usually harmless).", ex);
                }

                try
                {
                    listener.Close();
                }
                catch (Exception ex)
                {
                    ShimLog.Debug("HttpServer listener close failed (usually harmless).", ex);
                }
            }

            try
            {
                _thread?.Join(2000);
            }
            catch (Exception ex)
            {
                ShimLog.Debug("HttpServer thread join failed.", ex);
            }

            ShimLog.Info("HttpServer stopped.");
        }

        /// <summary>
        /// Accept loop. Each context is handed to the thread pool rather than handled inline: a second
        /// client must get the dispatcher's honest <c>error{busy}</c> immediately instead of silently
        /// queueing behind an in-flight run (which would defeat the single-work-item contract's
        /// back-pressure). Never throws out.
        /// </summary>
        private void RunLoop(HttpListener listener)
        {
            while (!_stop)
            {
                HttpListenerContext ctx;
                try
                {
                    ctx = listener.GetContext();
                }
                catch (Exception ex)
                {
                    if (_stop || !IsStillListening(listener))
                    {
                        break;
                    }

                    ShimLog.Error("HttpServer accept error; continuing.", ex);
                    continue;
                }

                if (_stop)
                {
                    TryAbort(ctx);
                    break;
                }

                try
                {
                    ThreadPool.QueueUserWorkItem(_ => Handle(ctx));
                }
                catch (Exception ex)
                {
                    ShimLog.Error("HttpServer could not queue a request; answering inline.", ex);
                    Handle(ctx);
                }
            }
        }

        private static bool IsStillListening(HttpListener listener)
        {
            try
            {
                return listener.IsListening;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static void TryAbort(HttpListenerContext ctx)
        {
            try
            {
                ctx.Response.Abort();
            }
            catch (Exception)
            {
                // Shutting down; nothing to salvage.
            }
        }

        /// <summary>Handles one request. Never throws (it runs on a pool thread).</summary>
        private void Handle(HttpListenerContext ctx)
        {
            try
            {
                var request = ctx.Request;
                var method = request.HttpMethod ?? string.Empty;
                var path = request.Url?.AbsolutePath ?? string.Empty;

                // Defence in depth: the prefix already restricts this listener to loopback, so a
                // non-loopback peer should be impossible. Refuse rather than serve if that ever changes.
                var remote = request.RemoteEndPoint;
                if (remote == null || remote.Address == null || !IPAddress.IsLoopback(remote.Address))
                {
                    ShimLog.Error("HttpServer refused a non-loopback request from " + (remote == null ? "<unknown>" : remote.ToString()) + ".");
                    Respond(ctx, 403, new ErrorResponse
                    {
                        Code = ErrorCodes.Denied,
                        Message = "loopback only",
                    }.Encode());
                    return;
                }

                if (HttpRouting.IsPing(method, path))
                {
                    ShimLog.Debug("HttpServer request: " + method + " " + path);
                    var ping = _pingFactory();
                    Respond(ctx, 200, ping.Encode());
                    return;
                }

                var op = string.Equals(method, "POST", StringComparison.Ordinal)
                    ? HttpRouting.OpForPost(path)
                    : null;

                if (op == null)
                {
                    ShimLog.Debug("HttpServer request: " + method + " " + path + " (unknown route)");
                    Respond(ctx, 404, new ErrorResponse
                    {
                        Code = ErrorCodes.Exception,
                        Message = "unknown route; use GET /ping or POST /run|/query|/eval|/core/reload|/preview|/preview/clear",
                    }.Encode());
                    return;
                }

                if (request.ContentLength64 > HttpRouting.MaxBodyBytes)
                {
                    Respond(ctx, 413, new ErrorResponse
                    {
                        Code = ErrorCodes.Exception,
                        Message = "request body too large",
                    }.Encode());
                    return;
                }

                string body;
                if (!TryReadBody(request, out body))
                {
                    Respond(ctx, 413, new ErrorResponse
                    {
                        Code = ErrorCodes.Exception,
                        Message = "request body too large",
                    }.Encode());
                    return;
                }

                ShimLog.Debug("HttpServer request: " + method + " " + path + " " + body);

                PipeRequest parsed;
                try
                {
                    parsed = PipeRequest.Parse(body);
                }
                catch (Exception ex)
                {
                    Respond(ctx, 400, new ErrorResponse
                    {
                        Code = ErrorCodes.Exception,
                        Message = "malformed request: " + ex.Message,
                    }.Encode());
                    return;
                }

                // Shape check, not a permission check: every dispatch route but "preview-clear" carries
                // a run-shaped payload. "preview-clear" deliberately carries none, so Parse hands back a
                // bare PipeRequest for it and rejecting that here would make the route unreachable.
                if (HttpRouting.RequiresRunPayload(op) && !(parsed is RunRequest))
                {
                    Respond(ctx, 400, new ErrorResponse
                    {
                        Id = parsed.Id,
                        Code = ErrorCodes.Exception,
                        Message = "malformed request: expected a run/query/eval request",
                    }.Encode());
                    return;
                }

                // The URL path is authoritative: a body cannot relabel itself as a different verb.
                // (Only logging depends on it — the gate decides on the loaded type, not the op.)
                parsed.Op = op;

                if (parsed.V > ProtocolConstants.Version)
                {
                    Respond(ctx, 400, new ErrorResponse
                    {
                        Id = parsed.Id,
                        Code = ErrorCodes.Version,
                        Message = "server v" + ProtocolConstants.Version,
                    }.Encode());
                    return;
                }

                // The raw body goes to the router verbatim (a core may read fields this shim never heard
                // of); `op` — derived from the URL path above — is what decides where it goes, and the
                // parsed request's Op was overwritten with it so logging reflects the authoritative op.
                var response = _routeRequest(op, body, null);
                response.Id = parsed.Id;
                var responseLine = response.Encode();
                ShimLog.Debug("HttpServer response: " + responseLine);
                Respond(ctx, 200, responseLine);
            }
            catch (Exception ex)
            {
                ShimLog.Error("HttpServer request handling failed.", ex);
                try
                {
                    Respond(ctx, 500, new ErrorResponse
                    {
                        Code = ErrorCodes.Exception,
                        Message = "the shim failed to handle the request: " + ex.Message,
                    }.Encode());
                }
                catch (Exception writeEx)
                {
                    ShimLog.Debug("HttpServer could not write the failure response.", writeEx);
                    TryAbort(ctx);
                }
            }
        }

        /// <summary>
        /// Reads the whole body as UTF-8 (no BOM), refusing anything over
        /// <see cref="HttpRouting.MaxBodyBytes"/>. The cap is enforced on bytes actually read, not on
        /// Content-Length, because a chunked request reports a length of -1.
        /// </summary>
        private static bool TryReadBody(HttpListenerRequest request, out string body)
        {
            body = string.Empty;
            var buffer = new byte[8192];
            using (var buffered = new MemoryStream())
            {
                var stream = request.InputStream;
                int read;
                while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (buffered.Length + read > HttpRouting.MaxBodyBytes)
                    {
                        return false;
                    }

                    buffered.Write(buffer, 0, read);
                }

                body = Utf8NoBom.GetString(buffered.ToArray());
                return true;
            }
        }

        private static void Respond(HttpListenerContext ctx, int statusCode, string json)
        {
            var bytes = Utf8NoBom.GetBytes(json);
            var response = ctx.Response;
            response.StatusCode = statusCode;
            response.ContentType = "application/json; charset=utf-8";
            response.ContentLength64 = bytes.Length;
            response.OutputStream.Write(bytes, 0, bytes.Length);
            response.OutputStream.Flush();
            response.Close();
        }
    }
}
