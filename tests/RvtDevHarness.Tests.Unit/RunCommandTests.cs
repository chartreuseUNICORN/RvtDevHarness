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
    public class RunCommandTests
    {
        private string _tempDir = string.Empty;
        private string _dllPath = string.Empty;
        private string? _originalLastRunBaseDirOverride;
        private string? _originalSessionBaseDirOverride;
        private FakeProcessLister _processLister = new FakeProcessLister();
        private FakePipeProber _pipeProber = new FakePipeProber();
        private StringWriter _out = new StringWriter();
        private StringWriter _err = new StringWriter();
        private CliEnvironment _env = null!;

        [SetUp]
        public void SetUp()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "RvtDevHarnessTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);

            _dllPath = Path.Combine(_tempDir, "Impl.dll");
            File.WriteAllText(_dllPath, "not a real assembly, just needs to exist");

            _originalLastRunBaseDirOverride = LastRun.BaseDirOverride;
            LastRun.BaseDirOverride = Path.Combine(_tempDir, "lastrun-appdata");

            // run now resolves the target (discovery) up front to feed the effective-version rule, so isolate
            // the session store the same way the discovery tests do — never touch the real live-Revit stamps.
            _originalSessionBaseDirOverride = SessionStamp.BaseDirOverride;
            SessionStamp.BaseDirOverride = Path.Combine(_tempDir, "sessions");

            _processLister = new FakeProcessLister();
            _pipeProber = new FakePipeProber();
            _out = new StringWriter();
            _err = new StringWriter();
            _env = new CliEnvironment(_processLister, _pipeProber, new FakeFileHasher(), new FakeShimLocator(),
                _out, _err, _tempDir);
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

        private void WriteConfig(string commandName = "hello")
        {
            var json = $@"{{
                ""version"": 1,
                ""revitVersion"": ""2024"",
                ""commands"": {{
                    ""{commandName}"": {{
                        ""assemblyPath"": ""Impl.dll"",
                        ""fullClassName"": ""My.Namespace.HelloCommand""
                    }}
                }}
            }}";
            File.WriteAllText(Path.Combine(_tempDir, "hotreload.json"), json);
        }

        [Test]
        public void NoName_NoConfig_NoLastRun_ReturnsUsageOrConfigWithNothingToRerun()
        {
            var exitCode = new RunCommand().Run(Array.Empty<string>(), _env);

            Assert.That(exitCode, Is.EqualTo(ExitCodes.UsageOrConfig));
            Assert.That(_err.ToString(), Does.Contain("Nothing to re-run"));
        }

        [Test]
        public void NameGiven_NoConfig_ReturnsUsageOrConfig()
        {
            var exitCode = new RunCommand().Run(new[] { "hello" }, _env);

            Assert.That(exitCode, Is.EqualTo(ExitCodes.UsageOrConfig));
            Assert.That(_err.ToString(), Does.Contain("hotreload.json"));
        }

        [Test]
        public void NameGiven_ConfigExists_NameNotFound_ReturnsUsageOrConfig()
        {
            WriteConfig("hello");

            var exitCode = new RunCommand().Run(new[] { "missing-command" }, _env);

            Assert.That(exitCode, Is.EqualTo(ExitCodes.UsageOrConfig));
            Assert.That(_err.ToString(), Does.Contain("missing-command"));
            Assert.That(_err.ToString(), Does.Contain("hello"));
        }

        [Test]
        public void NameGiven_AssemblyMissingOnDisk_ReturnsUsageOrConfigWithResolvedPath()
        {
            File.Delete(_dllPath);
            WriteConfig("hello");

            var exitCode = new RunCommand().Run(new[] { "hello" }, _env);

            Assert.That(exitCode, Is.EqualTo(ExitCodes.UsageOrConfig));
            Assert.That(_err.ToString(), Does.Contain(_dllPath));
        }

        [Test]
        public void NameGiven_PipeHookSuccess_ReturnsOkAndSavesLastRun()
        {
            WriteConfig("hello");
            using var server = new FakeShimServer(ShimServerBehavior.Success);

            var exitCode = new RunCommand().Run(new[] { "hello", "--pipe", server.PipeName }, _env);

            Assert.That(exitCode, Is.EqualTo(ExitCodes.Ok));
            Assert.That(_out.ToString(), Does.Contain("Succeeded"));
            Assert.That(_out.ToString(), Does.Contain("s1"));

            var lastRun = LastRun.TryLoad();
            Assert.That(lastRun, Is.Not.Null);
            Assert.That(lastRun!.Name, Is.EqualTo("hello"));
            Assert.That(lastRun.AssemblyPath, Is.EqualTo(_dllPath));
            Assert.That(lastRun.FullClassName, Is.EqualTo("My.Namespace.HelloCommand"));
        }

        [Test]
        public void NameGiven_PipeHookCommandFailed_ReturnsFailureAndDoesNotSaveLastRun()
        {
            WriteConfig("hello");
            using var server = new FakeShimServer(ShimServerBehavior.CommandFailed);

            var exitCode = new RunCommand().Run(new[] { "hello", "--pipe", server.PipeName }, _env);

            Assert.That(exitCode, Is.EqualTo(ExitCodes.Failure));
            Assert.That(LastRun.TryLoad(), Is.Null);
        }

        [Test]
        public void NoName_LastRunExists_ReRunsSavedCommand()
        {
            new LastRun
            {
                Name = "hello",
                AssemblyPath = _dllPath,
                FullClassName = "My.Namespace.HelloCommand",
                TimeoutMs = 120000,
            }.Save();

            using var server = new FakeShimServer(ShimServerBehavior.Success);

            var exitCode = new RunCommand().Run(new[] { "--pipe", server.PipeName }, _env);

            Assert.That(exitCode, Is.EqualTo(ExitCodes.Ok));
            Assert.That(_out.ToString(), Does.Contain("hello"));
        }

        [Test]
        public void JsonOutput_IsParseableAndHasExpectedKeys()
        {
            WriteConfig("hello");
            using var server = new FakeShimServer(ShimServerBehavior.Success);

            var exitCode = new RunCommand().Run(new[] { "hello", "--pipe", server.PipeName, "--json" }, _env);

            Assert.That(exitCode, Is.EqualTo(ExitCodes.Ok));

            var parsed = JsonCodec.Parse(_out.ToString().Trim()) as Dictionary<string, object?>;
            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed!["name"], Is.EqualTo("hello"));
            Assert.That(parsed["exitCode"], Is.EqualTo(0L));
            Assert.That(parsed["revitResult"], Is.EqualTo("Succeeded"));
            Assert.That(parsed["stamp"], Is.EqualTo("s1"));
            Assert.That(parsed["durationMs"], Is.EqualTo(42L));
        }

        [Test]
        public void PipeHookBusy_ReturnsBusyOrTimeout()
        {
            WriteConfig("hello");
            using var server = new FakeShimServer(ShimServerBehavior.Busy);

            var exitCode = new RunCommand().Run(new[] { "hello", "--pipe", server.PipeName }, _env);

            Assert.That(exitCode, Is.EqualTo(ExitCodes.BusyOrTimeout));
        }
    }
}
