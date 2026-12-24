using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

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

        private sealed class Catalog
        {
            public IList<Tool> Tools { get; set; } = new List<Tool>();
            public IList<Resource> Resources { get; set; } = new List<Resource>();
            public ISet<string> ToolNames { get; set; } = new HashSet<string>(StringComparer.Ordinal);
        }

        private static Catalog Build()
        {
            var services = new ServiceCollection();

            // The same two services serve mode registers. They are never invoked here - they exist only so
            // the SDK recognises the CliToolRunner / ResourcePaths parameters as injected services and omits
            // them from the generated input schemas, exactly as it does in ServeHost, and it audits nothing.
            services.AddSingleton(new CliToolRunner(CliToolRunner.CreateProductionEnvironment, null, auditLog: null));
            services.AddSingleton(ResourcePaths.CreateDefault(null));

            services
                .AddMcpServer()
                .WithTools<HarnessTools>()
                .WithTools<DocumentTools>()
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
