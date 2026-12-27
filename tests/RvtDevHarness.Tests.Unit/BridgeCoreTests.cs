using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ModelContextProtocol.Protocol;
using NUnit.Framework;
using RvtDevHarness.Cli;
using RvtDevHarness.Mcp;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// The stdio bridge's relay behaviour with every seam faked: where it connects, what it does when the
    /// Revit-owned server is absent or dies mid-session, which tool names it is willing to forward, and the
    /// one argument it fills in on the client's behalf.
    /// </summary>
    [TestFixture]
    public class BridgeCoreTests
    {
        private const string Repo = @"C:\repo";

        // ---- fakes -------------------------------------------------------------------------------

        private sealed class FakeUpstream : IUpstream
        {
            public int Port { get; set; }
            public bool Disposed { get; private set; }
            public int CallToolInvocations { get; private set; }
            public string? LastToolName { get; private set; }
            public IReadOnlyDictionary<string, object?>? LastArgs { get; private set; }
            public Exception? ThrowOnCall { get; set; }
            public Task? DisposeBlocker { get; set; }
            public CallToolResult? Answer { get; set; }
            public string[] Declared { get; set; } = Array.Empty<string>();
            public List<string> ToolNames { get; } = new List<string> { "harness_status", "revit_query" };

            public Task<IList<Tool>> ListToolsAsync(CancellationToken cancellationToken)
            {
                IList<Tool> tools = ToolNames
                    .Select(n => new Tool { Name = n, Description = "fake", InputSchema = Schema(Declared) })
                    .ToList();
                return Task.FromResult(tools);
            }

            public Task<CallToolResult> CallToolAsync(
                string name, IReadOnlyDictionary<string, object?>? args, CancellationToken cancellationToken)
            {
                CallToolInvocations++;
                LastToolName = name;
                LastArgs = args;

                if (ThrowOnCall != null)
                {
                    throw ThrowOnCall;
                }

                return Task.FromResult(Answer ?? new CallToolResult
                {
                    Content = new List<ContentBlock> { new TextContentBlock { Text = "fake ok" } },
                    IsError = false,
                });
            }

            public Task<IList<Resource>> ListResourcesAsync(CancellationToken cancellationToken)
            {
                IList<Resource> resources = new List<Resource>
                {
                    new Resource { Uri = "rvtharness://fake", Name = "fake" },
                };
                return Task.FromResult(resources);
            }

            public Task<ReadResourceResult> ReadResourceAsync(string uri, CancellationToken cancellationToken)
            {
                return Task.FromResult(new ReadResourceResult
                {
                    Contents = new List<ResourceContents>
                    {
                        new TextResourceContents { Uri = uri, MimeType = "text/plain", Text = "fake body" },
                    },
                });
            }

            public ValueTask DisposeAsync()
            {
                Disposed = true;
                return DisposeBlocker == null ? default : new ValueTask(DisposeBlocker);
            }
        }

        private static JsonElement Schema(string[] properties) => JsonSerializer.SerializeToElement(
            new Dictionary<string, object?> { ["type"] = "object", ["properties"] = properties.ToDictionary(p => p, _ => new object()) });

        private sealed class Harness
        {
            public FakeSessionSource Sessions { get; } = new FakeSessionSource();
            public StaticCatalog Catalog { get; } = new StaticCatalog();
            public List<FakeUpstream> Connected { get; } = new List<FakeUpstream>();
            public List<int> ConnectPorts { get; } = new List<int>();
            public List<string> Log { get; } = new List<string>();
            public Exception? ThrowOnConnect { get; set; }

            public BridgeCore Build(string? defaultRepo = Repo, int? pinnedPid = null)
            {
                return new BridgeCore(
                    Sessions,
                    (port, ct) =>
                    {
                        ConnectPorts.Add(port);
                        if (ThrowOnConnect != null)
                        {
                            throw ThrowOnConnect;
                        }
                        var upstream = new FakeUpstream { Port = port };
                        Connected.Add(upstream);
                        return Task.FromResult<IUpstream>(upstream);
                    },
                    Catalog,
                    defaultRepo,
                    Log.Add,
                    pinnedPid);
            }
        }

        private static string TextOf(CallToolResult result)
        {
            return string.Join("\n", result.Content.OfType<TextContentBlock>().Select(c => c.Text));
        }

        private static JsonElement Structured(CallToolResult result, string key) =>
            result.StructuredContent!.Value.GetProperty(key);

        private static Dictionary<string, JsonElement> Args(string key, object value) =>
            new Dictionary<string, JsonElement> { [key] = JsonSerializer.SerializeToElement(value) };

        // ---- not active --------------------------------------------------------------------------

        [Test]
        public async Task ListToolsAsync_WhenNoServerIsActive_ReturnsTheStaticCatalog()
        {
            var harness = new Harness();
            await using var bridge = harness.Build();

            var result = await bridge.ListToolsAsync();

            Assert.That(
                result.Tools.Select(t => t.Name).OrderBy(n => n, StringComparer.Ordinal),
                Is.EqualTo(harness.Catalog.Tools().Select(t => t.Name).OrderBy(n => n, StringComparer.Ordinal)));
            Assert.That(harness.ConnectPorts, Is.Empty);
        }

        [Test]
        public async Task ListResourcesAsync_WhenNoServerIsActive_ReturnsTheStaticResources()
        {
            var harness = new Harness();
            await using var bridge = harness.Build();

            var result = await bridge.ListResourcesAsync();

            Assert.That(
                result.Resources.Select(r => r.Uri).OrderBy(u => u, StringComparer.Ordinal),
                Is.EqualTo(harness.Catalog.Resources().Select(r => r.Uri).OrderBy(u => u, StringComparer.Ordinal)));
        }

        [Test]
        public async Task CallToolAsync_WhenNoServerIsActive_IsAnErrorNamingTheRibbonButton()
        {
            var harness = new Harness();
            harness.Sessions.Set(FakeSessionSource.Off(100));
            await using var bridge = harness.Build();

            var result = await bridge.CallToolAsync("harness_status", null);

            Assert.That(result.IsError, Is.True);
            Assert.That(TextOf(result), Does.Contain("not active"));
            Assert.That(TextOf(result), Does.Contain("MCP Server"));
            Assert.That(Structured(result, "error").GetProperty("name").GetString(), Is.EqualTo("mcp-off"));
            Assert.That(harness.ConnectPorts, Is.Empty);
        }

        [Test]
        public async Task ReadResourceAsync_WhenNoServerIsActive_ReturnsTheExplanationAsText()
        {
            var harness = new Harness();
            await using var bridge = harness.Build();

            var result = await bridge.ReadResourceAsync("rvtharness://skill");

            var text = result.Contents.OfType<TextResourceContents>().Single();
            Assert.That(text.Uri, Is.EqualTo("rvtharness://skill"));
            Assert.That(text.Text, Does.Contain("not active"));
        }

        // ---- active ------------------------------------------------------------------------------

        [Test]
        public async Task ListToolsAsync_WhenTheServerIsActive_ReturnsTheUpstreamTools()
        {
            var harness = new Harness();
            harness.Sessions.Set(FakeSessionSource.On(100, 7500));
            await using var bridge = harness.Build();

            var result = await bridge.ListToolsAsync();

            Assert.That(result.Tools.Select(t => t.Name), Is.EqualTo(new[] { "harness_status", "revit_query" }));
            Assert.That(harness.ConnectPorts, Is.EqualTo(new[] { 7500 }));
        }

        [Test]
        public async Task ListResourcesAsync_WhenTheServerIsActive_ReturnsTheUpstreamResources()
        {
            var harness = new Harness();
            harness.Sessions.Set(FakeSessionSource.On(100, 7500));
            await using var bridge = harness.Build();

            var result = await bridge.ListResourcesAsync();

            Assert.That(result.Resources.Select(r => r.Uri), Is.EqualTo(new[] { "rvtharness://fake" }));
        }

        [Test]
        public async Task ReadResourceAsync_WhenTheServerIsActive_ReturnsTheUpstreamBody()
        {
            var harness = new Harness();
            harness.Sessions.Set(FakeSessionSource.On(100, 7500));
            await using var bridge = harness.Build();

            var result = await bridge.ReadResourceAsync("rvtharness://skill");

            Assert.That(result.Contents.OfType<TextResourceContents>().Single().Text, Is.EqualTo("fake body"));
        }

        [Test]
        public async Task CallToolAsync_WithNoRepoArgument_InjectsTheBridgeDefaultRepo()
        {
            var harness = new Harness();
            harness.Sessions.Set(FakeSessionSource.On(100, 7500));
            await using var bridge = harness.Build();

            var result = await bridge.CallToolAsync("harness_status", new Dictionary<string, JsonElement>());

            Assert.That(result.IsError, Is.False);
            var upstream = harness.Connected.Single();
            Assert.That(upstream.LastToolName, Is.EqualTo("harness_status"));
            Assert.That(upstream.LastArgs, Is.Not.Null);
            Assert.That(((JsonElement)upstream.LastArgs!["repo"]!).GetString(), Is.EqualTo(Repo));
        }

        [Test]
        public async Task CallToolAsync_WithAnExplicitRepoArgument_OverwritesItWithTheBridgeDefault()
        {
            var harness = new Harness();
            harness.Sessions.Set(FakeSessionSource.On(100, 7500));
            await using var bridge = harness.Build();

            var args = new Dictionary<string, JsonElement>
            {
                ["repo"] = JsonSerializer.SerializeToElement(@"D:\other"),
            };

            await bridge.CallToolAsync("harness_status", args);

            var upstream = harness.Connected.Single();
            Assert.That(((JsonElement)upstream.LastArgs!["repo"]!).GetString(), Is.EqualTo(Repo));
        }

        [Test]
        public async Task CallToolAsync_WithNoDefaultRepoConfigured_AddsOnlyTheChosenSession()
        {
            var harness = new Harness();
            harness.Sessions.Set(FakeSessionSource.On(100, 7500));
            await using var bridge = harness.Build(defaultRepo: null);

            await bridge.CallToolAsync("revit_query", new Dictionary<string, JsonElement>
            {
                ["snippet"] = JsonSerializer.SerializeToElement("doc.Title"),
            });

            var upstream = harness.Connected.Single();
            Assert.That(upstream.LastArgs!.Keys, Is.EquivalentTo(new[] { "snippet", "session", "pid" }));
        }

        [Test]
        public async Task CallToolAsync_WithNoDefaultRepoConfigured_StripsAnyClientSuppliedRepoArgument()
        {
            var harness = new Harness();
            harness.Sessions.Set(FakeSessionSource.On(100, 7500));
            await using var bridge = harness.Build(defaultRepo: null);

            await bridge.CallToolAsync("revit_query", new Dictionary<string, JsonElement>
            {
                ["repo"] = JsonSerializer.SerializeToElement(@"D:\other"),
                ["snippet"] = JsonSerializer.SerializeToElement("doc.Title"),
            });

            var upstream = harness.Connected.Single();
            Assert.That(upstream.LastArgs!.Keys, Is.EquivalentTo(new[] { "snippet", "session", "pid" }));
        }

        [Test]
        public async Task CallToolAsync_WithAnUnknownToolName_IsAnErrorAndIsNeverForwarded()
        {
            var harness = new Harness();
            harness.Sessions.Set(FakeSessionSource.On(100, 7500));
            await using var bridge = harness.Build();

            var result = await bridge.CallToolAsync("rm_rf_slash", new Dictionary<string, JsonElement>());

            Assert.That(result.IsError, Is.True);
            Assert.That(TextOf(result), Does.Contain("unknown tool"));
            Assert.That(harness.Connected.Single().CallToolInvocations, Is.Zero);
        }

        [Test]
        public async Task CallToolAsync_WithAToolOnlyTheUpstreamAdvertises_IsForwarded()
        {
            var harness = new Harness();
            harness.Sessions.Set(FakeSessionSource.On(100, 7500));
            await using var bridge = harness.Build();

            // Establish the connection, then teach the fake upstream a tool the compiled-in catalog lacks.
            await bridge.ListToolsAsync();
            harness.Connected.Single().ToolNames.Add("future_tool");

            var result = await bridge.CallToolAsync("future_tool", new Dictionary<string, JsonElement>());

            Assert.That(result.IsError, Is.False);
            Assert.That(harness.Connected.Single().LastToolName, Is.EqualTo("future_tool"));
        }

        // ---- connection lifecycle -----------------------------------------------------------------

        [Test]
        public async Task CallToolAsync_WhenTheUpstreamThrows_IsAnErrorAndDropsTheConnection()
        {
            var harness = new Harness();
            harness.Sessions.Set(FakeSessionSource.On(100, 7500));
            await using var bridge = harness.Build();

            await bridge.ListToolsAsync();
            var first = harness.Connected.Single();
            first.ThrowOnCall = new System.Net.Http.HttpRequestException("connection refused");

            var result = await bridge.CallToolAsync("harness_status", new Dictionary<string, JsonElement>());

            Assert.That(result.IsError, Is.True);
            Assert.That(TextOf(result), Does.Contain("not active"));
            Assert.That(TextOf(result), Does.Contain("connection refused"));
            Assert.That(first.Disposed, Is.True);
        }

        [Test]
        public async Task CallToolAsync_AfterAnUpstreamFailure_ReconnectsOnTheNextCall()
        {
            var harness = new Harness();
            harness.Sessions.Set(FakeSessionSource.On(100, 7500));
            await using var bridge = harness.Build();

            await bridge.ListToolsAsync();
            harness.Connected.Single().ThrowOnCall = new System.Net.Http.HttpRequestException("boom");
            await bridge.CallToolAsync("harness_status", new Dictionary<string, JsonElement>());

            var result = await bridge.CallToolAsync("harness_status", new Dictionary<string, JsonElement>());

            Assert.That(result.IsError, Is.False);
            Assert.That(harness.ConnectPorts, Is.EqualTo(new[] { 7500, 7500 }));
            Assert.That(harness.Connected.Count, Is.EqualTo(2));
        }

        [Test]
        public async Task ListToolsAsync_WhenTheSessionMovesToANewPort_ReconnectsThere()
        {
            var harness = new Harness();
            harness.Sessions.Set(FakeSessionSource.On(100, 7500));
            await using var bridge = harness.Build();

            await bridge.ListToolsAsync();
            harness.Sessions.Set(FakeSessionSource.On(200, 7600));

            await bridge.ListToolsAsync();

            Assert.That(harness.ConnectPorts, Is.EqualTo(new[] { 7500, 7600 }));
            Assert.That(harness.Connected[0].Disposed, Is.True);
            Assert.That(harness.Connected[1].Disposed, Is.False);
        }

        [Test]
        public async Task ListToolsAsync_WhenTheSessionDisappears_DropsTheConnectionAndFallsBackToTheCatalog()
        {
            var harness = new Harness();
            harness.Sessions.Set(FakeSessionSource.On(100, 7500));
            await using var bridge = harness.Build();

            await bridge.ListToolsAsync();
            harness.Sessions.Set();

            var result = await bridge.ListToolsAsync();

            Assert.That(harness.Connected.Single().Disposed, Is.True);
            Assert.That(result.Tools.Count, Is.EqualTo(harness.Catalog.Tools().Count));
        }

        [Test]
        public async Task ListToolsAsync_WhenAnActiveSessionStaysPut_ReusesTheOneConnection()
        {
            var harness = new Harness();
            harness.Sessions.Set(FakeSessionSource.On(100, 7500));
            await using var bridge = harness.Build();

            await bridge.ListToolsAsync();
            await bridge.ListToolsAsync();
            await bridge.ListToolsAsync();

            Assert.That(harness.ConnectPorts, Is.EqualTo(new[] { 7500 }));
        }

        [Test]
        public async Task CallToolAsync_WhenConnectingThrows_IsAnErrorAndTheNextCallRetries()
        {
            var harness = new Harness();
            harness.Sessions.Set(FakeSessionSource.On(100, 7500));
            harness.ThrowOnConnect = new System.Net.Http.HttpRequestException("no listener");
            await using var bridge = harness.Build();

            var first = await bridge.CallToolAsync("harness_status", new Dictionary<string, JsonElement>());
            harness.ThrowOnConnect = null;
            var second = await bridge.CallToolAsync("harness_status", new Dictionary<string, JsonElement>());

            Assert.That(first.IsError, Is.True);
            Assert.That(TextOf(first), Does.Contain("no listener"));
            Assert.That(second.IsError, Is.False);
            Assert.That(harness.ConnectPorts, Is.EqualTo(new[] { 7500, 7500 }));
        }

        [Test]
        public async Task DisposeAsync_WithALiveConnection_DisposesTheUpstream()
        {
            var harness = new Harness();
            harness.Sessions.Set(FakeSessionSource.On(100, 7500));
            var bridge = harness.Build();

            await bridge.ListToolsAsync();
            await bridge.DisposeAsync();

            Assert.That(harness.Connected.Single().Disposed, Is.True);
        }

        [Test]
        public async Task CallToolAsync_WithAnEmptyName_IsAnErrorWithoutConnecting()
        {
            var harness = new Harness();
            harness.Sessions.Set(FakeSessionSource.On(100, 7500));
            await using var bridge = harness.Build();

            var result = await bridge.CallToolAsync(string.Empty, null);

            Assert.That(result.IsError, Is.True);
            Assert.That(harness.ConnectPorts, Is.Empty);
        }

        // ---- several sessions ---------------------------------------------------------------------

        private static readonly SessionEntry A = FakeSessionSource.On(100, 7500);
        private static readonly SessionEntry B = FakeSessionSource.On(200, 7600, "2025");

        [Test]
        public async Task HarnessSessions_WithNoneOneOrSeveral_IsAnsweredWithoutConnecting()
        {
            var harness = new Harness();
            await using var bridge = harness.Build();

            foreach (var entries in new[] { new SessionEntry[0], new[] { A }, new[] { A, B } })
            {
                harness.Sessions.Set(entries);
                var result = await bridge.CallToolAsync("harness_sessions", null);

                Assert.That(result.IsError, Is.False);
                Assert.That(Structured(result, "exitCode").GetInt32(), Is.Zero);
                Assert.That(
                    Structured(result, "sessions").EnumerateArray().Select(e => e.GetProperty("session").GetString()),
                    Is.EqualTo(entries.Select(e => e.Id)));
            }
            Assert.That(harness.ConnectPorts, Is.Empty);
        }

        [Test]
        public async Task HarnessSessions_HidesTheWindowTitleOfASessionWithMcpOff()
        {
            var harness = new Harness();
            harness.Sessions.Set(FakeSessionSource.Off(100, title: "Secret.rvt"), FakeSessionSource.On(200, 7600, title: "Open.rvt"));
            await using var bridge = harness.Build();

            var result = await bridge.CallToolAsync("harness_sessions", null);

            Assert.That(result.StructuredContent!.Value.GetRawText() + TextOf(result), Does.Not.Contain("Secret"));
            Assert.That(TextOf(result), Does.Contain("Open.rvt"));
        }

        [Test]
        public async Task CallToolAsync_SeveralSessionsAndNoneNamed_RefusesWithTheDirectoryAndRunsNothing()
        {
            var harness = new Harness();
            harness.Sessions.Set(A, B);
            await using var bridge = harness.Build();

            var result = await bridge.CallToolAsync("revit_query", Args("snippet", "1"));

            Assert.That(result.IsError, Is.True);
            Assert.That(Structured(result, "exitCode").GetInt32(), Is.EqualTo(7));
            Assert.That(Structured(result, "error").GetProperty("name").GetString(), Is.EqualTo("ambiguous-session"));
            Assert.That(Structured(result, "sessions").GetArrayLength(), Is.EqualTo(2));
            Assert.That(TextOf(result), Does.Contain(A.Id).And.Contain(B.Id));
            Assert.That(harness.ConnectPorts, Is.Empty);
        }

        [Test]
        public async Task CallToolAsync_NamedSessionsInterleaved_EachReachItsOwnServerOverItsOwnConnection()
        {
            var harness = new Harness();
            harness.Sessions.Set(A, B);
            await using var bridge = harness.Build();

            await bridge.CallToolAsync("revit_query", Args("session", A.Id!));
            await bridge.CallToolAsync("revit_query", Args("session", B.Id!));
            await bridge.CallToolAsync("revit_query", Args("session", A.Id!));
            await bridge.CallToolAsync("revit_query", Args("session", B.Id!));

            Assert.That(harness.ConnectPorts, Is.EqualTo(new[] { 7500, 7600 }));
            Assert.That(harness.Connected.Select(u => u.CallToolInvocations), Is.EqualTo(new[] { 2, 2 }));
            Assert.That(harness.Connected.Any(u => u.Disposed), Is.False);
        }

        [Test]
        public async Task CallToolAsync_OneSessionFails_LeavesTheOtherConnectionAlone()
        {
            var harness = new Harness();
            harness.Sessions.Set(A, B);
            await using var bridge = harness.Build();
            await bridge.CallToolAsync("revit_query", Args("session", A.Id!));
            await bridge.CallToolAsync("revit_query", Args("session", B.Id!));
            harness.Connected[0].ThrowOnCall = new System.Net.Http.HttpRequestException("boom");

            var failed = await bridge.CallToolAsync("revit_query", Args("session", A.Id!));
            var other = await bridge.CallToolAsync("revit_query", Args("session", B.Id!));

            Assert.That(Structured(failed, "error").GetProperty("name").GetString(), Is.EqualTo("mcp-unreachable"));
            Assert.That(other.IsError, Is.False);
            Assert.That(harness.Connected.Select(u => u.Disposed), Is.EqualTo(new[] { true, false }));
        }

        [Test]
        public async Task CallToolAsync_WhileOneSessionIsStillConnecting_AnotherSessionAnswers()
        {
            var hang = new TaskCompletionSource<IUpstream>();
            var sessions = new FakeSessionSource();
            sessions.Set(A, B);
            await using var bridge = new BridgeCore(
                sessions,
                (port, ct) => port == 7500 ? hang.Task : Task.FromResult<IUpstream>(new FakeUpstream { Port = port }),
                new StaticCatalog(), Repo, _ => { });

            var stuck = bridge.CallToolAsync("revit_query", Args("session", A.Id!));
            var other = await bridge.CallToolAsync("revit_query", Args("session", B.Id!)).WaitAsync(TimeSpan.FromSeconds(10));

            Assert.That(other.IsError, Is.False);
            Assert.That(stuck.IsCompleted, Is.False);
            hang.SetResult(new FakeUpstream());
            Assert.That((await stuck).IsError, Is.False);
        }

        [Test]
        public async Task CallToolAsync_AfterAnotherSessionWasUsed_AWriteMustNameTheOneThatIsLeft()
        {
            var harness = new Harness();
            harness.Sessions.Set(A);
            await using var bridge = harness.Build();
            await bridge.CallToolAsync("revit_eval", Args("snippet", "x"));

            harness.Sessions.Set(B);
            var write = await bridge.CallToolAsync("revit_eval", Args("snippet", "x"));
            var again = await bridge.CallToolAsync("revit_eval", Args("snippet", "x"));
            var read = await bridge.CallToolAsync("revit_query", Args("snippet", "x"));
            var named = await bridge.CallToolAsync("revit_eval", Args("session", B.Id!));

            Assert.That(Structured(write, "error").GetProperty("name").GetString(), Is.EqualTo("session-changed"));
            Assert.That(Structured(again, "error").GetProperty("name").GetString(), Is.EqualTo("session-changed"), "one refusal must not clear it");
            Assert.That(read.IsError, Is.False);
            Assert.That(named.IsError, Is.False);
        }

        [Test]
        public async Task CallToolAsync_AStampThatCannotBeReadRightNow_DoesNotCutThatSessionsConnection()
        {
            var harness = new Harness();
            harness.Sessions.Set(A, B);
            await using var bridge = harness.Build();
            await bridge.CallToolAsync("revit_query", Args("session", A.Id!));

            harness.Sessions.Set(new SessionEntry(100, null, null, "the session file could not be read"), B);
            await bridge.CallToolAsync("revit_query", Args("session", B.Id!));

            Assert.That(harness.Connected[0].Disposed, Is.False);
        }

        [Test]
        public async Task CallToolAsync_AToolThatDoesNotTouchRevit_NeedsNoSession()
        {
            var harness = new Harness();
            harness.Sessions.Set(A, B);
            await using var bridge = harness.Build();

            var result = await bridge.CallToolAsync("harness_build", null);

            Assert.That(result.IsError, Is.False);
            Assert.That(harness.ConnectPorts, Is.EqualTo(new[] { 7500 }));
        }

        [TestCase("session", 5)]
        [TestCase("pid", 100)]
        [TestCase("revitVersion", "2024")]
        public async Task CallToolAsync_ASelectorOfTheWrongTypeOrFromBeforeSessionIds_IsRefusedNotIgnored(string key, object value)
        {
            var harness = new Harness();
            harness.Sessions.Set(A);
            await using var bridge = harness.Build();

            var result = await bridge.CallToolAsync("revit_query", Args(key, value));

            Assert.That(Structured(result, "error").GetProperty("name").GetString(), Is.EqualTo("bad-arguments"));
            Assert.That(harness.ConnectPorts, Is.Empty);
        }

        [Test]
        public async Task CallToolAsync_ALongAnswerTheBridgeGave_IsReadWithoutAServer()
        {
            var harness = new Harness();
            await using var bridge = harness.Build();
            var id = ResultStore.Shared.Add("0123456789");

            var result = await bridge.CallToolAsync("harness_result", new Dictionary<string, JsonElement>
            {
                ["result_id"] = JsonSerializer.SerializeToElement(id),
                ["offset"] = JsonSerializer.SerializeToElement(4),
            });

            Assert.That(Structured(result, "output").GetString(), Is.EqualTo("456789"));
            Assert.That(harness.ConnectPorts, Is.Empty);
        }

        [Test]
        public async Task CallToolAsync_TheRestOfALongResult_IsReadFromTheServerThatHoldsIt()
        {
            var harness = new Harness();
            harness.Sessions.Set(A, B);
            await using var bridge = harness.Build();
            await bridge.CallToolAsync("revit_query", Args("session", B.Id!));
            harness.Connected.Single().Answer = new CallToolResult { StructuredContent = JsonSerializer.SerializeToElement(new { result_id = "held-by-b" }) };
            await bridge.CallToolAsync("revit_query", Args("session", B.Id!));

            await bridge.CallToolAsync("harness_result", Args("result_id", "held-by-b"));

            Assert.That(harness.ConnectPorts, Has.Count.EqualTo(1));
            Assert.That(harness.Connected.Single().LastToolName, Is.EqualTo("harness_result"));
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task CallToolAsync_OnWarning_IsRefusedByAServerThatWouldIgnoreIt(bool known)
        {
            var harness = new Harness();
            harness.Sessions.Set(A);
            await using var bridge = harness.Build();
            await bridge.CallToolAsync("revit_query", Args("snippet", "1"));
            var server = harness.Connected.Single();
            server.ToolNames.Add("revit_eval");
            server.Declared = known ? new[] { "on_warning" } : new[] { "snippet" };

            var result = await bridge.CallToolAsync("revit_eval", Args("on_warning", "rollback"));

            Assert.That(result.IsError, Is.EqualTo(!known));
            Assert.That(server.LastToolName, Is.EqualTo(known ? "revit_eval" : "revit_query"));
        }

        [Test]
        public async Task CallToolAsync_ForwardsTheChosenSession_SoATakenOverPortIsRefused()
        {
            var harness = new Harness();
            harness.Sessions.Set(A);
            await using var bridge = harness.Build();

            await bridge.CallToolAsync("revit_query", Args("snippet", "1"));

            var sent = harness.Connected.Single().LastArgs!;
            Assert.That(((JsonElement)sent["session"]!).GetString(), Is.EqualTo(A.Id));
            Assert.That(((JsonElement)sent["pid"]!).GetInt32(), Is.EqualTo(100));
        }

        [TestCase("Session")]
        [TestCase("session_id")]
        [TestCase("PID")]
        [TestCase("revit_version")]
        [TestCase("sesion")]
        [TestCase("session ")]
        [TestCase("mcpPort")]
        [TestCase("target")]
        public async Task CallToolAsync_AMisspelledSelector_IsRefusedNotDropped(string key)
        {
            var harness = new Harness();
            harness.Sessions.Set(A);
            await using var bridge = harness.Build();

            var result = await bridge.CallToolAsync("revit_eval", Args(key, "2024-1-dead"));

            Assert.That(Structured(result, "error").GetProperty("name").GetString(), Is.EqualTo("bad-arguments"));
            Assert.That(harness.ConnectPorts, Is.Empty);
        }

        [Test]
        public async Task CallToolAsync_AMisspelledSelectorOnAToolOnlyTheServerKnows_IsRefusedToo()
        {
            var harness = new Harness();
            harness.Sessions.Set(A);
            await using var bridge = harness.Build();

            var result = await bridge.CallToolAsync("revit_future_tool", Args("Session", "2024-1-dead"));

            Assert.That(TextOf(result), Does.Contain("did you mean 'session'"));
            Assert.That(harness.ConnectPorts, Is.Empty);
        }

        [Test]
        public async Task CallToolAsync_ASessionThatClosesWhileConnecting_DoesNotKeepOrUseTheConnection()
        {
            var hang = new TaskCompletionSource<IUpstream>();
            var late = new FakeUpstream();
            var sessions = new FakeSessionSource();
            sessions.Set(A);
            await using var bridge = new BridgeCore(sessions, (port, ct) => hang.Task, new StaticCatalog(), Repo, _ => { });

            var stuck = bridge.CallToolAsync("revit_eval", Args("session", A.Id!));
            sessions.Set();
            await bridge.CallToolAsync("harness_sessions", null);
            hang.SetResult(late);

            Assert.That((await stuck).IsError, Is.True);
            Assert.That(late.CallToolInvocations, Is.Zero);
            Assert.That(late.Disposed, Is.True);
        }

        [Test]
        public async Task DisposeAsync_WhileConnecting_DisposesTheLateConnection()
        {
            var hang = new TaskCompletionSource<IUpstream>();
            var late = new FakeUpstream();
            var sessions = new FakeSessionSource();
            sessions.Set(A);
            var bridge = new BridgeCore(sessions, (port, ct) => hang.Task, new StaticCatalog(), Repo, _ => { });

            var stuck = bridge.CallToolAsync("revit_eval", null);
            await bridge.DisposeAsync();
            hang.SetResult(late);

            Assert.That((await stuck).IsError, Is.True);
            Assert.That(late.CallToolInvocations, Is.Zero);
            Assert.That(late.Disposed, Is.True);
        }

        [Test]
        public async Task HarnessSessions_WhileADroppedConnectionHangsOnClose_StillAnswers()
        {
            var harness = new Harness();
            harness.Sessions.Set(A);
            var bridge = harness.Build();
            await bridge.CallToolAsync("revit_query", null);
            harness.Connected[0].DisposeBlocker = new TaskCompletionSource().Task;

            harness.Sessions.Set();
            var result = await bridge.CallToolAsync("harness_sessions", null).WaitAsync(TimeSpan.FromSeconds(10));

            Assert.That(result.IsError, Is.False);
            Assert.That(harness.Connected[0].Disposed, Is.True);
        }

        [Test]
        public async Task CallToolAsync_WhenTheServerRejectsTheToken_IsExit10NotNotActive()
        {
            var harness = new Harness();
            harness.Sessions.Set(A);
            harness.ThrowOnConnect = new System.Net.Http.HttpRequestException("nope", null, System.Net.HttpStatusCode.Unauthorized);
            await using var bridge = harness.Build();

            var result = await bridge.CallToolAsync("revit_query", null);

            Assert.That(Structured(result, "exitCode").GetInt32(), Is.EqualTo(10));
            Assert.That(TextOf(result), Does.Not.Contain("not active"));
        }
    }
}
