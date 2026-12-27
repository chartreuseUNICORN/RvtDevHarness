using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using RvtDevHarness.Cli;

namespace RvtDevHarness.Mcp
{
    /// <summary>
    /// The tool and resource descriptors the stdio bridge advertises while the Revit-owned MCP server is
    /// not running, so a client that connected before Revit did still sees the real surface and gets a
    /// useful "not active" answer instead of an empty tool list.
    /// <para>
    /// The descriptors are not hand-written: they come from running <see cref="HarnessTools"/> and
    /// <see cref="HarnessResources"/> through exactly the SDK registration <see cref="ServeHost"/> uses, in
    /// a throwaway container, so names, descriptions and JSON schemas cannot drift from serve mode. The
    /// container is discarded immediately; none of these descriptors can execute anything.
    /// </para>
    /// </summary>
    public sealed class StaticCatalog
    {
        private readonly Lazy<Catalog> _catalog;

        public StaticCatalog()
        {
            _catalog = new Lazy<Catalog>(Build, isThreadSafe: true);
        }

        public IList<Tool> Tools() => _catalog.Value.Tools;

        public IList<Resource> Resources() => _catalog.Value.Resources;

        /// <summary>Tool names this bridge is willing to relay, as an ordinal set.</summary>
        public ISet<string> ToolNames() => _catalog.Value.ToolNames;

        /// <summary>
        /// Whether a tool acts on one Revit session, read from its own schema (it takes <c>session</c> or
        /// <c>pid</c>), so a new tool is routed correctly without being listed here. A name the catalog does not
        /// know counts as one: the careful half of the ambiguity.
        /// </summary>
        public bool TargetsSession(string name)
        {
            var tool = Find(name);
            return tool == null ||
                (tool.InputSchema.TryGetProperty("properties", out var properties) &&
                 (properties.TryGetProperty(BridgeCore.SessionArgument, out _) || properties.TryGetProperty(BridgeCore.PidArgument, out _)));
        }

        /// <summary>
        /// Whether a tool's schema has this argument. True for a tool the catalog does not know: its schema is not
        /// known here either.
        /// </summary>
        public bool Declares(string toolName, string argument)
        {
            var tool = Find(toolName);
            return tool == null ||
                (tool.InputSchema.TryGetProperty("properties", out var properties) && properties.TryGetProperty(argument, out _));
        }

        /// <summary>False only for a known tool marked read-only.</summary>
        public bool MayChange(string name) => Find(name)?.Annotations?.ReadOnlyHint != true;

        private Tool? Find(string name) =>
            Tools().FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.Ordinal));

        private sealed class Catalog
        {
            public IList<Tool> Tools { get; set; } = new List<Tool>();
            public IList<Resource> Resources { get; set; } = new List<Resource>();
            public ISet<string> ToolNames { get; set; } = new HashSet<string>(StringComparer.Ordinal);
        }

        private static Catalog Build()
        {
            var services = new ServiceCollection();

            // The same services serve mode registers. They are never invoked here - they exist only so
            // the SDK recognises the CliToolRunner / ResourcePaths / SessionListing parameters as injected services and omits
            // them from the generated input schemas, exactly as it does in ServeHost, and it audits nothing.
            services.AddSingleton(new CliToolRunner(CliToolRunner.CreateProductionEnvironment, null, auditLog: null));
            services.AddSingleton(ResourcePaths.CreateDefault(null));
            services.AddSingleton(new SessionListing(SessionDirectory.CreateDefault()));
            services.AddSingleton(RevitApiLookup.CreateDefault(null, null));

            services
                .AddMcpServer()
                .WithTools<HarnessTools>()
                .WithTools<DocumentTools>()
                .WithTools<VisualizationTools>()
                .WithTools<RevitApiTool>()
                .WithTools<ResultTool>()
                .WithResources<HarnessResources>();

            using var provider = services.BuildServiceProvider();
            var options = provider.GetRequiredService<IOptions<McpServerOptions>>().Value;

            var toolPrimitives = (IEnumerable<McpServerTool>?)options.ToolCollection
                ?? provider.GetServices<McpServerTool>();
            var resourcePrimitives = (IEnumerable<McpServerResource>?)options.ResourceCollection
                ?? provider.GetServices<McpServerResource>();

            var tools = toolPrimitives
                .Select(t => t.ProtocolTool)
                .OrderBy(t => t.Name, StringComparer.Ordinal)
                .ToList();

            var resources = resourcePrimitives
                .Where(r => !r.IsTemplated)
                .Select(r => r.ProtocolResource)
                .Where(r => r != null)
                .Select(r => r!)
                .OrderBy(r => r.Uri, StringComparer.Ordinal)
                .ToList();

            return new Catalog
            {
                Tools = tools,
                Resources = resources,
                ToolNames = new HashSet<string>(tools.Select(t => t.Name), StringComparer.Ordinal),
            };
        }
    }
}
