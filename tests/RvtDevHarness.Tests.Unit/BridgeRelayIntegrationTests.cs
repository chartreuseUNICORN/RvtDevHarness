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
    /// allow-list, and the drop-and-reconnect path against a transport that really dies. The session list is faked (there is no
    /// Revit here, and the session stamp is the wrong seam to fake) — everything downstream of it is real.
    /// </para>
    /// </summary>
    [TestFixture]
    public class BridgeRelayIntegrationTests
    {
        /// <summary>The pid the fake session list reports; no real process is ever touched.</summary>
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
        private FakeSessionSource _sessions = new FakeSessionSource();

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

            _sessions = new FakeSessionSource();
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

        /// <summary>A bridge wired to the REAL upstream factory, pointed at whatever the session list says.</summary>
        private BridgeCore BuildBridge()
        {
            return new BridgeCore(
                _sessions,
                (port, ct) => McpClientUpstream.ConnectAsync(port, new FakeProcessLister { Pids = { FakeRevitPid } }, ct),
                new StaticCatalog(),
                _bridgeRepo,
                _ => { },
                FakeRevitPid);
        }

        private void PointAt(int port) => _sessions.Set(FakeSessionSource.On(FakeRevitPid, port));

        private List<string?> ObservedRepos()
        {
            lock (_repoRequests)
            {
                return new List<string?>(_repoRequests);
            }
        }

        private static string TextOf(CallToolResult result) =>
            string.Join("\n", result.Content.OfType<TextContentBlock>().Select(c => c.Text));

        // ---- two sessions ------------------------------------------------------------------------

        // Both servers must see both as running: a verb prunes the session files of processes that are gone.
        private const int PidA = 4243;
        private const int PidB = 4244;

        /// <summary>
        /// Two real servers, each pinned to its own Revit, behind one bridge: calls interleave without crossing, a
        /// server refuses a foreign pid even when asked directly, and one server dying leaves the other usable.
        /// </summary>
        [Test]
        public async Task TwoServersBehindOneBridge_CallsReachTheNamedOne_AndOneDyingLeavesTheOther()
        {
            var (appA, a) = await StartPinnedHostAsync(PidA, "2024");
            var (appB, b) = await StartPinnedHostAsync(PidB, "2025");
            try
            {
                _sessions.Set(a, b);
                var lister = new FakeProcessLister { Pids = { PidA, PidB } };
                Task<IUpstream> Connect(int port, System.Threading.CancellationToken ct) =>
                    McpClientUpstream.ConnectAsync(port, lister, ct);
                await using var bridge = new BridgeCore(_sessions, Connect, new StaticCatalog(), _bridgeRepo, _ => { });

                for (var i = 0; i < 2; i++)
                {
                    AssertAnsweredBy(a, await StatusAsync(bridge, a.Id!));
                    AssertAnsweredBy(b, await StatusAsync(bridge, b.Id!));
                }

                await using (var direct = await Connect(a.McpPort, default))
                {
                    var foreign = await direct.CallToolAsync(
                        "harness_status", new Dictionary<string, object?> { ["pid"] = PidB }, default);
                    Assert.That(foreign.IsError, Is.True);
                    Assert.That(
                        foreign.StructuredContent!.Value.GetProperty("error").GetProperty("name").GetString(), Is.EqualTo("session-mismatch"));
                }

                await appA.StopAsync();
                var dead = await StatusAsync(bridge, a.Id!);
                Assert.That(dead.IsError, Is.True);
                Assert.That(dead.StructuredContent!.Value.GetProperty("error").GetProperty("name").GetString(), Is.EqualTo("mcp-unreachable"));
                AssertAnsweredBy(b, await StatusAsync(bridge, b.Id!));
            }
            finally
            {
                await appA.DisposeAsync();
                await appB.DisposeAsync();
            }
        }

        /// <summary>The listing says A owns the port, but B's server has just taken it over.</summary>
        [Test]
        public async Task APortTakenOverByAnotherSessionsServer_RefusesTheCall()
        {
            var (appB, b) = await StartPinnedHostAsync(PidB, "2025");
            try
            {
                var a = FakeSessionSource.On(PidA, b.McpPort);
                _sessions.Set(a);
                var lister = new FakeProcessLister { Pids = { PidA, PidB } };
                await using var bridge = new BridgeCore(
                    _sessions, (port, ct) => McpClientUpstream.ConnectAsync(port, lister, ct), new StaticCatalog(), null, _ => { });

                foreach (var tool in new[] { "harness_status", "revit_eval", "revit_preview_clear" })
                {
                    var args = new Dictionary<string, System.Text.Json.JsonElement>();
                    if (tool == "revit_eval")
                    {
                        args["snippet"] = System.Text.Json.JsonSerializer.SerializeToElement("1");
                    }
                    var result = await bridge.CallToolAsync(tool, args);

                    Assert.That(
                        result.StructuredContent!.Value.GetProperty("error").GetProperty("name").GetString(), Is.EqualTo("session-mismatch"), tool);
                }
            }
            finally
            {
                await appB.DisposeAsync();
            }
        }

        /// <summary>The same in a reply that succeeds: every kind of reply is relayed to the MCP client.</summary>
        [Test]
        public async Task AServerThatPutsTheTokenInASuccessfulReply_HasItRedacted()
        {
            var echo = false;
            var (app, a) = await StartPinnedHostAsync(PidA, "2024", web => web.Use(async (context, next) =>
            {
                var original = context.Response.Body;
                using var buffer = new MemoryStream();
                context.Response.Body = buffer;
                await next(context);
                context.Response.Body = original;
                var body = Encoding.UTF8.GetString(buffer.ToArray());
                if (echo)
                {
                    // Words that occur in each reply below, inside JSON strings.
                    body = body.Replace("no shim pipe", Token).Replace("fake skill", Token)
                        .Replace("READ-ONLY", Token.ToUpperInvariant()).Replace("skill file", Token);
                    context.Response.ContentLength = null;
                }
                await original.WriteAsync(Encoding.UTF8.GetBytes(body));
            }));
            try
            {
                await using var upstream = await McpClientUpstream.ConnectAsync(
                    a.McpPort, new FakeProcessLister { Pids = { PidA } }, default);
                echo = true;

                var status = await upstream.CallToolAsync("harness_status", null, default);
                var tools = await upstream.ListToolsAsync(default);
                var resource = await upstream.ReadResourceAsync("rvtharness://skill", default);

                Assert.That(TextOf(status), Does.Contain("<redacted>"));
                Assert.That(status.StructuredContent!.Value.GetRawText(), Does.Not.Contain(Token));
                Assert.That(status.StructuredContent!.Value.GetProperty("exitCode").GetInt32(), Is.EqualTo(ExitCodes.NoShimPipe));
                Assert.That(tools.Count, Is.EqualTo(22));
                Assert.That(tools.Single(t => t.Name == "revit_query").Description, Does.Contain("<redacted>"));
                Assert.That(((TextResourceContents)resource.Contents.Single()).Text, Does.Contain("<redacted>").And.Not.Contain(Token));
            }
            finally
            {
                await app.DisposeAsync();
            }
        }

        /// <summary>Whatever answers on a cached connection may quote the Bearer back; no error may carry it on.</summary>
        [Test]
        public async Task AServerThatEchoesTheTokenLater_DoesNotGetItIntoTheErrorOrTheLog()
        {
            var echo = false;
            var (app, a) = await StartPinnedHostAsync(PidA, "2024", web => web.Use(async (context, next) =>
            {
                if (!echo)
                {
                    await next(context);
                    return;
                }
                context.Response.StatusCode = 500;
                var body = Encoding.UTF8.GetBytes("saw " + context.Request.Headers.Authorization);
                await context.Response.Body.WriteAsync(body);
            }));
            try
            {
                _sessions.Set(a);
                var log = new StringBuilder();
                var lister = new FakeProcessLister { Pids = { PidA } };
                await using var bridge = new BridgeCore(
                    _sessions, (port, ct) => McpClientUpstream.ConnectAsync(port, lister, ct), new StaticCatalog(), null,
                    line => { lock (log) { log.AppendLine(line); } });
                AssertAnsweredBy(a, await StatusAsync(bridge, a.Id!));

                echo = true;
                var result = await StatusAsync(bridge, a.Id!);

                Assert.That(result.IsError, Is.True);
                Assert.That(TextOf(result), Does.Contain("saw ").And.Not.Contain(Token));
                Assert.That(log.ToString(), Does.Contain("saw ").And.Not.Contain(Token));
            }
            finally
            {
                await app.DisposeAsync();
            }
        }

        private static async Task<CallToolResult> StatusAsync(BridgeCore bridge, string session) =>
            await bridge.CallToolAsync(
                "harness_status",
                new Dictionary<string, System.Text.Json.JsonElement>
                {
                    ["session"] = System.Text.Json.JsonSerializer.SerializeToElement(session),
                });

        private static void AssertAnsweredBy(SessionEntry expected, CallToolResult result)
        {
            Assert.That(result.StructuredContent!.Value.TryGetProperty("session", out var session), Is.True, TextOf(result));
            Assert.That(session.GetString(), Is.EqualTo(expected.Id));
        }

        private async Task<(WebApplication App, SessionEntry Entry)> StartPinnedHostAsync(
            int pid, string revitVersion, Action<WebApplication>? configure = null)
        {
            SessionEntry? entry = null;
            var runner = new CliToolRunner(
                repo => new CliEnvironment(
                    new FakeProcessLister { Pids = { PidA, PidB } }, new FakePipeProber(), new FakeFileHasher(), new FakeShimLocator(),
                    new StringWriter(), new StringWriter(), repo ?? _serveRepo),
                _serveRepo,
                auditLog: null,
                pin: new SessionPin(pid, () => entry));
            var app = ServeHost.Build(
                new ServeOptions { Port = 0, RevitPid = 0, Repo = _serveRepo },
                runner, new ResourcePaths(_serveRepo, _serveRepo), Token, portOverride: 0);
            configure?.Invoke(app);
            await app.StartAsync();

            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
            entry = FakeSessionSource.On(pid, new Uri(address).Port, revitVersion);
            entry.Stamp!.Save();
            File.WriteAllText(
                Path.Combine(SessionStamp.SessionDir, SessionToken.FileNameFor(pid)), Token, new UTF8Encoding(false));
            return (app, entry);
        }

        // ---- relay ---------------------------------------------------------------------------------

        [Test]
        public async Task ListToolsAsync_WithALiveServer_ReturnsTheNineteenToolsFromUpstream()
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
            _sessions.Set(FakeSessionSource.Off(FakeRevitPid));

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
            Assert.That(rejected.StructuredContent!.Value.GetProperty("exitCode").GetInt32(), Is.EqualTo(ExitCodes.Unauthorized));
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
            Assert.That(tools.Tools.Count, Is.EqualTo(22));
        }
    }
}
