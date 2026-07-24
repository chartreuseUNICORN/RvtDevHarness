using System;
using System.IO;
using NUnit.Framework;
using RvtDevHarness.Cli;
using RvtDevHarness.Cli.Commands;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Tests.Unit
{
    [TestFixture]
    public class ConfigCommandTests
    {
        private const string ValidJson = @"{
            ""version"": 1,
            ""revitVersion"": ""2024"",
            ""commands"": {
                ""hello"": {
                    ""assemblyPath"": ""bin/Debug/Impl.dll"",
                    ""fullClassName"": ""My.Namespace.HelloCommand""
                }
            },
            ""lastRun"": ""hello""
        }";

        private const string InvalidJson = @"{
            ""version"": 2,
            ""revitVersion"": ""2024"",
            ""commands"": {}
        }";

        private string _tempDir = string.Empty;
        private StringWriter _out = new StringWriter();
        private StringWriter _err = new StringWriter();
        private CliEnvironment _env = null!;

        [SetUp]
        public void SetUp()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "RvtDevHarnessTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
            _out = new StringWriter();
            _err = new StringWriter();
            _env = new CliEnvironment(new FakeProcessLister(), new FakePipeProber(), new FakeFileHasher(),
                new FakeShimLocator(), _out, _err, _tempDir);
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }

        [Test]
        public void NoConfigFile_ReturnsUsageOrConfig()
        {
            var exitCode = new ConfigCommand().Run(Array.Empty<string>(), _env);

            Assert.That(exitCode, Is.EqualTo(ExitCodes.UsageOrConfig));
        }

        [Test]
        public void ValidConfigFile_ReturnsOk()
        {
            File.WriteAllText(Path.Combine(_tempDir, "hotreload.json"), ValidJson);

            var exitCode = new ConfigCommand().Run(Array.Empty<string>(), _env);

            Assert.That(exitCode, Is.EqualTo(ExitCodes.Ok));
            Assert.That(_out.ToString(), Does.Contain("hello"));
        }

        [Test]
        public void ValidConfigFile_Validate_PrintsOkAndReturnsOk()
        {
            File.WriteAllText(Path.Combine(_tempDir, "hotreload.json"), ValidJson);

            var exitCode = new ConfigCommand().Run(new[] { "--validate" }, _env);

            Assert.That(exitCode, Is.EqualTo(ExitCodes.Ok));
            Assert.That(_out.ToString().Trim(), Is.EqualTo("OK"));
        }

        [Test]
        public void InvalidConfigFile_Validate_ReturnsUsageOrConfigWithProblemText()
        {
            File.WriteAllText(Path.Combine(_tempDir, "hotreload.json"), InvalidJson);

            var exitCode = new ConfigCommand().Run(new[] { "--validate" }, _env);

            Assert.That(exitCode, Is.EqualTo(ExitCodes.UsageOrConfig));
            Assert.That(_out.ToString(), Does.Contain("version"));
        }

        [Test]
        public void UnknownFlag_ReturnsUsageOrConfig()
        {
            var exitCode = new ConfigCommand().Run(new[] { "--bogus" }, _env);

            Assert.That(exitCode, Is.EqualTo(ExitCodes.UsageOrConfig));
        }
    }
}
