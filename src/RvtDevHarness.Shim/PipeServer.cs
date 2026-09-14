using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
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
    /// </summary>
    public sealed class PipeServer
    {
        private readonly string _pipeName;
        private readonly Func<PingResultResponse> _pingFactory;
        private readonly Func<string, string, Action?, PipeResponse> _routeRequest;

        private Thread? _thread;
        private volatile bool _stop;

        /// <summary>
        /// Both collaborators are injected factories owned by <see cref="ShimApp"/> so the two transports
        /// cannot drift into two views of the session or two routing tables.
        /// </summary>
        public PipeServer(int pid, Func<PingResultResponse> pingFactory, Func<string, string, Action?, PipeResponse> routeRequest)
        {
            _pipeName = PipeNaming.ForPid(pid);
            _pingFactory = pingFactory ?? throw new ArgumentNullException(nameof(pingFactory));
            _routeRequest = routeRequest ?? throw new ArgumentNullException(nameof(routeRequest));
        }

        /// <summary>Starts the accept loop on a background thread.</summary>
        public void Start()
        {
            _thread = new Thread(RunLoop)
            {
                IsBackground = true,
                Name = "RvtDevHarness.PipeServer",
            };
            _thread.Start();
            ShimLog.Info($@"PipeServer started on \\.\pipe\{_pipeName}");
        }

        /// <summary>Signals shutdown and unblocks the accept loop, then joins the thread.</summary>
        public void Stop()
        {
            _stop = true;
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
            while (!_stop)
            {
                try
                {
                    using var server = new NamedPipeServerStream(
                        _pipeName,
                        PipeDirection.InOut,
                        1,
                        PipeTransmissionMode.Byte,
                        PipeOptions.None);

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

            ShimLog.Debug($"PipeServer request: {requestLine}");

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

            if (string.Equals(request.Op, Ops.Ping, StringComparison.Ordinal))
            {
                // One shared factory (ShimApp.BuildPing) so pipe and HTTP always report the same
                // gate/guard/port/core state — a transport must never publish its own view of them.
                var ping = _pingFactory();
                ping.Id = request.Id;
                WriteResponseLine(stream, ping.Encode());
                return;
            }

            HandleRouted(stream, request, requestLine!);
        }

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
