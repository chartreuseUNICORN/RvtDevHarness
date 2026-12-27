using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using NUnit.Framework;
using RvtDevHarness.Cli;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// Drives the real <see cref="HttpTransport"/> against a real loopback <see cref="HttpListener"/>
    /// serving canned responses — so the wire format, the status-code handling and the exit-code mapping
    /// are exercised end to end rather than mocked.
    /// </summary>
    [TestFixture]
    public class HttpTransportTests
    {
        private HttpListener? _listener;
        private Thread? _thread;
        private int _port;
        private string _responseBody = string.Empty;
        private int _statusCode = 200;

        private string? _lastPath;
        private string? _lastMethod;
        private string? _lastBody;
        private string[]? _lastTokenValues;

        // Audit-fix additions: a redirect target, and a responder that builds the reply from the received
        // token header + body (an echoing peer). _lastResponse is what was actually sent back.
        private string? _location;
        private Func<string?, string?, string>? _responder;
        private string? _lastResponse;

        private static readonly string Hex = new string('a', 64);
        private static readonly string OtherHex = new string('b', 64);

        private string _sessionDir = string.Empty;
        private string? _originalBaseDir;
        private Func<string, string?>? _originalEnv;

        [SetUp]
        public void SetUp()
        {
            _responseBody = string.Empty;
            _statusCode = 200;
            _lastPath = null;
            _lastMethod = null;
            _lastBody = null;
            _lastTokenValues = null;
            _location = null;
            _responder = null;
            _lastResponse = null;

            // WP-1.3a: the transport looks up a session token; keep every test off the real
            // %LOCALAPPDATA%\RvtDevHarness and off the developer's real RVTHARNESS_TOKEN.
            _sessionDir = Path.Combine(Path.GetTempPath(), "rvt-st-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_sessionDir);
            _originalBaseDir = SessionStamp.BaseDirOverride;
            _originalEnv = SessionToken.EnvOverride;
            SessionStamp.BaseDirOverride = _sessionDir;
            SessionToken.EnvOverride = _ => null;

            for (var candidate = 55210; candidate < 55260; candidate++)
            {
                var listener = new HttpListener();
                listener.Prefixes.Add($"http://127.0.0.1:{candidate}/");
                try
                {
                    listener.Start();
                }
                catch (HttpListenerException ex)
                {
                    ((IDisposable)listener).Dispose();
                    if (ex.ErrorCode == 5)
                    {
                        // Access denied: this machine needs a `netsh http add urlacl` reservation to bind
                        // a loopback prefix unelevated. Nothing to test here, and nothing to fail either.
                        Assert.Ignore("HttpListener cannot bind a loopback prefix on this machine (needs a URL ACL).");
                    }
                    continue;
                }

                _listener = listener;
                _port = candidate;
                break;
            }

            Assert.That(_listener, Is.Not.Null, "No free loopback port in the test range.");

            _thread = new Thread(Serve) { IsBackground = true };
            _thread.Start();
        }

        [TearDown]
        public void TearDown()
        {
            SessionStamp.BaseDirOverride = _originalBaseDir;
            SessionToken.EnvOverride = _originalEnv;
            try { Directory.Delete(_sessionDir, recursive: true); } catch (Exception) { /* best effort */ }

            if (_listener != null)
            {
                _listener.Stop();
                ((IDisposable)_listener).Dispose();
                _listener = null;
            }
            _thread?.Join(TimeSpan.FromSeconds(2));
        }

        private void Serve()
        {
            while (_listener != null && _listener.IsListening)
            {
                HttpListenerContext context;
                try
                {
                    context = _listener.GetContext();
                }
                catch (Exception)
                {
                    return; // listener stopped
                }

                _lastPath = context.Request.Url?.AbsolutePath;
                _lastMethod = context.Request.HttpMethod;
                _lastTokenValues = context.Request.Headers.GetValues("X-RvtHarness-Token");
                using (var reader = new System.IO.StreamReader(context.Request.InputStream, Encoding.UTF8))
                {
                    _lastBody = reader.ReadToEnd();
                }

                var reply = _responder != null
                    ? _responder(_lastTokenValues == null ? null : string.Join(",", _lastTokenValues), _lastBody)
                    : _responseBody;
                _lastResponse = reply;
                if (_location != null)
                {
                    context.Response.RedirectLocation = _location;
                }

                var bytes = Encoding.UTF8.GetBytes(reply);
                context.Response.StatusCode = _statusCode;
                context.Response.ContentType = "application/json";
                context.Response.ContentLength64 = bytes.Length;
                context.Response.OutputStream.Write(bytes, 0, bytes.Length);
                context.Response.Close();
            }
        }

        private static TimeSpan Timeout => TimeSpan.FromSeconds(10);

        private static RunRequest SampleRequest() => new RunRequest
        {
            Id = "abcd1234",
            Op = Ops.Query,
            AssemblyPath = @"C:\scratch\RvtSnippet.dll",
            FullClassName = "RvtDevHarness.Eval.Snippet",
            TimeoutMs = 30000,
        };

        /// <summary>A port nothing is listening on, so a connect attempt is refused immediately.</summary>
        private static int ClosedPort()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            return port;
        }

        [Test]
        public void Ping_ParsesThePingResult()
        {
            _responseBody = new PingResultResponse
            {
                Id = "p1",
                Ok = true,
                Pid = 4321,
                RevitVersion = "2024",
                ShimVersion = "1.2.3",
                GateOpen = true,
                SaveGuardActive = true,
                HttpPort = _port,
            }.Encode();

            var ping = new HttpTransport().Ping(_port, Timeout, out var problem);

            Assert.That(problem, Is.Null);
            Assert.That(ping, Is.Not.Null);
            Assert.That(ping!.Pid, Is.EqualTo(4321));
            Assert.That(ping.RevitVersion, Is.EqualTo("2024"));
            Assert.That(ping.GateOpen, Is.True);
            Assert.That(ping.SaveGuardActive, Is.True);
            Assert.That(ping.HttpPort, Is.EqualTo(_port));
            Assert.That(_lastMethod, Is.EqualTo("GET"));
            Assert.That(_lastPath, Is.EqualTo("/ping"));
        }

        [Test]
        public void Ping_NonJsonBody_ReportsAProblem()
        {
            _responseBody = "<html>nope</html>";

            var ping = new HttpTransport().Ping(_port, Timeout, out var problem);

            Assert.That(ping, Is.Null);
            Assert.That(problem, Is.Not.Null);
        }

        [Test]
        public void Ping_ClosedPort_ReportsUnreachable()
        {
            var ping = new HttpTransport().Ping(ClosedPort(), Timeout, out var problem);

            Assert.That(ping, Is.Null);
            Assert.That(problem, Does.Contain("not reachable"));
        }

        [Test]
        public void Execute_PostsTheRequestJsonAndMapsAnOkResult()
        {
            _responseBody = new RunResultResponse
            {
                Id = "abcd1234",
                Op = Ops.Query,
                Ok = true,
                RevitResult = "Succeeded",
                Message = "{\"title\":\"Project1\"}",
                Stamp = "s-1",
                DurationMs = 7,
            }.Encode();

            var result = new HttpTransport().Execute(_port, "/query", SampleRequest(), Timeout);

            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.Ok));
            Assert.That(result.Result, Is.Not.Null);
            Assert.That(result.Result!.Message, Is.EqualTo("{\"title\":\"Project1\"}"));
            Assert.That(result.Result.Stamp, Is.EqualTo("s-1"));
            Assert.That(_lastMethod, Is.EqualTo("POST"));
            Assert.That(_lastPath, Is.EqualTo("/query"));

            var sent = PipeRequest.Parse(_lastBody!) as RunRequest;
            Assert.That(sent, Is.Not.Null);
            Assert.That(sent!.Op, Is.EqualTo(Ops.Query));
            Assert.That(sent.FullClassName, Is.EqualTo("RvtDevHarness.Eval.Snippet"));
            Assert.That(sent.TimeoutMs, Is.EqualTo(30000));
        }

        [Test]
        public void Execute_NotOkResult_MapsToFailure()
        {
            _responseBody = new RunResultResponse { Op = Ops.Eval, Ok = false, RevitResult = "Failed" }.Encode();

            var result = new HttpTransport().Execute(_port, "/eval", SampleRequest(), Timeout);

            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.Failure));
        }

        [TestCase(ErrorCodes.GateClosed, ExitCodes.GateClosed)]
        [TestCase(ErrorCodes.Busy, ExitCodes.BusyOrTimeout)]
        [TestCase(ErrorCodes.Timeout, ExitCodes.BusyOrTimeout)]
        [TestCase(ErrorCodes.Version, ExitCodes.UsageOrConfig)]
        [TestCase(ErrorCodes.TypeNotFound, ExitCodes.Failure)]
        public void Execute_ErrorResponse_UsesTheSharedExitCodeMapping(string code, int expectedExit)
        {
            _responseBody = new ErrorResponse { Code = code, Message = "nope" }.Encode();

            var result = new HttpTransport().Execute(_port, "/eval", SampleRequest(), Timeout);

            Assert.That(result.ExitCode, Is.EqualTo(expectedExit));
            Assert.That(result.Error, Is.Not.Null);
            Assert.That(result.Error!.Code, Is.EqualTo(code));
        }

        [Test]
        public void Execute_ErrorResponseWithNon200Status_IsStillParsed()
        {
            _statusCode = 400;
            _responseBody = new ErrorResponse { Code = ErrorCodes.Version, Message = "bad protocol version" }.Encode();

            var result = new HttpTransport().Execute(_port, "/query", SampleRequest(), Timeout);

            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.UsageOrConfig));
            // WP-1.3a appends the lockstep hint to `version` errors; the shim's own text still leads.
            Assert.That(result.Error!.Message, Does.StartWith("bad protocol version"));
        }

        [Test]
        public void Execute_NonJsonBody_IsATransportProblem()
        {
            _responseBody = "not json at all";

            var result = new HttpTransport().Execute(_port, "/query", SampleRequest(), Timeout);

            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.BusyOrTimeout));
            Assert.That(result.TransportProblem, Is.Not.Null);
        }

        [Test]
        public void Execute_AConnectionLostAfterTheRequest_MayHaveRun()
        {
            var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            listener.Start();
            var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
            var server = System.Threading.Tasks.Task.Run(() =>
            {
                using var client = listener.AcceptTcpClient();
                client.GetStream().Read(new byte[4096], 0, 4096);
            });
            try
            {
                var result = new HttpTransport().Execute(port, "/eval", new RunRequest { Id = "x", Op = Ops.Eval }, TimeSpan.FromSeconds(10));
                Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.NoShimPipe));
                Assert.That(result.MayHaveRun, Is.True);
                server.Wait();
            }
            finally
            {
                listener.Stop();
            }
        }

        [Test]
        public void Execute_ClosedPort_MapsToNoShimPipe()
        {
            var result = new HttpTransport().Execute(ClosedPort(), "/query", SampleRequest(), Timeout);

            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.NoShimPipe));
            Assert.That(result.MayHaveRun, Is.False);
            Assert.That(result.TransportProblem, Does.Contain("not reachable"));
        }

        // ---- WP-1.3a: session token header, exit 10/11, minimal ping -------------------------------------

        private void PublishSession(string tokenHex)
        {
            new SessionStamp { Pid = 4242, HttpPort = _port }.Save();
            File.WriteAllBytes(Path.Combine(_sessionDir, "4242.token"), new UTF8Encoding(false).GetBytes(tokenHex));
        }

        private static void SetEnvToken(string hex)
        {
            SessionToken.EnvOverride = n => n == "RVTHARNESS_TOKEN" ? hex : null;
        }

        private void QueueOkResult()
        {
            _responseBody = new RunResultResponse { Op = Ops.Query, Ok = true, RevitResult = "Succeeded" }.Encode();
        }

        [Test]
        public void Execute_SendsTokenHeader_AndBodyHasNoToken()
        {
            PublishSession(Hex);
            QueueOkResult();
            var request = SampleRequest();

            var result = new HttpTransport().Execute(_port, "/query", request, Timeout);

            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.Ok));
            Assert.That(_lastTokenValues, Is.EqualTo(new[] { Hex }));
            Assert.That(((RunRequest)PipeRequest.Parse(_lastBody!)).Token, Is.Null);
            Assert.That(_lastBody, Does.Not.Contain(Hex));
            Assert.That(_lastBody, Does.Not.Contain("\"token\""));
            Assert.That(request.Token, Is.Null);
        }

        [Test]
        public void Execute_NoStampNoEnv_SendsNoHeader()
        {
            QueueOkResult();

            var result = new HttpTransport().Execute(_port, "/query", SampleRequest(), Timeout);

            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.Ok));
            Assert.That(_lastTokenValues, Is.Null);
        }

        [Test]
        public void Execute_EnvFallback_SendsEnvToken()
        {
            SetEnvToken(OtherHex);
            QueueOkResult();

            new HttpTransport().Execute(_port, "/query", SampleRequest(), Timeout);

            Assert.That(_lastTokenValues, Is.EqualTo(new[] { OtherHex }));
            Assert.That(_lastBody, Does.Not.Contain(OtherHex));
        }

        [Test]
        public void Execute_FileBeatsEnv()
        {
            PublishSession(Hex);
            SetEnvToken(OtherHex);
            QueueOkResult();

            new HttpTransport().Execute(_port, "/query", SampleRequest(), Timeout);

            Assert.That(_lastTokenValues, Is.EqualTo(new[] { Hex }));
        }

        [Test]
        public void Execute_CallerRequestToken_IsUsedAndRestoredToNull()
        {
            PublishSession(Hex);
            QueueOkResult();
            var request = SampleRequest();
            request.Token = OtherHex;

            new HttpTransport().Execute(_port, "/query", request, Timeout);

            Assert.That(_lastTokenValues, Is.EqualTo(new[] { OtherHex }));
            Assert.That(_lastBody, Does.Not.Contain(OtherHex), "the HTTP carrier is the header only");
            Assert.That(request.Token, Is.EqualTo(OtherHex), "the caller's token is left as it was");
        }

        [Test]
        public void Execute_CallerRequestToken_NotHex_IsNotSent_AndNotEchoed()
        {
            QueueOkResult();
            var request = SampleRequest();
            request.Token = "not valid\r\nX-Injected: 1";

            var result = new HttpTransport().Execute(_port, "/query", request, Timeout);

            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.Ok));
            Assert.That(_lastTokenValues, Is.Null);
            Assert.That(_lastBody, Does.Not.Contain("Injected"));
        }

        [Test]
        public void Execute_401Unauthorized_MapsToExit10_WithHint()
        {
            _statusCode = 401;
            _responseBody = new ErrorResponse { Code = ErrorCodes.Unauthorized, Message = "missing or invalid X-RvtHarness-Token" }.Encode();

            var result = new HttpTransport().Execute(_port, "/query", SampleRequest(), Timeout);

            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.Unauthorized));
            Assert.That(result.Error!.Code, Is.EqualTo("unauthorized"));
            Assert.That(result.Error.Message, Does.Contain("lockstep"));
            Assert.That(result.Error.Message, Does.Contain("Token source:"));
            Assert.That(result.Error.Message, Does.Contain("no token was sent"));
        }

        [Test]
        public void Execute_401WithEnvToken_NamesTheEnvSource_NotTheToken()
        {
            SetEnvToken(Hex);
            _statusCode = 401;
            _responseBody = new ErrorResponse { Code = ErrorCodes.Unauthorized, Message = "missing or invalid X-RvtHarness-Token" }.Encode();

            var result = new HttpTransport().Execute(_port, "/query", SampleRequest(), Timeout);

            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.Unauthorized));
            Assert.That(result.Error!.Message, Does.Contain("env RVTHARNESS_TOKEN"));
            Assert.That(result.Error.Message, Does.Not.Contain(Hex));
        }

        [Test]
        public void Execute_PyHostUnavailable_MapsTo11()
        {
            _responseBody = new ErrorResponse { Code = ErrorCodes.PyHostUnavailable, Message = "no python host" }.Encode();

            var result = new HttpTransport().Execute(_port, "/eval", SampleRequest(), Timeout);

            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.PyHostUnavailable));
            Assert.That(result.Error!.Message, Is.EqualTo("no python host"));
        }

        [Test]
        public void Execute_VersionError_AppendsHint()
        {
            _statusCode = 400;
            _responseBody = new ErrorResponse { Code = ErrorCodes.Version, Message = "bad protocol version" }.Encode();

            var result = new HttpTransport().Execute(_port, "/query", SampleRequest(), Timeout);

            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.UsageOrConfig));
            Assert.That(result.Error!.Message, Does.StartWith("bad protocol version"));
            Assert.That(result.Error.Message, Does.Contain("protocol v" + ProtocolConstants.Version));
            Assert.That(result.Error.Message, Does.Contain("lockstep"));
        }

        [Test]
        public void Execute_Denied_StaysBusyOrTimeout()
        {
            _statusCode = 403;
            _responseBody = new ErrorResponse { Code = ErrorCodes.Denied, Message = "Origin header present" }.Encode();

            var result = new HttpTransport().Execute(_port, "/query", SampleRequest(), Timeout);

            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.BusyOrTimeout));
        }

        [Test]
        public void Ping_SendsTokenHeader()
        {
            PublishSession(Hex);
            _responseBody = new PingResultResponse { Id = "p1", Ok = true, Pid = 4242, HttpPort = _port }.Encode();

            var ping = new HttpTransport().Ping(_port, Timeout, out var problem);

            Assert.That(problem, Is.Null);
            Assert.That(ping, Is.Not.Null);
            Assert.That(ping!.Pid, Is.EqualTo(4242));
            Assert.That(_lastMethod, Is.EqualTo("GET"));
            Assert.That(_lastTokenValues, Is.EqualTo(new[] { Hex }));
        }

        [Test]
        public void Ping_NoTokenSource_SendsNoHeader()
        {
            _responseBody = new PingResultResponse { Id = "p1", Ok = true, Pid = 4242, HttpPort = _port }.Encode();

            new HttpTransport().Ping(_port, Timeout, out _);

            Assert.That(_lastTokenValues, Is.Null);
        }

        [Test]
        public void Ping_MinimalBody_ReportsNotAuthenticated()
        {
            _responseBody = "{\"ok\":true,\"v\":2}";

            var ping = new HttpTransport().Ping(_port, Timeout, out var problem);

            Assert.That(ping, Is.Null);
            Assert.That(problem, Does.Contain("minimal unauthenticated reply (protocol v2)"));
            Assert.That(problem, Does.Contain("did not accept the session token"));
            Assert.That(problem, Does.Contain("Token source:"));
            Assert.That(problem, Does.Not.Contain("Malformed"));
            Assert.That(problem, Does.Not.Contain("shim speaks protocol"), "same version: no skew sentence");
        }

        [Test]
        public void Ping_MinimalBody_WithTokenSent_ProblemDoesNotContainTheToken()
        {
            PublishSession(Hex);
            _responseBody = "{\"ok\":true,\"v\":2}";

            var ping = new HttpTransport().Ping(_port, Timeout, out var problem);

            Assert.That(ping, Is.Null);
            Assert.That(_lastTokenValues, Is.EqualTo(new[] { Hex }), "sanity: a token was sent");
            Assert.That(problem, Does.Contain("Token source: file"));
            Assert.That(problem, Does.Not.Contain(Hex));
        }

        [Test]
        public void Ping_MinimalBody_OtherVersion_NamesBothVersions()
        {
            _responseBody = "{\"ok\":true,\"v\":9}";

            var ping = new HttpTransport().Ping(_port, Timeout, out var problem);

            Assert.That(ping, Is.Null);
            Assert.That(problem, Does.Contain("(protocol v9)"));
            Assert.That(problem, Does.Contain("shim speaks protocol v9, this CLI v2"));
        }

        [Test]
        public void Ping_BodyWithoutTypeAndWithoutOk_StillMalformed()
        {
            _responseBody = "{\"x\":1}";

            var ping = new HttpTransport().Ping(_port, Timeout, out var problem);

            Assert.That(ping, Is.Null);
            Assert.That(problem, Does.Contain("Malformed /ping response"));
        }

        [TestCase("{\"ok\":false,\"v\":2}")]
        [TestCase("{\"ok\":true}")]
        [TestCase("{\"ok\":true,\"v\":\"2\"}")]
        [TestCase("{\"type\":\"result\",\"ok\":true,\"v\":2}")]
        [TestCase("<html>")]
        [TestCase("[1,2]")]
        // Audit F8: a non-integral or out-of-int-range v is not a protocol version.
        [TestCase("{\"ok\":true,\"v\":2.9}")]
        [TestCase("{\"ok\":true,\"v\":0.5}")]
        [TestCase("{\"ok\":true,\"v\":1e30}")]
        [TestCase("{\"ok\":true,\"v\":-1e30}")]
        [TestCase("{\"ok\":true,\"v\":2147483648}")]
        [TestCase("{\"ok\":true,\"v\":-2147483649}")]
        [TestCase("{\"ok\":true,\"v\":2147483648.0}")]
        public void IsMinimalPing_OtherShapes_AreNot(string body)
        {
            Assert.That(HttpTransport.IsMinimalPing(body, out _), Is.False);
        }

        [Test]
        public void IsMinimalPing_AcceptsIntegerAndDoubleVersions()
        {
            Assert.That(HttpTransport.IsMinimalPing("{\"ok\":true,\"v\":2}", out var a), Is.True);
            Assert.That(a, Is.EqualTo(2));
            Assert.That(HttpTransport.IsMinimalPing("{\"ok\":true,\"v\":3.0}", out var b), Is.True);
            Assert.That(b, Is.EqualTo(3));
            Assert.That(HttpTransport.IsMinimalPing("{\"ok\":true,\"v\":2e0}", out var c), Is.True);
            Assert.That(c, Is.EqualTo(2));
            Assert.That(HttpTransport.IsMinimalPing("{\"ok\":true,\"v\":2147483647}", out var d), Is.True);
            Assert.That(d, Is.EqualTo(int.MaxValue));
        }

        [Test]
        public void Ping_FractionalMinimalVersion_IsNotReportedAsSameVersion()
        {
            _responseBody = "{\"ok\":true,\"v\":2.9}";

            var ping = new HttpTransport().Ping(_port, Timeout, out var problem);

            Assert.That(ping, Is.Null);
            Assert.That(problem, Does.Not.Contain("minimal unauthenticated reply"));
            Assert.That(problem, Does.Contain("Malformed /ping response"));
        }

        [Test]
        public void NoLeak_NoReturnedStringContainsTheToken()
        {
            // Run the three token-bearing failure paths with a real file token and collect every returned string.
            PublishSession(Hex);
            var seen = new System.Collections.Generic.List<string?>();

            _statusCode = 401;
            _responseBody = new ErrorResponse { Code = ErrorCodes.Unauthorized, Message = "missing or invalid X-RvtHarness-Token" }.Encode();
            var r1 = new HttpTransport().Execute(_port, "/query", SampleRequest(), Timeout);
            Assert.That(_lastTokenValues, Is.EqualTo(new[] { Hex }), "sanity: the token did go out");
            seen.Add(r1.Error!.Message);
            seen.Add(r1.Error.Encode());
            seen.Add(r1.TransportProblem);

            _statusCode = 200;
            _responseBody = "{\"ok\":true,\"v\":2}";
            new HttpTransport().Ping(_port, Timeout, out var problem);
            seen.Add(problem);

            _responseBody = "not json";
            var r2 = new HttpTransport().Execute(_port, "/query", SampleRequest(), Timeout);
            seen.Add(r2.TransportProblem);

            var r3 = new HttpTransport().Execute(ClosedPort(), "/query", SampleRequest(), Timeout);
            seen.Add(r3.TransportProblem);

            foreach (var s in seen)
            {
                Assert.That(s ?? string.Empty, Does.Not.Contain(Hex));
            }
        }

        // ---- WP-1.3a audit fixes: F1/F2 (no proxy, no redirect), F4 (no echoed token), F5/M6 ----------------

        [Test]
        public void CreateHandler_NeverUsesAProxy_NeverFollowsRedirects()
        {
            using var handler = HttpTransport.CreateHandler();

            Assert.That(handler.UseProxy, Is.False, "F1: the token header must never be handed to an environment proxy");
            Assert.That(handler.AllowAutoRedirect, Is.False, "F2: a 3xx must never re-send the token header elsewhere");
        }

        [TestCase(302, false)]
        [TestCase(307, false)]
        [TestCase(302, true)]
        public void Redirect_IsNeverFollowed_AndTheTargetIsNeverContacted(int status, bool ping)
        {
            PublishSession(Hex);
            using var target = CaptureServer.Start();
            _statusCode = status;
            _location = $"http://127.0.0.1:{target.Port}/elsewhere";
            _responseBody = string.Empty;

            string? text;
            if (ping)
            {
                var result = new HttpTransport().Ping(_port, Timeout, out var problem);
                Assert.That(result, Is.Null);
                text = problem;
            }
            else
            {
                var result = new HttpTransport().Execute(_port, "/query", SampleRequest(), Timeout);
                Assert.That(result.ExitCode, Is.Not.EqualTo(ExitCodes.Ok));
                text = result.TransportProblem ?? result.Error?.Message;
            }

            Assert.That(_lastTokenValues, Is.EqualTo(new[] { Hex }), "sanity: the first hop got the token");
            Assert.That(target.ContactCount, Is.EqualTo(0), "the Location target must never be contacted");
            Assert.That(text, Is.Not.Null.And.Not.Empty);
            Assert.That(text, Does.Not.Contain(Hex).IgnoreCase);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ConfiguredProxy_IsNeverUsed(bool ping)
        {
            // F1. HTTP_PROXY / http_proxy / ALL_PROXY are read ONCE per process into HttpClient.DefaultProxy, so
            // setting them here would be a no-op once any earlier test used a default HttpClient. Instead set the
            // object those variables populate, and always restore it. The env vars themselves are never touched.
            PublishSession(Hex);
            using var proxy = CaptureServer.Start();
            var original = HttpClient.DefaultProxy;
            try
            {
                HttpClient.DefaultProxy = new FixedProxy(new Uri($"http://127.0.0.1:{proxy.Port}/"));
                if (ping)
                {
                    _responseBody = new PingResultResponse { Id = "p1", Ok = true, Pid = 4242, HttpPort = _port }.Encode();
                    var result = new HttpTransport().Ping(_port, Timeout, out var problem);
                    Assert.That(problem, Is.Null);
                    Assert.That(result, Is.Not.Null);
                }
                else
                {
                    QueueOkResult();
                    var result = new HttpTransport().Execute(_port, "/query", SampleRequest(), Timeout);
                    Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.Ok));
                }
            }
            finally
            {
                HttpClient.DefaultProxy = original;
            }

            Assert.That(proxy.ContactCount, Is.EqualTo(0), "the proxy must never see the request (or its token header)");
            Assert.That(_lastTokenValues, Is.EqualTo(new[] { Hex }), "the request went direct to the loopback listener");
        }

        /// <summary>Every piece of server-derived text a <see cref="PipeClientResult"/> can carry to stdout / --json / MCP.</summary>
        private static List<string> ReturnedText(PipeClientResult r)
        {
            var all = new List<string> { r.TransportProblem ?? string.Empty };
            if (r.Error != null)
            {
                all.AddRange(new[] { r.Error.Encode(), r.Error.Id, r.Error.Code, r.Error.Message, r.Error.Stack ?? string.Empty, r.Error.RunId ?? string.Empty });
            }

            if (r.Result != null)
            {
                all.Add(r.Result.Encode());
            }

            if (r.Preview != null)
            {
                all.Add(r.Preview.Encode());
            }

            return all;
        }

        private static void AssertNoToken(PipeClientResult r, string token)
        {
            foreach (var text in ReturnedText(r))
            {
                Assert.That(text, Does.Not.Contain(token).IgnoreCase);
            }
        }

        [TestCase(ErrorCodes.Exception, false)]
        [TestCase(ErrorCodes.Version, false)]
        [TestCase(ErrorCodes.Unauthorized, false)]
        [TestCase(ErrorCodes.Exception, true)]
        public void EchoingPeer_ErrorReply_NeverReturnsTheToken(string code, bool callerToken)
        {
            // F4: a peer that reflects the received token header (and body) into every field of its error reply.
            PublishSession(Hex);
            var sent = callerToken ? OtherHex : Hex;
            _statusCode = code == ErrorCodes.Unauthorized ? 401 : 400;
            _responder = (header, body) => new ErrorResponse
            {
                Id = "id-" + header,
                Code = code,
                Message = "echo header=" + header + " HEADER=" + header?.ToUpperInvariant() + " body=" + body,
                Stack = "at " + header,
                RunId = header,
            }.Encode();
            var request = SampleRequest();
            if (callerToken)
            {
                request.Token = OtherHex;
            }

            var result = new HttpTransport().Execute(_port, "/query", request, Timeout);

            Assert.That(_lastTokenValues, Is.EqualTo(new[] { sent }), "sanity: the token went out");
            Assert.That(_lastResponse, Does.Contain(sent), "sanity: the peer echoed it back");
            Assert.That(result.Error, Is.Not.Null);
            Assert.That(result.Error!.Code, Is.EqualTo(code));
            Assert.That(result.ExitCode, Is.EqualTo(PipeClient.MapErrorExitCode(code)));
            AssertNoToken(result, sent);
            Assert.That(result.Error.Stack, Does.Contain(PipeClient.RedactedText), "scrubbed in place, not dropped");
        }

        [Test]
        public void EchoingPeer_RunAndPreviewResults_NeverReturnTheToken()
        {
            PublishSession(Hex);

            _responder = (header, _) => new RunResultResponse
            {
                Id = "id-" + header,
                Op = Ops.Query,
                Ok = true,
                RevitResult = header!,
                Message = "echo " + header,
                Stamp = header!,
                TempFolder = header,
                RunId = header,
            }.Encode();
            var run = new HttpTransport().Execute(_port, "/query", SampleRequest(), Timeout);
            Assert.That(_lastResponse, Does.Contain(Hex), "sanity: the peer echoed it back");
            Assert.That(run.ExitCode, Is.EqualTo(ExitCodes.Ok));
            Assert.That(run.Result, Is.Not.Null);
            AssertNoToken(run, Hex);

            _responder = (header, _) => new PreviewResultResponse
            {
                State = "awaiting-human",
                Label = header!,
                Message = "echo " + header,
                Failures = new List<string> { header! },
                // The element KEY is not field-scrubbed: only the literal scrub of the raw body covers it.
                Elements = new List<Dictionary<string, object?>> { new Dictionary<string, object?> { ["name"] = header, ["k-" + header] = 1L } },
            }.Encode();
            var preview = new HttpTransport().Execute(_port, "/preview", SampleRequest(), Timeout);
            Assert.That(_lastResponse, Does.Contain(Hex), "sanity: the peer echoed it back");
            Assert.That(preview.ExitCode, Is.EqualTo(ExitCodes.Ok));
            Assert.That(preview.Preview, Is.Not.Null);
            AssertNoToken(preview, Hex);
        }

        [TestCase("error")]
        [TestCase("result")]
        [TestCase("preview")]
        public void EchoingPeer_JsonEscapedEcho_IsRedactedFromTheParsedFields(string kind)
        {
            PublishSession(Hex);
            _responder = (_, _) => PipeClientTests.EscapedEchoReply(kind, Hex);

            var result = new HttpTransport().Execute(_port, kind == "preview" ? "/preview" : "/query", SampleRequest(), Timeout);

            Assert.That(_lastTokenValues, Is.EqualTo(new[] { Hex }), "sanity: the token went out");
            Assert.That(_lastResponse, Does.Not.Contain(Hex), "sanity: the raw body does not carry the literal token");
            Assert.That(result.Error?.Message ?? result.Result?.Message ?? result.Preview?.Message, Is.EqualTo("echo " + PipeClient.RedactedText));
            AssertNoToken(result, Hex);
        }

        [Test]
        public void EchoingPeer_PingResult_NeverReturnsTheToken()
        {
            // A literal echo: the scrub of the raw body covers it (the escaped shape is the WP-1.9d test below).
            PublishSession(Hex);
            _responder = (header, _) => new PingResultResponse
            {
                Id = "p-" + header,
                Ok = true,
                Pid = 4242,
                ShimVersion = header!,
                CoreStamp = "echo " + header,
                HttpPort = _port,
            }.Encode();

            var ping = new HttpTransport().Ping(_port, Timeout, out var problem);

            Assert.That(problem, Is.Null);
            Assert.That(ping, Is.Not.Null);
            Assert.That(_lastResponse, Does.Contain(Hex), "sanity: the peer echoed it back");
            Assert.That(ping!.Encode(), Does.Not.Contain(Hex).IgnoreCase);
        }

        [Test]
        public void EchoingPeer_PingError_ProblemDoesNotContainTheToken()
        {
            PublishSession(Hex);
            _responder = (header, _) => new ErrorResponse { Code = ErrorCodes.Exception, Message = "echo " + header }.Encode();

            var ping = new HttpTransport().Ping(_port, Timeout, out var problem);

            Assert.That(ping, Is.Null);
            Assert.That(_lastResponse, Does.Contain(Hex), "sanity: the peer echoed it back");
            Assert.That(problem, Does.StartWith("/ping returned an error [exception]: echo "));
            Assert.That(problem, Does.Not.Contain(Hex).IgnoreCase);
        }

        [Test]
        public void EchoingPeer_PingError_JsonEscapedEcho_IsRedactedFromTheParsedFields()
        {
            PublishSession(Hex);
            _responder = (_, _) => PipeClientTests.EscapedEchoReply("error", Hex);

            var ping = new HttpTransport().Ping(_port, Timeout, out var problem);

            Assert.That(ping, Is.Null);
            Assert.That(_lastResponse, Does.Not.Contain(Hex), "sanity: the raw body does not carry the literal token");
            Assert.That(problem, Is.EqualTo("/ping returned an error [exception]: echo " + PipeClient.RedactedText));
        }

        // ---- WP-1.9d: audit WP-1.3a re-audit R2 (escaped echoes in ping fields and parse-error text) --------------

        [Test]
        public void EchoingPeer_EscapedPingFields_AreRedactedFromTheParsedPing()
        {
            PublishSession(Hex);
            _responder = (_, _) => PipeClientTests.EscapedPingReply(Hex);

            var ping = new HttpTransport().Ping(_port, Timeout, out var problem);

            Assert.That(problem, Is.Null);
            Assert.That(ping, Is.Not.Null);
            Assert.That(_lastTokenValues, Is.EqualTo(new[] { Hex }), "sanity: the token went out");
            Assert.That(_lastResponse, Does.Not.Contain(Hex), "sanity: the raw body does not carry the literal token");
            Assert.That(ping!.ShimVersion, Is.EqualTo(PipeClient.RedactedText));
            Assert.That(ping.CoreStamp, Is.EqualTo(PipeClient.RedactedText));
            Assert.That(ping.CoreAssembly, Is.EqualTo(PipeClient.RedactedText));
            Assert.That(ping.Encode(), Does.Not.Contain(Hex).IgnoreCase);
        }

        [Test]
        public void EchoingPeer_EscapedType_Ping_MalformedProblem_NeverContainsTheToken()
        {
            PublishSession(Hex);
            _responder = (_, _) => PipeClientTests.EscapedTypeReply(Hex);

            var ping = new HttpTransport().Ping(_port, Timeout, out var problem);

            Assert.That(ping, Is.Null);
            Assert.That(_lastTokenValues, Is.EqualTo(new[] { Hex }), "sanity: the token went out");
            Assert.That(_lastResponse, Does.Not.Contain(Hex), "sanity: the raw body does not carry the literal token");
            Assert.That(problem, Does.StartWith("Malformed /ping response from port "));
            Assert.That(problem, Does.Contain("Unknown response type '" + PipeClient.RedactedText + "'"));
            Assert.That(problem, Does.Not.Contain(Hex).IgnoreCase);
        }

        [Test]
        public void EchoingPeer_EscapedType_Execute_MalformedProblem_NeverContainsTheToken()
        {
            PublishSession(Hex);
            _responder = (_, _) => PipeClientTests.EscapedTypeReply(Hex);

            var result = new HttpTransport().Execute(_port, "/query", SampleRequest(), Timeout);

            Assert.That(_lastTokenValues, Is.EqualTo(new[] { Hex }), "sanity: the token went out");
            Assert.That(_lastResponse, Does.Not.Contain(Hex), "sanity: the raw body does not carry the literal token");
            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.BusyOrTimeout));
            Assert.That(result.TransportProblem, Does.StartWith("Malformed response from the shim's HTTP listener: "));
            Assert.That(result.TransportProblem, Does.Contain("Unknown response type '" + PipeClient.RedactedText + "'"));
            AssertNoToken(result, Hex);
        }

        [Test]
        public void TransportThrowsMidExchange_CallerTokenIsRestored()
        {
            // F5/M6: the body encode clears request.Token; a throw there must still give the caller its token back.
            QueueOkResult();
            var request = new ThrowingRunRequest(new InvalidOperationException("boom")) { Token = OtherHex };

            var result = new HttpTransport().Execute(_port, "/query", request, Timeout);

            Assert.That(request.EncodeCalled, Is.True, "sanity: the exchange got as far as encoding");
            Assert.That(request.TokenAtEncode, Is.Null, "sanity: the body is encoded with the token cleared");
            Assert.That(request.Token, Is.EqualTo(OtherHex));
            Assert.That(result.ExitCode, Is.Not.EqualTo(ExitCodes.Ok));
            Assert.That(_lastMethod, Is.Null, "nothing reached the listener");
            AssertNoToken(result, OtherHex);
        }

        /// <summary>A request whose encoding throws, recording the token it carried at that moment.</summary>
        private sealed class ThrowingRunRequest : RunRequest
        {
            private readonly Exception _toThrow;

            public ThrowingRunRequest(Exception toThrow)
            {
                _toThrow = toThrow;
                Id = "throw001";
                Op = Ops.Query;
                AssemblyPath = @"C:\scratch\RvtSnippet.dll";
                FullClassName = "RvtDevHarness.Eval.Snippet";
            }

            public bool EncodeCalled { get; private set; }
            public string? TokenAtEncode { get; private set; }

            public override string Encode()
            {
                EncodeCalled = true;
                TokenAtEncode = Token;
                throw _toThrow;
            }
        }

        /// <summary>An <see cref="IWebProxy"/> that routes every destination (loopback included) through one URI.</summary>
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

        /// <summary>
        /// A raw loopback TCP endpoint that records every connection and answers one fixed 200. Stands in for a
        /// redirect target or a proxy that must NEVER be contacted. Ports 55300-55399 only (never 51000-51300).
        /// </summary>
        private sealed class CaptureServer : IDisposable
        {
            private readonly TcpListener _listener;
            private readonly Thread _thread;
            private readonly object _gate = new object();
            private int _contacts;

            public int Port { get; }

            private CaptureServer(TcpListener listener, int port)
            {
                _listener = listener;
                Port = port;
                _thread = new Thread(Loop) { IsBackground = true };
                _thread.Start();
            }

            public static CaptureServer Start()
            {
                for (var candidate = 55300; candidate < 55400; candidate++)
                {
                    var listener = new TcpListener(IPAddress.Loopback, candidate);
                    try
                    {
                        listener.Start();
                    }
                    catch (SocketException)
                    {
                        continue;
                    }

                    return new CaptureServer(listener, candidate);
                }

                Assert.Ignore("No free loopback port in 55300-55399 for the capture server.");
                return null!;
            }

            public int ContactCount
            {
                get { lock (_gate) { return _contacts; } }
            }

            private void Loop()
            {
                while (true)
                {
                    TcpClient client;
                    try
                    {
                        client = _listener.AcceptTcpClient();
                    }
                    catch (Exception)
                    {
                        return; // stopped
                    }

                    // Counted on accept, before anything is read or answered, so the caller sees it by the time
                    // its request returns.
                    lock (_gate) { _contacts++; }

                    using (client)
                    {
                        try
                        {
                            client.ReceiveTimeout = 5000;
                            var stream = client.GetStream();
                            var buffer = new byte[8192];
                            var head = new StringBuilder();
                            while (!head.ToString().Contains("\r\n\r\n"))
                            {
                                var n = stream.Read(buffer, 0, buffer.Length);
                                if (n <= 0)
                                {
                                    break;
                                }

                                head.Append(Encoding.ASCII.GetString(buffer, 0, n));
                            }

                            const string body = "{\"type\":\"error\",\"code\":\"exception\",\"message\":\"capture\"}";
                            var reply = Encoding.ASCII.GetBytes(
                                "HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: " + body.Length
                                + "\r\nConnection: close\r\n\r\n" + body);
                            stream.Write(reply, 0, reply.Length);
                        }
                        catch (Exception)
                        {
                            // best effort: only the contact count matters
                        }
                    }
                }
            }

            public void Dispose()
            {
                _listener.Stop();
                _thread.Join(TimeSpan.FromSeconds(2));
            }
        }
    }
}
