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
    }
}
