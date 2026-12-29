using System;
using System.IO;
using NUnit.Framework;
using RvtDevHarness.Cli;
using RvtDevHarness.Cli.Snippets;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// Exercises the scratch-project materialization and the dotnet invocation with a fake process runner,
    /// so no real build (or NuGet restore) happens. That the generated project actually COMPILES is proven
    /// separately by running the real verb against Revit 2024 — see the step's verification notes.
    /// </summary>
    [TestFixture]
    public class DotnetBuildSnippetCompilerTests
    {
        private string _tempDir = string.Empty;
        private FakeProcessRunner _runner = new FakeProcessRunner();
        private StringWriter _out = new StringWriter();
        private StringWriter _err = new StringWriter();
        private CliEnvironment _env = null!;

        [SetUp]
        public void SetUp()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "RvtDevHarnessSnippetCompile", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);

            _runner = new FakeProcessRunner();
            _out = new StringWriter();
            _err = new StringWriter();
            _env = new CliEnvironment(
                new FakeProcessLister(), new FakePipeProber(), new FakeFileHasher(), new FakeShimLocator(),
                _out, _err, _tempDir, appDataRoot: _tempDir, localAppDataRoot: _tempDir)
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

        private string ScratchDir(string revitVersion) => Path.Combine(_tempDir, "RvtDevHarness", "eval", revitVersion);

        [Test]
        public void Revit2024_WritesScratchProjectAndBuildsDebugR24Net48()
        {
            var build = new DotnetBuildSnippetCompiler().Compile("// wrapper", "2024", _env, out var exit);

            Assert.That(exit, Is.EqualTo(ExitCodes.Ok));

            var scratch = ScratchDir("2024");
            Assert.That(build.ScratchDir, Is.EqualTo(scratch));
            Assert.That(File.Exists(Path.Combine(scratch, "Snippet.cs")), Is.True);
            Assert.That(File.ReadAllText(Path.Combine(scratch, "Snippet.cs")), Is.EqualTo("// wrapper"));
            Assert.That(File.Exists(Path.Combine(scratch, "HotReload.targets")), Is.True);
            Assert.That(File.Exists(Path.Combine(scratch, "RvtSnippet.csproj")), Is.True);

            // No hotreload.json is written - only its directory is used (as the build's working dir).
            Assert.That(File.Exists(Path.Combine(scratch, "hotreload.json")), Is.False);

            Assert.That(_runner.Calls, Is.EqualTo(1));
            Assert.That(_runner.LastFileName, Is.EqualTo("dotnet"));
            Assert.That(_runner.LastArguments, Does.Contain("-c \"Debug R24\""));
            Assert.That(_runner.LastArguments, Does.Contain(Path.Combine(scratch, "RvtSnippet.csproj")));
            Assert.That(_runner.LastWorkingDirectory, Is.EqualTo(scratch));

            Assert.That(build.AssemblyPath, Does.EndWith(Path.Combine("bin", "Debug R24", "net48", "RvtSnippet.dll")));
        }

        [Test]
        public void Revit2025_UsesDebugR25AndNet8()
        {
            var build = new DotnetBuildSnippetCompiler().Compile("// wrapper", "2025", _env, out var exit);

            Assert.That(exit, Is.EqualTo(ExitCodes.Ok));
            Assert.That(_runner.LastArguments, Does.Contain("-c \"Debug R25\""));
            Assert.That(build.AssemblyPath, Does.EndWith(Path.Combine("bin", "Debug R25", "net8.0-windows", "RvtSnippet.dll")));
            Assert.That(build.ScratchDir, Is.EqualTo(ScratchDir("2025")));
        }

        [Test]
        public void Revit2023_UsesDebugR23AndNet48()
        {
            var build = new DotnetBuildSnippetCompiler().Compile("// wrapper", "2023", _env, out var exit);

            Assert.That(exit, Is.EqualTo(ExitCodes.Ok));
            Assert.That(_runner.LastArguments, Does.Contain("-c \"Debug R23\""));
            Assert.That(build.AssemblyPath, Does.EndWith(Path.Combine("bin", "Debug R23", "net48", "RvtSnippet.dll")));
            Assert.That(build.ScratchDir, Is.EqualTo(ScratchDir("2023")));

            // The written scratch project must actually carry the R23 surface (config, year group, define).
            var csproj = File.ReadAllText(Path.Combine(ScratchDir("2023"), "RvtSnippet.csproj"));
            Assert.That(csproj, Does.Contain("Debug R23"));
            Assert.That(csproj, Does.Contain("'2023'"));
            Assert.That(csproj, Does.Contain("$(DefineConstants);R23"));
        }

        [Test]
        public void Revit2027_UsesDebugR27AndNet10()
        {
            var build = new DotnetBuildSnippetCompiler().Compile("// wrapper", "2027", _env, out var exit);

            Assert.That(exit, Is.EqualTo(ExitCodes.Ok));
            Assert.That(_runner.LastArguments, Does.Contain("-c \"Debug R27\""));
            Assert.That(build.AssemblyPath, Does.EndWith(Path.Combine("bin", "Debug R27", "net10.0-windows", "RvtSnippet.dll")));
            Assert.That(build.ScratchDir, Is.EqualTo(ScratchDir("2027")));

            var csproj = File.ReadAllText(Path.Combine(ScratchDir("2027"), "RvtSnippet.csproj"));
            Assert.That(csproj, Does.Contain("Debug R27"));
            Assert.That(csproj, Does.Contain("'2027'"));
            Assert.That(csproj, Does.Contain("$(DefineConstants);R27"));
        }

        [Test]
        public void SidecarStamp_IsReadBackFromTheBuildOutput()
        {
            var scratch = ScratchDir("2024");
            var binDir = Path.Combine(scratch, "bin", "Debug R24", "net48");
            Directory.CreateDirectory(binDir);
            File.WriteAllText(Path.Combine(binDir, "RvtSnippet.stamp.json"), @"{""stamp"":""s-42""}");

            var build = new DotnetBuildSnippetCompiler().Compile("// wrapper", "2024", _env, out var exit);

            Assert.That(exit, Is.EqualTo(ExitCodes.Ok));
            Assert.That(build.SidecarStamp, Is.EqualTo("s-42"));
        }

        [Test]
        public void BuildFailure_ExitCodeIsPassedThrough()
        {
            _runner.ExitCode = 1;

            new DotnetBuildSnippetCompiler().Compile("// wrapper", "2024", _env, out var exit);

            Assert.That(exit, Is.EqualTo(ExitCodes.Failure));
            Assert.That(_err.ToString(), Does.Contain("Build failed"));
        }

        [Test]
        public void EmbeddedTemplatesMatchTheRepoCopies()
        {
            // The CLI writes these from constants so it works with no repo alongside it; the repo copies
            // are the reviewable form. A divergence would silently break the canary for snippets only.
            var repoRoot = FindRepoRoot();
            Assert.That(
                Normalize(File.ReadAllText(Path.Combine(repoRoot, "templates", "Snippet.csproj.template"))),
                Is.EqualTo(Normalize(DotnetBuildSnippetCompiler.SnippetProject)));
            Assert.That(
                Normalize(File.ReadAllText(Path.Combine(repoRoot, "templates", "HotReload.targets"))),
                Is.EqualTo(Normalize(DotnetBuildSnippetCompiler.HotReloadTargets)));
        }

        private static string Normalize(string text) => text.Replace("\r\n", "\n").TrimEnd();

        private static string FindRepoRoot()
        {
            var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "hotreload.json")))
            {
                dir = dir.Parent;
            }
            Assert.That(dir, Is.Not.Null, "Could not locate the repo root (no hotreload.json above the test directory).");
            return dir!.FullName;
        }
    }
}
