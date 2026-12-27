using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using ModelContextProtocol.Server;
using NUnit.Framework;
using RvtDevHarness.Mcp;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// The catalog the stdio bridge advertises while Revit's MCP server is not running. It is generated
    /// from the same attributed types serve mode registers, so these assertions are really a guard against
    /// the two surfaces drifting apart: <see cref="ServeHostIntegrationTests"/> asserts the same names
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
            "harness_result",
            "harness_sessions",
            "harness_status",
            "harness_test",
            "revit_analysis",
            "revit_api",
            "revit_doc_close",
            "revit_doc_list",
            "revit_doc_open",
            "revit_doc_recent",
            "revit_doc_switch",
            "revit_eval",
            "revit_overlay",
            "revit_preview",
            "revit_preview_clear",
            "revit_query",
            "revit_run",
            "revit_show",
        };

        [Test]
        public void Tools_FromTheAttributedToolType_AreTheNineteenHarnessTools()
        {
            var catalog = new StaticCatalog();

            var names = catalog.Tools().Select(t => t.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();

            Assert.That(names, Is.EqualTo(ExpectedToolNames));
        }

        [Test]
        public void Tools_NoTool_DeclaresARepoPropertyInItsInputSchema()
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
                    Is.False,
                    $"{tool.Name} still accepts a '{BridgeCore.RepoArgument}' argument");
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

        /// <summary>Claude Code cuts a description, and the server instructions, at 2,048 characters without saying so.</summary>
        [Test]
        public void EverythingAClientCutsAtTwoKilobytes_FitsWithRoomToSpare()
        {
            foreach (var tool in new StaticCatalog().Tools())
            {
                Assert.That(tool.Description!.Length, Is.LessThan(2000), tool.Name);
            }
            Assert.That((ServeHost.ServerInstructions + StdioHost.BridgeInstructionsTail).Length, Is.LessThan(2000));
        }

        [Test]
        public void Tools_EveryTool_SaysExitCodesOnlyInTheInstructions_AndTakesOnlySessionToChooseARevit()
        {
            foreach (var tool in new StaticCatalog().Tools())
            {
                Assert.That(tool.Description, Does.Not.Contain("10 unauthorized"), tool.Name);
                var properties = tool.InputSchema.GetProperty("properties");
                Assert.That(properties.TryGetProperty("pid", out _) || properties.TryGetProperty("revitVersion", out _), Is.False, tool.Name);
            }
        }

        [Test]
        public void Tools_EveryTool_PublishesTheEnvelopeAsItsOutputSchema()
        {
            foreach (var tool in new StaticCatalog().Tools())
            {
                Assert.That(tool.OutputSchema, Is.Not.Null, tool.Name);
                var schema = tool.OutputSchema!.Value;
                Assert.That(schema.GetProperty("properties").TryGetProperty("output", out _), Is.True, tool.Name);
                Assert.That(schema.GetProperty("required").EnumerateArray().Select(r => r.GetString()), Is.EquivalentTo(new[] { "ok", "exitCode" }));
                Assert.That(schema.TryGetProperty("additionalProperties", out _), Is.False, "tools add fields of their own");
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

        /// <summary>Annotations hardened by WP-0.3 §5.1 - this is the "red case" row: before the WP, every
        /// attribute reads back at SDK defaults (ReadOnly=false, Destructive=true, Idempotent=false,
        /// OpenWorld=true) for every tool, so the first comparison (harness_status's ReadOnly) fails.</summary>
        private sealed class ExpectedAnnotation
        {
            public bool ReadOnly;
            public bool Destructive;
            public bool Idempotent;
            public bool OpenWorld;
        }

        [Test]
        public void HarnessTools_EveryMethod_HasAnnotationsMatchingTheHardenedTable()
        {
            var expected = new Dictionary<string, ExpectedAnnotation>(StringComparer.Ordinal)
            {
                ["harness_status"] = new ExpectedAnnotation { ReadOnly = true, Destructive = false, Idempotent = false, OpenWorld = false },
                ["revit_query"] = new ExpectedAnnotation { ReadOnly = true, Destructive = false, Idempotent = false, OpenWorld = false },
                ["revit_eval"] = new ExpectedAnnotation { ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false },
                ["revit_preview"] = new ExpectedAnnotation { ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false },
                ["revit_preview_clear"] = new ExpectedAnnotation { ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false },
                ["revit_run"] = new ExpectedAnnotation { ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false },
                ["harness_build"] = new ExpectedAnnotation { ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false },
                ["harness_reload_core"] = new ExpectedAnnotation { ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false },
                ["harness_test"] = new ExpectedAnnotation { ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false },
                ["harness_logs"] = new ExpectedAnnotation { ReadOnly = true, Destructive = false, Idempotent = false, OpenWorld = false },
                ["harness_sessions"] = new ExpectedAnnotation { ReadOnly = true, Destructive = false, Idempotent = false, OpenWorld = false },
                ["revit_api"] = new ExpectedAnnotation { ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false },
                ["harness_result"] = new ExpectedAnnotation { ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false },
                ["harness_config"] = new ExpectedAnnotation { ReadOnly = true, Destructive = false, Idempotent = false, OpenWorld = false },
                ["revit_doc_list"] = new ExpectedAnnotation { ReadOnly = true, Destructive = false, Idempotent = false, OpenWorld = false },
                ["revit_doc_recent"] = new ExpectedAnnotation { ReadOnly = true, Destructive = false, Idempotent = false, OpenWorld = false },
                ["revit_doc_open"] = new ExpectedAnnotation { ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false },
                ["revit_show"] = new ExpectedAnnotation { ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false },
                ["revit_overlay"] = new ExpectedAnnotation { ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false },
                ["revit_analysis"] = new ExpectedAnnotation { ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false },
                ["revit_doc_switch"] = new ExpectedAnnotation { ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false },
                ["revit_doc_close"] = new ExpectedAnnotation { ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false },
            };

            var methods = typeof(HarnessTools).GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Concat(typeof(DocumentTools).GetMethods(BindingFlags.Public | BindingFlags.Static))
                .Concat(typeof(VisualizationTools).GetMethods(BindingFlags.Public | BindingFlags.Static))
                .Concat(typeof(RevitApiTool).GetMethods(BindingFlags.Public | BindingFlags.Static))
                .Concat(typeof(ResultTool).GetMethods(BindingFlags.Public | BindingFlags.Static));
            var seen = new List<string>();

            foreach (var method in methods)
            {
                var attr = method.GetCustomAttribute<McpServerToolAttribute>();
                if (attr == null)
                {
                    continue;
                }

                seen.Add(attr.Name!);
                Assert.That(expected.ContainsKey(attr.Name!), Is.True, $"unexpected tool name '{attr.Name}'");
                var row = expected[attr.Name!];

                Assert.That(attr.ReadOnly, Is.EqualTo(row.ReadOnly), $"{attr.Name}.ReadOnly");
                Assert.That(attr.Destructive, Is.EqualTo(row.Destructive), $"{attr.Name}.Destructive");
                Assert.That(attr.Idempotent, Is.EqualTo(row.Idempotent), $"{attr.Name}.Idempotent");
                Assert.That(attr.OpenWorld, Is.EqualTo(row.OpenWorld), $"{attr.Name}.OpenWorld");
            }

            Assert.That(seen.Count, Is.EqualTo(22), "expected exactly 22 methods to carry [McpServerTool]");
        }

        /// <summary>What a client actually sees in tools/list: ProtocolTool.Annotations.*Hint, not the
        /// attribute. An unset bool in the §5.1 table means the hint is null on the wire (RS-01b Q4;
        /// audits\WP-0.3.md's "tools/list annotations" table).</summary>
        private sealed class ExpectedHints
        {
            public bool? ReadOnlyHint;
            public bool? DestructiveHint;
            public bool? IdempotentHint;
            public bool? OpenWorldHint;
        }

        [Test]
        public void Tools_AnnotationsOnTheWire_MatchTheHardenedTable()
        {
            var expected = new Dictionary<string, ExpectedHints>(StringComparer.Ordinal)
            {
                ["harness_status"] = new ExpectedHints { ReadOnlyHint = true, DestructiveHint = false, IdempotentHint = null, OpenWorldHint = false },
                ["revit_query"] = new ExpectedHints { ReadOnlyHint = true, DestructiveHint = false, IdempotentHint = null, OpenWorldHint = false },
                ["revit_eval"] = new ExpectedHints { ReadOnlyHint = null, DestructiveHint = true, IdempotentHint = null, OpenWorldHint = false },
                ["revit_preview"] = new ExpectedHints { ReadOnlyHint = null, DestructiveHint = false, IdempotentHint = null, OpenWorldHint = false },
                ["revit_preview_clear"] = new ExpectedHints { ReadOnlyHint = null, DestructiveHint = false, IdempotentHint = true, OpenWorldHint = false },
                ["revit_run"] = new ExpectedHints { ReadOnlyHint = null, DestructiveHint = true, IdempotentHint = null, OpenWorldHint = false },
                ["harness_build"] = new ExpectedHints { ReadOnlyHint = null, DestructiveHint = false, IdempotentHint = null, OpenWorldHint = false },
                ["harness_reload_core"] = new ExpectedHints { ReadOnlyHint = null, DestructiveHint = false, IdempotentHint = null, OpenWorldHint = false },
                ["harness_test"] = new ExpectedHints { ReadOnlyHint = null, DestructiveHint = false, IdempotentHint = null, OpenWorldHint = false },
                ["harness_logs"] = new ExpectedHints { ReadOnlyHint = true, DestructiveHint = false, IdempotentHint = null, OpenWorldHint = false },
                ["harness_sessions"] = new ExpectedHints { ReadOnlyHint = true, DestructiveHint = false, IdempotentHint = null, OpenWorldHint = false },
                ["revit_api"] = new ExpectedHints { ReadOnlyHint = true, DestructiveHint = false, IdempotentHint = true, OpenWorldHint = false },
                ["harness_result"] = new ExpectedHints { ReadOnlyHint = true, DestructiveHint = false, IdempotentHint = true, OpenWorldHint = false },
                ["harness_config"] = new ExpectedHints { ReadOnlyHint = true, DestructiveHint = false, IdempotentHint = null, OpenWorldHint = false },
                ["revit_doc_list"] = new ExpectedHints { ReadOnlyHint = true, DestructiveHint = false, IdempotentHint = null, OpenWorldHint = false },
                ["revit_doc_recent"] = new ExpectedHints { ReadOnlyHint = true, DestructiveHint = false, IdempotentHint = null, OpenWorldHint = false },
                ["revit_doc_open"] = new ExpectedHints { ReadOnlyHint = null, DestructiveHint = false, IdempotentHint = null, OpenWorldHint = false },
                ["revit_show"] = new ExpectedHints { ReadOnlyHint = null, DestructiveHint = false, IdempotentHint = null, OpenWorldHint = false },
                ["revit_overlay"] = new ExpectedHints { ReadOnlyHint = null, DestructiveHint = false, IdempotentHint = null, OpenWorldHint = false },
                ["revit_analysis"] = new ExpectedHints { ReadOnlyHint = null, DestructiveHint = false, IdempotentHint = null, OpenWorldHint = false },
                ["revit_doc_switch"] = new ExpectedHints { ReadOnlyHint = null, DestructiveHint = false, IdempotentHint = null, OpenWorldHint = false },
                ["revit_doc_close"] = new ExpectedHints { ReadOnlyHint = null, DestructiveHint = false, IdempotentHint = null, OpenWorldHint = false },
            };

            var catalog = new StaticCatalog();

            foreach (var tool in catalog.Tools())
            {
                Assert.That(expected.ContainsKey(tool.Name), Is.True, $"unexpected tool name '{tool.Name}'");
                var row = expected[tool.Name];

                Assert.That(tool.Annotations?.ReadOnlyHint, Is.EqualTo(row.ReadOnlyHint), $"{tool.Name}.ReadOnlyHint");
                Assert.That(tool.Annotations?.DestructiveHint, Is.EqualTo(row.DestructiveHint), $"{tool.Name}.DestructiveHint");
                Assert.That(tool.Annotations?.IdempotentHint, Is.EqualTo(row.IdempotentHint), $"{tool.Name}.IdempotentHint");
                Assert.That(tool.Annotations?.OpenWorldHint, Is.EqualTo(row.OpenWorldHint), $"{tool.Name}.OpenWorldHint");
            }
        }
    }
}
