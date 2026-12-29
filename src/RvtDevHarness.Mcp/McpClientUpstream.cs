using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using RvtDevHarness.Cli;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Mcp
{
    /// <summary>
    /// The production <see cref="IUpstream"/>: a real <see cref="McpClient"/> speaking Streamable HTTP to
    /// the Revit-owned MCP server.
    /// <para>
    /// The endpoint is built structurally from an <see cref="int"/> port - scheme, host and path are
    /// compile-time constants and the host is always <c>127.0.0.1</c> - so no string read from a session
    /// stamp, from the upstream, or from the MCP client can redirect this connection off loopback.
    /// </para>
    /// </summary>
    public sealed class McpClientUpstream : IUpstream
    {
        /// <summary>The only host this bridge will ever dial.</summary>
        public const string LoopbackHost = "127.0.0.1";

        private readonly McpClient _client;

        /// <summary>
        /// Disposed after <see cref="_client"/>: <see cref="McpClient"/> disposes only the session it opened, never the
        /// <see cref="HttpClientTransport"/> (SDK v2.2.0 <c>McpClientImpl.DisposeAsync</c>), and the transport owns the
        /// <see cref="HttpClient"/> built in <see cref="ConnectAsync(int, IProcessLister, CancellationToken)"/>.
        /// </summary>
        private readonly HttpClientTransport _transport;

        /// <summary>Kept only to redact it from error messages.</summary>
        private readonly string _token;

        private McpClientUpstream(McpClient client, HttpClientTransport transport, string token)
        {
            _client = client;
            _transport = transport;
            _token = token;
        }

        /// <summary>Builds the one endpoint this bridge is allowed to use. Throws on an out-of-range port.</summary>
        public static Uri EndpointFor(int port)
        {
            if (port < 1 || port > 65535)
            {
                throw new ArgumentOutOfRangeException(nameof(port), port, "MCP port must be in 1..65535.");
            }

            return new UriBuilder
            {
                Scheme = Uri.UriSchemeHttp,
                Host = LoopbackHost,
                Port = port,
                Path = "/mcp",
            }.Uri;
        }

        /// <summary>
        /// The session token to send to the MCP server on <paramref name="port"/> (WP-1.3c): the ONE live Revit whose
        /// session stamp advertises that MCP port names the pid, and that pid's owner-only token file is read with
        /// the strict 1.3a reader. File only: <c>RVTHARNESS_TOKEN</c> in this process's environment is deliberately
        /// NOT consulted (a stray value in the MCP client's environment could belong to another Revit). Read on every
        /// call, never cached. Throws <see cref="InvalidOperationException"/> when no token can be used; no message
        /// ever contains the token or file content.
        /// </summary>
        public static string ResolveBearerToken(int port, IProcessLister lister)
        {
            if (lister == null)
            {
                throw new ArgumentNullException(nameof(lister));
            }

            if (port < 1 || port > 65535)
            {
                // A stamp's McpPort is 0 while the server is off; port 0 must never select a session.
                throw new ArgumentOutOfRangeException(nameof(port), port, "MCP port must be in 1..65535.");
            }

            var live = lister.GetRevitPids();

            List<SessionStamp> stamps;
            try
            {
                stamps = SessionStamp.ListAll().ToList();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                throw new InvalidOperationException("could not read the session stamps (" + ex.GetType().Name + ")");
            }

            var pids = stamps
                .Where(s => s.McpPort == port && s.Pid > 0 && live.Contains(s.Pid))
                .Select(s => s.Pid)
                .Distinct()
                .ToList();

            if (pids.Count != 1)
            {
                throw new InvalidOperationException(
                    "no unique live Revit session advertises MCP port " + port.ToString(CultureInfo.InvariantCulture) +
                    " (found " + pids.Count.ToString(CultureInfo.InvariantCulture) + ")");
            }

            var pid = pids[0];
            var lookup = SessionToken.Resolve(pid, SessionStamp.SessionDir, _ => null);
            if (lookup.Token == null)
            {
                throw new InvalidOperationException(
                    "no usable session token for Revit pid " + pid.ToString(CultureInfo.InvariantCulture) + ": " +
                    (lookup.Problem ?? "unknown") +
                    ". The MCP server cannot be reached without it; restart Revit if the token file is missing.");
            }

            return lookup.Token;
        }

        /// <summary>Factory matching the <c>Func&lt;int, CancellationToken, Task&lt;IUpstream&gt;&gt;</c> seam (the real process lister).</summary>
        public static Task<IUpstream> ConnectAsync(int port, CancellationToken cancellationToken) =>
            ConnectAsync(port, new ProcessLister(), cancellationToken);

        /// <summary>
        /// Connects with <c>Authorization: Bearer &lt;token&gt;</c> on every request the transport makes (POST, the
        /// GET SSE stream, the DELETE on dispose; SDK <c>HttpClientTransportOptions.AdditionalHeaders</c>). The token is
        /// resolved FIRST, so with no usable token nothing is sent. The <see cref="HttpClient"/> is built over
        /// <see cref="HttpTransport.CreateHandler"/>: no proxy (the Bearer must never reach an environment proxy) and
        /// no redirects (a 3xx must never re-send it elsewhere). <c>OAuth</c> is left unset on purpose: when set, a
        /// 401 starts an interactive OAuth flow.
        /// </summary>
        public static async Task<IUpstream> ConnectAsync(int port, IProcessLister lister, CancellationToken cancellationToken)
        {
            var endpoint = EndpointFor(port);
            var token = ResolveBearerToken(port, lister);

            var transport = new HttpClientTransport(
                new HttpClientTransportOptions
                {
                    Endpoint = endpoint,
                    AdditionalHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["Authorization"] = "Bearer " + token,
                    },
                },
                new HttpClient(HttpTransport.CreateHandler(), disposeHandler: true),
                loggerFactory: null,
                ownsHttpClient: true);

            McpClient client;
            try
            {
                client = await McpClient.CreateAsync(transport, cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                await transport.DisposeAsync().ConfigureAwait(false);

                // A server (or a same-user squatter on the port) can put the Bearer it was sent into its error body,
                // and the SDK quotes that body in the exception message, which BridgeCore logs and returns to the MCP
                // client. Scrub it (WP-1.3a carry-forward: reuse PipeClient.Redact).
                if (!(ex is OperationCanceledException) && MentionsToken(ex, token))
                {
                    throw Scrubbed(ex, token);
                }

                throw;
            }

            return new McpClientUpstream(client, transport, token);
        }

        private static bool MentionsToken(Exception ex, string token)
        {
            for (Exception? e = ex; e != null; e = e.InnerException)
            {
                if (e.Message.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>A replacement with the token redacted from the top-level message and NO inner exception (it carried the token).</summary>
        private static Exception Scrubbed(Exception ex, string token)
        {
            var message = PipeClient.Redact(ex.Message, token);
            return ex is HttpRequestException http
                ? new HttpRequestException(message, null, http.StatusCode)
                : new InvalidOperationException(ex.GetType().Name + ": " + message);
        }

        /// <summary>
        /// The connect-time scrub, for every later request: another process can take the port over while a
        /// connection is cached, and quote the Bearer back in an error or in a successful reply.
        /// </summary>
        private async Task<T> ScrubAsync<T>(Func<Task<T>> operation)
        {
            T reply;
            try
            {
                reply = await operation().ConfigureAwait(false);
            }
            catch (Exception ex) when (!(ex is OperationCanceledException) && MentionsToken(ex, _token))
            {
                throw Scrubbed(ex, _token);
            }

            // The token is hex, which JSON never escapes on writing, so looking at the serialized reply finds it anywhere.
            var json = JsonSerializer.Serialize(reply, McpJsonUtilities.DefaultOptions);
            return json.IndexOf(_token, StringComparison.OrdinalIgnoreCase) < 0
                ? reply
                : JsonSerializer.Deserialize<T>(PipeClient.Redact(json, _token), McpJsonUtilities.DefaultOptions)!;
        }

        public Task<IList<Tool>> ListToolsAsync(CancellationToken cancellationToken) => ScrubAsync<IList<Tool>>(async () =>
        {
            var tools = await _client.ListToolsAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
            return tools.Select(t => t.ProtocolTool).ToList();
        });

        public Task<CallToolResult> CallToolAsync(
            string name, IReadOnlyDictionary<string, object?>? args, CancellationToken cancellationToken)
        {
            // Go through CallToolRequestParams rather than the string overload so the JsonElement values the
            // stdio client already handed us are forwarded verbatim, with no re-serialisation round trip.
            var request = new CallToolRequestParams { Name = name };
            if (args != null && args.Count > 0)
            {
                var arguments = new Dictionary<string, JsonElement>(args.Count, StringComparer.Ordinal);
                foreach (var pair in args)
                {
                    arguments[pair.Key] = pair.Value is JsonElement element
                        ? element
                        : JsonSerializer.SerializeToElement(pair.Value);
                }
                request.Arguments = arguments;
            }

            return ScrubAsync(() => _client.CallToolAsync(request, cancellationToken).AsTask());
        }

        public Task<IList<Resource>> ListResourcesAsync(CancellationToken cancellationToken) => ScrubAsync<IList<Resource>>(async () =>
        {
            var resources = await _client.ListResourcesAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
            return resources.Select(r => r.ProtocolResource).ToList();
        });

        public Task<ReadResourceResult> ReadResourceAsync(string uri, CancellationToken cancellationToken) =>
            ScrubAsync(() => _client.ReadResourceAsync(uri, cancellationToken: cancellationToken).AsTask());

        public async ValueTask DisposeAsync()
        {
            try
            {
                await _client.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                await _transport.DisposeAsync().ConfigureAwait(false);
            }
        }
    }
}
