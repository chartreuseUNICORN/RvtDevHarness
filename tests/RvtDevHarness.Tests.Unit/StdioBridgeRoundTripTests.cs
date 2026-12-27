using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NUnit.Framework;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// Spawns the real <c>RvtDevHarness.Mcp stdio</c> process and drives it with a real MCP client over a
    /// real stdio transport. This is the only test that proves the bridge's SDK wiring end to end: that the
    /// raw handlers are reachable, that the tools are advertised even with no Revit in sight, that a call
    /// comes back as the not-active error - and, implicitly, that nothing but MCP framing reaches stdout,
    /// because any stray stdout write would break the client's JSON-RPC parse.
    /// <para>
    /// <c>--pid 999999</c> is deliberately a pid no Revit session can have, so the bridge can never find a
    /// session on the developer's machine and this test never touches a live Revit.
    /// </para>
    /// </summary>
    [TestFixture]
    public class StdioBridgeRoundTripTests
    {
        private static string? _bridgeDll;

        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            _bridgeDll = FindBridgeDll();
            if (_bridgeDll == null)
            {
                Assert.Ignore("RvtDevHarness.Mcp.dll was not found next to the test assembly or in the Mcp project's bin.");
            }
        }

        private static string? FindBridgeDll()
        {
            var testDir = Path.GetDirectoryName(typeof(StdioBridgeRoundTripTests).Assembly.Location)!;

            var beside = Path.Combine(testDir, "RvtDevHarness.Mcp.dll");
            if (File.Exists(beside))
            {
                return beside;
            }

            // tests\<proj>\bin\<cfg>\<tfm>  ->  repo root  ->  src\RvtDevHarness.Mcp\bin\<cfg>\net8.0
            var fallback = Path.GetFullPath(Path.Combine(
                testDir, "..", "..", "..", "..", "..",
                "src", "RvtDevHarness.Mcp", "bin", "Debug", "net8.0", "RvtDevHarness.Mcp.dll"));

            return File.Exists(fallback) ? fallback : null;
        }

        private static async Task<McpClient> ConnectAsync()
        {
            var transport = new StdioClientTransport(new StdioClientTransportOptions
            {
                Name = "rvtharness-stdio-bridge",
                Command = "dotnet",
                Arguments = new[] { _bridgeDll!, "stdio", "--pid", "999999" },
                WorkingDirectory = Path.GetDirectoryName(_bridgeDll!),
            });

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            return await McpClient.CreateAsync(transport, cancellationToken: cts.Token);
        }

        [Test]
        public async Task ListTools_OverStdioWithNoRevit_StillAdvertisesTheNineteenHarnessTools()
        {
            await using var client = await ConnectAsync();

            var tools = await client.ListToolsAsync();
            var names = tools.Select(t => t.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();

            Assert.That(names, Is.EqualTo(new[]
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
            }));
        }

        [Test]
        public async Task ListResources_OverStdioWithNoRevit_StillAdvertisesTheThreeHarnessResources()
        {
            await using var client = await ConnectAsync();

            var resources = await client.ListResourcesAsync();

            Assert.That(
                resources.Select(r => r.Uri).OrderBy(u => u, StringComparer.Ordinal),
                Is.EqualTo(new[] { "rvtharness://hotreload.json", "rvtharness://logs/shim", "rvtharness://skill" }));
        }

        [Test]
        public async Task CallTool_OverStdioWithNoRevit_IsAnErrorTellingTheUserToClickTheRibbonButton()
        {
            await using var client = await ConnectAsync();

            var result = await client.CallToolAsync("harness_status");

            Assert.That(result.IsError, Is.True);
            var text = string.Join("\n", result.Content.OfType<TextContentBlock>().Select(c => c.Text));
            Assert.That(text, Does.Contain("not active"));
            Assert.That(text, Does.Contain("MCP Server"));
        }

        [Test]
        public async Task ReadResource_OverStdioWithNoRevit_ExplainsThatTheServerIsNotActive()
        {
            await using var client = await ConnectAsync();

            var result = await client.ReadResourceAsync("rvtharness://skill");

            var text = result.Contents.OfType<TextResourceContents>().Single().Text;
            Assert.That(text, Does.Contain("not active"));
        }
    }
}
