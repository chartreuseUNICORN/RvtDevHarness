using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using RvtDevHarness.Cli;
using RvtDevHarness.Cli.Commands;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// <c>rvtharness preview</c> end to end against the fake transport: the request it builds, the two
    /// output forms, and the <c>--clear</c> path that skips the build entirely.
    /// </summary>
    [TestFixture]
    public class PreviewCommandTests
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
            _tempDir = Path.Combine(Path.GetTempPath(), "RvtDevHarnessPreviewCommand", Guid.NewGuid().ToString("N"));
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

        /// <summary>Publishes one live session with a shim pipe and an HTTP port.</summary>
        private void GivenSession()
        {
            _processLister.Pids.Add(Pid);
            _pipeProber.PidsWithPipe.Add(Pid);
            new SessionStamp
            {
                Pid = Pid,
                RevitVersion = "2024",
                ShimVersion = "1.0.0",
                CanConstructCommandData = true,
                HttpPort = HttpPort,
            }.Save();
        }

        /// <summary>Scripts the shim's answer to POST /preview. The stamp matches the fake compiler's sidecar.</summary>
        private void GivenPreviewResult(PreviewResultResponse preview)
        {
            _http.ExecuteResult = new PipeClientResult { ExitCode = ExitCodes.Ok, Preview = preview };
        }

        private static PreviewResultResponse AwaitingHuman()
        {
            return new PreviewResultResponse
            {
                ChangeSetId = "cs-abc123",
                State = "awaiting-human",
                Label = "north wall",
                OptionIndex = 0,
                OptionCount = 1,
                Added = 3,
                Modified = 1,
                Deleted = 0,
                Overlay = "drawn",
                Triangles = 144,
                Elements = new List<Dictionary<string, object?>>
                {
                    new Dictionary<string, object?>
                    {
                        ["id"] = 123456L,
                        ["kind"] = "added",
                        ["category"] = "Walls",
                        ["name"] = "Basic Wall",
                        ["typeName"] = "Generic - 200mm",
                    },
                },
                Message = "created 3 elements",
                Stamp = "stamp-1",
                DurationMs = 250,
            };
        }

        private int RunPreview(params string[] args) => new PreviewCommand(_compiler).Run(args, _env);

        [Test]
        public void MissingTransaction_IsUsageErrorAndNeverReachesTheShim()
        {
            GivenSession();

            var exit = RunPreview("doc.Create.NewFamilyInstance();", "--revit-version", "2024");

            Assert.That(exit, Is.EqualTo(ExitCodes.UsageOrConfig));
            Assert.That(_err.ToString(), Does.Contain("--transaction"));
            Assert.That(_compiler.Calls, Is.EqualTo(0));
            Assert.That(_http.ExecuteCalls, Is.EqualTo(0));
        }

        [Test]
        public void AwaitingHuman_PrintsStateChangeSetCountsAndTheRibbonHint()
        {
            GivenSession();
            GivenPreviewResult(AwaitingHuman());

            var exit = RunPreview("MakeWall();", "--transaction", "north wall", "--revit-version", "2024");

            Assert.That(exit, Is.EqualTo(ExitCodes.Ok));

            var text = _out.ToString();
            Assert.That(text, Does.Contain("Preview: awaiting-human"));
            Assert.That(text, Does.Contain("Change set: cs-abc123"));
            Assert.That(text, Does.Contain("option 1/1"));
            Assert.That(text, Does.Contain("\"north wall\""));
            Assert.That(text, Does.Contain("Added 3  Modified 1  Deleted 0"));
            Assert.That(text, Does.Contain("Overlay: drawn (144 triangles)"));
            Assert.That(text, Does.Contain("Basic Wall"));
            Assert.That(text, Does.Contain("created 3 elements"));
            Assert.That(text, Does.Contain("Accept Change"));
            Assert.That(_http.LastPath, Is.EqualTo("/preview"));
        }

        [Test]
        public void PreviewedRefused_PrintsEveryFailureAndStillExitsZero()
        {
            GivenSession();
            var refused = AwaitingHuman();
            refused.State = "previewed-refused";
            refused.ChangeSetId = string.Empty;
            refused.Overlay = "none";
            refused.Triangles = 0;
            refused.Failures = new List<string>
            {
                "Error: Walls overlap [123456]",
                "Error: Element is outside the level range [123457]",
            };
            GivenPreviewResult(refused);

            var exit = RunPreview("MakeWall();", "--transaction", "north wall", "--revit-version", "2024");

            Assert.That(exit, Is.EqualTo(ExitCodes.Ok));

            var text = _out.ToString();
            Assert.That(text, Does.Contain("Preview: previewed-refused"));
            Assert.That(text, Does.Contain("Error: Walls overlap [123456]"));
            Assert.That(text, Does.Contain("Error: Element is outside the level range [123457]"));
            Assert.That(text, Does.Contain("nothing is pending"));
        }

        [Test]
        public void Json_RoundTripsTheResponseFields()
        {
            GivenSession();
            GivenPreviewResult(AwaitingHuman());

            var exit = RunPreview("MakeWall();", "--transaction", "north wall", "--revit-version", "2024", "--json");

            Assert.That(exit, Is.EqualTo(ExitCodes.Ok));

            var parsed = JsonCodec.Parse(_out.ToString().Trim()) as Dictionary<string, object?>;
            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed!["state"], Is.EqualTo("awaiting-human"));
            Assert.That(parsed["changeSetId"], Is.EqualTo("cs-abc123"));
            Assert.That(parsed["added"], Is.EqualTo(3L));
            Assert.That(parsed["exitCode"], Is.EqualTo(0L));
        }

        [Test]
        public void RequestCarriesPreviewOpLabelAndAppend()
        {
            GivenSession();
            GivenPreviewResult(AwaitingHuman());

            var exit = RunPreview(
                "MakeWall();", "--transaction", "north wall", "--label", "option B", "--append",
                "--revit-version", "2024");

            Assert.That(exit, Is.EqualTo(ExitCodes.Ok));

            var request = _http.LastRequest as PreviewRequest;
            Assert.That(request, Is.Not.Null);
            Assert.That(request!.Op, Is.EqualTo(Ops.Preview));
            Assert.That(request.Label, Is.EqualTo("option B"));
            Assert.That(request.Append, Is.True);
        }

        [Test]
        public void RequestDefaultsTheLabelAndDoesNotAppend()
        {
            GivenSession();
            GivenPreviewResult(AwaitingHuman());

            RunPreview("MakeWall();", "--transaction", "north wall", "--revit-version", "2024");

            var request = _http.LastRequest as PreviewRequest;
            Assert.That(request, Is.Not.Null);
            Assert.That(request!.Label, Is.EqualTo("preview"));
            Assert.That(request.Append, Is.False);
        }

        [Test]
        public void Clear_PostsPreviewClearWithoutBuildingAnything()
        {
            GivenSession();
            _http.ExecuteResult = new PipeClientResult
            {
                ExitCode = ExitCodes.Ok,
                Result = new RunResultResponse { Ok = true, Message = "pending change set cleared" },
            };

            var exit = RunPreview("--clear");

            Assert.That(exit, Is.EqualTo(ExitCodes.Ok));
            Assert.That(_compiler.Calls, Is.EqualTo(0));
            Assert.That(_http.LastPath, Is.EqualTo("/preview/clear"));
            Assert.That(_http.LastRequest!.Op, Is.EqualTo(Ops.PreviewClear));
            Assert.That(_out.ToString(), Does.Contain("pending change set cleared"));
        }

        [Test]
        public void Clear_PrintsNothingWasPendingFromTheResponse()
        {
            GivenSession();
            _http.ExecuteResult = new PipeClientResult
            {
                ExitCode = ExitCodes.Ok,
                Result = new RunResultResponse { Ok = true, Message = "nothing was pending" },
            };

            var exit = RunPreview("--clear", "--json");

            Assert.That(exit, Is.EqualTo(ExitCodes.Ok));

            var parsed = JsonCodec.Parse(_out.ToString().Trim()) as Dictionary<string, object?>;
            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed!["kind"], Is.EqualTo("preview-clear"));
            Assert.That(parsed["message"], Is.EqualTo("nothing was pending"));
        }

        [Test]
        public void Help_PrintsBothUsageFormsAndExitsZero()
        {
            var exit = RunPreview("--help");

            Assert.That(exit, Is.EqualTo(ExitCodes.Ok));
            Assert.That(_out.ToString(), Does.Contain("rvtharness preview --clear"));
            Assert.That(_http.ExecuteCalls, Is.EqualTo(0));
        }
    }
}
