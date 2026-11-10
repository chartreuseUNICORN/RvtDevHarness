using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using NUnit.Framework;
using RvtDevHarness.Mcp;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// <see cref="RepoPolicy.Check"/> against a temp-file <c>mcp.json</c> allow-list — never against
    /// <see cref="RepoPolicy.DefaultConfigPath"/> itself.
    /// </summary>
    [TestFixture]
    public class RepoPolicyTests
    {
        private readonly List<string> _configPaths = new List<string>();
        private readonly List<string> _tempDirs = new List<string>();
        private string? _junctionLink;
        private string? _junctionTarget;
        private string? _unreadableConfigPath;

        [TearDown]
        public void TearDown()
        {
            if (_junctionLink != null && Directory.Exists(_junctionLink))
            {
                Directory.Delete(_junctionLink, false);
            }
            if (_junctionTarget != null && Directory.Exists(_junctionTarget))
            {
                Directory.Delete(_junctionTarget, true);
            }

            if (_unreadableConfigPath != null)
            {
                // Remove the deny ACE before the ordinary config-file cleanup below tries to delete it.
                RunCmd($"icacls \"{_unreadableConfigPath}\" /remove:d \"{Environment.UserName}\"");
            }

            foreach (var dir in _tempDirs)
            {
                if (Directory.Exists(dir))
                {
                    Directory.Delete(dir, true);
                }
            }

            foreach (var path in _configPaths)
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
        }

        private string NewConfigPath()
        {
            var path = Path.Combine(Path.GetTempPath(), "RvtDevHarness-RepoPolicyTests-" + Guid.NewGuid() + ".json");
            _configPaths.Add(path);
            return path;
        }

        private string NewTempDir(bool create)
        {
            var dir = Path.Combine(Path.GetTempPath(), "RvtDevHarness-RepoPolicyTests-" + Guid.NewGuid());
            _tempDirs.Add(dir);
            if (create)
            {
                Directory.CreateDirectory(dir);
            }
            return dir;
        }

        private static void WriteConfig(string configPath, params string[] allowedRepos)
        {
            File.WriteAllText(configPath, JsonSerializer.Serialize(new { allowedRepos }));
        }

        /// <summary>Runs an OS shell command via <c>cmd /c</c> (shape per <c>CliEnvironment.cs:114</c>) and
        /// returns its exit code, or null when the shell itself could not be started.</summary>
        private static int? RunCmd(string arguments)
        {
            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c {arguments}",
                UseShellExecute = false,
            };

            try
            {
                using var process = Process.Start(psi);
                if (process == null)
                {
                    return null;
                }
                process.WaitForExit();
                return process.ExitCode;
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is IOException)
            {
                return null;
            }
        }

        [Test]
        public void Check_WithRepoListedInAllowedRepos_Allows()
        {
            var configPath = NewConfigPath();
            var repo = NewTempDir(create: true);
            WriteConfig(configPath, repo);

            var result = RepoPolicy.Check(repo, configPath);

            Assert.That(result.Allowed, Is.True);
        }

        [Test]
        public void Check_WithRepoNotInAllowedRepos_Denies()
        {
            var configPath = NewConfigPath();
            var repo = NewTempDir(create: true);
            var other = NewTempDir(create: true);
            WriteConfig(configPath, other);

            var result = RepoPolicy.Check(repo, configPath);

            Assert.That(result.Allowed, Is.False);
            Assert.That(result.Error, Does.Contain(Path.GetFullPath(repo).TrimEnd('\\', '/')));
        }

        [Test]
        public void Check_WithCandidateDirectoryMissing_Denies()
        {
            var configPath = NewConfigPath();
            var missing = NewTempDir(create: false);
            WriteConfig(configPath, missing);

            var result = RepoPolicy.Check(missing, configPath);

            Assert.That(result.Allowed, Is.False);
            Assert.That(result.Error, Does.Contain("does not exist"));
        }

        [Test]
        public void Check_WithMissingConfigFile_DeniesNamingThePath()
        {
            var configPath = NewConfigPath();
            var repo = NewTempDir(create: true);

            var result = RepoPolicy.Check(repo, configPath);

            Assert.That(result.Allowed, Is.False);
            Assert.That(result.Error, Does.Contain(configPath));
            Assert.That(result.Error, Does.Contain("allowedRepos"));
        }

        [Test]
        public void Check_WithMalformedJson_Denies()
        {
            var configPath = NewConfigPath();
            File.WriteAllText(configPath, "{ not json");
            var repo = NewTempDir(create: true);

            var result = RepoPolicy.Check(repo, configPath);

            Assert.That(result.Allowed, Is.False);
            Assert.That(result.Error, Does.Contain(configPath));
        }

        [Test]
        public void Check_WithAllowedReposMissingOrNotArray_Denies()
        {
            var configPath = NewConfigPath();
            var repo = NewTempDir(create: true);

            File.WriteAllText(configPath, "{}");
            var resultMissing = RepoPolicy.Check(repo, configPath);
            Assert.That(resultMissing.Allowed, Is.False);
            Assert.That(resultMissing.Error, Does.Contain("must contain a top-level"));

            File.WriteAllText(configPath, "{\"allowedRepos\":\"x\"}");
            var resultNotArray = RepoPolicy.Check(repo, configPath);
            Assert.That(resultNotArray.Allowed, Is.False);
            Assert.That(resultNotArray.Error, Does.Contain("must contain a top-level"));
        }

        [Test]
        public void Check_WithRelativeAllowedEntry_Denies()
        {
            var configPath = NewConfigPath();
            var repo = NewTempDir(create: true);
            WriteConfig(configPath, ".", "repo");

            var result = RepoPolicy.Check(repo, configPath);

            Assert.That(result.Allowed, Is.False);
            Assert.That(result.Error, Does.Contain("not in"));
        }

        [Test]
        public void Check_WithUnreadableConfig_DeniesWithoutThrowing()
        {
            var configPath = NewConfigPath();
            var repo = NewTempDir(create: true);
            WriteConfig(configPath, repo);

            var denyExitCode = RunCmd($"icacls \"{configPath}\" /deny \"{Environment.UserName}\":(R)");
            if (denyExitCode == null)
            {
                Assert.Ignore("icacls is not available on this machine.");
                return;
            }
            if (denyExitCode != 0)
            {
                Assert.Ignore($"icacls exited with code {denyExitCode}; cannot deny read access on this machine.");
                return;
            }

            _unreadableConfigPath = configPath;

            var result = RepoPolicy.Check(repo, configPath);

            Assert.That(result.Allowed, Is.False);
            Assert.That(result.Error, Does.Contain("could not be read"));
        }

        [Test]
        public void Check_WithCaseAndTrailingSlashDifferences_StillAllows()
        {
            var configPath = NewConfigPath();
            var repo = NewTempDir(create: true);
            var upperWithSlash = Path.GetFullPath(repo).ToUpperInvariant().TrimEnd('\\', '/') + "\\";
            WriteConfig(configPath, upperWithSlash);

            var result = RepoPolicy.Check(repo, configPath);

            Assert.That(result.Allowed, Is.True);
        }

        [Test]
        public void Check_WithReparsePointInCandidatePath_Denies()
        {
            var configPath = NewConfigPath();
            _junctionTarget = NewTempDir(create: true);
            // NewTempDir registers the path for cleanup via _tempDirs, but the junction's own cleanup is
            // handled separately in TearDown (link removed before target); strip it from _tempDirs so
            // TearDown does not try to delete the target twice or before the link.
            _tempDirs.Remove(_junctionTarget);

            _junctionLink = Path.Combine(Path.GetTempPath(), "RvtDevHarness-RepoPolicyTests-" + Guid.NewGuid());

            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c mklink /J \"{_junctionLink}\" \"{_junctionTarget}\"",
                UseShellExecute = false,
            };
            using (var process = Process.Start(psi))
            {
                process!.WaitForExit();
            }

            WriteConfig(configPath, _junctionLink);

            var result = RepoPolicy.Check(_junctionLink, configPath);

            Assert.That(result.Allowed, Is.False);
            Assert.That(result.Error, Does.Contain("reparse point"));
        }
    }
}
