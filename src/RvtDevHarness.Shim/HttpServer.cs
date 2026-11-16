using System;
using System.Collections.Generic;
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
    /// * Every route except <c>GET /ping</c> requires the <c>X-RvtHarness-Token</c> header, compared in
    ///   constant time against the per-session secret (<see cref="SessionSecret"/>). Loopback is
    ///   reachable by EVERY local user and process, so the token is the only defence against OTHER
    ///   local users/processes; the file that holds it is readable by the current user only. An
    ///   unauthenticated <c>GET /ping</c> answers a minimal <c>{ok,v}</c> body. Host, Origin and
    ///   Content-Type are checked (<see cref="HttpRouting.Evaluate"/>) before the body is read. The
    ///   token is never accepted from the body, never logged, never echoed, and stripped from the body
    ///   forwarded to the core. The human-only transaction gate and save/sync guard remain unreachable
    ///   over any transport.
    /// * Request bodies are hard-capped at <see cref="HttpRouting.MaxBodyBytes"/>, enforced while
    ///   reading rather than from the Content-Length header alone (a chunked request reports -1).
    /// * The URL path — not the JSON body — decides the op.
    ///
    /// Response convention (identical to the pipe): a dispatch outcome always travels as HTTP 200
    /// with the protocol JSON in the body; <c>type:"error"</c> plus <c>code</c> is the contract, not
    /// the HTTP status. Non-200 statuses are reserved for requests that never reached the
    /// dispatcher (413 too large, 400 malformed/version/Host, 401 missing token, 403 non-loopback/Origin,
    /// 404 unknown route, 415 wrong Content-Type).
    /// </summary>
    public sealed class HttpServer
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        private readonly SessionSecret _secret;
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
        /// The session secret is REQUIRED: there is no optional, default or "disabled" mode.
        /// </summary>
        public HttpServer(SessionSecret secret, Func<PingResultResponse> pingFactory, Func<string, string, Action?, PipeResponse> routeRequest)
        {
            _secret = secret ?? throw new ArgumentNullException(nameof(secret));
            _pingFactory = pingFactory ?? throw new ArgumentNullException(nameof(pingFactory));
            _routeRequest = routeRequest ?? throw new ArgumentNullException(nameof(routeRequest));
        }

        /// <summary>
        /// Probes for a free loopback port and, on success, starts the accept loop. A failure to bind
        /// is NOT fatal: it is logged and the shim runs pipe-only with <see cref="BoundPort"/> 0.
        /// </summary>
        public void Start() => Start(HttpRouting.BasePort, HttpRouting.PortAttempts);

        /// <summary>
        /// Test seam for the port range ONLY (so a unit test never probes the shim's real 51100 base,
        /// which a live Revit session may own). The prefix is still built by
        /// <see cref="HttpRouting.PrefixFor"/> (loopback only) and the secret is still required.
        /// </summary>
        internal void Start(int basePort, int attempts)
        {
            BoundPort = HttpPortProbe.TryBind(
                () => new HttpListener(),
                basePort,
                attempts,
                (message, ex) => ShimLog.Debug(message, ex),
                out var listener);

            if (BoundPort == 0 || listener == null)
            {
                BoundPort = 0;
                ShimLog.Error(
                    "HTTP listener could not bind any port in " + basePort + "-" +
                    (basePort + attempts - 1) +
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
                // Routes are matched on the RAW request target, never on Url.AbsolutePath (which net48
                // collapses and decodes and net8 does not): "" for anything malformed, which matches no
                // route. The result carries no control character into the log lines below, and every
                // request log line is built by HttpRouting.RequestLogText, which replaces the query string
                // (if any) with a constant marker.
                var path = HttpRouting.CanonicalPath(request.RawUrl);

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

                // Host, Origin, token, route and Content-Type are decided BEFORE any body is read (an
                // unauthenticated caller, chunked or not, never gets a byte of its body consumed). Header
                // values are passed through exactly as the listener delivers them and are never logged.
                var headers = request.Headers;
                var decision = HttpRouting.Evaluate(
                    method,
                    path,
                    BoundPort,
                    Values(headers, "Host"),
                    Values(headers, "Origin"),
                    Values(headers, SessionSecret.HeaderName),
                    request.ContentType,
                    _secret);

                string op;
                switch (decision.Action)
                {
                    case HttpAction.Reject:
                        ShimLog.Debug("HttpServer rejected " + HttpRouting.RequestLogText(method, path, ": " + decision.Status));
                        Respond(ctx, decision.Status, new ErrorResponse
                        {
                            Code = decision.Code,
                            Message = decision.Message,
                        }.Encode());
                        return;

                    case HttpAction.PingMinimal:
                        ShimLog.Debug("HttpServer request: " + HttpRouting.RequestLogText(method, path, " (unauthenticated ping)"));
                        Respond(ctx, 200, HttpRouting.MinimalPingBody());
                        return;

                    case HttpAction.PingFull:
                        ShimLog.Debug("HttpServer request: " + HttpRouting.RequestLogText(method, path, string.Empty));
                        var ping = _pingFactory();
                        Respond(ctx, 200, ping.Encode());
                        return;

                    case HttpAction.Dispatch:
                        op = decision.Op ?? string.Empty;
                        break;

                    default:
                        // An action this code does not know is never served.
                        Respond(ctx, 500, new ErrorResponse
                        {
                            Code = ErrorCodes.Exception,
                            Message = "the shim failed to handle the request",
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

                // The token travels only in the header; if a client also put one in the body it must not
                // reach the log (or, below, the core).
                ShimLog.Debug(
                    "HttpServer request: " + HttpRouting.RequestLogText(
                        method,
                        path,
                        " " + (SessionSecret.WithoutToken(body) ?? "<unparseable body, " + body.Length + " chars>")));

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
                // bare PipeRequest for it and rejecting that here would make the route unreachable. A
                // core.* op is exempt too: its payload is defined by the Core feature it names.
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

                // Authenticated and parsed from here on: tag every log line this request produces on this
                // thread (the router, the response Debug line) with its sanitised run/request ids. Log
                // metadata only; disposed when this try block exits.
                using var runScope = RunScope.Enter(parsed.RunId, parsed.Id);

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

                // The body goes to the router verbatim apart from a body-level `token` member, which is
                // stripped (a core may read fields this shim never heard of, but never the secret; the
                // HTTP token carrier is ONLY the header). `op` — derived from the URL path above — is what
                // decides where it goes, and the parsed request's Op was overwritten with it so logging
                // reflects the authoritative op. For a core.* op the forwarded JSON's own `op` member is
                // rewritten to that URL-derived op as well (never consulted), so a Core handler reading the
                // body sees the same op the router was given.
                var forward = SessionSecret.WithoutToken(body);
                if (forward == null)
                {
                    Respond(ctx, 400, new ErrorResponse
                    {
                        Id = parsed.Id,
                        Code = ErrorCodes.Exception,
                        Message = "malformed request: expected a JSON object",
                    }.Encode());
                    return;
                }

                if (op.StartsWith(Ops.CorePrefix, StringComparison.Ordinal))
                {
                    forward = HttpRouting.WithOp(forward, op);
                    if (forward == null)
                    {
                        Respond(ctx, 400, new ErrorResponse
                        {
                            Id = parsed.Id,
                            Code = ErrorCodes.Exception,
                            Message = "malformed request: expected a JSON object",
                        }.Encode());
                        return;
                    }
                }

                var response = _routeRequest(op, forward, null);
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
        /// The header's values exactly as the listener delivers them (empty when absent). No splitting,
        /// no trimming: a duplicated header already arrives as ONE comma-joined value, which then fails
        /// the exact-match checks in <see cref="HttpRouting.Evaluate"/>.
        /// </summary>
        private static IReadOnlyList<string> Values(System.Collections.Specialized.NameValueCollection headers, string name)
        {
            return headers.GetValues(name) ?? new string[0];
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
