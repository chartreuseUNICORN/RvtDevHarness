using System;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using RvtDevHarness.Cli;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Mcp
{
    /// <summary>
    /// The <c>stdio</c> verb: an MCP server on stdin/stdout that is itself an MCP CLIENT of the
    /// Revit-owned HTTP server the ribbon "MCP Server" button spawns. Claude Desktop / Claude Code launch
    /// this process as the user; it holds no port, no credential and no Revit reference of its own.
    /// <para>
    /// stdout is the protocol channel, so every logging provider is cleared and the console provider is
    /// reconfigured to write to stderr at every level. Nothing in this file, in <see cref="BridgeCore"/> or
    /// in <see cref="SessionLocator"/> writes to <see cref="Console.Out"/>.
    /// </para>
    /// </summary>
    public static class StdioHost
    {
        /// <summary>Serve mode's instructions plus the one sentence a bridged client additionally needs.</summary>
        public const string BridgeInstructionsTail =
            " This connection is a bridge to a server that lives inside Revit: when Revit is closed or the " +
            "ribbon \"MCP Server\" button is off, the tools are still listed but every call returns an error " +
            "saying the RvtDevHarness MCP server is not active - ask the user to click that button rather " +
            "than retrying.";

        public static async Task<int> RunAsync(BridgeOptions o)
        {
            if (o == null)
            {
                throw new ArgumentNullException(nameof(o));
            }

            var catalog = new StaticCatalog();
            var locator = new SessionLocator(
                new ProcessLister(),
                SessionStamp.TryLoad,
                SessionStampFiles.ListPids);

            await using var bridge = new BridgeCore(
                locator,
                McpClientUpstream.ConnectAsync,
                catalog,
                RepoPath.Normalize(o.Repo ?? Environment.CurrentDirectory),
                message => Console.Error.WriteLine("[rvtharness-bridge] " + message),
                o.RevitPid);

            var builder = Host.CreateApplicationBuilder();

            builder.Logging.ClearProviders();
            builder.Logging.AddConsole(c => c.LogToStandardErrorThreshold = LogLevel.Trace);

            builder.Services
                .AddMcpServer(opts =>
                {
                    opts.ServerInfo = new Implementation
                    {
                        Name = ServeHost.ServerName,
                        Version = ServeHost.ServerVersion(),
                    };
                    opts.ServerInstructions = ServeHost.ServerInstructions + BridgeInstructionsTail;

                    // Raw handlers bypass the attribute-driven primitive collections, so the two
                    // capabilities this bridge implements are declared explicitly rather than inferred.
                    opts.Capabilities = new ServerCapabilities
                    {
                        Tools = new ToolsCapability(),
                        Resources = new ResourcesCapability(),
                    };

                    opts.Handlers.ListToolsHandler = async (request, cancellationToken) =>
                        await bridge.ListToolsAsync(cancellationToken).ConfigureAwait(false);

                    opts.Handlers.CallToolHandler = async (request, cancellationToken) =>
                        await bridge.CallToolAsync(
                            request.Params?.Name ?? string.Empty,
                            request.Params?.Arguments,
                            cancellationToken).ConfigureAwait(false);

                    opts.Handlers.ListResourcesHandler = async (request, cancellationToken) =>
                        await bridge.ListResourcesAsync(cancellationToken).ConfigureAwait(false);

                    opts.Handlers.ReadResourceHandler = async (request, cancellationToken) =>
                        await bridge.ReadResourceAsync(
                            request.Params?.Uri ?? string.Empty,
                            cancellationToken).ConfigureAwait(false);
                })
                .WithStdioServerTransport();

            using var host = builder.Build();
            await host.RunAsync().ConfigureAwait(false);
            return 0;
        }
    }
}
