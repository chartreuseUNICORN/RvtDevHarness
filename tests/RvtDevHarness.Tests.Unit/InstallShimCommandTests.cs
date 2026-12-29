using System;
using System.IO;
using System.Xml;
using NUnit.Framework;
using RvtDevHarness.Cli;
using RvtDevHarness.Cli.Commands;
using RvtDevHarness.Protocol;
using RvtDevHarness.Shim;

namespace RvtDevHarness.Tests.Unit
{
    [TestFixture]
    public class InstallShimCommandTests
    {
        private const string AddInId = "09958eed-04f3-4ac0-b6fd-c938f818a1ba";

        private string _tempDir = string.Empty;
        private string _sourceDir = string.Empty;
        private string _appDataRoot = string.Empty;
        private string _localAppDataRoot = string.Empty;
        private FakeProcessLister _processLister = new FakeProcessLister();
        private FakeFileHasher _fileHasher = new FakeFileHasher();
        private StringWriter _out = new StringWriter();
        private StringWriter _err = new StringWriter();
        private CliEnvironment _env = null!;

        [SetUp]
        public void SetUp()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "RvtDevHarnessTests", Guid.NewGuid().ToString("N"));
            _sourceDir = Path.Combine(_tempDir, "source");
            _appDataRoot = Path.Combine(_tempDir, "appdata");
            _localAppDataRoot = Path.Combine(_tempDir, "localappdata");
            Directory.CreateDirectory(_sourceDir);

            _processLister = new FakeProcessLister();
            _fileHasher = new FakeFileHasher();
            _out = new StringWriter();
            _err = new StringWriter();
            _env = new CliEnvironment(
                _processLister,
                new FakePipeProber(),
                _fileHasher,
                new FakeShimLocator(),
                _out,
                _err,
                _tempDir,
                _appDataRoot,
                _localAppDataRoot);
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }

        /// <summary>Populates the source dir with a realistic bin payload + manifest template.</summary>
        private void WriteSourcePayload()
        {
            File.WriteAllText(Path.Combine(_sourceDir, InstallShimCommand.ShimDllName), "shim-dll-bytes");
            File.WriteAllText(Path.Combine(_sourceDir, "RvtDevHarness.Protocol.dll"), "protocol-dll-bytes");
            File.WriteAllText(Path.Combine(_sourceDir, "Serilog.dll"), "serilog-dll-bytes");
            File.WriteAllText(Path.Combine(_sourceDir, "Serilog.Sinks.File.dll"), "serilog-file-dll-bytes");
            File.WriteAllText(Path.Combine(_sourceDir, "RvtDevHarness.Shim.pdb"), "shim-pdb-bytes");
            File.WriteAllText(
                Path.Combine(_sourceDir, InstallShimCommand.ManifestName),
                "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" +
                "<RevitAddIns>\n" +
                "  <AddIn Type=\"Application\">\n" +
                "    <Name>RvtDevHarness Shim</Name>\n" +
                "    <Assembly>{SHIM_DLL_PATH}</Assembly>\n" +
                "    <FullClassName>RvtDevHarness.Shim.ShimApp</FullClassName>\n" +
                $"    <AddInId>{AddInId}</AddInId>\n" +
                "    <VendorId>RVTH</VendorId>\n" +
                "    <VendorDescription>RvtDevHarness developer hot-reload harness</VendorDescription>\n" +
                "  </AddIn>\n" +
                "</RevitAddIns>\n");
        }

        private string DeployedShimDir => Path.Combine(_localAppDataRoot, "RvtDevHarness", "shim", "2024");
        private string DeployedShimDll => Path.Combine(DeployedShimDir, InstallShimCommand.ShimDllName);
        private string AddinsDir => Path.Combine(_appDataRoot, "Autodesk", "Revit", "Addins", "2024");
        private string DeployedManifest => Path.Combine(AddinsDir, InstallShimCommand.ManifestName);

        [Test]
        public void HappyPath_CopiesPayloadAndSubstitutesManifest()
        {
            WriteSourcePayload();

            var exitCode = new InstallShimCommand().Run(
                new[] { "--revit-version", "2024", "--source", _sourceDir }, _env);

            Assert.That(exitCode, Is.EqualTo(ExitCodes.Ok), _err.ToString());

            // Payload copied (whole set: shim, protocol, serilog, pdb).
            Assert.That(File.Exists(DeployedShimDll), Is.True);
            Assert.That(File.Exists(Path.Combine(DeployedShimDir, "RvtDevHarness.Protocol.dll")), Is.True);
            Assert.That(File.Exists(Path.Combine(DeployedShimDir, "Serilog.dll")), Is.True);
            Assert.That(File.Exists(Path.Combine(DeployedShimDir, "Serilog.Sinks.File.dll")), Is.True);
            Assert.That(File.Exists(Path.Combine(DeployedShimDir, "RvtDevHarness.Shim.pdb")), Is.True);

            // Manifest written with the token replaced by the absolute deployed DLL path.
            Assert.That(File.Exists(DeployedManifest), Is.True);
            var doc = new XmlDocument();
            doc.Load(DeployedManifest);
            var assembly = doc.GetElementsByTagName("Assembly")[0]!.InnerText;
            Assert.That(assembly, Is.EqualTo(DeployedShimDll));
            Assert.That(assembly, Does.Not.Contain("{SHIM_DLL_PATH}"));
            var id = doc.GetElementsByTagName("AddInId")[0]!.InnerText;
            Assert.That(id, Is.EqualTo(AddInId));
            var fullClass = doc.GetElementsByTagName("FullClassName")[0]!.InnerText;
            Assert.That(fullClass, Is.EqualTo("RvtDevHarness.Shim.ShimApp"));
        }

        [Test]
        public void RevitRunning_DeployedDiffersFromSource_RefusesWithFailure()
        {
            WriteSourcePayload();
            _processLister.Pids.Add(4242);
            // Source and deployed hashes differ (deployed absent => hasher returns null).
            _fileHasher.HashesByPath[Path.Combine(_sourceDir, InstallShimCommand.ShimDllName)] = "aaaa";

            var exitCode = new InstallShimCommand().Run(
                new[] { "--revit-version", "2024", "--source", _sourceDir }, _env);

            Assert.That(exitCode, Is.EqualTo(ExitCodes.Failure));
            Assert.That(_err.ToString(), Does.Contain("Revit is running"));
            Assert.That(File.Exists(DeployedManifest), Is.False, "Manifest must not be written when refused.");
        }

        [Test]
        public void RevitRunning_DeployedHashIdentical_NoOpSuccess()
        {
            WriteSourcePayload();
            _processLister.Pids.Add(4242);
            _fileHasher.HashesByPath[Path.Combine(_sourceDir, InstallShimCommand.ShimDllName)] = "same-hash";
            _fileHasher.HashesByPath[DeployedShimDll] = "same-hash";

            var exitCode = new InstallShimCommand().Run(
                new[] { "--revit-version", "2024", "--source", _sourceDir }, _env);

            Assert.That(exitCode, Is.EqualTo(ExitCodes.Ok), _err.ToString());
            Assert.That(_out.ToString(), Does.Contain("byte-identical"));
        }

        [Test]
        public void MissingSourceDll_ReturnsUsageOrConfig()
        {
            // Source dir exists but has no shim DLL / template.
            var exitCode = new InstallShimCommand().Run(
                new[] { "--revit-version", "2024", "--source", _sourceDir }, _env);

            Assert.That(exitCode, Is.EqualTo(ExitCodes.UsageOrConfig));
            Assert.That(_err.ToString(), Does.Contain(InstallShimCommand.ShimDllName));
        }

        [Test]
        public void AddInIdCollision_ReturnsFailureWithOffendingPath()
        {
            WriteSourcePayload();
            Directory.CreateDirectory(AddinsDir);
            var offending = Path.Combine(AddinsDir, "SomeoneElse.addin");
            File.WriteAllText(
                offending,
                "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" +
                "<RevitAddIns>\n" +
                "  <AddIn Type=\"Application\">\n" +
                "    <Name>Someone Else</Name>\n" +
                "    <Assembly>Other.dll</Assembly>\n" +
                "    <FullClassName>Other.App</FullClassName>\n" +
                $"    <AddInId>{AddInId}</AddInId>\n" +
                "    <VendorId>OTHR</VendorId>\n" +
                "  </AddIn>\n" +
                "</RevitAddIns>\n");

            var exitCode = new InstallShimCommand().Run(
                new[] { "--revit-version", "2024", "--source", _sourceDir }, _env);

            Assert.That(exitCode, Is.EqualTo(ExitCodes.Failure));
            Assert.That(_err.ToString(), Does.Contain(offending));
            Assert.That(File.Exists(DeployedManifest), Is.False);
        }

        [Test]
        public void MissingRevitVersion_ReturnsUsageOrConfig()
        {
            var exitCode = new InstallShimCommand().Run(new[] { "--source", _sourceDir }, _env);

            Assert.That(exitCode, Is.EqualTo(ExitCodes.UsageOrConfig));
            Assert.That(_err.ToString(), Does.Contain("--revit-version"));
        }

        // ---- Default-core deployment (step 7) ----

        /// <summary>Writes a core payload (DLL + stamp sidecar + pdb) into <paramref name="dir"/>.</summary>
        private static void WriteCorePayload(string dir, string stamp)
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "RvtDevHarness.Core.dll"), "core-dll-bytes");
            File.WriteAllText(Path.Combine(dir, "RvtDevHarness.Core.stamp.json"), "{\"stamp\":\"" + stamp + "\"}");
            File.WriteAllText(Path.Combine(dir, "RvtDevHarness.Core.pdb"), "core-pdb-bytes");
        }

        [Test]
        public void Core_NextToShimSource_IsDeployedAtInstalledDefaultCorePath()
        {
            WriteSourcePayload();
            WriteCorePayload(_sourceDir, "stamp-beside-shim");

            var exitCode = new InstallShimCommand().Run(
                new[] { "--revit-version", "2024", "--source", _sourceDir }, _env);

            Assert.That(exitCode, Is.EqualTo(ExitCodes.Ok), _err.ToString());

            // The deployed path is exactly where the kernel's autoload looks for the installed default.
            var expected = CoreHostLogic.InstalledDefaultCorePath(_localAppDataRoot, "2024");
            Assert.That(expected, Is.EqualTo(Path.Combine(DeployedShimDir, "RvtDevHarness.Core.dll")));
            Assert.That(File.Exists(expected), Is.True, _out.ToString());
            Assert.That(File.ReadAllText(expected), Is.EqualTo("core-dll-bytes"));

            // Sidecar + pdb travel with it, and the stamp is reported.
            Assert.That(File.Exists(Path.Combine(DeployedShimDir, "RvtDevHarness.Core.stamp.json")), Is.True);
            Assert.That(File.Exists(Path.Combine(DeployedShimDir, "RvtDevHarness.Core.pdb")), Is.True);
            Assert.That(_out.ToString(), Does.Contain("Core: "));
            Assert.That(_out.ToString(), Does.Contain("stamp-beside-shim"));
        }

        [Test]
        public void Core_FromCoreSourceOption_IsDeployed()
        {
            WriteSourcePayload();
            var coreDir = Path.Combine(_tempDir, "corebin");
            WriteCorePayload(coreDir, "stamp-from-option");

            var exitCode = new InstallShimCommand().Run(
                new[] { "--revit-version", "2024", "--source", _sourceDir, "--core-source", coreDir }, _env);

            Assert.That(exitCode, Is.EqualTo(ExitCodes.Ok), _err.ToString());
            var deployedCore = CoreHostLogic.InstalledDefaultCorePath(_localAppDataRoot, "2024");
            Assert.That(File.Exists(deployedCore), Is.True, _out.ToString());
            Assert.That(File.Exists(Path.Combine(DeployedShimDir, "RvtDevHarness.Core.stamp.json")), Is.True);
            Assert.That(_out.ToString(), Does.Contain(Path.Combine(coreDir, "RvtDevHarness.Core.dll")));
            Assert.That(_out.ToString(), Does.Contain("stamp-from-option"));
        }

        [Test]
        public void Core_FromHotReloadConfigCoreEntry_IsDeployed_WithTokensExpanded()
        {
            WriteSourcePayload();
            // The harness repo's own case: a hotreload.json "core" entry, expanded for --revit-version.
            var coreBin = Path.Combine(_tempDir, "corebin", "Debug R24", "net48");
            WriteCorePayload(coreBin, "stamp-from-config");
            File.WriteAllText(
                Path.Combine(_tempDir, "hotreload.json"),
                "{\n" +
                "  \"version\": 1,\n" +
                "  \"revitVersion\": \"2024\",\n" +
                "  \"commands\": {},\n" +
                "  \"core\": {\n" +
                "    \"assemblyPath\": \"corebin/{configuration}/{tfm}/RvtDevHarness.Core.dll\",\n" +
                "    \"configuration\": \"Debug R{rv}\"\n" +
                "  }\n" +
                "}\n");

            var exitCode = new InstallShimCommand().Run(
                new[] { "--revit-version", "2024", "--source", _sourceDir }, _env);

            Assert.That(exitCode, Is.EqualTo(ExitCodes.Ok), _err.ToString());
            Assert.That(
                File.Exists(CoreHostLogic.InstalledDefaultCorePath(_localAppDataRoot, "2024")), Is.True,
                _out.ToString() + _err.ToString());
            Assert.That(_out.ToString(), Does.Contain("stamp-from-config"));
        }

        [Test]
        public void Core_Missing_WarnsButStillInstallsShim()
        {
            WriteSourcePayload(); // no core anywhere, and the temp working dir has no hotreload.json

            var exitCode = new InstallShimCommand().Run(
                new[] { "--revit-version", "2024", "--source", _sourceDir }, _env);

            Assert.That(exitCode, Is.EqualTo(ExitCodes.Ok), _err.ToString());
            Assert.That(File.Exists(DeployedShimDll), Is.True, "The shim install itself must still succeed.");
            Assert.That(File.Exists(DeployedManifest), Is.True);

            var warning = _err.ToString();
            Assert.That(warning, Does.Contain("No RvtDevHarness.Core.dll found (looked in: "));
            Assert.That(warning, Does.Contain("The shim will start with no core"));
            Assert.That(warning, Does.Contain("rvtharness reload-core after Revit starts."));
            Assert.That(
                File.Exists(CoreHostLogic.InstalledDefaultCorePath(_localAppDataRoot, "2024")), Is.False);
        }

        [Test]
        public void Core_NoCoreFlag_SkipsCoreEntirely()
        {
            WriteSourcePayload();
            WriteCorePayload(_sourceDir, "stamp-skipped");
            // The shim payload sweep copies *.dll/*.pdb wholesale, so assert on the stamp sidecar, which
            // only the core path ever deploys.
            var exitCode = new InstallShimCommand().Run(
                new[] { "--revit-version", "2024", "--source", _sourceDir, "--no-core" }, _env);

            Assert.That(exitCode, Is.EqualTo(ExitCodes.Ok), _err.ToString());
            Assert.That(File.Exists(Path.Combine(DeployedShimDir, "RvtDevHarness.Core.stamp.json")), Is.False);
            Assert.That(_out.ToString(), Does.Contain("--no-core"));
            Assert.That(_out.ToString(), Does.Not.Contain("(stamp "));
        }

        // ---- MCP-server hint ----

        [Test]
        public void McpHint_ServerNotDeployed_IsPrintedOnce()
        {
            WriteSourcePayload();

            Assert.That(
                new InstallShimCommand().Run(new[] { "--revit-version", "2024", "--source", _sourceDir }, _env),
                Is.EqualTo(ExitCodes.Ok), _err.ToString());

            Assert.That(_out.ToString(), Does.Contain(
                "MCP server not deployed; run `rvtharness install-mcp` to enable the ribbon 'MCP Server' button."));
        }

        [Test]
        public void McpHint_ServerAlreadyDeployed_IsSuppressed()
        {
            WriteSourcePayload();
            var mcpExe = InstallMcpCommand.DeployedExePath(_localAppDataRoot);
            Directory.CreateDirectory(Path.GetDirectoryName(mcpExe)!);
            File.WriteAllText(mcpExe, "apphost-bytes");

            Assert.That(
                new InstallShimCommand().Run(new[] { "--revit-version", "2024", "--source", _sourceDir }, _env),
                Is.EqualTo(ExitCodes.Ok), _err.ToString());

            Assert.That(_out.ToString(), Does.Not.Contain("install-mcp"));
        }

        // ---- Version-aware source-dir selection (SelectVersionedSourceDir) ----

        /// <summary>Creates &lt;binRoot&gt;/&lt;relative&gt;/RvtDevHarness.Shim.dll with a chosen write time.</summary>
        private string MakeShimDir(string binRoot, string relative, DateTime writeUtc)
        {
            var dir = Path.Combine(binRoot, relative);
            Directory.CreateDirectory(dir);
            var dll = Path.Combine(dir, InstallShimCommand.ShimDllName);
            File.WriteAllText(dll, "shim");
            File.SetLastWriteTimeUtc(dll, writeUtc);
            return dir;
        }

        [Test]
        public void SelectSource_R24Only_2024_AcceptsLegacyDebugNet48()
        {
            var binRoot = Path.Combine(_tempDir, "bin");
            var legacy = MakeShimDir(binRoot, Path.Combine("Debug", "net48"), DateTime.UtcNow);

            var result = InstallShimCommand.SelectVersionedSourceDir(binRoot, "2024", out var detail);

            Assert.That(result, Is.EqualTo(legacy), detail);
        }

        [Test]
        public void SelectSource_MixedTree_2025_PicksR25Dir_DespiteBeingOlder()
        {
            var binRoot = Path.Combine(_tempDir, "bin");
            // Legacy net48 build is the NEWEST file, but it is the wrong TFM for 2025.
            MakeShimDir(binRoot, Path.Combine("Debug", "net48"), DateTime.UtcNow);
            var r25 = MakeShimDir(binRoot, Path.Combine("Debug R25", "net8.0-windows"), DateTime.UtcNow.AddHours(-5));

            var result = InstallShimCommand.SelectVersionedSourceDir(binRoot, "2025", out var detail);

            Assert.That(result, Is.EqualTo(r25), detail);
        }

        [Test]
        public void SelectSource_2025_RejectsLegacyLayout_NoSurvivor_NamesBuildCommand()
        {
            var binRoot = Path.Combine(_tempDir, "bin");
            // Only a legacy Debug/net48 tree exists — never valid for Revit 2025.
            MakeShimDir(binRoot, Path.Combine("Debug", "net48"), DateTime.UtcNow);

            var result = InstallShimCommand.SelectVersionedSourceDir(binRoot, "2025", out var detail);

            Assert.That(result, Is.Null);
            Assert.That(detail, Does.Contain("-c \"Debug R25\""));
        }

        [Test]
        public void SelectSource_2024_AcceptsVersionedDebugR24()
        {
            var binRoot = Path.Combine(_tempDir, "bin");
            var r24 = MakeShimDir(binRoot, Path.Combine("Debug R24", "net48"), DateTime.UtcNow);

            var result = InstallShimCommand.SelectVersionedSourceDir(binRoot, "2024", out var detail);

            Assert.That(result, Is.EqualTo(r24), detail);
        }

        [Test]
        public void SelectSource_2023_OnlyLegacyDebugNet48_RefusedWithR23Hint()
        {
            var binRoot = Path.Combine(_tempDir, "bin");
            // Plain Debug builds the shim against the 2024 API (csproj fallback year): never valid for 2023.
            MakeShimDir(binRoot, Path.Combine("Debug", "net48"), DateTime.UtcNow);

            var result = InstallShimCommand.SelectVersionedSourceDir(binRoot, "2023", out var detail);

            Assert.That(result, Is.Null);
            Assert.That(detail, Does.Contain("-c \"Debug R23\""));
        }

        [Test]
        public void SelectSource_2022_OnlyLegacyDebugNet48_Refused()
        {
            var binRoot = Path.Combine(_tempDir, "bin");
            // 2022 is a supported year (net48), but plain Debug is the 2024-API build: refused for every year but 2024.
            MakeShimDir(binRoot, Path.Combine("Debug", "net48"), DateTime.UtcNow);

            var result = InstallShimCommand.SelectVersionedSourceDir(binRoot, "2022", out var detail);

            Assert.That(result, Is.Null);
            Assert.That(detail, Does.Contain("-c \"Debug R22\""));
        }

        [Test]
        public void SelectSource_2026_PlainDebugNet8_Refused()
        {
            var binRoot = Path.Combine(_tempDir, "bin");
            // `-c Debug -p:RevitVersion=2025` yields Debug\net8.0-windows; it must not be taken for 2026.
            MakeShimDir(binRoot, Path.Combine("Debug", "net8.0-windows"), DateTime.UtcNow);

            var result = InstallShimCommand.SelectVersionedSourceDir(binRoot, "2026", out var detail);

            Assert.That(result, Is.Null);
            Assert.That(detail, Does.Contain("-c \"Debug R26\""));
        }

        [Test]
        public void SelectSource_2023_AcceptsVersionedDebugR23()
        {
            var binRoot = Path.Combine(_tempDir, "bin");
            var r23 = MakeShimDir(binRoot, Path.Combine("Debug R23", "net48"), DateTime.UtcNow);

            var result = InstallShimCommand.SelectVersionedSourceDir(binRoot, "2023", out var detail);

            Assert.That(result, Is.EqualTo(r23), detail);
        }

        [Test]
        public void SelectSource_2026_PicksDebugR26Net8()
        {
            var binRoot = Path.Combine(_tempDir, "bin");
            // A newer R25 net8 build must not be chosen for 2026.
            MakeShimDir(binRoot, Path.Combine("Debug R25", "net8.0-windows"), DateTime.UtcNow);
            var r26 = MakeShimDir(binRoot, Path.Combine("Debug R26", "net8.0-windows"), DateTime.UtcNow.AddHours(-5));

            var result = InstallShimCommand.SelectVersionedSourceDir(binRoot, "2026", out var detail);

            Assert.That(result, Is.EqualTo(r26), detail);
        }

        [Test]
        public void SelectSource_2027_PicksNet10_NotNet8()
        {
            var binRoot = Path.Combine(_tempDir, "bin");
            MakeShimDir(binRoot, Path.Combine("Debug R27", "net8.0-windows"), DateTime.UtcNow);

            var wrongTfm = InstallShimCommand.SelectVersionedSourceDir(binRoot, "2027", out var wrongDetail);

            Assert.That(wrongTfm, Is.Null);
            Assert.That(wrongDetail, Does.Contain("-c \"Debug R27\""));

            var r27 = MakeShimDir(binRoot, Path.Combine("Debug R27", "net10.0-windows"), DateTime.UtcNow.AddHours(-5));

            var result = InstallShimCommand.SelectVersionedSourceDir(binRoot, "2027", out var detail);

            Assert.That(result, Is.EqualTo(r27), detail);
        }

        [Test]
        public void SelectSource_NonYearVersion_ReturnsNullWithHint()
        {
            var binRoot = Path.Combine(_tempDir, "bin");
            Directory.CreateDirectory(binRoot);

            var result = InstallShimCommand.SelectVersionedSourceDir(binRoot, "nope", out var detail);

            Assert.That(result, Is.Null);
            Assert.That(detail, Does.Contain("supported Revit year"));
        }

        // ---- Repo-root lookup for a CLI published outside the repo (FindSourceRepoRoot) ----

        /// <summary>Creates &lt;_tempDir&gt;/&lt;name&gt; holding RvtDevHarness.sln plus a nested subfolder.</summary>
        private (string Root, string Nested) MakeRepo(string name)
        {
            var root = Path.Combine(_tempDir, name);
            var nested = Path.Combine(root, "src", "deep");
            Directory.CreateDirectory(nested);
            File.WriteAllText(Path.Combine(root, "RvtDevHarness.sln"), string.Empty);
            return (root, nested);
        }

        [Test]
        public void FindSourceRepoRoot_CliOutsideRepo_FallsBackToWorkingDirectory()
        {
            var repo = MakeRepo("repo");
            var publishedCli = Path.Combine(_tempDir, "localappdata", "RvtDevHarness", "cli");
            Directory.CreateDirectory(publishedCli);

            var result = InstallShimCommand.FindSourceRepoRoot(publishedCli, repo.Nested);

            Assert.That(result, Is.EqualTo(repo.Root));
        }

        [Test]
        public void FindSourceRepoRoot_CliInsideRepo_WinsOverWorkingDirectory()
        {
            var cliRepo = MakeRepo("cli-repo");
            var otherRepo = MakeRepo("other-repo");

            var result = InstallShimCommand.FindSourceRepoRoot(cliRepo.Nested, otherRepo.Nested);

            Assert.That(result, Is.EqualTo(cliRepo.Root));
        }

        [Test]
        public void FindSourceRepoRoot_NeitherInsideRepo_ReturnsNull()
        {
            var publishedCli = Path.Combine(_tempDir, "cli");
            var elsewhere = Path.Combine(_tempDir, "elsewhere");
            Directory.CreateDirectory(publishedCli);
            Directory.CreateDirectory(elsewhere);

            var result = InstallShimCommand.FindSourceRepoRoot(publishedCli, elsewhere);

            Assert.That(result, Is.Null);
        }
    }
}
