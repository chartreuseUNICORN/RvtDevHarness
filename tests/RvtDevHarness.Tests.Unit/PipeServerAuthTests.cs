using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using NUnit.Framework;
using RvtDevHarness.Protocol;
using RvtDevHarness.Shim;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// The real <see cref="PipeServer"/> (link-compiled) driven over a real named pipe with a counting stub
    /// router (WP-1.2b): the ACL of the stream it creates, the envelope-token matrix, the minimal-ping rule,
    /// loop survival, fail-closed startup, and the pure log-line builder. Every server runs on a
    /// pid in the 1.9 billion range so <c>PipeNaming.ForPid(pid)</c> can never equal a real Revit pipe.
    /// </summary>
    [TestFixture]
    public class PipeServerAuthTests
    {
        private const string Id = "abcd1234";
        private static readonly string Good = new string('b', 64);

        private SessionSecret _secret = null!;
        private PipeServer _server = null!;
        private int _pid;
        private string _pipeName = null!;
        private bool _stopped;

        private int _routeCalls;
        private int _pingCalls;
        private string? _lastOp;
        private string? _lastRequestJson;
        private bool _ackOnQueued;

        // Request log scope as seen on the loop thread (WP-1.8b A2 / audit WP-1.7 F2).
        private string? _routerScopeRunId;
        private string? _routerScopeReqId;
        private bool _routerSawScope;
        private int _routerThread;
        private bool _pingSawScope;
        private int _pingThread;

        [SetUp]
        public void SetUp()
        {
            _secret = SessionSecret.FromHex(Good);
            _routeCalls = 0;
            _pingCalls = 0;
            _lastOp = null;
            _lastRequestJson = null;
            _ackOnQueued = false;
            _routerScopeRunId = null;
            _routerScopeReqId = null;
            _routerSawScope = false;
            _routerThread = 0;
            _pingSawScope = false;
            _pingThread = 0;
            _stopped = false;
            _pid = RandomPid();
            _pipeName = PipeNaming.ForPid(_pid);
            _server = NewServer(_pid);
            _server.Start();
            Assert.That(_server.Started, Is.True, "the test server must start");
        }

        [TearDown]
        public void TearDown()
        {
            if (!_stopped)
            {
                _server?.Stop();
            }
        }

        private static int RandomPid() => 1_900_000_000 + Random.Shared.Next(0, 100_000_000);

        private PipeServer NewServer(int pid) =>
            new PipeServer(
                pid,
                _secret,
                () =>
                {
                    Interlocked.Increment(ref _pingCalls);
                    _pingSawScope = RunScope.Current != null;
                    _pingThread = Environment.CurrentManagedThreadId;
                    return new PingResultResponse { Ok = true, Pid = 42, ShimHash = "h" };
                },
                (op, requestJson, onQueued) =>
                {
                    Interlocked.Increment(ref _routeCalls);
                    _lastOp = op;
                    _lastRequestJson = requestJson;
                    _routerSawScope = RunScope.Current != null;
                    _routerScopeRunId = RunScope.CurrentRunId;
                    _routerScopeReqId = RunScope.CurrentReqId;
                    _routerThread = Environment.CurrentManagedThreadId;
                    if (_ackOnQueued)
                    {
                        // No delay after the ack: the terminal line follows at once, the worst case for a
                        // client that is not reading yet when the server writes and hangs up.
                        onQueued?.Invoke();
                    }

                    return new ErrorResponse { Code = ErrorCodes.NoCore, Message = "stub" };
                });

        // ---- wire helpers -------------------------------------------------------------------------------

        private static string Line(string op, string? tokenFragment, string id = Id, string? extra = null)
        {
            var sb = new StringBuilder();
            sb.Append("{\"v\":").Append(ProtocolConstants.Version);
            sb.Append(",\"op\":\"").Append(op).Append('"');
            sb.Append(",\"id\":\"").Append(id).Append('"');
            sb.Append(",\"assemblyPath\":\"x.dll\",\"fullClassName\":\"A.B\",\"timeoutMs\":1000");
            if (tokenFragment != null)
            {
                sb.Append(",\"token\":").Append(tokenFragment.Replace("@GOOD@", Good));
            }

            if (extra != null)
            {
                sb.Append(',').Append(extra);
            }

            sb.Append('}');
            return sb.ToString();
        }

        /// <summary>
        /// Connects, sends one line, and returns every line the server wrote until it hung up, reading
        /// straight after the write exactly like the CLI (no read posted in advance): the server must
        /// deliver every reply to a client that only starts reading once its request is out.
        /// </summary>
        private List<string> Exchange(string requestLine) => CliExchange(requestLine);

        /// <summary>
        /// The real CLI's shape (<c>RvtDevHarness.Cli.PipeClient</c>): an Asynchronous | CurrentUserOnly
        /// client writes the line, then (after <paramref name="readDelayMs"/>) reads lines with
        /// <see cref="StreamReader.ReadLineAsync()"/> until EOF. No read is posted before the write, so a
        /// reply the server lets the OS discard on Disconnect (a buffered write the client had not read
        /// yet) is lost here exactly as it is for the CLI.
        /// </summary>
        private List<string> CliExchange(string requestLine, int readDelayMs = 0)
        {
            using (var client = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
            {
                client.Connect(2000);

                var bytes = new UTF8Encoding(false).GetBytes(requestLine + "\n");
                client.Write(bytes, 0, bytes.Length);
                client.Flush();

                if (readDelayMs > 0)
                {
                    Thread.Sleep(readDelayMs);
                }

                var lines = new List<string>();
                using (var reader = new StreamReader(client, new UTF8Encoding(false), false, 4096, leaveOpen: true))
                {
                    while (true)
                    {
                        string? line;
                        try
                        {
                            var read = reader.ReadLineAsync();
                            if (!read.Wait(10000))
                            {
                                Assert.Fail("timed out waiting for the pipe server to answer or hang up; lines so far: " + lines.Count);
                            }

                            line = read.Result;
                        }
                        catch (AggregateException ex) when (ex.InnerException is IOException)
                        {
                            break;
                        }
                        catch (IOException)
                        {
                            break;
                        }

                        if (line == null)
                        {
                            break;
                        }

                        if (line.Length > 0)
                        {
                            lines.Add(line);
                        }
                    }
                }

                return lines;
            }
        }

        private PipeResponse ExpectOne(List<string> lines)
        {
            Assert.That(lines, Has.Count.EqualTo(1), "exactly one response line (no ack) expected");
            return PipeResponse.Parse(lines[0]);
        }

        private void AssertStillServing()
        {
            var lines = Exchange(Line("ping", "\"@GOOD@\""));
            var response = ExpectOne(lines) as PingResultResponse;
            Assert.That(response, Is.Not.Null, "the next connection must be served a full ping");
            Assert.That(response!.Pid, Is.EqualTo(42));
        }

        // ---- 1. ACL ---------------------------------------------------------------------------------------

        [Test]
        public void CreateServerStream_Acl_IsExactlyTheCurrentUser()
        {
            using (var s = PipeServer.CreateServerStream("rvtharness-test-" + Guid.NewGuid().ToString("N")))
            {
                PipeSecurity ps = s.GetAccessControl();
                var rules = ps.GetAccessRules(true, true, typeof(SecurityIdentifier));

                Assert.That(rules.Count, Is.EqualTo(1), "exactly one ACE");
                var rule = rules.Cast<PipeAccessRule>().Single();
                Assert.That(rule.AccessControlType, Is.EqualTo(AccessControlType.Allow));
                Assert.That((rule.PipeAccessRights & PipeAccessRights.FullControl), Is.EqualTo(PipeAccessRights.FullControl));

                using (var me = WindowsIdentity.GetCurrent())
                {
                    var identities = new[] { me.User, me.Owner };
                    Assert.That(identities, Does.Contain(rule.IdentityReference), "the ACE trustee is the current user");
                }

                var forbidden = new[]
                {
                    new SecurityIdentifier(WellKnownSidType.WorldSid, null),
                    new SecurityIdentifier(WellKnownSidType.AnonymousSid, null),
                    new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                    new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                };
                Assert.That(forbidden, Does.Not.Contain(rule.IdentityReference));
            }
        }

        // ---- 2. unauthorized matrix ---------------------------------------------------------------------

        [TestCase("run", null, TestName = "Unauthorized_Run_NoToken")]
        [TestCase("run", "\"cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc\"", TestName = "Unauthorized_Run_WrongToken")]
        [TestCase("run", "\"\"", TestName = "Unauthorized_Run_EmptyToken")]
        [TestCase("run", "123", TestName = "Unauthorized_Run_NumberToken")]
        [TestCase("run", "null", TestName = "Unauthorized_Run_NullToken")]
        [TestCase("run", "true", TestName = "Unauthorized_Run_BoolToken")]
        [TestCase("run", "\"BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB\"", TestName = "Unauthorized_Run_UpperCasedCorrectHex")]
        [TestCase("run", "\"@GOOD@ \"", TestName = "Unauthorized_Run_TrailingSpace")]
        [TestCase("run", "\" @GOOD@\"", TestName = "Unauthorized_Run_LeadingSpace")]
        [TestCase("run", "\"@GOOD@@GOOD@\"", TestName = "Unauthorized_Run_DoubledToken")]
        [TestCase("run", "\"bbbb\"", TestName = "Unauthorized_Run_ShortPrefix")]
        [TestCase("core-reload", null, TestName = "Unauthorized_CoreReload_NoToken")]
        [TestCase("core.x", null, TestName = "Unauthorized_CorePrefix_NoToken")]
        [TestCase("preview-clear", null, TestName = "Unauthorized_PreviewClear_NoToken")]
        [TestCase("zzz", null, TestName = "Unauthorized_UnknownOp_NoToken")]
        [TestCase("Ping", null, TestName = "Unauthorized_MixedCasePing_NoToken")]
        [TestCase("query", null, TestName = "Unauthorized_Query_NoToken")]
        [TestCase("eval", null, TestName = "Unauthorized_Eval_NoToken")]
        [TestCase("preview", null, TestName = "Unauthorized_Preview_NoToken")]
        public void Unauthorized_IsRefused_RouterNeverCalled_AndTheLoopSurvives(string op, string? tokenFragment)
        {
            var lines = Exchange(Line(op, tokenFragment));

            var error = ExpectOne(lines) as ErrorResponse;
            Assert.That(error, Is.Not.Null);
            Assert.That(error!.Code, Is.EqualTo(ErrorCodes.Unauthorized));
            Assert.That(error.Id, Is.EqualTo(Id));
            Assert.That(lines[0], Does.Not.Contain(Good));
            Assert.That(_routeCalls, Is.EqualTo(0), "an unauthenticated request must never reach the router");
            Assert.That(_pingCalls, Is.EqualTo(0));

            AssertStillServing();
        }

        [Test]
        public void Unauthorized_DuplicateTokenKeys_LastValueWins_AndAWrongLastValueIsRefused()
        {
            var lines = Exchange(Line("run", "\"@GOOD@\"", extra: "\"token\":\"wrong\""));

            var error = ExpectOne(lines) as ErrorResponse;
            Assert.That(error, Is.Not.Null);
            Assert.That(error!.Code, Is.EqualTo(ErrorCodes.Unauthorized));
            Assert.That(_routeCalls, Is.EqualTo(0));
        }

        // ---- 3. authed requests reach the router without the token ----------------------------------------

        [TestCase("run")]
        [TestCase("query")]
        [TestCase("eval")]
        [TestCase("core-reload")]
        [TestCase("core.x")]
        [TestCase("preview")]
        [TestCase("preview-clear")]
        public void ValidToken_ReachesRouterWithoutTheTokenField(string op)
        {
            var lines = Exchange(Line(op, "\"@GOOD@\""));

            var error = ExpectOne(lines) as ErrorResponse;
            Assert.That(error, Is.Not.Null);
            Assert.That(error!.Code, Is.EqualTo(ErrorCodes.NoCore), "the stub router answered");
            Assert.That(error.Id, Is.EqualTo(Id));
            Assert.That(_routeCalls, Is.EqualTo(1));
            Assert.That(_lastOp, Is.EqualTo(op));
            Assert.That(_lastRequestJson, Does.Not.Contain(Good));
            Assert.That(_lastRequestJson, Does.Not.Contain("\"token\""));
            Assert.That(_lastRequestJson, Does.Contain("assemblyPath"));
            Assert.That(_lastRequestJson, Does.Contain(Id));
            Assert.That(lines[0], Does.Not.Contain(Good));
        }

        /// <summary>WP-1.8b test 13: an authenticated <c>core.*</c> pipe op reaches the router unchanged in op, token-free.</summary>
        [Test]
        public void ValidToken_CoreOp_ReachesRouterAsCoreOp_WithoutToken()
        {
            var lines = Exchange("{\"v\":" + ProtocolConstants.Version + ",\"op\":\"core.status\",\"id\":\"p1\",\"token\":\"" + Good + "\"}");

            var response = ExpectOne(lines);
            Assert.That(response.Id, Is.EqualTo("p1"));
            Assert.That(_routeCalls, Is.EqualTo(1));
            Assert.That(_lastOp, Is.EqualTo("core.status"));
            var forwarded = (Dictionary<string, object?>)JsonCodec.Parse(_lastRequestJson!)!;
            Assert.That(forwarded.ContainsKey("token"), Is.False);
            Assert.That(forwarded["op"], Is.EqualTo("core.status"));
            Assert.That(forwarded["id"], Is.EqualTo("p1"));
            Assert.That(_lastRequestJson, Does.Not.Contain(Good));
            Assert.That(lines[0], Does.Not.Contain(Good));
        }

        // ---- 3b. request log scope on the pipe (WP-1.8b A2, audit WP-1.7 F2) ------------------------------
        // The pipe has ONE loop thread, so successive connections run on the same thread and a leaked scope
        // would be visible to the next one. The full-ping factory runs before any scope is entered.

        [Test]
        public void Scope_AuthedRequest_RouterRunsInsideIt_AndItIsGoneAfterwards()
        {
            ExpectOne(Exchange(Line("run", "\"@GOOD@\"", id: "q1", extra: "\"runId\":\"r-9\"")));

            Assert.That(_routeCalls, Is.EqualTo(1));
            Assert.That(_routerSawScope, Is.True);
            Assert.That(_routerScopeRunId, Is.EqualTo("r-9"));
            Assert.That(_routerScopeReqId, Is.EqualTo("q1"));

            ExpectOne(Exchange(Line("ping", "\"@GOOD@\"")));
            Assert.That(_pingCalls, Is.EqualTo(1));
            Assert.That(_pingThread, Is.EqualTo(_routerThread), "both connections ran on the one loop thread");
            Assert.That(_pingSawScope, Is.False, "the request scope must be gone once its connection is answered");
        }

        [Test]
        public void Scope_UnauthenticatedRequest_AndPings_NeverEnterAScope()
        {
            // An unauthenticated run carrying a runId: refused before any scope, router never called.
            var refused = ExpectOne(Exchange(Line("run", null, id: "u1", extra: "\"runId\":\"EVIL\""))) as ErrorResponse;
            Assert.That(refused, Is.Not.Null);
            Assert.That(refused!.Code, Is.EqualTo(ErrorCodes.Unauthorized));
            Assert.That(_routeCalls, Is.EqualTo(0));

            // The minimal (unauthenticated) ping with a runId: answered without any callback.
            Assert.That(Exchange(Line("ping", null, extra: "\"runId\":\"MINPING\"")), Has.Count.EqualTo(1));
            Assert.That(_pingCalls, Is.EqualTo(0));

            // An authenticated ping with a runId: answered BEFORE the scope, so its factory sees none, and
            // nothing from the two requests above leaked onto the loop thread either.
            ExpectOne(Exchange(Line("ping", "\"@GOOD@\"", extra: "\"runId\":\"PINGRUN\"")));
            Assert.That(_pingCalls, Is.EqualTo(1));
            Assert.That(_pingSawScope, Is.False);
            Assert.That(_routeCalls, Is.EqualTo(0));
        }

        [Test]
        public void Scope_TwoSuccessiveConnections_DoNotLeakATag()
        {
            ExpectOne(Exchange(Line("run", "\"@GOOD@\"", id: "first", extra: "\"runId\":\"r-1\"")));
            var firstThread = _routerThread;
            Assert.That(_routerScopeRunId, Is.EqualTo("r-1"));

            ExpectOne(Exchange(Line("run", "\"@GOOD@\"", id: "second")));

            Assert.That(_routeCalls, Is.EqualTo(2));
            Assert.That(_routerThread, Is.EqualTo(firstThread), "both connections ran on the one loop thread");
            Assert.That(_routerScopeRunId, Is.Null, "the second request carries no runId and must see none");
            Assert.That(_routerScopeReqId, Is.EqualTo("second"));
        }

        [Test]
        public void ValidToken_EscapedKeySpelling_IsStillScrubbedFromTheForwardedLine()
        {
            var line = Line("run", null).TrimEnd('}') + ",\"tok\\u0065n\":\"" + Good + "\"}";
            var lines = Exchange(line);

            var error = ExpectOne(lines) as ErrorResponse;
            Assert.That(error, Is.Not.Null);
            Assert.That(error!.Code, Is.EqualTo(ErrorCodes.NoCore));
            Assert.That(_routeCalls, Is.EqualTo(1));
            Assert.That(_lastRequestJson, Does.Not.Contain(Good));
            Assert.That(_lastRequestJson, Does.Not.Contain("token"));
        }

        [Test]
        public void ValidToken_Run_WithOnQueued_WritesAckThenTheTerminalLine_InOrder()
        {
            _ackOnQueued = true;
            var lines = Exchange(Line("run", "\"@GOOD@\""));

            Assert.That(lines, Has.Count.EqualTo(2));
            var ack = PipeResponse.Parse(lines[0]) as AckResponse;
            Assert.That(ack, Is.Not.Null);
            Assert.That(ack!.Id, Is.EqualTo(Id));
            var terminal = PipeResponse.Parse(lines[1]) as ErrorResponse;
            Assert.That(terminal, Is.Not.Null);
            Assert.That(terminal!.Code, Is.EqualTo(ErrorCodes.NoCore));
            Assert.That(lines[0] + lines[1], Does.Not.Contain(Good));
        }

        // ---- 4. ping rule ---------------------------------------------------------------------------------

        [TestCase(null, TestName = "Ping_NoToken_ReturnsOnlyOkAndV")]
        [TestCase("\"cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc\"", TestName = "Ping_WrongToken_ReturnsOnlyOkAndV")]
        [TestCase("\"\"", TestName = "Ping_EmptyToken_ReturnsOnlyOkAndV")]
        [TestCase("123", TestName = "Ping_NumberToken_ReturnsOnlyOkAndV")]
        public void Ping_Unauthenticated_ReturnsOnlyOkAndV(string? tokenFragment)
        {
            var lines = Exchange(Line("ping", tokenFragment));

            Assert.That(lines, Has.Count.EqualTo(1));
            var dict = JsonCodec.Parse(lines[0]) as Dictionary<string, object?>;
            Assert.That(dict, Is.Not.Null);
            Assert.That(dict!.Keys.OrderBy(k => k, StringComparer.Ordinal), Is.EqualTo(new[] { "ok", "v" }));
            Assert.That(dict["ok"], Is.EqualTo(true));
            Assert.That(Convert.ToInt64(dict["v"]), Is.EqualTo((long)ProtocolConstants.Version));
            Assert.That(lines[0], Does.Not.Contain(Good));
            Assert.That(_pingCalls, Is.EqualTo(0), "the full ping factory is not consulted");
            Assert.That(_routeCalls, Is.EqualTo(0));
        }

        [Test]
        public void Ping_ValidToken_ReturnsFullPing_WithTheRequestIdEchoed()
        {
            var lines = Exchange(Line("ping", "\"@GOOD@\""));

            Assert.That(lines, Has.Count.EqualTo(1));
            var ping = PipeResponse.Parse(lines[0]) as PingResultResponse;
            Assert.That(ping, Is.Not.Null);
            Assert.That(ping!.Pid, Is.EqualTo(42));
            Assert.That(ping.ShimHash, Is.EqualTo("h"));
            Assert.That(ping.Id, Is.EqualTo(Id));
            Assert.That(lines[0], Does.Not.Contain(Good));
            Assert.That(_pingCalls, Is.EqualTo(1));
            Assert.That(_routeCalls, Is.EqualTo(0));
        }

        // ---- 5. paths that precede or ignore auth --------------------------------------------------------------

        [Test]
        public void InvalidJson_AnswersException_BeforeAuth_WithoutEchoingTheLine()
        {
            var lines = Exchange("{\"token\":\"" + Good + "\" nope");

            var error = ExpectOne(lines) as ErrorResponse;
            Assert.That(error, Is.Not.Null);
            Assert.That(error!.Code, Is.EqualTo(ErrorCodes.Exception));
            Assert.That(lines[0], Does.Not.Contain(Good));
            Assert.That(_routeCalls, Is.EqualTo(0));

            AssertStillServing();
        }

        [Test]
        public void TooNewProtocolVersion_AnswersVersion_BeforeAuth()
        {
            var lines = Exchange("{\"v\":99,\"op\":\"run\",\"id\":\"" + Id + "\"}");

            var error = ExpectOne(lines) as ErrorResponse;
            Assert.That(error, Is.Not.Null);
            Assert.That(error!.Code, Is.EqualTo(ErrorCodes.Version));
            Assert.That(error.Id, Is.EqualTo(Id));
            Assert.That(_routeCalls, Is.EqualTo(0));
        }

        [Test]
        public void EmptyLine_GetsNoResponse_AndTheServerStillServesTheNextClient()
        {
            var lines = Exchange(string.Empty);

            Assert.That(lines, Is.Empty);
            Assert.That(_routeCalls, Is.EqualTo(0));

            AssertStillServing();
        }

        // ---- 5b. delivery to a late reader (audit F1/F4) ----------------------------------------------------
        // The server writes its reply and then disconnects. A reply must still reach a client that starts
        // reading only AFTER the server has written: with non-zero pipe buffers the write completes into the
        // buffer and Disconnect discards it. These use the CLI's shape with a 30 ms late read; they are red
        // with 4096/4096 buffers and green with 0/0.

        private const int LateReadMs = 30;

        [Test]
        public void LateReader_Unauthorized_IsDelivered()
        {
            var lines = CliExchange(Line("run", null), LateReadMs);

            var error = ExpectOne(lines) as ErrorResponse;
            Assert.That(error, Is.Not.Null);
            Assert.That(error!.Code, Is.EqualTo(ErrorCodes.Unauthorized));
            Assert.That(error.Id, Is.EqualTo(Id));
            Assert.That(_routeCalls, Is.EqualTo(0));
        }

        [Test]
        public void LateReader_MinimalPing_IsDelivered()
        {
            var lines = CliExchange(Line("ping", null), LateReadMs);

            Assert.That(lines, Has.Count.EqualTo(1), "the minimal ping reply must reach a late reader");
            var dict = JsonCodec.Parse(lines[0]) as Dictionary<string, object?>;
            Assert.That(dict, Is.Not.Null);
            Assert.That(dict!.Keys.OrderBy(k => k, StringComparer.Ordinal), Is.EqualTo(new[] { "ok", "v" }));
            Assert.That(_pingCalls, Is.EqualTo(0));
        }

        [Test]
        public void LateReader_AuthedReply_FromAnInstantRouter_IsDelivered()
        {
            var lines = CliExchange(Line("run", "\"@GOOD@\""), LateReadMs);

            var error = ExpectOne(lines) as ErrorResponse;
            Assert.That(error, Is.Not.Null);
            Assert.That(error!.Code, Is.EqualTo(ErrorCodes.NoCore), "the stub router's reply");
            Assert.That(error.Id, Is.EqualTo(Id));
            Assert.That(_routeCalls, Is.EqualTo(1));
        }

        [Test]
        public void LateReader_AckThenInstantTerminal_BothAreDelivered()
        {
            _ackOnQueued = true;
            var lines = CliExchange(Line("run", "\"@GOOD@\""), LateReadMs);

            Assert.That(lines, Has.Count.EqualTo(2), "ack AND terminal line must both reach a late reader");
            Assert.That(PipeResponse.Parse(lines[0]), Is.InstanceOf<AckResponse>());
            var terminal = PipeResponse.Parse(lines[1]) as ErrorResponse;
            Assert.That(terminal, Is.Not.Null);
            Assert.That(terminal!.Code, Is.EqualTo(ErrorCodes.NoCore));
            Assert.That(terminal.Id, Is.EqualTo(Id));
        }

        // ---- 6. stop ------------------------------------------------------------------------------------------

        [Test]
        public void Stop_ReturnsPromptly_AndThePipeIsGone()
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            _server.Stop();
            _stopped = true;
            sw.Stop();

            Assert.That(sw.Elapsed, Is.LessThan(TimeSpan.FromSeconds(3)));

            using (var client = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut))
            {
                Assert.Throws<TimeoutException>(() => client.Connect(300));
            }
        }

        // ---- 7. fail closed ---------------------------------------------------------------------------------

        [Test]
        public void Start_WhenTheNameIsAlreadyTaken_FailsClosed()
        {
            var otherPid = RandomPid();
            using (var holder = PipeServer.CreateServerStream(PipeNaming.ForPid(otherPid)))
            {
                var second = NewServer(otherPid);
                Assert.DoesNotThrow(() => second.Start());

                Assert.That(second.Started, Is.False);
                Assert.That(_routeCalls, Is.EqualTo(0));
                Assert.DoesNotThrow(() => second.Stop(), "Stop on a server that never started is a no-op");
            }
        }

        // ---- 7b. a squatter in the gap between two instances (audit F2) ------------------------------------
        // Between disposing one instance and creating the next, the name has no instance, so another server
        // can take it (max instances 1) and every create of the loop then fails. The loop must back off
        // (CreateRetryDelayMs) instead of spinning, still stop promptly, and serve again once the name frees.

        /// <summary>
        /// Races a plain (default-ACL) server instance into the gap: one thread keeps trying to create the
        /// name while this thread makes the server turn its instance over (connect, then close with no
        /// request). Returns the squatter, or null if it never won within the deadline.
        /// </summary>
        private NamedPipeServerStream? SquatTheGap(TimeSpan within)
        {
            NamedPipeServerStream? squatter = null;
            var deadline = DateTime.UtcNow + within;
            var name = _pipeName;

            var racer = new Thread(() =>
            {
                while (Volatile.Read(ref squatter) == null && DateTime.UtcNow < deadline)
                {
                    try
                    {
                        Volatile.Write(ref squatter, new NamedPipeServerStream(name, PipeDirection.InOut, 1));
                    }
                    catch (IOException)
                    {
                        // All pipe instances are busy: the server holds the name right now.
                    }
                }
            })
            {
                IsBackground = true,
                Name = "PipeServerAuthTests.Squatter",
            };
            racer.Start();

            while (Volatile.Read(ref squatter) == null && DateTime.UtcNow < deadline)
            {
                using (var c = new NamedPipeClientStream(".", name, PipeDirection.InOut))
                {
                    try
                    {
                        c.Connect(200);
                    }
                    catch (Exception ex) when (ex is TimeoutException || ex is IOException)
                    {
                    }
                }
            }

            racer.Join();
            return Volatile.Read(ref squatter);
        }

        private static void WaitUntil(Func<bool> condition, int timeoutMs, string because)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (!condition())
            {
                if (sw.ElapsedMilliseconds > timeoutMs)
                {
                    Assert.Fail(because);
                }

                Thread.Sleep(10);
            }
        }

        [Test]
        public void Squatter_InTheGap_TheLoopBacksOff_AndServesAgainOnceTheNameFrees()
        {
            var squatter = SquatTheGap(TimeSpan.FromSeconds(10));
            if (squatter == null)
            {
                Assert.Inconclusive("the squatter never won the gap between two server instances within 10 s");
            }

            using (squatter)
            {
                WaitUntil(() => _server.CreateFailures >= 1, 2000, "the loop never hit the held name");

                var before = _server.CreateFailures;
                Thread.Sleep(1000);
                var inOneSecond = _server.CreateFailures - before;

                // ~1000 / CreateRetryDelayMs attempts; a spinning loop makes thousands.
                Assert.That(inOneSecond, Is.InRange(1, 8), "create attempts in 1 s while the name is held");
                Assert.That(_routeCalls, Is.EqualTo(0));
            }

            var lines = CliExchange(Line("run", "\"@GOOD@\""));

            var error = ExpectOne(lines) as ErrorResponse;
            Assert.That(error, Is.Not.Null);
            Assert.That(error!.Code, Is.EqualTo(ErrorCodes.NoCore), "the stub router answered: the server serves an authed request again");
            Assert.That(_routeCalls, Is.EqualTo(1));
        }

        [Test]
        public void Stop_DuringACreateFailureStreak_ReturnsPromptly()
        {
            var squatter = SquatTheGap(TimeSpan.FromSeconds(10));
            if (squatter == null)
            {
                Assert.Inconclusive("the squatter never won the gap between two server instances within 10 s");
            }

            using (squatter)
            {
                WaitUntil(() => _server.CreateFailures >= 1, 2000, "the loop never hit the held name");

                var sw = System.Diagnostics.Stopwatch.StartNew();
                _server.Stop();
                _stopped = true;
                sw.Stop();

                // Stop = self-connect (at most 500 ms) + Join(2000): under 2 s means the loop thread ended
                // instead of the join timing out.
                Assert.That(sw.ElapsedMilliseconds, Is.LessThan(1900));
            }
        }

        // ---- 8. ctor -----------------------------------------------------------------------------------------

        [Test]
        public void Ctor_NullSecret_Throws()
        {
            Assert.Throws<ArgumentNullException>(() =>
                new PipeServer(
                    RandomPid(),
                    null!,
                    () => new PingResultResponse(),
                    (op, json, onQueued) => new ErrorResponse()));
        }

        [Test]
        public void Ctor_NullFactories_Throw()
        {
            Assert.Throws<ArgumentNullException>(() =>
                new PipeServer(RandomPid(), _secret, null!, (op, json, onQueued) => new ErrorResponse()));
            Assert.Throws<ArgumentNullException>(() =>
                new PipeServer(RandomPid(), _secret, () => new PingResultResponse(), null!));
        }

        // ---- A2. RequestLogLine -------------------------------------------------------------------------------

        [Test]
        public void RequestLogLine_TopLevelToken_IsRemoved_OtherFieldsStay()
        {
            var result = PipeServer.RequestLogLine(Line("run", "\"@GOOD@\""));

            Assert.That(result, Does.StartWith("PipeServer request: "));
            Assert.That(result, Does.Not.Contain(Good));
            Assert.That(result, Does.Not.Contain("token"));
            Assert.That(result, Does.Contain(Id));
            Assert.That(result, Does.Contain("assemblyPath"));
            Assert.That(result, Does.Contain("\"op\":\"run\""));
        }

        [TestCase("{\"op\":\"run\",\"token\":\"@GOOD@\",\"id\":\"i1\",\"token\":\"@GOOD@\"}", TestName = "RequestLogLine_DuplicateTokenKeys_BothSame")]
        [TestCase("{\"op\":\"run\",\"token\":\"@GOOD@\",\"id\":\"i1\",\"token\":\"zzz\"}", TestName = "RequestLogLine_DuplicateTokenKeys_HexFirst")]
        [TestCase("{\"op\":\"run\",\"token\":\"zzz\",\"id\":\"i1\",\"token\":\"@GOOD@\"}", TestName = "RequestLogLine_DuplicateTokenKeys_HexLast")]
        public void RequestLogLine_DuplicateTokenKeys_HexIsAbsent(string template)
        {
            var result = PipeServer.RequestLogLine(template.Replace("@GOOD@", Good));

            Assert.That(result, Does.Not.Contain(Good));
            Assert.That(result, Does.Not.Contain("token"));
            Assert.That(result, Does.Contain("i1"));
        }

        [Test]
        public void RequestLogLine_EscapedKeySpelling_HexIsAbsent()
        {
            var result = PipeServer.RequestLogLine("{\"op\":\"run\",\"tok\\u0065n\":\"" + Good + "\",\"id\":\"i1\"}");

            Assert.That(result, Does.Not.Contain(Good));
            Assert.That(result, Does.Not.Contain("tok"));
            Assert.That(result, Does.Contain("i1"));
        }

        [TestCase("{\"op\":\"run\",\"token\":\"@GOOD@\"", TestName = "RequestLogLine_Unparseable_Truncated")]
        [TestCase("not json at all @GOOD@", TestName = "RequestLogLine_Unparseable_Garbage")]
        [TestCase("\"@GOOD@\"", TestName = "RequestLogLine_NotAnObject_JsonString")]
        [TestCase("[\"@GOOD@\"]", TestName = "RequestLogLine_NotAnObject_JsonArray")]
        public void RequestLogLine_Unparseable_LogsOnlyTheLength(string template)
        {
            var line = template.Replace("@GOOD@", Good);
            var result = PipeServer.RequestLogLine(line);

            Assert.That(result, Is.EqualTo("PipeServer request: <unparseable request, " + line.Length + " chars>"));
            Assert.That(result, Does.Not.Contain(Good));
        }

        [Test]
        public void RequestLogLine_Null_LogsZeroLength()
        {
            Assert.That(PipeServer.RequestLogLine(null), Is.EqualTo("PipeServer request: <unparseable request, 0 chars>"));
        }

        [Test]
        public void RequestLogLine_LineWithoutToken_IsLoggedVerbatim()
        {
            var line = Line("ping", null);

            Assert.That(PipeServer.RequestLogLine(line), Is.EqualTo("PipeServer request: " + line));
        }
    }
}
