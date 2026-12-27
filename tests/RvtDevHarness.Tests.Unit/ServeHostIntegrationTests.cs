using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NUnit.Framework;
using RvtDevHarness.Cli;
using RvtDevHarness.Mcp;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// Stands the real MCP serve host up in-process on an OS-chosen loopback port and drives it through a
    /// real <see cref="McpClient"/> over Streamable HTTP. This is the only test that proves the SDK wiring
    /// (tool discovery, resource discovery, structured content, the health endpoint and the loopback-only
    /// host filter) actually holds end to end; the rest of the MCP tests are unit-level.
    /// </summary>
    [TestFixture]
    public class ServeHostIntegrationTests
    {
        private WebApplication _app = null!;
        private string _tempDir = string.Empty;
        private string _skillText = string.Empty;
        private string? _originalBaseDirOverride;
        private int _port;

        /// <summary>A fake session token (WP-1.3c): every MCP request except GET /healthz must carry it as a Bearer.</summary>
        private const string Token = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

        [OneTimeSetUp]
        public async Task OneTimeSetUp()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "RvtDevHarnessTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
            _originalBaseDirOverride = SessionStamp.BaseDirOverride;
            SessionStamp.BaseDirOverride = _tempDir;

            var skillDir = Path.Combine(_tempDir, ".claude", "skills", "rvtharness");
            Directory.CreateDirectory(skillDir);
            _skillText = "# rvtharness (fake skill for tests)";
            File.WriteAllText(Path.Combine(skillDir, "SKILL.md"), _skillText);

            // An empty process list means "no Revit", so every harness verb reports exit code 2 without
            // ever touching a real pipe, port or process.
            var runner = new CliToolRunner(
                repo => new CliEnvironment(
                    new FakeProcessLister(),
                    new FakePipeProber(),
                    new FakeFileHasher(),
                    new FakeShimLocator(),
                    new StringWriter(),
                    new StringWriter(),
                    repo ?? _tempDir),
                _tempDir,
                auditLog: null);

            var paths = new ResourcePaths(_tempDir, _tempDir);

            _app = ServeHost.Build(new ServeOptions { Port = 0, RevitPid = 0, Repo = _tempDir }, runner, paths, Token, portOverride: 0);
            await _app.StartAsync();
            _port = BoundPort(_app);
        }

        [OneTimeTearDown]
        public async Task OneTimeTearDown()
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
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

        private static int BoundPort(WebApplication app)
        {
            var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>();
            var address = addresses!.Addresses.First();
            return new Uri(address).Port;
        }

        private Task<McpClient> ConnectAsync()
        {
            return McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
            {
                Endpoint = new Uri($"http://127.0.0.1:{_port}/mcp"),
                AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + Token },
            }));
        }

        [Test]
        public async Task ListTools_OverStreamableHttp_ReturnsTheNineteenHarnessTools()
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
        public async Task ListResources_OverStreamableHttp_ReturnsTheThreeHarnessResources()
        {
            await using var client = await ConnectAsync();

            var resources = await client.ListResourcesAsync();

            Assert.That(resources.Count, Is.EqualTo(3));
            Assert.That(
                resources.Select(r => r.Uri).OrderBy(u => u, StringComparer.Ordinal),
                Is.EqualTo(new[] { "rvtharness://hotreload.json", "rvtharness://logs/shim", "rvtharness://skill" }));
        }

        [Test]
        public async Task CallTool_HarnessStatusWithNoRevit_ReportsExitCodeTwoAsAnError()
        {
            await using var client = await ConnectAsync();

            var result = await client.CallToolAsync("harness_status", new Dictionary<string, object?>());

            Assert.That(result.IsError, Is.True);
            Assert.That(result.StructuredContent, Is.Not.Null);
            Assert.That(
                result.StructuredContent!.Value.GetProperty("exitCode").GetInt32(),
                Is.EqualTo(ExitCodes.NoRevit),
                result.StructuredContent!.Value.ToString());
        }

        [Test]
        public async Task ReadResource_Skill_ReturnsTheSkillFileFromTheConfiguredRepo()
        {
            await using var client = await ConnectAsync();

            var result = await client.ReadResourceAsync("rvtharness://skill");
            var text = result.Contents.OfType<TextResourceContents>().Single().Text;

            Assert.That(text, Is.EqualTo(_skillText));
        }

        [Test]
        public async Task GetHealthz_OnLoopback_ReturnsOk()
        {
            using var http = new HttpClient();

            var response = await http.GetAsync($"http://127.0.0.1:{_port}/healthz");
            var body = await response.Content.ReadAsStringAsync();

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(body, Does.Contain("\"ok\":true"));
        }

        [Test]
        public async Task GetHealthz_WithForeignHostHeader_IsRejected()
        {
            using var http = new HttpClient();
            using var request = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{_port}/healthz");
            request.Headers.Host = "evil.example";

            var response = await http.SendAsync(request);

            // ASP.NET Core's host-filtering middleware answers a disallowed Host with 400 Bad Request.
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        }

        [Test]
        public async Task GetHealthz_WithForeignOriginHeader_IsForbidden()
        {
            using var http = new HttpClient();
            using var request = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{_port}/healthz");
            request.Headers.Add("Origin", "https://evil.example");

            var response = await http.SendAsync(request);

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        }

        [Test]
        public async Task GetHealthz_WithEmptyHostHeader_IsRejected()
        {
            // HttpClient refuses to send an empty Host header, so this goes over a raw socket.
            var response = await SendRawGetRequestAsync("/healthz", hostHeaderValue: "");

            Assert.That(response, Does.StartWith("HTTP/1.1 400"));
            // The port middleware would also 400 an empty Host (no port); this body text is the host-filtering
            // middleware's own, so the assertion fails if AllowEmptyHosts ever regresses to true.
            Assert.That(response, Does.Contain("Invalid Hostname"));
        }

        [Test]
        public async Task GetHealthz_WithWrongPortInHostHeader_IsRejected()
        {
            using var http = new HttpClient();
            using var request = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{_port}/healthz");
            request.Headers.Host = "127.0.0.1:1";

            var response = await http.SendAsync(request);

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        }

        [Test]
        public async Task GetHealthz_WithLoopbackOriginHeader_IsForbidden()
        {
            using var http = new HttpClient();
            using var request = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{_port}/healthz");
            request.Headers.Add("Origin", "http://127.0.0.1");

            var response = await http.SendAsync(request);

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        }

        [Test]
        public async Task PostMcp_WithTextPlainContentType_IsUnsupportedMediaType()
        {
            using var http = new HttpClient();
            http.DefaultRequestHeaders.Add("Authorization", "Bearer " + Token);
            using var content = new StringContent("not json", Encoding.UTF8, "text/plain");

            var response = await http.PostAsync($"http://127.0.0.1:{_port}/mcp", content);

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.UnsupportedMediaType));
        }

        [Test]
        public async Task PostMcp_WithJsonContentTypeAndCharset_IsNotRejectedForMediaType()
        {
            using var http = new HttpClient();
            http.DefaultRequestHeaders.Add("Authorization", "Bearer " + Token);
            // StringContent(..., Encoding.UTF8, "application/json") produces
            // "Content-Type: application/json; charset=utf-8".
            using var content = new StringContent(
                "{\"jsonrpc\":\"2.0\",\"method\":\"initialize\",\"id\":1,\"params\":{}}",
                Encoding.UTF8,
                "application/json");

            var response = await http.PostAsync($"http://127.0.0.1:{_port}/mcp", content);

            Assert.That(response.StatusCode, Is.Not.EqualTo(HttpStatusCode.UnsupportedMediaType));
        }

        [Test]
        public async Task PostMcp_WithBodyOverOneMebibyte_IsPayloadTooLarge()
        {
            var bytes = new byte[1024 * 1024 + 1];

            using var http = new HttpClient();

            // The MCP endpoint itself 406s a POST whose Accept header doesn't name both media types
            // (checked against headers alone, before the body is read) - that 406 would otherwise mask
            // Kestrel's own 413 from MaxRequestBodySize, so both are required here to reach the body read.
            HttpRequestMessage MakeRequest()
            {
                var content = new ByteArrayContent(bytes);
                content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");

                var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{_port}/mcp")
                {
                    Content = content,
                };
                request.Headers.Accept.Add(new System.Net.Http.Headers.MediaTypeWithQualityHeaderValue("application/json"));
                request.Headers.Accept.Add(new System.Net.Http.Headers.MediaTypeWithQualityHeaderValue("text/event-stream"));
                request.Headers.Add("Authorization", "Bearer " + Token);
                return request;
            }

            // Single attempt, no retry: a retry would hide the first failure.
            using var request = MakeRequest();
            using var response = await http.SendAsync(request);

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.RequestEntityTooLarge));
        }

        [Test]
        public async Task PostMcpWithTrailingSlash_WithPlusJsonContentType_IsUnsupportedMediaType()
        {
            // Routing sends /mcp/ to MapMcp("/mcp") too, and the SDK's own check accepts any +json media
            // type, so the Content-Type gate must cover the trailing-slash path as well.
            using var http = new HttpClient();
            using var request = MakeMcpPost("/mcp/", "application/x+json");

            using var response = await http.SendAsync(request);

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.UnsupportedMediaType));
        }

        [Test]
        public async Task PostMcpWithTrailingSlash_WithJsonContentType_IsNotRejectedForMediaType()
        {
            using var http = new HttpClient();
            using var request = MakeMcpPost("/mcp/", "application/json");

            using var response = await http.SendAsync(request);

            Assert.That(response.StatusCode, Is.Not.EqualTo(HttpStatusCode.UnsupportedMediaType));
        }

        /// <summary>
        /// A small JSON-RPC <c>tools/list</c> POST to <paramref name="path"/> with the given media type and
        /// the Accept header the MCP endpoint requires (without it the SDK answers 406 before any
        /// Content-Type check is observable).
        /// </summary>
        private HttpRequestMessage MakeMcpPost(string path, string mediaType)
        {
            var content = new ByteArrayContent(
                Encoding.UTF8.GetBytes("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/list\"}"));
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(mediaType);

            var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{_port}{path}")
            {
                Content = content,
            };
            request.Headers.Accept.Add(new System.Net.Http.Headers.MediaTypeWithQualityHeaderValue("application/json"));
            request.Headers.Accept.Add(new System.Net.Http.Headers.MediaTypeWithQualityHeaderValue("text/event-stream"));
            request.Headers.Add("Authorization", "Bearer " + Token);
            return request;
        }

        /// <summary>
        /// Sends a raw HTTP/1.1 GET over a bare socket, for header values (an empty <c>Host</c>) that
        /// <see cref="HttpClient"/> itself refuses to send. Returns the whole raw response (status line,
        /// headers and body); the request asks for <c>Connection: close</c> so the read ends with the response.
        /// </summary>
        private async Task<string> SendRawGetRequestAsync(string path, string hostHeaderValue)
        {
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, _port);
            using var stream = client.GetStream();

            var request = $"GET {path} HTTP/1.1\r\nHost: {hostHeaderValue}\r\nConnection: close\r\n\r\n";
            var requestBytes = Encoding.ASCII.GetBytes(request);
            await stream.WriteAsync(requestBytes, 0, requestBytes.Length);

            using var reader = new StreamReader(stream, Encoding.ASCII);
            return await reader.ReadToEndAsync();
        }

        [Test]
        public void Build_FiltersAspNetCoreAndHostingLogsToWarning()
        {
            // The shim forwards every stderr line from the server into shim.clef, so the framework's
            // per-request logging must be filtered out; the server's own categories stay at Information.
            var rules = _app.Services.GetRequiredService<IOptions<LoggerFilterOptions>>().Value.Rules;
            var described = string.Join(
                ", ",
                rules.Select(r => $"{r.CategoryName ?? "(default)"}={r.LogLevel?.ToString() ?? "(none)"}"));

            Assert.That(
                rules.Any(r => r.CategoryName == "Microsoft.AspNetCore" && r.LogLevel == LogLevel.Warning),
                Is.True,
                described);
            Assert.That(
                rules.Any(r => r.CategoryName == "Microsoft.Hosting" && r.LogLevel == LogLevel.Warning),
                Is.True,
                described);
        }
    }
}
