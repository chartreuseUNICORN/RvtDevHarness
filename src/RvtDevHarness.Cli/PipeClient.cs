using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading.Tasks;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Cli
{
    /// <summary>The outcome of a single <see cref="PipeClient.Execute"/> round trip.</summary>
    public sealed class PipeClientResult
    {
        public int ExitCode { get; set; }
        public RunResultResponse? Result { get; set; }

        /// <summary>Set instead of <see cref="Result"/> when the shim answered a <c>preview</c> request.</summary>
        public PreviewResultResponse? Preview { get; set; }

        /// <summary>Set instead of <see cref="Result"/> when the shim answered a <c>core.*</c> request (op starts with <see cref="Ops.CorePrefix"/>).</summary>
        public CoreResultResponse? Core { get; set; }

        public ErrorResponse? Error { get; set; }
        public string? TransportProblem { get; set; }

        /// <summary>The connection was lost after the request may have reached the shim, so the code may have run.</summary>
        public bool MayHaveRun { get; set; }
    }

    /// <summary>
    /// Named-pipe client for the shim's run protocol (see RvtDevHarness.Protocol.Messages and
    /// the design doc §6): connect, write one JSONL request, read ack-then-terminal responses.
    /// </summary>
    public static class PipeClient
    {
        private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(2);

        /// <summary>What replaces the token wherever server-supplied text would otherwise carry it (audit F4).</summary>
        internal const string RedactedText = "<redacted>";

        /// <summary>
        /// The ONLY options the client pipe is opened with: <c>Asynchronous</c> for the deadline strategy below,
        /// <c>CurrentUserOnly</c> so the token is never written to a pipe another user (or another elevation level)
        /// created. Pinned by tests twice (audit F5/M4, WP-1.3a R3): the property value itself, and the options
        /// <see cref="Execute"/> actually hands to <see cref="PipeFactory"/>.
        /// </summary>
        internal static PipeOptions ClientPipeOptions => PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;

        /// <summary>
        /// Test seam (WP-1.3a R3): <see cref="Execute"/> creates its client pipe ONLY through this factory and
        /// always passes <see cref="ClientPipeOptions"/>, so a test can capture the options really used. The default
        /// opens the local pipe named by its parameter; it resolves to no user location. No production code sets it.
        /// </summary>
        internal static Func<string, PipeOptions, NamedPipeClientStream> PipeFactory { get; set; } =
            (name, options) => new NamedPipeClientStream(".", name, PipeDirection.InOut, options);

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
            => Execute(pipeName, request, clientTimeout);

        /// <summary>
        /// The general form of <see cref="ExecuteRun"/> for any request shape (e.g. a <c>core.*</c> request):
        /// identical token handling, redaction, ack loop and deadline strategy. A <see cref="CoreResultResponse"/>
        /// is terminal here and comes back in <see cref="PipeClientResult.Core"/>.
        /// </summary>
        public static PipeClientResult Execute(string pipeName, PipeRequest request, TimeSpan clientTimeout)
        {
            // Token (WP-1.3a): a caller-supplied request.Token wins; otherwise the per-session file / env var.
            // The caller's object is never left holding the token (restored in the finally below).
            // WP-1.3a R1/F9: the same rule as HTTP. A caller token that is not 64 lower-case hex is neither sent nor
            // used to redact (a short token would rewrite the reply); lookup.Problem then says it was dropped.
            var priorToken = request.Token;
            var lookup = priorToken != null ? HttpTransport.CallerLookup(priorToken) : SessionToken.ForPipe(pipeName);

            // CurrentUserOnly on the client: only connect to a server created by the same user (and elevation
            // level), so the token is never written to a pipe another user squatted. Exception type on an
            // identity mismatch is UNVERIFIED, hence the widened connect catch below.
            using var pipe = PipeFactory(pipeName, ClientPipeOptions);

            try
            {
                pipe.Connect((int)ConnectTimeout.TotalMilliseconds);
            }
            catch (Exception ex)
            {
                return Transport(ExitCodes.NoShimPipe, $"Could not connect to pipe '{pipeName}': {ex.Message}");
            }

            var deadline = DateTime.UtcNow + clientTimeout;

            try
            {
                byte[] requestBytes;
                try
                {
                    // Unconditional: a dropped (non-well-formed) caller token is replaced by null, so the
                    // envelope carries no token member at all.
                    request.Token = lookup.Token;

                    requestBytes = new UTF8Encoding(false).GetBytes(request.Encode() + "\n");
                }
                finally
                {
                    request.Token = priorToken;
                }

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

                // Audit F4: a peer that reflects the request line must not put the token into any output text.
                // The literal scrub covers every field of every response shape; the per-type scrubs below also
                // catch a JSON-escaped echo in the fields the CLI prints.
                line = Redact(line, lookup.Token);

                PipeResponse response;
                try
                {
                    response = PipeResponse.Parse(line);
                }
                catch (FormatException ex)
                {
                    // WP-1.3a R2(b): Parse echoes the DECODED type value, so a \u-escaped token that slipped past the
                    // literal scrub of the raw line is literal again here.
                    return Transport(ExitCodes.BusyOrTimeout, $"Malformed response from the shim: {Redact(ex.Message, lookup.Token)}");
                }

                switch (response)
                {
                    case AckResponse:
                        continue;
                    case RunResultResponse runResult:
                        return new PipeClientResult
                        {
                            ExitCode = runResult.Ok ? ExitCodes.Ok : ExitCodes.Failure,
                            Result = Redact(runResult, lookup.Token),
                        };
                    case PreviewResultResponse previewResult:
                        // A preview always "succeeded" as a request: the state field (awaiting-human /
                        // previewed-refused / previewed-empty) carries the outcome, not the exit code.
                        return new PipeClientResult
                        {
                            ExitCode = ExitCodes.Ok,
                            Preview = Redact(previewResult, lookup.Token),
                        };
                    case CoreResultResponse coreResult:
                        // A core.* reply (ok:false carries a refusal or failure payload in Data). Terminal only for a
                        // core.* request; for any other op (run, reload-core, ...) it is skipped exactly as before.
                        if (request.Op == null || !request.Op.StartsWith(Ops.CorePrefix, StringComparison.Ordinal))
                        {
                            continue;
                        }

                        return new PipeClientResult
                        {
                            ExitCode = coreResult.Ok ? ExitCodes.Ok : ExitCodes.Failure,
                            Core = Redact(coreResult, lookup.Token),
                        };
                    case ErrorResponse error:
                        Annotate(error, lookup);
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

        /// <summary>
        /// First scrubs the token that was sent out of every server-supplied text field, for EVERY code (audit F4:
        /// a peer that reflects the request must not put the token into stdout, <c>--json</c> or an MCP result).
        /// Then adds the actionable lockstep text to the two skew errors: <c>unauthorized</c> (token source + advice)
        /// and <c>version</c> (protocol versions differ). Never writes the token. Shared with <see cref="HttpTransport"/>.
        /// </summary>
        internal static ErrorResponse Annotate(ErrorResponse e, TokenLookup l)
        {
            Redact(e, l.Token);

            if (e.Code == ErrorCodes.Unauthorized)
            {
                e.Message = SessionToken.UnauthorizedMessage(l);
            }
            else if (e.Code == ErrorCodes.Version)
            {
                e.Message = e.Message + SessionToken.VersionHint;
            }

            return e;
        }

        /// <summary>
        /// Replaces every occurrence of <paramref name="token"/> (the token that was SENT: resolved or caller-supplied)
        /// in <paramref name="text"/> with <see cref="RedactedText"/>. Ordinal, case-insensitive, so an upper-cased echo
        /// of the hex token is caught too. A null/empty token or text is returned unchanged.
        /// </summary>
        internal static string Redact(string text, string? token)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(token))
            {
                return text;
            }

            return text.Replace(token, RedactedText, StringComparison.OrdinalIgnoreCase);
        }

        private static string? RedactNullable(string? text, string? token) => text == null ? null : Redact(text, token);

        /// <summary>Scrubs every server-supplied text field of an error (audit F4). Mutates and returns <paramref name="e"/>.</summary>
        internal static ErrorResponse Redact(ErrorResponse e, string? token)
        {
            e.Id = Redact(e.Id, token);
            e.Code = Redact(e.Code, token);
            e.Message = Redact(e.Message, token);
            e.Stack = RedactNullable(e.Stack, token);
            e.RunId = RedactNullable(e.RunId, token);
            return e;
        }

        /// <summary>Scrubs every server-supplied text field of a run/query/eval result (audit F4).</summary>
        internal static RunResultResponse Redact(RunResultResponse r, string? token)
        {
            r.Id = Redact(r.Id, token);
            r.Op = Redact(r.Op, token);
            r.RevitResult = Redact(r.RevitResult, token);
            r.Message = Redact(r.Message, token);
            r.Stamp = Redact(r.Stamp, token);
            r.TempFolder = RedactNullable(r.TempFolder, token);
            r.RunId = RedactNullable(r.RunId, token);
            return r;
        }

        /// <summary>
        /// Scrubs every server-supplied text field of a core.* result (audit F4). <see cref="CoreResultResponse.Data"/>
        /// is the re-serialized payload, so a \u-escaped echo in the raw line is literal again here and the text scrub
        /// catches it. Mutates and returns <paramref name="c"/>.
        /// </summary>
        internal static CoreResultResponse Redact(CoreResultResponse c, string? token)
        {
            c.Id = Redact(c.Id, token);
            c.Op = Redact(c.Op, token);
            c.Data = Redact(c.Data, token);
            return c;
        }

        /// <summary>
        /// Scrubs every server-supplied text field of a preview result (audit F4), including the failure list and the
        /// string values of the flat per-element identity bags.
        /// </summary>
        internal static PreviewResultResponse Redact(PreviewResultResponse p, string? token)
        {
            if (string.IsNullOrEmpty(token))
            {
                return p;
            }

            p.Id = Redact(p.Id, token);
            p.ChangeSetId = Redact(p.ChangeSetId, token);
            p.State = Redact(p.State, token);
            p.Label = Redact(p.Label, token);
            p.Overlay = Redact(p.Overlay, token);
            p.Message = Redact(p.Message, token);
            p.Stamp = Redact(p.Stamp, token);
            for (var i = 0; i < p.Failures.Count; i++)
            {
                p.Failures[i] = Redact(p.Failures[i], token);
            }

            foreach (var element in p.Elements)
            {
                foreach (var key in new System.Collections.Generic.List<string>(element.Keys))
                {
                    if (element[key] is string s)
                    {
                        element[key] = Redact(s, token);
                    }
                }
            }

            return p;
        }

        /// <summary>
        /// Scrubs every server-supplied text field of a full ping result (WP-1.3a R2(a)): <c>status</c> prints them and
        /// <c>reload-core</c> reads <see cref="PingResultResponse.CoreStamp"/>. The string values of the
        /// <see cref="PingResultResponse.CoreStatus"/> and <see cref="PingResultResponse.PendingChange"/> bags are scrubbed
        /// at any nesting depth. Keys and non-string values are left alone (the literal scrub of the raw body covers a
        /// literal key echo). Mutates and returns <paramref name="p"/>.
        /// </summary>
        internal static PingResultResponse Redact(PingResultResponse p, string? token)
        {
            if (string.IsNullOrEmpty(token))
            {
                return p;
            }

            p.Id = Redact(p.Id, token);
            p.RevitVersion = Redact(p.RevitVersion, token);
            p.ShimVersion = Redact(p.ShimVersion, token);
            p.ShimHash = Redact(p.ShimHash, token);
            p.CoreStamp = Redact(p.CoreStamp, token);
            p.CoreAssembly = Redact(p.CoreAssembly, token);
            RedactBag(p.CoreStatus, token);
            RedactBag(p.PendingChange, token);
            return p;
        }

        /// <summary>
        /// Replaces every string value in <paramref name="bag"/>, recursing into nested objects and arrays. Only the two
        /// container types <see cref="JsonCodec.Parse"/> produces are walked (<c>Dictionary&lt;string, object?&gt;</c>,
        /// <c>List&lt;object?&gt;</c>); its <see cref="JsonCodec.MaxDepth"/> bounds the recursion and a parsed value
        /// has no cycles.
        /// </summary>
        private static void RedactBag(System.Collections.Generic.Dictionary<string, object?>? bag, string token)
        {
            if (bag == null)
            {
                return;
            }

            foreach (var key in new System.Collections.Generic.List<string>(bag.Keys))
            {
                bag[key] = RedactValue(bag[key], token);
            }
        }

        private static object? RedactValue(object? value, string token)
        {
            switch (value)
            {
                case string s:
                    return Redact(s, token);
                case System.Collections.Generic.Dictionary<string, object?> nested:
                    RedactBag(nested, token);
                    return nested;
                case System.Collections.Generic.List<object?> list:
                    for (var i = 0; i < list.Count; i++)
                    {
                        list[i] = RedactValue(list[i], token);
                    }

                    return list;
                default:
                    return value;
            }
        }

        /// <summary>
        /// Maps a protocol error code onto a CLI exit code. Shared with <see cref="HttpTransport"/>.
        /// <c>unauthorized</c> -> 10 and <c>py-host-unavailable</c> -> 11 (WP-1.3a); <c>denied</c> stays 5 because
        /// the shim also uses it for "external event denied/timed out" and "run unavailable".
        /// </summary>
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
                case ErrorCodes.Unauthorized:
                    return ExitCodes.Unauthorized;
                case ErrorCodes.PyHostUnavailable:
                    return ExitCodes.PyHostUnavailable;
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
