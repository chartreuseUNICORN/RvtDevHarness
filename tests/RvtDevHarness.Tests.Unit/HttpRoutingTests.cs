using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using NUnit.Framework;
using RvtDevHarness.Protocol;
using RvtDevHarness.Shim;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// The HTTP route table (design §4). These assertions are security-relevant twice over: the
    /// prefix builder is the only thing keeping the shim's listener off every interface but loopback,
    /// and <see cref="HttpRouting.OpForPost"/> is the authoritative source of a request's op — so an
    /// unknown or near-miss path must resolve to null (404) rather than being guessed into a
    /// dispatchable verb.
    /// </summary>
    [TestFixture]
    public class HttpRoutingTests
    {
        [TestCase("/run", Ops.Run)]
        [TestCase("/query", Ops.Query)]
        [TestCase("/eval", Ops.Eval)]
        public void OpForPost_MapsTheThreeDispatchRoutes(string path, string expected)
        {
            Assert.That(HttpRouting.OpForPost(path), Is.EqualTo(expected));
        }

        [TestCase("/run/", Ops.Run)]
        [TestCase("/query/", Ops.Query)]
        [TestCase("/eval/", Ops.Eval)]
        public void OpForPost_ToleratesOneTrailingSlash(string path, string expected)
        {
            Assert.That(HttpRouting.OpForPost(path), Is.EqualTo(expected));
        }

        [TestCase("")]
        [TestCase("/")]
        [TestCase("//")]
        [TestCase("/ping")]
        [TestCase("/runs")]
        [TestCase("/run/extra")]
        [TestCase("/run//")]
        [TestCase("/api/run")]
        [TestCase("/RUN")]
        [TestCase("/Run")]
        [TestCase("/Eval")]
        [TestCase("run")]
        public void OpForPost_ReturnsNullForAnythingElse(string path)
        {
            Assert.That(HttpRouting.OpForPost(path), Is.Null);
        }

        [Test]
        public void OpForPost_ReturnsNullForNullPath()
        {
            Assert.That(HttpRouting.OpForPost(null!), Is.Null);
        }

        /// <summary>
        /// The kernel/core split adds exactly ONE route (design §19). It is matched whole, with the same
        /// one-trailing-slash tolerance as the other three — the route table stays an allow-list, so the
        /// new <c>/core</c> segment must not become a prefix that swallows anything below it.
        /// </summary>
        [TestCase("/core/reload")]
        [TestCase("/core/reload/")]
        public void OpForPost_MapsTheCoreReloadRoute(string path)
        {
            Assert.That(HttpRouting.OpForPost(path), Is.EqualTo(Ops.CoreReload));
        }

        [TestCase("/core")]
        [TestCase("/core/")]
        [TestCase("/core/Reload")]
        [TestCase("/core/RELOAD")]
        [TestCase("/core/reload/x")]
        [TestCase("/core/reload//")]
        [TestCase("/core//reload")]
        [TestCase("/core/reloads")]
        [TestCase("/Core/reload")]
        [TestCase("/api/core/reload")]
        [TestCase("core/reload")]
        public void OpForPost_ReturnsNullForCoreReloadNearMisses(string path)
        {
            Assert.That(HttpRouting.OpForPost(path), Is.Null);
        }

        /// <summary>
        /// Change preview adds exactly TWO routes. Both are matched whole, with the same one-trailing-slash
        /// tolerance as the rest: <c>/preview</c> must not become a prefix that swallows anything below it,
        /// and in particular there is no route at all that issues a replay permit or replays an accepted
        /// change — Accept is a ribbon click with no protocol path.
        /// </summary>
        [TestCase("/preview", Ops.Preview)]
        [TestCase("/preview/", Ops.Preview)]
        [TestCase("/preview/clear", Ops.PreviewClear)]
        [TestCase("/preview/clear/", Ops.PreviewClear)]
        public void OpForPost_MapsTheTwoPreviewRoutes(string path, string expected)
        {
            Assert.That(HttpRouting.OpForPost(path), Is.EqualTo(expected));
        }

        [TestCase("/previews")]
        [TestCase("/preview/x")]
        [TestCase("/preview/Clear")]
        [TestCase("/preview/CLEAR")]
        [TestCase("/preview/clears")]
        [TestCase("/preview/clear/x")]
        [TestCase("/preview/clear//")]
        [TestCase("/preview//clear")]
        [TestCase("/preview//")]
        [TestCase("/Preview")]
        [TestCase("/PREVIEW")]
        [TestCase("/api/preview")]
        [TestCase("preview")]
        [TestCase("/preview-clear")]
        [TestCase("/preview/accept")]
        [TestCase("/preview/replay")]
        public void OpForPost_ReturnsNullForPreviewNearMisses(string path)
        {
            Assert.That(HttpRouting.OpForPost(path), Is.Null);
        }

        /// <summary>
        /// Regression (live-verified 2026-09-14): <c>rvtharness preview --clear</c> answered
        /// "malformed request: expected a run/query/eval request" (exit 1) and the pending change set
        /// stayed awaiting-human. The CLI posts a run-SHAPED body whose op is "preview-clear", but
        /// <c>PipeRequest.Parse</c> dispatches on the op, and a clear carries no payload by design — so
        /// it comes back as a BARE <see cref="PipeRequest"/>. The transport's blanket
        /// "parsed as RunRequest" shape check then 400'd the route before the core (which has always
        /// handled a clear correctly) ever saw it. The exemption is a shape rule, not a permission.
        /// </summary>
        [Test]
        public void RequiresRunPayload_ExemptsTheClearBodyTheCliPosts()
        {
            var body = new RunRequest
            {
                Id = "abcd1234",
                Op = Ops.PreviewClear,
                AssemblyPath = string.Empty,
                FullClassName = string.Empty,
                TimeoutMs = 30000,
            }.Encode();

            var op = HttpRouting.OpForPost("/preview/clear");
            var parsed = PipeRequest.Parse(body);

            Assert.That(op, Is.EqualTo(Ops.PreviewClear));
            Assert.That(parsed, Is.Not.InstanceOf<RunRequest>(), "a clear parses bare by design: " + body);
            Assert.That(
                HttpRouting.RequiresRunPayload(op),
                Is.False,
                "so the transport must not demand a run-shaped payload for this route");
        }

        /// <summary>
        /// The exemption is exactly one op wide. Everything else - including an unrecognised op, which
        /// <see cref="HttpRouting.OpForPost"/> never dispatches anyway - keeps the payload check, so a
        /// route added later is shape-checked until it deliberately opts out.
        /// </summary>
        [TestCase(Ops.Run)]
        [TestCase(Ops.Query)]
        [TestCase(Ops.Eval)]
        [TestCase(Ops.CoreReload)]
        [TestCase(Ops.Preview)]
        [TestCase(Ops.Ping)]
        [TestCase("preview-Clear")]
        [TestCase("")]
        [TestCase(null)]
        public void RequiresRunPayload_HoldsForEveryOtherOp(string? op)
        {
            Assert.That(HttpRouting.RequiresRunPayload(op), Is.True);
        }

        [TestCase("/ping")]
        [TestCase("/ping/")]
        public void IsPing_MatchesGetPing(string path)
        {
            Assert.That(HttpRouting.IsPing("GET", path), Is.True);
        }

        [TestCase("POST")]
        [TestCase("PUT")]
        [TestCase("DELETE")]
        [TestCase("HEAD")]
        [TestCase("get")]
        [TestCase("")]
        public void IsPing_RejectsOtherMethods(string method)
        {
            Assert.That(HttpRouting.IsPing(method, "/ping"), Is.False);
        }

        [TestCase("/")]
        [TestCase("/pings")]
        [TestCase("/ping/extra")]
        [TestCase("/Ping")]
        [TestCase("/run")]
        [TestCase("")]
        public void IsPing_RejectsOtherPaths(string path)
        {
            Assert.That(HttpRouting.IsPing("GET", path), Is.False);
        }

        [Test]
        public void IsPing_ReturnsFalseForNullPath()
        {
            Assert.That(HttpRouting.IsPing("GET", null!), Is.False);
        }

        [Test]
        public void PrefixFor_BindsLoopbackOnly()
        {
            Assert.That(HttpRouting.PrefixFor(51100), Is.EqualTo("http://127.0.0.1:51100/"));
        }

        /// <summary>
        /// Guards the single most important property of the transport: the shim must never publish a
        /// prefix that http.sys would accept from off-box. A wildcard host, 0.0.0.0, or the NAME
        /// "localhost" would each widen it (the last one because it can be re-pointed in the hosts file).
        /// </summary>
        [TestCase(51100)]
        [TestCase(51149)]
        [TestCase(0)]
        [TestCase(65535)]
        public void PrefixFor_NeverBindsAWildcardOrHostname(int port)
        {
            var prefix = HttpRouting.PrefixFor(port);

            Assert.That(prefix, Does.StartWith("http://127.0.0.1:"));
            Assert.That(prefix, Does.EndWith("/"));
            Assert.That(prefix, Does.Not.Contain("+"));
            Assert.That(prefix, Does.Not.Contain("*"));
            Assert.That(prefix, Does.Not.Contain("0.0.0.0"));
            Assert.That(prefix, Does.Not.Contain("localhost"));
            Assert.That(prefix, Does.Contain(":" + port + "/"));
        }

        [Test]
        public void Constants_MatchTheDesignedRangeAndBodyCap()
        {
            Assert.That(HttpRouting.BasePort, Is.EqualTo(51100));
            Assert.That(HttpRouting.PortAttempts, Is.EqualTo(50));
            Assert.That(HttpRouting.MaxBodyBytes, Is.EqualTo(1048576L));
        }
    }

    /// <summary>
    /// The pure HTTP gate (<see cref="HttpRouting.Evaluate"/>), one row per variant of the threat model.
    /// No listener, no files: the secret is a fixed test vector.
    ///
    /// Wire notes (RS-11): the real listener joins a duplicated header into ONE comma-separated value,
    /// trims leading/trailing spaces and tabs, and answers an absent or duplicate Host / duplicate
    /// Content-Type itself (HTML 400) without involving the shim. <c>Evaluate</c> keeps its rules for
    /// all of those as defence in depth, so they are pinned here on the pure function; the listener
    /// behaviour is pinned separately in <see cref="HttpServerAuthTests"/>.
    /// </summary>
    [TestFixture]
    public class HttpGateTests
    {
        private const int Port = 51100;
        private static readonly string Tok = new string('a', 64);
        private static readonly SessionSecret Secret = SessionSecret.FromHex(Tok);
        private static readonly string[] DefaultHost = { "127.0.0.1:51100" };
        private static readonly string[] None = new string[0];
        private static readonly string[] ValidToken = { Tok };

        private static HttpDecision E(
            string method,
            string path,
            string[]? host = null,
            string[]? origin = null,
            string[]? token = null,
            string? ct = "application/json",
            int port = Port) =>
            HttpRouting.Evaluate(method, path, port, host ?? DefaultHost, origin ?? None, token ?? ValidToken, ct, Secret);

        private static void AssertReject(HttpDecision d, int status, string code)
        {
            Assert.That(d.Action, Is.EqualTo(HttpAction.Reject));
            Assert.That(d.Status, Is.EqualTo(status));
            Assert.That(d.Code, Is.EqualTo(code));
            Assert.That(d.Message, Is.Not.Empty);
            Assert.That(d.Op, Is.Null);
        }

        // -------- the six routes, with and without a trailing slash --------

        [TestCase("/run", Ops.Run)]
        [TestCase("/run/", Ops.Run)]
        [TestCase("/query", Ops.Query)]
        [TestCase("/query/", Ops.Query)]
        [TestCase("/eval", Ops.Eval)]
        [TestCase("/eval/", Ops.Eval)]
        [TestCase("/core/reload", Ops.CoreReload)]
        [TestCase("/core/reload/", Ops.CoreReload)]
        [TestCase("/preview", Ops.Preview)]
        [TestCase("/preview/", Ops.Preview)]
        [TestCase("/preview/clear", Ops.PreviewClear)]
        [TestCase("/preview/clear/", Ops.PreviewClear)]
        public void ValidPost_Dispatches_WithTheRightOp(string path, string op)
        {
            var d = E("POST", path);

            Assert.That(d.Action, Is.EqualTo(HttpAction.Dispatch));
            Assert.That(d.Op, Is.EqualTo(op));
            Assert.That(d.Status, Is.EqualTo(200));
            Assert.That(d.Code, Is.Empty);
        }

        // -------- Host (400) --------

        [TestCase("127.0.0.1")]
        [TestCase("127.0.0.1:051100")]
        [TestCase("127.0.0.1:51100 ")]
        [TestCase(" 127.0.0.1:51100")]
        [TestCase("127.0.0.1:51101")]
        [TestCase("127.0.0.1:51100:1")]
        [TestCase("[::1]:51100")]
        [TestCase("::1")]
        [TestCase("localhost.:51100")]
        [TestCase("localhost")]
        [TestCase("evil.example")]
        [TestCase("evil:51100")]
        [TestCase("evil.example:51100")]
        [TestCase("127.0.0.1.evil.example:51100")]
        [TestCase("0.0.0.0:51100")]
        [TestCase("")]
        public void BadHost_Is400(string host)
        {
            AssertReject(E("POST", "/run", host: new[] { host }), 400, ErrorCodes.Denied);
        }

        [Test]
        public void BadHost_NoHostHeader_Is400()
        {
            AssertReject(E("POST", "/run", host: None), 400, ErrorCodes.Denied);
        }

        [Test]
        public void BadHost_TwoHostHeaders_Is400_EvenWhenBothAreCorrect()
        {
            AssertReject(E("POST", "/run", host: new[] { "127.0.0.1:51100", "127.0.0.1:51100" }), 400, ErrorCodes.Denied);
        }

        [Test]
        public void BadHost_NullHostList_Is400()
        {
            var d = HttpRouting.Evaluate("POST", "/run", Port, null, None, ValidToken, "application/json", Secret);

            AssertReject(d, 400, ErrorCodes.Denied);
        }

        [Test]
        public void BadHost_NullHostValue_Is400()
        {
            var d = HttpRouting.Evaluate("POST", "/run", Port, new string[] { null! }, None, ValidToken, "application/json", Secret);

            AssertReject(d, 400, ErrorCodes.Denied);
        }

        [TestCase(0)]
        [TestCase(-1)]
        public void BoundPortNotPositive_RefusesEverything(int port)
        {
            AssertReject(E("POST", "/run", port: port), 400, ErrorCodes.Denied);
            AssertReject(E("GET", "/ping", port: port), 400, ErrorCodes.Denied);
        }

        [TestCase("127.0.0.1:51100")]
        [TestCase("localhost:51100")]
        [TestCase("LOCALHOST:51100")]
        [TestCase("LocalHost:51100")]
        public void GoodHost_IsAccepted(string host)
        {
            Assert.That(E("POST", "/run", host: new[] { host }).Action, Is.EqualTo(HttpAction.Dispatch));
        }

        [Test]
        public void GoodHost_FollowsTheBoundPort()
        {
            var d = E("POST", "/run", host: new[] { "127.0.0.1:52000" }, port: 52000);

            Assert.That(d.Action, Is.EqualTo(HttpAction.Dispatch));
            AssertReject(E("POST", "/run", host: new[] { "127.0.0.1:51100" }, port: 52000), 400, ErrorCodes.Denied);
        }

        // -------- Origin (403): ANY Origin header --------

        [TestCase("http://127.0.0.1:51100")]
        [TestCase("http://evil.example")]
        [TestCase("null")]
        [TestCase("")]
        [TestCase("http://a.example, http://b.example")]
        public void AnyOrigin_Is403_OnARoute(string origin)
        {
            AssertReject(E("POST", "/run", origin: new[] { origin }), 403, ErrorCodes.Denied);
        }

        [TestCase("http://127.0.0.1:51100")]
        [TestCase("")]
        public void AnyOrigin_Is403_OnPingToo(string origin)
        {
            AssertReject(E("GET", "/ping", origin: new[] { origin }), 403, ErrorCodes.Denied);
        }

        [Test]
        public void TwoOriginHeaders_Is403()
        {
            AssertReject(E("POST", "/run", origin: new[] { "http://a.example", "http://b.example" }), 403, ErrorCodes.Denied);
        }

        [Test]
        public void OriginList_WithANullElement_CountsAsPresent()
        {
            AssertReject(E("POST", "/run", origin: new string[] { null! }), 403, ErrorCodes.Denied);
        }

        // -------- token (401) --------

        private static readonly string[] AllTokenVariants =
        {
            "absent", "wrong", "two-valid", "leading-space", "trailing-space", "upper-case", "comma-joined", "empty", "short",
        };

        private static string[] TokenVariant(string kind)
        {
            switch (kind)
            {
                case "absent": return None;
                case "wrong": return new[] { new string('b', 64) };
                case "two-valid": return new[] { Tok, Tok };
                case "leading-space": return new[] { " " + Tok };
                case "trailing-space": return new[] { Tok + " " };
                case "upper-case": return new[] { Tok.ToUpperInvariant() };
                case "comma-joined": return new[] { Tok + ", " + Tok };
                case "empty": return new[] { string.Empty };
                case "short": return new[] { Tok.Substring(0, 63) };
                default: throw new ArgumentException(kind);
            }
        }

        public static IEnumerable<TestCaseData> NonPingRequests()
        {
            var rows = new[]
            {
                ("POST", "/run"), ("POST", "/query"), ("POST", "/eval"), ("POST", "/core/reload"), ("POST", "/preview"),
                ("POST", "/preview/clear"), ("POST", "/nothing-here"), ("GET", "/run"), ("HEAD", "/ping"), ("GET", "/Ping"),
                ("GET", "/ping/x"), ("POST", "/ping"), ("PUT", "/run"), ("DELETE", "/run"), ("OPTIONS", "/run"),
                ("POST", "//run"), ("POST", "/RUN"), ("POST", "/run/x"), ("GET", "/"), ("TRACE", "/run"),
            };
            foreach (var (method, path) in rows)
            {
                foreach (var kind in AllTokenVariants)
                {
                    yield return new TestCaseData(method, path, kind).SetName("NoValidToken_" + method + "_" + path + "_" + kind);
                }
            }
        }

        [TestCaseSource(nameof(NonPingRequests))]
        public void NonPing_WithoutAValidToken_Is401_BeforeRouteResolution(string method, string path, string kind)
        {
            var d = E(method, path, token: TokenVariant(kind));

            AssertReject(d, 401, ErrorCodes.Unauthorized);
            Assert.That(d.Message, Is.EqualTo("missing or invalid " + SessionSecret.HeaderName));
        }

        [TestCase("POST", "/nothing-here")]
        [TestCase("GET", "/run")]
        [TestCase("HEAD", "/ping")]
        [TestCase("GET", "/Ping")]
        [TestCase("GET", "/ping/x")]
        [TestCase("POST", "/ping")]
        [TestCase("PUT", "/run")]
        [TestCase("DELETE", "/run")]
        [TestCase("OPTIONS", "/run")]
        [TestCase("POST", "//run")]
        [TestCase("POST", "/RUN")]
        [TestCase("POST", "/run/x")]
        [TestCase("POST", "/runs")]
        [TestCase("POST", "/api/run")]
        [TestCase("GET", "/")]
        [TestCase("TRACE", "/run")]
        [TestCase("get", "/ping/")]
        public void NonRoute_WithAValidToken_Is404_AndNever405(string method, string path)
        {
            var d = E(method, path);

            AssertReject(d, 404, ErrorCodes.Exception);
            Assert.That(d.Message, Is.EqualTo(HttpRouting.UnknownRouteMessage));
        }

        [TestCase("/ping")]
        [TestCase("/ping/")]
        public void GetPing_WithAValidToken_IsFull(string path)
        {
            var d = E("GET", path);

            Assert.That(d.Action, Is.EqualTo(HttpAction.PingFull));
            Assert.That(d.Status, Is.EqualTo(200));
        }

        [Test]
        public void TokenHeader_IsExactlyTheDocumentedName()
        {
            Assert.That(SessionSecret.HeaderName, Is.EqualTo("X-RvtHarness-Token"));
        }

        [TestCase("/ping", "absent")]
        [TestCase("/ping", "wrong")]
        [TestCase("/ping", "two-valid")]
        [TestCase("/ping", "leading-space")]
        [TestCase("/ping", "trailing-space")]
        [TestCase("/ping", "upper-case")]
        [TestCase("/ping", "comma-joined")]
        [TestCase("/ping", "empty")]
        [TestCase("/ping/", "absent")]
        [TestCase("/ping/", "wrong")]
        public void GetPing_WithoutAValidToken_IsMinimal_Never401(string path, string kind)
        {
            var d = E("GET", path, token: TokenVariant(kind));

            Assert.That(d.Action, Is.EqualTo(HttpAction.PingMinimal));
            Assert.That(d.Status, Is.EqualTo(200));
            Assert.That(d.Code, Is.Empty);
        }

        [Test]
        public void TokenList_WithANullElement_IsNotAuthed()
        {
            var d = E("POST", "/run", token: new string[] { null! });

            AssertReject(d, 401, ErrorCodes.Unauthorized);
        }

        [Test]
        public void TokenList_Null_IsNotAuthed()
        {
            var d = HttpRouting.Evaluate("POST", "/run", Port, DefaultHost, None, null, "application/json", Secret);

            AssertReject(d, 401, ErrorCodes.Unauthorized);
        }

        // -------- Content-Type (415) --------

        [TestCase(null)]
        [TestCase("")]
        [TestCase(";application/json")]
        [TestCase("application/jsonx")]
        [TestCase("application/x+json")]
        [TestCase("application/json2")]
        [TestCase("text/json")]
        [TestCase("text/plain")]
        [TestCase("text/plain; charset=application/json")]
        [TestCase("application")]
        [TestCase("multipart/form-data; boundary=application/json")]
        public void WrongContentType_Is415(string? contentType)
        {
            var d = E("POST", "/run", ct: contentType);

            AssertReject(d, 415, ErrorCodes.Exception);
            Assert.That(d.Message, Is.EqualTo("Content-Type must be application/json"));
        }

        [TestCase("application/json")]
        [TestCase("application/json; charset=utf-8")]
        [TestCase("application/json ;charset=x")]
        [TestCase("APPLICATION/JSON")]
        [TestCase("Application/Json;charset=UTF-8")]
        [TestCase(" application/json")]
        public void JsonContentType_Passes(string contentType)
        {
            Assert.That(E("POST", "/run", ct: contentType).Action, Is.EqualTo(HttpAction.Dispatch));
        }

        // -------- first failing check wins --------

        [Test]
        public void Order_HostThenOriginThenTokenThenRouteThenContentType()
        {
            var bad = new[] { "evil.example" };
            var origin = new[] { "http://evil.example" };
            var noTok = None;
            var badCt = "text/plain";

            // everything wrong at once -> Host 400
            AssertReject(HttpRouting.Evaluate("POST", "/nope", Port, bad, origin, noTok, badCt, Secret), 400, ErrorCodes.Denied);
            // fix Host -> Origin 403
            AssertReject(HttpRouting.Evaluate("POST", "/nope", Port, DefaultHost, origin, noTok, badCt, Secret), 403, ErrorCodes.Denied);
            // fix Origin -> token 401
            AssertReject(HttpRouting.Evaluate("POST", "/nope", Port, DefaultHost, None, noTok, badCt, Secret), 401, ErrorCodes.Unauthorized);
            // add token -> unknown route 404
            AssertReject(HttpRouting.Evaluate("POST", "/nope", Port, DefaultHost, None, ValidToken, badCt, Secret), 404, ErrorCodes.Exception);
            // known path -> Content-Type 415
            AssertReject(HttpRouting.Evaluate("POST", "/run", Port, DefaultHost, None, ValidToken, badCt, Secret), 415, ErrorCodes.Exception);
            // fix Content-Type -> Dispatch
            var d = HttpRouting.Evaluate("POST", "/run", Port, DefaultHost, None, ValidToken, "application/json", Secret);
            Assert.That(d.Action, Is.EqualTo(HttpAction.Dispatch));
            Assert.That(d.Op, Is.EqualTo(Ops.Run));
        }

        [Test]
        public void Order_AnUnknownPath_WithoutAToken_Is401_NotA404()
        {
            // An unauthenticated caller must learn nothing about which routes exist.
            var unknown = E("POST", "/nope", token: None);
            var known = E("POST", "/run", token: None);

            AssertReject(unknown, 401, ErrorCodes.Unauthorized);
            AssertReject(known, 401, ErrorCodes.Unauthorized);
            Assert.That(unknown.Message, Is.EqualTo(known.Message));
        }

        [Test]
        public void Evaluate_NullSecret_Throws()
        {
            Assert.Throws<ArgumentNullException>(() =>
                HttpRouting.Evaluate("POST", "/run", Port, DefaultHost, None, ValidToken, "application/json", null!));
        }

        // -------- minimal ping body --------

        [Test]
        public void MinimalPingBody_HasExactlyOkAndV()
        {
            var body = HttpRouting.MinimalPingBody();
            var parsed = (Dictionary<string, object?>)JsonCodec.Parse(body)!;

            Assert.That(parsed.Keys, Is.EquivalentTo(new[] { "ok", "v" }));
            Assert.That(parsed["ok"], Is.EqualTo(true));
            Assert.That(parsed["v"], Is.EqualTo((long)ProtocolConstants.Version));
            Assert.That(body, Is.EqualTo("{\"ok\":true,\"v\":" + ProtocolConstants.Version + "}"));
        }
    }

    /// <summary>
    /// The real <see cref="HttpServer"/> over a real loopback listener with a stub router: the adapter
    /// between <see cref="HttpListenerRequest"/> and <see cref="HttpRouting.Evaluate"/>. It binds an OS-chosen
    /// free port (never the shim's 51100/51200 range, which a live Revit session may own), via the
    /// port-only test seam <c>Start(basePort, attempts)</c>.
    /// </summary>
    [TestFixture]
    public class HttpServerAuthTests
    {
        private SessionSecret _secret = null!;
        private HttpServer _server = null!;
        private HttpClient _http = null!;
        private int _port;
        private int _routeCalls;
        private string? _lastOp;
        private string? _lastBody;
        private string? _scopeRunId;
        private string? _scopeReqId;

        [SetUp]
        public void SetUp()
        {
            _secret = SessionSecret.Generate();
            _routeCalls = 0;
            _lastOp = null;
            _lastBody = null;
            _scopeRunId = null;
            _scopeReqId = null;
            _server = new HttpServer(
                _secret,
                () => new PingResultResponse { Ok = true, Pid = 42, ShimHash = "deadbeef", HttpPort = 1 },
                (op, body, _) =>
                {
                    Interlocked.Increment(ref _routeCalls);
                    _lastOp = op;
                    _lastBody = body;
                    // The router runs on the request's pool thread: record the log scope it sees there.
                    _scopeRunId = RunScope.CurrentRunId;
                    _scopeReqId = RunScope.CurrentReqId;
                    return new PingResultResponse { Ok = true };
                });

            for (var attempt = 0; attempt < 25 && _port == 0; attempt++)
            {
                var candidate = FreePort();
                if (candidate >= 51000 && candidate <= 51300)
                {
                    continue; // never anywhere near the shim's own ports
                }

                _server.Start(candidate, 1);
                if (_server.BoundPort == candidate)
                {
                    _port = candidate;
                }
            }

            if (_port == 0)
            {
                Assert.Ignore("No free loopback port could be bound for HttpServer on this machine.");
            }

            _http = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(15) };
        }

        [TearDown]
        public void TearDown()
        {
            _http?.Dispose();
            _server?.Stop();
            _port = 0;
        }

        private static int FreePort()
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            try
            {
                return ((IPEndPoint)l.LocalEndpoint).Port;
            }
            finally
            {
                l.Stop();
            }
        }

        private string RunBody(string? tokenInBody = null) =>
            new RunRequest { Id = "abcd1234", Op = Ops.Run, AssemblyPath = "x.dll", FullClassName = "A.B", TimeoutMs = 1000, Token = tokenInBody }.Encode();

        private (int Status, string Body) Send(
            string method,
            string path,
            string? token = null,
            string? contentType = "application/json",
            string? host = null,
            string? origin = null,
            string? body = null)
        {
            using (var req = new HttpRequestMessage(new HttpMethod(method), "http://127.0.0.1:" + _port + path))
            {
                if (token != null)
                {
                    req.Headers.TryAddWithoutValidation(SessionSecret.HeaderName, token);
                }

                if (host != null)
                {
                    req.Headers.Host = host;
                }

                if (origin != null)
                {
                    req.Headers.TryAddWithoutValidation("Origin", origin);
                }

                if (method == "POST")
                {
                    req.Content = contentType == null
                        ? new ByteArrayContent(Encoding.UTF8.GetBytes(body ?? RunBody()))
                        : new StringContent(body ?? RunBody(), Encoding.UTF8, contentType);
                    if (contentType == null)
                    {
                        req.Content.Headers.ContentType = null;
                    }
                }

                using (var resp = _http.SendAsync(req).GetAwaiter().GetResult())
                {
                    var text = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                    Assert.That(text, Does.Not.Contain(_secret.Reveal()), "a response body must never contain the token");
                    return ((int)resp.StatusCode, text);
                }
            }
        }

        /// <summary>One raw HTTP exchange over a plain socket; returns the status code and the full response text.</summary>
        private (int Status, string Text) Raw(string request)
        {
            using (var client = new TcpClient())
            {
                client.ReceiveTimeout = 10000;
                client.SendTimeout = 10000;
                client.Connect(IPAddress.Loopback, _port);
                var stream = client.GetStream();
                var bytes = Encoding.UTF8.GetBytes(request);
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush();

                var sb = new StringBuilder();
                var buffer = new byte[4096];
                try
                {
                    int read;
                    while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        sb.Append(Encoding.UTF8.GetString(buffer, 0, read));
                    }
                }
                catch (IOException)
                {
                    // reset after the response: keep what arrived
                }

                var text = sb.ToString();
                Assert.That(text, Does.Not.Contain(_secret.Reveal()), "a raw response must never contain the token");
                var status = text.StartsWith("HTTP/1.", StringComparison.Ordinal) && text.Length >= 12
                    ? int.Parse(text.Substring(9, 3))
                    : 0;
                return (status, text);
            }
        }

        private string RawPost(string path, string extraHeaders, string body, string host = "")
        {
            return "POST " + path + " HTTP/1.1\r\n" +
                   "Host: " + (host.Length == 0 ? "127.0.0.1:" + _port : host) + "\r\n" +
                   extraHeaders +
                   "Content-Type: application/json\r\n" +
                   "Content-Length: " + Encoding.UTF8.GetByteCount(body) + "\r\n" +
                   "Connection: close\r\n\r\n" + body;
        }

        private static ErrorResponse ParseError(string body) => (ErrorResponse)PipeResponse.Parse(body);

        // -------- token --------

        [Test]
        public void NoToken_PostRun_Is401_Unauthorized_AndTheRouterIsNeverCalled()
        {
            var (status, body) = Send("POST", "/run");

            Assert.That(status, Is.EqualTo(401));
            Assert.That(ParseError(body).Code, Is.EqualTo(ErrorCodes.Unauthorized));
            Assert.That(_routeCalls, Is.EqualTo(0));
        }

        [Test]
        public void WrongToken_PostRun_Is401()
        {
            var (status, body) = Send("POST", "/run", token: new string('0', 64));

            Assert.That(status, Is.EqualTo(401));
            Assert.That(ParseError(body).Code, Is.EqualTo(ErrorCodes.Unauthorized));
            Assert.That(_routeCalls, Is.EqualTo(0));
        }

        [Test]
        public void TokenInTheBodyOnly_IsNotAuthentication()
        {
            var (status, _) = Send("POST", "/run", body: RunBody(tokenInBody: _secret.Reveal()));

            Assert.That(status, Is.EqualTo(401));
            Assert.That(_routeCalls, Is.EqualTo(0));
        }

        [Test]
        public void ValidToken_WithCharsetContentType_Dispatches_AndTheBodyForwardedHasNoToken()
        {
            // The posted body ALSO carries a `token` member (a wrong one): it must not reach the router.
            var (status, _) = Send("POST", "/run", token: _secret.Reveal(), contentType: "application/json", body: RunBody(tokenInBody: "body-token-value"));

            Assert.That(status, Is.EqualTo(200));
            Assert.That(_routeCalls, Is.EqualTo(1));
            Assert.That(_lastOp, Is.EqualTo(Ops.Run));
            Assert.That(_lastBody, Does.Not.Contain("body-token-value"));
            Assert.That(_lastBody, Does.Not.Contain("token"));
            Assert.That(_lastBody, Does.Not.Contain(_secret.Reveal()));
            var parsed = PipeRequest.Parse(_lastBody!);
            Assert.That(parsed, Is.InstanceOf<RunRequest>());
            Assert.That(((RunRequest)parsed).FullClassName, Is.EqualTo("A.B"));
        }

        [Test]
        public void ValidToken_BodyWithoutATokenMember_IsForwardedVerbatim()
        {
            var body = RunBody();

            Send("POST", "/run", token: _secret.Reveal(), body: body);

            Assert.That(_lastBody, Is.EqualTo(body));
        }

        [TestCase("/query", Ops.Query)]
        [TestCase("/eval/", Ops.Eval)]
        [TestCase("/core/reload", Ops.CoreReload)]
        [TestCase("/preview", Ops.Preview)]
        public void ValidToken_UrlPathDecidesTheOp(string path, string op)
        {
            var (status, _) = Send("POST", path, token: _secret.Reveal());

            Assert.That(status, Is.EqualTo(200));
            Assert.That(_lastOp, Is.EqualTo(op));
        }

        [Test]
        public void ValidToken_UnknownRoute_Is404_WithoutIt_Is401()
        {
            Assert.That(Send("POST", "/nothing", token: _secret.Reveal()).Status, Is.EqualTo(404));
            Assert.That(Send("GET", "/run", token: _secret.Reveal()).Status, Is.EqualTo(404));
            Assert.That(Send("POST", "/nothing").Status, Is.EqualTo(401));
            Assert.That(Send("GET", "/run").Status, Is.EqualTo(401));
            Assert.That(_routeCalls, Is.EqualTo(0));
        }

        // -------- request log scope (WP-1.7) --------

        [Test]
        public void Router_RunsInsideTheRequestScope_AndTheScopeIsGoneAfterwards()
        {
            var body = new RunRequest { Id = "abcd1234", Op = Ops.Run, AssemblyPath = "x.dll", FullClassName = "A.B", TimeoutMs = 1000, RunId = "r-7" }.Encode();

            var (status, _) = Send("POST", "/run", token: _secret.Reveal(), body: body);

            Assert.That(status, Is.EqualTo(200));
            Assert.That(_routeCalls, Is.EqualTo(1));
            Assert.That(_scopeRunId, Is.EqualTo("r-7"));
            Assert.That(_scopeReqId, Is.EqualTo("abcd1234"));
            Assert.That(RunScope.Current, Is.Null);
        }

        [Test]
        public void Router_SeesTheSanitisedRunId_AndAFollowingRequestWithoutOneSeesNone()
        {
            var hostile = new RunRequest { Id = "q]1", Op = Ops.Run, AssemblyPath = "x.dll", FullClassName = "A.B", TimeoutMs = 1000, RunId = "r\r\n[ERR] x" + new string('z', 200) }.Encode();

            Assert.That(Send("POST", "/run", token: _secret.Reveal(), body: hostile).Status, Is.EqualTo(200));
            Assert.That(_scopeRunId, Is.EqualTo(RunScope.Sanitize("r\r\n[ERR] x" + new string('z', 200))));
            Assert.That(_scopeRunId, Does.StartWith("r___ERR__x"));
            Assert.That(_scopeRunId!.Length, Is.EqualTo(RunScope.MaxLength));
            Assert.That(_scopeReqId, Is.EqualTo("q_1"));

            // The next request carries no runId: nothing from the previous one may leak into its scope.
            Assert.That(Send("POST", "/run", token: _secret.Reveal()).Status, Is.EqualTo(200));
            Assert.That(_routeCalls, Is.EqualTo(2));
            Assert.That(_scopeRunId, Is.Null);
            Assert.That(_scopeReqId, Is.EqualTo("abcd1234"));
        }

        // -------- ping --------

        [Test]
        public void Ping_WithoutAToken_IsTheMinimalBody()
        {
            var (status, body) = Send("GET", "/ping");

            Assert.That(status, Is.EqualTo(200));
            var parsed = (Dictionary<string, object?>)JsonCodec.Parse(body)!;
            Assert.That(parsed.Keys, Is.EquivalentTo(new[] { "ok", "v" }));
            Assert.That(body, Is.EqualTo(HttpRouting.MinimalPingBody()));
        }

        [Test]
        public void Ping_WithAWrongToken_IsStillTheMinimalBody()
        {
            var (status, body) = Send("GET", "/ping/", token: new string('0', 64));

            Assert.That(status, Is.EqualTo(200));
            Assert.That(body, Is.EqualTo(HttpRouting.MinimalPingBody()));
        }

        [Test]
        public void Ping_WithTheToken_IsTheFullBody()
        {
            var (status, body) = Send("GET", "/ping", token: _secret.Reveal());

            Assert.That(status, Is.EqualTo(200));
            var parsed = (Dictionary<string, object?>)JsonCodec.Parse(body)!;
            Assert.That(parsed.ContainsKey("pid"), Is.True);
            Assert.That(parsed.ContainsKey("shimHash"), Is.True);
            Assert.That(parsed["pid"], Is.EqualTo(42L));
        }

        // -------- Origin / Host / Content-Type --------

        [Test]
        public void AnyOrigin_Is403_EvenWithAValidToken()
        {
            var (status, body) = Send("POST", "/run", token: _secret.Reveal(), origin: "http://127.0.0.1:" + _port);

            Assert.That(status, Is.EqualTo(403));
            Assert.That(ParseError(body).Code, Is.EqualTo(ErrorCodes.Denied));
            Assert.That(_routeCalls, Is.EqualTo(0));
        }

        [Test]
        public void Origin_OnPing_Is403()
        {
            Assert.That(Send("GET", "/ping", origin: "http://evil.example").Status, Is.EqualTo(403));
        }

        [Test]
        public void EmptyOriginHeader_IsStillAnOrigin_403()
        {
            var req = RawPost("/run", SessionSecret.HeaderName + ": " + _secret.Reveal() + "\r\nOrigin:\r\n", RunBody());

            var (status, _) = Raw(req);

            Assert.That(status, Is.EqualTo(403));
            Assert.That(_routeCalls, Is.EqualTo(0));
        }

        [Test]
        public void WrongHostPort_Is400_EvenWithAValidToken()
        {
            var (status, body) = Send("POST", "/run", token: _secret.Reveal(), host: "127.0.0.1:1");

            Assert.That(status, Is.EqualTo(400));
            Assert.That(ParseError(body).Code, Is.EqualTo(ErrorCodes.Denied));
            Assert.That(_routeCalls, Is.EqualTo(0));
        }

        [Test]
        public void ForeignHostName_Is400_DnsRebindingShape()
        {
            var (status, _) = Send("POST", "/run", token: _secret.Reveal(), host: "evil.example:" + _port);

            Assert.That(status, Is.EqualTo(400));
            Assert.That(_routeCalls, Is.EqualTo(0));
        }

        [Test]
        public void LocalhostHostName_WithTheBoundPort_IsAccepted()
        {
            var (status, _) = Send("POST", "/run", token: _secret.Reveal(), host: "localhost:" + _port);

            Assert.That(status, Is.EqualTo(200));
            Assert.That(_routeCalls, Is.EqualTo(1));
        }

        [Test]
        public void TextPlain_WithAValidToken_Is415()
        {
            var (status, body) = Send("POST", "/run", token: _secret.Reveal(), contentType: "text/plain");

            Assert.That(status, Is.EqualTo(415));
            Assert.That(ParseError(body).Message, Is.EqualTo("Content-Type must be application/json"));
            Assert.That(_routeCalls, Is.EqualTo(0));
        }

        [Test]
        public void NoContentType_WithAValidToken_Is415()
        {
            var (status, _) = Send("POST", "/run", token: _secret.Reveal(), contentType: null);

            Assert.That(status, Is.EqualTo(415));
            Assert.That(_routeCalls, Is.EqualTo(0));
        }

        // -------- raw-socket wire cases --------

        [Test]
        public void TwoTokenHeaders_BothValid_Is401()
        {
            var t = _secret.Reveal();
            var req = RawPost("/run", SessionSecret.HeaderName + ": " + t + "\r\n" + SessionSecret.HeaderName + ": " + t + "\r\n", RunBody());

            var (status, _) = Raw(req);

            Assert.That(status, Is.EqualTo(401), "the listener joins duplicates into one comma-separated value, which is not the secret");
            Assert.That(_routeCalls, Is.EqualTo(0));
        }

        [Test]
        public void TokenHeaderName_IsCaseInsensitive()
        {
            var req = RawPost("/run", "x-rvtharness-token: " + _secret.Reveal() + "\r\n", RunBody());

            var (status, _) = Raw(req);

            Assert.That(status, Is.EqualTo(200));
            Assert.That(_routeCalls, Is.EqualTo(1));
        }

        [Test]
        public void ChunkedPost_WithoutAToken_Is401_AndNothingIsRouted()
        {
            var body = RunBody();
            var chunked =
                "POST /run HTTP/1.1\r\nHost: 127.0.0.1:" + _port + "\r\nContent-Type: application/json\r\n" +
                "Transfer-Encoding: chunked\r\nConnection: close\r\n\r\n" +
                Encoding.UTF8.GetByteCount(body).ToString("x") + "\r\n" + body + "\r\n0\r\n\r\n";

            var (status, _) = Raw(chunked);

            Assert.That(status, Is.EqualTo(401));
            Assert.That(_routeCalls, Is.EqualTo(0));
        }

        [Test]
        public void ChunkedPost_WithAValidToken_IsReadAndRouted()
        {
            var body = RunBody();
            var chunked =
                "POST /run HTTP/1.1\r\nHost: 127.0.0.1:" + _port + "\r\nContent-Type: application/json\r\n" +
                SessionSecret.HeaderName + ": " + _secret.Reveal() + "\r\n" +
                "Transfer-Encoding: chunked\r\nConnection: close\r\n\r\n" +
                Encoding.UTF8.GetByteCount(body).ToString("x") + "\r\n" + body + "\r\n0\r\n\r\n";

            var (status, _) = Raw(chunked);

            Assert.That(status, Is.EqualTo(200));
            Assert.That(_routeCalls, Is.EqualTo(1));
            Assert.That(_lastBody, Is.EqualTo(body));
        }

        [Test]
        public void DuplicateHostHeader_NeverReachesTheRouter()
        {
            // http.sys itself answers this one (an HTML 400, RS-11 Q2h); the shim never sees it.
            var req = RawPost("/run", "Host: 127.0.0.1:" + _port + "\r\n" + SessionSecret.HeaderName + ": " + _secret.Reveal() + "\r\n", RunBody());

            var (status, _) = Raw(req);

            Assert.That(status, Is.EqualTo(400));
            Assert.That(_routeCalls, Is.EqualTo(0));
        }

        [Test]
        public void NoHostHeader_NeverReachesTheRouter()
        {
            var body = RunBody();
            var req = "POST /run HTTP/1.1\r\n" + SessionSecret.HeaderName + ": " + _secret.Reveal() + "\r\n" +
                      "Content-Type: application/json\r\nContent-Length: " + Encoding.UTF8.GetByteCount(body) + "\r\nConnection: close\r\n\r\n" + body;

            var (status, _) = Raw(req);

            Assert.That(status, Is.EqualTo(400));
            Assert.That(_routeCalls, Is.EqualTo(0));
        }

        // -------- construction / binding --------

        [Test]
        public void Construction_WithANullSecret_Throws()
        {
            Assert.Throws<ArgumentNullException>(() =>
                new HttpServer(null!, () => new PingResultResponse(), (op, body, _) => new PingResultResponse()));
        }

        [Test]
        public void Listener_IsBoundToLoopbackOnly()
        {
            Assert.That(_server.BoundPort, Is.EqualTo(_port));
            Assert.That(HttpRouting.PrefixFor(_port), Does.StartWith("http://127.0.0.1:"));
        }

        [Test]
        public void NoResponseBody_ContainsTheToken_AcrossEveryOutcome()
        {
            // Send/Raw assert this on every response; exercise one of each status to be explicit.
            var t = _secret.Reveal();
            var statuses = new[]
            {
                Send("POST", "/run", token: t).Status,
                Send("POST", "/run").Status,
                Send("POST", "/run", token: t, origin: "http://x").Status,
                Send("POST", "/run", token: t, host: "evil:" + _port).Status,
                Send("POST", "/zzz", token: t).Status,
                Send("POST", "/run", token: t, contentType: "text/plain").Status,
                Send("GET", "/ping").Status,
                Send("GET", "/ping", token: t).Status,
            };

            Assert.That(statuses, Is.EqualTo(new[] { 200, 401, 403, 400, 404, 415, 200, 200 }));
        }
    }
}
