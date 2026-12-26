using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Cli
{
    /// <summary>
    /// The CLI's transport to the shim's loopback HTTP listener (design §4): <c>GET /ping</c> plus the
    /// <c>POST /run|/query|/eval|/preview</c> endpoints, which carry the same request/response JSON shapes as the
    /// named pipe. An interface so tests can drive <c>query</c>/<c>eval</c> without a real listener.
    /// </summary>
    public interface IHttpTransport
    {
        /// <summary>
        /// <c>GET http://127.0.0.1:{port}/ping</c>. Returns the parsed ping result, or null with
        /// <paramref name="problem"/> describing why (unreachable, timed out, malformed, wrong shape).
        /// </summary>
        PingResultResponse? Ping(int port, TimeSpan timeout, out string? problem);

        /// <summary>
        /// <c>POST http://127.0.0.1:{port}{path}</c> with <paramref name="request"/> as the JSON body.
        /// Maps the response onto the same <see cref="PipeClientResult"/> shape (and the same exit codes)
        /// the pipe path uses, so <c>query</c>/<c>eval</c> report failures exactly like <c>run</c> does.
        /// </summary>
        PipeClientResult Execute(int port, string path, RunRequest request, TimeSpan timeout);
    }

    /// <summary>Production <see cref="IHttpTransport"/> over <see cref="HttpClient"/> (in-box on net8).</summary>
    public sealed class HttpTransport : IHttpTransport
    {
        public PingResultResponse? Ping(int port, TimeSpan timeout, out string? problem)
        {
            problem = null;

            var lookup = SessionToken.ForPort(port);

            string body;
            try
            {
                using var client = CreateClient(timeout);
                using var req = new HttpRequestMessage(HttpMethod.Get, BaseUrl(port) + "ping");
                if (lookup.Token != null)
                {
                    req.Headers.Add(SessionToken.HeaderName, lookup.Token);
                }

                using var response = client.SendAsync(req).GetAwaiter().GetResult();
                body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                problem = PipeClient.Redact(Describe(ex, port).Problem, lookup.Token);
                return null;
            }

            // Audit F4: a peer that reflects the request header must not put the token into any output text.
            body = PipeClient.Redact(body, lookup.Token);

            // An unauthenticated /ping gets the shim's minimal {"ok":true,"v":N} body (no "type"): say so
            // instead of calling it malformed.
            if (IsMinimalPing(body, out var shimVersion))
            {
                problem = $"The shim on port {port} answered /ping with the minimal unauthenticated reply (protocol v{shimVersion}): it did not accept the session token. "
                    + lookup.Describe()
                    + (shimVersion != ProtocolConstants.Version
                        ? $" The shim speaks protocol v{shimVersion}, this CLI v{ProtocolConstants.Version}."
                        : string.Empty);
                return null;
            }

            PipeResponse parsed;
            try
            {
                parsed = PipeResponse.Parse(body);
            }
            catch (FormatException ex)
            {
                // WP-1.3a R2(b): Parse echoes the DECODED type value (an escaped echo is literal again here).
                problem = $"Malformed /ping response from port {port}: {PipeClient.Redact(ex.Message, lookup.Token)}";
                return null;
            }

            if (parsed is PingResultResponse ping)
            {
                // WP-1.3a R2(a): a \u-escaped echo survives the raw-body scrub, so scrub the parsed fields too.
                return PipeClient.Redact(ping, lookup.Token);
            }

            if (parsed is ErrorResponse error)
            {
                PipeClient.Redact(error, lookup.Token);
                problem = $"/ping returned an error [{error.Code}]: {error.Message}";
                return null;
            }

            problem = $"/ping returned an unexpected response type '{parsed.Type}'.";
            return null;
        }

        public PipeClientResult Execute(int port, string path, RunRequest request, TimeSpan timeout)
        {
            // A caller-supplied request.Token wins; otherwise the per-session file / env var. Over HTTP the carrier
            // is the header ONLY: the body is encoded with Token null (the shim strips a body token anyway).
            var lookup = request.Token != null
                ? CallerLookup(request.Token)
                : SessionToken.ForPort(port);

            string body;
            try
            {
                string json;
                var prior = request.Token;
                request.Token = null;
                try
                {
                    json = request.Encode();
                }
                finally
                {
                    request.Token = prior;
                }

                using var client = CreateClient(timeout);
                using var content = new StringContent(json, new UTF8Encoding(false));
                content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
                using var req = new HttpRequestMessage(HttpMethod.Post, BaseUrl(port) + path.TrimStart('/')) { Content = content };
                if (lookup.Token != null)
                {
                    req.Headers.Add(SessionToken.HeaderName, lookup.Token);
                }

                using var response = client.SendAsync(req).GetAwaiter().GetResult();
                body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                var described = Describe(ex, port);
                var failed = Transport(described.ExitCode, PipeClient.Redact(described.Problem, lookup.Token));
                failed.MayHaveRun = !IsRefused(ex);
                return failed;
            }

            // Audit F4: a peer that reflects the request header must not put the token into any output text.
            // The literal scrub covers every field of every response shape; the per-type scrubs below also catch
            // a JSON-escaped echo in the fields the CLI prints.
            body = PipeClient.Redact(body, lookup.Token);

            PipeResponse parsed;
            try
            {
                parsed = PipeResponse.Parse(body);
            }
            catch (FormatException ex)
            {
                return Transport(ExitCodes.BusyOrTimeout, $"Malformed response from the shim's HTTP listener: {PipeClient.Redact(ex.Message, lookup.Token)}");
            }

            switch (parsed)
            {
                case RunResultResponse runResult:
                    return new PipeClientResult
                    {
                        ExitCode = runResult.Ok ? ExitCodes.Ok : ExitCodes.Failure,
                        Result = PipeClient.Redact(runResult, lookup.Token),
                    };
                case PreviewResultResponse previewResult:
                    // Same rule as the pipe path: a preview's outcome travels in its state field, so the
                    // request itself is exit 0 whether the dry run was accepted, refused or empty.
                    return new PipeClientResult
                    {
                        ExitCode = ExitCodes.Ok,
                        Preview = PipeClient.Redact(previewResult, lookup.Token),
                    };
                case ErrorResponse error:
                    PipeClient.Annotate(error, lookup);
                    return new PipeClientResult
                    {
                        ExitCode = PipeClient.MapErrorExitCode(error.Code),
                        Error = error,
                    };
                default:
                    return Transport(
                        ExitCodes.BusyOrTimeout,
                        $"The shim's HTTP listener answered '{path}' with an unexpected response type '{parsed.Type}'.");
            }
        }

        /// <summary>
        /// A caller-supplied token is only sent when it is a valid header value (64 lower-case hex): anything else
        /// is dropped with a note rather than risk an exception message that echoes it back. Shared with
        /// <see cref="PipeClient.ExecuteRun"/> (WP-1.3a R1/F9), so both transports apply the same rule.
        /// </summary>
        internal static TokenLookup CallerLookup(string token)
        {
            return SessionToken.IsWellFormed(token)
                ? new TokenLookup { Token = token, Source = "caller" }
                : new TokenLookup { Token = null, Source = "none", Problem = "the caller-supplied token is not 64 lower-case hex characters (not sent)" };
        }

        /// <summary>
        /// True for the shim's minimal unauthenticated ping body: a JSON object with NO <c>type</c>, <c>ok == true</c>
        /// and an integral <c>v</c> in the int range. Any other shape (including garbage) is false and keeps the old handling.
        /// </summary>
        internal static bool IsMinimalPing(string body, out long version)
        {
            version = 0;
            object? parsed;
            try
            {
                parsed = JsonCodec.Parse(body);
            }
            catch (FormatException)
            {
                return false;
            }

            if (!(parsed is Dictionary<string, object?> raw) || raw.ContainsKey("type"))
            {
                return false;
            }

            if (!raw.TryGetValue("ok", out var ok) || !(ok is bool okBool) || !okBool)
            {
                return false;
            }

            if (!raw.TryGetValue("v", out var v))
            {
                return false;
            }

            // Audit F8: only an integral v that fits an int (2.9 is not "v2"; 1e30 must not overflow into the text).
            switch (v)
            {
                case long l when l >= int.MinValue && l <= int.MaxValue:
                    version = l;
                    return true;
                case double d when d >= int.MinValue && d <= int.MaxValue && Math.Floor(d) == d:
                    version = (long)d;
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// The handler behind every CLI <see cref="HttpClient"/> (WP-1.3a audit F1/F2). <c>UseProxy = false</c>: the
        /// default proxy honours <c>HTTP_PROXY</c>/<c>ALL_PROXY</c> and does not bypass 127.0.0.1, so the token
        /// header would be handed to whatever proxy the environment names. <c>AllowAutoRedirect = false</c>: a 3xx
        /// would re-send the token header to the <c>Location</c> target, which may be any host.
        /// </summary>
        internal static HttpClientHandler CreateHandler()
        {
            return new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false };
        }

        private static HttpClient CreateClient(TimeSpan timeout)
        {
            var handler = CreateHandler();
            try
            {
                // disposeHandler: the client owns the handler and disposes it with itself.
                return new HttpClient(handler, disposeHandler: true) { Timeout = timeout };
            }
            catch
            {
                handler.Dispose();
                throw;
            }
        }

        private static string BaseUrl(int port) => $"http://127.0.0.1:{port}/";

        /// <summary>
        /// Classifies a transport exception. A cancellation is HttpClient's timeout (exit 5, like the pipe's
        /// deadline); anything else is treated as "cannot reach the listener" (exit 3, like a missing pipe).
        /// </summary>
        private static (int ExitCode, string Problem) Describe(Exception ex, int port)
        {
            if (ex is TaskCanceledException || ex is OperationCanceledException)
            {
                return (ExitCodes.BusyOrTimeout, $"Timed out waiting for the shim's HTTP listener on port {port}.");
            }

            var inner = ex is AggregateException agg ? agg.Flatten().InnerException ?? ex : ex;
            return (ExitCodes.NoShimPipe, IsRefused(ex)
                ? $"HTTP listener not reachable on port {port}: {inner.Message}"
                : $"The connection to the shim's HTTP listener on port {port} failed: {inner.Message}");
        }

        /// <summary>Nobody was listening, so nothing was sent.</summary>
        private static bool IsRefused(Exception? ex)
        {
            for (; ex != null; ex = ex.InnerException)
            {
                if (ex is SocketException { SocketErrorCode: SocketError.ConnectionRefused })
                {
                    return true;
                }
            }
            return false;
        }

        private static PipeClientResult Transport(int exitCode, string problem)
        {
            return new PipeClientResult { ExitCode = exitCode, TransportProblem = problem };
        }
    }
}
