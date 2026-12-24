using System;
using System.Reflection;
using NUnit.Framework;
using RvtDevHarness.Shim;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// The startup-only rail openers that apply startup.json: <see cref="TransactionGate.OpenAtStartup"/> and
    /// <see cref="SaveSyncGuardState.TryLiftAtStartup"/> (the flag half of <c>SaveSyncGuard.AllowAtStartup</c>,
    /// which subscribes Revit events and cannot be linked here), behind the one-shot <see cref="StartupRailSeal"/>.
    ///
    /// The gate, the guard flag and the seal are process-wide statics, so every test puts all three back to the
    /// state the other fixtures assume (gate closed, guard armed, seal open) in SetUp and TearDown.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class StartupRailOpenerTests
    {
        [SetUp]
        public void SetUp() => RestoreDefaults();

        [TearDown]
        public void TearDown() => RestoreDefaults();

        private static void RestoreDefaults()
        {
            TransactionGate.Close();
            SaveSyncGuardState.Set(true);
            RailSnapshot.SetRailsChangedListener(null);
            PendingChangeState.Store.Clear();
            PreviewOverlayState.Store.Clear();
            StartupRailSeal.ResetForTests();
        }

        // ---- the seal itself ----

        [Test]
        public void Seal_IsOneWay_AndReportsOnlyTheSealingCall()
        {
            Assert.That(StartupRailSeal.IsSealed, Is.False);

            Assert.That(StartupRailSeal.Seal(), Is.True, "the first call seals");
            Assert.That(StartupRailSeal.IsSealed, Is.True);
            Assert.That(StartupRailSeal.Seal(), Is.False, "a second call changes nothing");
            Assert.That(StartupRailSeal.IsSealed, Is.True);
        }

        [Test]
        public void TryApplyBeforeSeal_RunsOnlyWhileUnsealed()
        {
            var runs = 0;

            Assert.That(StartupRailSeal.TryApplyBeforeSeal(() => runs++), Is.True);
            StartupRailSeal.Seal();
            Assert.That(StartupRailSeal.TryApplyBeforeSeal(() => runs++), Is.False);

            Assert.That(runs, Is.EqualTo(1));
            Assert.That(StartupRailSeal.TryApplyBeforeSeal(null!), Is.False, "a null apply is refused, not run");
        }

        // ---- the gate ----

        [Test]
        public void OpenAtStartup_OpensTheGate_AndIncrementsTheEpochExactlyOnce()
        {
            var epoch = TransactionGate.Epoch;

            Assert.That(TransactionGate.OpenAtStartup("C:\\x\\startup.json"), Is.True);

            Assert.That(TransactionGate.IsOpen, Is.True);
            Assert.That(TransactionGate.Epoch, Is.EqualTo(epoch + 1), "the same epoch step the ribbon opener makes");
            Assert.That(TransactionGate.ReplayPermitPending, Is.False, "a startup open is not a replay permit");
        }

        [Test]
        public void OpenAtStartup_AfterTheSeal_IsRefused_AndChangesNeitherTheFlagNorTheEpoch()
        {
            StartupRailSeal.Seal();
            var epoch = TransactionGate.Epoch;

            Assert.That(TransactionGate.OpenAtStartup("C:\\x\\startup.json"), Is.False);

            Assert.That(TransactionGate.IsOpen, Is.False);
            Assert.That(TransactionGate.Epoch, Is.EqualTo(epoch));
        }

        [Test]
        public void OpenAtStartup_AfterTheSeal_IsRefused_EvenAfterAnEarlierStartupOpen()
        {
            TransactionGate.OpenAtStartup("first");
            StartupRailSeal.Seal();
            TransactionGate.Close(); // the human's click
            var epoch = TransactionGate.Epoch;

            Assert.That(TransactionGate.OpenAtStartup("second"), Is.False);

            Assert.That(TransactionGate.IsOpen, Is.False, "the human's close stands");
            Assert.That(TransactionGate.Epoch, Is.EqualTo(epoch));
        }

        [Test]
        public void ABracketCapturedAfterOpenAtStartup_DoesNotRevertTheOpenGate()
        {
            TransactionGate.OpenAtStartup("C:\\x\\startup.json");
            StartupRailSeal.Seal();
            var epoch = TransactionGate.Epoch;

            var snapshot = RailSnapshot.Capture();
            Assert.That(RailSnapshot.RestoreIfChanged(snapshot, "Honest.Command"), Is.False, "the startup-open gate is the bracket's baseline");

            Assert.That(TransactionGate.IsOpen, Is.True);
            Assert.That(TransactionGate.Epoch, Is.EqualTo(epoch), "no epoch move inside the bracket, so PySandbox's epoch check sees one value");
        }

        [Test]
        public void ABracketAfterOpenAtStartup_StillKeepsAClose_AndStillRevertsAReopenAfterAHumanClose()
        {
            TransactionGate.OpenAtStartup("C:\\x\\startup.json");
            StartupRailSeal.Seal();

            // A hot-loaded run that closes a gate which started open: less permissive, kept.
            var first = RailSnapshot.Capture();
            TransactionGate.Close();
            RailSnapshot.RestoreIfChanged(first, "Closing.Command");
            Assert.That(TransactionGate.IsOpen, Is.False, "a close of a startup-open gate is kept");

            // A hot-loaded run that re-opens it after that: more permissive, reverted.
            var second = RailSnapshot.Capture();
            TransactionGate.Open();
            Assert.That(RailSnapshot.RestoreIfChanged(second, "Evil.Command"), Is.True);
            Assert.That(TransactionGate.IsOpen, Is.False, "a re-open inside a bracket is reverted");
        }

        [Test]
        public void AnUnbracketedCloseAfterOpenAtStartup_ThenABracketedOpen_IsReverted()
        {
            TransactionGate.OpenAtStartup("C:\\x\\startup.json");
            StartupRailSeal.Seal();

            // The human closes the startup-open gate from the ribbon: outside any bracket.
            TransactionGate.Close();
            Assert.That(TransactionGate.IsOpen, Is.False);

            // A hot-loaded run then opens it: more permissive than the bracket's (closed) baseline, reverted.
            var snapshot = RailSnapshot.Capture();
            TransactionGate.Open();
            Assert.That(RailSnapshot.RestoreIfChanged(snapshot, "Evil.Command"), Is.True);
            Assert.That(TransactionGate.IsOpen, Is.False, "the human's close stands");
        }

        [Test]
        public void PySandboxDecision_AfterOpenAtStartup_KeepsARunThatAskedToKeep()
        {
            // The literal case: a fresh process whose only open was the startup apply (epoch 1 at start and end).
            Assert.That(PySandboxDecision.Decide(new PyDecisionInput(
                keepRequested: true, gateOpenAtStart: true, gateOpenAtEnd: true,
                epochAtStart: 1, epochAtEnd: 1, railsTampered: false, hostFailed: false)), Is.EqualTo(PyVerdict.Keep));

            // The same, read from the real gate state after OpenAtStartup (the epoch is process-wide and monotonic,
            // so its absolute value depends on earlier tests; what matters is that it does not move during the run).
            TransactionGate.OpenAtStartup("C:\\x\\startup.json");
            StartupRailSeal.Seal();
            var epochAtStart = TransactionGate.Epoch;
            var gateAtStart = TransactionGate.IsOpen;
            var epochAtEnd = TransactionGate.Epoch;
            var gateAtEnd = TransactionGate.IsOpen;

            Assert.That(PySandboxDecision.Decide(new PyDecisionInput(
                true, gateAtStart, gateAtEnd, epochAtStart, epochAtEnd, railsTampered: false, hostFailed: false)), Is.EqualTo(PyVerdict.Keep));
            Assert.That(PySandboxDecision.Decide(new PyDecisionInput(
                false, gateAtStart, gateAtEnd, epochAtStart, epochAtEnd, railsTampered: false, hostFailed: false)), Is.EqualTo(PyVerdict.Rollback),
                "without a keep request it still rolls back");
        }

        // ---- the guard ----

        [Test]
        public void TryLiftAtStartup_LiftsTheGuard()
        {
            Assert.That(SaveSyncGuardState.TryLiftAtStartup(), Is.True);

            Assert.That(SaveSyncGuardState.IsActive, Is.False);
        }

        [Test]
        public void TryLiftAtStartup_AfterTheSeal_IsRefused_AndLeavesTheGuardArmed()
        {
            StartupRailSeal.Seal();

            Assert.That(SaveSyncGuardState.TryLiftAtStartup(), Is.False);

            Assert.That(SaveSyncGuardState.IsActive, Is.True);
        }

        [Test]
        public void ABracketCapturedAfterTryLiftAtStartup_DoesNotReArmTheGuard()
        {
            SaveSyncGuardState.TryLiftAtStartup();
            StartupRailSeal.Seal();

            var snapshot = RailSnapshot.Capture();
            Assert.That(RailSnapshot.RestoreIfChanged(snapshot, "Honest.Command"), Is.False);

            Assert.That(SaveSyncGuardState.IsActive, Is.False, "the startup-lifted guard is the bracket's baseline");
        }

        [Test]
        public void ABracketAfterTryLiftAtStartup_StillKeepsAReArm_AndRevertsALiftAfterIt()
        {
            SaveSyncGuardState.TryLiftAtStartup();
            StartupRailSeal.Seal();

            var first = RailSnapshot.Capture();
            SaveSyncGuardState.Set(true);
            RailSnapshot.RestoreIfChanged(first, "Arming.Command");
            Assert.That(SaveSyncGuardState.IsActive, Is.True, "re-arming is less permissive: kept");

            var second = RailSnapshot.Capture();
            SaveSyncGuardState.Set(false);
            Assert.That(RailSnapshot.RestoreIfChanged(second, "Evil.Command"), Is.True);
            Assert.That(SaveSyncGuardState.IsActive, Is.True, "a lift inside a bracket is reverted");
        }

        // ---- surface hygiene ----

        [Test]
        public void TheStartupOpenersAndTheSeal_AreNotPublic()
        {
            Assert.That(typeof(TransactionGate).GetMethod("OpenAtStartup", BindingFlags.Public | BindingFlags.Static), Is.Null);
            Assert.That(typeof(TransactionGate).GetMethod("OpenAtStartup", BindingFlags.NonPublic | BindingFlags.Static), Is.Not.Null);
            Assert.That(typeof(SaveSyncGuardState).GetMethod("TryLiftAtStartup", BindingFlags.Public | BindingFlags.Static), Is.Null);
            Assert.That(typeof(SaveSyncGuardState).GetMethod("TryLiftAtStartup", BindingFlags.NonPublic | BindingFlags.Static), Is.Not.Null);
            Assert.That(typeof(StartupRailSeal).IsPublic, Is.False);
            Assert.That(typeof(HarnessStartupConfig).IsPublic, Is.False);
        }
    }
}
