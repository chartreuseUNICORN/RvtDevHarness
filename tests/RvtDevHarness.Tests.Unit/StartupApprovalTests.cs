using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;
using RvtDevHarness.Shim;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// The human's approval of one exact startup.json: what the startup apply honours, what OK on the
    /// Startup Settings form saves and approves, and that a run cannot leave an approval behind.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class StartupApprovalTests
    {
        private const string Open = "{ \"transactionGateOpen\": true }";
        private const string OpenAndLifted = "{ \"transactionGateOpen\": true, \"saveSyncGuardActive\": false, \"mcpAutoStart\": true }";

        private string _root = string.Empty;
        private readonly List<string> _log = new List<string>();

        private string Folder => Path.Combine(_root, "RvtDevHarness");
        private string RecordPath => Path.Combine(Folder, "startup.approved");

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "rvth-approval-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Folder);
            _log.Clear();
            StartupApprovalRail.ResetForTests();
            StartupApprovalRail.RootSource = () => _root;
            StartupApprovalRail.ErrorLog = _log.Add;
        }

        [TearDown]
        public void TearDown()
        {
            StartupApprovalRail.ResetForTests();
            if (File.Exists(RecordPath)) { File.SetAttributes(RecordPath, FileAttributes.Normal); }
            Directory.Delete(_root, recursive: true);
        }

        private void Log(string line, Exception? ex) => _log.Add(line);

        private string ConfigPath => Path.Combine(Folder, "startup.json");

        private void WriteConfig(string json) => File.WriteAllText(ConfigPath, json);

        private HarnessStartupConfig Requested() => HarnessStartupConfig.Load(_root, Log);

        private HarnessStartupConfig StartRevit() => StartupApproval.Apply(Requested(), _root, Log);

        private StartupSettingsForm OpenForm() => StartupSettingsForm.Open(_root, Log);

        /// <summary>OK on the form with these values; returns the problem shown to the human ("" = saved).</summary>
        private string PressOk(bool gateOpen = false, bool guardActive = true, bool mcp = false) =>
            StartupSettingsForm.Save(_root, gateOpen, guardActive, mcp, _log.Add, Log);

        private static string Sha(string text)
        {
            using var sha = SHA256.Create();
            return string.Concat(sha.ComputeHash(new UTF8Encoding(false).GetBytes(text)).Select(b => b.ToString("x2")));
        }

        private static void AssertRailsDefault(HarnessStartupConfig config)
        {
            Assert.That(config.TransactionGateOpen, Is.False);
            Assert.That(config.SaveSyncGuardActive, Is.True);
        }

        // ---- startup ----

        [TestCase(Open)]
        [TestCase("{ \"saveSyncGuardActive\": false }")]
        [TestCase(OpenAndLifted)]
        public void Apply_Unapproved_StartsBothRailsAtDefaults_AndLogsSecurity(string json)
        {
            WriteConfig(json);

            AssertRailsDefault(StartRevit());
            Assert.That(_log.Count(l => l.StartsWith("SECURITY:", StringComparison.Ordinal) && l.Contains("has not been approved")), Is.EqualTo(1));
        }

        [Test]
        public void Apply_McpAutoStart_NeedsNoApproval()
        {
            WriteConfig("{ \"mcpAutoStart\": true }");
            Assert.That(StartRevit().McpAutoStart, Is.True);
            Assert.That(_log, Is.Empty);

            WriteConfig(OpenAndLifted);
            Assert.That(StartRevit().McpAutoStart, Is.True, "kept even while the rails wait for approval");
        }

        [TestCase(true, true, false)]
        [TestCase(false, false, false)]
        [TestCase(true, false, true)]
        [TestCase(false, true, true)]
        [TestCase(false, true, false)]
        public void Ok_AppliesExactlyTheseValuesAtTheNextStart(bool gateOpen, bool guardActive, bool mcp)
        {
            Assert.That(PressOk(gateOpen, guardActive, mcp), Is.Empty);

            var applied = StartRevit();
            Assert.That(applied.TransactionGateOpen, Is.EqualTo(gateOpen));
            Assert.That(applied.SaveSyncGuardActive, Is.EqualTo(guardActive));
            Assert.That(applied.McpAutoStart, Is.EqualTo(mcp));
            Assert.That(File.Exists(RecordPath), Is.EqualTo(gateOpen || !guardActive), "a record only when something needs approval");

            var form = OpenForm();
            Assert.That(form.TransactionGateOpen, Is.EqualTo(gateOpen));
            Assert.That(form.SaveSyncGuardActive, Is.EqualTo(guardActive));
            Assert.That(form.McpAutoStart, Is.EqualTo(mcp));
            Assert.That(form.Notice, Is.Empty);
        }

        [Test]
        public void AnyEditAfterOk_IsNotApproved([Values(" ", "\n")] string added)
        {
            PressOk(gateOpen: true);
            File.AppendAllText(ConfigPath, added);
            AssertRailsDefault(StartRevit());
        }

        [Test]
        public void GoingBackToSafeSettings_EndsTheApproval_SoTheOldTextCannotBePutBack()
        {
            PressOk(gateOpen: true);
            var old = File.ReadAllText(ConfigPath);
            Assert.That(PressOk(), Is.Empty);
            Assert.That(File.Exists(RecordPath), Is.False);

            WriteConfig(old);
            AssertRailsDefault(StartRevit());
        }

        [Test]
        public void ContentHash_IsTheSha256OfTheFileBytes()
        {
            WriteConfig(Open);
            Assert.That(Requested().ContentSha256, Is.EqualTo(Sha(Open)));
        }

        [TestCase("")]
        [TestCase("approved")]
        [TestCase("UPPER")]
        [TestCase("TRAILING")]
        [TestCase("HUGE")]
        public void MalformedRecord_IsNotApproved(string kind)
        {
            WriteConfig(Open);
            var hash = Sha(Open);
            File.WriteAllText(RecordPath,
                kind == "UPPER" ? hash.ToUpperInvariant() :
                kind == "TRAILING" ? hash + "\n" :
                kind == "HUGE" ? hash + new string('a', 5000) : kind);

            AssertRailsDefault(StartRevit());
        }

        [Test]
        public void RecordPathIsADirectory_IsNotApproved()
        {
            WriteConfig(Open);
            Directory.CreateDirectory(RecordPath);
            AssertRailsDefault(StartRevit());
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("relative")]
        public void UnusableRoot_IsNeverApproved_AndStoresNothing(string? root)
        {
            Assert.That(StartupApproval.IsApproved(root, Sha(Open)), Is.False);
            Assert.That(StartupApproval.Store(root, Sha(Open), Log), Is.False);
        }

        // ---- the form ----

        [Test]
        public void Form_WithNoFile_ShowsTheDefaults_AndCreatesNothing()
        {
            Directory.Delete(Folder);
            var form = OpenForm();

            Assert.That(form.TransactionGateOpen, Is.False);
            Assert.That(form.SaveSyncGuardActive, Is.True);
            Assert.That(form.McpAutoStart, Is.False);
            Assert.That(form.Notice, Is.Empty);
            Assert.That(Directory.Exists(Folder), Is.False);
            Assert.That(PressOk(mcp: true), Is.Empty, "OK creates the folder");
        }

        [Test]
        public void Form_NeverPreselectsAnUnapprovedValue_AndSaysWhatTheFileAsksFor()
        {
            WriteConfig(OpenAndLifted);
            var form = OpenForm();

            Assert.That(form.TransactionGateOpen, Is.False);
            Assert.That(form.SaveSyncGuardActive, Is.True);
            Assert.That(form.McpAutoStart, Is.True, "needs no approval, so it is in effect");
            Assert.That(form.Notice, Does.Contain("gate OPEN and Save/Sync ALLOWED").And.Contain("not approved"));
            Assert.That(File.ReadAllText(ConfigPath), Is.EqualTo(OpenAndLifted), "opening the form changes nothing");
            Assert.That(File.Exists(RecordPath), Is.False);
        }

        [Test]
        public void Form_AMatchingRecordThatARunLeftBehind_DoesNotCountAsApproved()
        {
            WriteConfig(Open);
            LeaveARunsRecordBehind();
            Assert.That(OpenForm().TransactionGateOpen, Is.False);
        }

        [Test]
        public void Form_WithAnUnusableFile_ShowsTheDefaults_AndOkReplacesIt()
        {
            WriteConfig("{ not json");
            Assert.That(OpenForm().Notice, Does.Contain("could not be read"));
            Assert.That(PressOk(gateOpen: true), Is.Empty);
            Assert.That(StartRevit().TransactionGateOpen, Is.True);
        }

        [Test]
        public void Ok_ApprovesTheBytesItWrote_AndLogsSecurityOnce()
        {
            Assert.That(PressOk(gateOpen: true, guardActive: false), Is.Empty);

            var text = "{\r\n  \"transactionGateOpen\": true,\r\n  \"saveSyncGuardActive\": false,\r\n  \"mcpAutoStart\": false\r\n}\r\n";
            Assert.That(File.ReadAllBytes(ConfigPath), Is.EqualTo(new UTF8Encoding(false).GetBytes(text)));
            Assert.That(File.ReadAllText(RecordPath), Is.EqualTo(Sha(text)));
            Assert.That(_log.Single(), Does.StartWith("SECURITY:").And.Contain("gate OPEN and Save/Sync ALLOWED"));
        }

        [Test]
        public void Ok_NeverChangesTheLiveRails()
        {
            var gate = TransactionGate.IsOpen;
            var epoch = TransactionGate.Epoch;
            var guard = SaveSyncGuardState.IsActive;
            var seal = StartupRailSeal.IsSealed;
            Assert.That(PressOk(gateOpen: true, guardActive: false, mcp: true), Is.Empty);

            Assert.That(TransactionGate.IsOpen, Is.EqualTo(gate));
            Assert.That(TransactionGate.Epoch, Is.EqualTo(epoch));
            Assert.That(SaveSyncGuardState.IsActive, Is.EqualTo(guard));
            Assert.That(StartupRailSeal.IsSealed, Is.EqualTo(seal));
        }

        [Test]
        public void Ok_WhenTheOldApprovalCannotBeRemoved_SaysSo_AndWritesNothing([Values] bool gateOpen)
        {
            Directory.CreateDirectory(Path.Combine(RecordPath, "blocker"));
            Assert.That(PressOk(gateOpen), Does.Contain("Nothing was saved"));
            Assert.That(File.Exists(ConfigPath), Is.False);
            AssertRailsDefault(StartRevit());
        }

        // The old text can come back into view when whatever blocked the write goes away. A directory stands in for
        // "startup.json cannot be written" on every OS.
        [Test]
        public void Ok_ThatFailsToSaveSaferSettings_StillEndsTheEarlierApproval()
        {
            PressOk(gateOpen: true);
            File.Move(ConfigPath, ConfigPath + ".old");
            Directory.CreateDirectory(ConfigPath);
            Assert.That(PressOk(), Does.Contain("could not be saved"));

            Directory.Delete(ConfigPath);
            File.Move(ConfigPath + ".old", ConfigPath);
            AssertRailsDefault(StartRevit());
        }

        [Test]
        public void Ok_WhenTheFileCannotBeWritten_SaysSo_AndApprovesNothing()
        {
            Directory.CreateDirectory(ConfigPath);
            Assert.That(PressOk(gateOpen: true), Does.Contain("could not be saved"));
            Assert.That(File.Exists(RecordPath), Is.False);
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("relative")]
        public void Ok_WithAnUnusableRoot_WritesNothing(string? root)
        {
            Assert.That(StartupSettingsForm.Save(root, true, true, false, _log.Add, Log), Is.Not.Empty);
            Assert.That(StartupSettingsForm.Open(root, Log).TransactionGateOpen, Is.False);
            Assert.That(Directory.Exists(Path.Combine(Environment.CurrentDirectory, "relative")), Is.False);
        }

        [Test]
        public void Ok_WhenStartupJsonIsALink_NeverWritesThroughIt()
        {
            var target = Path.Combine(_root, "elsewhere.json");
            File.WriteAllText(target, "keep");
            try
            {
                File.CreateSymbolicLink(ConfigPath, target);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Assert.Ignore("Creating a file symlink needs a privilege this machine lacks.");
            }

            Assert.That(PressOk(gateOpen: true), Is.Not.Empty);
            Assert.That(File.ReadAllText(target), Is.EqualTo("keep"));
            Assert.That(File.Exists(RecordPath), Is.False);
        }

        [Test]
        public void ARecordThatIsALink_IsNotApproved_NeverWrittenThrough_AndOnlyTheLinkIsRemoved()
        {
            var target = Path.Combine(_root, "target");
            File.WriteAllText(target, Sha(Open));
            try
            {
                File.CreateSymbolicLink(RecordPath, target);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Assert.Ignore("Creating a file symlink needs a privilege this machine lacks.");
            }

            Assert.That(StartupApproval.IsApproved(_root, Sha(Open)), Is.False);
            Assert.That(StartupApproval.Store(_root, Sha(OpenAndLifted), Log), Is.False);
            Assert.That(StartupApproval.Remove(_root), Is.True);
            Assert.That(File.ReadAllText(target), Is.EqualTo(Sha(Open)));
        }

        // ---- shutdown ----

        [Test]
        public void Shutdown_DropsAnApprovalForAnOlderVersion_AndKeepsACurrentOne()
        {
            PressOk(gateOpen: true);

            StartupApprovalRail.OnShutdown(Log);
            Assert.That(File.Exists(RecordPath), Is.True);

            WriteConfig("{ }");
            StartupApprovalRail.OnShutdown(Log);
            Assert.That(File.Exists(RecordPath), Is.False);
        }

        // A non-empty directory at the record path stands in for "the delete fails" on every OS.
        [TestCase(true, TestName = "FailedRemoval_IsRetriedAtShutdown")]
        [TestCase(false, TestName = "FailedRemoval_IsRetriedAfterTheNextRun")]
        public void FailedRemoval_IsRetried(bool atShutdown)
        {
            WriteConfig(Open);
            var before = StartupApprovalRail.Capture();
            Directory.CreateDirectory(Path.Combine(RecordPath, "blocker"));
            Assert.That(StartupApprovalRail.RemoveIfChanged(before, "Evil"), Is.True);
            Assert.That(_log.Single(), Does.Contain("could NOT be removed"));

            Directory.Delete(RecordPath, recursive: true);
            File.WriteAllText(RecordPath, Sha(Open));
            if (atShutdown)
            {
                StartupApprovalRail.OnShutdown(Log);
            }
            else
            {
                Assert.That(StartupApprovalRail.RemoveIfChanged(StartupApprovalRail.Capture(), "Later"), Is.False);
            }

            Assert.That(File.Exists(RecordPath), Is.False);
            Assert.That(_log.Last(), Does.Contain("REMOVED on retry"));
        }

        [Test]
        public void Ok_WhileARemovalIsOwed_TakesOverTheRecord_AndLaterRunsKeepIt()
        {
            WriteConfig(Open);
            LeaveARunsRecordBehind();

            Assert.That(PressOk(gateOpen: true), Is.Empty);
            Assert.That(StartupApprovalRail.RemovalOwed, Is.False);
            Assert.That(StartupApprovalRail.RemoveIfChanged(StartupApprovalRail.Capture(), "Later"), Is.False);
            Assert.That(File.Exists(RecordPath), Is.True);
        }

        // A run's record whose delete failed once and that is now readable and matches the file.
        private void LeaveARunsRecordBehind()
        {
            var before = StartupApprovalRail.Capture();
            Directory.CreateDirectory(Path.Combine(RecordPath, "blocker"));
            StartupApprovalRail.RemoveIfChanged(before, "Evil");
            Directory.Delete(RecordPath, recursive: true);
            File.WriteAllText(RecordPath, Sha(File.ReadAllText(ConfigPath)));
            Assert.That(StartupApprovalRail.RemovalOwed, Is.True);
        }

        [Test]
        public void Shutdown_WhenTheFileIsThereButUnusable_KeepsTheApproval()
        {
            PressOk(gateOpen: true);

            WriteConfig("{ not json");
            StartupApprovalRail.OnShutdown(Log);
            Assert.That(File.Exists(RecordPath), Is.True);
            AssertRailsDefault(StartRevit());
        }

        // ---- a run cannot approve ----

        [Test]
        public void Rail_ChecksThePlaceItCaptured_EvenIfTheRunMovesTheRoot()
        {
            var before = StartupApprovalRail.Capture();
            File.WriteAllText(RecordPath, Sha(Open));
            StartupApprovalRail.RootSource = () => null;

            Assert.That(StartupApprovalRail.RemoveIfChanged(before, "Evil"), Is.True);
            Assert.That(File.Exists(RecordPath), Is.False);
        }

        [Test]
        public void Rail_ARunThatForgesTheApproval_LosesIt()
        {
            var before = StartupApprovalRail.Capture();
            WriteConfig(Open);
            File.WriteAllText(RecordPath, Sha(Open));

            Assert.That(StartupApprovalRail.RemoveIfChanged(before, "Evil"), Is.True);
            Assert.That(File.Exists(RecordPath), Is.False);
            Assert.That(_log.Single(), Does.StartWith("SECURITY:").And.Contain("'Evil'").And.Contain("REMOVED"));
            AssertRailsDefault(StartRevit());
        }

        [Test]
        public void Rail_ARunThatReplacesAnApproval_RemovesIt_EvenReadOnly()
        {
            File.WriteAllText(RecordPath, Sha(Open));
            var before = StartupApprovalRail.Capture();
            File.WriteAllText(RecordPath, Sha(OpenAndLifted));
            File.SetAttributes(RecordPath, FileAttributes.ReadOnly);

            Assert.That(StartupApprovalRail.RemoveIfChanged(before, "Evil"), Is.True);
            Assert.That(File.Exists(RecordPath), Is.False);
        }

        [Test]
        public void Rail_ARunThatDeletesAnApproval_IsLogged()
        {
            File.WriteAllText(RecordPath, Sha(Open));
            var before = StartupApprovalRail.Capture();
            File.Delete(RecordPath);

            Assert.That(StartupApprovalRail.RemoveIfChanged(before, "Evil"), Is.True);
            Assert.That(_log.Single(), Does.StartWith("SECURITY:"));
        }

        [Test]
        public void Rail_AnUntouchedApproval_IsKept_AndSilent()
        {
            File.WriteAllText(RecordPath, Sha(Open));
            var before = StartupApprovalRail.Capture();
            WriteConfig(Open);

            Assert.That(StartupApprovalRail.RemoveIfChanged(before, "Fine"), Is.False);
            Assert.That(File.Exists(RecordPath), Is.True);
            Assert.That(_log, Is.Empty);
        }

        // ---- wiring (source pins, comments stripped) ----

        [Test]
        public void Ribbon_PutsStartupSettingsAlone_LastInTheSlideOut()
        {
            var app = ShimCode.Read("ShimApp.cs");
            Assert.That(Regex.Matches(app, @"\bAddSlideOut\b").Count, Is.EqualTo(1));
            Assert.That(app, Does.Match(
                @"panel\.AddSlideOut\(\);\s*var\s+startupSettingsButton\s*=\s*AddButton\(\s*panel\s*,\s*shimPath\s*,\s*""RvtDevHarnessStartupSettings""\s*,\s*RibbonIndicator\.EditStartupSettingsLabel\s*,\s*""RvtDevHarness\.Shim\.EditStartupSettingsCommand""\s*\)"));
            var after = app.Substring(app.IndexOf("panel.AddSlideOut()", StringComparison.Ordinal));
            Assert.That(Regex.Matches(after, @"=\s*AddButton\(").Count, Is.EqualTo(1), "every other button stays on the panel itself");
            Assert.That(RibbonIndicator.EditStartupSettingsToolTip, Does.Contain("NEXT Revit start"));
        }

        [Test]
        public void Command_HoldsTheWorkItemSlot_ForAsLongAsTheFormIsOpen()
        {
            var code = ShimCode.Read("EditStartupSettingsCommand.cs");
            Assert.That(code, Does.Match(
                @"if\s*\(handler\s*!=\s*null\s*&&\s*!handler\.TryClaim\(hold\)\)\s*\{[^}]*return\s+Result\.Succeeded;\s*\}\s*try\s*\{[^}]*\.ShowDialog\(\);\s*\}\s*finally\s*\{\s*handler\?\.Release\(hold\);\s*\}"));
            Assert.That(code, Does.Match(@"namespace\s+RvtDevHarness\.Shim\b[\s\S]*public\s+class\s+EditStartupSettingsCommand\s*:\s*IExternalCommand\b"), "the ribbon names this class");
            Assert.That(code, Does.Contain("Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)"), "the startup loader's root");
            Assert.That(ShimCode.Read("HarnessEventHandler.cs"), Does.Match(@"if\s*\(item\.IsHumanFormHold\)\s*\{[^}]*return;\s*\}[\s\S]*Release\(item\);"),
                "a stray raise cannot free the slot under the open form");
            Assert.That(ShimCode.Read("RequestDispatcher.cs"), Does.Match(
                @"!_eventHandler\.TryClaim\(item\)[\s\S]*?ErrorCodes\.Busy,\s*Message\s*=\s*_eventHandler\.IsHeldByHumanForm"));
        }

        [Test]
        public void TheForm_IsTheOnlyDialogInTheShim_AndNamesNoLiveRail()
        {
            var dialogs = ShimCode.AllShimFiles()
                .Where(f => Regex.IsMatch(ShimCode.Read(f), @"\bShowDialog\b|\bTaskDialog\b|\bMessageBox\b|:\s*Window\b|\bnew\s+StartupSettingsWindow\b"))
                .ToArray();
            Assert.That(dialogs, Is.EqualTo(new[] { "EditStartupSettingsCommand.cs", "StartupSettingsWindow.cs" }));

            foreach (var file in new[] { "EditStartupSettingsCommand.cs", "StartupSettingsForm.cs", "StartupSettingsWindow.cs" })
            {
                var code = ShimCode.Read(file);
                foreach (var name in new[] { "TransactionGate", "SaveSyncGuard", "SaveSyncGuardState", "StartupRailSeal", "McpServerLauncher", "McpServerState", "PostCommand" })
                {
                    Assert.That(Regex.Matches(code, @"\b" + name + @"\s*\.").Count, Is.EqualTo(0), file + " must not use " + name);
                }
            }
        }

        [Test]
        public void StartupJson_HasExactlyTheExpectedReadersAndWriter_ShimWide()
        {
            var callers = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (var file in ShimCode.AllShimFiles())
            {
                var code = ShimCode.Read(file);
                var write = Regex.Matches(code, @"\bHarnessStartupConfig\s*\.\s*TryWrite\b").Count;
                var load = Regex.Matches(code, @"\bHarnessStartupConfig\s*\.\s*Load\s*\(").Count;
                if (write + load > 0)
                {
                    callers[file] = "write=" + write + ";load=" + load;
                }
            }

            Assert.That(callers, Is.EqualTo(new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["ShimApp.cs"] = "write=0;load=1",             // the ONE startup apply
                ["StartupApproval.cs"] = "write=0;load=1",     // the shutdown stale-approval check
                ["StartupSettingsForm.cs"] = "write=1;load=2", // open, and the read-back after OK
            }));
        }

        [Test]
        public void Shutdown_ChecksTheApproval_AfterTheCoreHasStopped()
        {
            var app = ShimCode.Read("ShimApp.cs");
            var shutdown = app.Substring(app.IndexOf("public Result OnShutdown(", StringComparison.Ordinal));
            Assert.That(shutdown.IndexOf("StartupApprovalRail.OnShutdown(", StringComparison.Ordinal),
                Is.GreaterThan(shutdown.IndexOf("_coreHost?.Shutdown()", StringComparison.Ordinal)));
        }
    }
}
