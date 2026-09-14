using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ModelContextProtocol.Protocol;

namespace RvtDevHarness.Mcp
{
    /// <summary>
    /// The four MCP operations the stdio bridge relays to the Revit-owned server. Narrow on purpose: the
    /// bridge is not a general proxy, so nothing else (sampling, prompts, subscriptions, logging level) can
    /// be forwarded, and a test can substitute the whole upstream with a fake.
    /// </summary>
    public interface IUpstream : IAsyncDisposable
    {
        Task<IList<Tool>> ListToolsAsync(CancellationToken cancellationToken);

        Task<CallToolResult> CallToolAsync(string name, IReadOnlyDictionary<string, object?>? args, CancellationToken cancellationToken);

        Task<IList<Resource>> ListResourcesAsync(CancellationToken cancellationToken);

        Task<ReadResourceResult> ReadResourceAsync(string uri, CancellationToken cancellationToken);
    }
}
