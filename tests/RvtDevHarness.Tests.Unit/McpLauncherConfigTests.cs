using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using RvtDevHarness.Shim;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// The mcp.json loader. It names an executable the shim will later spawn on a human click, so the
    /// interesting cases here are the ones where the file is absent, garbled, or carries a value that
    /// must NOT be believed (blank exe path, out-of-range port, a repo that would split the child's
    /// command line) - every one of those has to fall back to the defaults and say so in the log.
    /// </summary>
    [TestFixture]
    public class McpLauncherConfigTests
    {
        private string _root = string.Empty;
        private List<string> _messages = new List<string>();

        private Action<string, Exception?> Log => (message, _) => _messages.Add(message);

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "RvtDevHarnessTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(_root, "RvtDevHarness"));
            _messages = new List<string>();
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }

        private string ConfigPath => Path.Combine(_root, "RvtDevHarness", "mcp.json");

        private void WriteConfig(string json) => File.WriteAllText(ConfigPath, json);

        [Test]
        public void Load_UsesDefaults_WhenThereIsNoConfigFile()
        {
            var config = McpLauncherConfig.Load(_root, Log);

            Assert.That(config.ExePath, Is.EqualTo(Path.Combine(_root, "RvtDevHarness", "mcp", "RvtDevHarness.Mcp.exe")));
            Assert.That(config.BasePort, Is.EqualTo(51200));
            Assert.That(config.Repo, Is.Null);
            Assert.That(config.ConfigPath, Is.EqualTo(ConfigPath));
            Assert.That(_messages, Is.Empty, "a missing config file is normal and should not be logged as a problem");
        }

        [Test]
        public void Load_ReportsTheConfigPath_EvenWhenTheFileIsMissing()
        {
            var config = McpLauncherConfig.Load(_root, Log);

            Assert.That(config.ConfigPath, Does.EndWith("mcp.json"));
            Assert.That(File.Exists(config.ConfigPath), Is.False);
        }

        [Test]
        public void Load_AppliesEveryOverrideFromTheConfigFile()
        {
            WriteConfig("{\"exePath\":\"C:\\\\tools\\\\mcp.exe\",\"port\":52000,\"repo\":\"C:\\\\repos\\\\thing\"}");

            var config = McpLauncherConfig.Load(_root, Log);

            Assert.That(config.ExePath, Is.EqualTo("C:\\tools\\mcp.exe"));
            Assert.That(config.BasePort, Is.EqualTo(52000));
            Assert.That(config.Repo, Is.EqualTo("C:\\repos\\thing"));
        }

        [Test]
        public void Load_KeepsDefaultsForKeysTheConfigFileOmits()
        {
            WriteConfig("{\"port\":52050}");

            var config = McpLauncherConfig.Load(_root, Log);

            Assert.That(config.BasePort, Is.EqualTo(52050));
            Assert.That(config.ExePath, Is.EqualTo(Path.Combine(_root, "RvtDevHarness", "mcp", "RvtDevHarness.Mcp.exe")));
            Assert.That(config.Repo, Is.Null);
        }

        [Test]
        public void Load_FallsBackToDefaults_WhenTheFileIsMalformed()
        {
            WriteConfig("{not json at all");

            var config = McpLauncherConfig.Load(_root, Log);

            Assert.That(config.ExePath, Is.EqualTo(Path.Combine(_root, "RvtDevHarness", "mcp", "RvtDevHarness.Mcp.exe")));
            Assert.That(config.BasePort, Is.EqualTo(51200));
            Assert.That(config.Repo, Is.Null);
            Assert.That(_messages, Has.Exactly(1).Contains("could not read"));
        }

        [Test]
        public void Load_FallsBackToDefaults_WhenTheFileIsNotAJsonObject()
        {
            WriteConfig("[1,2,3]");

            var config = McpLauncherConfig.Load(_root, Log);

            Assert.That(config.BasePort, Is.EqualTo(51200));
            Assert.That(_messages, Has.Exactly(1).Contains("not a JSON object"));
        }

        [Test]
        public void Load_IgnoresABlankExePath()
        {
            WriteConfig("{\"exePath\":\"   \"}");

            var config = McpLauncherConfig.Load(_root, Log);

            Assert.That(config.ExePath, Is.EqualTo(Path.Combine(_root, "RvtDevHarness", "mcp", "RvtDevHarness.Mcp.exe")));
            Assert.That(_messages, Has.Exactly(1).Contains("exePath"));
        }

        [Test]
        public void Load_IgnoresANonStringExePath()
        {
            WriteConfig("{\"exePath\":42}");

            var config = McpLauncherConfig.Load(_root, Log);

            Assert.That(config.ExePath, Does.EndWith("RvtDevHarness.Mcp.exe"));
            Assert.That(_messages, Has.Exactly(1).Contains("exePath"));
        }

        [TestCase("0")]
        [TestCase("80")]
        [TestCase("65535")]
        [TestCase("-1")]
        public void Load_IgnoresAnOutOfRangePort(string port)
        {
            WriteConfig("{\"port\":" + port + "}");

            var config = McpLauncherConfig.Load(_root, Log);

            Assert.That(config.BasePort, Is.EqualTo(51200));
            Assert.That(_messages, Has.Exactly(1).Contains("out of range"));
        }

        [Test]
        public void Load_IgnoresANonNumericPort()
        {
            WriteConfig("{\"port\":\"52000\"}");

            var config = McpLauncherConfig.Load(_root, Log);

            Assert.That(config.BasePort, Is.EqualTo(51200));
            Assert.That(_messages, Has.Exactly(1).Contains("not a number"));
        }

        /// <summary>
        /// The repo is quoted into the child's command line, so a value carrying a double quote could
        /// close that quote and append arguments of its own. It is refused, not escaped.
        /// </summary>
        [Test]
        public void Load_RefusesARepoContainingAQuoteCharacter()
        {
            WriteConfig("{\"repo\":\"C:\\\\r\\\" --evil arg\"}");

            var config = McpLauncherConfig.Load(_root, Log);

            Assert.That(config.Repo, Is.Null);
            Assert.That(_messages, Has.Exactly(1).Contains("quote character"));
        }

        [Test]
        public void Load_IgnoresABlankRepo()
        {
            WriteConfig("{\"repo\":\"  \"}");

            var config = McpLauncherConfig.Load(_root, Log);

            Assert.That(config.Repo, Is.Null);
        }

        [Test]
        public void Load_TreatsAnExplicitNullRepoAsAbsent()
        {
            WriteConfig("{\"repo\":null}");

            var config = McpLauncherConfig.Load(_root, Log);

            Assert.That(config.Repo, Is.Null);
            Assert.That(_messages, Is.Empty);
        }

        [Test]
        public void Load_DoesNotThrow_ForAnEmptyRoot()
        {
            Assert.That(() => McpLauncherConfig.Load(string.Empty, Log), Throws.Nothing);
        }

        [Test]
        public void Load_DoesNotThrow_WhenTheLogItselfThrows()
        {
            WriteConfig("{not json at all");

            Assert.That(
                () => McpLauncherConfig.Load(_root, (_, __) => throw new InvalidOperationException("no logging for you")),
                Throws.Nothing);
        }
    }
}
