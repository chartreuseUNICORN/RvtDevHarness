using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// A synchronous named-pipe server on a dedicated background thread. One request per
    /// connection (UTF-8, no BOM, one line). The accept loop survives any per-connection exception
    /// (log + continue) so a malformed request never kills the server.
    ///
    /// This class owns TRANSPORT ONLY. Where a request goes is decided by the ONE router
    /// (<c>ShimApp.RouteRequest</c>) shared verbatim with <see cref="HttpServer"/>, and the run sequence
    /// (claim the work-item slot → raise the ExternalEvent → ack → await the TCS) still lives in
    /// <see cref="RequestDispatcher"/>, so the two transports cannot drift into two queues, two routing
    /// tables, or two gate paths. The ping payload likewise comes from a factory owned by
    /// <see cref="ShimApp"/> so both transports report identical state.
    ///
    /// Shutdown mechanism: <see cref="Stop"/> sets a flag and self-connects a throwaway client to
    /// the pipe, which releases the blocking <see cref="NamedPipeServerStream.WaitForConnection"/>;
    /// the loop then observes the flag and exits cleanly (no unhandled exception on the thread).
    ///
    /// Access control (Phase 1 item 4; threat-model row 1): the pipe is created ONLY through
    /// <see cref="CreateServerStream"/>, whose DACL admits the current user and nobody else (no
    /// Everyone, no ANONYMOUS LOGON), and EVERY request except a minimal <c>ping</c> must carry the
    /// session token in its envelope (<c>token</c>), compared in constant time with
    /// <see cref="SessionSecret.Matches"/> before anything is dispatched. There is no fallback to an
    /// un-ACL'd pipe and no mode that skips the secret. The token is never logged, never answered and
    /// never forwarded to the router (and so never reaches the core).
    /// </summary>
    public sealed class PipeServer
    {
        private readonly string _pipeName;
        private readonly SessionSecret _secret;
        private readonly Func<PingResultResponse> _pingFactory;
        private readonly Func<string, string, Action?, PipeResponse> _routeRequest;

        private Thread? _thread;
        private volatile bool _stop;

        // Set by Stop() so the loop's create-failure back-off wakes at once instead of finishing its sleep.
        private readonly ManualResetEventSlim _stopSignal = new ManualResetEventSlim(false);
        private int _createFailures;

        /// <summary>
        /// Back-off between attempts to create the loop's next pipe instance after one failed (e.g. another
        /// process took the name in the gap between two instances; audit WP-1.2b F2).
        /// </summary>
        internal const int CreateRetryDelayMs = 250;

        /// <summary>Total failed attempts to create the loop's next instance since construction (test observable).</summary>
        internal int CreateFailures => Volatile.Read(ref _createFailures);

        /// <summary>
        /// Both collaborators are injected factories owned by <see cref="ShimApp"/> so the two transports
        /// cannot drift into two views of the session or two routing tables. The secret is required:
        /// there is no default and no disabled mode.
        /// </summary>
        public PipeServer(int pid, SessionSecret secret, Func<PingResultResponse> pingFactory, Func<string, string, Action?, PipeResponse> routeRequest)
        {
            _pipeName = PipeNaming.ForPid(pid);
            _secret = secret ?? throw new ArgumentNullException(nameof(secret));
            _pingFactory = pingFactory ?? throw new ArgumentNullException(nameof(pingFactory));
            _routeRequest = routeRequest ?? throw new ArgumentNullException(nameof(routeRequest));
        }

        /// <summary>True once <see cref="Start"/> created the pipe with its ACL and began accepting.</summary>
        internal bool Started { get; private set; }

        /// <summary>
        /// THE one place a server pipe is constructed, and the one place its ACL is applied: a single
        /// Allow-FullControl ACE for the current user. <c>FullControl</c> includes
        /// <c>CreateNewInstance</c>, so the loop's next instance of the same name is permitted. There is
        /// no fallback to an un-ACL'd stream: any failure propagates to the caller.
        /// net48: an explicit protected <see cref="PipeSecurity"/>. net8: <c>PipeOptions.CurrentUserOnly</c>
        /// with a null security (a non-null one throws with CurrentUserOnly; the runtime builds the
        /// owner-only descriptor itself).
        ///
        /// The in/out buffer sizes MUST stay 0, 0: with a zero out-buffer a server <c>Write</c> returns only
        /// once the client has read the bytes, whereas with a non-zero buffer the write completes into the
        /// buffer and the loop's <c>Disconnect</c> then DISCARDS any reply the client has not read yet
        /// (audit WP-1.2b F1: lost <c>unauthorized</c>/ping/terminal lines). The fixture's <c>LateReader_*</c>
        /// tests are red with non-zero sizes.
        /// </summary>
        internal static NamedPipeServerStream CreateServerStream(string pipeName)
        {
#if NETFRAMEWORK
            SecurityIdentifier sid;
            using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
            {
                sid = identity.User ?? throw new InvalidOperationException("current user SID unavailable");
            }

            PipeSecurity ps = new PipeSecurity();
            ps.AddAccessRule(new PipeAccessRule(sid, PipeAccessRights.FullControl, AccessControlType.Allow));
            ps.SetOwner(sid);
            ps.SetAccessRuleProtection(true, false);
            return new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.None, 0, 0, ps);
#else
            return NamedPipeServerStreamAcl.Create(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.CurrentUserOnly, 0, 0, null);
#endif
        }

        /// <summary>
        /// Starts the accept loop on a background thread, after a preflight that creates (and disposes)
        /// one ACL'd instance: a deterministic failure (ACL cannot be built, or the name is already taken
        /// by another first instance) must fail closed here instead of spinning in the loop's
        /// catch-and-continue. On failure the pipe is NOT started and <see cref="Started"/> stays false.
        /// </summary>
        public void Start()
        {
            try
            {
                using (CreateServerStream(_pipeName))
                {
                }
            }
            catch (Exception ex)
            {
                ShimLog.Error("SECURITY: pipe could not be created with its current-user ACL (or the name is already taken); pipe NOT started (fail closed).", ex);
                return;
            }

            _thread = new Thread(RunLoop)
            {
                IsBackground = true,
                Name = "RvtDevHarness.PipeServer",
            };
            _thread.Start();
            Started = true;
            ShimLog.Info($@"PipeServer started on \\.\pipe\{_pipeName}");
        }

        /// <summary>Signals shutdown and unblocks the accept loop, then joins the thread.</summary>
        public void Stop()
        {
            _stop = true;
            _stopSignal.Set();
            if (_thread == null)
            {
                ShimLog.Info("PipeServer was not started; nothing to stop.");
                return;
            }

            try
            {
                // Self-connect to release a blocked WaitForConnection. Best-effort.
                using var client = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut);
                client.Connect(500);
            }
            catch (Exception ex)
            {
                ShimLog.Debug("PipeServer self-connect on stop failed (usually harmless).", ex);
            }

            try
            {
                _thread?.Join(2000);
            }
            catch (Exception ex)
            {
                ShimLog.Debug("PipeServer thread join failed.", ex);
            }

            ShimLog.Info("PipeServer stopped.");
        }

        private void RunLoop()
        {
            // Consecutive failures to create the next instance. Between two instances the name has no
            // instance at all, so another process can take it (max instances 1) and every create then
            // fails until it lets go. Back off and log once per streak instead of spinning a log line per
            // iteration; Stop() wakes the back-off through _stopSignal.
            var createFailureStreak = 0;

            while (!_stop)
            {
                NamedPipeServerStream server;
                try
                {
                    server = CreateServerStream(_pipeName);
                }
                catch (Exception ex)
                {
                    if (_stop)
                    {
                        break;
                    }

                    Interlocked.Increment(ref _createFailures);
                    if (createFailureStreak++ == 0)
                    {
                        ShimLog.Error($"SECURITY: PipeServer could not create its next pipe instance (the name may be held by another process, which would then receive clients' requests); retrying every {CreateRetryDelayMs} ms, logged once until it succeeds.", ex);
                    }

                    _stopSignal.Wait(CreateRetryDelayMs);
                    continue;
                }

                if (createFailureStreak > 0)
                {
                    ShimLog.Info($"PipeServer created its pipe instance again after {createFailureStreak} failed attempt(s).");
                    createFailureStreak = 0;
                }

                try
                {
                    using (server)
                    {
                        server.WaitForConnection();

                        if (_stop)
                        {
                            break;
                        }

                        HandleConnection(server);

                        try
                        {
                            if (server.IsConnected)
                            {
                                server.Disconnect();
                            }
                        }
                        catch (Exception ex)
                        {
                            ShimLog.Debug("PipeServer disconnect failed.", ex);
                        }
                    }
                }
                catch (Exception ex)
                {
                    // Any per-connection failure (pipe broken, IO error, etc.) must not kill the
                    // loop. Log and accept the next connection.
                    if (!_stop)
                    {
                        ShimLog.Error("PipeServer connection error; continuing.", ex);
                    }
                }
            }
        }

        private void HandleConnection(Stream stream)
        {
            string? requestLine;
            try
            {
                requestLine = ReadLine(stream);
            }
            catch (Exception ex)
            {
                ShimLog.Error("PipeServer failed to read request line.", ex);
                WriteLine(stream, new ErrorResponse
                {
                    Code = ErrorCodes.Exception,
                    Message = "failed to read request: " + ex.Message,
                }.Encode());
                return;
            }

            if (string.IsNullOrEmpty(requestLine))
            {
                // Empty line (e.g. the stop self-connect, or a client that hung up). Ignore.
                return;
            }

            ShimLog.Debug(RequestLogLine(requestLine));

            PipeRequest request;
            try
            {
                request = PipeRequest.Parse(requestLine!);
            }
            catch (Exception ex)
            {
                WriteLine(stream, new ErrorResponse { Code = ErrorCodes.Exception, Message = "malformed request: " + ex.Message }.Encode());
                return;
            }

            if (request.V > ProtocolConstants.Version)
            {
                WriteLine(stream, new ErrorResponse
                {
                    Id = request.Id,
                    Code = ErrorCodes.Version,
                    Message = "server v" + ProtocolConstants.Version,
                }.Encode());
                return;
            }

            // Authentication, BEFORE any dispatch. A null (absent / non-string) token never matches; the
            // compare is constant time (SessionSecret.FixedTimeEquals).
            var authed = _secret.Matches(request.Token);

            if (string.Equals(request.Op, Ops.Ping, StringComparison.Ordinal))
            {
                if (!authed)
                {
                    // Same rule and same body as an unauthenticated HTTP GET /ping: exactly {ok, v}, no id,
                    // nothing about the session.
                    WriteResponseLine(stream, HttpRouting.MinimalPingBody());
                    return;
                }

                // One shared factory (ShimApp.BuildPing) so pipe and HTTP always report the same
                // gate/guard/port/core state — a transport must never publish its own view of them.
                var ping = _pingFactory();
                ping.Id = request.Id;
                WriteResponseLine(stream, ping.Encode());
                return;
            }

            if (!authed)
            {
                // Every other op (run, query, eval, core-reload, preview, preview-clear, core.*, unknown,
                // mixed-case "Ping"). The text is constant: it never echoes anything the client sent.
                // No ack is written; the router is never reached.
                WriteLine(stream, new ErrorResponse
                {
                    Id = request.Id,
                    Code = ErrorCodes.Unauthorized,
                    Message = "missing or invalid token",
                }.Encode());
                return;
            }

            // Authenticated from here on: tag every log line this request produces on this thread (the
            // router, the ack callback, the response Debug line) with its sanitised run/request ids. Log
            // metadata only; disposed when this method returns.
            using var runScope = RunScope.Enter(request.RunId, request.Id);

            // What the router (and so the core) receives never carries the envelope token.
            var forward = SessionSecret.WithoutToken(requestLine);
            if (forward == null)
            {
                WriteLine(stream, new ErrorResponse { Id = request.Id, Code = ErrorCodes.Exception, Message = "malformed request: could not prepare the request for routing" }.Encode());
                return;
            }

            HandleRouted(stream, request, forward);
        }

        /// <summary>
        /// The ONE source of the pipe's per-request Debug log text. The envelope <c>token</c> is removed
        /// (<see cref="SessionSecret.WithoutToken"/>); a line that cannot be parsed is reduced to its
        /// length, because an unparseable line cannot be scrubbed and may still contain the token. The raw
        /// line is never logged.
        /// </summary>
        internal static string RequestLogLine(string? requestLine) =>
            "PipeServer request: " + (SessionSecret.WithoutToken(requestLine) ?? "<unparseable request, " + (requestLine?.Length ?? 0) + " chars>");

        /// <summary>
        /// Transport half of every non-ping request: hand the RAW request line plus its op to the ONE
        /// router (<c>ShimApp.RouteRequest</c>, shared with the HTTP transport), writing the
        /// <c>ack{queued}</c> line from the onQueued callback — the same point the ack was written before
        /// the router existed, i.e. only once the work has actually been accepted onto the UI thread.
        ///
        /// The pipe has no URL path, so a request's own <c>op</c> field is the op here. It is still never
        /// a permission input: the transaction gate decides on the loaded TYPE inside
        /// <see cref="CommandInvoker.Invoke"/>, and <c>core-reload</c> loads a core, never an impl.
        /// All queueing, timeout and slot semantics (design §6) stay in <see cref="RequestDispatcher"/>;
        /// nothing here may short-circuit them.
        /// </summary>
        private void HandleRouted(Stream stream, PipeRequest request, string requestLine)
        {
            var response = _routeRequest(
                request.Op,
                requestLine,
                () => WriteLine(stream, new AckResponse { Id = request.Id, Status = "queued" }.Encode()));

            // This connection's request id is authoritative for the reply written on it.
            response.Id = request.Id;
            WriteResponseLine(stream, response.Encode());
        }

        private static void WriteResponseLine(Stream stream, string responseLine)
        {
            ShimLog.Debug($"PipeServer response: {responseLine}");
            WriteLine(stream, responseLine);
        }

        /// <summary>Reads one UTF-8 line (up to '\n', trailing '\r' stripped). Null at EOF with no bytes.</summary>
        private static string? ReadLine(Stream stream)
        {
            var bytes = new List<byte>(256);
            var any = false;
            while (true)
            {
                var b = stream.ReadByte();
                if (b < 0)
                {
                    break;
                }
                any = true;
                if (b == '\n')
                {
                    break;
                }
                bytes.Add((byte)b);
            }

            if (!any)
            {
                return null;
            }

            if (bytes.Count > 0 && bytes[bytes.Count - 1] == (byte)'\r')
            {
                bytes.RemoveAt(bytes.Count - 1);
            }

            return new UTF8Encoding(false).GetString(bytes.ToArray());
        }

        /// <summary>Writes one UTF-8 line (no BOM) terminated by '\n' and flushes.</summary>
        private static void WriteLine(Stream stream, string line)
        {
            var bytes = new UTF8Encoding(false).GetBytes(line + "\n");
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush();
        }
    }
}
