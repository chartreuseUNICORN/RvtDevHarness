using System;
using System.IO;
using NUnit.Framework;
using RvtDevHarness.Cli;
using RvtDevHarness.Cli.Commands;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// Covers the single effective-Revit-version rule (flag &gt; live session &gt; config) both directly
    /// (<see cref="RunPlumbing.EffectiveVersion"/>) and end-to-end through reload-run's build, where the
    /// effective version selects the Configuration passed to <c>dotnet build</c>.
    /// </summary>
    [TestFixture]
    public class EffectiveVersionTests
    {
        [Test]
        public void EffectiveVersion_FlagWinsOverSessionAndConfig()
        {
            Assert.That(RunPlumbing.EffectiveVersion("2026", "2025", "2024"), Is.EqualTo("2026"));
        }

        [Test]
        public void EffectiveVersion_SessionWinsOverConfig_WhenNoFlag()
        {
            Assert.That(RunPlumbing.EffectiveVersion(null, "2025", "2024"), Is.EqualTo("2025"));
            Assert.That(RunPlumbing.EffectiveVersion("", "2025", "2024"), Is.EqualTo("2025"));
        }

        [Test]
        public void EffectiveVersion_ConfigUsed_WhenNoFlagOrSession()
        {
            Assert.That(RunPlumbing.EffectiveVersion(null, null, "2024"), Is.EqualTo("2024"));
        }

        // ---- End-to-end through reload-run's build ----

        private string _tempDir = string.Empty;
        private string? _originalLastRun;
        private string? _originalSession;
        private FakeProcessLister _processLister = new FakeProcessLister();
        private FakePipeProber _pipeProber = new FakePipeProber();
        private FakeProcessRunner _runner = new FakeProcessRunner();
        private StringWriter _out = new StringWriter();
        private StringWriter _err = new StringWriter();
        private CliEnvironment _env = null!;

        [SetUp]
        public void SetUp()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "RvtDevHarnessEffVerTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);

            _originalLastRun = LastRun.BaseDirOverride;
            LastRun.BaseDirOverride = Path.Combine(_tempDir, "lastrun");
            _originalSession = SessionStamp.BaseDirOverride;
            SessionStamp.BaseDirOverride = Path.Combine(_tempDir, "sessions");

            _processLister = new FakeProcessLister();
            _pipeProber = new FakePipeProber();
            _runner = new FakeProcessRunner { ExitCode = 0 };
            _out = new StringWriter();
            _err = new StringWriter();
            _env = new CliEnvironment(_processLister, _pipeProber, new FakeFileHasher(), new FakeShimLocator(),
                _out, _err, _tempDir)
            {
                ProcessRunner = _runner,
            };
        }

        [TearDown]
        public void TearDown()
        {
            LastRun.BaseDirOverride = _originalLastRun;
            SessionStamp.BaseDirOverride = _originalSession;
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }

        // Tokenized config whose revitVersion is 2024; the build config comes out as "Debug R{rv}".
        private void WriteTokenizedConfig()
        {
            var json = @"{
                ""version"": 1,
                ""revitVersion"": ""2024"",
                ""commands"": {
                    ""hello"": {
                        ""assemblyPath"": ""bin/{configuration}/{tfm}/Impl.dll"",
                        ""fullClassName"": ""My.HelloCommand"",
                        ""project"": ""Impl.csproj"",
                        ""configuration"": ""Debug R{rv}""
                    }
                },
                ""lastRun"": ""hello""
            }";
            File.WriteAllText(Path.Combine(_tempDir, "hotreload.json"), json);
        }

        [Test]
        public void ReloadRun_SessionVersionOverridesConfig_ForBuildConfiguration()
        {
            WriteTokenizedConfig();

            // A live 2025 session is discovered; config says 2024. No flag → the session wins.
            const int pid = 5000;
            _processLister.Pids.Add(pid);
            _pipeProber.PidsWithPipe.Add(pid);
            new SessionStamp { Pid = pid, RevitVersion = "2025", ShimHash = string.Empty }.Save();

            // No --pipe → discovery selects the single candidate; effective version becomes 2025.
            var exit = new ReloadRunCommand().Run(new[] { "hello" }, _env);

            // The expanded assembly (bin/Debug R25/net8.0-windows/Impl.dll) does not exist, so reload-run
            // stops right after the build — but the build already ran with the session-derived config.
            Assert.That(_runner.Calls, Is.EqualTo(1));
            Assert.That(_runner.LastArguments, Does.Contain("-c \"Debug R25\""));
            Assert.That(exit, Is.EqualTo(ExitCodes.UsageOrConfig));
            Assert.That(_err.ToString(), Does.Contain("Built assembly not found"));
        }

        [Test]
        public void ReloadRun_FlagOverridesConfig_ForBuildConfiguration()
        {
            WriteTokenizedConfig();

            // --pipe skips discovery (no session); the --revit-version flag drives expansion over config 2024.
            var exit = new ReloadRunCommand().Run(
                new[] { "hello", "--pipe", "unused", "--revit-version", "2026" }, _env);

            Assert.That(_runner.Calls, Is.EqualTo(1));
            Assert.That(_runner.LastArguments, Does.Contain("-c \"Debug R26\""));
            Assert.That(exit, Is.EqualTo(ExitCodes.UsageOrConfig));
            Assert.That(_err.ToString(), Does.Contain("Built assembly not found"));
        }

        [Test]
        public void ReloadRun_ConfigVersionUsed_WhenNoFlagOrSession()
        {
            WriteTokenizedConfig();

            // --pipe skips discovery, no flag → config's 2024 → Debug R24 / net48.
            var exit = new ReloadRunCommand().Run(new[] { "hello", "--pipe", "unused" }, _env);

            Assert.That(_runner.Calls, Is.EqualTo(1));
            Assert.That(_runner.LastArguments, Does.Contain("-c \"Debug R24\""));
            Assert.That(exit, Is.EqualTo(ExitCodes.UsageOrConfig));
        }
    }
}
