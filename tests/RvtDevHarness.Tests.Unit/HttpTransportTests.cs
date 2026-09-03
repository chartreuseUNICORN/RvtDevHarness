using System;
using System.Net;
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

        [SetUp]
        public void SetUp()
        {
            _responseBody = string.Empty;
            _statusCode = 200;
            _lastPath = null;
            _lastMethod = null;
            _lastBody = null;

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
                using (var reader = new System.IO.StreamReader(context.Request.InputStream, Encoding.UTF8))
                {
                    _lastBody = reader.ReadToEnd();
                }

                var bytes = Encoding.UTF8.GetBytes(_responseBody);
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
            Assert.That(result.Error!.Message, Is.EqualTo("bad protocol version"));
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
        public void Execute_ClosedPort_MapsToNoShimPipe()
        {
            var result = new HttpTransport().Execute(ClosedPort(), "/query", SampleRequest(), Timeout);

            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.NoShimPipe));
            Assert.That(result.TransportProblem, Does.Contain("not reachable"));
        }
    }
}
