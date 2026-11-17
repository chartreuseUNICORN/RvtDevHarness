using System.Linq;
using System.Reflection;
using NUnit.Framework;
using RvtDevHarness.Shim;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// The gate is process-wide static state (it lives for the life of a Revit session), so every test
    /// here restores it to the closed default in SetUp and TearDown; leaving it open would silently
    /// weaken any later test that asserts the closed-by-default behaviour.
    /// </summary>
    [TestFixture]
    public class TransactionGateTests
    {
        [SetUp]
        public void SetUp() => TransactionGate.Close();

        [TearDown]
        public void TearDown() => TransactionGate.Close();

        [Test]
        public void IsOpen_IsFalse_ByDefault()
        {
            Assert.That(TransactionGate.IsOpen, Is.False);
        }

        [Test]
        public void Open_OpensTheGate()
        {
            TransactionGate.Open();

            Assert.That(TransactionGate.IsOpen, Is.True);
        }

        [Test]
        public void Close_ClosesTheGate()
        {
            TransactionGate.Open();
            TransactionGate.Close();

            Assert.That(TransactionGate.IsOpen, Is.False);
        }

        [Test]
        public void Open_IsIdempotent()
        {
            TransactionGate.Open();
            TransactionGate.Open();

            Assert.That(TransactionGate.IsOpen, Is.True);
        }

        [Test]
        public void Close_IsIdempotent()
        {
            TransactionGate.Close();
            TransactionGate.Close();

            Assert.That(TransactionGate.IsOpen, Is.False);
        }

        // -----------------------------------------------------------------------------------------
        // One-shot replay permit (change preview, design §7). SetUp/TearDown call Close(), which also
        // revokes any unconsumed permit, so every test here starts and ends with no permit armed.
        // -----------------------------------------------------------------------------------------

        [Test]
        public void ReplayPermit_IsNotPending_ByDefault()
        {
            Assert.That(TransactionGate.ReplayPermitPending, Is.False);
        }

        [Test]
        public void TryConsumeReplayPermit_WithoutAnIssue_IsRefused()
        {
            Assert.That(TransactionGate.TryConsumeReplayPermit(), Is.False,
                "a replay must never run without a permit a human issued.");
        }

        [Test]
        public void IssueReplayPermit_ThenConsume_SucceedsExactlyOnce()
        {
            TransactionGate.IssueReplayPermit();
            Assert.That(TransactionGate.ReplayPermitPending, Is.True);

            Assert.That(TransactionGate.TryConsumeReplayPermit(), Is.True, "the first consume takes the permit");
            Assert.That(TransactionGate.ReplayPermitPending, Is.False, "consuming must clear the permit");
            Assert.That(TransactionGate.TryConsumeReplayPermit(), Is.False, "a second replay needs a second human click");
            Assert.That(TransactionGate.TryConsumeReplayPermit(), Is.False);
        }

        [Test]
        public void IssueReplayPermit_Twice_StillBuysOnlyOneReplay()
        {
            // A double click on Accept must not buy two replays: the permit is a flag, not a counter.
            TransactionGate.IssueReplayPermit();
            TransactionGate.IssueReplayPermit();

            Assert.That(TransactionGate.TryConsumeReplayPermit(), Is.True);
            Assert.That(TransactionGate.TryConsumeReplayPermit(), Is.False);
        }

        [Test]
        public void Close_RevokesAnUnconsumedPermit()
        {
            TransactionGate.IssueReplayPermit();

            TransactionGate.Close();

            Assert.That(TransactionGate.ReplayPermitPending, Is.False);
            Assert.That(TransactionGate.TryConsumeReplayPermit(), Is.False,
                "closing the gate is the human's stop button; a permit must not survive it.");
        }

        [Test]
        public void RevokeReplayPermit_DestroysThePermitAndNeverGrantsOne()
        {
            TransactionGate.RevokeReplayPermit("no permit armed");
            Assert.That(TransactionGate.ReplayPermitPending, Is.False, "revoking when nothing is armed must not arm one");

            TransactionGate.IssueReplayPermit();
            TransactionGate.RevokeReplayPermit("tamper");

            Assert.That(TransactionGate.ReplayPermitPending, Is.False);
            Assert.That(TransactionGate.TryConsumeReplayPermit(), Is.False);
        }

        [Test]
        public void ReplayPermit_IsIndependentOfTheGatesOpenClosedState()
        {
            // The permit is NOT "open the gate for a moment": issuing and consuming one must leave the
            // global gate exactly where the human left it, in both positions.
            TransactionGate.IssueReplayPermit();
            Assert.That(TransactionGate.IsOpen, Is.False, "issuing a permit must not open the gate");

            Assert.That(TransactionGate.TryConsumeReplayPermit(), Is.True);
            Assert.That(TransactionGate.IsOpen, Is.False, "consuming a permit must not open the gate");

            TransactionGate.Open();
            TransactionGate.IssueReplayPermit();
            Assert.That(TransactionGate.TryConsumeReplayPermit(), Is.True);
            Assert.That(TransactionGate.IsOpen, Is.True, "consuming a permit must not close an open gate either");
        }

        [Test]
        public void Open_DoesNotIssueAPermit()
        {
            TransactionGate.Open();

            Assert.That(TransactionGate.ReplayPermitPending, Is.False);
            Assert.That(TransactionGate.TryConsumeReplayPermit(), Is.False,
                "an open gate is not consent to replay a specific previewed change.");
        }

        // -----------------------------------------------------------------------------------------
        // Open-epoch (WP-1.4a). The epoch is process-wide and monotonic, so tests compare deltas.
        // -----------------------------------------------------------------------------------------

        [Test]
        public void Epoch_IncrementsOnEveryOpen_IncludingWhileAlreadyOpen()
        {
            var e = TransactionGate.Epoch;

            TransactionGate.Open();
            Assert.That(TransactionGate.Epoch, Is.EqualTo(e + 1));

            TransactionGate.Open();
            Assert.That(TransactionGate.Epoch, Is.EqualTo(e + 2));
        }

        [Test]
        public void Epoch_IsNotChangedByClose()
        {
            TransactionGate.Open();
            var e = TransactionGate.Epoch;

            TransactionGate.Close();
            TransactionGate.Close();

            Assert.That(TransactionGate.Epoch, Is.EqualTo(e));
        }

        [Test]
        public void Epoch_NeverDecrements_AcrossOpenCloseCycles()
        {
            for (var i = 0; i < 5; i++)
            {
                var before = TransactionGate.Epoch;

                TransactionGate.Open();
                var afterOpen = TransactionGate.Epoch;
                Assert.That(afterOpen, Is.GreaterThan(before));

                TransactionGate.Close();
                Assert.That(TransactionGate.Epoch, Is.EqualTo(afterOpen));
            }
        }

        [Test]
        public void RestoreGateClosed_ClosesAnOpenGate_RevokesThePermit_AndNeverChangesTheEpoch()
        {
            TransactionGate.Open();
            TransactionGate.IssueReplayPermit();
            var e = TransactionGate.Epoch;

            TransactionGate.RestoreGateClosed();

            Assert.That(TransactionGate.IsOpen, Is.False);
            Assert.That(TransactionGate.ReplayPermitPending, Is.False, "it goes through Close, which revokes the permit");
            Assert.That(TransactionGate.Epoch, Is.EqualTo(e));
        }

        [Test]
        public void RestoreGateClosed_OnAClosedGate_StaysClosed()
        {
            var e = TransactionGate.Epoch;

            TransactionGate.RestoreGateClosed();

            Assert.That(TransactionGate.IsOpen, Is.False);
            Assert.That(TransactionGate.Epoch, Is.EqualTo(e));
        }

        [Test]
        public void OpenIsNotPublic_AndTheRailRestoreIsNotPublic_AndTheEpochFreeOpenerIsGone()
        {
            var type = typeof(TransactionGate);

            Assert.That(type.GetMethod("Open", BindingFlags.Public | BindingFlags.Static), Is.Null,
                "Open must not be reachable by public-binding reflection");
            Assert.That(type.GetMethod("Open", BindingFlags.NonPublic | BindingFlags.Static), Is.Not.Null);

            Assert.That(type.GetMethod("RestoreGateClosed", BindingFlags.Public | BindingFlags.Static), Is.Null);
            Assert.That(type.GetMethod("RestoreGateClosed", BindingFlags.NonPublic | BindingFlags.Static), Is.Not.Null);

            // The tamper rail never restores toward open, so the old epoch-free opener RestoreGateState(bool) is gone:
            // no member of TransactionGate takes a bool and can set the flag without the epoch.
            Assert.That(type.GetMethod("RestoreGateState", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static), Is.Null);
            Assert.That(type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly)
                    .Where(m => m.GetParameters().Any(p => p.ParameterType == typeof(bool)))
                    .Select(m => m.Name),
                Is.Empty);
        }
    }
}
