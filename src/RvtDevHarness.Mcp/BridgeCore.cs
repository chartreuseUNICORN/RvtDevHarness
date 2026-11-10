using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace RvtDevHarness.Mcp
{
    /// <summary>
    /// The SDK-handler-free heart of the stdio bridge: it decides where to connect, keeps at most one
    /// upstream connection alive, relays the four supported operations, and degrades to a static catalog
    /// plus an explanatory error whenever the Revit-owned MCP server is not there.
    /// <para>
    /// Security shape: the only thing that can cause an outbound connection is a
    /// <see cref="SessionLocation"/> the <see cref="ISessionLocator"/> produced from a live Revit pid plus a
    /// range-checked port, and the connect seam turns that int into a fixed loopback URI. Tool names are
    /// checked against a catalog before they are relayed, so an arbitrary name from the MCP client is never
    /// forwarded. Nothing here writes to stdout: diagnostics go through the injected log action, which the
    /// host points at stderr, because stdout is the MCP framing channel.
    /// </para>
    /// </summary>
    public sealed class BridgeCore : IAsyncDisposable
    {
        private readonly ISessionLocator _locator;
        private readonly Func<int, CancellationToken, Task<IUpstream>> _connect;
        private readonly StaticCatalog _catalog;
        private readonly string? _defaultRepo;
        private readonly Action<string> _log;
        private readonly int? _preferredPid;

        private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);

        private IUpstream? _upstream;
        private int _upstreamPid;
        private int _upstreamPort;
        private HashSet<string>? _upstreamToolNames;
        private bool _disposed;

        /// <summary>The argument name the bridge fills in for the client when it was not supplied.</summary>
        public const string RepoArgument = "repo";

        public BridgeCore(
            ISessionLocator locator,
            Func<int, CancellationToken, Task<IUpstream>> connect,
            StaticCatalog catalog,
            string? defaultRepo,
            Action<string> log,
            int? preferredPid = null)
        {
            _locator = locator ?? throw new ArgumentNullException(nameof(locator));
            _connect = connect ?? throw new ArgumentNullException(nameof(connect));
            _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));

            // The bridge is launched with `--repo .` by the portable project .mcp.json entry, and this
            // value is injected into every tool call as the upstream's working directory — so it is made
            // absolute here, once, rather than travelling as a relative path a different process resolves
            // against a different directory.
            _defaultRepo = RepoPath.Normalize(defaultRepo);
            _log = log ?? (_ => { });
            _preferredPid = preferredPid;
        }

        /// <summary>The message every not-active answer carries, so the client always learns the one fix.</summary>
        public static string NotActiveMessage(string? problem)
        {
            return "RvtDevHarness MCP server is not active — click 'MCP Server' on the RvtDevHarness ribbon in Revit. ("
                + (problem ?? SessionLocator.NothingActive) + ")";
        }

        // ---- relayed operations -------------------------------------------------------------------

        public async Task<ListToolsResult> ListToolsAsync(CancellationToken cancellationToken = default)
        {
            var connection = await EnsureConnectedAsync(cancellationToken).ConfigureAwait(false);
            if (connection.Upstream == null)
            {
                return new ListToolsResult { Tools = _catalog.Tools() };
            }

            try
            {
                return new ListToolsResult { Tools = await connection.Upstream.ListToolsAsync(cancellationToken).ConfigureAwait(false) };
            }
            catch (Exception ex) when (IsUpstreamFailure(ex, cancellationToken))
            {
                await DropAsync(connection.Upstream, "list_tools", ex).ConfigureAwait(false);
                return new ListToolsResult { Tools = _catalog.Tools() };
            }
        }

        public async Task<ListResourcesResult> ListResourcesAsync(CancellationToken cancellationToken = default)
        {
            var connection = await EnsureConnectedAsync(cancellationToken).ConfigureAwait(false);
            if (connection.Upstream == null)
            {
                return new ListResourcesResult { Resources = _catalog.Resources() };
            }

            try
            {
                return new ListResourcesResult { Resources = await connection.Upstream.ListResourcesAsync(cancellationToken).ConfigureAwait(false) };
            }
            catch (Exception ex) when (IsUpstreamFailure(ex, cancellationToken))
            {
                await DropAsync(connection.Upstream, "list_resources", ex).ConfigureAwait(false);
                return new ListResourcesResult { Resources = _catalog.Resources() };
            }
        }

        public async Task<CallToolResult> CallToolAsync(
            string name, IDictionary<string, JsonElement>? args, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(name))
            {
                return ErrorResult("A tool call must name a tool.");
            }

            var connection = await EnsureConnectedAsync(cancellationToken).ConfigureAwait(false);
            if (connection.Upstream == null)
            {
                return ErrorResult(NotActiveMessage(connection.Problem));
            }

            var upstream = connection.Upstream;

            bool known;
            try
            {
                known = await IsKnownToolAsync(upstream, name, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (IsUpstreamFailure(ex, cancellationToken))
            {
                await DropAsync(upstream, "list_tools", ex).ConfigureAwait(false);
                return ErrorResult(NotActiveMessage(Describe(ex)));
            }

            if (!known)
            {
                // Never relay a name the catalog does not contain: the bridge advertises a fixed surface, so
                // an unrecognised name is a client error, not something to pass through to Revit.
                return ErrorResult($"unknown tool '{name}'.");
            }

            try
            {
                return await upstream.CallToolAsync(name, WithDefaultRepo(args), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (IsUpstreamFailure(ex, cancellationToken))
            {
                await DropAsync(upstream, "call_tool", ex).ConfigureAwait(false);
                return ErrorResult(NotActiveMessage(Describe(ex)));
            }
        }

        public async Task<ReadResourceResult> ReadResourceAsync(string uri, CancellationToken cancellationToken = default)
        {
            var connection = await EnsureConnectedAsync(cancellationToken).ConfigureAwait(false);
            if (connection.Upstream == null)
            {
                return NotActiveResource(uri, NotActiveMessage(connection.Problem));
            }

            try
            {
                return await connection.Upstream.ReadResourceAsync(uri, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (IsUpstreamFailure(ex, cancellationToken))
            {
                await DropAsync(connection.Upstream, "read_resource", ex).ConfigureAwait(false);
                return NotActiveResource(uri, NotActiveMessage(Describe(ex)));
            }
        }

        // ---- connection management ----------------------------------------------------------------

        private readonly struct Connection
        {
            public Connection(IUpstream? upstream, string? problem)
            {
                Upstream = upstream;
                Problem = problem;
            }

            public IUpstream? Upstream { get; }
            public string? Problem { get; }
        }

        /// <summary>
        /// Re-locates the session on every call and reuses the cached upstream only while its pid AND port
        /// still match. That makes "Revit restarted", "the ribbon button was toggled off and on" and "the
        /// server moved to another port" all self-healing, at the cost of one cheap local lookup per request.
        /// </summary>
        private async Task<Connection> EnsureConnectedAsync(CancellationToken cancellationToken)
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_disposed)
                {
                    return new Connection(null, "the bridge is shutting down");
                }

                var location = _locator.Locate(_preferredPid);

                if (!location.Found)
                {
                    await DropLockedAsync("session gone").ConfigureAwait(false);
                    return new Connection(null, location.Problem);
                }

                if (_upstream != null && (_upstreamPid != location.Pid || _upstreamPort != location.McpPort))
                {
                    await DropLockedAsync($"session moved to pid {location.Pid} port {location.McpPort}").ConfigureAwait(false);
                }

                if (_upstream != null)
                {
                    return new Connection(_upstream, null);
                }

                try
                {
                    var upstream = await _connect(location.McpPort, cancellationToken).ConfigureAwait(false);
                    _upstream = upstream;
                    _upstreamPid = location.Pid;
                    _upstreamPort = location.McpPort;
                    _upstreamToolNames = null;
                    _log($"connected to the RvtDevHarness MCP server for Revit pid {location.Pid} on 127.0.0.1:{location.McpPort}");
                    return new Connection(upstream, null);
                }
                catch (Exception ex) when (IsUpstreamFailure(ex, cancellationToken))
                {
                    _log($"could not connect to 127.0.0.1:{location.McpPort}: {Describe(ex)}");
                    return new Connection(null, Describe(ex));
                }
            }
            finally
            {
                _gate.Release();
            }
        }

        /// <summary>
        /// Drops the cached connection after a failure so the NEXT request re-locates and reconnects. It is
        /// a no-op when someone else already replaced the connection, so two concurrent failures cannot
        /// dispose a freshly established upstream.
        /// </summary>
        private async Task DropAsync(IUpstream failed, string operation, Exception ex)
        {
            _log($"{operation} failed against the RvtDevHarness MCP server: {Describe(ex)}");

            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (!ReferenceEquals(_upstream, failed))
                {
                    return;
                }
                await DropLockedAsync("upstream error").ConfigureAwait(false);
            }
            finally
            {
                _gate.Release();
            }

            await SafeDisposeAsync(failed).ConfigureAwait(false);
        }

        private async Task DropLockedAsync(string reason)
        {
            var upstream = _upstream;
            _upstream = null;
            _upstreamPid = 0;
            _upstreamPort = 0;
            _upstreamToolNames = null;

            if (upstream != null)
            {
                _log($"dropping the upstream connection ({reason})");
                await SafeDisposeAsync(upstream).ConfigureAwait(false);
            }
        }

        private static async Task SafeDisposeAsync(IUpstream upstream)
        {
            try
            {
                await upstream.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception)
            {
                // A dead upstream frequently throws on teardown; that is not worth surfacing.
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                _disposed = true;
                await DropLockedAsync("shutdown").ConfigureAwait(false);
            }
            finally
            {
                _gate.Release();
            }
        }

        // ---- helpers ------------------------------------------------------------------------------

        /// <summary>
        /// The compiled-in catalog is the primary allow-list; the upstream's own list is consulted only for
        /// a name the catalog does not know, and cached for the life of the connection.
        /// </summary>
        private async Task<bool> IsKnownToolAsync(IUpstream upstream, string name, CancellationToken cancellationToken)
        {
            if (_catalog.ToolNames().Contains(name))
            {
                return true;
            }

            var cached = _upstreamToolNames;
            if (cached == null)
            {
                var tools = await upstream.ListToolsAsync(cancellationToken).ConfigureAwait(false);
                cached = new HashSet<string>(tools.Select(t => t.Name), StringComparer.Ordinal);

                await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    if (ReferenceEquals(_upstream, upstream))
                    {
                        _upstreamToolNames = cached;
                    }
                }
                finally
                {
                    _gate.Release();
                }
            }

            return cached.Contains(name);
        }

        /// <summary>
        /// The bridge owns <c>repo</c>: when a default repo is configured, the upstream always sees that
        /// default, regardless of what the client sent (overwrite, not merge); with no default configured,
        /// any client-supplied <c>repo</c> is stripped instead. A client-supplied value is never forwarded
        /// unchanged, so a compromised MCP client cannot redirect a call at an arbitrary repo.
        /// </summary>
        private IReadOnlyDictionary<string, object?>? WithDefaultRepo(IDictionary<string, JsonElement>? args)
        {
            var forwarded = new Dictionary<string, object?>(StringComparer.Ordinal);
            if (args != null)
            {
                foreach (var pair in args)
                {
                    forwarded[pair.Key] = pair.Value;
                }
            }

            if (_defaultRepo != null)
            {
                forwarded[RepoArgument] = JsonSerializer.SerializeToElement(_defaultRepo);
            }
            else
            {
                forwarded.Remove(RepoArgument);
            }

            return forwarded.Count == 0 ? null : forwarded;
        }

        private static CallToolResult ErrorResult(string message)
        {
            return new CallToolResult
            {
                Content = new List<ContentBlock> { new TextContentBlock { Text = message } },
                IsError = true,
            };
        }

        /// <summary>
        /// A resource read that could not reach Revit comes back as the explanatory text rather than a
        /// protocol error: that is what <see cref="HarnessResources"/> already does for a missing file, and
        /// an MCP client shows the text to the model where an exception would only show a failure.
        /// </summary>
        private static ReadResourceResult NotActiveResource(string uri, string message)
        {
            return new ReadResourceResult
            {
                Contents = new List<ResourceContents>
                {
                    new TextResourceContents
                    {
                        Uri = uri,
                        MimeType = "text/plain",
                        Text = message,
                    },
                },
            };
        }

        /// <summary>
        /// A dead, restarted or wrong-protocol server on the other end surfaces as any of
        /// <see cref="HttpRequestException"/>, <see cref="IOException"/>, <see cref="McpException"/>,
        /// <see cref="JsonException"/>, a socket error, a disposed transport or a timeout - and the exact
        /// type depends on where in the SDK the connection died. So the bridge fails closed on ANY
        /// exception from the upstream, turning it into the explanatory not-active answer and dropping the
        /// connection. The one exclusion is a cancellation the CALLER asked for: that is the MCP client
        /// abandoning its own request, not the upstream failing, and it is rethrown.
        /// </summary>
        private static bool IsUpstreamFailure(Exception ex, CancellationToken cancellationToken)
        {
            if (ex is OperationCanceledException)
            {
                return !cancellationToken.IsCancellationRequested;
            }

            return true;
        }

        private static string Describe(Exception ex)
        {
            return $"{ex.GetType().Name}: {ex.Message}";
        }
    }
}
