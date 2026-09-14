using System;
using System.Net.Http;
using System.Net.Http.Headers;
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

            string body;
            try
            {
                using var client = CreateClient(timeout);
                using var response = client.GetAsync(BaseUrl(port) + "ping").GetAwaiter().GetResult();
                body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                problem = Describe(ex, port).Problem;
                return null;
            }

            PipeResponse parsed;
            try
            {
                parsed = PipeResponse.Parse(body);
            }
            catch (FormatException ex)
            {
                problem = $"Malformed /ping response from port {port}: {ex.Message}";
                return null;
            }

            if (parsed is PingResultResponse ping)
            {
                return ping;
            }

            if (parsed is ErrorResponse error)
            {
                problem = $"/ping returned an error [{error.Code}]: {error.Message}";
                return null;
            }

            problem = $"/ping returned an unexpected response type '{parsed.Type}'.";
            return null;
        }

        public PipeClientResult Execute(int port, string path, RunRequest request, TimeSpan timeout)
        {
            string body;
            try
            {
                using var client = CreateClient(timeout);
                using var content = new StringContent(request.Encode(), new UTF8Encoding(false));
                content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
                using var response = client.PostAsync(BaseUrl(port) + path.TrimStart('/'), content).GetAwaiter().GetResult();
                body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                var described = Describe(ex, port);
                return Transport(described.ExitCode, described.Problem);
            }

            PipeResponse parsed;
            try
            {
                parsed = PipeResponse.Parse(body);
            }
            catch (FormatException ex)
            {
                return Transport(ExitCodes.BusyOrTimeout, $"Malformed response from the shim's HTTP listener: {ex.Message}");
            }

            switch (parsed)
            {
                case RunResultResponse runResult:
                    return new PipeClientResult
                    {
                        ExitCode = runResult.Ok ? ExitCodes.Ok : ExitCodes.Failure,
                        Result = runResult,
                    };
                case PreviewResultResponse previewResult:
                    // Same rule as the pipe path: a preview's outcome travels in its state field, so the
                    // request itself is exit 0 whether the dry run was accepted, refused or empty.
                    return new PipeClientResult
                    {
                        ExitCode = ExitCodes.Ok,
                        Preview = previewResult,
                    };
                case ErrorResponse error:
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

        private static HttpClient CreateClient(TimeSpan timeout)
        {
            return new HttpClient { Timeout = timeout };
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
            return (ExitCodes.NoShimPipe, $"HTTP listener not reachable on port {port}: {inner.Message}");
        }

        private static PipeClientResult Transport(int exitCode, string problem)
        {
            return new PipeClientResult { ExitCode = exitCode, TransportProblem = problem };
        }
    }
}
