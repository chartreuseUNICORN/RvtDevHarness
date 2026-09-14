using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading.Tasks;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Cli
{
    /// <summary>The outcome of a single <see cref="PipeClient.ExecuteRun"/> round trip.</summary>
    public sealed class PipeClientResult
    {
        public int ExitCode { get; set; }
        public RunResultResponse? Result { get; set; }

        /// <summary>Set instead of <see cref="Result"/> when the shim answered a <c>preview</c> request.</summary>
        public PreviewResultResponse? Preview { get; set; }

        public ErrorResponse? Error { get; set; }
        public string? TransportProblem { get; set; }
    }

    /// <summary>
    /// Named-pipe client for the shim's run protocol (see RvtDevHarness.Protocol.Messages and
    /// the design doc §6): connect, write one JSONL request, read ack-then-terminal responses.
    /// </summary>
    public static class PipeClient
    {
        private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(2);

        /// <summary>
        /// Connects to <c>\\.\pipe\&lt;pipeName&gt;</c>, sends <paramref name="request"/>, and reads
        /// responses until a terminal result/error arrives or <paramref name="clientTimeout"/> elapses.
        ///
        /// Deadline strategy: the pipe is opened with <see cref="PipeOptions.Asynchronous"/> so reads are
        /// real async I/O; each line is read via <see cref="StreamReader.ReadLineAsync()"/> and awaited
        /// with <see cref="Task.Wait(TimeSpan)"/> against the remaining time on an absolute deadline
        /// (rather than resetting a fixed per-read timeout), so a slow-but-live server can't extend the
        /// overall budget by trickling ack/keepalive traffic. If the deadline elapses, this method returns
        /// a transport problem and disposes the pipe, which aborts any pending async read.
        /// </summary>
        public static PipeClientResult ExecuteRun(string pipeName, RunRequest request, TimeSpan clientTimeout)
        {
            using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);

            try
            {
                pipe.Connect((int)ConnectTimeout.TotalMilliseconds);
            }
            catch (Exception ex) when (ex is TimeoutException || ex is IOException || ex is UnauthorizedAccessException)
            {
                return Transport(ExitCodes.NoShimPipe, $"Could not connect to pipe '{pipeName}': {ex.Message}");
            }

            var deadline = DateTime.UtcNow + clientTimeout;

            try
            {
                var requestBytes = new UTF8Encoding(false).GetBytes(request.Encode() + "\n");
                pipe.Write(requestBytes, 0, requestBytes.Length);
                pipe.Flush();
            }
            catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException)
            {
                return Transport(ExitCodes.BusyOrTimeout, $"Failed writing the request to the pipe: {ex.Message}");
            }

            using var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 4096, leaveOpen: true);

            while (true)
            {
                var remaining = deadline - DateTime.UtcNow;
                if (remaining <= TimeSpan.Zero)
                {
                    return Transport(ExitCodes.BusyOrTimeout, "Timed out waiting for a response from the shim.");
                }

                string? line;
                try
                {
                    var readTask = reader.ReadLineAsync();
                    if (!readTask.Wait(remaining))
                    {
                        // Deadline elapsed with no terminal message. Swallow whatever the abandoned read
                        // eventually completes with once the pipe is disposed on the way out.
                        readTask.ContinueWith(t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
                        return Transport(ExitCodes.BusyOrTimeout, "Timed out waiting for a response from the shim.");
                    }
                    line = readTask.Result;
                }
                catch (Exception ex) when (ex is IOException || ex is AggregateException || ex is ObjectDisposedException)
                {
                    return Transport(ExitCodes.BusyOrTimeout, $"The pipe broke while waiting for a response: {Unwrap(ex).Message}");
                }

                if (line == null)
                {
                    // Server closed the connection without sending a terminal message.
                    return Transport(ExitCodes.BusyOrTimeout, "The shim closed the pipe before sending a result.");
                }

                if (line.Length == 0)
                {
                    continue;
                }

                PipeResponse response;
                try
                {
                    response = PipeResponse.Parse(line);
                }
                catch (FormatException ex)
                {
                    return Transport(ExitCodes.BusyOrTimeout, $"Malformed response from the shim: {ex.Message}");
                }

                switch (response)
                {
                    case AckResponse:
                        continue;
                    case RunResultResponse runResult:
                        return new PipeClientResult
                        {
                            ExitCode = runResult.Ok ? ExitCodes.Ok : ExitCodes.Failure,
                            Result = runResult,
                        };
                    case PreviewResultResponse previewResult:
                        // A preview always "succeeded" as a request: the state field (awaiting-human /
                        // previewed-refused / previewed-empty) carries the outcome, not the exit code.
                        return new PipeClientResult
                        {
                            ExitCode = ExitCodes.Ok,
                            Preview = previewResult,
                        };
                    case ErrorResponse error:
                        return new PipeClientResult
                        {
                            ExitCode = MapErrorExitCode(error.Code),
                            Error = error,
                        };
                    default:
                        // e.g. a ping result on the run pipe - not a terminal message for this request.
                        continue;
                }
            }
        }

        /// <summary>Maps a protocol error code onto a CLI exit code. Shared with <see cref="HttpTransport"/>.</summary>
        internal static int MapErrorExitCode(string code)
        {
            switch (code)
            {
                case ErrorCodes.Busy:
                case ErrorCodes.Denied:
                case ErrorCodes.Timeout:
                    return ExitCodes.BusyOrTimeout;
                case ErrorCodes.Version:
                    return ExitCodes.UsageOrConfig;
                case ErrorCodes.GateClosed:
                    return ExitCodes.GateClosed;
                case ErrorCodes.ContractMismatch:
                    // The core was built against a different Protocol contract than the installed shim;
                    // only a shim reinstall (with Revit closed) fixes it, so it gets its own exit code.
                    return ExitCodes.CoreContractMismatch;
                case ErrorCodes.NoCore:
                    // No core is loaded: a plain failure the human/agent fixes with `rvtharness reload-core`
                    // (the hint is printed alongside the error by the run/query/eval output paths).
                    return ExitCodes.Failure;
                default: // load-failed, type-not-found, not-a-command, exception
                    return ExitCodes.Failure;
            }
        }

        private static PipeClientResult Transport(int exitCode, string problem)
        {
            return new PipeClientResult { ExitCode = exitCode, TransportProblem = problem };
        }

        private static Exception Unwrap(Exception ex) => ex is AggregateException agg ? agg.Flatten().InnerException ?? ex : ex;
    }
}
