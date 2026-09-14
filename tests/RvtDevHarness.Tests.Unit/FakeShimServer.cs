using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>Scripted behaviors a <see cref="FakeShimServer"/> can play back for one connection.</summary>
    internal enum ShimServerBehavior
    {
        /// <summary>ack, then result{ok:true, stamp:"s1", durationMs:42}.</summary>
        Success,

        /// <summary>ack, then result{ok:false}.</summary>
        CommandFailed,

        /// <summary>ack, then error{exception, stack}.</summary>
        ExceptionError,

        /// <summary>Immediate error{busy} - no ack.</summary>
        Busy,

        /// <summary>ack, then silence: the pipe stays open until the server is disposed.</summary>
        Timeout,

        /// <summary>Immediate error{version} - no ack.</summary>
        VersionReject,

        /// <summary>ack, then the connection is closed without a terminal message.</summary>
        Disconnect,

        /// <summary>Immediate error{gate-closed} - no ack (the shim refuses before queuing any work).</summary>
        GateClosed,

        /// <summary>ack, then error{contract-mismatch} - the core was built against another Protocol contract.</summary>
        ContractMismatch,
    }

    /// <summary>
    /// An in-process fake shim: speaks the real ack/result/error protocol
    /// (RvtDevHarness.Protocol.Messages) over a real NamedPipeServerStream on a unique pipe name, so
    /// <see cref="RvtDevHarness.Cli.PipeClient"/> can be tested without Revit. One connection per instance.
    /// </summary>
    internal sealed class FakeShimServer : IDisposable
    {
        public string PipeName { get; }
        public string? ReceivedRequestJson { get; private set; }

        private readonly ShimServerBehavior _behavior;
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private readonly Task _serverTask;

        public FakeShimServer(ShimServerBehavior behavior)
        {
            PipeName = "rvtharness-test-" + Guid.NewGuid().ToString("N");
            _behavior = behavior;
            _serverTask = Task.Run(() => RunServer(_cts.Token));
        }

        private void RunServer(CancellationToken token)
        {
            using var server = new NamedPipeServerStream(
                PipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);

            try
            {
                server.WaitForConnection();
            }
            catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException)
            {
                return;
            }

            try
            {
                using var reader = new StreamReader(server, new UTF8Encoding(false), false, 4096, leaveOpen: true);
                var line = reader.ReadLine();
                ReceivedRequestJson = line;

                var id = "id";
                if (!string.IsNullOrEmpty(line))
                {
                    try
                    {
                        id = PipeRequest.Parse(line!).Id;
                    }
                    catch (FormatException)
                    {
                        // Leave the placeholder id; not relevant to the scripted behaviors below.
                    }
                }

                using var writer = new StreamWriter(server, new UTF8Encoding(false)) { AutoFlush = true };

                switch (_behavior)
                {
                    case ShimServerBehavior.Success:
                        WriteLine(writer, new AckResponse { Id = id }.Encode());
                        WriteLine(writer, new RunResultResponse
                        {
                            Id = id,
                            Ok = true,
                            RevitResult = "Succeeded",
                            Message = "ok",
                            Stamp = "s1",
                            DurationMs = 42,
                            AlcLeaks = 0,
                        }.Encode());
                        break;

                    case ShimServerBehavior.CommandFailed:
                        WriteLine(writer, new AckResponse { Id = id }.Encode());
                        WriteLine(writer, new RunResultResponse
                        {
                            Id = id,
                            Ok = false,
                            RevitResult = "Failed",
                            Message = "command reported failure",
                            Stamp = "s1",
                            DurationMs = 5,
                        }.Encode());
                        break;

                    case ShimServerBehavior.ExceptionError:
                        WriteLine(writer, new AckResponse { Id = id }.Encode());
                        WriteLine(writer, new ErrorResponse
                        {
                            Id = id,
                            Code = ErrorCodes.Exception,
                            Message = "boom",
                            Stack = "at Some.Method() in Some.cs:line 1",
                        }.Encode());
                        break;

                    case ShimServerBehavior.Busy:
                        WriteLine(writer, new ErrorResponse { Id = id, Code = ErrorCodes.Busy, Message = "another run is in flight" }.Encode());
                        break;

                    case ShimServerBehavior.Timeout:
                        WriteLine(writer, new AckResponse { Id = id }.Encode());
                        token.WaitHandle.WaitOne();
                        break;

                    case ShimServerBehavior.VersionReject:
                        WriteLine(writer, new ErrorResponse { Id = id, Code = ErrorCodes.Version, Message = "unsupported protocol version" }.Encode());
                        break;

                    case ShimServerBehavior.Disconnect:
                        WriteLine(writer, new AckResponse { Id = id }.Encode());
                        break;

                    case ShimServerBehavior.GateClosed:
                        WriteLine(writer, new ErrorResponse
                        {
                            Id = id,
                            Code = ErrorCodes.GateClosed,
                            Message = "Transaction gate is closed: 'My.Namespace.HelloCommand' is not marked [RvtDevHarness.HarnessQuery]",
                        }.Encode());
                        break;

                    case ShimServerBehavior.ContractMismatch:
                        WriteLine(writer, new AckResponse { Id = id }.Encode());
                        WriteLine(writer, new ErrorResponse
                        {
                            Id = id,
                            Code = ErrorCodes.ContractMismatch,
                            Message = "core built against contract v2, shim has v1 — reinstall shim",
                        }.Encode());
                        break;
                }
            }
            catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException)
            {
                // Client disconnected/timed out on its side; nothing left to do.
            }
            finally
            {
                try { server.Disconnect(); } catch (Exception) { /* already gone */ }
            }
        }

        private static void WriteLine(StreamWriter writer, string json)
        {
            writer.Write(json);
            writer.Write('\n');
        }

        public void Dispose()
        {
            _cts.Cancel();
            try { _serverTask.Wait(TimeSpan.FromSeconds(5)); } catch (Exception) { /* best-effort join */ }
            _cts.Dispose();
        }
    }
}
