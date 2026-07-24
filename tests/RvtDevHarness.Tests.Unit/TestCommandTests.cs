using System;
using System.IO;
using NUnit.Framework;
using RvtDevHarness.Cli;
using RvtDevHarness.Cli.Commands;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Tests.Unit
{
    [TestFixture]
    public class TestCommandTests
    {
        private string _tempDir = string.Empty;
        private FakeProcessRunner _runner = new FakeProcessRunner();
        private StringWriter _out = new StringWriter();
        private StringWriter _err = new StringWriter();
        private CliEnvironment _env = null!;

        [SetUp]
        public void SetUp()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "RvtDevHarnessTestCmdTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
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
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }

        private void WriteConfig(string? testRunner)
        {
            var runnerLine = testRunner == null ? string.Empty : $@"""testRunner"": ""{testRunner}"",";
            var json = $@"{{
                ""version"": 1,
                ""revitVersion"": ""2024"",
                {runnerLine}
                ""commands"": {{}}
            }}";
            File.WriteAllText(Path.Combine(_tempDir, "hotreload.json"), json);
        }

        [Test]
        public void NoConfig_ReturnsUsageOrConfig()
        {
            var exit = new TestCommand().Run(Array.Empty<string>(), _env);

            Assert.That(exit, Is.EqualTo(ExitCodes.UsageOrConfig));
            Assert.That(_err.ToString(), Does.Contain("hotreload.json"));
            Assert.That(_runner.Calls, Is.EqualTo(0));
        }

        [Test]
        public void NoTestRunner_ReturnsUsageOrConfig()
        {
            WriteConfig(testRunner: null);

            var exit = new TestCommand().Run(Array.Empty<string>(), _env);

            Assert.That(exit, Is.EqualTo(ExitCodes.UsageOrConfig));
            Assert.That(_err.ToString(), Does.Contain("testRunner"));
            Assert.That(_runner.Calls, Is.EqualTo(0));
        }

        [Test]
        public void MissingScriptFile_ReturnsUsageOrConfig()
        {
            WriteConfig("scripts/does-not-exist.ps1");

            var exit = new TestCommand().Run(Array.Empty<string>(), _env);

            Assert.That(exit, Is.EqualTo(ExitCodes.UsageOrConfig));
            var resolved = Path.Combine(_tempDir, "scripts", "does-not-exist.ps1");
            Assert.That(_err.ToString(), Does.Contain(resolved));
            Assert.That(_runner.Calls, Is.EqualTo(0));
        }

        [Test]
        public void Ps1Runner_InvokesPowershellWithExecutionPolicyBypassAndFile()
        {
            var scriptPath = Path.Combine(_tempDir, "run.ps1");
            File.WriteAllText(scriptPath, "exit 0");
            WriteConfig("run.ps1");
            _runner.ExitCode = 0;

            var exit = new TestCommand().Run(Array.Empty<string>(), _env);

            Assert.That(exit, Is.EqualTo(ExitCodes.Ok));
            Assert.That(_runner.Calls, Is.EqualTo(1));
            Assert.That(_runner.LastFileName, Is.EqualTo("powershell"));
            Assert.That(_runner.LastArguments, Is.EqualTo($"-ExecutionPolicy Bypass -File \"{scriptPath}\""));
            Assert.That(_runner.LastWorkingDirectory, Is.EqualTo(_tempDir));
        }

        [Test]
        public void CmdRunner_InvokedDirectly()
        {
            var scriptPath = Path.Combine(_tempDir, "run.cmd");
            File.WriteAllText(scriptPath, "@echo off");
            WriteConfig("run.cmd");
            _runner.ExitCode = 0;

            var exit = new TestCommand().Run(Array.Empty<string>(), _env);

            Assert.That(exit, Is.EqualTo(ExitCodes.Ok));
            Assert.That(_runner.LastFileName, Is.EqualTo(scriptPath));
            Assert.That(_runner.LastArguments, Is.EqualTo(string.Empty));
        }

        [Test]
        public void PassesExtraArgsThroughToRunner()
        {
            var scriptPath = Path.Combine(_tempDir, "run.ps1");
            File.WriteAllText(scriptPath, "exit 0");
            WriteConfig("run.ps1");
            _runner.ExitCode = 0;

            var exit = new TestCommand().Run(new[] { "--filter", "Category=Fast" }, _env);

            Assert.That(exit, Is.EqualTo(ExitCodes.Ok));
            Assert.That(_runner.LastArguments,
                Is.EqualTo($"-ExecutionPolicy Bypass -File \"{scriptPath}\" --filter Category=Fast"));
        }

        [TestCase(0)]
        [TestCase(2)]
        [TestCase(3)]
        public void PassesRunnerExitCodeThroughVerbatim(int runnerExit)
        {
            var scriptPath = Path.Combine(_tempDir, "run.ps1");
            File.WriteAllText(scriptPath, $"exit {runnerExit}");
            WriteConfig("run.ps1");
            _runner.ExitCode = runnerExit;

            var exit = new TestCommand().Run(Array.Empty<string>(), _env);

            Assert.That(exit, Is.EqualTo(runnerExit));
        }
    }
}
