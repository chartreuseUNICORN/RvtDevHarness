using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// Source pins for the tamper rail's direction rule and its ribbon refresh (ribbon UI cleanup). The behaviour is
    /// asserted in <see cref="RailSnapshotTests"/> against the link-compiled RailSnapshot; these pins cover what
    /// cannot run here: that the shim really registers <c>RibbonState.Refresh</c> as the rails-changed listener, on
    /// the UI thread and before any bracket can run, and that every bracket sits on a UI-thread path (the listener
    /// only runs on its registering thread). Comments are blanked (<see cref="ShimCode"/>), so prose cannot satisfy or
    /// break a pin.
    /// </summary>
    [TestFixture]
    public class RailRibbonRefreshWiringTests
    {
        private static string Code(string fileName) => ShimCode.Read(fileName);

        private static SortedDictionary<string, int> CallersShimWide(string pattern)
        {
            var callers = new SortedDictionary<string, int>(StringComparer.Ordinal);
            foreach (var file in ShimCode.AllShimFiles())
            {
                var count = Regex.Matches(Code(file), pattern).Count;
                if (count > 0)
                {
                    callers[file] = count;
                }
            }

            return callers;
        }

        // ---- the refresh is wired, once, on the UI thread, before anything can bracket ----

        [Test]
        public void ShimApp_RegistersRibbonRefreshAsTheRailListener_BeforeTheCoreAutoloadAndTheRibbon()
        {
            var code = Code("ShimApp.cs");
            var wiring = Regex.Matches(code, @"RailSnapshot\s*\.\s*SetRailsChangedListener\s*\(\s*RibbonState\s*\.\s*Refresh\s*\)\s*;");

            Assert.That(wiring.Count, Is.EqualTo(1), "RailSnapshot.SetRailsChangedListener(RibbonState.Refresh); exactly once");

            var onStartup = Regex.Match(code, @"public\s+Result\s+OnStartup\s*\(");
            var autoload = Regex.Match(code, @"_coreHost\s*\.\s*AutoLoad\s*\(");
            var ribbon = Regex.Match(code, @"TryBuildRibbon\s*\(\s*application\s*\)\s*;");
            Assert.That(onStartup.Success && autoload.Success && ribbon.Success, Is.True, "anchors found");

            Assert.That(wiring[0].Index, Is.GreaterThan(onStartup.Index), "inside OnStartup: the Revit UI thread, which the listener records");
            Assert.That(wiring[0].Index, Is.LessThan(autoload.Index), "before the core autoload, whose Start is bracketed");
            Assert.That(wiring[0].Index, Is.LessThan(ribbon.Index));
        }

        [Test]
        public void SetRailsChangedListener_IsCalledOnlyByShimApp()
        {
            Assert.That(CallersShimWide(@"(?<!void\s+)\bSetRailsChangedListener\b"), Is.EqualTo(new SortedDictionary<string, int>(StringComparer.Ordinal)
            {
                ["ShimApp.cs"] = 1,
            }));
        }

        [Test]
        public void RestoreIfChanged_NotifiesTheListenerLast_InsideTheReportedBlock()
        {
            var code = Code("RailSnapshot.cs");

            // if (changed) { ...count, acks... MarkTamper... overlay clear... NotifyRailsChanged(name); } return changed; }
            var tail = @"if\s*\(\s*changed\s*\)\s*\{[^{}]*?Interlocked\.Increment\(ref\s+_tamperCount\);[\s\S]*?"
                + @"PendingChangeState\.Store\.MarkTamper\(\);[\s\S]*?NotifyRailsChanged\(\s*name\s*\);\s*\}\s*return\s+changed;\s*\}";
            Assert.That(Regex.Matches(code, tail).Count, Is.EqualTo(1),
                "the refresh is the last statement of the reported-change block, after the restore/keep, the counters and the discard");
            Assert.That(Regex.Matches(code, @"\bNotifyRailsChanged\s*\(").Count, Is.EqualTo(2), "one declaration, one call");
        }

        // ---- the direction rule in source: nothing in the rail can move a rail toward more permissive ----

        [Test]
        public void RailSnapshot_RestoresOnlyTowardLessPermissive()
        {
            var code = Code("RailSnapshot.cs");

            // Guard writes: the revert of a lift and the re-arm after a nested keep - both re-arm.
            Assert.That(Regex.Matches(code, @"\bSaveSyncGuardState\s*\.\s*Set\b").Count, Is.EqualTo(2), "two guard writes");
            Assert.That(Regex.Matches(code, @"\bSaveSyncGuardState\s*\.\s*Set\s*\(\s*true\s*\)").Count, Is.EqualTo(2), "and both can only re-arm");
            Assert.That(Regex.Matches(code, @"\bTransactionGate\s*\.\s*(?:Open|IssueReplayPermit)\b").Count, Is.EqualTo(0), "the rail never opens or issues");
            // Gate writes: the revert of an open, the re-close after a nested keep, the close after an opener call.
            Assert.That(Regex.Matches(code, @"\bTransactionGate\s*\.\s*RestoreGateClosed\s*\(\s*\)").Count, Is.EqualTo(3), "every gate write closes");
            Assert.That(Regex.Matches(code, @"\bTransactionGate\s*\.\s*\w+\s*\(").Cast<Match>()
                    .Select(m => Regex.Match(m.Value, @"\.\s*(\w+)").Groups[1].Value).Distinct().OrderBy(n => n, StringComparer.Ordinal),
                Is.EqualTo(new[] { "RestoreGateClosed", "RevokeReplayPermit" }), "the only TransactionGate methods the rail calls");
            Assert.That(Regex.Matches(code, @"_isOpen|_epoch\b|_replayPermit").Count, Is.EqualTo(0), "no direct field access");
        }

        [Test]
        public void PySandbox_ReadsTheEndStateBeforeTheRailCheck_AndFeedsBothToTheDecision()
        {
            // A gate closed mid-run is KEPT by the rail, and the decision must see it as closed-at-end; reading the
            // end state first also keeps a gate the run opened (and the rail then reverts) from reading as closed.
            var code = Code("PySandbox.cs");
            var shape = @"var\s+gateOpenAtEnd\s*=\s*TransactionGate\.IsOpen\s*;\s*var\s+epochAtEnd\s*=\s*TransactionGate\.Epoch\s*;\s*"
                + @"railsTampered\s*=\s*RailSnapshot\.RestoreIfChanged\(\s*rails\s*,\s*label\s*\)\s*;\s*"
                + @"var\s+input\s*=\s*new\s+PyDecisionInput\(\s*keepRequested\s*,\s*gateOpenAtStart\s*,\s*gateOpenAtEnd\s*,\s*"
                + @"epochAtStart\s*,\s*epochAtEnd\s*,\s*railsTampered\s*,\s*hostFailed\s*\)\s*;";

            Assert.That(Regex.Matches(code, shape).Count, Is.EqualTo(1));
        }

        [Test]
        public void TheEpochFreeOpener_RestoreGateState_IsGoneShimWide()
        {
            Assert.That(CallersShimWide(@"\bRestoreGateState\b"), Is.Empty);
        }

        // ---- every bracket is on a UI-thread path, so its refresh is never skipped as off-thread ----

        // Each caller and its thread: AppEventRelay (Revit application events and Idling), CommandInvoker (run/query/
        // eval, preview, Accept replay - inside a work item or a ribbon/options-bar command), CoreHost (core Start x2,
        // Stop - OnStartup autoload, OnShutdown, reload inside a work item), HarnessEventHandler (ExternalEvent
        // Execute), PySandbox (run inside a work item that KernelServices.InvokePython dispatches), RailSnapshot
        // (DisposeBracketed).
        // A new caller must be checked for the UI thread and added here by a human-reviewed change.
        [Test]
        public void RestoreIfChanged_HasExactlyTheKnownUiThreadCallers()
        {
            Assert.That(CallersShimWide(@"(?<!bool\s+)\bRestoreIfChanged\s*\("), Is.EqualTo(new SortedDictionary<string, int>(StringComparer.Ordinal)
            {
                ["AppEventRelay.cs"] = 1,
                ["CommandInvoker.cs"] = 3,
                ["CoreHost.cs"] = 3,
                ["HarnessEventHandler.cs"] = 1,
                ["PySandbox.cs"] = 1,
                ["RailSnapshot.cs"] = 1,
            }));
        }

        // The unload brackets: the Accept replay (PreviewDecisions, via the options bar's ExternalEvent or the
        // fallback ribbon button) and the ribbon Re-run - both UI thread.
        [Test]
        public void DisposeBracketed_HasExactlyTheKnownUiThreadCallers()
        {
            Assert.That(CallersShimWide(@"(?<!bool\s+)\bDisposeBracketed\s*\("), Is.EqualTo(new SortedDictionary<string, int>(StringComparer.Ordinal)
            {
                ["PreviewDecisions.cs"] = 1,
                ["ReRunLastCommand.cs"] = 1,
            }));
        }
    }
}
