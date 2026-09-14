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
}
