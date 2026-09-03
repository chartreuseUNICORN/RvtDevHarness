using NUnit.Framework;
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
            TransactionGate.Close();
            SaveSyncGuardState.Set(true);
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
    }
}
