using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;
using RvtDevHarness.Protocol;
using RvtDevHarness.Shim;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// The ribbon's "Startup Settings" button: the defaults template, create-if-missing (never overwrite), the
    /// shared path rule, the Notepad start info, and source pins that keep the button away from every rail, the
    /// startup seal, the startup openers and the MCP launcher (a click must change nothing in the running session).
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class StartupSettingsEditorTests
    {
        private string _root = string.Empty;
        private string _system = string.Empty;
        private List<string> _errors = new List<string>();
        private List<string> _infos = new List<string>();
        private List<ProcessStartInfo> _started = new List<ProcessStartInfo>();

        private Action<string, Exception?> Error => (message, _) => _errors.Add(message);

        private Action<string> Info => message => _infos.Add(message);

        private Func<ProcessStartInfo, bool> Starter(bool result) => psi =>
        {
            _started.Add(psi);
            return result;
        };

        private string ConfigPath => Path.Combine(_root, "RvtDevHarness", "startup.json");

        [SetUp]
        public void SetUp()
        {
            var baseDir = Path.Combine(Path.GetTempPath(), "RvtDevHarnessTests", Guid.NewGuid().ToString("N"));
            _root = Path.Combine(baseDir, "LocalAppData");
            _system = Path.Combine(baseDir, "System32");
            Directory.CreateDirectory(_root); // deliberately WITHOUT the RvtDevHarness folder
            Directory.CreateDirectory(_system);
            File.WriteAllText(Path.Combine(_system, "notepad.exe"), "fake");
            _errors = new List<string>();
            _infos = new List<string>();
            _started = new List<ProcessStartInfo>();
        }

        [TearDown]
        public void TearDown()
        {
            StartupJunction.RemoveAll();
            var baseDir = Path.GetDirectoryName(_root);
            if (!string.IsNullOrEmpty(baseDir) && Directory.Exists(baseDir))
            {
                Directory.Delete(baseDir, recursive: true);
            }
        }

        // ---- the template ----

        [Test]
        public void DefaultFileText_IsExactlyTheThreeDefaults_PrettyPrinted()
        {
            Assert.That(HarnessStartupConfig.DefaultFileText, Is.EqualTo(
                "{\r\n  \"transactionGateOpen\": false,\r\n  \"saveSyncGuardActive\": true,\r\n  \"mcpAutoStart\": false\r\n}\r\n"));

            var raw = JsonCodec.Parse(HarnessStartupConfig.DefaultFileText) as Dictionary<string, object?>;
            Assert.That(raw, Is.Not.Null);
            Assert.That(raw!.Keys, Is.EquivalentTo(new[] { "transactionGateOpen", "saveSyncGuardActive", "mcpAutoStart" }));
        }

        [Test]
        public void DefaultFileText_LoadsBackToExactlyTheDefaults()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
            File.WriteAllText(ConfigPath, HarnessStartupConfig.DefaultFileText, new UTF8Encoding(false));
            var messages = new List<string>();

            var config = HarnessStartupConfig.Load(_root, (m, _) => messages.Add(m));

            Assert.That(messages, Is.Empty, "a clean file: no ERROR, no WARN");
            Assert.That(config.TransactionGateOpen, Is.False);
            Assert.That(config.SaveSyncGuardActive, Is.True);
            Assert.That(config.McpAutoStart, Is.False);
            Assert.That(config.IsDefault, Is.True);
            Assert.That(config.DescribeNonDefault(), Is.Empty);
        }

        [Test]
        public void CreatedFile_LoadsBackToExactlyTheDefaults()
        {
            Assert.That(HarnessStartupConfig.TryCreateDefaultFile(ConfigPath, Error), Is.EqualTo(HarnessStartupConfig.DefaultFileOutcome.Created));
            var messages = new List<string>();

            var config = HarnessStartupConfig.Load(_root, (m, _) => messages.Add(m));

            Assert.That(messages, Is.Empty);
            Assert.That(config.IsDefault, Is.True);
        }

        // ---- create-if-missing ----

        [Test]
        public void TryCreateDefaultFile_Missing_CreatesTheFolderAndTheExactTemplate_WithoutABom()
        {
            var outcome = HarnessStartupConfig.TryCreateDefaultFile(ConfigPath, Error);

            Assert.That(outcome, Is.EqualTo(HarnessStartupConfig.DefaultFileOutcome.Created));
            Assert.That(_errors, Is.Empty);
            Assert.That(File.ReadAllBytes(ConfigPath), Is.EqualTo(new UTF8Encoding(false).GetBytes(HarnessStartupConfig.DefaultFileText)));
        }

        [TestCase("{ \"transactionGateOpen\": true }", TestName = "TryCreateDefaultFile_NeverOverwrites_APermissiveFile")]
        [TestCase("not json at all", TestName = "TryCreateDefaultFile_NeverOverwrites_AnInvalidFile")]
        [TestCase("", TestName = "TryCreateDefaultFile_NeverOverwrites_AnEmptyFile")]
        public void TryCreateDefaultFile_NeverOverwritesExistingContent(string existing)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
            File.WriteAllText(ConfigPath, existing, new UTF8Encoding(false));
            var before = File.ReadAllBytes(ConfigPath);
            var stamp = File.GetLastWriteTimeUtc(ConfigPath);

            var outcome = HarnessStartupConfig.TryCreateDefaultFile(ConfigPath, Error);

            Assert.That(outcome, Is.EqualTo(HarnessStartupConfig.DefaultFileOutcome.AlreadyExists));
            Assert.That(_errors, Is.Empty);
            Assert.That(File.ReadAllBytes(ConfigPath), Is.EqualTo(before), "content untouched");
            Assert.That(File.GetLastWriteTimeUtc(ConfigPath), Is.EqualTo(stamp), "not even rewritten");
        }

        [Test]
        public void TryCreateDefaultFile_ExistingFileLockedForWrite_IsNotOverwritten()
        {
            // Open with FileShare.Read only: a writer that tried to truncate would fail; CreateNew must report
            // AlreadyExists without touching it.
            Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
            File.WriteAllText(ConfigPath, "{ \"mcpAutoStart\": true }", new UTF8Encoding(false));
            using (new FileStream(ConfigPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Assert.That(HarnessStartupConfig.TryCreateDefaultFile(ConfigPath, Error), Is.EqualTo(HarnessStartupConfig.DefaultFileOutcome.AlreadyExists));
            }

            Assert.That(File.ReadAllText(ConfigPath), Is.EqualTo("{ \"mcpAutoStart\": true }"));
        }

        [Test]
        public void TryCreateDefaultFile_ADirectoryAtThePath_FailsAndLogs()
        {
            Directory.CreateDirectory(ConfigPath);

            var outcome = HarnessStartupConfig.TryCreateDefaultFile(ConfigPath, Error);

            Assert.That(outcome, Is.EqualTo(HarnessStartupConfig.DefaultFileOutcome.Failed));
            Assert.That(_errors, Has.Count.EqualTo(1));
            Assert.That(_errors[0], Does.Contain("is a directory"));
            Assert.That(Directory.Exists(ConfigPath), Is.True, "left alone");
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("   ")]
        [TestCase("RvtDevHarness\\startup.json")]
        public void TryCreateDefaultFile_AnEmptyOrRelativePath_IsRefused_AndCreatesNothing(string? path)
        {
            var cwdProbe = path == null ? null : Path.Combine(Environment.CurrentDirectory, path.Trim());
            var existedBefore = cwdProbe != null && cwdProbe.Length > Environment.CurrentDirectory.Length && File.Exists(cwdProbe);

            var outcome = HarnessStartupConfig.TryCreateDefaultFile(path, Error);

            Assert.That(outcome, Is.EqualTo(HarnessStartupConfig.DefaultFileOutcome.Failed));
            Assert.That(_errors, Has.Count.EqualTo(1));
            Assert.That(_errors[0], Does.Contain("empty or not absolute"));
            if (cwdProbe != null && cwdProbe.Length > Environment.CurrentDirectory.Length)
            {
                Assert.That(File.Exists(cwdProbe), Is.EqualTo(existedBefore), "nothing was created relative to the current directory");
            }
        }

        // ---- reparse points: refused, nothing created, Notepad never started ----

        [Test]
        public void TryCreateDefaultFile_AJunctionAtThePath_IsRefused()
        {
            var target = Path.Combine(_root, "junction-target");
            Directory.CreateDirectory(target);
            Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
            StartupJunction.Create(ConfigPath, target);

            var outcome = HarnessStartupConfig.TryCreateDefaultFile(ConfigPath, Error);

            Assert.That(outcome, Is.EqualTo(HarnessStartupConfig.DefaultFileOutcome.Failed));
            Assert.That(_errors, Has.Count.EqualTo(1));
            Assert.That(_errors[0], Does.Contain("is a reparse point (symbolic link or junction), not a plain file; nothing was created."));
            Assert.That(Directory.GetFileSystemEntries(target), Is.Empty, "nothing written through the junction");
        }

        [Test]
        public void Open_AJunctionAtThePath_StartsNothing()
        {
            var target = Path.Combine(_root, "junction-target");
            Directory.CreateDirectory(target);
            Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
            StartupJunction.Create(ConfigPath, target);

            Assert.That(StartupSettingsEditor.Open(_root, _system, Starter(true), Info, Error), Is.False);
            Assert.That(_started, Is.Empty);
            Assert.That(_infos, Is.Empty);
        }

        [TestCase(true, TestName = "TryCreateDefaultFile_AFileSymlink_IsRefused_AndNeverOpened")]
        [TestCase(false, TestName = "TryCreateDefaultFile_ADanglingFileSymlink_IsRefused_AndCreatesNoTarget")]
        public void TryCreateDefaultFile_AFileSymlinkAtThePath_IsRefused(bool targetExists)
        {
            var target = Path.Combine(_root, "elsewhere.json");
            if (targetExists)
            {
                File.WriteAllText(target, "{ \"transactionGateOpen\": true }", new UTF8Encoding(false));
            }

            Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
            try
            {
                File.CreateSymbolicLink(ConfigPath, target);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException || ex is IOException || ex is PlatformNotSupportedException)
            {
                Assert.Ignore("Cannot create a symbolic link without privilege on this machine (" + ex.GetType().Name + ").");
            }

            Assert.That(StartupSettingsEditor.Open(_root, _system, Starter(true), Info, Error), Is.False);
            Assert.That(_started, Is.Empty);
            Assert.That(_errors[0], Does.Contain("is a reparse point"));
            Assert.That(File.Exists(target), Is.EqualTo(targetExists), "a dangling link's target is never created");
        }

        // ---- the shared path rule ----

        [TestCase(null)]
        [TestCase("")]
        [TestCase("   ")]
        [TestCase("relative\\LocalAppData")]
        public void TryResolveConfigPath_AnEmptyOrRelativeRoot_IsRefused(string? root)
        {
            Assert.That(HarnessStartupConfig.TryResolveConfigPath(root, out var path, out var problem), Is.False);
            Assert.That(path, Is.Empty);
            Assert.That(problem, Is.EqualTo("%LOCALAPPDATA% is empty or not an absolute path"));
        }

        [Test]
        public void TryResolveConfigPath_AnAbsoluteRoot_IsTheSameFileLoadReads()
        {
            Assert.That(HarnessStartupConfig.TryResolveConfigPath(_root, out var path, out var problem), Is.True);
            Assert.That(problem, Is.Empty);
            Assert.That(path, Is.EqualTo(ConfigPath));
            Assert.That(HarnessStartupConfig.Load(_root, (_, _) => { }).ConfigPath, Is.EqualTo(path));
        }

        // ---- the whole click ----

        [Test]
        public void Open_ARelativeRoot_IsRefused_CreatesNothing_AndStartsNothing()
        {
            var opened = StartupSettingsEditor.Open("relative\\LocalAppData", _system, Starter(true), Info, Error);

            Assert.That(opened, Is.False);
            Assert.That(_started, Is.Empty);
            Assert.That(_infos, Is.Empty);
            Assert.That(_errors, Has.Count.EqualTo(1));
            Assert.That(_errors[0], Is.EqualTo(
                "EditStartupSettings: %LOCALAPPDATA% is empty or not an absolute path, so startup.json was neither created nor opened."));
        }

        [Test]
        public void Open_MissingFile_CreatesTheDefaults_ThenStartsSystemNotepadWithTheQuotedPath()
        {
            var opened = StartupSettingsEditor.Open(_root, _system, Starter(true), Info, Error);

            Assert.That(opened, Is.True);
            Assert.That(_errors, Is.Empty);
            Assert.That(File.ReadAllText(ConfigPath), Is.EqualTo(HarnessStartupConfig.DefaultFileText));
            Assert.That(_started, Has.Count.EqualTo(1));
            Assert.That(_started[0].FileName, Is.EqualTo(Path.Combine(_system, "notepad.exe")));
            Assert.That(_started[0].Arguments, Is.EqualTo("\"" + ConfigPath + "\""));
            Assert.That(_started[0].UseShellExecute, Is.False);
            Assert.That(_infos, Is.EqualTo(new[]
            {
                "EditStartupSettings: created '" + ConfigPath + "' with the defaults (gate closed, save/sync guard on, MCP off).",
                "EditStartupSettings: opened '" + ConfigPath + "' in Notepad (not waited for). Edits apply at the NEXT Revit start only; " +
                "the current gate, save/sync guard and MCP server are unchanged.",
            }));
        }

        [Test]
        public void Open_ExistingFile_IsOpenedUnchanged()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
            File.WriteAllText(ConfigPath, "{ \"transactionGateOpen\": true }", new UTF8Encoding(false));

            var opened = StartupSettingsEditor.Open(_root, _system, Starter(true), Info, Error);

            Assert.That(opened, Is.True);
            Assert.That(File.ReadAllText(ConfigPath), Is.EqualTo("{ \"transactionGateOpen\": true }"));
            Assert.That(_infos[0], Is.EqualTo("EditStartupSettings: '" + ConfigPath + "' already exists; opening it unchanged."));
            Assert.That(_started, Has.Count.EqualTo(1));
        }

        [Test]
        public void Open_NoNotepadInTheSystemDirectory_StartsNothing_AndLogs()
        {
            File.Delete(Path.Combine(_system, "notepad.exe"));

            var opened = StartupSettingsEditor.Open(_root, _system, Starter(true), Info, Error);

            Assert.That(opened, Is.False);
            Assert.That(_started, Is.Empty);
            Assert.That(_errors, Has.Count.EqualTo(1));
            Assert.That(_errors[0], Does.Contain("does not exist; Notepad was not started."));
        }

        [Test]
        public void Open_ADirectoryAtThePath_StartsNothing()
        {
            Directory.CreateDirectory(ConfigPath);

            var opened = StartupSettingsEditor.Open(_root, _system, Starter(true), Info, Error);

            Assert.That(opened, Is.False);
            Assert.That(_started, Is.Empty);
            Assert.That(_errors, Has.Count.EqualTo(2), "the create failure, then why Notepad was not started");
        }

        [Test]
        public void Open_StarterReturnsFalse_OrThrows_IsLogged_AndNeverThrows()
        {
            Assert.That(StartupSettingsEditor.Open(_root, _system, Starter(false), Info, Error), Is.False);
            Assert.That(_errors.Last(), Does.Contain("Notepad did not start"));

            _errors.Clear();
            Assert.That(StartupSettingsEditor.Open(_root, _system, _ => throw new InvalidOperationException("boom"), Info, Error), Is.False);
            Assert.That(_errors.Last(), Does.Contain("unexpected failure"));
        }

        [Test]
        public void Open_ThrowingLogSinks_NeverThrow()
        {
            Assert.DoesNotThrow(() => StartupSettingsEditor.Open(
                _root, _system, Starter(true), _ => throw new Exception("info"), (_, _) => throw new Exception("error")));
            Assert.DoesNotThrow(() => StartupSettingsEditor.Open(
                "relative", _system, Starter(true), _ => throw new Exception("info"), (_, _) => throw new Exception("error")));
        }

        [Test]
        public void Open_ChangesNoRailAndNoSeal()
        {
            var gateOpen = TransactionGate.IsOpen;
            var epoch = TransactionGate.Epoch;
            var guard = SaveSyncGuardState.IsActive;
            var seal = StartupRailSeal.IsSealed;

            StartupSettingsEditor.Open(_root, _system, Starter(true), Info, Error);

            Assert.That(TransactionGate.IsOpen, Is.EqualTo(gateOpen));
            Assert.That(TransactionGate.Epoch, Is.EqualTo(epoch));
            Assert.That(SaveSyncGuardState.IsActive, Is.EqualTo(guard));
            Assert.That(StartupRailSeal.IsSealed, Is.EqualTo(seal));
        }

        // ---- the Notepad start info ----

        [TestCase("C:\\Users\\x\"y\\startup.json", TestName = "TryBuildStartInfo_RefusesAQuote")]
        [TestCase("C:\\Users\\x\ny\\startup.json", TestName = "TryBuildStartInfo_RefusesANewline")]
        [TestCase("C:\\Users\\x\\", TestName = "TryBuildStartInfo_RefusesATrailingBackslash")]
        [TestCase("Users\\x\\startup.json", TestName = "TryBuildStartInfo_RefusesARelativePath")]
        [TestCase("", TestName = "TryBuildStartInfo_RefusesAnEmptyPath")]
        public void TryBuildStartInfo_RefusesAnUnquotablePath(string path)
        {
            Assert.That(StartupSettingsEditor.TryBuildStartInfo(_system, path, out var psi, out var refusal), Is.False);
            Assert.That(psi, Is.Null);
            Assert.That(refusal, Does.Contain("Notepad was not started"));
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("System32")]
        public void TryBuildStartInfo_RefusesAnEmptyOrRelativeSystemDirectory(string? system)
        {
            Assert.That(StartupSettingsEditor.TryBuildStartInfo(system, ConfigPath, out var psi, out var refusal), Is.False);
            Assert.That(psi, Is.Null);
            Assert.That(refusal, Does.Contain("system directory is empty or not an absolute path"));
        }

        // ---- the ribbon button ----

        [Test]
        public void Button_LabelAndToolTip_AreExact()
        {
            Assert.That(RibbonIndicator.EditStartupSettingsLabel, Is.EqualTo("Startup\nSettings"));
            Assert.That(RibbonIndicator.EditStartupSettingsToolTip, Is.EqualTo(
                "Opens %LOCALAPPDATA%\\RvtDevHarness\\startup.json in Notepad (creates it with the defaults if missing). " +
                "Changes apply at the NEXT Revit start only; this button never changes the current gate, save/sync guard or MCP server. " +
                "Starting with the gate open or Save/Sync allowed also needs a click on Approve Startup after you save the file."));
        }

        private static string TryBuildRibbonBody()
        {
            var code = ShimCode.Read("ShimApp.cs");
            var start = Regex.Match(code, @"private\s+static\s+void\s+TryBuildRibbon\s*\(");
            var end = Regex.Match(code, @"private\s+static\s+PushButton\?\s+AddButton\s*\(");
            Assert.That(start.Success && end.Success && end.Index > start.Index, Is.True, "TryBuildRibbon and AddButton found");
            return code.Substring(start.Index, end.Index - start.Index);
        }

        [Test]
        public void Ribbon_RegistersTheButtonOnce_AfterTheMcpButton_WithItsToolTip()
        {
            var body = TryBuildRibbonBody();
            var registration = Regex.Matches(body,
                @"AddButton\(\s*panel\s*,\s*shimPath\s*,\s*""RvtDevHarnessStartupSettings""\s*,\s*RibbonIndicator\.EditStartupSettingsLabel\s*,\s*""RvtDevHarness\.Shim\.EditStartupSettingsCommand""\s*\)");
            Assert.That(registration.Count, Is.EqualTo(1));

            var mcp = body.IndexOf("RibbonState.McpButton = AddButton(", StringComparison.Ordinal);
            var accept = body.IndexOf("RibbonState.AcceptButton = AddButton(", StringComparison.Ordinal);
            Assert.That(mcp, Is.GreaterThan(0));
            Assert.That(registration[0].Index, Is.GreaterThan(mcp).And.LessThan(accept), "next to the MCP button, before the preview fallbacks");

            Assert.That(Regex.Matches(body, @"startupSettingsButton\.ToolTip\s*=\s*RibbonIndicator\.EditStartupSettingsToolTip\s*;").Count, Is.EqualTo(1));
            Assert.That(Regex.Matches(ShimCode.Read("ShimApp.cs"), @"EditStartupSettingsCommand").Count, Is.EqualTo(1), "registered once, nowhere else in ShimApp");
        }

        [Test]
        public void Ribbon_ClassNameString_MatchesTheCommandsNamespaceAndClass()
        {
            var code = ShimCode.Read("EditStartupSettingsCommand.cs");
            Assert.That(code, Does.Match(@"namespace\s+RvtDevHarness\.Shim\b"));
            Assert.That(code, Does.Match(@"\[Transaction\(TransactionMode\.Manual\)\]\s*public\s+class\s+EditStartupSettingsCommand\s*:\s*IExternalCommand\b"));
        }

        // ---- isolation from the rails (source pins, comments stripped) ----

        private static readonly string[] ForbiddenInTheEditor =
        {
            @"\bTransactionGate\b", @"\bSaveSyncGuard\w*", @"\bStartupRailSeal\b", @"\bMcpServerLauncher\b", @"\bMcpServerState\b",
            @"\bOpenAtStartup\b", @"\bAllowAtStartup\b", @"\bTryLiftAtStartup\b", @"\bApplyStartupToolTips\b", @"\bRailSnapshot\b",
            @"\bRibbonState\b", @"\bHumanCommandContext\b", @"\bPostCommand\b", @"\bLoad\s*\(", @"\bDefaults\s*\(",
            @"\bDescribeNonDefault\b", @"\bWaitForExit\b", @"\bKill\s*\(", @"\bTaskDialog\b", @"\bMessageBox\b",
        };

        [Test]
        public void EditorFiles_NameNoRailSealOpenerOrLauncher_AndNeverLoadTheFile(
            [Values("EditStartupSettingsCommand.cs", "StartupSettingsEditor.cs")] string file)
        {
            var code = ShimCode.Read(file);
            foreach (var pattern in ForbiddenInTheEditor)
            {
                Assert.That(Regex.Matches(code, pattern).Count, Is.EqualTo(0), file + " must not match " + pattern);
            }
        }

        [Test]
        public void Command_IsOneCallIntoTheEditor_WithTheSameLocalAppDataSourceAsStartup()
        {
            var code = ShimCode.Read("EditStartupSettingsCommand.cs");
            Assert.That(Regex.Matches(code, @"StartupSettingsEditor\.Open\(").Count, Is.EqualTo(1));
            Assert.That(code, Does.Contain("Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)"));
            Assert.That(ShimCode.Read("ShimApp.cs"), Does.Contain("Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)"),
                "the startup loader's source, so both resolve the same file");
            Assert.That(code, Does.Contain("Environment.SystemDirectory"));
            Assert.That(code, Does.Contain("StartupSettingsEditor.StartAndForget"));
        }

        [Test]
        public void TheEditorAndTheCreator_HaveExactlyTheExpectedCallers_ShimWide()
        {
            var callers = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (var file in ShimCode.AllShimFiles())
            {
                var code = ShimCode.Read(file);
                var open = Regex.Matches(code, @"\bStartupSettingsEditor\s*\.\s*Open\b").Count;
                var create = Regex.Matches(code, @"\bTryCreateDefaultFile\s*\(").Count;
                var load = Regex.Matches(code, @"\bHarnessStartupConfig\s*\.\s*Load\s*\(").Count;
                if (open + create + load > 0)
                {
                    callers[file] = "open=" + open + ";create=" + create + ";load=" + load;
                }
            }

            Assert.That(callers, Is.EqualTo(new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["EditStartupSettingsCommand.cs"] = "open=1;create=0;load=0",
                ["HarnessStartupConfig.cs"] = "open=0;create=1;load=0", // the declaration
                ["ShimApp.cs"] = "open=0;create=0;load=1",              // the ONE startup apply
                ["StartupApproval.cs"] = "open=0;create=0;load=1",       // the shutdown stale-approval check
                ["StartupApprovalPrompt.cs"] = "open=0;create=0;load=1", // an Approve click re-reads what it approves
                ["StartupSettingsEditor.cs"] = "open=0;create=1;load=0",
            }));
        }
    }

    /// <summary>
    /// Creates a directory junction (no privilege needed, unlike a symbolic link) with <c>mklink /J</c>, the same
    /// way <c>RepoPolicyTests</c> does. Ignores the calling test if the junction could not be made.
    /// </summary>
    internal static class StartupJunction
    {
        private static readonly List<string> Links = new List<string>();

        /// <summary>Removes every junction made by <see cref="Create"/> (the link only, never its target). For TearDown.</summary>
        internal static void RemoveAll()
        {
            foreach (var link in Links)
            {
                try
                {
                    if (Directory.Exists(link))
                    {
                        Directory.Delete(link, recursive: false);
                    }
                }
                catch
                {
                    // Best effort: the temp root's recursive delete follows.
                }
            }

            Links.Clear();
        }

        internal static void Create(string link, string target)
        {
            Links.Add(link);
            var psi = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                Arguments = "/c mklink /J \"" + link + "\" \"" + target + "\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using (var process = Process.Start(psi))
            {
                process!.StandardOutput.ReadToEnd();
                process.StandardError.ReadToEnd();
                process.WaitForExit(15000);
            }

            if (!Directory.Exists(link) || (File.GetAttributes(link) & FileAttributes.ReparsePoint) == 0)
            {
                Assert.Ignore("Could not create a directory junction at '" + link + "'.");
            }
        }
    }
}
