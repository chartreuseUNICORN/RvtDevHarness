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
    /// Mirrors <see cref="ReloadRunCommandTests"/> for the core hot-swap verb. The two behaviours that make
    /// reload-core different from reload-run get their own assertions: it resolves ONLY the <c>core</c>
    /// entry (never <c>lastRun</c>), and it never writes <c>last-run.json</c>.
    /// </summary>
    [TestFixture]
    public class ReloadCoreCommandTests
    {
        private string _tempDir = string.Empty;
        private string _lastRunDir = string.Empty;
        private string? _originalLastRunBaseDirOverride;
        private string? _originalSessionBaseDirOverride;
        private FakeProcessRunner _runner = new FakeProcessRunner();
        private FakeHttpTransport _http = new FakeHttpTransport();
        private StringWriter _out = new StringWriter();
        private StringWriter _err = new StringWriter();
        private CliEnvironment _env = null!;

        [SetUp]
        public void SetUp()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "RvtDevHarnessReloadCoreTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);

            // Stand-in for the built core assembly; the command only checks that it exists.
            File.WriteAllText(Path.Combine(_tempDir, "RvtDevHarness.Core.dll"), "not a real assembly");
            File.WriteAllText(Path.Combine(_tempDir, "Impl.dll"), "not a real assembly");

            _lastRunDir = Path.Combine(_tempDir, "lastrun-appdata");
            _originalLastRunBaseDirOverride = LastRun.BaseDirOverride;
            LastRun.BaseDirOverride = _lastRunDir;

            _originalSessionBaseDirOverride = SessionStamp.BaseDirOverride;
            SessionStamp.BaseDirOverride = Path.Combine(_tempDir, "sessions");

            _runner = new FakeProcessRunner();
            _http = new FakeHttpTransport();
            _out = new StringWriter();
            _err = new StringWriter();
            _env = new CliEnvironment(new FakeProcessLister(), new FakePipeProber(), new FakeFileHasher(),
                new FakeShimLocator(), _out, _err, _tempDir)
            {
                ProcessRunner = _runner,
                HttpTransport = _http,
            };
        }

        [TearDown]
        public void TearDown()
        {
            LastRun.BaseDirOverride = _originalLastRunBaseDirOverride;
            SessionStamp.BaseDirOverride = _originalSessionBaseDirOverride;
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }

        /// <summary>A config carrying BOTH a lastRun command and a core entry, so the two can't be confused.</summary>
        private void WriteConfigWithCore()
        {
            var json = @"{
                ""version"": 1,
                ""revitVersion"": ""2024"",
                ""commands"": {
                    ""hello"": {
                        ""assemblyPath"": ""Impl.dll"",
                        ""fullClassName"": ""My.Namespace.HelloCommand"",
                        ""project"": ""Impl.csproj"",
                        ""configuration"": ""Debug""
                    }
                },
                ""core"": {
                    ""assemblyPath"": ""RvtDevHarness.Core.dll"",
                    ""project"": ""RvtDevHarness.Core.csproj"",
                    ""configuration"": ""Debug R{rv}""
                },
                ""lastRun"": ""hello""
            }";
            File.WriteAllText(Path.Combine(_tempDir, "hotreload.json"), json);
        }

        private void WriteConfigWithoutCore()
        {
            var json = @"{
                ""version"": 1,
                ""revitVersion"": ""2024"",
                ""commands"": {
                    ""hello"": {
                        ""assemblyPath"": ""Impl.dll"",
                        ""fullClassName"": ""My.Namespace.HelloCommand"",
                        ""project"": ""Impl.csproj"",
                        ""configuration"": ""Debug""
                    }
                },
                ""lastRun"": ""hello""
            }";
            File.WriteAllText(Path.Combine(_tempDir, "hotreload.json"), json);
        }

        private void WriteSidecar(string stamp)
        {
            File.WriteAllText(
                Path.Combine(_tempDir, "RvtDevHarness.Core.stamp.json"), $@"{{""stamp"":""{stamp}""}}");
        }

        /// <summary>reload-core must never touch the last-run record; it is not a run.</summary>
        private void AssertNoLastRunWritten()
        {
            Assert.That(
                Directory.Exists(_lastRunDir) && File.Exists(Path.Combine(_lastRunDir, "last-run.json")),
                Is.False,
                "reload-core must never write last-run.json.");
        }

        [Test]
        public void BuildsTheCoreProject_NotLastRunsProject()
        {
            WriteConfigWithCore();
            WriteSidecar("s1");
            _runner.ExitCode = 0;
            using var server = new FakeShimServer(ShimServerBehavior.Success);

            var exit = new ReloadCoreCommand().Run(new[] { "--pipe", server.PipeName }, _env);

            Assert.That(exit, Is.EqualTo(ExitCodes.Ok));
            Assert.That(_runner.Calls, Is.EqualTo(1));
            Assert.That(_runner.LastArguments, Does.Contain("RvtDevHarness.Core.csproj"));
            Assert.That(_runner.LastArguments, Does.Contain("-p:SkipAddinDeploy=true"));
            Assert.That(_runner.LastArguments, Does.Contain("Debug R24"));
            Assert.That(_runner.LastArguments, Does.Not.Contain("Impl.csproj"));
            AssertNoLastRunWritten();
        }

        [Test]
        public void Success_SendsCoreReloadOpWithTheCoreAssemblyPath()
        {
            WriteConfigWithCore();
            WriteSidecar("s1"); // FakeShimServer.Success answers with stamp "s1"
            _runner.ExitCode = 0;
            using var server = new FakeShimServer(ShimServerBehavior.Success);

            var exit = new ReloadCoreCommand().Run(new[] { "--pipe", server.PipeName }, _env);

            Assert.That(exit, Is.EqualTo(ExitCodes.Ok));
            Assert.That(_out.ToString(), Does.Contain("Core reloaded:"));
            Assert.That(_out.ToString(), Does.Contain("Canary OK"));

            var request = JsonCodec.Parse(server.ReceivedRequestJson!) as Dictionary<string, object?>;
            Assert.That(request, Is.Not.Null);
            Assert.That(request!["op"], Is.EqualTo(Ops.CoreReload));
            Assert.That((string)request["assemblyPath"]!, Is.EqualTo(Path.Combine(_tempDir, "RvtDevHarness.Core.dll")));
            Assert.That(request["fullClassName"], Is.EqualTo(string.Empty));
            AssertNoLastRunWritten();
        }

        [Test]
        public void CanaryMismatch_ReturnsStaleImplLoad()
        {
            WriteConfigWithCore();
            WriteSidecar("s2"); // disagrees with the payload stamp "s1"
            _runner.ExitCode = 0;
            using var server = new FakeShimServer(ShimServerBehavior.Success);

            var exit = new ReloadCoreCommand().Run(new[] { "--pipe", server.PipeName }, _env);

            Assert.That(exit, Is.EqualTo(ExitCodes.StaleImplLoad));
            Assert.That(_err.ToString(), Does.Contain("Stale impl load"));
            Assert.That(_err.ToString(), Does.Contain("s2"));
            Assert.That(_err.ToString(), Does.Contain("s1"));
            AssertNoLastRunWritten();
        }

        [Test]
        public void ContractMismatch_ReturnsCoreContractMismatchWithTheShimsMessage()
        {
            WriteConfigWithCore();
            WriteSidecar("s1");
            _runner.ExitCode = 0;
            using var server = new FakeShimServer(ShimServerBehavior.ContractMismatch);

            var exit = new ReloadCoreCommand().Run(new[] { "--pipe", server.PipeName }, _env);

            Assert.That(exit, Is.EqualTo(ExitCodes.CoreContractMismatch));
            Assert.That(_err.ToString(), Does.Contain("reinstall shim"));
            AssertNoLastRunWritten();
        }

        [Test]
        public void Busy_ReturnsBusyOrTimeoutWithTheRunInFlightMessage()
        {
            WriteConfigWithCore();
            WriteSidecar("s1");
            _runner.ExitCode = 0;
            using var server = new FakeShimServer(ShimServerBehavior.Busy);

            var exit = new ReloadCoreCommand().Run(new[] { "--pipe", server.PipeName }, _env);

            Assert.That(exit, Is.EqualTo(ExitCodes.BusyOrTimeout));
            Assert.That(_err.ToString(), Does.Contain("a run is in flight; retry when it completes"));
            AssertNoLastRunWritten();
        }

        [Test]
        public void BuildFails_ShortCircuitsBeforeAnyPipeTraffic()
        {
            WriteConfigWithCore();
            _runner.ExitCode = 1;

            var exit = new ReloadCoreCommand().Run(new[] { "--pipe", "unused" }, _env);

            Assert.That(exit, Is.EqualTo(ExitCodes.Failure));
            AssertNoLastRunWritten();
        }

        [Test]
        public void TransportFailure_ReturnsNoShimPipe()
        {
            WriteConfigWithCore();
            WriteSidecar("s1");
            _runner.ExitCode = 0;

            var exit = new ReloadCoreCommand().Run(
                new[] { "--pipe", "rvtharness-nonexistent-" + Guid.NewGuid().ToString("N") }, _env);

            Assert.That(exit, Is.EqualTo(ExitCodes.NoShimPipe));
            AssertNoLastRunWritten();
        }

        [Test]
        public void NoCoreEntry_ReportsTheInstalledCoreAndExitsOkWithoutBuilding()
        {
            WriteConfigWithoutCore();

            var exit = new ReloadCoreCommand().Run(new[] { "--pipe", "unused" }, _env);

            Assert.That(exit, Is.EqualTo(ExitCodes.Ok));
            Assert.That(_runner.Calls, Is.EqualTo(0), "nothing to build when the repo has no core entry.");
            var text = _out.ToString();
            Assert.That(text, Does.Contain("No \"core\" entry in hotreload.json"));
            Assert.That(text, Does.Contain("(unknown: no HTTP port)"));
            Assert.That(text, Does.Contain("Add a \"core\" entry only if you are developing RvtDevHarness itself."));
            AssertNoLastRunWritten();
        }

        [Test]
        public void Json_EmitsTheReloadShape()
        {
            WriteConfigWithCore();
            WriteSidecar("s1");
            _runner.ExitCode = 0;
            using var server = new FakeShimServer(ShimServerBehavior.Success);

            var exit = new ReloadCoreCommand().Run(new[] { "--pipe", server.PipeName, "--json" }, _env);

            Assert.That(exit, Is.EqualTo(ExitCodes.Ok));

            // The build narration also goes to stdout; the JSON object is the last line.
            var lines = _out.ToString().Trim().Split('\n');
            var parsed = JsonCodec.Parse(lines[lines.Length - 1].Trim()) as Dictionary<string, object?>;
            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed!["exitCode"], Is.EqualTo(0L));
            Assert.That(parsed["assemblyPath"], Is.EqualTo(Path.Combine(_tempDir, "RvtDevHarness.Core.dll")));
            Assert.That(parsed["stamp"], Is.EqualTo("s1"));
            Assert.That(parsed["sidecarStamp"], Is.EqualTo("s1"));
            Assert.That(parsed.ContainsKey("message"), Is.True);
            AssertNoLastRunWritten();
        }
    }
}
