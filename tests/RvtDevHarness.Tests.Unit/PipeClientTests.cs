using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading.Tasks;
using NUnit.Framework;
using RvtDevHarness.Cli;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Tests.Unit
{
    [TestFixture]
    public class PipeClientTests
    {
        private static readonly string Hex = new string('a', 64);
        private static readonly string OtherHex = new string('b', 64);

        private string _dir = string.Empty;
        private string? _originalBaseDir;
        private Func<string, string?>? _originalEnv;

        // WP-1.3a: the client now looks for a session token; keep every test off the real
        // %LOCALAPPDATA%\RvtDevHarness and off the developer's real RVTHARNESS_TOKEN.
        [SetUp]
        public void SetUp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "rvt-st-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            _originalBaseDir = SessionStamp.BaseDirOverride;
            _originalEnv = SessionToken.EnvOverride;
            SessionStamp.BaseDirOverride = _dir;
            SessionToken.EnvOverride = _ => null;
        }

        [TearDown]
        public void TearDown()
        {
            SessionStamp.BaseDirOverride = _originalBaseDir;
            SessionToken.EnvOverride = _originalEnv;
            try { Directory.Delete(_dir, recursive: true); } catch (Exception) { /* best effort */ }
        }

        private static RunRequest MakeRequest()
        {
            return new RunRequest
            {
                Id = Guid.NewGuid().ToString("N").Substring(0, 8),
                AssemblyPath = @"C:\repo\bin\Debug\Impl.dll",
                FullClassName = "My.Namespace.HelloCommand",
                TimeoutMs = 120000,
            };
        }

        [Test]
        public void Success_ReturnsOkWithResultFields()
        {
            using var server = new FakeShimServer(ShimServerBehavior.Success);

            var result = PipeClient.ExecuteRun(server.PipeName, MakeRequest(), TimeSpan.FromSeconds(10));

            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.Ok));
            Assert.That(result.Result, Is.Not.Null);
            Assert.That(result.Result!.Ok, Is.True);
            Assert.That(result.Result!.Stamp, Is.EqualTo("s1"));
            Assert.That(result.Result!.DurationMs, Is.EqualTo(42));
            Assert.That(result.Error, Is.Null);
            Assert.That(result.TransportProblem, Is.Null);
        }

        [Test]
        public void CommandFailed_ReturnsFailureExitCode()
        {
            using var server = new FakeShimServer(ShimServerBehavior.CommandFailed);

            var result = PipeClient.ExecuteRun(server.PipeName, MakeRequest(), TimeSpan.FromSeconds(10));

            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.Failure));
            Assert.That(result.Result, Is.Not.Null);
            Assert.That(result.Result!.Ok, Is.False);
        }

        [Test]
        public void ExceptionError_ReturnsFailureExitCodeWithStack()
        {
            using var server = new FakeShimServer(ShimServerBehavior.ExceptionError);

            var result = PipeClient.ExecuteRun(server.PipeName, MakeRequest(), TimeSpan.FromSeconds(10));

            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.Failure));
            Assert.That(result.Error, Is.Not.Null);
            Assert.That(result.Error!.Code, Is.EqualTo(ErrorCodes.Exception));
            Assert.That(result.Error!.Stack, Does.Contain("Some.Method"));
        }

        [Test]
        public void Busy_ReturnsBusyOrTimeoutExitCode()
        {
            using var server = new FakeShimServer(ShimServerBehavior.Busy);

            var result = PipeClient.ExecuteRun(server.PipeName, MakeRequest(), TimeSpan.FromSeconds(10));

            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.BusyOrTimeout));
            Assert.That(result.Error, Is.Not.Null);
            Assert.That(result.Error!.Code, Is.EqualTo(ErrorCodes.Busy));
        }

        [Test]
        public void Timeout_ClientDeadlineElapses_ReturnsBusyOrTimeoutWithTransportProblem()
        {
            using var server = new FakeShimServer(ShimServerBehavior.Timeout);

            var result = PipeClient.ExecuteRun(server.PipeName, MakeRequest(), TimeSpan.FromSeconds(2));

            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.BusyOrTimeout));
            Assert.That(result.TransportProblem, Is.Not.Null);
            Assert.That(result.TransportProblem, Does.Contain("Timed out"));
        }

        [Test]
        public void VersionReject_ReturnsUsageOrConfigExitCode()
        {
            using var server = new FakeShimServer(ShimServerBehavior.VersionReject);

            var result = PipeClient.ExecuteRun(server.PipeName, MakeRequest(), TimeSpan.FromSeconds(10));

            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.UsageOrConfig));
            Assert.That(result.Error, Is.Not.Null);
            Assert.That(result.Error!.Code, Is.EqualTo(ErrorCodes.Version));
        }

        [Test]
        public void GateClosed_ReturnsGateClosedExitCode()
        {
            using var server = new FakeShimServer(ShimServerBehavior.GateClosed);

            var result = PipeClient.ExecuteRun(server.PipeName, MakeRequest(), TimeSpan.FromSeconds(10));

            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.GateClosed));
            Assert.That(result.ExitCode, Is.EqualTo(8));
            Assert.That(result.Error, Is.Not.Null);
            Assert.That(result.Error!.Code, Is.EqualTo(ErrorCodes.GateClosed));
        }

        [Test]
        public void Disconnect_ReturnsBusyOrTimeoutWithTransportProblem()
        {
            using var server = new FakeShimServer(ShimServerBehavior.Disconnect);

            var result = PipeClient.ExecuteRun(server.PipeName, MakeRequest(), TimeSpan.FromSeconds(10));

            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.BusyOrTimeout));
            Assert.That(result.TransportProblem, Is.Not.Null);
        }

        [Test]
        public void ContractMismatch_MapsToCoreContractMismatchExitCode()
        {
            using var server = new FakeShimServer(ShimServerBehavior.ContractMismatch);

            var result = PipeClient.ExecuteRun(server.PipeName, MakeRequest(), TimeSpan.FromSeconds(10));

            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.CoreContractMismatch));
            Assert.That(result.Error!.Code, Is.EqualTo(ErrorCodes.ContractMismatch));
        }

        [Test]
        public void NoCore_MapsToFailureExitCode()
        {
            Assert.That(PipeClient.MapErrorExitCode(ErrorCodes.NoCore), Is.EqualTo(ExitCodes.Failure));
        }

        [Test]
        public void NoServerListening_ReturnsNoShimPipeWithTransportProblem()
        {
            var pipeName = "rvtharness-test-" + Guid.NewGuid().ToString("N");

            var result = PipeClient.ExecuteRun(pipeName, MakeRequest(), TimeSpan.FromSeconds(10));

            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.NoShimPipe));
            Assert.That(result.TransportProblem, Is.Not.Null);
        }

        // ---- WP-1.3a: session token + exit 10/11 ----------------------------------------------------------

        [TestCase(ErrorCodes.Unauthorized, 10)]
        [TestCase(ErrorCodes.PyHostUnavailable, 11)]
        [TestCase(ErrorCodes.Denied, 5)] // pins the unchanged decision: `denied` stays busy/timeout
        [TestCase(ErrorCodes.Version, 7)]
        [TestCase(ErrorCodes.Busy, 5)]
        [TestCase(ErrorCodes.GateClosed, 8)]
        [TestCase(ErrorCodes.ContractMismatch, 9)]
        public void MapErrorExitCode_Rows(string code, int expected)
        {
            Assert.That(PipeClient.MapErrorExitCode(code), Is.EqualTo(expected));
        }

        [Test]
        public void Request_CarriesTheEnvToken_InTheEnvelope()
        {
            SessionToken.EnvOverride = n => n == "RVTHARNESS_TOKEN" ? Hex : null;
            using var server = new FakeShimServer(ShimServerBehavior.Success);
            var request = MakeRequest();

            var result = PipeClient.ExecuteRun(server.PipeName, request, TimeSpan.FromSeconds(10));

            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.Ok));
            var sent = (RunRequest)PipeRequest.Parse(server.ReceivedRequestJson!);
            Assert.That(sent.Token, Is.EqualTo(Hex));
            Assert.That(request.Token, Is.Null, "the caller's request object must not be left holding the token");
        }

        [Test]
        public void Request_WithNoTokenSource_OmitsTheTokenField()
        {
            using var server = new FakeShimServer(ShimServerBehavior.Success);

            var result = PipeClient.ExecuteRun(server.PipeName, MakeRequest(), TimeSpan.FromSeconds(10));

            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.Ok));
            Assert.That(server.ReceivedRequestJson, Does.Not.Contain("\"token\""));
        }

        [Test]
        public void Request_CallerToken_IsNotOverwritten()
        {
            SessionToken.EnvOverride = n => n == "RVTHARNESS_TOKEN" ? Hex : null;
            using var server = new FakeShimServer(ShimServerBehavior.Success);
            var request = MakeRequest();
            request.Token = OtherHex;

            PipeClient.ExecuteRun(server.PipeName, request, TimeSpan.FromSeconds(10));

            var sent = (RunRequest)PipeRequest.Parse(server.ReceivedRequestJson!);
            Assert.That(sent.Token, Is.EqualTo(OtherHex));
            Assert.That(request.Token, Is.EqualTo(OtherHex), "the caller's own token is left as it was");
        }

        [Test]
        public void Unauthorized_EndToEnd_MapsToExit10_WithHint()
        {
            using var server = new OneShotErrorServer(
                "rvtharness-test-" + Guid.NewGuid().ToString("N"), ErrorCodes.Unauthorized, "missing or invalid token");

            var result = PipeClient.ExecuteRun(server.PipeName, MakeRequest(), TimeSpan.FromSeconds(10));

            Assert.That(result.ExitCode, Is.EqualTo(10));
            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.Unauthorized));
            Assert.That(result.Error, Is.Not.Null);
            Assert.That(result.Error!.Code, Is.EqualTo("unauthorized"));
            Assert.That(result.Error.Message, Does.Contain("lockstep"));
            Assert.That(result.Error.Message, Does.Contain("no token was sent"));
        }

        [Test]
        public void Unauthorized_WithEnvToken_NeverLeaksTheTokenIntoAnyResultText()
        {
            SessionToken.EnvOverride = n => n == "RVTHARNESS_TOKEN" ? Hex : null;
            using var server = new OneShotErrorServer(
                "rvtharness-test-" + Guid.NewGuid().ToString("N"), ErrorCodes.Unauthorized, "missing or invalid token");

            var result = PipeClient.ExecuteRun(server.PipeName, MakeRequest(), TimeSpan.FromSeconds(10));

            Assert.That(result.ExitCode, Is.EqualTo(10));
            Assert.That(server.ReceivedLine, Does.Contain(Hex), "sanity: the token did go out on the wire");
            Assert.That(result.Error!.Message, Does.Contain("env RVTHARNESS_TOKEN"));
            Assert.That(result.Error.Message, Does.Not.Contain(Hex));
            Assert.That(result.Error.Encode(), Does.Not.Contain(Hex));
            Assert.That(result.TransportProblem ?? string.Empty, Does.Not.Contain(Hex));
            Assert.That(result.Result?.Encode() ?? string.Empty, Does.Not.Contain(Hex));
        }

        [Test]
        public void PyHostUnavailable_EndToEnd_MapsToExit11()
        {
            using var server = new OneShotErrorServer(
                "rvtharness-test-" + Guid.NewGuid().ToString("N"), ErrorCodes.PyHostUnavailable, "no python host");

            var result = PipeClient.ExecuteRun(server.PipeName, MakeRequest(), TimeSpan.FromSeconds(10));

            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.PyHostUnavailable));
            Assert.That(result.Error!.Message, Is.EqualTo("no python host"), "only unauthorized/version are annotated");
        }

        [Test]
        public void VersionReject_MessageCarriesLockstepHint()
        {
            using var server = new FakeShimServer(ShimServerBehavior.VersionReject);

            var result = PipeClient.ExecuteRun(server.PipeName, MakeRequest(), TimeSpan.FromSeconds(10));

            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.UsageOrConfig));
            Assert.That(result.Error!.Message, Does.Contain("protocol v" + ProtocolConstants.Version));
            Assert.That(result.Error.Message, Does.Contain("lockstep"));
            Assert.That(result.Error.Message, Does.StartWith("unsupported protocol version"));
        }

        // ---- WP-1.3a audit fixes: F4 (no echoed token in any output), F5 (mutants M4 and M6) -----------------

        private static string NewPipeName() => "rvtharness-test-" + Guid.NewGuid().ToString("N");

        private static string IdOf(string? line)
        {
            try { return PipeRequest.Parse(line!).Id; } catch (Exception) { return "id"; }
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
            // F4: a peer that reflects the request line into every field of its error reply.
            SessionToken.EnvOverride = n => n == "RVTHARNESS_TOKEN" ? Hex : null;
            var sent = callerToken ? OtherHex : Hex;
            using var server = new OneShotErrorServer(NewPipeName(), line => new ErrorResponse
            {
                Id = "id-" + line,
                Code = code,
                Message = "echo " + line,
                Stack = "at " + line,
                RunId = line,
            }.Encode());
            var request = MakeRequest();
            if (callerToken)
            {
                request.Token = OtherHex;
            }

            var result = PipeClient.ExecuteRun(server.PipeName, request, TimeSpan.FromSeconds(10));

            Assert.That(server.ReceivedLine, Does.Contain(sent), "sanity: the token went out on the wire");
            Assert.That(server.SentLine, Does.Contain(sent), "sanity: the peer echoed it back");
            Assert.That(result.Error, Is.Not.Null);
            Assert.That(result.Error!.Code, Is.EqualTo(code));
            Assert.That(result.ExitCode, Is.EqualTo(PipeClient.MapErrorExitCode(code)));
            AssertNoToken(result, sent);
            Assert.That(result.Error.Stack, Does.Contain(PipeClient.RedactedText), "scrubbed in place, not dropped");
        }

        [Test]
        public void EchoingPeer_UpperCasedEcho_IsRedactedToo()
        {
            SessionToken.EnvOverride = n => n == "RVTHARNESS_TOKEN" ? Hex : null;
            using var server = new OneShotErrorServer(NewPipeName(), line => new ErrorResponse
            {
                Id = IdOf(line),
                Code = ErrorCodes.Exception,
                Message = "ECHO " + line!.ToUpperInvariant(),
            }.Encode());

            var result = PipeClient.ExecuteRun(server.PipeName, MakeRequest(), TimeSpan.FromSeconds(10));

            Assert.That(server.SentLine, Does.Contain(Hex.ToUpperInvariant()), "sanity: the peer echoed it upper-cased");
            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.Failure));
            AssertNoToken(result, Hex);
        }

        /// <summary>
        /// A reply whose token has its first character \u-escaped: the literal scrub of the raw line cannot see it,
        /// so only the parsed-field scrubs (Annotate / Redact(result) / Redact(preview)) can.
        /// </summary>
        internal static string EscapedEchoReply(string kind, string hex)
        {
            var esc = "\\u0061" + hex.Substring(1);
            switch (kind)
            {
                case "error":
                    return "{\"type\":\"error\",\"id\":\"" + esc + "\",\"code\":\"exception\",\"message\":\"echo " + esc
                        + "\",\"stack\":\"" + esc + "\",\"runId\":\"" + esc + "\"}";
                case "result":
                    return "{\"type\":\"result\",\"op\":\"run\",\"id\":\"" + esc + "\",\"ok\":true,\"revitResult\":\"" + esc
                        + "\",\"message\":\"echo " + esc + "\",\"stamp\":\"" + esc + "\",\"tempFolder\":\"" + esc + "\",\"runId\":\"" + esc + "\"}";
                default:
                    return "{\"type\":\"result\",\"op\":\"preview\",\"id\":\"" + esc + "\",\"changeSetId\":\"" + esc + "\",\"state\":\"" + esc
                        + "\",\"label\":\"" + esc + "\",\"overlay\":\"" + esc + "\",\"message\":\"echo " + esc + "\",\"stamp\":\"" + esc
                        + "\",\"failures\":[\"" + esc + "\"],\"elements\":[{\"name\":\"" + esc + "\"}]}";
            }
        }

        /// <summary>
        /// A reply whose <c>type</c> is the token with its first character \u-escaped: the literal scrub cannot see it,
        /// and <c>PipeResponse.Parse</c> echoes the DECODED value in its <c>Unknown response type</c> message (WP-1.3a R2(b)).
        /// </summary>
        internal static string EscapedTypeReply(string hex)
        {
            return "{\"type\":\"" + "\\u0061" + hex.Substring(1) + "\"}";
        }

        /// <summary>
        /// A full ping result carrying the token (first character \u-escaped) in three string fields and nested in the
        /// <c>coreStatus</c> / <c>pendingChange</c> bags (dict value, array element, object inside an array; WP-1.3a R2(a)).
        /// </summary>
        internal static string EscapedPingReply(string hex)
        {
            var esc = "\\u0061" + hex.Substring(1);
            return "{\"type\":\"result\",\"op\":\"ping\",\"id\":\"p1\",\"ok\":true,\"pid\":4242"
                + ",\"shimVersion\":\"" + esc + "\",\"coreStamp\":\"" + esc + "\",\"coreAssembly\":\"" + esc + "\""
                + ",\"coreStatus\":{\"k\":\"" + esc + "\",\"n\":[\"" + esc + "\"]}"
                + ",\"pendingChange\":{\"opt\":[{\"label\":\"" + esc + "\"}]}}";
        }

        [TestCase("error")]
        [TestCase("result")]
        [TestCase("preview")]
        public void EchoingPeer_JsonEscapedEcho_IsRedactedFromTheParsedFields(string kind)
        {
            SessionToken.EnvOverride = n => n == "RVTHARNESS_TOKEN" ? Hex : null;
            using var server = new OneShotErrorServer(NewPipeName(), _ => EscapedEchoReply(kind, Hex));

            var result = PipeClient.ExecuteRun(server.PipeName, MakeRequest(), TimeSpan.FromSeconds(10));

            Assert.That(server.SentLine, Does.Not.Contain(Hex), "sanity: the raw line does not carry the literal token");
            Assert.That(result.Error?.Message ?? result.Result?.Message ?? result.Preview?.Message, Is.EqualTo("echo " + PipeClient.RedactedText));
            AssertNoToken(result, Hex);
        }

        [Test]
        public void EchoingPeer_RunResult_NeverReturnsTheToken()
        {
            SessionToken.EnvOverride = n => n == "RVTHARNESS_TOKEN" ? Hex : null;
            using var server = new OneShotErrorServer(NewPipeName(), line => new RunResultResponse
            {
                Id = "id-" + line,
                Op = Ops.Run,
                Ok = true,
                RevitResult = line!,
                Message = "echo " + line,
                Stamp = line!,
                TempFolder = line,
                RunId = line,
            }.Encode());

            var result = PipeClient.ExecuteRun(server.PipeName, MakeRequest(), TimeSpan.FromSeconds(10));

            Assert.That(server.SentLine, Does.Contain(Hex), "sanity: the peer echoed it back");
            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.Ok));
            Assert.That(result.Result, Is.Not.Null);
            AssertNoToken(result, Hex);
        }

        [Test]
        public void EchoingPeer_PreviewResult_NeverReturnsTheToken()
        {
            SessionToken.EnvOverride = n => n == "RVTHARNESS_TOKEN" ? Hex : null;
            using var server = new OneShotErrorServer(NewPipeName(), line => new PreviewResultResponse
            {
                Id = IdOf(line),
                State = "awaiting-human",
                Label = line!,
                Message = "echo " + line,
                Failures = new List<string> { line! },
                // The element KEY is not field-scrubbed: only the literal scrub of the raw line covers it.
                Elements = new List<Dictionary<string, object?>> { new Dictionary<string, object?> { ["name"] = line, ["k-" + line] = 1L } },
            }.Encode());

            var result = PipeClient.ExecuteRun(server.PipeName, MakeRequest(), TimeSpan.FromSeconds(10));

            Assert.That(server.SentLine, Does.Contain(Hex), "sanity: the peer echoed it back");
            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.Ok));
            Assert.That(result.Preview, Is.Not.Null);
            AssertNoToken(result, Hex);
        }

        [TestCase(ErrorCodes.Exception)]
        [TestCase(ErrorCodes.Version)]
        [TestCase(ErrorCodes.Unauthorized)]
        [TestCase(ErrorCodes.Denied)]
        public void Annotate_RedactsTheSentTokenFromEveryField_ForEveryCode(string code)
        {
            var upper = Hex.ToUpperInvariant();
            var e = new ErrorResponse { Id = "i" + Hex, Code = code, Message = "m " + Hex + " " + upper, Stack = "s " + upper, RunId = Hex };

            PipeClient.Annotate(e, new TokenLookup { Token = Hex, Source = "env RVTHARNESS_TOKEN" });

            Assert.That(e.Code, Is.EqualTo(code));
            foreach (var text in new[] { e.Id, e.Code, e.Message, e.Stack!, e.RunId!, e.Encode() })
            {
                Assert.That(text, Does.Not.Contain(Hex).IgnoreCase);
            }
        }

        [Test]
        public void Annotate_TokenAsTheCode_IsRedacted_AndMapsToTheDefaultExit()
        {
            var e = new ErrorResponse { Code = Hex, Message = "x" };

            PipeClient.Annotate(e, new TokenLookup { Token = Hex, Source = "file" });

            Assert.That(e.Code, Is.EqualTo(PipeClient.RedactedText));
            Assert.That(PipeClient.MapErrorExitCode(e.Code), Is.EqualTo(ExitCodes.Failure));
        }

        [Test]
        public void Annotate_NoTokenSent_LeavesTheTextAlone()
        {
            var e = new ErrorResponse { Code = ErrorCodes.Exception, Message = "echo " + Hex };

            PipeClient.Annotate(e, new TokenLookup { Token = null, Source = "none" });

            Assert.That(e.Message, Is.EqualTo("echo " + Hex));
        }

        [Test]
        public void ClientPipeOptions_AreAsynchronousAndCurrentUserOnly()
        {
            // F5/M4: the client half of the different-user-squatter control. A behavioural test needs a pipe owned
            // by another SID, which an unelevated process cannot create; ExecuteRun opens the pipe with exactly this.
            Assert.That(PipeClient.ClientPipeOptions, Is.EqualTo(PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly));
        }

        // ---- WP-1.9d: audit WP-1.3a re-audit R1 (+F9), R2, R3 ----------------------------------------------------

        [TestCase("ok")]
        [TestCase("true")]
        [TestCase("e")]
        [TestCase("a")]
        [TestCase(" ")]
        [TestCase("not valid")]
        [TestCase("")]
        public void CallerToken_NotWellFormed_IsNeitherSentNorUsedToRedact(string token)
        {
            // R1/F9: the pipe applies the HTTP rule. A short token used as the "sent" token would rewrite the raw reply
            // ("ok" flips ok:true, "true"/"e" break the JSON); a dropped one is not on the wire at all.
            using var server = new OneShotErrorServer(NewPipeName(), line => new RunResultResponse
            {
                Id = IdOf(line),
                Ok = true,
                Message = "ok true e a",
            }.Encode());
            var request = MakeRequest();
            request.Token = token;

            var result = PipeClient.ExecuteRun(server.PipeName, request, TimeSpan.FromSeconds(10));

            Assert.That(result.TransportProblem, Is.Null);
            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.Ok));
            Assert.That(result.Result, Is.Not.Null);
            Assert.That(result.Result!.Ok, Is.True);
            Assert.That(result.Result.Message, Is.EqualTo("ok true e a"), "not redacted with the dropped token");
            Assert.That(server.ReceivedLine, Is.Not.Null);
            Assert.That(server.ReceivedLine, Does.Not.Contain("\"token\""), "a dropped caller token is not sent");
            Assert.That(request.Token, Is.EqualTo(token), "the caller's own value is left as it was");
        }

        [Test]
        public void EchoingPeer_EscapedTypeField_MalformedText_NeverReturnsTheToken()
        {
            // R2(b): the decoded type is echoed by Parse's FormatException; the literal raw scrub cannot see it.
            SessionToken.EnvOverride = n => n == "RVTHARNESS_TOKEN" ? Hex : null;
            using var server = new OneShotErrorServer(NewPipeName(), _ => EscapedTypeReply(Hex));

            var result = PipeClient.ExecuteRun(server.PipeName, MakeRequest(), TimeSpan.FromSeconds(10));

            Assert.That(server.ReceivedLine, Does.Contain(Hex), "sanity: the token went out on the wire");
            Assert.That(server.SentLine, Does.Not.Contain(Hex), "sanity: the raw line does not carry the literal token");
            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.BusyOrTimeout));
            Assert.That(result.TransportProblem, Does.Contain("Unknown response type '" + PipeClient.RedactedText + "'"));
            AssertNoToken(result, Hex);
        }

        [Test]
        public void ExecuteRun_OpensTheClientPipeOnlyThroughPipeFactory_WithAsynchronousAndCurrentUserOnly()
        {
            // R3: the options ExecuteRun REALLY passes, not just the property value (kills inlining Asynchronous at
            // the call site, a direct constructor call, and dropping CurrentUserOnly).
            var original = PipeClient.PipeFactory;
            var calls = new List<(string Name, PipeOptions Options)>();
            try
            {
                PipeClient.PipeFactory = (name, options) =>
                {
                    calls.Add((name, options));
                    return original(name, options);
                };
                using var server = new FakeShimServer(ShimServerBehavior.Success);

                var result = PipeClient.ExecuteRun(server.PipeName, MakeRequest(), TimeSpan.FromSeconds(10));

                Assert.That(calls, Has.Count.EqualTo(1));
                Assert.That(calls[0].Name, Is.EqualTo(server.PipeName));
                Assert.That(calls[0].Options, Is.EqualTo(PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly));
                Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.Ok));
            }
            finally
            {
                PipeClient.PipeFactory = original;
            }
        }

        [Test]
        public void Redact_PingResult_ScrubsEveryStringFieldAndNestedValues()
        {
            PingResultResponse Make() => new PingResultResponse
            {
                Id = Hex,
                Ok = true,
                Pid = 4242,
                RevitVersion = Hex,
                ShimVersion = Hex.ToUpperInvariant(),
                ShimHash = Hex,
                CoreStamp = Hex,
                CoreAssembly = Hex,
                CoreStatus = new Dictionary<string, object?>
                {
                    ["k"] = Hex,
                    ["long"] = 42L,
                    ["n"] = new List<object?> { Hex, 42L, new Dictionary<string, object?> { ["deep"] = "x " + Hex } },
                },
                PendingChange = new Dictionary<string, object?>
                {
                    ["opt"] = new List<object?> { new Dictionary<string, object?> { ["label"] = Hex } },
                    ["sel"] = new Dictionary<string, object?> { ["name"] = Hex, ["on"] = true },
                },
            };

            var p = Make();
            var returned = PipeClient.Redact(p, Hex);

            Assert.That(returned, Is.SameAs(p));
            Assert.That(p.Encode(), Does.Not.Contain(Hex).IgnoreCase);
            foreach (var field in new[] { p.Id, p.RevitVersion, p.ShimVersion, p.ShimHash, p.CoreStamp, p.CoreAssembly })
            {
                Assert.That(field, Is.EqualTo(PipeClient.RedactedText));
            }

            Assert.That(p.CoreStatus!.ContainsKey("k"), Is.True, "keys are left alone");
            Assert.That(p.CoreStatus["k"], Is.EqualTo(PipeClient.RedactedText));
            Assert.That(p.CoreStatus["long"], Is.EqualTo(42L), "non-string values are left alone");
            var n = (List<object?>)p.CoreStatus["n"]!;
            Assert.That(n[0], Is.EqualTo(PipeClient.RedactedText));
            Assert.That(n[1], Is.EqualTo(42L));
            Assert.That(((Dictionary<string, object?>)n[2]!)["deep"], Is.EqualTo("x " + PipeClient.RedactedText));
            var opt = (List<object?>)p.PendingChange!["opt"]!;
            Assert.That(((Dictionary<string, object?>)opt[0]!)["label"], Is.EqualTo(PipeClient.RedactedText));
            var sel = (Dictionary<string, object?>)p.PendingChange["sel"]!;
            Assert.That(sel["name"], Is.EqualTo(PipeClient.RedactedText));
            Assert.That(sel["on"], Is.EqualTo(true));

            foreach (var none in new string?[] { null, string.Empty })
            {
                var untouched = Make();
                var expected = untouched.Encode();
                Assert.That(PipeClient.Redact(untouched, none), Is.SameAs(untouched));
                Assert.That(untouched.Encode(), Is.EqualTo(expected), "no token sent: nothing to scrub");
                Assert.That(untouched.ShimVersion, Is.EqualTo(Hex.ToUpperInvariant()));
            }
        }

        /// <summary>A request whose encoding throws, recording the token it carried at that moment.</summary>
        private sealed class ThrowingRunRequest : RunRequest
        {
            private readonly Exception _toThrow;

            public ThrowingRunRequest(Exception toThrow)
            {
                _toThrow = toThrow;
                Id = "throw001";
                AssemblyPath = @"C:\repo\bin\Debug\Impl.dll";
                FullClassName = "My.Namespace.HelloCommand";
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

        [Test]
        public void TransportThrowsMidExchange_IOException_TokenIsRestored()
        {
            // F5/M6: the exchange fails after the envelope token was set; the caller's object must not keep it.
            SessionToken.EnvOverride = n => n == "RVTHARNESS_TOKEN" ? Hex : null;
            using var server = new FakeShimServer(ShimServerBehavior.Success);
            var request = new ThrowingRunRequest(new IOException("pipe broke mid-exchange"));

            var result = PipeClient.ExecuteRun(server.PipeName, request, TimeSpan.FromSeconds(10));

            Assert.That(request.EncodeCalled, Is.True, "sanity: the exchange got as far as encoding");
            Assert.That(request.TokenAtEncode, Is.EqualTo(Hex), "sanity: the token was on the request when it threw");
            Assert.That(request.Token, Is.Null);
            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.BusyOrTimeout));
            AssertNoToken(result, Hex);
        }

        [Test]
        public void TransportThrowsMidExchange_Unhandled_TokenIsRestored()
        {
            SessionToken.EnvOverride = n => n == "RVTHARNESS_TOKEN" ? Hex : null;
            using var server = new FakeShimServer(ShimServerBehavior.Success);
            var request = new ThrowingRunRequest(new InvalidOperationException("boom"));

            Assert.Throws<InvalidOperationException>(() => PipeClient.ExecuteRun(server.PipeName, request, TimeSpan.FromSeconds(10)));

            Assert.That(request.TokenAtEncode, Is.EqualTo(Hex), "sanity: the token was on the request when it threw");
            Assert.That(request.Token, Is.Null);
        }

        // ---- WP-DOC: core.* replies are terminal through the general Execute ----------------------------------------

        private static CoreOpRequest MakeCoreRequest() => new CoreOpRequest
        {
            Op = "core.doc.list",
            Id = Guid.NewGuid().ToString("N").Substring(0, 8),
            TimeoutMs = 60000,
        };

        [TestCase(true, ExitCodes.Ok)]
        [TestCase(false, ExitCodes.Failure)]
        public void CoreResult_IsTerminal_ReturnsPromptlyWithCoreSet(bool ok, int expectedExit)
        {
            // Ack first, as the shim does, then the core result: the client must stop here, not wait for the deadline.
            using var server = new OneShotErrorServer(NewPipeName(), line =>
                new AckResponse { Id = IdOf(line) }.Encode() + "\n" +
                new CoreResultResponse { Id = IdOf(line), Op = "core.doc.list", Ok = ok, Data = "{\"count\":0}" }.Encode());
            var watch = System.Diagnostics.Stopwatch.StartNew();

            var result = PipeClient.Execute(server.PipeName, MakeCoreRequest(), TimeSpan.FromSeconds(20));

            watch.Stop();
            Assert.That(watch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(10)), "a core result must be terminal");
            Assert.That(result.ExitCode, Is.EqualTo(expectedExit));
            Assert.That(result.Core, Is.Not.Null);
            Assert.That(result.Core!.Ok, Is.EqualTo(ok));
            Assert.That(result.Core.Op, Is.EqualTo("core.doc.list"));
            Assert.That(result.Core.Data, Is.EqualTo("{\"count\":0}"));
            Assert.That(result.Result, Is.Null);
            Assert.That(result.Preview, Is.Null);
            Assert.That(result.Error, Is.Null);
            Assert.That(result.TransportProblem, Is.Null);
        }

        [Test]
        public void CoreRequest_IsSentWithTheEnvTokenAndOnlyItsSetFields()
        {
            SessionToken.EnvOverride = n => n == "RVTHARNESS_TOKEN" ? Hex : null;
            using var server = new OneShotErrorServer(NewPipeName(), line =>
                new CoreResultResponse { Id = IdOf(line), Op = "core.doc.switch", Ok = true, Data = "{}" }.Encode());
            var request = MakeCoreRequest();
            request.Op = "core.doc.switch";
            request.Title = "a";

            var result = PipeClient.Execute(server.PipeName, request, TimeSpan.FromSeconds(10));

            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.Ok));
            var sent = (Dictionary<string, object?>)JsonCodec.Parse(server.ReceivedLine!)!;
            Assert.That(sent.Keys, Is.EquivalentTo(new[] { "v", "op", "id", "timeoutMs", "title", "token" }));
            Assert.That(sent["token"], Is.EqualTo(Hex));
            Assert.That(request.Token, Is.Null, "the caller's request object must not be left holding the token");
        }

        [Test]
        public void EchoingPeer_CoreResult_NeverReturnsTheToken()
        {
            SessionToken.EnvOverride = n => n == "RVTHARNESS_TOKEN" ? Hex : null;
            using var server = new OneShotErrorServer(NewPipeName(), line => new CoreResultResponse
            {
                Id = "id-" + line,
                Op = "core.doc.list",
                Ok = false,
                Data = JsonCodec.Serialize(new Dictionary<string, object?>
                {
                    ["refused"] = "not-found",
                    ["message"] = "echo " + line,
                    ["nested"] = new List<object?> { new Dictionary<string, object?> { ["x"] = line } },
                }),
            }.Encode());

            var result = PipeClient.Execute(server.PipeName, MakeCoreRequest(), TimeSpan.FromSeconds(10));

            Assert.That(server.SentLine, Does.Contain(Hex), "sanity: the peer echoed it back");
            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.Failure));
            Assert.That(result.Core, Is.Not.Null);
            Assert.That(result.Core!.Data, Does.Not.Contain(Hex).IgnoreCase);
            Assert.That(result.Core.Data, Does.Contain(PipeClient.RedactedText));
            Assert.That(result.Core.Id, Does.Not.Contain(Hex).IgnoreCase);
            Assert.That(result.Core.Encode(), Does.Not.Contain(Hex).IgnoreCase);
        }

        [Test]
        public void EchoingPeer_CoreResult_JsonEscapedEcho_IsRedactedFromData()
        {
            // The literal scrub of the raw line cannot see a \u-escaped token; Data is re-serialized after parsing, so
            // the token is literal there and the Redact(CoreResultResponse) text scrub catches it.
            SessionToken.EnvOverride = n => n == "RVTHARNESS_TOKEN" ? Hex : null;
            var esc = "\\u0061" + Hex.Substring(1);
            using var server = new OneShotErrorServer(NewPipeName(), line =>
                "{\"type\":\"result\",\"op\":\"core.doc.list\",\"id\":\"" + IdOf(line) + "\",\"ok\":true,\"data\":{\"message\":\"echo " + esc + "\"}}");

            var result = PipeClient.Execute(server.PipeName, MakeCoreRequest(), TimeSpan.FromSeconds(10));

            Assert.That(server.SentLine, Does.Not.Contain(Hex), "sanity: the raw line does not carry the literal token");
            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.Ok));
            Assert.That(result.Core!.Data, Does.Not.Contain(Hex).IgnoreCase);
            Assert.That(result.Core.Data, Does.Contain("echo " + PipeClient.RedactedText));
        }

        [Test]
        public void Execute_ErrorReplyToACoreRequest_MapsAsBefore()
        {
            using var server = new OneShotErrorServer(NewPipeName(), ErrorCodes.GateClosed, "the transaction gate is closed");

            var result = PipeClient.Execute(server.PipeName, MakeCoreRequest(), TimeSpan.FromSeconds(10));

            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.GateClosed));
            Assert.That(result.Error!.Code, Is.EqualTo(ErrorCodes.GateClosed));
            Assert.That(result.Core, Is.Null);
        }

        [Test]
        public void RunRequest_CoreResultLine_IsSkipped_RunResultIsReturned()
        {
            // Audit M1: a core.* result is terminal only for a core.* request; a run request keeps reading.
            using var server = new OneShotErrorServer(NewPipeName(), line =>
                new AckResponse { Id = IdOf(line) }.Encode() + "\n" +
                new CoreResultResponse { Id = IdOf(line), Op = "core.doc.list", Ok = true, Data = "{\"count\":0}" }.Encode() + "\n" +
                new RunResultResponse { Id = IdOf(line), Ok = true, Stamp = "s-run", DurationMs = 7 }.Encode());

            var result = PipeClient.ExecuteRun(server.PipeName, MakeRequest(), TimeSpan.FromSeconds(10));

            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.Ok));
            Assert.That(result.Core, Is.Null, "a core result must not end a run request");
            Assert.That(result.Result, Is.Not.Null);
            Assert.That(result.Result!.Stamp, Is.EqualTo("s-run"));
            Assert.That(result.TransportProblem, Is.Null);
        }

        /// <summary>
        /// A one-shot named-pipe server that reads one request line and answers one error. Separate from
        /// <see cref="FakeShimServer"/> so the unauthorized / py-host-unavailable rows need no new fake behavior.
        /// </summary>
        private sealed class OneShotErrorServer : IDisposable
        {
            private readonly Func<string?, string> _reply;
            private readonly NamedPipeServerStream? _pipe;
            private readonly Task? _task;

            public string PipeName { get; }
            public string? ReceivedLine { get; private set; }

            /// <summary>The exact reply line this server wrote (so an echo test can prove the peer did echo).</summary>
            public string? SentLine { get; private set; }
            public bool Started => _pipe != null;

            public OneShotErrorServer(string pipeName, string code, string message)
                : this(pipeName, line => new ErrorResponse { Id = IdOf(line), Code = code, Message = message }.Encode())
            {
            }

            /// <summary>Answers one request with whatever <paramref name="reply"/> builds from the received line.</summary>
            public OneShotErrorServer(string pipeName, Func<string?, string> reply)
            {
                PipeName = pipeName;
                _reply = reply;
                try
                {
                    _pipe = new NamedPipeServerStream(
                        pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                }
                catch (IOException)
                {
                    return; // name already taken (e.g. a live shim): caller checks Started
                }

                _task = Task.Run(Serve);
            }

            private void Serve()
            {
                try
                {
                    _pipe!.WaitForConnection();
                    using var reader = new StreamReader(_pipe, new UTF8Encoding(false), false, 4096, leaveOpen: true);
                    var line = reader.ReadLine();
                    ReceivedLine = line;

                    var reply = _reply(line);
                    SentLine = reply;

                    using var writer = new StreamWriter(_pipe, new UTF8Encoding(false)) { AutoFlush = true };
                    writer.Write(reply + "\n");
                    _pipe.WaitForPipeDrain();
                }
                catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException)
                {
                    // client went away
                }
                finally
                {
                    try { _pipe!.Disconnect(); } catch (Exception) { /* already gone */ }
                }
            }

            public void Dispose()
            {
                try { _task?.Wait(TimeSpan.FromSeconds(5)); } catch (Exception) { /* best effort */ }
                _pipe?.Dispose();
            }
        }
    }
}
