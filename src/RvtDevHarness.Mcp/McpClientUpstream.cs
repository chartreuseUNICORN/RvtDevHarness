using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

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

        private McpClientUpstream(McpClient client)
        {
            _client = client;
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

        /// <summary>Factory matching the <c>Func&lt;int, CancellationToken, Task&lt;IUpstream&gt;&gt;</c> seam.</summary>
        public static async Task<IUpstream> ConnectAsync(int port, CancellationToken cancellationToken)
        {
            var transport = new HttpClientTransport(new HttpClientTransportOptions
            {
                Endpoint = EndpointFor(port),
            });

            var client = await McpClient.CreateAsync(transport, cancellationToken: cancellationToken).ConfigureAwait(false);
            return new McpClientUpstream(client);
        }

        public async Task<IList<Tool>> ListToolsAsync(CancellationToken cancellationToken)
        {
            var tools = await _client.ListToolsAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
            return tools.Select(t => t.ProtocolTool).ToList();
        }

        public async Task<CallToolResult> CallToolAsync(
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

            return await _client.CallToolAsync(request, cancellationToken).ConfigureAwait(false);
        }

        public async Task<IList<Resource>> ListResourcesAsync(CancellationToken cancellationToken)
        {
            var resources = await _client.ListResourcesAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
            return resources.Select(r => r.ProtocolResource).ToList();
        }

        public async Task<ReadResourceResult> ReadResourceAsync(string uri, CancellationToken cancellationToken)
        {
            return await _client.ReadResourceAsync(uri, cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        public ValueTask DisposeAsync() => _client.DisposeAsync();
    }
}
