using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using NUnit.Framework;
using RvtDevHarness.Cli;
using RvtDevHarness.Mcp;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// WP-1.3c-ii: the MCP <c>serve</c> host requires <c>Authorization: Bearer &lt;session token&gt;</c> on every request
    /// but an exact <c>GET /healthz</c>, refuses everything when built without a token, refuses to start without one,
    /// and the stdio bridge resolves the token from the owner-only token file of the one live session advertising the
    /// MCP port and sends it - over a client that never uses a proxy and never follows a redirect.
    /// <para>
    /// Every server here binds an OS-chosen loopback port (<c>portOverride: 0</c> / <c>Listen(Loopback, 0)</c>); the
    /// session dir is a temp root via <see cref="SessionStamp.BaseDirOverride"/>; every token is a fake.
    /// </para>
    /// </summary>
    [TestFixture]
    public class McpBearerTests
    {
        private const string Token = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        private const string OtherToken = "fedcba9876543210fedcba9876543210fedcba9876543210fedcba9876543210";
        private const string Token63 = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcde";
        private const string TokenUpper = "0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF";
        private const string Zeros = "0000000000000000000000000000000000000000000000000000000000000000";
        private const string As64 = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        private const string UnauthorizedBody = "Unauthorized: bearer token required.";

        /// <summary>The pid the fake process lister reports; no real process is ever touched.</summary>
        private const int FakeRevitPid = 4242;

        /// <summary>Written into a stamp only; nothing ever dials it (and it is outside 51000-51300).</summary>
        private const int StampOnlyPort = 47001;

        private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(30);

        private WebApplication _app = null!;
        private int _port;
        private string _tempDir = string.Empty;
        private string? _originalBaseDirOverride;
        private Func<string, string?>? _originalEnvOverride;
        private readonly List<WebApplication> _extraApps = new List<WebApplication>();

        [OneTimeSetUp]
        public async Task OneTimeSetUp()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "RvtDevHarnessTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
            _originalBaseDirOverride = SessionStamp.BaseDirOverride;
            SessionStamp.BaseDirOverride = _tempDir;

            _app = BuildServeHost(Token);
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

        [SetUp]
        public void SetUp()
        {
            // Other fixtures set/restore the same static override; re-assert ours and start from an empty session dir.
            SessionStamp.BaseDirOverride = _tempDir;
            _originalEnvOverride = SessionToken.EnvOverride;
            foreach (var file in Directory.EnumerateFiles(_tempDir))
            {
                File.Delete(file);
            }
        }

        [TearDown]
        public async Task TearDown()
        {
            SessionToken.EnvOverride = _originalEnvOverride;
            foreach (var app in _extraApps)
            {
                await app.StopAsync();
                await app.DisposeAsync();
            }

            _extraApps.Clear();
        }

        // ---- fixture helpers -----------------------------------------------------------------------

        private WebApplication BuildServeHost(string? bearerToken)
        {
            // An empty process list means "no Revit", so every harness verb answers exit code 2 without touching
            // a real pipe, port or process.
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

            return ServeHost.Build(
                new ServeOptions { Port = 0, RevitPid = 0, Repo = _tempDir },
                runner,
                new ResourcePaths(_tempDir, _tempDir),
                bearerToken,
                portOverride: 0);
        }

        private async Task<int> StartExtraServeHostAsync(string? bearerToken)
        {
            var app = BuildServeHost(bearerToken);
            _extraApps.Add(app);
            await app.StartAsync();
            return BoundPort(app);
        }

        private static int BoundPort(WebApplication app)
        {
            var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>();
            return new Uri(addresses!.Addresses.First()).Port;
        }

        private static string TokenPath(int pid) => Path.Combine(SessionStamp.SessionDir, SessionToken.FileNameFor(pid));

        private static void WriteTokenFile(int pid, string content) =>
            File.WriteAllText(TokenPath(pid), content, new UTF8Encoding(false));

        private static void PublishSession(int pid, int mcpPort, string? token)
        {
            new SessionStamp { Pid = pid, McpPort = mcpPort }.Save();
            if (token != null)
            {
                WriteTokenFile(pid, token);
            }
        }

        private static FakeProcessLister LiveRevit(params int[] pids)
        {
            var lister = new FakeProcessLister();
            lister.Pids.AddRange(pids);
            return lister;
        }

        private sealed class Reply
        {
            public HttpStatusCode Status { get; set; }
            public string Body { get; set; } = string.Empty;
            public string Headers { get; set; } = string.Empty;
        }

        /// <summary>One request over a client that never uses a proxy or follows a redirect. POSTs carry a valid MCP body.</summary>
        private static async Task<Reply> SendAsync(int port, string method, string path, string? authorization, string? mediaType = "application/json")
        {
            using var http = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false });
            using var request = new HttpRequestMessage(new HttpMethod(method), $"http://127.0.0.1:{port}{path}");
            if (method == "POST")
            {
                var content = new ByteArrayContent(Encoding.UTF8.GetBytes("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/list\"}"));
                content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(mediaType!);
                request.Content = content;
                request.Headers.Accept.Add(new System.Net.Http.Headers.MediaTypeWithQualityHeaderValue("application/json"));
                request.Headers.Accept.Add(new System.Net.Http.Headers.MediaTypeWithQualityHeaderValue("text/event-stream"));
            }

            if (authorization != null)
            {
                Assert.That(request.Headers.TryAddWithoutValidation("Authorization", authorization), Is.True, "test setup");
            }

            using var response = await http.SendAsync(request);
            return new Reply
            {
                Status = response.StatusCode,
                Body = await response.Content.ReadAsStringAsync(),
                Headers = response.Headers.ToString() + response.Content.Headers.ToString(),
            };
        }

        /// <summary>A raw HTTP/1.1 exchange (copied from ServeHostIntegrationTests): for duplicate headers HttpClient would merge.</summary>
        private static async Task<string> SendRawAsync(int port, string requestText)
        {
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, port);
            using var stream = client.GetStream();

            var requestBytes = Encoding.ASCII.GetBytes(requestText);
            await stream.WriteAsync(requestBytes, 0, requestBytes.Length);

            using var reader = new StreamReader(stream, Encoding.ASCII);
            return await reader.ReadToEndAsync();
        }

        // ---- 6.1.1 BearerMatches -------------------------------------------------------------------

        [TestCase("Bearer " + Token, true)]
        [TestCase(null, false)]
        [TestCase("", false)]
        [TestCase("Bearer", false)]
        [TestCase("Bearer ", false)]
        [TestCase("Bearer x", false)]
        [TestCase("bearer " + Token, false)]
        [TestCase("BEARER " + Token, false)]
        [TestCase("Basic " + Token, false)]
        [TestCase("Bearer  " + Token, false)]
        [TestCase(" Bearer " + Token, false)]
        [TestCase("Bearer " + Token + " ", false)]
        [TestCase("Bearer " + Token + "x", false)]
        [TestCase("Bearer " + Token63, false)]
        [TestCase("Bearer " + TokenUpper, false)]
        [TestCase("Bearer " + Token + ",Bearer " + Token, false)]
        [TestCase(Token, false)]
        [TestCase("Bearer\t" + Token, false)]
        [TestCase("Bearer " + Token63 + "\u00e9", false)]
        [TestCase("Bearer " + OtherToken, false)]
        public void BearerMatches_OnlyTheExactBearerOfTheToken(string? header, bool expected)
        {
            Assert.That(ServeHost.BearerMatches(header, Encoding.ASCII.GetBytes(Token)), Is.EqualTo(expected));
        }

        [Test]
        public void BearerMatches_WithNoExpectedToken_IsFalse()
        {
            Assert.That(ServeHost.BearerMatches("Bearer ", Array.Empty<byte>()), Is.False);
            Assert.That(ServeHost.BearerMatches("Bearer " + Token, null!), Is.False);
        }

        // ---- 6.1.2 TryReadToken --------------------------------------------------------------------

        [TestCase("")]
        [TestCase(Token63)]
        [TestCase(Token + "0")]
        [TestCase(TokenUpper)]
        [TestCase("gggggggggggggggggggggggggggggggggggggggggggggggggggggggggggggggg")]
        [TestCase(Token + "\n")]
        [TestCase(" " + Token)]
        [TestCase(Token63 + "\u00e9")]
        public void TryReadToken_Malformed_IsFalseAndEmpty(string value)
        {
            var ok = ServeHost.TryReadToken(name => name == ServeHost.TokenEnvVar ? value : null, out var token);

            Assert.That(ok, Is.False);
            Assert.That(token, Is.EqualTo(string.Empty));
        }

        [Test]
        public void TryReadToken_Unset_IsFalseAndEmpty()
        {
            var ok = ServeHost.TryReadToken(_ => null, out var token);

            Assert.That(ok, Is.False);
            Assert.That(token, Is.EqualTo(string.Empty));
        }

        [Test]
        public void TryReadToken_WellFormed_IsTrue_AndReadsOnlyTheTokenVariable()
        {
            var asked = new List<string>();
            var ok = ServeHost.TryReadToken(
                name =>
                {
                    asked.Add(name);
                    return name == "RVTHARNESS_TOKEN" ? Token : OtherToken;
                },
                out var token);

            Assert.That(ok, Is.True);
            Assert.That(token, Is.EqualTo(Token));
            Assert.That(asked, Is.EqualTo(new[] { "RVTHARNESS_TOKEN" }));
        }

        [Test]
        public void TryReadToken_OverTheProcessEnvironment_IsCaseInsensitiveOnWindows()
        {
            // WP-1.3c-i audit F4 (binding): when Revit inherited the variable under another casing, the serve child
            // gets ONE variable under THAT name. Run passes Environment.GetEnvironmentVariable (a case-insensitive
            // lookup on Windows), never an exact-case scan of GetEnvironmentVariables() keys.
            if (!OperatingSystem.IsWindows())
            {
                Assert.Ignore("Environment variable names are case-insensitive only on Windows.");
            }

            var original = Environment.GetEnvironmentVariable(ServeHost.TokenEnvVar);
            try
            {
                Environment.SetEnvironmentVariable(ServeHost.TokenEnvVar, null);
                Environment.SetEnvironmentVariable("rvtharness_token", Token);

                var ok = ServeHost.TryReadToken(Environment.GetEnvironmentVariable, out var token);

                Assert.That(ok, Is.True);
                Assert.That(token, Is.EqualTo(Token));
            }
            finally
            {
                Environment.SetEnvironmentVariable("rvtharness_token", null);
                Environment.SetEnvironmentVariable(ServeHost.TokenEnvVar, original);
            }
        }

        [Test]
        public async Task ServeLogging_NeverCarriesTheToken()
        {
            // WP-1.3c-i audit (binding): serve's stderr is forwarded into the shim log as "mcp: <line>". Attach a
            // capturing provider to the host's own logger factory (the host's filter rules apply to it, as they do
            // to the console provider) and drive refused, authorized and tool-call traffic through it.
            var captured = new List<string>();
            _app.Services.GetRequiredService<ILoggerFactory>().AddProvider(new CapturingLoggerProvider(captured));

            await SendAsync(_port, "POST", "/mcp", "Bearer " + OtherToken);
            await SendAsync(_port, "POST", "/mcp", "bearer " + Token);
            await SendAsync(_port, "GET", "/healthz", authorization: null);
            await using (var client = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
            {
                Endpoint = new Uri($"http://127.0.0.1:{_port}/mcp"),
                AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + Token },
            })))
            {
                await client.ListToolsAsync();
                await client.CallToolAsync("harness_status", new Dictionary<string, object?>());
            }

            List<string> lines;
            lock (captured)
            {
                lines = new List<string>(captured);
            }

            Assert.That(lines, Is.Not.Empty, "sanity: the capturing provider saw the server's own log lines");
            Assert.That(lines.Where(l => l.IndexOf(Token, StringComparison.OrdinalIgnoreCase) >= 0), Is.Empty);
            Assert.That(lines.Where(l => l.IndexOf(OtherToken, StringComparison.OrdinalIgnoreCase) >= 0), Is.Empty);
        }

        private sealed class CapturingLoggerProvider : ILoggerProvider
        {
            private readonly List<string> _lines;

            public CapturingLoggerProvider(List<string> lines)
            {
                _lines = lines;
            }

            public ILogger CreateLogger(string categoryName) => new CapturingLogger(categoryName, _lines);

            public void Dispose()
            {
            }

            private sealed class CapturingLogger : ILogger
            {
                private readonly string _category;
                private readonly List<string> _lines;

                public CapturingLogger(string category, List<string> lines)
                {
                    _category = category;
                    _lines = lines;
                }

                public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

                public bool IsEnabled(LogLevel logLevel) => true;

                public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
                {
                    var line = _category + ": " + formatter(state, exception) + (exception != null ? " " + exception : string.Empty);
                    lock (_lines)
                    {
                        _lines.Add(line);
                    }
                }
            }
        }

        // ---- 6.1.12 --------------------------------------------------------------------------------

        [Test]
        public void TokenEnvVar_IsRvtharnessToken()
        {
            Assert.That(ServeHost.TokenEnvVar, Is.EqualTo("RVTHARNESS_TOKEN"));
            Assert.That(ServeHost.TokenEnvVar, Is.EqualTo(SessionToken.EnvVarName), "one variable for the bearer and the CLI fallback");
        }

        // ---- 6.1.3 HTTP matrix ---------------------------------------------------------------------

        private static readonly string[][] MatrixRequests =
        {
            new[] { "POST", "/mcp" },
            new[] { "GET", "/mcp" },
            new[] { "DELETE", "/mcp" },
            new[] { "POST", "/mcp/" },
            new[] { "POST", "/MCP" },
            new[] { "OPTIONS", "/mcp" },
            new[] { "GET", "/nonexistent" },
            new[] { "GET", "/healthz/" },
            new[] { "POST", "/healthz" },
        };

        private static readonly string?[] MatrixHeaders =
        {
            null,
            "Bearer " + Zeros,
            "Bearer ",
            "bearer " + Token,
            "Basic " + Token,
        };

        public static IEnumerable<TestCaseData> MatrixCases()
        {
            foreach (var request in MatrixRequests)
            {
                foreach (var header in MatrixHeaders)
                {
                    yield return new TestCaseData(request[0], request[1], header);
                }
            }
        }

        [TestCaseSource(nameof(MatrixCases))]
        public async Task Matrix_WithoutTheExactBearer_Is401WithTheConstantBody(string method, string path, string? authorization)
        {
            var reply = await SendAsync(_port, method, path, authorization);

            Assert.That(reply.Status, Is.EqualTo(HttpStatusCode.Unauthorized), reply.Body);
            Assert.That(reply.Body, Is.EqualTo(UnauthorizedBody));
            Assert.That(reply.Body, Does.Not.Contain(Token).IgnoreCase);
            Assert.That(reply.Headers, Does.Not.Contain(Token).IgnoreCase);
        }

        // ---- 6.1.4 / 6.1.5 / 6.1.6 -------------------------------------------------------------------

        [TestCase("/healthz")]
        [TestCase("/HEALTHZ")]
        public async Task GetHealthz_NoHeader_Is200(string path)
        {
            var reply = await SendAsync(_port, "GET", path, authorization: null);

            Assert.That(reply.Status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(reply.Body, Is.EqualTo("{\"ok\":true}"));
        }

        [Test]
        public async Task Unauthorized_CarriesWwwAuthenticateBearer()
        {
            using var http = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false });

            using var response = await http.GetAsync($"http://127.0.0.1:{_port}/mcp");

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(response.Headers.WwwAuthenticate.Select(h => h.ToString()), Is.EqualTo(new[] { "Bearer" }));
        }

        [Test]
        public async Task CorrectBearer_PostMcpTextPlain_ReachesTheContentTypeCheck()
        {
            var reply = await SendAsync(_port, "POST", "/mcp", "Bearer " + Token, mediaType: "text/plain");

            Assert.That(reply.Status, Is.EqualTo(HttpStatusCode.UnsupportedMediaType), reply.Body);
        }

        [Test]
        public async Task NoBearer_PostMcpTextPlain_Is401_NotA415()
        {
            // Bearer runs BEFORE the Content-Type check: an unauthenticated caller cannot probe 415 vs 404.
            var reply = await SendAsync(_port, "POST", "/mcp", authorization: null, mediaType: "text/plain");

            Assert.That(reply.Status, Is.EqualTo(HttpStatusCode.Unauthorized), reply.Body);
        }

        [Test]
        public async Task CorrectBearer_GetNonexistent_ReachesRouting()
        {
            var reply = await SendAsync(_port, "GET", "/nonexistent", "Bearer " + Token);

            Assert.That(reply.Status, Is.EqualTo(HttpStatusCode.NotFound), reply.Body);
        }

        // ---- 6.1.7 Phase 0 refusals come first -------------------------------------------------------

        [Test]
        public async Task NoBearer_WithLoopbackOrigin_Is403()
        {
            using var http = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false });
            using var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{_port}/mcp");
            request.Headers.Add("Origin", "http://127.0.0.1");

            using var response = await http.SendAsync(request);

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        }

        [TestCase("evil.example")]
        [TestCase("127.0.0.1:1")]
        public async Task NoBearer_WithForeignOrWrongPortHost_Is400(string host)
        {
            using var http = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false });
            using var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{_port}/mcp");
            request.Headers.Host = host;

            using var response = await http.SendAsync(request);

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        }

        // ---- 6.1.8 duplicate Authorization lines (raw socket) ----------------------------------------

        [TestCase("Bearer " + Token, "Bearer " + Token, true)]
        [TestCase("Bearer " + Token, "Bearer " + Zeros, true)]
        [TestCase("Bearer " + Zeros, "Bearer " + Token, true)]
        [TestCase("Bearer " + Token, null, false)]
        public async Task RawAuthorizationLines_OnlyASingleCorrectLinePasses(string first, string? second, bool expect401)
        {
            var text = "GET /nonexistent HTTP/1.1\r\n" +
                       $"Host: 127.0.0.1:{_port}\r\n" +
                       $"Authorization: {first}\r\n" +
                       (second != null ? $"Authorization: {second}\r\n" : string.Empty) +
                       "Connection: close\r\n\r\n";

            var response = await SendRawAsync(_port, text);

            if (expect401)
            {
                Assert.That(response, Does.StartWith("HTTP/1.1 401"));
                // The body is chunked on the wire, so look for it rather than at the very end.
                Assert.That(response, Does.Contain(UnauthorizedBody));
                Assert.That(response, Does.Contain("WWW-Authenticate: Bearer"));
            }
            else
            {
                Assert.That(response, Does.StartWith("HTTP/1.1 404"));
            }
        }

        // ---- 6.1.9 a server built without a usable token refuses everything ---------------------------

        [TestCase("null")]
        [TestCase("empty")]
        [TestCase("63 chars")]
        [TestCase("upper-case")]
        public async Task Build_WithoutAUsableToken_RefusesEveryRequest(string variant)
        {
            string? configured = variant switch
            {
                "null" => null,
                "empty" => string.Empty,
                "63 chars" => As64.Substring(1),
                _ => TokenUpper,
            };
            var port = await StartExtraServeHostAsync(configured);

            var requests = MatrixRequests.Select(r => (Method: r[0], Path: r[1])).ToList();
            requests.Add(("GET", "/healthz"));

            var headers = new List<string?> { null, "Bearer " + As64, "Bearer " + TokenUpper, "Bearer " + TokenUpper.ToLowerInvariant() };

            var failures = new List<string>();
            foreach (var (method, path) in requests)
            {
                foreach (var header in headers)
                {
                    var reply = await SendAsync(port, method, path, header);
                    if (reply.Status != HttpStatusCode.Unauthorized || reply.Body != UnauthorizedBody)
                    {
                        failures.Add($"{method} {path} [{header ?? "(none)"}] -> {(int)reply.Status} {reply.Body}");
                    }
                }
            }

            Assert.That(failures, Is.Empty);
        }

        // ---- 6.1.10 a real McpClient ------------------------------------------------------------------

        [Test]
        public async Task McpClient_WithTheBearer_ListsTheTools()
        {
            await using var client = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
            {
                Endpoint = new Uri($"http://127.0.0.1:{_port}/mcp"),
                AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + Token },
            }));

            var tools = await client.ListToolsAsync();

            Assert.That(tools.Count, Is.EqualTo(19));
        }

        [Test]
        public void McpClient_WithAWrongBearer_FailsToConnectWith401()
        {
            var ex = Assert.CatchAsync(async () =>
            {
                await using var client = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
                {
                    Endpoint = new Uri($"http://127.0.0.1:{_port}/mcp"),
                    AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + OtherToken },
                }));
            });

            Assert.That(ex, Is.InstanceOf<HttpRequestException>(), ex?.ToString());
            Assert.That(((HttpRequestException)ex!).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(ex.Message, Does.Not.Contain(Token).IgnoreCase);
        }

        // ---- 6.1.11 the token lives only in the middleware closure -----------------------------------

        [Test]
        public void Build_DoesNotRegisterTheToken()
        {
            // The configuration loop below is vacuous without the variable set; see the env-set test below.
            Assert.That(_app.Services.GetService<string>(), Is.Null);
            Assert.That(_app.Services.GetService<byte[]>(), Is.Null);

            var options = _app.Services.GetRequiredService<ServeOptions>();
            foreach (var property in typeof(ServeOptions).GetProperties())
            {
                Assert.That(Convert.ToString(property.GetValue(options)) ?? string.Empty, Does.Not.Contain(Token).IgnoreCase, property.Name);
            }

            foreach (var pair in _app.Configuration.AsEnumerable())
            {
                Assert.That(pair.Value ?? string.Empty, Does.Not.Contain(Token).IgnoreCase, pair.Key);
            }
        }

        [Test]
        public void Build_WithTheTokenInTheProcessEnvironment_KeepsItOutOfConfiguration()
        {
            // WP-1.9c: CreateBuilder imports the environment into IConfiguration, so with the launcher's variable set
            // the token would be readable there. Fake token only; the original value is restored in finally. The app
            // is built but never started, so no port is bound.
            var original = Environment.GetEnvironmentVariable(ServeHost.TokenEnvVar);
            WebApplication? app = null;
            try
            {
                Environment.SetEnvironmentVariable(ServeHost.TokenEnvVar, Token);
                app = BuildServeHost(Token);

                Assert.That(Environment.GetEnvironmentVariable(ServeHost.TokenEnvVar), Is.EqualTo(Token), "the process environment keeps the variable");
                Assert.That(app.Configuration[ServeHost.TokenEnvVar], Is.Null.Or.Empty);
                foreach (var pair in app.Configuration.AsEnumerable())
                {
                    Assert.That(pair.Value ?? string.Empty, Does.Not.Contain(Token).IgnoreCase, pair.Key);
                }

                Assert.That(app.Configuration["AllowedHosts"], Is.EqualTo("127.0.0.1;localhost"));
            }
            finally
            {
                Environment.SetEnvironmentVariable(ServeHost.TokenEnvVar, original);
                app?.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        }

        // ---- 5.1.6 Run refuses to start without the variable ------------------------------------------

        [TestCase(false)]
        [TestCase(true)]
        public void Run_WithoutAWellFormedTokenVariable_Exits7_AndEchoesNothing(bool setMalformed)
        {
            var originalEnv = Environment.GetEnvironmentVariable(ServeHost.TokenEnvVar);
            var originalError = Console.Error;
            var stderr = new StringWriter();
            int? exit = null;
            try
            {
                Environment.SetEnvironmentVariable(ServeHost.TokenEnvVar, setMalformed ? TokenUpper : null);
                Console.SetError(stderr);

                // Port 0 and a bounded wait: if the guard ever regressed, this would bind an OS-chosen loopback
                // port (never a fixed one) and the test fails on the timeout instead of hanging.
                var run = Task.Run(() => ServeHost.Run(new ServeOptions { Port = 0, RevitPid = 0, Repo = _tempDir }));
                if (run.Wait(TimeSpan.FromSeconds(15)))
                {
                    exit = run.Result;
                }
            }
            finally
            {
                Console.SetError(originalError);
                Environment.SetEnvironmentVariable(ServeHost.TokenEnvVar, originalEnv);
            }

            Assert.That(exit, Is.EqualTo(ExitCodes.UsageOrConfig), "serve must refuse to start, never fall back to unauthenticated");
            Assert.That(stderr.ToString(), Does.Contain("refuses to start"));
            Assert.That(stderr.ToString(), Does.Not.Contain(TokenUpper).IgnoreCase);
        }

        // ---- 6.2 bridge: ResolveBearerToken -----------------------------------------------------------

        [Test]
        public void ResolveBearerToken_OneLiveStampAndFile_ReturnsIt()
        {
            PublishSession(FakeRevitPid, StampOnlyPort, Token);

            Assert.That(McpClientUpstream.ResolveBearerToken(StampOnlyPort, LiveRevit(FakeRevitPid)), Is.EqualTo(Token));
        }

        [Test]
        public void ResolveBearerToken_StalePid_Throws()
        {
            PublishSession(FakeRevitPid, StampOnlyPort, Token);

            var ex = Assert.Throws<InvalidOperationException>(() => McpClientUpstream.ResolveBearerToken(StampOnlyPort, LiveRevit(9999)));

            Assert.That(ex!.Message, Does.Contain("no unique live Revit session"));
            Assert.That(ex.Message, Does.Not.Contain(Token).IgnoreCase);
        }

        [Test]
        public void ResolveBearerToken_TwoLiveStampsSamePort_Throws()
        {
            PublishSession(FakeRevitPid, StampOnlyPort, Token);
            PublishSession(FakeRevitPid + 1, StampOnlyPort, OtherToken);

            var ex = Assert.Throws<InvalidOperationException>(
                () => McpClientUpstream.ResolveBearerToken(StampOnlyPort, LiveRevit(FakeRevitPid, FakeRevitPid + 1)));

            Assert.That(ex!.Message, Does.Contain("no unique live Revit session"));
            Assert.That(ex.Message, Does.Contain("found 2"));
            Assert.That(ex.Message, Does.Not.Contain(Token).IgnoreCase);
            Assert.That(ex.Message, Does.Not.Contain(OtherToken).IgnoreCase);
        }

        [Test]
        public void ResolveBearerToken_NoStamp_Throws()
        {
            WriteTokenFile(FakeRevitPid, Token);

            var ex = Assert.Throws<InvalidOperationException>(() => McpClientUpstream.ResolveBearerToken(StampOnlyPort, LiveRevit(FakeRevitPid)));

            Assert.That(ex!.Message, Does.Contain("no unique live Revit session"));
            Assert.That(ex.Message, Does.Not.Contain(Token).IgnoreCase);
        }

        [Test]
        public void ResolveBearerToken_StampForAnotherPort_Throws()
        {
            PublishSession(FakeRevitPid, StampOnlyPort + 1, Token);

            var ex = Assert.Throws<InvalidOperationException>(() => McpClientUpstream.ResolveBearerToken(StampOnlyPort, LiveRevit(FakeRevitPid)));

            Assert.That(ex!.Message, Does.Contain("no unique live Revit session"));
        }

        [TestCase(0)]
        [TestCase(-1)]
        [TestCase(65536)]
        public void ResolveBearerToken_PortOutOfRange_Throws_EvenWhenAStampAdvertisesIt(int port)
        {
            // McpPort is 0 in a stamp while the server is off: port 0 must never select a session's token.
            PublishSession(FakeRevitPid, port, Token);

            Assert.Throws<ArgumentOutOfRangeException>(() => McpClientUpstream.ResolveBearerToken(port, LiveRevit(FakeRevitPid)));
        }

        [Test]
        public void ResolveBearerToken_NullLister_Throws()
        {
            Assert.Throws<ArgumentNullException>(() => McpClientUpstream.ResolveBearerToken(StampOnlyPort, null!));
        }

        [Test]
        public void ResolveBearerToken_NoTokenFile_Throws()
        {
            PublishSession(FakeRevitPid, StampOnlyPort, token: null);

            var ex = Assert.Throws<InvalidOperationException>(() => McpClientUpstream.ResolveBearerToken(StampOnlyPort, LiveRevit(FakeRevitPid)));

            Assert.That(ex!.Message, Does.Contain("not found"));
            Assert.That(ex.Message, Does.Contain(TokenPath(FakeRevitPid)));
            Assert.That(ex.Message, Does.Contain("restart Revit"));
        }

        [Test]
        public void ResolveBearerToken_MalformedFile_Throws_WithoutQuotingIt()
        {
            PublishSession(FakeRevitPid, StampOnlyPort, new string('Z', 64));

            var ex = Assert.Throws<InvalidOperationException>(() => McpClientUpstream.ResolveBearerToken(StampOnlyPort, LiveRevit(FakeRevitPid)));

            Assert.That(ex!.Message, Does.Contain("malformed"));
            Assert.That(ex.Message, Does.Not.Contain("ZZZZ"));
        }

        [TestCase("newline")]
        [TestCase("bom")]
        public void ResolveBearerToken_TokenWithTrailingNewlineOrBom_IsMalformed(string variant)
        {
            PublishSession(FakeRevitPid, StampOnlyPort, token: null);
            var bytes = variant == "bom"
                ? new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.ASCII.GetBytes(Token)).ToArray()
                : Encoding.ASCII.GetBytes(Token + "\n");
            File.WriteAllBytes(TokenPath(FakeRevitPid), bytes);

            var ex = Assert.Throws<InvalidOperationException>(() => McpClientUpstream.ResolveBearerToken(StampOnlyPort, LiveRevit(FakeRevitPid)));

            Assert.That(ex!.Message, Does.Contain("malformed"));
            Assert.That(ex.Message, Does.Not.Contain(Token).IgnoreCase);
        }

        [Test]
        public void ResolveBearerToken_IgnoresEnvVar()
        {
            PublishSession(FakeRevitPid, StampOnlyPort, token: null);
            var originalEnv = Environment.GetEnvironmentVariable(SessionToken.EnvVarName);
            try
            {
                Environment.SetEnvironmentVariable(SessionToken.EnvVarName, Token);
                SessionToken.EnvOverride = name => name == SessionToken.EnvVarName ? Token : null;

                var ex = Assert.Throws<InvalidOperationException>(
                    () => McpClientUpstream.ResolveBearerToken(StampOnlyPort, LiveRevit(FakeRevitPid)));

                Assert.That(ex!.Message, Does.Contain("not found"));
                Assert.That(ex.Message, Does.Not.Contain(Token).IgnoreCase);
            }
            finally
            {
                Environment.SetEnvironmentVariable(SessionToken.EnvVarName, originalEnv);
                SessionToken.EnvOverride = _originalEnvOverride;
            }
        }

        // ---- 6.2 bridge: what goes on the wire --------------------------------------------------------

        [Test]
        public async Task ConnectAsync_SendsBearer_AndRereadsTheFileEachAttempt()
        {
            await using var capture = await HeaderCaptureServer.StartAsync(async context =>
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsync("nope");
            });
            PublishSession(FakeRevitPid, capture.Port, Token);

            var first = await CatchConnectAsync(capture.Port);

            Assert.That(first, Is.InstanceOf<HttpRequestException>(), first.ToString());
            Assert.That(((HttpRequestException)first).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(capture.Authorizations(), Is.Not.Empty);
            Assert.That(capture.Authorizations(), Is.All.EqualTo("Bearer " + Token));

            // The file is rewritten (token rotation / a fixed file): the next attempt re-reads it.
            capture.Clear();
            WriteTokenFile(FakeRevitPid, OtherToken);

            var second = await CatchConnectAsync(capture.Port);

            Assert.That(second, Is.InstanceOf<HttpRequestException>(), second.ToString());
            Assert.That(capture.Authorizations(), Is.Not.Empty);
            Assert.That(capture.Authorizations(), Is.All.EqualTo("Bearer " + OtherToken));
            Assert.That(first.Message + second.Message, Does.Not.Contain(Token).IgnoreCase);
            Assert.That(second.Message, Does.Not.Contain(OtherToken).IgnoreCase);
        }

        [Test]
        public async Task ConnectAsync_NoTokenFile_OpensNoConnection()
        {
            using var counter = ConnectionCounter.Start();
            PublishSession(FakeRevitPid, counter.Port, token: null);

            var ex = await CatchConnectAsync(counter.Port);

            Assert.That(ex, Is.InstanceOf<InvalidOperationException>(), ex.ToString());
            Assert.That(ex.Message, Does.Contain("no usable session token"));
            Assert.That(ex.Message, Does.Not.Match("[0-9a-fA-F]{64}"));
            Assert.That(counter.ContactCount, Is.EqualTo(0), "with no token nothing may be sent - not even a connection");
        }

        [Test]
        public async Task ConnectAsync_ServerEchoesTheBearer_ExceptionNeverCarriesIt()
        {
            // A same-user squatter on the MCP port (or a buggy server) puts what it was sent into its error body;
            // the SDK quotes that body in the exception message, which BridgeCore logs and returns to the client.
            await using var capture = await HeaderCaptureServer.StartAsync(async context =>
            {
                var sent = context.Request.Headers["Authorization"].ToString();
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsync("you sent " + sent + " / " + sent.ToUpperInvariant());
            });
            PublishSession(FakeRevitPid, capture.Port, Token);

            var ex = await CatchConnectAsync(capture.Port);

            Assert.That(capture.Authorizations(), Is.Not.Empty, "sanity: the server got the bearer");
            Assert.That(ex, Is.InstanceOf<HttpRequestException>(), ex.GetType().Name);
            Assert.That(((HttpRequestException)ex).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            for (Exception? e = ex; e != null; e = e.InnerException)
            {
                Assert.That(e.Message, Does.Not.Contain(Token).IgnoreCase);
            }
        }

        [Test]
        public async Task ConnectAsync_ConfiguredProxy_IsNeverUsed()
        {
            // HTTP_PROXY / ALL_PROXY are read once per process into HttpClient.DefaultProxy, so set that object
            // (never the env vars) and always restore it - the HttpTransportTests.ConfiguredProxy_IsNeverUsed pattern.
            using var proxy = ConnectionCounter.Start();
            PublishSession(FakeRevitPid, _port, Token);

            var original = HttpClient.DefaultProxy;
            try
            {
                HttpClient.DefaultProxy = new FixedProxy(new Uri($"http://127.0.0.1:{proxy.Port}/"));

                using var cts = new CancellationTokenSource(ConnectTimeout);
                await using var upstream = await McpClientUpstream.ConnectAsync(_port, LiveRevit(FakeRevitPid), cts.Token);
                var tools = await upstream.ListToolsAsync(cts.Token);

                Assert.That(tools.Count, Is.EqualTo(19), "the bridge reached the real server directly, with the bearer");
            }
            finally
            {
                HttpClient.DefaultProxy = original;
            }

            Assert.That(proxy.ContactCount, Is.EqualTo(0), "the proxy must never see the request (or its bearer)");
        }

        [TestCase(302)]
        [TestCase(307)]
        public async Task ConnectAsync_Redirect_IsNeverFollowed_AndTheTargetIsNeverContacted(int status)
        {
            using var target = ConnectionCounter.Start();
            await using var capture = await HeaderCaptureServer.StartAsync(context =>
            {
                context.Response.StatusCode = status;
                context.Response.Headers["Location"] = $"http://127.0.0.1:{target.Port}/elsewhere";
                return Task.CompletedTask;
            });
            PublishSession(FakeRevitPid, capture.Port, Token);

            var ex = await CatchConnectAsync(capture.Port);

            Assert.That(capture.Authorizations(), Is.Not.Empty.And.All.EqualTo("Bearer " + Token), "sanity: the first hop got the bearer");
            Assert.That(target.ContactCount, Is.EqualTo(0), "the Location target must never be contacted");
            Assert.That(ex.Message, Does.Not.Contain(Token).IgnoreCase);
        }

        private async Task<Exception> CatchConnectAsync(int port)
        {
            using var cts = new CancellationTokenSource(ConnectTimeout);
            try
            {
                var upstream = await McpClientUpstream.ConnectAsync(port, LiveRevit(FakeRevitPid), cts.Token);
                await upstream.DisposeAsync();
            }
            catch (Exception ex)
            {
                return ex;
            }

            Assert.Fail("ConnectAsync was expected to throw");
            return null!;
        }

        // ---- capture helpers --------------------------------------------------------------------------

        /// <summary>A loopback Kestrel listener on an OS-chosen port that records every Authorization value it receives.</summary>
        private sealed class HeaderCaptureServer : IAsyncDisposable
        {
            private readonly WebApplication _app;
            private readonly List<string?> _authorizations = new List<string?>();

            private HeaderCaptureServer(WebApplication app)
            {
                _app = app;
            }

            public int Port { get; private set; }

            public static async Task<HeaderCaptureServer> StartAsync(Func<HttpContext, Task> respond)
            {
                var builder = WebApplication.CreateBuilder(new string[0]);
                builder.Logging.ClearProviders();
                builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
                var app = builder.Build();
                var server = new HeaderCaptureServer(app);

                app.Use(async (HttpContext context, RequestDelegate next) =>
                {
                    var value = context.Request.Headers["Authorization"].ToString();
                    lock (server._authorizations)
                    {
                        server._authorizations.Add(value.Length == 0 ? null : value);
                    }

                    await respond(context);
                });

                await app.StartAsync();
                server.Port = BoundPort(app);
                return server;
            }

            public List<string?> Authorizations()
            {
                lock (_authorizations)
                {
                    return new List<string?>(_authorizations);
                }
            }

            public void Clear()
            {
                lock (_authorizations)
                {
                    _authorizations.Clear();
                }
            }

            public async ValueTask DisposeAsync()
            {
                await _app.StopAsync();
                await _app.DisposeAsync();
            }
        }

        /// <summary>A raw loopback TCP endpoint (OS-chosen port) that counts connections: a proxy or redirect target that must never be contacted.</summary>
        private sealed class ConnectionCounter : IDisposable
        {
            private readonly TcpListener _listener;
            private int _contacts;

            private ConnectionCounter(TcpListener listener)
            {
                _listener = listener;
                Port = ((IPEndPoint)listener.LocalEndpoint).Port;
                _ = Task.Run(LoopAsync);
            }

            public int Port { get; }

            public int ContactCount => Volatile.Read(ref _contacts);

            public static ConnectionCounter Start()
            {
                var listener = new TcpListener(IPAddress.Loopback, 0);
                listener.Start();
                return new ConnectionCounter(listener);
            }

            private async Task LoopAsync()
            {
                while (true)
                {
                    TcpClient client;
                    try
                    {
                        client = await _listener.AcceptTcpClientAsync();
                    }
                    catch (Exception ex) when (ex is ObjectDisposedException || ex is SocketException || ex is InvalidOperationException)
                    {
                        return;
                    }

                    Interlocked.Increment(ref _contacts);
                    client.Close();
                }
            }

            public void Dispose() => _listener.Stop();
        }

        private sealed class FixedProxy : IWebProxy
        {
            private readonly Uri _proxy;

            public FixedProxy(Uri proxy)
            {
                _proxy = proxy;
            }

            public ICredentials? Credentials { get; set; }

            public Uri GetProxy(Uri destination) => _proxy;

            public bool IsBypassed(Uri host) => false;
        }
    }
}
