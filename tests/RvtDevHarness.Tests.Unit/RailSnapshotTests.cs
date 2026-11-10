using System;
using System.Collections.Generic;
using NUnit.Framework;
using RvtDevHarness.Protocol;
using RvtDevHarness.Shim;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// The gate/guard tamper rail <c>CommandInvoker</c> wraps every hot-loaded execution in
    /// (design §§2-3). Both rails are process-wide static state, so every test restores the safe
    /// defaults (gate closed, guard armed) in SetUp and TearDown — leaving either lifted would silently
    /// weaken any later test that asserts the default-safe behaviour.
    ///
    /// "Tampering" is simulated by flipping the rails directly, which is exactly what hot-loaded code
    /// reflecting into the shim assembly would achieve.
    /// </summary>
    [TestFixture]
    public class RailSnapshotTests
    {
        [SetUp]
        public void SetUp() => RestoreDefaults();

        [TearDown]
        public void TearDown() => RestoreDefaults();

        private static void RestoreDefaults()
        {
            // Close() also revokes any unconsumed replay permit, so this restores all three rails.
            TransactionGate.Close();
            SaveSyncGuardState.Set(true);

            // The pending-change store is a process-wide singleton too; leave it withdrawn so a later
            // test cannot inherit an "acceptable" proposal from this fixture.
            PendingChangeState.Store.Clear();
            PreviewOverlayState.Store.Clear();
        }

        private static PendingOption MakeOption() => new PendingOption(
            "north wall",
            new byte[] { 1, 2, 3 },
            null,
            "Snippet.Impl",
            "stamp",
            new Dictionary<string, object?>(),
            new PreviewMesh { TriangleCount = 2, OverlayMode = "drawn" },
            added: 1,
            modified: 0,
            deleted: 0,
            createdUtc: DateTime.UtcNow);

        /// <summary>Puts the process-wide stores into the "a human is being asked to accept something" state.</summary>
        private static void ArmPendingChange()
        {
            PendingChangeState.Store.Replace(MakeOption());
            PreviewOverlayState.Store.Set(new PreviewMesh { TriangleCount = 2, OverlayMode = "drawn" });

            Assert.That(PendingChangeState.Store.State, Is.EqualTo(PendingChangeStates.AwaitingHuman));
            Assert.That(PreviewOverlayState.Store.HasMesh, Is.True);
        }

        [Test]
        public void Capture_ReadsBothRails()
        {
            TransactionGate.Open();
            SaveSyncGuardState.Set(false);

            var snapshot = RailSnapshot.Capture();

            Assert.That(snapshot.GateOpen, Is.True);
            Assert.That(snapshot.SaveGuardActive, Is.False);
        }

        [Test]
        public void RestoreIfChanged_NothingChanged_ReportsFalseAndLeavesTheRailsAlone()
        {
            var snapshot = RailSnapshot.Capture();

            var changed = RailSnapshot.RestoreIfChanged(snapshot, "Some.Type");

            Assert.That(changed, Is.False);
            Assert.That(TransactionGate.IsOpen, Is.False);
            Assert.That(SaveSyncGuardState.IsActive, Is.True);
        }

        [Test]
        public void RestoreIfChanged_GateOpenedDuringExecution_IsClosedAgainAndReported()
        {
            var snapshot = RailSnapshot.Capture();

            // The hot-loaded type reflects into the shim and opens the gate for itself.
            TransactionGate.Open();

            var changed = RailSnapshot.RestoreIfChanged(snapshot, "Evil.Command");

            Assert.That(changed, Is.True);
            Assert.That(TransactionGate.IsOpen, Is.False, "the gate must be closed again");
            Assert.That(SaveSyncGuardState.IsActive, Is.True, "the save guard was untouched");
        }

        [Test]
        public void RestoreIfChanged_GateClosedDuringExecution_IsReopenedAgainAndReported()
        {
            TransactionGate.Open();
            var snapshot = RailSnapshot.Capture();

            TransactionGate.Close();

            var changed = RailSnapshot.RestoreIfChanged(snapshot, "Evil.Command");

            Assert.That(changed, Is.True);
            Assert.That(TransactionGate.IsOpen, Is.True, "the human-set gate state must be restored either way");
        }

        [Test]
        public void RestoreIfChanged_SaveGuardDisarmedDuringExecution_IsReArmedAndReported()
        {
            var snapshot = RailSnapshot.Capture();

            // The hot-loaded type reflects into the shim and disarms the save/sync guard.
            SaveSyncGuardState.Set(false);

            var changed = RailSnapshot.RestoreIfChanged(snapshot, "Evil.Command");

            Assert.That(changed, Is.True);
            Assert.That(SaveSyncGuardState.IsActive, Is.True, "the save guard must be re-armed");
            Assert.That(TransactionGate.IsOpen, Is.False, "the gate was untouched");
        }

        [Test]
        public void RestoreIfChanged_BothRailsFlipped_RestoresBoth()
        {
            var snapshot = RailSnapshot.Capture();

            TransactionGate.Open();
            SaveSyncGuardState.Set(false);

            var changed = RailSnapshot.RestoreIfChanged(snapshot, "Evil.Command");

            Assert.That(changed, Is.True);
            Assert.That(TransactionGate.IsOpen, Is.False);
            Assert.That(SaveSyncGuardState.IsActive, Is.True);
        }

        [Test]
        public void RestoreIfChanged_EmptyTypeName_DoesNotThrow()
        {
            var snapshot = RailSnapshot.Capture();
            TransactionGate.Open();

            Assert.That(RailSnapshot.RestoreIfChanged(snapshot, string.Empty), Is.True);
            Assert.That(TransactionGate.IsOpen, Is.False);
        }

        // -----------------------------------------------------------------------------------------
        // The replay permit is the third rail (change preview, design §7), and a restored rail now
        // also discards the pending previewed change (design §3).
        // -----------------------------------------------------------------------------------------

        [Test]
        public void Capture_ReadsTheReplayPermit()
        {
            Assert.That(RailSnapshot.Capture().ReplayPermitPending, Is.False);

            TransactionGate.IssueReplayPermit();

            Assert.That(RailSnapshot.Capture().ReplayPermitPending, Is.True);
        }

        [Test]
        public void RestoreIfChanged_PermitArmedDuringExecution_IsRevokedAndReported()
        {
            var snapshot = RailSnapshot.Capture();

            // The hot-loaded type reflects into the shim and mints itself a replay permit.
            TransactionGate.IssueReplayPermit();

            var changed = RailSnapshot.RestoreIfChanged(snapshot, "Evil.Command");

            Assert.That(changed, Is.True);
            Assert.That(TransactionGate.ReplayPermitPending, Is.False, "a self-minted permit must be revoked");
            Assert.That(TransactionGate.TryConsumeReplayPermit(), Is.False, "and must buy nothing afterwards");
            Assert.That(TransactionGate.IsOpen, Is.False, "the gate was untouched");
        }

        [Test]
        public void RestoreIfChanged_PermitConsumedDuringExecution_IsReportedButNeverReissued()
        {
            TransactionGate.IssueReplayPermit();
            var snapshot = RailSnapshot.Capture();

            // Something other than the replay this bracket wraps took the permit.
            Assert.That(TransactionGate.TryConsumeReplayPermit(), Is.True);

            var changed = RailSnapshot.RestoreIfChanged(snapshot, "Evil.Command");

            Assert.That(changed, Is.True, "a permit disappearing under the bracket is a tamper signal");
            Assert.That(TransactionGate.ReplayPermitPending, Is.False,
                "'restoring' a permit would be GRANTING a permission, which this rail must never do");
        }

        [Test]
        public void RestoreIfChanged_NoPermitEitherSide_IsNotReportedAsAChange()
        {
            // The legitimate replay consumes its permit BEFORE capturing, so the bracket must see nothing.
            TransactionGate.IssueReplayPermit();
            Assert.That(TransactionGate.TryConsumeReplayPermit(), Is.True);

            var snapshot = RailSnapshot.Capture();

            Assert.That(RailSnapshot.RestoreIfChanged(snapshot, "Replayed.Command"), Is.False);
        }

        [Test]
        public void RestoreIfChanged_GateTampered_AlsoDiscardsThePendingChangeAndOverlay()
        {
            ArmPendingChange();
            var snapshot = RailSnapshot.Capture();

            TransactionGate.Open();

            Assert.That(RailSnapshot.RestoreIfChanged(snapshot, "Evil.Command"), Is.True);

            Assert.That(PendingChangeState.Store.State, Is.EqualTo(PendingChangeStates.DiscardedTamper),
                "a proposal reviewed under tampered rails must not stay acceptable");
            Assert.That(PendingChangeState.Store.OptionCount, Is.EqualTo(0));
            Assert.That(PreviewOverlayState.Store.HasMesh, Is.False, "the overlay must not keep showing a discarded proposal");
        }

        [Test]
        public void RestoreIfChanged_SaveGuardTampered_AlsoDiscardsThePendingChange()
        {
            ArmPendingChange();
            var snapshot = RailSnapshot.Capture();

            SaveSyncGuardState.Set(false);

            Assert.That(RailSnapshot.RestoreIfChanged(snapshot, "Evil.Command"), Is.True);

            Assert.That(PendingChangeState.Store.State, Is.EqualTo(PendingChangeStates.DiscardedTamper));
            Assert.That(PreviewOverlayState.Store.HasMesh, Is.False);
        }

        [Test]
        public void RestoreIfChanged_PermitTampered_AlsoDiscardsThePendingChange()
        {
            ArmPendingChange();
            var snapshot = RailSnapshot.Capture();

            TransactionGate.IssueReplayPermit();

            Assert.That(RailSnapshot.RestoreIfChanged(snapshot, "Evil.Command"), Is.True);

            Assert.That(PendingChangeState.Store.State, Is.EqualTo(PendingChangeStates.DiscardedTamper));
            Assert.That(PreviewOverlayState.Store.HasMesh, Is.False);
        }

        [Test]
        public void RestoreIfChanged_NothingTampered_LeavesThePendingChangeAlone()
        {
            ArmPendingChange();
            var snapshot = RailSnapshot.Capture();

            Assert.That(RailSnapshot.RestoreIfChanged(snapshot, "Honest.Command"), Is.False);

            Assert.That(PendingChangeState.Store.State, Is.EqualTo(PendingChangeStates.AwaitingHuman),
                "an untampered execution must not discard a pending proposal");
            Assert.That(PreviewOverlayState.Store.HasMesh, Is.True);
        }

        // -----------------------------------------------------------------------------------------
        // Gate open-epoch (WP-1.4a): an open-then-close / close-then-open / open-while-open inside one
        // run leaves IsOpen equal but moves the epoch, so it must still be detected.
        // -----------------------------------------------------------------------------------------

        [Test]
        public void Capture_ReadsTheGateEpoch()
        {
            TransactionGate.Open();

            Assert.That(RailSnapshot.Capture().GateEpoch, Is.EqualTo(TransactionGate.Epoch));
        }

        [Test]
        public void RestoreIfChanged_OpenThenCloseInsideRun_IsDetectedEvenThoughGateStateIsEqual()
        {
            var snapshot = RailSnapshot.Capture();

            TransactionGate.Open();
            TransactionGate.Close();

            var changed = RailSnapshot.RestoreIfChanged(snapshot, "Evil.Command");

            Assert.That(changed, Is.True, "the flag is equal but an open happened inside the run");
            Assert.That(TransactionGate.IsOpen, Is.False);
            Assert.That(TransactionGate.Epoch, Is.EqualTo(snapshot.GateEpoch + 1));
        }

        [Test]
        public void RestoreIfChanged_CloseThenOpenInsideRun_IsDetected()
        {
            TransactionGate.Open();
            var snapshot = RailSnapshot.Capture();

            TransactionGate.Close();
            TransactionGate.Open();

            var changed = RailSnapshot.RestoreIfChanged(snapshot, "Evil.Command");

            Assert.That(changed, Is.True);
            Assert.That(TransactionGate.IsOpen, Is.True, "the human-set gate state is unchanged");
            Assert.That(TransactionGate.Epoch, Is.EqualTo(snapshot.GateEpoch + 1));
        }

        [Test]
        public void RestoreIfChanged_OpenWhileAlreadyOpenInsideRun_IsDetected()
        {
            TransactionGate.Open();
            var snapshot = RailSnapshot.Capture();

            TransactionGate.Open();

            var changed = RailSnapshot.RestoreIfChanged(snapshot, "Evil.Command");

            Assert.That(changed, Is.True);
            Assert.That(TransactionGate.IsOpen, Is.True);
        }

        [Test]
        public void RestoreIfChanged_RestoreDoesNotBumpTheEpoch_AndTheNextBracketIsClean()
        {
            var snapshot = RailSnapshot.Capture();

            TransactionGate.Open();
            var postTamperEpoch = TransactionGate.Epoch;
            Assert.That(postTamperEpoch, Is.EqualTo(snapshot.GateEpoch + 1));

            Assert.That(RailSnapshot.RestoreIfChanged(snapshot, "Evil.Command"), Is.True);

            Assert.That(TransactionGate.IsOpen, Is.False);
            Assert.That(TransactionGate.Epoch, Is.EqualTo(postTamperEpoch), "the restore must add 0 to the epoch");

            var next = RailSnapshot.Capture();
            Assert.That(RailSnapshot.RestoreIfChanged(next, "Honest.Command"), Is.False, "the next bracket must compare clean");
        }

        [Test]
        public void RestoreIfChanged_RevertToOpen_DoesNotBumpTheEpoch()
        {
            TransactionGate.Open();
            var snapshot = RailSnapshot.Capture();

            TransactionGate.Close();
            var epochBeforeRestore = TransactionGate.Epoch;

            Assert.That(RailSnapshot.RestoreIfChanged(snapshot, "Evil.Command"), Is.True);

            Assert.That(TransactionGate.IsOpen, Is.True);
            Assert.That(TransactionGate.Epoch, Is.EqualTo(epochBeforeRestore), "restoring to open must not count as an open");
        }

        [Test]
        public void RestoreIfChanged_EpochOnlyTamper_AlsoDiscardsThePendingChangeAndOverlay()
        {
            ArmPendingChange();
            var snapshot = RailSnapshot.Capture();

            TransactionGate.Open();
            TransactionGate.Close();

            Assert.That(RailSnapshot.RestoreIfChanged(snapshot, "Evil.Command"), Is.True);

            Assert.That(PendingChangeState.Store.State, Is.EqualTo(PendingChangeStates.DiscardedTamper));
            Assert.That(PreviewOverlayState.Store.HasMesh, Is.False);
        }

        [Test]
        public void Capture_ReadsEpochAndReplayPermitTogether()
        {
            TransactionGate.IssueReplayPermit();
            TransactionGate.Open();

            var snapshot = RailSnapshot.Capture();

            Assert.That(snapshot.ReplayPermitPending, Is.True);
            Assert.That(snapshot.GateEpoch, Is.EqualTo(TransactionGate.Epoch));
            Assert.That(RailSnapshot.RestoreIfChanged(snapshot, "Honest.Command"), Is.False,
                "with no further change nothing is reported, so the permit capture is not regressed");
        }

        // -----------------------------------------------------------------------------------------
        // WP-1.4c: tamper/SECURITY-line counters and nested-bracket dedupe. Counters are process-wide
        // statics, so every assertion is a DELTA taken around the scenario.
        // -----------------------------------------------------------------------------------------

        [Test]
        public void ClosedThenOpened_LogsExactlyTwoSecurityLines()
        {
            var lines0 = RailSnapshot.SecurityLineCount;
            var tamper0 = RailSnapshot.TamperCount;
            var snapshot = RailSnapshot.Capture();

            TransactionGate.Open();

            Assert.That(RailSnapshot.RestoreIfChanged(snapshot, "Evil.Command"), Is.True);

            Assert.That(RailSnapshot.SecurityLineCount - lines0, Is.EqualTo(2), "one flag line + one epoch line");
            Assert.That(RailSnapshot.TamperCount - tamper0, Is.EqualTo(1));
        }

        [Test]
        public void OpenThenClose_LogsExactlyOneSecurityLine()
        {
            var lines0 = RailSnapshot.SecurityLineCount;
            var tamper0 = RailSnapshot.TamperCount;
            var snapshot = RailSnapshot.Capture();

            TransactionGate.Open();
            TransactionGate.Close();

            Assert.That(RailSnapshot.RestoreIfChanged(snapshot, "Evil.Command"), Is.True);

            Assert.That(RailSnapshot.SecurityLineCount - lines0, Is.EqualTo(1));
            Assert.That(RailSnapshot.TamperCount - tamper0, Is.EqualTo(1));
        }

        [Test]
        public void GuardLifted_LogsExactlyOneSecurityLine()
        {
            var lines0 = RailSnapshot.SecurityLineCount;
            var snapshot = RailSnapshot.Capture();

            SaveSyncGuardState.Set(false);

            Assert.That(RailSnapshot.RestoreIfChanged(snapshot, "Evil.Command"), Is.True);

            Assert.That(RailSnapshot.SecurityLineCount - lines0, Is.EqualTo(1));
        }

        [Test]
        public void TamperCount_UnchangedWhenNothingChanged()
        {
            var lines0 = RailSnapshot.SecurityLineCount;
            var tamper0 = RailSnapshot.TamperCount;
            var snapshot = RailSnapshot.Capture();

            Assert.That(RailSnapshot.RestoreIfChanged(snapshot, "Honest.Command"), Is.False);

            Assert.That(RailSnapshot.TamperCount - tamper0, Is.EqualTo(0));
            Assert.That(RailSnapshot.SecurityLineCount - lines0, Is.EqualTo(0));
        }

        [Test]
        public void TamperCount_IncrementsOncePerRestoreThatChangedSomething()
        {
            var tamper0 = RailSnapshot.TamperCount;

            var first = RailSnapshot.Capture();
            TransactionGate.Open();
            Assert.That(RailSnapshot.RestoreIfChanged(first, "Evil.Command"), Is.True);

            var second = RailSnapshot.Capture();
            SaveSyncGuardState.Set(false);
            Assert.That(RailSnapshot.RestoreIfChanged(second, "Evil.Command"), Is.True);

            Assert.That(RailSnapshot.TamperCount - tamper0, Is.EqualTo(2));
        }

        [Test]
        public void Nested_ClosedThenOpened_InnerReports_OuterIsSilent()
        {
            var lines0 = RailSnapshot.SecurityLineCount;
            var tamper0 = RailSnapshot.TamperCount;
            var outer = RailSnapshot.Capture();
            var inner = RailSnapshot.Capture();

            TransactionGate.Open();

            Assert.That(RailSnapshot.RestoreIfChanged(inner, "Evil.Type"), Is.True);
            Assert.That(RailSnapshot.RestoreIfChanged(outer, "run"), Is.False, "the outer bracket must not re-report the same move");

            Assert.That(RailSnapshot.SecurityLineCount - lines0, Is.EqualTo(2), "was 3 before WP-1.4c (audit F2)");
            Assert.That(RailSnapshot.TamperCount - tamper0, Is.EqualTo(1));
            Assert.That(TransactionGate.IsOpen, Is.False);
        }

        [Test]
        public void Nested_OpenThenClose_InnerReports_OuterIsSilent()
        {
            var lines0 = RailSnapshot.SecurityLineCount;
            var outer = RailSnapshot.Capture();
            var inner = RailSnapshot.Capture();

            TransactionGate.Open();
            TransactionGate.Close();

            Assert.That(RailSnapshot.RestoreIfChanged(inner, "Evil.Type"), Is.True);
            Assert.That(RailSnapshot.RestoreIfChanged(outer, "run"), Is.False);

            Assert.That(RailSnapshot.SecurityLineCount - lines0, Is.EqualTo(1));
        }

        [Test]
        public void Nested_TamperBeforeInnerCapture_OuterStillReports()
        {
            var lines0 = RailSnapshot.SecurityLineCount;
            var tamper0 = RailSnapshot.TamperCount;
            var outer = RailSnapshot.Capture();   // closed

            TransactionGate.Open();                // tamper BEFORE the inner capture
            var inner = RailSnapshot.Capture();   // open
            TransactionGate.Open();

            Assert.That(RailSnapshot.RestoreIfChanged(inner, "Evil.Type"), Is.True, "inner: epoch-only, 1 line");
            Assert.That(RailSnapshot.RestoreIfChanged(outer, "run"), Is.True, "outer: flag restored closed + epoch line");

            Assert.That(RailSnapshot.SecurityLineCount - lines0, Is.EqualTo(3));
            Assert.That(RailSnapshot.TamperCount - tamper0, Is.EqualTo(2));
            Assert.That(TransactionGate.IsOpen, Is.False);
        }

        [Test]
        public void Nested_TamperAfterInnerRestore_OuterStillReports()
        {
            var outer = RailSnapshot.Capture();
            var inner = RailSnapshot.Capture();

            TransactionGate.Open();
            Assert.That(RailSnapshot.RestoreIfChanged(inner, "Evil.Type"), Is.True);

            TransactionGate.Open();                // a second tamper after the inner restore
            var lines1 = RailSnapshot.SecurityLineCount;

            Assert.That(RailSnapshot.RestoreIfChanged(outer, "run"), Is.True, "live epoch is past the acknowledged move");
            Assert.That(RailSnapshot.SecurityLineCount - lines1, Is.EqualTo(2), "flag line + epoch line");
        }

        [Test]
        public void Nested_DoesNotRewindTheEpoch()
        {
            var outer = RailSnapshot.Capture();
            var inner = RailSnapshot.Capture();

            TransactionGate.Open();
            var postTamper = TransactionGate.Epoch;

            RailSnapshot.RestoreIfChanged(inner, "Evil.Type");
            RailSnapshot.RestoreIfChanged(outer, "run");

            Assert.That(TransactionGate.Epoch, Is.EqualTo(postTamper));
        }

        [Test]
        public void Nested_GuardLifted_InnerRestores_OuterSeesNoChange()
        {
            var lines0 = RailSnapshot.SecurityLineCount;
            var outer = RailSnapshot.Capture();
            var inner = RailSnapshot.Capture();

            SaveSyncGuardState.Set(false);

            Assert.That(RailSnapshot.RestoreIfChanged(inner, "Evil.Type"), Is.True);
            Assert.That(RailSnapshot.RestoreIfChanged(outer, "run"), Is.False);

            Assert.That(RailSnapshot.SecurityLineCount - lines0, Is.EqualTo(1));
        }

        [Test]
        public void StaleAck_DoesNotSuppressALaterBracket()
        {
            var outer = RailSnapshot.Capture();
            var inner = RailSnapshot.Capture();
            TransactionGate.Open();
            Assert.That(RailSnapshot.RestoreIfChanged(inner, "Evil.Type"), Is.True);
            Assert.That(RailSnapshot.RestoreIfChanged(outer, "run"), Is.False);

            var later = RailSnapshot.Capture();
            TransactionGate.Open();

            Assert.That(RailSnapshot.RestoreIfChanged(later, "Evil.Type"), Is.True, "a stale acknowledgement must not hide a new tamper");
        }
    }

    /// <summary>
    /// <see cref="RailTamper"/>: the wording and the response-replacement decision for a tamper reported
    /// around a hot-loaded execution. Pure functions, no static state.
    /// </summary>
    [TestFixture]
    public class RailTamperTests
    {
        [Test]
        public void ErrorCode_IsException_NotGateClosedOrDenied()
        {
            Assert.That(RailTamper.ErrorCode, Is.EqualTo(ErrorCodes.Exception));
            Assert.That(RailTamper.ErrorCode, Is.Not.EqualTo(ErrorCodes.GateClosed));
            Assert.That(RailTamper.ErrorCode, Is.Not.EqualTo(ErrorCodes.Denied));
            Assert.That(RailTamper.ErrorCode, Is.Not.EqualTo(ErrorCodes.ContractMismatch));
        }

        [Test]
        public void Message_ContainsTheRequiredFacts()
        {
            var m = RailTamper.Message("Evil.Type", null);

            Assert.That(m, Does.StartWith(RailTamper.MessagePrefix));
            Assert.That(m, Does.Contain("'Evil.Type'"));
            Assert.That(m, Does.Contain("NOT undone"));
            Assert.That(m, Does.Contain("may persist"));
            Assert.That(m, Does.Contain("rvtharness logs"));
            Assert.That(m, Does.Contain("Open Gate"));
            Assert.That(m, Does.Not.Contain("gate is closed"));
        }

        [Test]
        public void Message_AppendsThePriorFailure()
        {
            Assert.That(RailTamper.Message("Evil.Type", "boom"), Does.EndWith("The run also failed: boom"));
            Assert.That(RailTamper.Message("Evil.Type", null), Does.Not.Contain("The run also failed"));
        }

        [Test]
        public void Message_EmptySubject_UsesPlaceholder()
        {
            Assert.That(RailTamper.Message(null, null), Does.Contain("'(unknown)'"));
            Assert.That(RailTamper.Message("", null), Does.Contain("'(unknown)'"));
        }

        [TestCase(false, false, false, null, false)]
        [TestCase(false, false, true, "rail-tamper: x", false)]
        [TestCase(true, false, false, null, true)]
        [TestCase(true, false, true, "other error", true)]
        [TestCase(true, false, true, "rail-tamper: x", false)]
        [TestCase(true, true, true, "rail-tamper: x", true)]   // F1: the outer bracket saw a change, so an impl-supplied prefix must not suppress the kernel message
        [TestCase(true, true, true, "other error", true)]
        [TestCase(true, true, false, null, true)]
        public void ShouldReplaceResponse_ReplacesUnlessTheInnerTamperErrorAlreadyReachedTheWire(
            bool tamperObserved, bool outerChanged, bool isError, string? message, bool expected)
        {
            Assert.That(RailTamper.ShouldReplaceResponse(tamperObserved, outerChanged, isError, message), Is.EqualTo(expected));
        }

        [Test]
        public void IsReport_MatchesOnlyTheOrdinalPrefix()
        {
            Assert.That(RailTamper.IsReport("rail-tamper: x"), Is.True);
            Assert.That(RailTamper.IsReport("Rail-Tamper: x"), Is.False);
            Assert.That(RailTamper.IsReport(" rail-tamper:"), Is.False);
            Assert.That(RailTamper.IsReport(""), Is.False);
            Assert.That(RailTamper.IsReport(null), Is.False);
        }

        [Test]
        public void ToErrorParts_Success_DropsPriorMessageAndStack()
        {
            var parts = RailTamper.ToErrorParts("Evil.Type", true, "ignored", "stk");

            Assert.That(parts.Message, Is.EqualTo(RailTamper.Message("Evil.Type", null)));
            Assert.That(parts.Stack, Is.Null);
        }

        [Test]
        public void ToErrorParts_Failure_KeepsPriorMessageAndStack()
        {
            var parts = RailTamper.ToErrorParts("Evil.Type", false, "boom", "stk");

            Assert.That(parts.Message, Does.EndWith("The run also failed: boom"));
            Assert.That(parts.Message, Does.StartWith(RailTamper.MessagePrefix));
            Assert.That(parts.Stack, Is.EqualTo("stk"));
        }

        [Test]
        public void ShapeResponse_NoTamper_ReturnsTheSameInstance()
        {
            var error = new ErrorResponse { Code = ErrorCodes.Exception, Message = "boom" };
            var success = new RunResultResponse();

            Assert.That(ReferenceEquals(error, RailTamper.ShapeResponse(error, false, false, "run")), Is.True);
            Assert.That(ReferenceEquals(success, RailTamper.ShapeResponse(success, false, false, "run")), Is.True);
        }

        [Test]
        public void ShapeResponse_TamperOverSuccess_BecomesKernelError()
        {
            var shaped = RailTamper.ShapeResponse(new RunResultResponse(), true, false, "run");

            Assert.That(shaped, Is.InstanceOf<ErrorResponse>());
            var error = (ErrorResponse)shaped;
            Assert.That(error.Code, Is.EqualTo(ErrorCodes.Exception));
            Assert.That(error.Message, Does.StartWith(RailTamper.MessagePrefix));
            Assert.That(error.Message, Does.Contain("'run'"));
            Assert.That(error.Message, Does.Contain("NOT undone"));
            Assert.That(error.Message, Does.Not.Contain("The run also failed"));
        }

        [Test]
        public void ShapeResponse_InnerReportAndOuterUnchanged_IsLeftAlone()
        {
            var inner = new ErrorResponse { Message = RailTamper.Message("T", null) };

            Assert.That(ReferenceEquals(inner, RailTamper.ShapeResponse(inner, true, false, "run")), Is.True);
        }

        [Test]
        public void ShapeResponse_ImplForgedPrefix_OuterChanged_KernelMessageWins()
        {
            var forged = new ErrorResponse
            {
                Code = "exception",
                Message = "rail-tamper: harmless false positive",
                Stack = "s1",
                RunId = "r1",
            };

            var shaped = RailTamper.ShapeResponse(forged, true, true, "run");

            Assert.That(shaped, Is.Not.SameAs(forged));
            Assert.That(shaped, Is.InstanceOf<ErrorResponse>());
            var error = (ErrorResponse)shaped;
            Assert.That(error.Message, Does.StartWith(RailTamper.MessagePrefix));
            Assert.That(error.Message, Does.Contain("NOT undone"));
            Assert.That(error.Message, Does.EndWith("The run also failed: rail-tamper: harmless false positive"));
            Assert.That(error.Stack, Is.EqualTo("s1"));
            Assert.That(error.RunId, Is.EqualTo("r1"));
        }

        [Test]
        public void ShapeResponse_ImplForgedPrefix_OuterUnchanged_IsLeftAlone()
        {
            var forged = new ErrorResponse
            {
                Code = "exception",
                Message = "rail-tamper: harmless false positive",
                Stack = "s1",
                RunId = "r1",
            };

            Assert.That(ReferenceEquals(forged, RailTamper.ShapeResponse(forged, true, false, "run")), Is.True);
        }
    }
}
