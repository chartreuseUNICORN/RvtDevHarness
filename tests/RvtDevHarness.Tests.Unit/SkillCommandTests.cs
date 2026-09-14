using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using RvtDevHarness.Cli;
using RvtDevHarness.Cli.Commands;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Tests.Unit
{
    [TestFixture]
    public class SkillCommandTests
    {
        private const string ValidJson = @"{
            ""version"": 1,
            ""revitVersion"": ""2024"",
            ""commands"": {}
        }";

        private const string ValidSkill = @"---
name: rvtharness
description: Drive the RvtDevHarness hot-reload harness.
---

# rvtharness

Body text.
";

        private string _tempDir = string.Empty;
        private StringWriter _out = new StringWriter();
        private StringWriter _err = new StringWriter();
        private CliEnvironment _env = null!;

        [SetUp]
        public void SetUp()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "RvtDevHarnessSkillTests", Guid.NewGuid().ToString("N"));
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

        private void WriteConfig()
        {
            File.WriteAllText(Path.Combine(_tempDir, "hotreload.json"), ValidJson);
        }

        private string DefaultTargetPath()
        {
            return Path.Combine(_tempDir, ".claude", "skills", "rvtharness", "SKILL.md");
        }

        [Test]
        public void Install_ValidFrontmatter_DefaultTarget_CreatesFileWithIdenticalContent()
        {
            WriteConfig();
            var sourcePath = Path.Combine(_tempDir, "SKILL.new.md");
            File.WriteAllText(sourcePath, ValidSkill);

            var exitCode = new SkillCommand().Run(new[] { "install", sourcePath }, _env);

            Assert.That(exitCode, Is.EqualTo(ExitCodes.Ok));
            var target = DefaultTargetPath();
            Assert.That(File.Exists(target), Is.True);
            Assert.That(File.ReadAllText(target), Is.EqualTo(ValidSkill));
            Assert.That(_out.ToString(), Does.Contain("Installed skill to"));
        }

        [Test]
        public void Install_OverExistingTarget_CreatesExactlyOneBackupWithOldContent()
        {
            WriteConfig();
            var target = DefaultTargetPath();
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            var oldContent = ValidSkill.Replace("Body text.", "Old body text.");
            File.WriteAllText(target, oldContent);

            var sourcePath = Path.Combine(_tempDir, "SKILL.new.md");
            File.WriteAllText(sourcePath, ValidSkill);

            var exitCode = new SkillCommand().Run(new[] { "install", sourcePath }, _env);

            Assert.That(exitCode, Is.EqualTo(ExitCodes.Ok));
            Assert.That(File.ReadAllText(target), Is.EqualTo(ValidSkill));

            var backups = Directory.GetFiles(Path.GetDirectoryName(target)!, "*.bak-*");
            Assert.That(backups.Length, Is.EqualTo(1));
            Assert.That(File.ReadAllText(backups[0]), Is.EqualTo(oldContent));
            Assert.That(_out.ToString(), Does.Contain("Backup:"));
        }

        [Test]
        public void Install_MissingDescription_ReturnsUsageOrConfigAndWritesNoFile()
        {
            WriteConfig();
            var sourcePath = Path.Combine(_tempDir, "SKILL.new.md");
            File.WriteAllText(sourcePath, "---\nname: rvtharness\n---\n\nBody.\n");

            var exitCode = new SkillCommand().Run(new[] { "install", sourcePath }, _env);

            Assert.That(exitCode, Is.EqualTo(ExitCodes.UsageOrConfig));
            Assert.That(File.Exists(DefaultTargetPath()), Is.False);
        }

        [Test]
        public void Install_NoClosingDelimiter_ReturnsUsageOrConfig()
        {
            WriteConfig();
            var sourcePath = Path.Combine(_tempDir, "SKILL.new.md");
            File.WriteAllText(sourcePath, "---\nname: rvtharness\ndescription: x\n\nBody.\n");

            var exitCode = new SkillCommand().Run(new[] { "install", sourcePath }, _env);

            Assert.That(exitCode, Is.EqualTo(ExitCodes.UsageOrConfig));
            Assert.That(File.Exists(DefaultTargetPath()), Is.False);
        }

        [Test]
        public void Install_PathOutsideClaudeSkills_ReturnsUsageOrConfig()
        {
            var sourcePath = Path.Combine(_tempDir, "SKILL.new.md");
            File.WriteAllText(sourcePath, ValidSkill);
            var badTarget = Path.Combine(_tempDir, "somewhere", "SKILL.md");

            var exitCode = new SkillCommand().Run(new[] { "install", sourcePath, "--path", badTarget }, _env);

            Assert.That(exitCode, Is.EqualTo(ExitCodes.UsageOrConfig));
            Assert.That(File.Exists(badTarget), Is.False);
        }

        // A path the platform will not resolve must be refused like any other bad input (exit 7) rather
        // than escaping as an unhandled exception, which Program maps to exit 1. Two shapes are covered:
        // a Win32 device path (which .NET normalizes happily, so it is caught by the .claude\skills rule)
        // and a path GetFullPath itself rejects (which is caught by the new try/catch).
        [Test]
        public void Install_DevicePath_ReturnsUsageOrConfigAndWritesNothing()
        {
            var sourcePath = Path.Combine(_tempDir, "SKILL.new.md");
            File.WriteAllText(sourcePath, ValidSkill);
            var devicePath = @"\\?\GLOBALROOT\Device\HarddiskVolume1\SKILL.md";

            var exitCode = new SkillCommand().Run(new[] { "install", sourcePath, "--path", devicePath }, _env);

            Assert.That(exitCode, Is.EqualTo(ExitCodes.UsageOrConfig));
            Assert.That(Directory.GetFiles(_tempDir, "*.md", SearchOption.AllDirectories).Length, Is.EqualTo(1),
                "only the source file may exist");
        }

        [Test]
        public void Install_UnresolvablePath_ReturnsUsageOrConfigAndWritesNothing()
        {
            var sourcePath = Path.Combine(_tempDir, "SKILL.new.md");
            File.WriteAllText(sourcePath, ValidSkill);
            // An embedded NUL is rejected by Path.GetFullPath with an ArgumentException.
            var brokenPath = "C:\\x\0\\.claude\\skills\\SKILL.md";

            var exitCode = new SkillCommand().Run(new[] { "install", sourcePath, "--path", brokenPath }, _env);

            Assert.That(exitCode, Is.EqualTo(ExitCodes.UsageOrConfig));
            Assert.That(_err.ToString(), Does.Contain("Could not resolve"));
            Assert.That(Directory.GetFiles(_tempDir, "*.md", SearchOption.AllDirectories).Length, Is.EqualTo(1),
                "only the source file may exist");
        }

        [Test]
        public void Show_UnresolvablePath_ReturnsUsageOrConfig()
        {
            var brokenPath = "C:\\x\0\\.claude\\skills\\SKILL.md";

            var exitCode = new SkillCommand().Run(new[] { "show", "--path", brokenPath }, _env);

            Assert.That(exitCode, Is.EqualTo(ExitCodes.UsageOrConfig));
            Assert.That(_err.ToString(), Does.Contain("Could not resolve"));
        }

        [Test]
        public void Show_PrintsContent()
        {
            var target = DefaultTargetPath();
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllText(target, ValidSkill);
            WriteConfig();

            var exitCode = new SkillCommand().Run(new[] { "show" }, _env);

            Assert.That(exitCode, Is.EqualTo(ExitCodes.Ok));
            Assert.That(_out.ToString(), Is.EqualTo(ValidSkill));
        }

        [Test]
        public void Show_MissingFile_ReturnsUsageOrConfig()
        {
            WriteConfig();

            var exitCode = new SkillCommand().Run(new[] { "show" }, _env);

            Assert.That(exitCode, Is.EqualTo(ExitCodes.UsageOrConfig));
        }

        [Test]
        public void Show_NoConfigAndNoPath_ReturnsUsageOrConfig()
        {
            var exitCode = new SkillCommand().Run(new[] { "show" }, _env);

            Assert.That(exitCode, Is.EqualTo(ExitCodes.UsageOrConfig));
        }

        // The other tests in this fixture assert against the ValidSkill constant, so an edit to the real
        // .claude\skills\rvtharness\SKILL.md could break `rvtharness skill install` without any test noticing.
        // This test runs the checked-in file through the same parser `install` uses. It walks up from the
        // test assembly to the folder holding RvtDevHarness.sln; when that layout is absent (CI packaging,
        // a copied test drop) it is Ignored rather than failed.
        [Test]
        public void TryParseFrontmatter_RealSkillFile_ParsesWithExpectedNameAndMcpSection()
        {
            var skillPath = LocateRepoSkillFile();
            if (skillPath == null)
            {
                Assert.Ignore("RvtDevHarness.sln not found above the test assembly; skipping live SKILL.md check.");
            }

            var content = File.ReadAllText(skillPath!);

            var ok = SkillCommand.TryParseFrontmatter(content, out var name, out var description, out var body, out var error);

            Assert.That(ok, Is.True, error);
            Assert.That(name, Is.EqualTo("rvtharness"));
            Assert.That(description, Is.Not.Empty);
            Assert.That(body, Does.Contain("## MCP"));
        }

        private static string? LocateRepoSkillFile()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "RvtDevHarness.sln")))
                {
                    var candidate = Path.Combine(dir.FullName, ".claude", "skills", "rvtharness", "SKILL.md");
                    return File.Exists(candidate) ? candidate : null;
                }
                dir = dir.Parent;
            }
            return null;
        }
    }
}
