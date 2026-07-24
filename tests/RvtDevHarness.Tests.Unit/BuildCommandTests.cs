using System;
using System.IO;
using NUnit.Framework;
using RvtDevHarness.Cli;
using RvtDevHarness.Cli.Commands;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Tests.Unit
{
    [TestFixture]
    public class BuildCommandTests
    {
        private string _tempDir = string.Empty;
        private string _dllPath = string.Empty;
        private FakeProcessRunner _runner = new FakeProcessRunner();
        private StringWriter _out = new StringWriter();
        private StringWriter _err = new StringWriter();
        private CliEnvironment _env = null!;

        [SetUp]
        public void SetUp()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "RvtDevHarnessBuildTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);

            _dllPath = Path.Combine(_tempDir, "Impl.dll");
            File.WriteAllText(_dllPath, "not a real assembly");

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

        private void WriteConfig(bool withProject = true, string configuration = "Debug")
        {
            var projectLine = withProject ? @"""project"": ""Impl.csproj""," : string.Empty;
            var json = $@"{{
                ""version"": 1,
                ""revitVersion"": ""2024"",
                ""commands"": {{
                    ""hello"": {{
                        ""assemblyPath"": ""Impl.dll"",
                        ""fullClassName"": ""My.Namespace.HelloCommand"",
                        {projectLine}
                        ""configuration"": ""{configuration}""
                    }}
                }},
                ""lastRun"": ""hello""
            }}";
            File.WriteAllText(Path.Combine(_tempDir, "hotreload.json"), json);
        }

        private void WriteSidecar(string stamp)
        {
            File.WriteAllText(Path.Combine(_tempDir, "Impl.stamp.json"), $@"{{""stamp"":""{stamp}""}}");
        }

        [Test]
        public void BuildSucceeds_WithSidecar_PrintsStampAndExitsOk()
        {
            WriteConfig();
            WriteSidecar("s1");
            _runner.ExitCode = 0;

            var exit = new BuildCommand().Run(new[] { "hello" }, _env);

            Assert.That(exit, Is.EqualTo(ExitCodes.Ok));
            Assert.That(_out.ToString(), Does.Contain("s1"));
            Assert.That(_runner.Calls, Is.EqualTo(1));
            Assert.That(_runner.LastArguments, Does.Contain("-p:SkipAddinDeploy=true"));
            Assert.That(_runner.LastArguments, Does.Contain("-c \"Debug\""));
        }

        [Test]
        public void BuildFails_MapsToFailureExit1()
        {
            WriteConfig();
            _runner.ExitCode = 2;

            var exit = new BuildCommand().Run(new[] { "hello" }, _env);

            Assert.That(exit, Is.EqualTo(ExitCodes.Failure));
            Assert.That(_err.ToString(), Does.Contain("Build failed"));
        }

        [Test]
        public void BuildSucceeds_NoSidecar_WarnsButExitsOk()
        {
            WriteConfig();
            _runner.ExitCode = 0;

            var exit = new BuildCommand().Run(new[] { "hello" }, _env);

            Assert.That(exit, Is.EqualTo(ExitCodes.Ok));
            Assert.That(_out.ToString(), Does.Contain("no sidecar stamp"));
        }

        [Test]
        public void NoProjectInEntry_ReturnsUsageOrConfig()
        {
            WriteConfig(withProject: false);
            _runner.ExitCode = 0;

            var exit = new BuildCommand().Run(new[] { "hello" }, _env);

            Assert.That(exit, Is.EqualTo(ExitCodes.UsageOrConfig));
            Assert.That(_runner.Calls, Is.EqualTo(0));
        }

        [Test]
        public void NoName_UsesLastRunDefault()
        {
            WriteConfig();
            WriteSidecar("s1");
            _runner.ExitCode = 0;

            var exit = new BuildCommand().Run(Array.Empty<string>(), _env);

            Assert.That(exit, Is.EqualTo(ExitCodes.Ok));
            Assert.That(_runner.Calls, Is.EqualTo(1));
        }

        [Test]
        public void NoConfig_ReturnsUsageOrConfig()
        {
            var exit = new BuildCommand().Run(new[] { "hello" }, _env);

            Assert.That(exit, Is.EqualTo(ExitCodes.UsageOrConfig));
            Assert.That(_err.ToString(), Does.Contain("hotreload.json"));
        }
    }
}
