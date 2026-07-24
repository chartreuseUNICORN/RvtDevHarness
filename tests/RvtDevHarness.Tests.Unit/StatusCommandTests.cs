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
    public class StatusCommandTests
    {
        private string _tempDir = string.Empty;
        private string? _originalBaseDirOverride;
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
            _originalBaseDirOverride = SessionStamp.BaseDirOverride;
            SessionStamp.BaseDirOverride = _tempDir;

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
            SessionStamp.BaseDirOverride = _originalBaseDirOverride;
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }

        [Test]
        public void NoRevit_ReturnsExitCode2()
        {
            var exitCode = new StatusCommand().Run(Array.Empty<string>(), _env);

            Assert.That(exitCode, Is.EqualTo(ExitCodes.NoRevit));
        }

        [Test]
        public void Json_EmitsParseableJsonWithExpectedKeys()
        {
            _processLister.Pids.Add(111);
            _pipeProber.PidsWithPipe.Add(111);

            var exitCode = new StatusCommand().Run(new[] { "--json" }, _env);

            Assert.That(exitCode, Is.EqualTo(ExitCodes.Ok));

            var parsed = JsonCodec.Parse(_out.ToString().Trim()) as Dictionary<string, object?>;
            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed!.ContainsKey("exitCode"), Is.True);
            Assert.That(parsed.ContainsKey("sessions"), Is.True);
            Assert.That(parsed.ContainsKey("selected"), Is.True);
            Assert.That(parsed.ContainsKey("configPath"), Is.True);
            Assert.That(parsed.ContainsKey("configProblems"), Is.True);

            var selected = parsed["selected"] as Dictionary<string, object?>;
            Assert.That(selected, Is.Not.Null);
            Assert.That(selected!["pid"], Is.EqualTo(111L));
        }

        [Test]
        public void UnknownFlag_ReturnsUsageOrConfig()
        {
            var exitCode = new StatusCommand().Run(new[] { "--bogus" }, _env);

            Assert.That(exitCode, Is.EqualTo(ExitCodes.UsageOrConfig));
        }

        [Test]
        public void InvalidPidValue_ReturnsUsageOrConfig()
        {
            var exitCode = new StatusCommand().Run(new[] { "--pid", "not-a-number" }, _env);

            Assert.That(exitCode, Is.EqualTo(ExitCodes.UsageOrConfig));
        }

        [Test]
        public void PidSelector_SelectsMatchingSession()
        {
            _processLister.Pids.Add(111);
            _processLister.Pids.Add(222);
            _pipeProber.PidsWithPipe.Add(111);
            _pipeProber.PidsWithPipe.Add(222);

            var exitCode = new StatusCommand().Run(new[] { "--pid", "222" }, _env);

            Assert.That(exitCode, Is.EqualTo(ExitCodes.Ok));
        }
    }
}
