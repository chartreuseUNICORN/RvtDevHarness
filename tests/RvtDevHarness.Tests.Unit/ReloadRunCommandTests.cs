using System;
using System.IO;
using NUnit.Framework;
using RvtDevHarness.Cli;
using RvtDevHarness.Cli.Commands;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Tests.Unit
{
    [TestFixture]
    public class ReloadRunCommandTests
    {
        private string _tempDir = string.Empty;
        private string _dllPath = string.Empty;
        private string? _originalLastRunBaseDirOverride;
        private string? _originalSessionBaseDirOverride;
        private FakeProcessRunner _runner = new FakeProcessRunner();
        private StringWriter _out = new StringWriter();
        private StringWriter _err = new StringWriter();
        private CliEnvironment _env = null!;

        [SetUp]
        public void SetUp()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "RvtDevHarnessReloadRunTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);

            _dllPath = Path.Combine(_tempDir, "Impl.dll");
            File.WriteAllText(_dllPath, "not a real assembly");

            _originalLastRunBaseDirOverride = LastRun.BaseDirOverride;
            LastRun.BaseDirOverride = Path.Combine(_tempDir, "lastrun-appdata");

            // reload-run now resolves the target (discovery) up front; isolate the session store so tests
            // never touch the real live-Revit stamps (mirrors RevitDiscoveryTests/StatusCommandTests).
            _originalSessionBaseDirOverride = SessionStamp.BaseDirOverride;
            SessionStamp.BaseDirOverride = Path.Combine(_tempDir, "sessions");

            _runner = new FakeProcessRunner();
            _out = new StringWriter();
            _err = new StringWriter();
            _env = new CliEnvironment(new FakeProcessLister(), new FakePipeProber(), new FakeFileHasher(),
                new FakeShimLocator(), _out, _err, _tempDir)
            {
                ProcessRunner = _runner,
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

        private void WriteConfig()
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
            File.WriteAllText(Path.Combine(_tempDir, "Impl.stamp.json"), $@"{{""stamp"":""{stamp}""}}");
        }

        [Test]
        public void BuildThenRun_CanaryMatch_ReturnsOk()
        {
            WriteConfig();
            WriteSidecar("s1"); // FakeShimServer.Success returns stamp "s1"
            _runner.ExitCode = 0;
            using var server = new FakeShimServer(ShimServerBehavior.Success);

            var exit = new ReloadRunCommand().Run(new[] { "hello", "--pipe", server.PipeName }, _env);

            Assert.That(exit, Is.EqualTo(ExitCodes.Ok));
            Assert.That(_out.ToString(), Does.Contain("Canary OK"));
            Assert.That(_runner.Calls, Is.EqualTo(1));
        }

        [Test]
        public void BuildThenRun_CanaryMismatch_ReturnsStaleImplLoad()
        {
            WriteConfig();
            WriteSidecar("s2"); // sidecar disagrees with the payload stamp "s1"
            _runner.ExitCode = 0;
            using var server = new FakeShimServer(ShimServerBehavior.Success);

            var exit = new ReloadRunCommand().Run(new[] { "hello", "--pipe", server.PipeName }, _env);

            Assert.That(exit, Is.EqualTo(ExitCodes.StaleImplLoad));
            Assert.That(_err.ToString(), Does.Contain("Stale impl load"));
            Assert.That(_err.ToString(), Does.Contain("s2"));
            Assert.That(_err.ToString(), Does.Contain("s1"));
        }

        [Test]
        public void BuildFails_ShortCircuitsBeforeRun()
        {
            WriteConfig();
            _runner.ExitCode = 1;

            var exit = new ReloadRunCommand().Run(new[] { "hello", "--pipe", "unused" }, _env);

            Assert.That(exit, Is.EqualTo(ExitCodes.Failure));
        }

        [Test]
        public void RunTransportFailure_ReturnsRunExit_NotCanary()
        {
            WriteConfig();
            WriteSidecar("s1");
            _runner.ExitCode = 0;

            // No server listening on this pipe → connect failure → exit 3, before any canary check.
            var exit = new ReloadRunCommand().Run(new[] { "hello", "--pipe", "rvtharness-nonexistent-" + Guid.NewGuid().ToString("N") }, _env);

            Assert.That(exit, Is.EqualTo(ExitCodes.NoShimPipe));
        }
    }
}
