using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using RvtDevHarness.Cli;
using RvtDevHarness.Cli.Commands;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Tests.Unit
{
    [TestFixture]
    public class SnippetPlumbingTests
    {
        private const int Pid = 4321;
        private const int HttpPort = 55001;

        private string _tempDir = string.Empty;
        private string? _originalBaseDirOverride;
        private FakeProcessLister _processLister = new FakeProcessLister();
        private FakePipeProber _pipeProber = new FakePipeProber();
        private FakeHttpTransport _http = new FakeHttpTransport();
        private FakeSnippetCompiler _compiler = new FakeSnippetCompiler();
        private StringWriter _out = new StringWriter();
        private StringWriter _err = new StringWriter();
        private CliEnvironment _env = null!;

        [SetUp]
        public void SetUp()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "RvtDevHarnessSnippetPlumbing", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
            _originalBaseDirOverride = SessionStamp.BaseDirOverride;
            SessionStamp.BaseDirOverride = _tempDir;

            _processLister = new FakeProcessLister();
            _pipeProber = new FakePipeProber();
            _http = new FakeHttpTransport();
            _compiler = new FakeSnippetCompiler();
            _out = new StringWriter();
            _err = new StringWriter();
            _env = new CliEnvironment(
                _processLister, _pipeProber, new FakeFileHasher(), new FakeShimLocator(),
                _out, _err, _tempDir, appDataRoot: _tempDir, localAppDataRoot: _tempDir)
            {
                HttpTransport = _http,
            };
        }

        [TearDown]
        public void TearDown()
        {
            SessionStamp.BaseDirOverride = _originalBaseDirOverride;
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }

        /// <summary>Publishes one live session with a shim pipe and the given HTTP port.</summary>
        private void GivenSession(int httpPort = HttpPort)
        {
            _processLister.Pids.Add(Pid);
            _pipeProber.PidsWithPipe.Add(Pid);
            new SessionStamp
            {
                Pid = Pid,
                RevitVersion = "2024",
                ShimVersion = "1.0.0",
                CanConstructCommandData = true,
                HttpPort = httpPort,
            }.Save();
        }

        private void GivenSuccessfulRun(string stamp = "stamp-1", string message = "{\"title\":\"Project1\"}")
        {
            _http.ExecuteResult = new PipeClientResult
            {
                ExitCode = ExitCodes.Ok,
                Result = new RunResultResponse
                {
                    Ok = true,
                    Op = Ops.Query,
                    RevitResult = "Succeeded",
                    Message = message,
                    Stamp = stamp,
                    DurationMs = 12,
                },
            };
        }

        private int RunQuery(params string[] args) => new QueryCommand(_compiler).Run(args, _env);

        private int RunEval(params string[] args) => new EvalCommand(_compiler).Run(args, _env);

        [Test]
        public void PreflightFailure_ExitsUsageAndCompilesNothing()
        {
            GivenSession();

            var exit = RunQuery("doc.Save();", "--revit-version", "2024");

            Assert.That(exit, Is.EqualTo(ExitCodes.UsageOrConfig));
            Assert.That(_err.ToString(), Does.Contain("Save("));
            Assert.That(_compiler.Calls, Is.EqualTo(0));
            Assert.That(_http.ExecuteCalls, Is.EqualTo(0));
        }

        [Test]
        public void QueryRejectsTransactionFlag()
        {
            GivenSession();

            var exit = RunQuery("doc.Title", "--transaction", "nope", "--revit-version", "2024");

            Assert.That(exit, Is.EqualTo(ExitCodes.UsageOrConfig));
            Assert.That(_err.ToString(), Does.Contain("--transaction is not valid for 'query'"));
            Assert.That(_compiler.Calls, Is.EqualTo(0));
        }

        [Test]
        public void NoSnippet_ExitsUsage()
        {
            GivenSession();

            var exit = RunQuery("--revit-version", "2024");

            Assert.That(exit, Is.EqualTo(ExitCodes.UsageOrConfig));
            Assert.That(_err.ToString(), Does.Contain("No snippet given."));
        }

        [Test]
        public void NoRevitVersionAnywhere_ExitsUsageWithoutCompiling()
        {
            // No live session, no --revit-version, no hotreload.json in the temp working directory.
            var exit = RunQuery("doc.Title");

            Assert.That(exit, Is.EqualTo(ExitCodes.UsageOrConfig));
            Assert.That(_err.ToString(), Does.Contain("--revit-version"));
            Assert.That(_compiler.Calls, Is.EqualTo(0));
        }

        [Test]
        public void CompileFailure_ExitCodeIsPassedThroughAndNothingIsSent()
        {
            GivenSession();
            _compiler.ExitCode = ExitCodes.Failure;

            var exit = RunQuery("doc.Title", "--revit-version", "2024");

            Assert.That(exit, Is.EqualTo(ExitCodes.Failure));
            Assert.That(_http.ExecuteCalls, Is.EqualTo(0));
        }

        [Test]
        public void SessionWithoutHttpPort_ExitsNoShimPipeWithGuidance()
        {
            GivenSession(httpPort: 0);

            var exit = RunQuery("doc.Title", "--revit-version", "2024");

            Assert.That(exit, Is.EqualTo(ExitCodes.NoShimPipe));
            Assert.That(_err.ToString(), Does.Contain("no HTTP port"));
            Assert.That(_http.ExecuteCalls, Is.EqualTo(0));
        }

        [Test]
        public void Query_Success_PrintsOutputAndCanaryOk()
        {
            GivenSession();
            GivenSuccessfulRun();

            var exit = RunQuery("doc.Title", "--revit-version", "2024");

            Assert.That(exit, Is.EqualTo(ExitCodes.Ok));

            var output = _out.ToString();
            Assert.That(output, Does.Contain("Kind: query"));
            Assert.That(output, Does.Contain($"Target: pid {Pid} (http port {HttpPort})"));
            Assert.That(output, Does.Contain("Result: Succeeded"));
            Assert.That(output, Does.Contain("Output:"));
            Assert.That(output, Does.Contain("{\"title\":\"Project1\"}"));
            Assert.That(output, Does.Contain("Canary OK"));
        }

        [Test]
        public void Query_UsesQueryPathAndThirtySecondDefaultTimeout()
        {
            GivenSession();
            GivenSuccessfulRun();

            RunQuery("doc.Title", "--revit-version", "2024");

            Assert.That(_http.LastPath, Is.EqualTo("/query"));
            Assert.That(_http.LastPort, Is.EqualTo(HttpPort));
            Assert.That(_http.LastRequest, Is.Not.Null);
            Assert.That(_http.LastRequest!.TimeoutMs, Is.EqualTo(30000));
            Assert.That(_http.LastRequest.Op, Is.EqualTo(Ops.Query));
            Assert.That(_http.LastRequest.FullClassName, Is.EqualTo("RvtDevHarness.Eval.Snippet"));
            Assert.That(_http.LastRequest.AssemblyPath, Is.EqualTo(_compiler.AssemblyPath));
            Assert.That(_http.LastRequest.Id.Length, Is.EqualTo(8));
            // The client waits 15 s beyond the shim-side budget, as the pipe path does.
            Assert.That(_http.LastTimeout, Is.EqualTo(TimeSpan.FromSeconds(45)));
        }

        [Test]
        public void Eval_UsesEvalPathAndTwoMinuteDefaultTimeout()
        {
            GivenSession();
            GivenSuccessfulRun();

            var exit = RunEval("DoWork();", "--revit-version", "2024");

            Assert.That(exit, Is.EqualTo(ExitCodes.Ok));
            Assert.That(_http.LastPath, Is.EqualTo("/eval"));
            Assert.That(_http.LastRequest!.TimeoutMs, Is.EqualTo(120000));
            Assert.That(_http.LastRequest.Op, Is.EqualTo(Ops.Eval));
            Assert.That(_out.ToString(), Does.Contain("Kind: eval"));
        }

        private Dictionary<string, object?> Json() => (Dictionary<string, object?>)JsonCodec.Parse(_out.ToString())!;

        [Test]
        public void ACompileError_IsOneJsonDocument_WithTheAgentsLine()
        {
            GivenSession();
            _compiler.ExitCode = ExitCodes.Failure;
            _compiler.Diagnostics.Add(new RvtDevHarness.Cli.Snippets.SnippetDiagnostic { Stage = "compile", Code = "CS1061", Message = "no such member", Line = 2 });

            var exit = RunEval("var a = 1;\ndoc.Nope();", "--revit-version", "2024", "--json");

            Assert.That(exit, Is.EqualTo(ExitCodes.Failure));
            Assert.That(_http.ExecuteCalls, Is.Zero);
            var json = Json();
            Assert.That(json["errorCode"], Is.EqualTo("compile-failed"));
            Assert.That(json["change"], Is.EqualTo("none"));
            var diagnostic = (Dictionary<string, object?>)((List<object?>)json["diagnostics"]!)[0]!;
            Assert.That(diagnostic["line"], Is.EqualTo(2L));
            Assert.That(diagnostic["source"], Is.EqualTo("doc.Nope();"));
        }

        [Test]
        public void Eval_ATimeout_SaysTheChangeIsUnknown()
        {
            GivenSession();
            _http.ExecuteResult = new PipeClientResult
            {
                ExitCode = ExitCodes.BusyOrTimeout, Error = new ErrorResponse { Code = ErrorCodes.Timeout, Message = "no answer" },
            };

            RunEval("DoWork();", "--revit-version", "2024", "--json");

            Assert.That(Json()["change"], Is.EqualTo("unknown"));
            Assert.That(Json()["next"], Does.Contain("Check the model"));
        }

        [Test]
        public void OnWarning_IsPassedToTheWrapper_AndOnlyTheTwoValuesAreAccepted()
        {
            GivenSession();
            GivenSuccessfulRun();

            RunEval("DoWork();", "--revit-version", "2024", "--transaction", "T", "--on-warning", "rollback");
            Assert.That(_compiler.LastWrapperSource, Does.Contain("new __SnippetRunner(app, false, \"T\", true)"));

            Assert.That(RunEval("DoWork();", "--revit-version", "2024", "--on-warning", "ignore"), Is.EqualTo(ExitCodes.UsageOrConfig));
            Assert.That(RunQuery("doc.Title", "--revit-version", "2024", "--on-warning", "report"), Is.EqualTo(ExitCodes.UsageOrConfig));
        }

        [Test]
        public void TimeoutFlag_OverridesTheDefault()
        {
            GivenSession();
            GivenSuccessfulRun();

            RunQuery("doc.Title", "--revit-version", "2024", "--timeout", "5");

            Assert.That(_http.LastRequest!.TimeoutMs, Is.EqualTo(5000));
        }

        [Test]
        public void PortFlag_OverridesTheSessionStampPort()
        {
            GivenSession();
            GivenSuccessfulRun();

            RunQuery("doc.Title", "--revit-version", "2024", "--port", "9999");

            Assert.That(_http.LastPort, Is.EqualTo(9999));
        }

        [Test]
        public void PortFlag_SurvivesADiscoveryFailure()
        {
            // No Revit pids published at all, so discovery on its own would exit 2. --port names the
            // shim's HTTP listener outright, so it must not be made unreachable by discovery: the
            // snippet still compiles and is posted to the given port, with an unknown pid.
            GivenSuccessfulRun();

            var exit = RunQuery("doc.Title", "--revit-version", "2024", "--port", "5555");

            Assert.That(exit, Is.EqualTo(ExitCodes.Ok));
            Assert.That(_compiler.Calls, Is.EqualTo(1));
            Assert.That(_http.ExecuteCalls, Is.EqualTo(1));
            Assert.That(_http.LastPort, Is.EqualTo(5555));
            Assert.That(_out.ToString(), Does.Contain("Target: http port 5555 (explicit)"));
        }

        [Test]
        public void PortFlag_WithoutRevitVersionAnywhere_StillExitsUsageWithoutCompiling()
        {
            // --port only supplies the listener. The compile still needs a Revit version, and with no
            // live session to borrow one from there is nothing to fall back on but --revit-version /
            // hotreload.json — so this must fail before anything is built.
            var exit = RunQuery("doc.Title", "--port", "5555");

            Assert.That(exit, Is.EqualTo(ExitCodes.UsageOrConfig));
            Assert.That(_err.ToString(), Does.Contain("--revit-version"));
            Assert.That(_compiler.Calls, Is.EqualTo(0));
            Assert.That(_http.ExecuteCalls, Is.EqualTo(0));
        }

        [Test]
        public void GateClosed_ExitsEightWithTheRibbonHint()
        {
            GivenSession();
            _http.ExecuteResult = new PipeClientResult
            {
                ExitCode = ExitCodes.GateClosed,
                Error = new ErrorResponse
                {
                    Code = ErrorCodes.GateClosed,
                    Message = "Transaction gate is closed.",
                },
            };

            var exit = RunEval("DoWork();", "--revit-version", "2024");

            Assert.That(exit, Is.EqualTo(ExitCodes.GateClosed));
            var output = _out.ToString();
            Assert.That(output, Does.Contain("Error [gate-closed]: Transaction gate is closed."));
            Assert.That(output, Does.Contain("Ask the human to click the RvtDevHarness ribbon gate toggle (it reads 'Gate CLOSED'; one click opens it)."));
            Assert.That(output, Does.Not.Contain("Open Gate"), "the ribbon has one gate toggle; no button is called 'Open Gate'");
        }

        [Test]
        public void CanaryMismatch_ExitsStaleImplLoad()
        {
            GivenSession();
            GivenSuccessfulRun(stamp: "a-different-stamp");

            var exit = RunQuery("doc.Title", "--revit-version", "2024");

            Assert.That(exit, Is.EqualTo(ExitCodes.StaleImplLoad));
            Assert.That(_err.ToString(), Does.Contain("Stale impl load"));
            Assert.That(_err.ToString(), Does.Contain("a-different-stamp"));
        }

        [Test]
        public void Json_EmitsOneParseableObjectWithTheExpectedKeys()
        {
            GivenSession();
            GivenSuccessfulRun();

            var exit = RunQuery("doc.Title", "--revit-version", "2024", "--json");

            Assert.That(exit, Is.EqualTo(ExitCodes.Ok));

            var parsed = JsonCodec.Parse(_out.ToString().Trim()) as Dictionary<string, object?>;
            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed!["kind"], Is.EqualTo("query"));
            Assert.That(parsed["pid"], Is.EqualTo((long)Pid));
            Assert.That(parsed["port"], Is.EqualTo((long)HttpPort));
            Assert.That(parsed["exitCode"], Is.EqualTo(0L));
            Assert.That(parsed["ok"], Is.EqualTo(true));
            Assert.That(parsed["revitResult"], Is.EqualTo("Succeeded"));
            Assert.That(parsed["output"], Is.EqualTo("{\"title\":\"Project1\"}"));
            Assert.That(parsed["stamp"], Is.EqualTo("stamp-1"));
            Assert.That(parsed["durationMs"], Is.EqualTo(12L));
        }

        [Test]
        public void Json_TransportProblem_IsReported()
        {
            GivenSession();
            _http.ExecuteResult = new PipeClientResult
            {
                ExitCode = ExitCodes.NoShimPipe,
                TransportProblem = "HTTP listener not reachable on port 55001: refused",
            };

            var exit = RunQuery("doc.Title", "--revit-version", "2024", "--json");

            Assert.That(exit, Is.EqualTo(ExitCodes.NoShimPipe));
            var parsed = JsonCodec.Parse(_out.ToString().Trim()) as Dictionary<string, object?>;
            Assert.That(parsed!["transportProblem"], Does.Contain("not reachable"));
        }

        [Test]
        public void FileFlag_ReadsTheSnippetFromDiskAndWrapsIt()
        {
            GivenSession();
            GivenSuccessfulRun();
            var snippetPath = Path.Combine(_tempDir, "snip.cs");
            File.WriteAllText(snippetPath, "result = doc.Title;");

            var exit = RunQuery("--file", snippetPath, "--revit-version", "2024");

            Assert.That(exit, Is.EqualTo(ExitCodes.Ok));
            Assert.That(_compiler.LastWrapperSource, Does.Contain("result = doc.Title;"));
            Assert.That(_compiler.LastRevitVersion, Is.EqualTo("2024"));
        }

        [Test]
        public void MissingSnippetFile_ExitsUsage()
        {
            GivenSession();

            var exit = RunQuery("--file", Path.Combine(_tempDir, "nope.cs"), "--revit-version", "2024");

            Assert.That(exit, Is.EqualTo(ExitCodes.UsageOrConfig));
            Assert.That(_err.ToString(), Does.Contain("Snippet file not found"));
        }

        [Test]
        public void UsingFlag_AddsNamespacesToTheWrapper()
        {
            GivenSession();
            GivenSuccessfulRun();

            RunQuery("doc.Title", "--revit-version", "2024", "--using", "System.Text,Autodesk.Revit.DB.Structure");

            Assert.That(_compiler.LastWrapperSource, Does.Contain("using System.Text;"));
            Assert.That(_compiler.LastWrapperSource, Does.Contain("using Autodesk.Revit.DB.Structure;"));
        }

        [Test]
        public void EvalWithTransaction_WrapsTheBody()
        {
            GivenSession();
            GivenSuccessfulRun();

            RunEval("DoWork();", "--revit-version", "2024", "--transaction", "setup");

            Assert.That(_compiler.LastWrapperSource, Does.Contain("new __SnippetRunner(app, false, \"setup\", false).Run(__Body)"));
        }

        [Test]
        public void NoRevitRunning_TargetResolutionWinsAfterASuccessfulCompile()
        {
            // No sessions published: the compile still runs (so a broken snippet is reported first), then
            // discovery's exit code surfaces.
            var exit = RunQuery("doc.Title", "--revit-version", "2024");

            Assert.That(exit, Is.EqualTo(ExitCodes.NoRevit));
            Assert.That(_compiler.Calls, Is.EqualTo(1));
            Assert.That(_http.ExecuteCalls, Is.EqualTo(0));
        }
    }
}
