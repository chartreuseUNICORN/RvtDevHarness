using System;
using System.Linq;
using NUnit.Framework;
using RvtDevHarness.Mcp;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// The catalog the stdio bridge advertises while Revit's MCP server is not running. It is generated
    /// from the same attributed types serve mode registers, so these assertions are really a guard against
    /// the two surfaces drifting apart: <see cref="ServeHostIntegrationTests"/> asserts the same eleven names
    /// over a real Streamable-HTTP connection.
    /// </summary>
    [TestFixture]
    public class StaticCatalogTests
    {
        private static readonly string[] ExpectedToolNames =
        {
            "harness_build",
            "harness_config",
            "harness_logs",
            "harness_reload_core",
            "harness_status",
            "harness_test",
            "revit_eval",
            "revit_preview",
            "revit_preview_clear",
            "revit_query",
            "revit_run",
        };

        [Test]
        public void Tools_FromTheAttributedToolType_AreTheElevenHarnessTools()
        {
            var catalog = new StaticCatalog();

            var names = catalog.Tools().Select(t => t.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();

            Assert.That(names, Is.EqualTo(ExpectedToolNames));
        }

        [Test]
        public void Tools_EveryTool_DeclaresARepoPropertyInItsInputSchema()
        {
            var catalog = new StaticCatalog();

            foreach (var tool in catalog.Tools())
            {
                Assert.That(
                    tool.InputSchema.TryGetProperty("properties", out var properties),
                    Is.True,
                    $"{tool.Name} has no 'properties' in its input schema: {tool.InputSchema}");
                Assert.That(
                    properties.TryGetProperty(BridgeCore.RepoArgument, out _),
                    Is.True,
                    $"{tool.Name} does not accept a '{BridgeCore.RepoArgument}' argument: {tool.InputSchema}");
            }
        }

        [Test]
        public void Tools_EveryTool_HasANonEmptyDescription()
        {
            var catalog = new StaticCatalog();

            foreach (var tool in catalog.Tools())
            {
                Assert.That(tool.Description, Is.Not.Null.And.Not.Empty, tool.Name);
            }
        }

        [Test]
        public void Resources_FromTheAttributedResourceType_AreTheThreeHarnessResources()
        {
            var catalog = new StaticCatalog();

            var uris = catalog.Resources().Select(r => r.Uri).OrderBy(u => u, StringComparer.Ordinal).ToArray();

            Assert.That(uris, Is.EqualTo(new[]
            {
                "rvtharness://hotreload.json",
                "rvtharness://logs/shim",
                "rvtharness://skill",
            }));
        }

        [Test]
        public void ToolNames_MatchTheAdvertisedTools_AndAreTheRelayAllowList()
        {
            var catalog = new StaticCatalog();

            Assert.That(
                catalog.ToolNames().OrderBy(n => n, StringComparer.Ordinal).ToArray(),
                Is.EqualTo(ExpectedToolNames));
        }

        [Test]
        public void Tools_CalledTwice_ReturnsTheSameCachedInstance()
        {
            var catalog = new StaticCatalog();

            Assert.That(catalog.Tools(), Is.SameAs(catalog.Tools()));
        }
    }
}
