using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using Autodesk.Revit.UI;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// A synchronous named-pipe server on a dedicated background thread. One request per
    /// connection (UTF-8, no BOM, one line). This build serves <c>ping</c> only; <c>run</c> is
    /// explicitly denied (the execute path lands in a later step). The accept loop survives any
    /// per-connection exception (log + continue) so a malformed request never kills the server.
    ///
    /// Shutdown mechanism: <see cref="Stop"/> sets a flag and self-connects a throwaway client to
    /// the pipe, which releases the blocking <see cref="NamedPipeServerStream.WaitForConnection"/>;
    /// the loop then observes the flag and exits cleanly (no unhandled exception on the thread).
    /// </summary>
    public sealed class PipeServer
    {
        private readonly int _pid;
        private readonly string _pipeName;
        private readonly string _revitVersion;
        private readonly string _shimVersion;
        private readonly string _shimHash;
        private readonly bool _canConstructCommandData;
        private readonly HarnessEventHandler? _eventHandler;
        private readonly ExternalEvent? _externalEvent;

        /// <summary>Absolute ceiling on a request's ExternalEvent wait (design §6): 10 minutes.</summary>
        private const long MaxTimeoutMs = 600000;

        /// <summary>Default ExternalEvent wait when a request omits/zeroes timeoutMs.</summary>
        private const long DefaultTimeoutMs = 120000;

        private Thread? _thread;
        private volatile bool _stop;

        public PipeServer(
            int pid,
            string revitVersion,
            string shimVersion,
            string shimHash,
            bool canConstructCommandData,
            HarnessEventHandler? eventHandler,
            ExternalEvent? externalEvent)
        {
            _pid = pid;
            _pipeName = PipeNaming.ForPid(pid);
            _revitVersion = revitVersion ?? string.Empty;
            _shimVersion = shimVersion ?? string.Empty;
            _shimHash = shimHash ?? string.Empty;
            _canConstructCommandData = canConstructCommandData;
            _eventHandler = eventHandler;
            _externalEvent = externalEvent;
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

            if (request.Op == Ops.Run && request is RunRequest runRequest)
            {
                HandleRun(stream, runRequest);
                return;
            }

            var responseLine = BuildSimpleResponse(request);
            ShimLog.Debug($"PipeServer response: {responseLine}");
            WriteLine(stream, responseLine);
        }

        private string BuildSimpleResponse(PipeRequest request)
        {
            switch (request.Op)
            {
                case Ops.Ping:
                    return new PingResultResponse
                    {
                        Id = request.Id,
                        Ok = true,
                        Pid = _pid,
                        RevitVersion = _revitVersion,
                        ShimVersion = _shimVersion,
                        ShimHash = _shimHash,
                        CanConstructCommandData = _canConstructCommandData,
                    }.Encode();

                default:
                    return new ErrorResponse
                    {
                        Id = request.Id,
                        Code = ErrorCodes.Exception,
                        Message = "unknown op '" + request.Op + "'",
                    }.Encode();
            }
        }

        /// <summary>
        /// Run op (design §6): claim the single work-item slot (occupied → error{busy}, no ack), raise the
        /// ExternalEvent, and on Accepted write ack{queued} then await the handler's TCS up to the request
        /// timeout. On timeout, mark the item Abandoned and answer error{timeout} WITHOUT releasing the slot
        /// — the handler releases it when it eventually fires and sees the flag (so the pipe never frees a
        /// slot whose handler may still run). The slot IS released here on every non-Accepted / failure path.
        /// </summary>
        private void HandleRun(Stream stream, RunRequest request)
        {
            if (_eventHandler == null || _externalEvent == null)
            {
                WriteLine(stream, new ErrorResponse
                {
                    Id = request.Id,
                    Code = ErrorCodes.Denied,
                    Message = "run unavailable: the shim has no external event (degraded startup).",
                }.Encode());
                return;
            }

            var item = _eventHandler.TryClaim(request);
            if (item == null)
            {
                WriteLine(stream, new ErrorResponse
                {
                    Id = request.Id,
                    Code = ErrorCodes.Busy,
                    Message = "another run is already in flight; retry when it completes.",
                }.Encode());
                return;
            }

            ExternalEventRequest raise;
            try
            {
                raise = _externalEvent.Raise();
            }
            catch (Exception ex)
            {
                _eventHandler.Release(item);
                ShimLog.Error("PipeServer: ExternalEvent.Raise() threw.", ex);
                WriteLine(stream, new ErrorResponse
                {
                    Id = request.Id,
                    Code = ErrorCodes.Exception,
                    Message = "failed to raise the external event: " + ex.Message,
                    Stack = ex.ToString(),
                }.Encode());
                return;
            }

            switch (raise)
            {
                case ExternalEventRequest.Accepted:
                    WriteLine(stream, new AckResponse { Id = request.Id, Status = "queued" }.Encode());

                    var timeoutMs = request.TimeoutMs <= 0 ? DefaultTimeoutMs : Math.Min(request.TimeoutMs, MaxTimeoutMs);
                    bool completed;
                    try
                    {
                        completed = item.Completion.Task.Wait((int)timeoutMs);
                    }
                    catch (Exception ex)
                    {
                        // The handler set an exception on the TCS (it normally sets a result, not an exception).
                        _eventHandler.Release(item);
                        var inner = ex is AggregateException agg ? agg.Flatten().InnerException ?? ex : ex;
                        WriteLine(stream, new ErrorResponse
                        {
                            Id = request.Id,
                            Code = ErrorCodes.Exception,
                            Message = inner.Message,
                            Stack = inner.ToString(),
                        }.Encode());
                        return;
                    }

                    if (completed)
                    {
                        var response = item.Completion.Task.Result;
                        response.Id = request.Id;
                        ShimLog.Debug($"PipeServer response: {response.Encode()}");
                        WriteLine(stream, response.Encode());
                    }
                    else
                    {
                        // Do NOT release the slot: the handler releases it when it runs and sees Abandoned.
                        item.Abandoned = true;
                        ShimLog.Error($"PipeServer: run {request.Id} timed out after {timeoutMs}ms.");
                        WriteLine(stream, new ErrorResponse
                        {
                            Id = request.Id,
                            Code = ErrorCodes.Timeout,
                            Message = "the command did not complete within " + timeoutMs +
                                "ms; Revit may be parked on a modal dialog — clear it and retry.",
                        }.Encode());
                    }
                    break;

                case ExternalEventRequest.Pending:
                    _eventHandler.Release(item);
                    WriteLine(stream, new ErrorResponse
                    {
                        Id = request.Id,
                        Code = ErrorCodes.Busy,
                        Message = "the external event is still pending a previous raise; retry shortly.",
                    }.Encode());
                    break;

                default: // Denied, TimedOut
                    _eventHandler.Release(item);
                    WriteLine(stream, new ErrorResponse
                    {
                        Id = request.Id,
                        Code = ErrorCodes.Denied,
                        Message = "the external event request was " + raise + ".",
                    }.Encode());
                    break;
            }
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
