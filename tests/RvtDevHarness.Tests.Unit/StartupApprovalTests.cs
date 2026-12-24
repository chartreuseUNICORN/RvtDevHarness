using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using NUnit.Framework;
using RvtDevHarness.Shim;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// The human's approval of one exact startup.json: what the startup apply honours, what a ribbon click may
    /// approve, and that a run cannot leave an approval behind.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class StartupApprovalTests
    {
        private const string Open = "{ \"transactionGateOpen\": true }";
        private const string OpenAndLifted = "{ \"transactionGateOpen\": true, \"saveSyncGuardActive\": false, \"mcpAutoStart\": true }";

        private string _root = string.Empty;
        private uint _now;
        private readonly List<string> _log = new List<string>();

        private string Folder => Path.Combine(_root, "RvtDevHarness");
        private string RecordPath => Path.Combine(Folder, "startup.approved");

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "rvth-approval-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Folder);
            _log.Clear();
            _now = 100000;
            StartupApprovalPrompt.ResetForTests();
            StartupApprovalPrompt.TickSource = () => _now;
            StartupApprovalRail.ResetForTests();
            StartupApprovalRail.RootSource = () => _root;
            StartupApprovalRail.ErrorLog = _log.Add;
        }

        [TearDown]
        public void TearDown()
        {
            StartupApprovalPrompt.ResetForTests();
            StartupApprovalRail.ResetForTests();
            if (File.Exists(RecordPath)) { File.SetAttributes(RecordPath, FileAttributes.Normal); }
            Directory.Delete(_root, recursive: true);
        }

        private void Log(string line, Exception? ex) => _log.Add(line);

        private void WriteConfig(string json) => File.WriteAllText(Path.Combine(Folder, "startup.json"), json);

        private HarnessStartupConfig Requested() => HarnessStartupConfig.Load(_root, Log);

        private HarnessStartupConfig StartRevit()
        {
            var requested = Requested();
            var applied = StartupApproval.Apply(requested, _root, Log);
            StartupApprovalPrompt.Show(requested, _root);
            StartupApprovalPrompt.MarkPainted();
            return applied;
        }

        private bool Click(uint afterMs = 5000)
        {
            _now += afterMs;
            var approved = StartupApprovalPrompt.Click(_root, line => _log.Add(line), Log);
            StartupApprovalPrompt.MarkPainted(); // the command refreshes the ribbon after every click
            return approved;
        }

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
            Assert.That(StartupApprovalPrompt.Status, Is.EqualTo(StartupApprovalStatus.Needed));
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

        [Test]
        public void ApprovedVersion_AppliesAtTheNextStart()
        {
            WriteConfig(OpenAndLifted);
            StartRevit();
            Assert.That(Click(), Is.True);

            var applied = StartRevit();
            Assert.That(applied.TransactionGateOpen, Is.True);
            Assert.That(applied.SaveSyncGuardActive, Is.False);
            Assert.That(StartupApprovalPrompt.Status, Is.EqualTo(StartupApprovalStatus.Approved));
        }

        [TestCase(Open + " ", TestName = "Edit_AddedSpace")]
        [TestCase(OpenAndLifted, TestName = "Edit_MoreKeys")]
        public void AnyEditAfterApproval_NeedsANewApproval(string edited)
        {
            WriteConfig(Open);
            StartRevit();
            Assert.That(Click(), Is.True);

            WriteConfig(edited);
            AssertRailsDefault(StartRevit());
        }

        [Test]
        public void GoingBackToSafeSettings_EndsTheApproval_SoTheOldTextCannotBePutBack()
        {
            WriteConfig(Open);
            StartRevit();
            Assert.That(Click(), Is.True);

            WriteConfig("{ }");
            StartRevit();
            Assert.That(File.Exists(RecordPath), Is.False);

            WriteConfig(Open);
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

        // ---- the click ----

        [Test]
        public void Click_AfterAnEdit_OnlyShowsTheNewValues_ThenTheNextClickApproves()
        {
            StartRevit();
            Assert.That(StartupApprovalPrompt.Status, Is.EqualTo(StartupApprovalStatus.NothingToApprove));

            WriteConfig(OpenAndLifted);
            Assert.That(Click(), Is.False);
            Assert.That(File.Exists(RecordPath), Is.False);
            Assert.That(StartupApprovalPrompt.ShownValues, Is.EqualTo("gate OPEN and Save/Sync ALLOWED"));

            Assert.That(Click(), Is.True);
            Assert.That(File.ReadAllText(RecordPath), Is.EqualTo(Sha(OpenAndLifted)));
        }

        [Test]
        public void Click_WhenTheFileChangedBehindTheShownValues_ApprovesNothing()
        {
            WriteConfig(Open);
            StartRevit();
            WriteConfig(OpenAndLifted);

            Assert.That(Click(), Is.False);
            Assert.That(File.Exists(RecordPath), Is.False);
        }

        [Test]
        public void DoubleClick_CannotApproveValuesThatWereJustShown()
        {
            StartRevit();
            WriteConfig(Open);

            Assert.That(Click(), Is.False);
            Assert.That(Click(afterMs: 300), Is.False);
            Assert.That(File.Exists(RecordPath), Is.False);
            Assert.That(Click(), Is.True);
        }

        [Test]
        public void Click_ValuesThatWereNeverPainted_AreNotApproved()
        {
            WriteConfig(Open);
            StartupApprovalPrompt.Show(Requested(), _root);

            Assert.That(Click(), Is.False);
            Assert.That(File.Exists(RecordPath), Is.False);
        }

        [Test]
        public void RepeatedRepaints_DoNotRestartTheDelay()
        {
            WriteConfig(Open);
            StartRevit();
            _now += 5000;
            StartupApprovalPrompt.MarkPainted();
            Assert.That(Click(afterMs: 0), Is.True);
        }

        [Test]
        public void Click_OnSafeSettings_DropsTheOldApproval()
        {
            WriteConfig(Open);
            StartRevit();
            Assert.That(Click(), Is.True);

            WriteConfig("{ }");
            Assert.That(Click(), Is.False);
            Assert.That(File.Exists(RecordPath), Is.False);
        }

        [Test]
        public void Click_TickCountWrap_StillWorks()
        {
            _now = uint.MaxValue - 100;
            WriteConfig(Open);
            StartRevit();
            Assert.That(Click(), Is.True);
        }

        [Test]
        public void Click_NeverChangesTheLiveRails()
        {
            var gate = TransactionGate.IsOpen;
            var epoch = TransactionGate.Epoch;
            var guard = SaveSyncGuardState.IsActive;
            WriteConfig(OpenAndLifted);
            StartRevit();
            Assert.That(Click(), Is.True);

            Assert.That(TransactionGate.IsOpen, Is.EqualTo(gate));
            Assert.That(TransactionGate.Epoch, Is.EqualTo(epoch));
            Assert.That(SaveSyncGuardState.IsActive, Is.EqualTo(guard));
        }

        [Test]
        public void Click_StoreFails_IsReportedAsNotApproved()
        {
            WriteConfig(Open);
            StartRevit();
            Directory.CreateDirectory(RecordPath);

            Assert.That(Click(), Is.False);
            Assert.That(StartupApprovalPrompt.Status, Is.EqualTo(StartupApprovalStatus.Needed));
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
            WriteConfig(Open);
            StartRevit();
            Assert.That(Click(), Is.True);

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
        public void HumanClick_WhileARemovalIsOwed_TakesOverTheRecord_AndLaterRunsKeepIt()
        {
            WriteConfig(Open);
            StartRevit();
            var before = StartupApprovalRail.Capture();
            Directory.CreateDirectory(Path.Combine(RecordPath, "blocker"));
            StartupApprovalRail.RemoveIfChanged(before, "Evil");
            Directory.Delete(RecordPath, recursive: true);
            File.WriteAllText(RecordPath, Sha(Open));

            Assert.That(Click(), Is.True, "a run's matching record is not 'already approved'");
            Assert.That(StartupApprovalRail.RemoveIfChanged(StartupApprovalRail.Capture(), "Later"), Is.False);
            Assert.That(File.Exists(RecordPath), Is.True);
        }

        [Test]
        public void Shutdown_WhenTheFileIsThereButUnusable_KeepsTheApproval()
        {
            WriteConfig(Open);
            StartRevit();
            Assert.That(Click(), Is.True);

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
            var changed = 0;
            StartupApprovalRail.Changed = () => changed++;
            var before = StartupApprovalRail.Capture();
            WriteConfig(Open);
            File.WriteAllText(RecordPath, Sha(Open));

            Assert.That(StartupApprovalRail.RemoveIfChanged(before, "Evil"), Is.True);
            Assert.That(File.Exists(RecordPath), Is.False);
            Assert.That(_log.Single(), Does.StartWith("SECURITY:").And.Contain("'Evil'").And.Contain("REMOVED"));
            Assert.That(changed, Is.EqualTo(1));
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

        [Test]
        public void MarkNotApproved_StopsTheButtonReadingApproved()
        {
            WriteConfig(Open);
            StartRevit();
            Click();
            StartupApprovalPrompt.MarkNotApproved();
            Assert.That(StartupApprovalPrompt.Status, Is.EqualTo(StartupApprovalStatus.Needed));
        }

        // ---- the button ----

        [Test]
        public void Label_CarriesTheValuesBeingApproved()
        {
            Assert.That(RibbonIndicator.ApproveStartupLabel(StartupApprovalStatus.Needed, "gate OPEN"), Is.EqualTo("APPROVE startup:\ngate OPEN"));
            Assert.That(RibbonIndicator.ApproveStartupLabel(StartupApprovalStatus.Approved, "gate OPEN"), Is.EqualTo("Startup approved:\ngate OPEN"));
            Assert.That(RibbonIndicator.ApproveStartupLabel(StartupApprovalStatus.NothingToApprove, ""), Is.EqualTo("Approve\nStartup (none)"));
            Assert.That(RibbonIndicator.ApproveStartupToolTip(StartupApprovalStatus.Needed, "gate OPEN"), Does.Contain("gate OPEN").And.Contain("NEXT Revit start"));
        }

        [Test]
        public void Ribbon_RegistersTheApproveButtonOnce()
        {
            var code = ShimCode.Read("ShimApp.cs");
            Assert.That(System.Text.RegularExpressions.Regex.Matches(code, "\"RvtDevHarness\\.Shim\\.ApproveStartupSettingsCommand\"").Count, Is.EqualTo(1));
            Assert.That(code, Does.Contain("RibbonState.ApproveStartupButton = AddButton("));
        }

        [Test]
        public void Wiring_StartupShowsTheRequest_RunsRepaint_AndShutdownChecks()
        {
            var app = ShimCode.Read("ShimApp.cs");
            Assert.That(app, Does.Match(@"StartupApprovalPrompt\.Show\(requestedStartup,"), "the button shows what the file asks for, not the applied defaults");
            Assert.That(app, Does.Match(@"StartupApprovalRail\.Changed\s*=\s*OnStartupApprovalRemoved;"));
            Assert.That(app, Does.Match(@"OnStartupApprovalRemoved\(\)\s*\{\s*StartupApprovalPrompt\.MarkNotApproved\(\);\s*RibbonState\.Refresh\(\);"));

            var shutdown = app.Substring(app.IndexOf("public Result OnShutdown(", StringComparison.Ordinal));
            Assert.That(shutdown.IndexOf("StartupApprovalRail.OnShutdown(", StringComparison.Ordinal),
                Is.GreaterThan(shutdown.IndexOf("_coreHost?.Shutdown()", StringComparison.Ordinal)));

            var ribbon = ShimCode.Read("RibbonState.cs");
            Assert.That(ribbon, Does.Match(@"Guarded\(""startup approval button"",\s*RefreshApproveStartup\);"));
            Assert.That(ribbon, Does.Match(@"approve\.ItemText\s*=\s*RibbonIndicator\.ApproveStartupLabel\([^;]+;\s*StartupApprovalPrompt\.MarkPainted\(\);"),
                "painted means the caption setter returned");
            Assert.That(ShimCode.Read("ApproveStartupSettingsCommand.cs"), Does.Match(@"StartupApprovalPrompt\.Click\([^;]+;\s*\}?\s*[\s\S]*RibbonState\.Refresh\(\);"));
        }
    }
}
