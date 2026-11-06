using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ModelContextProtocol.Protocol;
using NUnit.Framework;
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

        private sealed class FakeLocator : ISessionLocator
        {
            public SessionLocation Next { get; set; } = SessionLocation.NotActive("fake: nothing active");
            public List<int?> Requests { get; } = new List<int?>();

            public SessionLocation Locate(int? preferredPid)
            {
                Requests.Add(preferredPid);
                return Next;
            }
        }

        private sealed class FakeUpstream : IUpstream
        {
            public int Port { get; set; }
            public bool Disposed { get; private set; }
            public int CallToolInvocations { get; private set; }
            public string? LastToolName { get; private set; }
            public IReadOnlyDictionary<string, object?>? LastArgs { get; private set; }
            public Exception? ThrowOnCall { get; set; }
            public List<string> ToolNames { get; } = new List<string> { "harness_status", "revit_query" };

            public Task<IList<Tool>> ListToolsAsync(CancellationToken cancellationToken)
            {
                IList<Tool> tools = ToolNames
                    .Select(n => new Tool { Name = n, Description = "fake", InputSchema = EmptySchema })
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

                return Task.FromResult(new CallToolResult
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
                return default;
            }
        }

        private static readonly JsonElement EmptySchema = JsonSerializer.SerializeToElement(
            new Dictionary<string, object?> { ["type"] = "object" });

        private sealed class Harness
        {
            public FakeLocator Locator { get; } = new FakeLocator();
            public StaticCatalog Catalog { get; } = new StaticCatalog();
            public List<FakeUpstream> Connected { get; } = new List<FakeUpstream>();
            public List<int> ConnectPorts { get; } = new List<int>();
            public List<string> Log { get; } = new List<string>();
            public Exception? ThrowOnConnect { get; set; }

            public BridgeCore Build(string? defaultRepo = Repo, int? preferredPid = null)
            {
                return new BridgeCore(
                    Locator,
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
                    preferredPid);
            }
        }

        private static string TextOf(CallToolResult result)
        {
            return string.Join("\n", result.Content.OfType<TextContentBlock>().Select(c => c.Text));
        }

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
            harness.Locator.Next = SessionLocation.NotActive("Revit is closed");
            await using var bridge = harness.Build();

            var result = await bridge.CallToolAsync("harness_status", null);

            Assert.That(result.IsError, Is.True);
            Assert.That(TextOf(result), Does.Contain("not active"));
            Assert.That(TextOf(result), Does.Contain("MCP Server"));
            Assert.That(TextOf(result), Does.Contain("Revit is closed"));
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
            harness.Locator.Next = SessionLocation.Active(100, 7500);
            await using var bridge = harness.Build();

            var result = await bridge.ListToolsAsync();

            Assert.That(result.Tools.Select(t => t.Name), Is.EqualTo(new[] { "harness_status", "revit_query" }));
            Assert.That(harness.ConnectPorts, Is.EqualTo(new[] { 7500 }));
        }

        [Test]
        public async Task ListResourcesAsync_WhenTheServerIsActive_ReturnsTheUpstreamResources()
        {
            var harness = new Harness();
            harness.Locator.Next = SessionLocation.Active(100, 7500);
            await using var bridge = harness.Build();

            var result = await bridge.ListResourcesAsync();

            Assert.That(result.Resources.Select(r => r.Uri), Is.EqualTo(new[] { "rvtharness://fake" }));
        }

        [Test]
        public async Task ReadResourceAsync_WhenTheServerIsActive_ReturnsTheUpstreamBody()
        {
            var harness = new Harness();
            harness.Locator.Next = SessionLocation.Active(100, 7500);
            await using var bridge = harness.Build();

            var result = await bridge.ReadResourceAsync("rvtharness://skill");

            Assert.That(result.Contents.OfType<TextResourceContents>().Single().Text, Is.EqualTo("fake body"));
        }

        [Test]
        public async Task CallToolAsync_WithNoRepoArgument_InjectsTheBridgeDefaultRepo()
        {
            var harness = new Harness();
            harness.Locator.Next = SessionLocation.Active(100, 7500);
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
            harness.Locator.Next = SessionLocation.Active(100, 7500);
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
        public async Task CallToolAsync_WithNoDefaultRepoConfigured_ForwardsArgumentsUnchanged()
        {
            var harness = new Harness();
            harness.Locator.Next = SessionLocation.Active(100, 7500);
            await using var bridge = harness.Build(defaultRepo: null);

            await bridge.CallToolAsync("revit_query", new Dictionary<string, JsonElement>
            {
                ["snippet"] = JsonSerializer.SerializeToElement("doc.Title"),
            });

            var upstream = harness.Connected.Single();
            Assert.That(upstream.LastArgs!.Keys, Is.EqualTo(new[] { "snippet" }));
        }

        [Test]
        public async Task CallToolAsync_WithNoDefaultRepoConfigured_StripsAnyClientSuppliedRepoArgument()
        {
            var harness = new Harness();
            harness.Locator.Next = SessionLocation.Active(100, 7500);
            await using var bridge = harness.Build(defaultRepo: null);

            await bridge.CallToolAsync("revit_query", new Dictionary<string, JsonElement>
            {
                ["repo"] = JsonSerializer.SerializeToElement(@"D:\other"),
                ["snippet"] = JsonSerializer.SerializeToElement("doc.Title"),
            });

            var upstream = harness.Connected.Single();
            Assert.That(upstream.LastArgs!.Keys, Is.EqualTo(new[] { "snippet" }));
        }

        [Test]
        public async Task CallToolAsync_WithAnUnknownToolName_IsAnErrorAndIsNeverForwarded()
        {
            var harness = new Harness();
            harness.Locator.Next = SessionLocation.Active(100, 7500);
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
            harness.Locator.Next = SessionLocation.Active(100, 7500);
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
            harness.Locator.Next = SessionLocation.Active(100, 7500);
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
            harness.Locator.Next = SessionLocation.Active(100, 7500);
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
            harness.Locator.Next = SessionLocation.Active(100, 7500);
            await using var bridge = harness.Build();

            await bridge.ListToolsAsync();
            harness.Locator.Next = SessionLocation.Active(200, 7600);

            await bridge.ListToolsAsync();

            Assert.That(harness.ConnectPorts, Is.EqualTo(new[] { 7500, 7600 }));
            Assert.That(harness.Connected[0].Disposed, Is.True);
            Assert.That(harness.Connected[1].Disposed, Is.False);
        }

        [Test]
        public async Task ListToolsAsync_WhenTheSessionDisappears_DropsTheConnectionAndFallsBackToTheCatalog()
        {
            var harness = new Harness();
            harness.Locator.Next = SessionLocation.Active(100, 7500);
            await using var bridge = harness.Build();

            await bridge.ListToolsAsync();
            harness.Locator.Next = SessionLocation.NotActive("Revit exited");

            var result = await bridge.ListToolsAsync();

            Assert.That(harness.Connected.Single().Disposed, Is.True);
            Assert.That(result.Tools.Count, Is.EqualTo(harness.Catalog.Tools().Count));
        }

        [Test]
        public async Task ListToolsAsync_WhenAnActiveSessionStaysPut_ReusesTheOneConnection()
        {
            var harness = new Harness();
            harness.Locator.Next = SessionLocation.Active(100, 7500);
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
            harness.Locator.Next = SessionLocation.Active(100, 7500);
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
        public async Task Locate_IsAskedForThePreferredPidTheBridgeWasBuiltWith()
        {
            var harness = new Harness();
            await using var bridge = harness.Build(preferredPid: 4242);

            await bridge.ListToolsAsync();

            Assert.That(harness.Locator.Requests, Is.EqualTo(new int?[] { 4242 }));
        }

        [Test]
        public async Task DisposeAsync_WithALiveConnection_DisposesTheUpstream()
        {
            var harness = new Harness();
            harness.Locator.Next = SessionLocation.Active(100, 7500);
            var bridge = harness.Build();

            await bridge.ListToolsAsync();
            await bridge.DisposeAsync();

            Assert.That(harness.Connected.Single().Disposed, Is.True);
        }

        [Test]
        public async Task CallToolAsync_WithAnEmptyName_IsAnErrorWithoutConnecting()
        {
            var harness = new Harness();
            harness.Locator.Next = SessionLocation.Active(100, 7500);
            await using var bridge = harness.Build();

            var result = await bridge.CallToolAsync(string.Empty, null);

            Assert.That(result.IsError, Is.True);
            Assert.That(harness.ConnectPorts, Is.Empty);
        }
    }
}
