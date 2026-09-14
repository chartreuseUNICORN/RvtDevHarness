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
    }
}
