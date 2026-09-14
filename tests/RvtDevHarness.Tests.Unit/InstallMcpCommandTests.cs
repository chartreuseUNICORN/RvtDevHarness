using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using RvtDevHarness.Cli;
using RvtDevHarness.Cli.Commands;
using RvtDevHarness.Protocol;
using RvtDevHarness.Shim;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// <c>rvtharness install-mcp</c>: deploy, launcher-config merge, and the two client-config merges —
    /// all against fake %LOCALAPPDATA%/%APPDATA% roots and a fake process table, so nothing here touches
    /// the machine's real harness install.
    /// </summary>
    [TestFixture]
    public class InstallMcpCommandTests
    {
        private string _tempDir = string.Empty;
        private string _repoRoot = string.Empty;
        private string _sourceDir = string.Empty;
        private string _appDataRoot = string.Empty;
        private string _localAppDataRoot = string.Empty;
        private FakeProcessFinder _processFinder = new FakeProcessFinder();
        private FakeProcessLister _processLister = new FakeProcessLister();
        private StringWriter _out = new StringWriter();
        private StringWriter _err = new StringWriter();
        private CliEnvironment _env = null!;

        [SetUp]
        public void SetUp()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "RvtDevHarnessTests", Guid.NewGuid().ToString("N"));
            _repoRoot = Path.Combine(_tempDir, "repo");
            _sourceDir = Path.Combine(_tempDir, "source");
            _appDataRoot = Path.Combine(_tempDir, "appdata");
            _localAppDataRoot = Path.Combine(_tempDir, "localappdata");
            Directory.CreateDirectory(_sourceDir);
            Directory.CreateDirectory(_repoRoot);
            File.WriteAllText(Path.Combine(_repoRoot, "RvtDevHarness.sln"), "solution");

            _processFinder = new FakeProcessFinder();
            _processLister = new FakeProcessLister();
            _out = new StringWriter();
            _err = new StringWriter();
            _env = new CliEnvironment(
                _processLister,
                new FakePipeProber(),
                new FakeFileHasher(),
                new FakeShimLocator(),
                _out,
                _err,
                _repoRoot,
                _appDataRoot,
                _localAppDataRoot)
            {
                ProcessFinder = _processFinder,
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

        /// <summary>Writes a realistic net8 apphost payload (exe + deps + runtimeconfig + a stamp decoy).</summary>
        private static void WritePayload(string dir)
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "RvtDevHarness.Mcp.exe"), "apphost-bytes");
            File.WriteAllText(Path.Combine(dir, "RvtDevHarness.Mcp.dll"), "mcp-dll-bytes");
            File.WriteAllText(Path.Combine(dir, "RvtDevHarness.Mcp.pdb"), "mcp-pdb-bytes");
            File.WriteAllText(Path.Combine(dir, "RvtDevHarness.Mcp.runtimeconfig.json"), "{\"runtimeOptions\":{}}");
            File.WriteAllText(Path.Combine(dir, "RvtDevHarness.Mcp.deps.json"), "{\"targets\":{}}");
            File.WriteAllText(Path.Combine(dir, "rvtharness.dll"), "cli-dll-bytes");
            File.WriteAllText(Path.Combine(dir, "RvtDevHarness.Core.stamp.json"), "{\"stamp\":\"decoy\"}");
        }

        private string DeployDir => Path.Combine(_localAppDataRoot, "RvtDevHarness", "mcp");
        private string DeployedExe => Path.Combine(DeployDir, "RvtDevHarness.Mcp.exe");
        private string LauncherConfigPath => Path.Combine(_localAppDataRoot, "RvtDevHarness", "mcp.json");
        private string DesktopConfigPath => Path.Combine(_appDataRoot, "Claude", "claude_desktop_config.json");

        private int Run(params string[] args) => new InstallMcpCommand().Run(args, _env);

        // ---- deploy ----------------------------------------------------------------------------

        [Test]
        public void Deploy_FromExplicitSource_CopiesPayloadAndSkipsStampSidecar()
        {
            WritePayload(_sourceDir);

            var exitCode = Run("--source", _sourceDir);

            Assert.That(exitCode, Is.EqualTo(ExitCodes.Ok), _err.ToString());
            Assert.That(File.Exists(DeployedExe), Is.True);
            Assert.That(File.Exists(Path.Combine(DeployDir, "RvtDevHarness.Mcp.dll")), Is.True);
            Assert.That(File.Exists(Path.Combine(DeployDir, "RvtDevHarness.Mcp.pdb")), Is.True);
            Assert.That(File.Exists(Path.Combine(DeployDir, "RvtDevHarness.Mcp.runtimeconfig.json")), Is.True,
                "The apphost cannot start without its runtimeconfig.");
            Assert.That(File.Exists(Path.Combine(DeployDir, "RvtDevHarness.Mcp.deps.json")), Is.True);
            Assert.That(File.Exists(Path.Combine(DeployDir, "RvtDevHarness.Core.stamp.json")), Is.False,
                "*.stamp.json freshness canaries must never be deployed.");
            Assert.That(_out.ToString(), Does.Contain(DeployDir));
        }

        [Test]
        public void Deploy_TargetPath_MatchesWhatTheShimLauncherLooksFor()
        {
            WritePayload(_sourceDir);

            Assert.That(Run("--source", _sourceDir), Is.EqualTo(ExitCodes.Ok), _err.ToString());

            var fromShim = McpLauncherConfig.Load(_localAppDataRoot, (_, __) => { });
            Assert.That(fromShim.ExePath, Is.EqualTo(DeployedExe));
            Assert.That(fromShim.ConfigPath, Is.EqualTo(LauncherConfigPath));
        }

        [Test]
        public void Deploy_WithRuntimesSubtree_CopiesNativeAssetsRecursively()
        {
            WritePayload(_sourceDir);
            var native = Path.Combine(_sourceDir, "runtimes", "win-x64", "native");
            Directory.CreateDirectory(native);
            File.WriteAllText(Path.Combine(native, "some.native.dll"), "native-bytes");

            Assert.That(Run("--source", _sourceDir), Is.EqualTo(ExitCodes.Ok), _err.ToString());

            Assert.That(
                File.Exists(Path.Combine(DeployDir, "runtimes", "win-x64", "native", "some.native.dll")), Is.True);
        }

        [Test]
        public void Deploy_NoSource_AutoDiscoversNewestBinNet8Directory()
        {
            var binRoot = Path.Combine(_repoRoot, "src", "RvtDevHarness.Mcp", "bin");
            var debug = Path.Combine(binRoot, "Debug", "net8.0");
            var release = Path.Combine(binRoot, "Release", "net8.0");
            WritePayload(debug);
            WritePayload(release);
            File.SetLastWriteTimeUtc(Path.Combine(debug, "RvtDevHarness.Mcp.exe"), DateTime.UtcNow.AddHours(-5));
            File.WriteAllText(Path.Combine(release, "RvtDevHarness.Mcp.exe"), "newest-apphost");
            File.SetLastWriteTimeUtc(Path.Combine(release, "RvtDevHarness.Mcp.exe"), DateTime.UtcNow);

            Assert.That(Run(), Is.EqualTo(ExitCodes.Ok), _err.ToString());

            Assert.That(File.ReadAllText(DeployedExe), Is.EqualTo("newest-apphost"));
            Assert.That(_out.ToString(), Does.Contain(release));
        }

        [Test]
        public void Deploy_NoSourceAndNothingBuilt_ReturnsFailureNamingBuildCommand()
        {
            var exitCode = Run();

            Assert.That(exitCode, Is.EqualTo(ExitCodes.Failure));
            var message = _err.ToString();
            Assert.That(message, Does.Contain(Path.Combine("src", "RvtDevHarness.Mcp", "bin")));
            Assert.That(message, Does.Contain(
                "dotnet build src\\RvtDevHarness.Mcp\\RvtDevHarness.Mcp.csproj -c Debug"));
            Assert.That(Directory.Exists(DeployDir), Is.False);
        }

        [Test]
        public void Deploy_SourceDirWithoutExe_ReturnsFailure()
        {
            var exitCode = Run("--source", _sourceDir);

            Assert.That(exitCode, Is.EqualTo(ExitCodes.Failure));
            Assert.That(_err.ToString(), Does.Contain("RvtDevHarness.Mcp.exe"));
        }

        [Test]
        public void Deploy_McpServerRunning_RefusesAndCopiesNothing()
        {
            WritePayload(_sourceDir);
            _processFinder.PidsByName["RvtDevHarness.Mcp"] = new List<int> { 9191 };

            var exitCode = Run("--source", _sourceDir);

            Assert.That(exitCode, Is.EqualTo(ExitCodes.Failure));
            Assert.That(_err.ToString(), Does.Contain("9191"));
            Assert.That(_err.ToString(), Does.Contain("MCP Server"));
            Assert.That(Directory.Exists(DeployDir), Is.False, "Nothing may be copied when the deploy is refused.");
        }

        [Test]
        public void Deploy_McpServerRunning_RefusalMentionsPidsAndConfigOnly()
        {
            // The stdio bridge Claude Code/Desktop launches IS an RvtDevHarness.Mcp process too, so the
            // refusal needs to point at the --config-only escape hatch, not just the ribbon button.
            WritePayload(_sourceDir);
            _processFinder.PidsByName["RvtDevHarness.Mcp"] = new List<int> { 111, 222 };

            var exitCode = Run("--source", _sourceDir);

            Assert.That(exitCode, Is.EqualTo(ExitCodes.Failure));
            var message = _err.ToString();
            Assert.That(message, Does.Contain("111"));
            Assert.That(message, Does.Contain("222"));
            Assert.That(message, Does.Contain("--config-only"));
        }

        [Test]
        public void Deploy_RevitRunning_StillSucceeds()
        {
            // The MCP server is an out-of-process child; nothing here is loaded into Revit, so a live
            // Revit session is no reason to refuse.
            WritePayload(_sourceDir);
            _processLister.Pids.Add(4242);

            Assert.That(Run("--source", _sourceDir), Is.EqualTo(ExitCodes.Ok), _err.ToString());
            Assert.That(File.Exists(DeployedExe), Is.True);
        }

        // ---- launcher config (mcp.json) --------------------------------------------------------

        [Test]
        public void LauncherConfig_PortAndRepo_AreMergedPreservingExistingExePath()
        {
            WritePayload(_sourceDir);
            Directory.CreateDirectory(Path.GetDirectoryName(LauncherConfigPath)!);
            File.WriteAllText(LauncherConfigPath, "{\"exePath\":\"D:\\\\custom\\\\RvtDevHarness.Mcp.exe\"}");

            var exitCode = Run("--source", _sourceDir, "--port", "51500", "--repo", _repoRoot);

            Assert.That(exitCode, Is.EqualTo(ExitCodes.Ok), _err.ToString());
            var root = (Dictionary<string, object?>)JsonCodec.Parse(File.ReadAllText(LauncherConfigPath))!;
            Assert.That(root["exePath"], Is.EqualTo("D:\\custom\\RvtDevHarness.Mcp.exe"));
            Assert.That(root["port"], Is.EqualTo(51500L));
            Assert.That(root["repo"], Is.EqualTo(_repoRoot));

            // And the shim's own loader accepts exactly what we wrote.
            var loaded = McpLauncherConfig.Load(_localAppDataRoot, (_, __) => { });
            Assert.That(loaded.BasePort, Is.EqualTo(51500));
            Assert.That(loaded.Repo, Is.EqualTo(_repoRoot));
        }

        [Test]
        public void LauncherConfig_NoPortOrRepo_IsNotCreated()
        {
            WritePayload(_sourceDir);

            Assert.That(Run("--source", _sourceDir), Is.EqualTo(ExitCodes.Ok), _err.ToString());

            Assert.That(File.Exists(LauncherConfigPath), Is.False);
        }

        [Test]
        public void LauncherConfig_Always_OmitsExePath()
        {
            WritePayload(_sourceDir);

            Assert.That(Run("--source", _sourceDir, "--port", "51300"), Is.EqualTo(ExitCodes.Ok), _err.ToString());

            var root = (Dictionary<string, object?>)JsonCodec.Parse(File.ReadAllText(LauncherConfigPath))!;
            Assert.That(root.ContainsKey("exePath"), Is.False,
                "The deploy target is already the shim's default; writing exePath would only add drift.");
        }

        [Test]
        public void Port_OutOfRange_ReturnsUsageOrConfig()
        {
            WritePayload(_sourceDir);

            Assert.That(Run("--source", _sourceDir, "--port", "80"), Is.EqualTo(ExitCodes.UsageOrConfig));
            Assert.That(Run("--source", _sourceDir, "--port", "65500"), Is.EqualTo(ExitCodes.UsageOrConfig));
            Assert.That(Run("--source", _sourceDir, "--port", "nope"), Is.EqualTo(ExitCodes.UsageOrConfig));
            Assert.That(File.Exists(DeployedExe), Is.False, "Bad args are rejected before anything is deployed.");
        }

        [Test]
        public void UnknownOption_ReturnsUsageOrConfig()
        {
            WritePayload(_sourceDir);

            Assert.That(Run("--source", _sourceDir, "--nope"), Is.EqualTo(ExitCodes.UsageOrConfig));
            Assert.That(_err.ToString(), Does.Contain("--nope"));
        }

        // ---- .mcp.json -------------------------------------------------------------------------

        [Test]
        public void WriteMcpJson_NoExistingFile_CreatesItAtRepoRoot()
        {
            WritePayload(_sourceDir);

            var exitCode = Run("--source", _sourceDir, "--write-mcp-json");

            Assert.That(exitCode, Is.EqualTo(ExitCodes.Ok), _err.ToString());
            var path = Path.Combine(_repoRoot, ".mcp.json");
            Assert.That(File.Exists(path), Is.True);

            var entry = ServerEntryIn(path, "rvtharness");
            Assert.That(entry["type"], Is.EqualTo("stdio"));
            Assert.That(entry["command"], Is.EqualTo("${LOCALAPPDATA}/RvtDevHarness/mcp/RvtDevHarness.Mcp.exe"));
            Assert.That(
                (List<object?>)entry["args"]!,
                Is.EqualTo(new List<object?> { "stdio", "--repo", "${CLAUDE_PROJECT_DIR:-.}" }));
        }

        [Test]
        public void WriteMcpJson_Always_WritesNoMachineSpecificPath()
        {
            // .mcp.json is checked in; writing this machine's repo path into it would clobber the portable
            // entry for every other clone. Claude Code launches a project-scope stdio server with the
            // project directory as its cwd and expands ${VAR:-default} in args, so the token is enough.
            WritePayload(_sourceDir);

            Assert.That(Run("--source", _sourceDir, "--write-mcp-json"), Is.EqualTo(ExitCodes.Ok), _err.ToString());

            var text = File.ReadAllText(Path.Combine(_repoRoot, ".mcp.json"));
            Assert.That(text, Does.Contain("${CLAUDE_PROJECT_DIR:-.}"));
            Assert.That(text, Does.Not.Contain(_repoRoot));
            Assert.That(text, Does.Not.Contain(_repoRoot.Replace('\\', '/')));
        }

        [Test]
        public void WriteMcpJson_ExplicitRepo_IsStillNotWrittenIntoTheProjectFile()
        {
            WritePayload(_sourceDir);
            var other = Path.Combine(_tempDir, "other-repo");
            Directory.CreateDirectory(other);
            var path = Path.Combine(_tempDir, "x.mcp.json");

            Assert.That(
                Run("--source", _sourceDir, "--repo", other, "--write-mcp-json", path),
                Is.EqualTo(ExitCodes.Ok), _err.ToString());

            var entry = ServerEntryIn(path, "rvtharness");
            Assert.That(
                (List<object?>)entry["args"]!,
                Is.EqualTo(new List<object?> { "stdio", "--repo", "${CLAUDE_PROJECT_DIR:-.}" }));
            Assert.That(File.ReadAllText(path), Does.Not.Contain(other));
        }

        [Test]
        public void WriteMcpJson_ExistingFile_ReplacesOnlyRvtharnessAndBacksUp()
        {
            WritePayload(_sourceDir);
            var path = Path.Combine(_repoRoot, ".mcp.json");
            File.WriteAllText(path,
                "{\"mcpServers\":{" +
                "\"revit-mcp\":{\"command\":\"node\",\"args\":[\"C:/tools/revit-mcp/index.js\"]}," +
                "\"rvtharness\":{\"command\":\"stale.exe\",\"args\":[\"nonsense\"]}}," +
                "\"somethingElse\":{\"keep\":true}}");

            var exitCode = Run("--source", _sourceDir, "--write-mcp-json");

            Assert.That(exitCode, Is.EqualTo(ExitCodes.Ok), _err.ToString());

            var root = ParseFile(path);
            Assert.That(root.ContainsKey("somethingElse"), Is.True, "Unrelated top-level keys must survive.");
            var servers = (Dictionary<string, object?>)root["mcpServers"]!;
            var other = (Dictionary<string, object?>)servers["revit-mcp"]!;
            Assert.That(other["command"], Is.EqualTo("node"));
            Assert.That((List<object?>)other["args"]!, Is.EqualTo(new List<object?> { "C:/tools/revit-mcp/index.js" }));

            var ours = (Dictionary<string, object?>)servers["rvtharness"]!;
            Assert.That(ours["command"], Is.EqualTo("${LOCALAPPDATA}/RvtDevHarness/mcp/RvtDevHarness.Mcp.exe"));

            var backups = Directory.GetFiles(_repoRoot, ".mcp.json.bak-*");
            Assert.That(backups.Length, Is.EqualTo(1), "The pre-existing file must be backed up before the merge.");
            Assert.That(File.ReadAllText(backups[0]), Does.Contain("stale.exe"));
        }

        [Test]
        public void WriteMcpJson_ExplicitPath_WritesThere()
        {
            WritePayload(_sourceDir);
            var path = Path.Combine(_tempDir, "elsewhere", "custom.mcp.json");

            var exitCode = Run("--source", _sourceDir, "--write-mcp-json", path);

            Assert.That(exitCode, Is.EqualTo(ExitCodes.Ok), _err.ToString());
            Assert.That(File.Exists(path), Is.True);
            Assert.That(File.Exists(Path.Combine(_repoRoot, ".mcp.json")), Is.False);
        }

        [Test]
        public void WriteMcpJson_MalformedExistingFile_RefusesWithoutOverwriting()
        {
            WritePayload(_sourceDir);
            var path = Path.Combine(_repoRoot, ".mcp.json");
            File.WriteAllText(path, "{ this is not json");

            var exitCode = Run("--source", _sourceDir, "--write-mcp-json");

            Assert.That(exitCode, Is.EqualTo(ExitCodes.Failure));
            Assert.That(File.ReadAllText(path), Is.EqualTo("{ this is not json"));
        }

        // ---- Claude Desktop config -------------------------------------------------------------

        [Test]
        public void WriteDesktopConfig_ExistingRevitMcpEntry_SurvivesAlongsideRvtharness()
        {
            WritePayload(_sourceDir);
            Directory.CreateDirectory(Path.GetDirectoryName(DesktopConfigPath)!);
            File.WriteAllText(DesktopConfigPath,
                "{\"mcpServers\":{\"revit-mcp\":{\"command\":\"node\",\"args\":[\"C:/tools/revit-mcp/index.js\"]}}}");

            var exitCode = Run("--source", _sourceDir, "--write-desktop-config");

            Assert.That(exitCode, Is.EqualTo(ExitCodes.Ok), _err.ToString());

            var servers = (Dictionary<string, object?>)ParseFile(DesktopConfigPath)["mcpServers"]!;
            Assert.That(servers.Keys, Is.EquivalentTo(new[] { "revit-mcp", "rvtharness" }));

            var other = (Dictionary<string, object?>)servers["revit-mcp"]!;
            Assert.That(other["command"], Is.EqualTo("node"));

            var ours = (Dictionary<string, object?>)servers["rvtharness"]!;
            Assert.That(ours.ContainsKey("type"), Is.False, "Claude Desktop entries carry no 'type' key.");
            Assert.That(ours["command"], Is.EqualTo(DeployedExe), "Claude Desktop needs the absolute exe path.");
            Assert.That((List<object?>)ours["args"]!, Is.EqualTo(new List<object?> { "stdio", "--repo", _repoRoot }));

            var backups = Directory.GetFiles(Path.GetDirectoryName(DesktopConfigPath)!, "claude_desktop_config.json.bak-*");
            Assert.That(backups.Length, Is.EqualTo(1));
        }

        [Test]
        public void WriteDesktopConfig_NoExistingFile_CreatesItWithJustRvtharness()
        {
            WritePayload(_sourceDir);

            Assert.That(Run("--source", _sourceDir, "--write-desktop-config"), Is.EqualTo(ExitCodes.Ok), _err.ToString());

            var servers = (Dictionary<string, object?>)ParseFile(DesktopConfigPath)["mcpServers"]!;
            Assert.That(servers.Keys, Is.EquivalentTo(new[] { "rvtharness" }));
            Assert.That(Directory.GetFiles(Path.GetDirectoryName(DesktopConfigPath)!, "*.bak-*"), Is.Empty);
        }

        [Test]
        public void WriteDesktopConfig_RepoOption_IsUsedForTheArgsAndMadeAbsolute()
        {
            WritePayload(_sourceDir);
            var other = Path.Combine(_tempDir, "other-repo");
            Directory.CreateDirectory(other);

            Assert.That(
                Run("--source", _sourceDir, "--repo", other, "--write-desktop-config"),
                Is.EqualTo(ExitCodes.Ok), _err.ToString());

            var servers = (Dictionary<string, object?>)ParseFile(DesktopConfigPath)["mcpServers"]!;
            var ours = (Dictionary<string, object?>)servers["rvtharness"]!;
            Assert.That((List<object?>)ours["args"]!, Is.EqualTo(new List<object?> { "stdio", "--repo", other }));
        }

        // ---- printed snippets ------------------------------------------------------------------

        [Test]
        public void PrintConfig_Always_PrintsAllThreeHeadingsAndThePortableCommand()
        {
            WritePayload(_sourceDir);

            Assert.That(Run("--source", _sourceDir, "--print-config"), Is.EqualTo(ExitCodes.Ok), _err.ToString());

            var text = _out.ToString();
            Assert.That(text, Does.Contain("Claude Code - project .mcp.json entry:"));
            Assert.That(text, Does.Contain("Claude Code - user-scope command:"));
            Assert.That(text, Does.Contain("Claude Desktop - %APPDATA%\\Claude\\claude_desktop_config.json"));
            Assert.That(text, Does.Contain("${LOCALAPPDATA}/RvtDevHarness/mcp/RvtDevHarness.Mcp.exe"));
            Assert.That(text, Does.Contain("claude mcp add rvtharness -- \"" + DeployedExe + "\" stdio --repo"));

            // User- and machine-scope snippets keep the ABSOLUTE repo; only the checked-in project entry
            // is portable.
            Assert.That(text, Does.Contain(
                "claude mcp add rvtharness -- \"" + DeployedExe + "\" stdio --repo \"" + _repoRoot + "\""));
            Assert.That(text, Does.Contain("\"" + ForJson(DeployedExe) + "\", \"args\": [\"stdio\", \"--repo\", \"" +
                ForJson(_repoRoot) + "\"]"));
            Assert.That(text, Does.Contain("${CLAUDE_PROJECT_DIR:-.}"));
        }

        /// <summary>A Windows path as it appears inside a JSON string literal.</summary>
        private static string ForJson(string path) => path.Replace("\\", "\\\\");

        [Test]
        public void PrintConfig_NotRequested_PrintsOnlyTheDeploySummary()
        {
            WritePayload(_sourceDir);

            Assert.That(Run("--source", _sourceDir), Is.EqualTo(ExitCodes.Ok), _err.ToString());

            Assert.That(_out.ToString(), Does.Not.Contain("claude mcp add"));
        }

        [Test]
        public void WriteFlags_Always_ImplyPrintConfig()
        {
            WritePayload(_sourceDir);

            Assert.That(Run("--source", _sourceDir, "--write-mcp-json"), Is.EqualTo(ExitCodes.Ok), _err.ToString());

            Assert.That(_out.ToString(), Does.Contain("claude mcp add rvtharness"));
        }

        // ---- --config-only ----------------------------------------------------------------------

        [Test]
        public void ConfigOnly_ExeAlreadyDeployedAndServerRunning_PrintsSnippetsWithoutRedeploying()
        {
            // Simulates the live scenario: the bridge (an RvtDevHarness.Mcp process) is open, so a normal
            // deploy would refuse and could not overwrite the locked exe anyway. --config-only must still
            // succeed and print the snippets against the already-deployed exe, touching no source files.
            WritePayload(_sourceDir);
            Directory.CreateDirectory(DeployDir);
            File.WriteAllText(DeployedExe, "already-deployed-bytes");
            _processFinder.PidsByName["RvtDevHarness.Mcp"] = new List<int> { 555 };

            var exitCode = Run("--config-only", "--print-config");

            Assert.That(exitCode, Is.EqualTo(ExitCodes.Ok), _err.ToString());
            Assert.That(File.ReadAllText(DeployedExe), Is.EqualTo("already-deployed-bytes"),
                "The deployed exe must not be touched by --config-only.");
            Assert.That(File.Exists(Path.Combine(DeployDir, "RvtDevHarness.Mcp.dll")), Is.False,
                "--config-only must not copy anything from --source.");

            var text = _out.ToString();
            Assert.That(text, Does.Contain("Config only"));
            Assert.That(text, Does.Contain("Claude Code - project .mcp.json entry:"));
            Assert.That(text, Does.Contain("Claude Code - user-scope command:"));
            Assert.That(text, Does.Contain("Claude Desktop - %APPDATA%\\Claude\\claude_desktop_config.json"));
        }

        [Test]
        public void ConfigOnly_ExeNotYetDeployed_ReturnsFailureNamingPlainInstall()
        {
            var exitCode = Run("--config-only");

            Assert.That(exitCode, Is.EqualTo(ExitCodes.Failure));
            Assert.That(_err.ToString(), Does.Contain("not deployed yet"));
            Assert.That(_err.ToString(), Does.Contain("rvtharness install-mcp"));
            Assert.That(Directory.Exists(DeployDir), Is.False);
        }

        [Test]
        public void ConfigOnly_WriteDesktopConfig_MergesIntoFakeAppDataPreservingExistingEntry()
        {
            Directory.CreateDirectory(DeployDir);
            File.WriteAllText(DeployedExe, "already-deployed-bytes");
            Directory.CreateDirectory(Path.GetDirectoryName(DesktopConfigPath)!);
            File.WriteAllText(DesktopConfigPath,
                "{\"mcpServers\":{\"revit-mcp\":{\"command\":\"node\",\"args\":[\"C:/tools/revit-mcp/index.js\"]}}}");

            var exitCode = Run("--config-only", "--write-desktop-config");

            Assert.That(exitCode, Is.EqualTo(ExitCodes.Ok), _err.ToString());

            var servers = (Dictionary<string, object?>)ParseFile(DesktopConfigPath)["mcpServers"]!;
            Assert.That(servers.Keys, Is.EquivalentTo(new[] { "revit-mcp", "rvtharness" }));

            var other = (Dictionary<string, object?>)servers["revit-mcp"]!;
            Assert.That(other["command"], Is.EqualTo("node"));

            var ours = (Dictionary<string, object?>)servers["rvtharness"]!;
            Assert.That(ours["command"], Is.EqualTo(DeployedExe));

            var backups = Directory.GetFiles(
                Path.GetDirectoryName(DesktopConfigPath)!, "claude_desktop_config.json.bak-*");
            Assert.That(backups.Length, Is.EqualTo(1), "The pre-existing file must be backed up before the merge.");
        }

        // ---- helpers ---------------------------------------------------------------------------

        private static Dictionary<string, object?> ParseFile(string path) =>
            (Dictionary<string, object?>)JsonCodec.Parse(File.ReadAllText(path))!;

        private static Dictionary<string, object?> ServerEntryIn(string path, string key) =>
            (Dictionary<string, object?>)((Dictionary<string, object?>)ParseFile(path)["mcpServers"]!)[key]!;
    }
}
