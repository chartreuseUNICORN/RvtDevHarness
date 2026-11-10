using System;
using System.IO;
using System.Runtime.InteropServices;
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
                Is.EqualTo($"-ExecutionPolicy Bypass -File \"{scriptPath}\" \"--filter\" \"Category=Fast\""));
            Assert.That(_out.ToString(),
                Does.Contain($"Running test runner: powershell -ExecutionPolicy Bypass -File \"{scriptPath}\" \"--filter\" \"Category=Fast\""));
        }

        [Test]
        public void CmdRunner_QuotesEveryForwardedArgument()
        {
            var scriptPath = Path.Combine(_tempDir, "run.cmd");
            File.WriteAllText(scriptPath, "@echo off");
            WriteConfig("run.cmd");
            _runner.ExitCode = 0;

            var exit = new TestCommand().Run(new[] { "-filter", "x&whoami" }, _env);

            Assert.That(exit, Is.EqualTo(ExitCodes.Ok));
            Assert.That(_runner.LastFileName, Is.EqualTo(scriptPath));
            Assert.That(_runner.LastArguments, Is.EqualTo("\"-filter\" \"x&whoami\""));
            Assert.That(_out.ToString(), Does.Contain("\"-filter\" \"x&whoami\""));

            // Nothing unquoted may carry a cmd.exe metacharacter: split on the quote character, the
            // even-indexed segments are the text OUTSIDE quotes, and none of them may contain '&'.
            var segments = _runner.LastArguments!.Split('"');
            for (var i = 0; i < segments.Length; i += 2)
            {
                Assert.That(segments[i], Does.Not.Contain("&"), $"unquoted segment {i}: '{segments[i]}'");
            }
        }

        [TestCase(@"tests\Foo\", @"""tests\Foo\\""")]
        [TestCase(@"tests\Foo", @"""tests\Foo""")]
        [TestCase(@"a\\", @"""a\\\\""")]
        [TestCase(@"a\""b", @"""a\\\""b""")]
        [TestCase(@"say ""hi""", @"""say \""hi\""""")]
        [TestCase("", @"""""")]
        [TestCase("a b", @"""a b""")]
        public void QuotesByCommandLineToArgvRules(string value, string expected)
        {
            var scriptPath = Path.Combine(_tempDir, "run.cmd");
            File.WriteAllText(scriptPath, "@echo off");
            WriteConfig("run.cmd");

            new TestCommand().Run(new[] { value }, _env);

            Assert.That(_runner.LastArguments, Is.EqualTo(expected));
        }

        [DllImport("shell32.dll", SetLastError = true)]
        private static extern IntPtr CommandLineToArgvW([MarshalAs(UnmanagedType.LPWStr)] string lpCmdLine, out int pNumArgs);

        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr hMem);

        /// <summary>Parses a command line exactly as Windows' own CommandLineToArgvW does (argv[0] dropped).</summary>
        private static string[] ParseLikeWindows(string arguments)
        {
            var argv = CommandLineToArgvW("runner.exe " + arguments, out var count);
            Assert.That(argv, Is.Not.EqualTo(IntPtr.Zero), "CommandLineToArgvW failed");
            try
            {
                var result = new string[count - 1];
                for (var i = 1; i < count; i++)
                {
                    result[i - 1] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size))!;
                }
                return result;
            }
            finally
            {
                LocalFree(argv);
            }
        }

        [Test]
        public void ForwardedArguments_RoundTripThroughCommandLineToArgvW()
        {
            var scriptPath = Path.Combine(_tempDir, "run.cmd");
            File.WriteAllText(scriptPath, "@echo off");
            WriteConfig("run.cmd");
            var values = new[]
            {
                "-filter", "x&whoami", "-project", @"tests\Foo\", @"a\\", @"\\srv\share\", @"a\""b", "say \"hi\"",
                "", " ", "a b", "(a)|!b", "Name=*", @"tests\Foo\Foo.csproj", "trailing space ",
            };

            new TestCommand().Run(values, _env);

            Assert.That(ParseLikeWindows(_runner.LastArguments!), Is.EqualTo(values));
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
