using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using NUnit.Framework;
using RvtDevHarness.Cli;
using RvtDevHarness.Mcp;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// The one test that joins the two halves of the MCP feature: a real <see cref="BridgeCore"/> talking
    /// through the real <see cref="McpClientUpstream"/> transport to a real <see cref="ServeHost"/> running
    /// in-process on an OS-chosen loopback port.
    /// <para>
    /// <see cref="ServeHostIntegrationTests"/> proves the server's SDK wiring and
    /// <see cref="StdioBridgeRoundTripTests"/> proves the bridge's — but only with no server in sight, so
    /// nothing until now exercised the RELAY: the tool list coming from upstream rather than the static
    /// catalog, that the bridge's own repo is stripped/ignored and the server's own repo wins, the
    /// allow-list, and the drop-and-reconnect path against a transport that really dies. The locator is faked (there is no
    /// Revit here, and the session stamp is the wrong seam to fake) — everything downstream of it is real.
    /// </para>
    /// </summary>
    [TestFixture]
    public class BridgeRelayIntegrationTests
    {
        /// <summary>A locator under the test's control, standing in for "Revit is up on this port".</summary>
        private sealed class FixedLocator : ISessionLocator
        {
            public SessionLocation Next { get; set; } = SessionLocation.NotActive("fake: nothing active");

            public SessionLocation Locate(int? preferredPid) => Next;
        }

        /// <summary>The pid the fake locator reports; no real process is ever touched.</summary>
        private const int FakeRevitPid = 4242;

        /// <summary>A fake session token (WP-1.3c): the serve host requires it, the bridge reads it from the token file.</summary>
        private const string Token = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

        private string _tempDir = string.Empty;
        private string _serveRepo = string.Empty;
        private string _bridgeRepo = string.Empty;
        private string _skillText = string.Empty;
        private string? _originalBaseDirOverride;

        /// <summary>Every repo the serve host resolved for a tool call, in order. Guarded by itself.</summary>
        private readonly List<string?> _repoRequests = new List<string?>();

        private WebApplication? _app;
        private FixedLocator _locator = new FixedLocator();

        [SetUp]
        public void SetUp()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "RvtDevHarnessTests", Guid.NewGuid().ToString("N"));
            _serveRepo = Path.Combine(_tempDir, "serve-repo");
            _bridgeRepo = Path.Combine(_tempDir, "bridge-repo");
            Directory.CreateDirectory(_serveRepo);
            Directory.CreateDirectory(_bridgeRepo);

            _originalBaseDirOverride = SessionStamp.BaseDirOverride;
            SessionStamp.BaseDirOverride = _tempDir;

            var skillDir = Path.Combine(_serveRepo, ".claude", "skills", "rvtharness");
            Directory.CreateDirectory(skillDir);
            _skillText = "# rvtharness (fake skill for relay tests)";
            File.WriteAllText(Path.Combine(skillDir, "SKILL.md"), _skillText);

            lock (_repoRequests)
            {
                _repoRequests.Clear();
            }

            _locator = new FixedLocator();
        }

        [TearDown]
        public async Task TearDown()
        {
            await StopHostAsync();
            SessionStamp.BaseDirOverride = _originalBaseDirOverride;
            try
            {
                Directory.Delete(_tempDir, recursive: true);
            }
            catch (IOException)
            {
                // A leftover temp directory is not a test failure.
            }
        }

        // ---- host lifecycle ------------------------------------------------------------------------

        /// <summary>
        /// Starts the real serve host on a fresh OS-chosen port and returns it. An empty fake process list
        /// means "no Revit", so every harness verb answers exit code 2 without touching a pipe or a port.
        /// </summary>
        private async Task<int> StartHostAsync()
        {
            var runner = new CliToolRunner(
                repo =>
                {
                    lock (_repoRequests)
                    {
                        _repoRequests.Add(repo);
                    }

                    return new CliEnvironment(
                        new FakeProcessLister(),
                        new FakePipeProber(),
                        new FakeFileHasher(),
                        new FakeShimLocator(),
                        new StringWriter(),
                        new StringWriter(),
                        repo ?? _serveRepo);
                },
                _serveRepo,
                auditLog: null);

            var paths = new ResourcePaths(_serveRepo, _serveRepo);

            _app = ServeHost.Build(
                new ServeOptions { Port = 0, RevitPid = 0, Repo = _serveRepo }, runner, paths, Token, portOverride: 0);
            await _app.StartAsync();

            var addresses = _app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>();
            var port = new Uri(addresses!.Addresses.First()).Port;

            // What the shim publishes for a live session: the stamp advertising the MCP port (the bridge resolves
            // the pid from it) and the owner-only token file beside it. Both land in _tempDir (BaseDirOverride).
            new SessionStamp { Pid = FakeRevitPid, McpPort = port }.Save();
            WriteTokenFile(Token);
            return port;
        }

        private static void WriteTokenFile(string token) =>
            File.WriteAllText(
                Path.Combine(SessionStamp.SessionDir, SessionToken.FileNameFor(FakeRevitPid)), token, new UTF8Encoding(false));

        private async Task StopHostAsync()
        {
            var app = _app;
            _app = null;
            if (app == null)
            {
                return;
            }

            await app.StopAsync();
            await app.DisposeAsync();
        }

        /// <summary>A bridge wired to the REAL upstream factory, pointed at whatever the locator says.</summary>
        private BridgeCore BuildBridge()
        {
            return new BridgeCore(
                _locator,
                (port, ct) => McpClientUpstream.ConnectAsync(port, new FakeProcessLister { Pids = { FakeRevitPid } }, ct),
                new StaticCatalog(),
                _bridgeRepo,
                _ => { },
                FakeRevitPid);
        }

        private void PointAt(int port) => _locator.Next = SessionLocation.Active(FakeRevitPid, port);

        private List<string?> ObservedRepos()
        {
            lock (_repoRequests)
            {
                return new List<string?>(_repoRequests);
            }
        }

        private static string TextOf(CallToolResult result) =>
            string.Join("\n", result.Content.OfType<TextContentBlock>().Select(c => c.Text));

        // ---- relay ---------------------------------------------------------------------------------

        [Test]
        public async Task ListToolsAsync_WithALiveServer_ReturnsTheSixteenToolsFromUpstream()
        {
            PointAt(await StartHostAsync());
            await using var bridge = BuildBridge();

            var result = await bridge.ListToolsAsync();

            Assert.That(
                result.Tools.Select(t => t.Name).OrderBy(n => n, StringComparer.Ordinal),
                Is.EqualTo(new[]
                {
                    "harness_build",
                    "harness_config",
                    "harness_logs",
                    "harness_reload_core",
                    "harness_status",
                    "harness_test",
                    "revit_doc_close",
                    "revit_doc_list",
                    "revit_doc_open",
                    "revit_doc_recent",
                    "revit_doc_switch",
                    "revit_eval",
                    "revit_preview",
                    "revit_preview_clear",
                    "revit_query",
                    "revit_run",
                }));
        }

        [Test]
        public async Task CallToolAsync_HarnessStatus_ReachesTheHarnessWithTheServersRepoNotTheBridges()
        {
            PointAt(await StartHostAsync());
            await using var bridge = BuildBridge();

            var result = await bridge.CallToolAsync("harness_status", null);

            Assert.That(result.IsError, Is.True, TextOf(result));
            Assert.That(result.StructuredContent, Is.Not.Null, TextOf(result));
            Assert.That(
                result.StructuredContent!.Value.GetProperty("exitCode").GetInt32(),
                Is.EqualTo(ExitCodes.NoRevit),
                result.StructuredContent!.Value.ToString());

            // No tool accepts a `repo` argument any more, so the bridge's injected value is dropped by the
            // MCP SDK before it reaches HarnessTools; the CLI environment factory always falls back to the
            // serve host's own configured repo, _serveRepo - the bridge cannot steer this.
            Assert.That(ObservedRepos(), Is.EqualTo(new List<string?> { _serveRepo }));
        }

        [Test]
        public async Task CallToolAsync_WithANameOutsideTheCatalog_IsRefusedWithoutReachingTheHarness()
        {
            PointAt(await StartHostAsync());
            await using var bridge = BuildBridge();

            var result = await bridge.CallToolAsync("evil_tool", null);

            Assert.That(result.IsError, Is.True);
            Assert.That(TextOf(result), Does.Contain("unknown tool 'evil_tool'"));
            Assert.That(ObservedRepos(), Is.Empty, "An unknown name must never be executed upstream.");
        }

        [Test]
        public async Task ReadResourceAsync_Skill_RelaysTheServersFileContents()
        {
            PointAt(await StartHostAsync());
            await using var bridge = BuildBridge();

            var result = await bridge.ReadResourceAsync("rvtharness://skill");

            var text = result.Contents.OfType<TextResourceContents>().Single().Text;
            Assert.That(text, Is.EqualTo(_skillText));
        }

        // ---- failure and recovery ------------------------------------------------------------------

        [Test]
        public async Task CallToolAsync_AfterTheServerStopsAndComesBackOnANewPort_RecoversByItself()
        {
            PointAt(await StartHostAsync());
            await using var bridge = BuildBridge();

            Assert.That((await bridge.CallToolAsync("harness_status", null)).IsError, Is.True);
            Assert.That(ObservedRepos().Count, Is.EqualTo(1), "Precondition: the first call reached the harness.");

            // Revit closes / the ribbon button goes off: the host is gone and the locator knows nothing.
            await StopHostAsync();
            _locator.Next = SessionLocation.NotActive("fake: the server was stopped");

            var whileDown = await bridge.CallToolAsync("harness_status", null);

            Assert.That(whileDown.IsError, Is.True);
            Assert.That(TextOf(whileDown), Does.Contain("not active"));
            Assert.That(TextOf(whileDown), Does.Contain("MCP Server"));
            Assert.That(ObservedRepos().Count, Is.EqualTo(1), "Nothing may have executed while the server was down.");

            // The button goes back on and the server lands on a DIFFERENT port: the cached upstream is
            // stale in both pid-port terms and in transport terms, and the bridge must re-dial on its own.
            var newPort = await StartHostAsync();
            PointAt(newPort);

            var afterRestart = await bridge.CallToolAsync("harness_status", null);

            Assert.That(afterRestart.IsError, Is.True, TextOf(afterRestart));
            Assert.That(afterRestart.StructuredContent, Is.Not.Null, TextOf(afterRestart));
            Assert.That(
                afterRestart.StructuredContent!.Value.GetProperty("exitCode").GetInt32(),
                Is.EqualTo(ExitCodes.NoRevit));
            Assert.That(
                ObservedRepos(), Is.EqualTo(new List<string?> { _serveRepo, _serveRepo }),
                "The reconnected call must reach the harness with the server's own repo; the bridge cannot steer it.");
        }

        [Test]
        public async Task CallTool_Unauthorized_ThenTokenFileFixed_NextCallSucceeds()
        {
            PointAt(await StartHostAsync());

            // A well-formed token that is NOT the server's: the server answers 401 and nothing executes.
            const string otherToken = "fedcba9876543210fedcba9876543210fedcba9876543210fedcba9876543210";
            WriteTokenFile(otherToken);
            await using var bridge = BuildBridge();

            var rejected = await bridge.CallToolAsync("harness_status", null);

            Assert.That(rejected.IsError, Is.True);
            Assert.That(TextOf(rejected), Does.Contain("not active"));
            Assert.That(TextOf(rejected), Does.Not.Contain(Token).IgnoreCase);
            Assert.That(TextOf(rejected), Does.Not.Contain(otherToken).IgnoreCase);
            Assert.That(ObservedRepos(), Is.Empty, "An unauthenticated call must never reach the harness.");

            // The token file is fixed: the bridge re-reads it on the next connect, with no bridge restart.
            WriteTokenFile(Token);

            var relayed = await bridge.CallToolAsync("harness_status", null);

            Assert.That(relayed.StructuredContent, Is.Not.Null, TextOf(relayed));
            Assert.That(
                relayed.StructuredContent!.Value.GetProperty("exitCode").GetInt32(),
                Is.EqualTo(ExitCodes.NoRevit),
                "the relay reached the harness (exit 2 is the no-Revit answer, not a bridge error)");
            Assert.That(TextOf(relayed), Does.Not.Contain("not active"));
            Assert.That(ObservedRepos(), Is.EqualTo(new List<string?> { _serveRepo }));

            var tools = await bridge.ListToolsAsync();
            Assert.That(tools.Tools.Count, Is.EqualTo(16));
        }
    }
}
