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

        // -------- WP-1.8b: CanonicalPath (the raw request target, identical on net48 and net8) --------

        [TestCase(null)]
        [TestCase("")]
        [TestCase("core/x")]
        [TestCase("http://127.0.0.1:1/run")]
        [TestCase("http://example.invalid/core/x")]
        [TestCase("*")]
        [TestCase("/a%2fb")]
        [TestCase("/a%2Fb")]
        [TestCase("/a%2e%2e")]
        [TestCase("/a\\b")]
        [TestCase("/a b")]
        [TestCase("/a\tb")]
        [TestCase("/a\r\nb")]
        [TestCase("/a\0b")]
        [TestCase("/a#f")]
        [TestCase("/a\u007fb")]
        [TestCase("/a\u0001b")]
        // WP-1.9a: every char above 0x7E is refused (the listener ANSI-decodes the raw bytes, so under a
        // UTF-8 ACP these would otherwise reach the text log as NEL / LINE SEPARATOR / other non-ASCII).
        [TestCase("/a\u0085b")]
        [TestCase("/a\u2028b")]
        [TestCase("/a\u00e9b")]
        [TestCase("/a\uff41b")]
        [TestCase("/\u0080")]
        [TestCase("/a\U0001F600b")]
        public void CanonicalPath_Table_Rejected(string? raw)
        {
            Assert.That(HttpRouting.CanonicalPath(raw), Is.EqualTo(string.Empty));
        }

        [TestCase("/run")]
        [TestCase("//run")]
        [TestCase("/core/x?y=1")]
        [TestCase("/core/x/")]
        [TestCase("/core/../run")]
        [TestCase("/CORE/X")]
        [TestCase("/")]
        [TestCase("/a~b")] // 0x7E is the last char allowed (WP-1.9a boundary)
        [TestCase("/~")]
        public void CanonicalPath_Table_ReturnedUnchanged(string raw)
        {
            Assert.That(HttpRouting.CanonicalPath(raw), Is.SameAs(raw));
        }

        [Test]
        public void CanonicalPath_LengthCap_Is2048()
        {
            var atCap = "/" + new string('a', 2047);
            var overCap = "/" + new string('a', 2048);

            Assert.That(HttpRouting.CanonicalPath(atCap), Is.EqualTo(atCap));
            Assert.That(HttpRouting.CanonicalPath(overCap), Is.EqualTo(string.Empty));
        }

        // -------- WP-1.8b: PathForLog (no query text ever reaches a log line) --------

        private const string Hex64 = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

        [TestCase("/run", "/run", TestName = "PathForLog_NoQuery_Unchanged")]
        [TestCase("/core/status", "/core/status", TestName = "PathForLog_CorePath_Unchanged")]
        [TestCase("/run?", "/run?<query>", TestName = "PathForLog_BareQuestionMark")]
        [TestCase("/run?token=" + Hex64, "/run?<query>", TestName = "PathForLog_TokenQuery")]
        [TestCase("/core/status?x=1&token=" + Hex64, "/core/status?<query>", TestName = "PathForLog_CoreTokenQuery")]
        [TestCase("/run??x=1", "/run?<query>", TestName = "PathForLog_DoubleQuestionMark")]
        [TestCase("?x", "?<query>", TestName = "PathForLog_OnlyAQuery")]
        [TestCase("", "", TestName = "PathForLog_Empty")]
        [TestCase(null, "", TestName = "PathForLog_Null")]
        public void PathForLog_Table(string? path, string expected)
        {
            Assert.That(HttpRouting.PathForLog(path), Is.EqualTo(expected));
        }

        [Test]
        public void PathForLog_OfACanonicalTargetWithATokenQuery_NeverContainsTheToken()
        {
            var raw = "/run?token=" + Hex64;
            var canonical = HttpRouting.CanonicalPath(raw);

            Assert.That(canonical, Is.EqualTo(raw), "routing keeps the untruncated target");
            Assert.That(HttpRouting.PathForLog(canonical), Does.Not.Contain(Hex64));
            Assert.That(HttpRouting.PathForLog(canonical), Does.Not.Contain("token"));
        }

        // -------- WP-1.9a: RequestLogText (the ONLY builder of an HttpServer request log line) --------

        [TestCase("POST", "/run", "", "POST /run", TestName = "RequestLogText_NoQuery_EmptySuffix")]
        [TestCase("POST", "/run?token=" + Hex64, " x", "POST /run?<query> x", TestName = "RequestLogText_TokenQuery_Stripped")]
        [TestCase("GET", null, null, "GET ", TestName = "RequestLogText_NullPathAndSuffix")]
        [TestCase(null, "/ping", null, " /ping", TestName = "RequestLogText_NullMethod")]
        [TestCase("POST", "/run??x=1", ": 401", "POST /run?<query>: 401", TestName = "RequestLogText_DoubleQuestionMark_WithStatus")]
        public void RequestLogText_Table(string? method, string? canonicalPath, string? suffix, string expected)
        {
            Assert.That(HttpRouting.RequestLogText(method, canonicalPath, suffix), Is.EqualTo(expected));
        }

        [Test]
        public void RequestLogText_WithATokenQuery_NeverContainsTheToken()
        {
            var text = HttpRouting.RequestLogText("POST", HttpRouting.CanonicalPath("/run?token=" + Hex64), " body");

            Assert.That(text, Is.EqualTo("POST /run?<query> body"));
            Assert.That(text, Does.Not.Contain(Hex64));
            Assert.That(text, Does.Not.Contain("token"));
        }

        [Test]
        public void RequestLogText_OfANonAsciiTarget_CarriesNoLineBreakChar()
        {
            // Built with casts so this source file carries no raw line-separator character.
            var lineSeparator = ((char)0x2028).ToString();
            var nextLine = ((char)0x0085).ToString();
            var text = HttpRouting.RequestLogText("GET", HttpRouting.CanonicalPath("/a" + lineSeparator + "b?x"), "");

            Assert.That(text, Is.EqualTo("GET "));
            Assert.That(text, Does.Not.Contain(lineSeparator));
            Assert.That(text, Does.Not.Contain(nextLine));
            Assert.That(text, Does.Not.Contain("\n"));
            Assert.That(text, Does.Not.Contain("\r"));
        }

        // -------- WP-1.8b: IsValidCoreName --------

        public static IEnumerable<TestCaseData> ValidCoreNames()
        {
            yield return new TestCaseData("a");
            yield return new TestCaseData("status");
            yield return new TestCaseData("a.b-c9");
            yield return new TestCaseData("0");
            yield return new TestCaseData("reloads");
            yield return new TestCaseData("reload.");
            yield return new TestCaseData(new string('a', 64)).SetName("IsValidCoreName_Accepts_64a");
        }

        [TestCaseSource(nameof(ValidCoreNames))]
        public void IsValidCoreName_Accepts(string name)
        {
            Assert.That(HttpRouting.IsValidCoreName(name), Is.True);
        }

        public static IEnumerable<TestCaseData> InvalidCoreNames()
        {
            var rows = new (string? Name, string Label)[]
            {
                (null, "null"), ("", "empty"), (new string('a', 65), "65a"), ("Status", "Status"), ("sTatus", "sTatus"),
                (".", "dot"), ("..", "dotdot"), ("-x", "dash-x"), (".x", "dot-x"), ("a..b", "a..b"), ("a/b", "a-slash-b"),
                ("a b", "a-space-b"), ("a\n", "a-LF"), ("a%2e", "a-pct2e"), ("reload", "reload"), ("\u00e9", "e-acute"),
                ("\uff41", "fullwidth-a"), ("a_b", "a_b"), ("a\0", "a-NUL"), ("a\\b", "a-backslash-b"), ("a?b", "a-query"),
                ("a#b", "a-hash"), ("\u0430", "cyrillic-a"), ("a\u2028", "a-LS"), ("x/", "trailing-slash"), ("A", "A"),
                ("a:b", "a-colon-b"), ("\u0131", "dotless-i"),
            };
            foreach (var (name, label) in rows)
            {
                yield return new TestCaseData(name).SetName("IsValidCoreName_Rejects_" + label);
            }
        }

        [TestCaseSource(nameof(InvalidCoreNames))]
        public void IsValidCoreName_Rejects(string? name)
        {
            Assert.That(HttpRouting.IsValidCoreName(name), Is.False);
        }

        // -------- WP-1.8b: OpForPost /core/{name} --------

        public static IEnumerable<TestCaseData> CoreNameRoutes()
        {
            yield return new TestCaseData("/core/status", "core.status");
            yield return new TestCaseData("/core/a.b-c", "core.a.b-c");
            yield return new TestCaseData("/core/reloads", "core.reloads");
            yield return new TestCaseData("/core/reload.", "core.reload.");
            yield return new TestCaseData("/core/run", "core.run");
            yield return new TestCaseData("/core/" + new string('a', 64), "core." + new string('a', 64)).SetName("OpForPost_MapsCoreNames_64a");
        }

        [TestCaseSource(nameof(CoreNameRoutes))]
        public void OpForPost_MapsCoreNames(string path, string expected)
        {
            Assert.That(HttpRouting.OpForPost(path), Is.EqualTo(expected));
            Assert.That(HttpRouting.CoreOpForPath(path), Is.EqualTo(expected));
        }

        [TestCase("/core/reload")]
        [TestCase("/core/reload/")]
        public void OpForPost_CoreReloadStaysTheFixedKernelRoute(string path)
        {
            Assert.That(HttpRouting.OpForPost(path), Is.EqualTo(Ops.CoreReload));
            Assert.That(HttpRouting.CoreOpForPath(path), Is.Null, "reload is never a generic core name");
        }

        public static IEnumerable<TestCaseData> CoreNearMisses()
        {
            var rows = new[]
            {
                "/core", "/core/", "/core//x", "/core/x/", "/core/x/y", "/core/X", "/Core/x", "/core/..", "/core/.",
                "/core/reload/x", "/core/reload//", "/api/core/x", "core/x", "/core/x?y=1", "/core/a%2eb", "/core/../run",
                "/core/./x", "//core/x", "/CORE/x", "/core/x#y", "/core/a\\b", "/core/-x",
            };
            foreach (var path in rows)
            {
                yield return new TestCaseData(path);
            }

            yield return new TestCaseData("/core/" + new string('a', 65)).SetName("OpForPost_CoreNearMisses_AreNull_65a");
        }

        [TestCaseSource(nameof(CoreNearMisses))]
        public void OpForPost_CoreNearMisses_AreNull(string path)
        {
            Assert.That(HttpRouting.OpForPost(path), Is.Null);
        }

        [Test]
        public void CoreOpForPath_Null_IsNull()
        {
            Assert.That(HttpRouting.CoreOpForPath(null), Is.Null);
        }

        // -------- WP-1.8b: RequiresRunPayload for core.* --------

        [TestCase("core.status")]
        [TestCase("core.x")]
        public void RequiresRunPayload_IsFalseForCoreOps(string op)
        {
            Assert.That(HttpRouting.RequiresRunPayload(op), Is.False);
        }

        [TestCase("core")]
        [TestCase("Core.x")]
        [TestCase("CORE.x")]
        [TestCase("core-x")]
        [TestCase(" core.x")]
        public void RequiresRunPayload_IsTrueForCoreLookalikes(string op)
        {
            Assert.That(HttpRouting.RequiresRunPayload(op), Is.True);
        }

        // -------- WP-1.8b: WithOp --------

        [Test]
        public void WithOp_ReplacesOp_InPlace_KeepingEveryOtherMemberAndTheOrder()
        {
            var result = HttpRouting.WithOp("{\"v\":2,\"op\":\"run\",\"id\":\"c1\",\"runId\":\"r-7\",\"x\":[1],\"o\":{\"op\":\"inner\"}}", "core.status");

            Assert.That(result, Is.EqualTo("{\"v\":2,\"op\":\"core.status\",\"id\":\"c1\",\"runId\":\"r-7\",\"x\":[1],\"o\":{\"op\":\"inner\"}}"));
        }

        [Test]
        public void WithOp_AppendsOp_WhenTheBodyHasNone()
        {
            Assert.That(HttpRouting.WithOp("{\"id\":\"c1\"}", "core.x"), Is.EqualTo("{\"id\":\"c1\",\"op\":\"core.x\"}"));
            Assert.That(HttpRouting.WithOp("{}", "core.x"), Is.EqualTo("{\"op\":\"core.x\"}"));
        }

        [Test]
        public void WithOp_DuplicateOpKeys_EndUpAsOneUrlOp()
        {
            var result = HttpRouting.WithOp("{\"op\":\"run\",\"id\":\"c1\",\"op\":\"core-reload\"}", "core.status");
            var parsed = (Dictionary<string, object?>)JsonCodec.Parse(result!)!;

            Assert.That(parsed["op"], Is.EqualTo("core.status"));
            Assert.That(parsed.Keys.Count(k => k == "op"), Is.EqualTo(1));
            Assert.That(result!.IndexOf("core-reload", StringComparison.Ordinal), Is.EqualTo(-1));
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("{bad")]
        [TestCase("null")]
        [TestCase("[1]")]
        [TestCase("\"op\"")]
        [TestCase("42")]
        [TestCase("{\"a\":1e999}")]
        [TestCase("{\"a\":-1e999}")]
        public void WithOp_NotAReserialisableObject_IsNull(string? json)
        {
            Assert.That(HttpRouting.WithOp(json, "core.x"), Is.Null);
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

        // -------- WP-1.8b: POST /core/{name} behind the same gate --------

        /// <summary>A test-name-safe spelling of a path (no '/', '.', '?').</summary>
        private static string Label(string path) =>
            path.Replace("/", "_").Replace(".", "dot").Replace("?", "q").Replace("=", "eq");

        [Test]
        public void Evaluate_CoreName_ValidTokenAndJson_Dispatches_WithTheUrlOp()
        {
            var d = E("POST", "/core/status");

            Assert.That(d.Action, Is.EqualTo(HttpAction.Dispatch));
            Assert.That(d.Op, Is.EqualTo("core.status"));
            Assert.That(d.Status, Is.EqualTo(200));
        }

        public static IEnumerable<TestCaseData> CoreRequestsWithoutAValidToken()
        {
            foreach (var path in new[] { "/core/status", "/core/Bad", "/core/a/b", "/core/", "/core/reload.", "/core/" + new string('a', 65) })
            {
                foreach (var kind in AllTokenVariants)
                {
                    yield return new TestCaseData(path, kind).SetName("Evaluate_CoreName_NoValidToken_" + (path.Length > 20 ? "65a" : Label(path)) + "_" + kind);
                }
            }
        }

        [TestCaseSource(nameof(CoreRequestsWithoutAValidToken))]
        public void Evaluate_CoreName_WithoutAValidToken_Is401_WhetherOrNotTheNameExists(string path, string kind)
        {
            var d = E("POST", path, token: TokenVariant(kind));

            AssertReject(d, 401, ErrorCodes.Unauthorized);
            Assert.That(d.Message, Is.EqualTo("missing or invalid " + SessionSecret.HeaderName), "route existence must not leak");
        }

        public static IEnumerable<TestCaseData> CoreNotFoundWithAToken()
        {
            foreach (var path in new[] { "/core/Bad", "/core/a/b", "/core/", "/core", "/core/x?y=1", "/core/x/", "/core/..", "/core/reload/x", "" })
            {
                yield return new TestCaseData(path).SetName("Evaluate_CoreName_ValidToken_404_" + (path.Length == 0 ? "empty" : Label(path)));
            }

            yield return new TestCaseData("/core/" + new string('a', 65)).SetName("Evaluate_CoreName_ValidToken_404_65a");
        }

        [TestCaseSource(nameof(CoreNotFoundWithAToken))]
        public void Evaluate_CoreName_InvalidName_WithAValidToken_Is404(string path)
        {
            var d = E("POST", path);

            AssertReject(d, 404, ErrorCodes.Exception);
            Assert.That(d.Message, Is.EqualTo(HttpRouting.UnknownRouteMessage));
        }

        [TestCase("GET")]
        [TestCase("PUT")]
        [TestCase("HEAD")]
        [TestCase("post")]
        public void Evaluate_CoreName_NonPost_Is404(string method)
        {
            AssertReject(E(method, "/core/status"), 404, ErrorCodes.Exception);
        }

        [Test]
        public void Evaluate_CoreName_WrongContentType_Is415()
        {
            AssertReject(E("POST", "/core/status", ct: "text/plain"), 415, ErrorCodes.Exception);
        }

        [Test]
        public void Evaluate_CoreName_Order_HostThenOriginThenTokenThenRouteThenContentType()
        {
            var bad = new[] { "evil.example" };
            var origin = new[] { "http://evil.example" };

            AssertReject(HttpRouting.Evaluate("POST", "/core/status", Port, bad, origin, None, "text/plain", Secret), 400, ErrorCodes.Denied);
            AssertReject(HttpRouting.Evaluate("POST", "/core/status", Port, DefaultHost, origin, ValidToken, "application/json", Secret), 403, ErrorCodes.Denied);
            AssertReject(HttpRouting.Evaluate("POST", "/core/Bad", Port, DefaultHost, None, None, "text/plain", Secret), 401, ErrorCodes.Unauthorized);
            AssertReject(HttpRouting.Evaluate("POST", "/core/Bad", Port, DefaultHost, None, ValidToken, "text/plain", Secret), 404, ErrorCodes.Exception);
            AssertReject(HttpRouting.Evaluate("POST", "/core/status", Port, DefaultHost, None, ValidToken, "text/plain", Secret), 415, ErrorCodes.Exception);
            Assert.That(HttpRouting.Evaluate("POST", "/core/status", Port, DefaultHost, None, ValidToken, "application/json", Secret).Op, Is.EqualTo("core.status"));
        }

        [Test]
        public void UnknownRouteMessage_NamesTheCoreRoute()
        {
            Assert.That(
                HttpRouting.UnknownRouteMessage,
                Is.EqualTo("unknown route; use GET /ping or POST /run|/query|/eval|/core/reload|/core/<name>|/preview|/preview/clear"));
        }

        // -------- WP-1.8b: the raw-target canonicalisation matrix, end to end through the pure gate --------
        // Each raw request target goes through exactly what HttpServer does (CanonicalPath(RawUrl), then
        // Evaluate). With the token it must resolve to EITHER the one expected core.<name> op OR 404 -
        // never run/query/eval/preview/preview-clear/core-reload; without it, always 401.

        private const string GateRelevant = "run|query|eval|preview|preview-clear|core-reload";

        public static IEnumerable<TestCaseData> RawTargetMatrix()
        {
            var rows = new (string Raw, string? Op, string Label)[]
            {
                ("/core/x", "core.x", "core-x"),
                ("/core/status", "core.status", "core-status"),
                ("/core/run", "core.run", "core-run-name"),
                ("/core/query", "core.query", "core-query-name"),
                ("/core/eval", "core.eval", "core-eval-name"),
                ("/core/preview", "core.preview", "core-preview-name"),
                ("/core/core-reload", "core.core-reload", "core-core-reload-name"),
                ("/core/ping", "core.ping", "core-ping-name"),
                ("/core/reloads", "core.reloads", "core-reloads"),
                ("/core/reload.", "core.reload.", "core-reload-dot"),
                ("/core/", null, "core-slash"),
                ("/core", null, "core"),
                ("/CORE/x", null, "CORE-x"),
                ("/Core/x", null, "Core-x"),
                ("/core/X", null, "core-X"),
                ("/core/x/", null, "core-x-slash"),
                ("/core/x/y", null, "core-x-y"),
                ("/core//x", null, "core-slashslash-x"),
                ("//core/x", null, "slashslash-core-x"),
                ("/core/..", null, "core-dotdot"),
                ("/core/.", null, "core-dot"),
                ("/core/../run", null, "core-dotdot-run"),
                ("/core/./x", null, "core-dot-x"),
                ("/core/..%2frun", null, "core-dotdot-pct2f-run"),
                ("/core/%2e%2e/run", null, "core-pct2e-run"),
                ("/core/%2e%2e", null, "core-pct2e"),
                ("/core/a%2fb", null, "core-a-pct2f-b"),
                ("/core/a%2Fb", null, "core-a-pct2F-b"),
                ("/core/a%5cb", null, "core-a-pct5c-b"),
                ("/core/a\\b", null, "core-a-backslash-b"),
                ("/core/x%00", null, "core-x-pct00"),
                ("/core/x\0", null, "core-x-NUL"),
                ("/core/%zz", null, "core-pctzz"),
                ("/core/x?y", null, "core-x-query"),
                ("/core/x?y=1", null, "core-x-query-y1"),
                ("/core/x#y", null, "core-x-fragment"),
                ("/core/a b", null, "core-a-space-b"),
                ("/core/x\r\nHost: evil", null, "core-x-CRLF"),
                ("/core/x\u007f", null, "core-x-DEL"),
                ("/core/\u00e9", null, "core-e-acute"),
                ("/core/\uff41", null, "core-fullwidth-a"),
                ("/core/a\u2028", null, "core-a-LS"),
                ("/core/reload/x", null, "core-reload-x"),
                ("/core/Reload", null, "core-Reload"),
                ("/core/-x", null, "core-dash-x"),
                ("/core/a..b", null, "core-a-dotdot-b"),
                ("/core/a_b", null, "core-a_b"),
                ("/core/" + new string('a', 65), null, "core-65a"),
                ("/core/" + new string('a', 3000), null, "core-3000a"),
                ("http://127.0.0.1:51100/core/x", null, "absolute-core-x"),
                ("http://127.0.0.1:51100/run", null, "absolute-run"),
                ("http://example.invalid/core/x", null, "absolute-foreign-core-x"),
                ("*", null, "asterisk"),
                ("core/x", null, "no-leading-slash"),
                ("", null, "empty"),
            };

            foreach (var (raw, op, label) in rows)
            {
                yield return new TestCaseData(raw, op).SetName("RawTarget_" + label);
            }

            yield return new TestCaseData("/core/" + new string('a', 64), "core." + new string('a', 64)).SetName("RawTarget_core-64a");
        }

        [TestCaseSource(nameof(RawTargetMatrix))]
        public void RawTarget_ResolvesToTheExpectedCoreOp_Or404_NeverAGateRelevantOp(string raw, string? expectedOp)
        {
            var path = HttpRouting.CanonicalPath(raw);
            var op = HttpRouting.OpForPost(path);

            Assert.That(op, Is.EqualTo(expectedOp));
            if (op != null)
            {
                Assert.That(op, Does.StartWith(Ops.CorePrefix));
                Assert.That(HttpRouting.IsValidCoreName(op.Substring(Ops.CorePrefix.Length)), Is.True);
            }

            Assert.That(GateRelevant.Split('|'), Does.Not.Contain(op));

            var authed = E("POST", path);
            if (expectedOp == null)
            {
                AssertReject(authed, 404, ErrorCodes.Exception);
            }
            else
            {
                Assert.That(authed.Action, Is.EqualTo(HttpAction.Dispatch));
                Assert.That(authed.Op, Is.EqualTo(expectedOp));
            }

            AssertReject(E("POST", path, token: None), 401, ErrorCodes.Unauthorized);
            Assert.That(E("GET", path, token: None).Action, Is.Not.EqualTo(HttpAction.PingFull));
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
        private RunScope? _routerScope;
        private int _pingCalls;
        private int _pingsThatSawAScope;

        [SetUp]
        public void SetUp()
        {
            _secret = SessionSecret.Generate();
            _routeCalls = 0;
            _lastOp = null;
            _lastBody = null;
            _scopeRunId = null;
            _scopeReqId = null;
            _routerScope = null;
            _pingCalls = 0;
            _pingsThatSawAScope = 0;
            _server = new HttpServer(
                _secret,
                () =>
                {
                    // The full ping is answered BEFORE any request scope is entered: a scope seen here is
                    // one that leaked from an earlier request on this pool thread.
                    Interlocked.Increment(ref _pingCalls);
                    if (RunScope.Current != null)
                    {
                        Interlocked.Increment(ref _pingsThatSawAScope);
                    }

                    return new PingResultResponse { Ok = true, Pid = 42, ShimHash = "deadbeef", HttpPort = 1 };
                },
                (op, body, _) =>
                {
                    Interlocked.Increment(ref _routeCalls);
                    _lastOp = op;
                    _lastBody = body;
                    // The router runs on the request's pool thread: record the log scope it sees there.
                    _scopeRunId = RunScope.CurrentRunId;
                    _scopeReqId = RunScope.CurrentReqId;
                    _routerScope = RunScope.Current;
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

        // -------- request log scope: leaks and out-of-order disposal (WP-1.8b A2, audit WP-1.7 F2/F3) --------

        private static bool IsDisposed(RunScope scope) =>
            (bool)typeof(RunScope)
                .GetField("_disposed", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .GetValue(scope)!;

        /// <summary>
        /// Order-independent HTTP leak check (WP-1.7 F2): the scope the router saw must be disposed on its
        /// pool thread once the request is answered, so no later request on ANY pool thread - here a run of
        /// authenticated full pings, answered before any scope is entered - and no following request
        /// without a runId sees it.
        /// </summary>
        [Test]
        public void HttpRequestScope_IsDisposedAfterTheResponse_AndNoLaterRequestSeesIt()
        {
            var withRunId = new RunRequest { Id = "leak1", Op = Ops.Run, AssemblyPath = "x.dll", FullClassName = "A.B", TimeoutMs = 1000, RunId = "leak-run" }.Encode();

            Assert.That(Send("POST", "/run", token: _secret.Reveal(), body: withRunId).Status, Is.EqualTo(200));
            var scope = _routerScope;
            Assert.That(scope, Is.Not.Null, "the router runs inside the request scope");
            Assert.That(scope!.RunId, Is.EqualTo("leak-run"));

            // Disposed when Handle's try block exits, just after the response is written: wait briefly.
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (!IsDisposed(scope) && sw.ElapsedMilliseconds < 5000)
            {
                Thread.Sleep(5);
            }

            Assert.That(IsDisposed(scope), Is.True, "the HTTP request scope must be disposed on its pool thread");

            for (var i = 0; i < 20; i++)
            {
                Assert.That(Send("GET", "/ping", token: _secret.Reveal()).Status, Is.EqualTo(200));
            }

            Assert.That(_pingCalls, Is.EqualTo(20));
            Assert.That(_pingsThatSawAScope, Is.EqualTo(0), "a full ping is answered outside any scope; seeing one means a leak");

            Assert.That(Send("POST", "/run", token: _secret.Reveal()).Status, Is.EqualTo(200));
            Assert.That(_scopeRunId, Is.Null, "the following request without a runId sees none");
            Assert.That(_scopeReqId, Is.EqualTo("abcd1234"));
            Assert.That(_routerScope, Is.Not.SameAs(scope));
        }

        /// <summary>WP-1.7 F3: a late dispose of a leaked inner scope must never re-install a disposed outer one.</summary>
        [Test]
        public void RunScope_OutOfOrderDisposal_LeavesNoStaleScope()
        {
            var outer = RunScope.Enter("A", "1");
            var leaked = RunScope.Enter("X", "2");
            try
            {
                outer.Dispose();
                Assert.That(RunScope.Current, Is.Null, "disposing the outer scope also unwinds the inner one it encloses");

                leaked.Dispose();
                Assert.That(RunScope.Current, Is.Null, "the late inner dispose must not make the disposed outer scope current again");
            }
            finally
            {
                leaked.Dispose();
                outer.Dispose();
            }

            Assert.That(RunScope.Current, Is.Null);
        }

        /// <summary>
        /// WP-1.7 F3, the follow-on: after out-of-order disposal, the next request on the same thread sees no
        /// scope but its own, and a stale handle disposed while that request runs does not pop it.
        /// </summary>
        [Test]
        public void RunScope_AfterOutOfOrderDisposal_AFollowingRequestOnTheSameThreadSeesNone()
        {
            var outer = RunScope.Enter("A", "1");
            var leaked = RunScope.Enter("X", "2");
            outer.Dispose();

            string? runIdSeenByNext;
            string? reqIdSeenByNext;
            using (var next = RunScope.Enter(null, "3"))
            {
                leaked.Dispose();
                Assert.That(RunScope.Current, Is.SameAs(next), "a stale handle must not pop the current request's scope");
                runIdSeenByNext = RunScope.CurrentRunId;
                reqIdSeenByNext = RunScope.CurrentReqId;
            }

            Assert.That(runIdSeenByNext, Is.Null, "nothing of A or X leaks into the next request");
            Assert.That(reqIdSeenByNext, Is.EqualTo("3"));
            Assert.That(RunScope.Current, Is.Null);

            using (RunScope.Enter(null, "4"))
            {
                Assert.That(RunScope.CurrentRunId, Is.Null);
            }

            Assert.That(RunScope.Current, Is.Null);
        }

        /// <summary>
        /// A predecessor disposed from ANOTHER thread is a no-op there (not on that thread's chain) and is
        /// skipped, never re-installed, when the inner scope is disposed on its own thread.
        /// </summary>
        [Test]
        public void RunScope_PredecessorDisposedOnAnotherThread_IsSkippedWhenRestoring()
        {
            var outer = RunScope.Enter("A", "1");
            var inner = RunScope.Enter("X", "2");
            try
            {
                RunScope? seenOnTheOtherThread = outer;
                System.Threading.Tasks.Task.Run(() =>
                {
                    outer.Dispose();
                    seenOnTheOtherThread = RunScope.Current;
                }).Wait();

                Assert.That(seenOnTheOtherThread, Is.Null, "a scope of another thread must not leak into this one");
                Assert.That(RunScope.Current, Is.SameAs(inner), "this thread's chain is untouched by the foreign dispose");

                inner.Dispose();
                Assert.That(RunScope.Current, Is.Null, "the disposed predecessor is skipped, never re-installed");
            }
            finally
            {
                inner.Dispose();
                outer.Dispose();
            }

            Assert.That(RunScope.Current, Is.Null);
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

        // -------- WP-1.8b: POST /core/{name} on the real listener --------

        private string TokenHeader() => SessionSecret.HeaderName + ": " + _secret.Reveal() + "\r\n";

        private string RawNoBody(string method, string target, string extraHeaders) =>
            method + " " + target + " HTTP/1.1\r\n" +
            "Host: 127.0.0.1:" + _port + "\r\n" +
            extraHeaders +
            (method == "GET" ? string.Empty : "Content-Length: 0\r\n") +
            "Connection: close\r\n\r\n";

        [Test]
        public void CoreRoute_ValidToken_RoutesWithUrlOpAndRewrittenBody()
        {
            var body = "{\"v\":2,\"op\":\"run\",\"id\":\"c1\",\"runId\":\"r-7\",\"token\":\"other-token-value\",\"x\":[1]}";

            var (status, responseText) = Send("POST", "/core/status", token: _secret.Reveal(), body: body);

            Assert.That(status, Is.EqualTo(200));
            Assert.That(_routeCalls, Is.EqualTo(1));
            Assert.That(_lastOp, Is.EqualTo("core.status"));
            Assert.That(_lastBody, Is.EqualTo("{\"v\":2,\"op\":\"core.status\",\"id\":\"c1\",\"runId\":\"r-7\",\"x\":[1]}"));
            var forwarded = (Dictionary<string, object?>)JsonCodec.Parse(_lastBody!)!;
            Assert.That(forwarded["op"], Is.EqualTo("core.status"));
            Assert.That(forwarded["id"], Is.EqualTo("c1"));
            Assert.That(forwarded["runId"], Is.EqualTo("r-7"));
            Assert.That(forwarded["x"], Is.EqualTo(new List<object?> { 1L }));
            Assert.That(forwarded.ContainsKey("token"), Is.False);
            Assert.That(_lastBody, Does.Not.Contain("other-token-value"));
            Assert.That(_lastBody, Does.Not.Contain(_secret.Reveal()));
            Assert.That(PipeResponse.Parse(responseText).Id, Is.EqualTo("c1"));
            Assert.That(_scopeRunId, Is.EqualTo("r-7"), "a core request runs inside its scope like every route");
        }

        [Test]
        public void CoreRoute_BodyWithoutAnOp_GetsTheUrlOp()
        {
            var (status, _) = Send("POST", "/core/status", token: _secret.Reveal(), body: "{\"id\":\"c2\"}");

            Assert.That(status, Is.EqualTo(200));
            Assert.That(_lastOp, Is.EqualTo("core.status"));
            Assert.That(_lastBody, Is.EqualTo("{\"id\":\"c2\",\"op\":\"core.status\"}"));
        }

        [Test]
        public void CoreRoute_NoToken_Is401_AndNothingRouted()
        {
            var (status, body) = Send("POST", "/core/status", body: "{}");

            Assert.That(status, Is.EqualTo(401));
            Assert.That(ParseError(body).Code, Is.EqualTo(ErrorCodes.Unauthorized));
            Assert.That(_routeCalls, Is.EqualTo(0));
        }

        [Test]
        public void CoreRoute_WrongContentType_Is415()
        {
            var (status, _) = Send("POST", "/core/status", token: _secret.Reveal(), contentType: "text/plain", body: "{}");

            Assert.That(status, Is.EqualTo(415));
            Assert.That(_routeCalls, Is.EqualTo(0));
        }

        [TestCase("", TestName = "CoreRoute_EmptyBody_Is400")]
        [TestCase("[1]", TestName = "CoreRoute_ArrayBody_Is400")]
        [TestCase("\"s\"", TestName = "CoreRoute_StringBody_Is400")]
        [TestCase("{bad", TestName = "CoreRoute_UnparseableBody_Is400")]
        [TestCase("{\"a\":1e999}", TestName = "CoreRoute_InfinityBody_Is400")]
        public void CoreRoute_MalformedBody_Is400_AndNeverRouted(string body)
        {
            var (status, text) = Send("POST", "/core/status", token: _secret.Reveal(), body: body);

            Assert.That(status, Is.EqualTo(400));
            Assert.That(ParseError(text).Message, Does.StartWith("malformed request: "));
            Assert.That(_routeCalls, Is.EqualTo(0));
        }

        /// <summary>
        /// Raw sockets (HttpClient would normalise dots and escapes). Expected statuses follow RS-13: the
        /// listener sees every target below except the four http.sys rejects (NUL, fragment, bad escape,
        /// literal space), which http.sys answers with 400 itself. A foreign absolute-form authority
        /// replaces the Host value (audit WP-1.2a F5), so the Host check answers 400 first.
        /// </summary>
        public static IEnumerable<TestCaseData> InvalidCoreTargets()
        {
            var rows = new (string Target, int WithToken, int WithoutToken, string Label)[]
            {
                ("/core/Status", 404, 401, "Status"),
                ("/core/", 404, 401, "empty-name"),
                ("/core", 404, 401, "no-slash"),
                ("/core/a/b", 404, 401, "a-b"),
                ("/core/status/", 404, 401, "trailing-slash"),
                ("/core/status?x=1", 404, 401, "query"),
                ("/core//status", 404, 401, "double-slash-inside"),
                ("//core/status", 404, 401, "double-slash-lead"),
                ("/CORE/STATUS", 404, 401, "upper"),
                ("/core/%2e%2e", 404, 401, "pct-dotdot"),
                ("/core/%2e%2e/run", 404, 401, "pct-dotdot-run"),
                ("/core/../run", 404, 401, "dotdot-run"),
                ("/core/..", 404, 401, "dotdot"),
                ("/core/./status", 404, 401, "dot-status"),
                ("/core/a%2fb", 404, 401, "pct2f"),
                ("/core/a%2Fb", 404, 401, "pct2F"),
                ("/core/a\\b", 404, 401, "backslash"),
                ("/core/reload/x", 404, 401, "reload-x"),
                ("/core/" + new string('a', 65), 404, 401, "65a"),
                ("@ABS@/core/status", 404, 401, "absolute-own-authority"),
                ("@ABS@/run", 404, 401, "absolute-own-authority-run"),
                ("http://example.invalid/core/status", 400, 400, "absolute-foreign-authority"),
                ("/core/status%00", 400, 400, "pct00-httpsys"),
                ("/core/status#f", 400, 400, "fragment-httpsys"),
                ("/core/%zz", 400, 400, "bad-escape-httpsys"),
                ("/core/a b", 400, 400, "space-httpsys"),
            };

            foreach (var (target, withToken, withoutToken, label) in rows)
            {
                yield return new TestCaseData(target, withToken, withoutToken).SetName("CoreRoute_InvalidTarget_" + label);
            }
        }

        [TestCaseSource(nameof(InvalidCoreTargets))]
        public void CoreRoute_InvalidTargets_AreNeverRouted_404WithToken_401Without(string target, int withToken, int withoutToken)
        {
            target = target.Replace("@ABS@", "http://127.0.0.1:" + _port);

            var (authedStatus, _) = Raw(RawPost(target, TokenHeader(), "{}"));
            var (anonStatus, _) = Raw(RawPost(target, string.Empty, "{}"));

            Assert.That(authedStatus, Is.EqualTo(withToken), "with the token");
            Assert.That(anonStatus, Is.EqualTo(withoutToken), "without the token");
            Assert.That(_routeCalls, Is.EqualTo(0));
        }

        [Test]
        public void OptionsAsterisk_IsNeverRouted_404WithToken_401Without()
        {
            Assert.That(Raw(RawNoBody("OPTIONS", "*", TokenHeader())).Status, Is.EqualTo(404));
            Assert.That(Raw(RawNoBody("OPTIONS", "*", string.Empty)).Status, Is.EqualTo(401));
            Assert.That(_routeCalls, Is.EqualTo(0));
        }

        /// <summary>
        /// Documents the audit WP-1.2a F3 fix: every fixed route is matched on the raw target too, so these
        /// spellings answer the same on net48 (where Url.AbsolutePath collapsed or decoded them into a route)
        /// and net8.
        /// </summary>
        [TestCase("//run")]
        [TestCase("/run//")]
        [TestCase("/run%2f")]
        [TestCase("/preview%2Fclear")]
        [TestCase("/preview%2fclear")]
        [TestCase("/run?x=1")]
        [TestCase("/%72un")]
        [TestCase("/./run")]
        [TestCase("/a/../run")]
        [TestCase("/core/../run")]
        [TestCase("/core/%2e%2e/run")]
        [TestCase("/run\\")]
        [TestCase("@ABS@/run")]
        public void FixedRoutes_RawTargetRules_NearMissesAre404_AndNeverRouted(string target)
        {
            target = target.Replace("@ABS@", "http://127.0.0.1:" + _port);

            var (status, _) = Raw(RawPost(target, TokenHeader(), RunBody()));

            Assert.That(status, Is.EqualTo(404));
            Assert.That(_routeCalls, Is.EqualTo(0));
        }

        [TestCase("/run", Ops.Run)]
        [TestCase("/run/", Ops.Run)]
        [TestCase("/core/reload", Ops.CoreReload)]
        [TestCase("/core/reload/", Ops.CoreReload)]
        [TestCase("/preview/clear", Ops.PreviewClear)]
        public void FixedRoutes_RawTargetRules_ExactTargetsStillRoute(string target, string op)
        {
            var (status, _) = Raw(RawPost(target, TokenHeader(), RunBody()));

            Assert.That(status, Is.EqualTo(200));
            Assert.That(_routeCalls, Is.EqualTo(1));
            Assert.That(_lastOp, Is.EqualTo(op));
        }

        [Test]
        public void FixedRoutes_RawTargetRules_Ping()
        {
            var full = Raw(RawNoBody("GET", "/ping", TokenHeader()));
            Assert.That(full.Status, Is.EqualTo(200));
            Assert.That(full.Text, Does.Contain("\"pid\":42"), "GET /ping with the token is still the full ping");

            Assert.That(Raw(RawNoBody("GET", "/ping?x=1", string.Empty)).Status, Is.EqualTo(401), "a query string makes it no longer the ping");
            Assert.That(Raw(RawNoBody("GET", "/ping?x=1", TokenHeader())).Status, Is.EqualTo(404));
            Assert.That(Raw(RawNoBody("GET", "//ping", string.Empty)).Status, Is.EqualTo(401));

            var minimal = Raw(RawNoBody("GET", "/ping/", string.Empty));
            Assert.That(minimal.Status, Is.EqualTo(200));
            Assert.That(minimal.Text, Does.EndWith(HttpRouting.MinimalPingBody()));
            Assert.That(_routeCalls, Is.EqualTo(0));
        }

        [Test]
        public void CoreRoute_BodyOpRunOnCoreUrl_StillCoreOp()
        {
            var (status, _) = Send("POST", "/core/status", token: _secret.Reveal(), body: "{\"op\":\"run\",\"assemblyPath\":\"x.dll\",\"fullClassName\":\"A.B\"}");

            Assert.That(status, Is.EqualTo(200));
            Assert.That(_routeCalls, Is.EqualTo(1));
            Assert.That(_lastOp, Is.EqualTo("core.status"), "the URL decides the op; the body's op is never consulted");
            var forwarded = (Dictionary<string, object?>)JsonCodec.Parse(_lastBody!)!;
            Assert.That(forwarded["op"], Is.EqualTo("core.status"));
            Assert.That(forwarded["assemblyPath"], Is.EqualTo("x.dll"));
        }

        [TestCase("core-reload")]
        [TestCase("ping")]
        [TestCase("preview")]
        [TestCase("core.other")]
        public void CoreRoute_AnyBodyOp_IsOverwrittenByTheUrlOp(string bodyOp)
        {
            Send("POST", "/core/status", token: _secret.Reveal(), body: "{\"op\":\"" + bodyOp + "\",\"id\":\"c3\"}");

            Assert.That(_lastOp, Is.EqualTo("core.status"));
            Assert.That(_lastBody, Is.EqualTo("{\"op\":\"core.status\",\"id\":\"c3\"}"));
        }

        [Test]
        public void CoreRoute_CoreReloadUrl_IsNotAGenericCoreOp()
        {
            Assert.That(Raw(RawPost("/core/reload", TokenHeader(), RunBody())).Status, Is.EqualTo(200));
            Assert.That(_lastOp, Is.EqualTo(Ops.CoreReload));
            Assert.That(_lastBody, Is.EqualTo(RunBody()), "the fixed kernel route's body is not rewritten");

            Assert.That(Raw(RawPost("/core/reload.", TokenHeader(), "{}")).Status, Is.EqualTo(200));
            Assert.That(_lastOp, Is.EqualTo("core.reload."));
            Assert.That(_routeCalls, Is.EqualTo(2));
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
