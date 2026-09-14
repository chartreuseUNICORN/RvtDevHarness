using NUnit.Framework;
using RvtDevHarness.Protocol;
using RvtDevHarness.Shim;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// The pure binding decision shared by the net48 session-wide ProtocolBinder and BOTH loaders'
    /// Protocol special-case: answer for exactly one simple name, with the process's ALREADY-LOADED
    /// Protocol assembly, and never for anything else — RvtDevHarness.Shim in particular must stay
    /// unresolvable (resolving it would ease the reflection attack RailSnapshot documents).
    /// </summary>
    [TestFixture]
    public class ProtocolBinderLogicTests
    {
        [Test]
        public void Resolve_SimpleName_ReturnsTheLoadedProtocolAssembly()
        {
            Assert.That(ProtocolBinderLogic.Resolve("RvtDevHarness.Protocol"),
                Is.SameAs(typeof(ProtocolConstants).Assembly));
        }

        [Test]
        public void Resolve_FullDisplayName_ReturnsTheLoadedProtocolAssembly()
        {
            var fullName = typeof(ProtocolConstants).Assembly.FullName!;
            Assert.That(fullName, Does.Contain(","), "Expected a full display name with version/culture/key.");
            Assert.That(ProtocolBinderLogic.Resolve(fullName), Is.SameAs(typeof(ProtocolConstants).Assembly));
        }

        [Test]
        public void Resolve_IsCaseInsensitiveOnTheSimpleName()
        {
            Assert.That(ProtocolBinderLogic.Resolve("rvtdevharness.protocol"),
                Is.SameAs(typeof(ProtocolConstants).Assembly));
        }

        [Test]
        public void Resolve_NeverAnswersForTheShim()
        {
            Assert.That(ProtocolBinderLogic.Resolve("RvtDevHarness.Shim"), Is.Null);
            Assert.That(ProtocolBinderLogic.Resolve("RvtDevHarness.Shim, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null"), Is.Null);
        }

        [Test]
        public void Resolve_NeverAnswersForNearMissesOrOtherAssemblies()
        {
            Assert.That(ProtocolBinderLogic.Resolve("RvtDevHarness.Protocol.Extra"), Is.Null);
            Assert.That(ProtocolBinderLogic.Resolve("RvtDevHarness.Protocols"), Is.Null);
            Assert.That(ProtocolBinderLogic.Resolve("Newtonsoft.Json"), Is.Null);
            Assert.That(ProtocolBinderLogic.Resolve("RevitAPI"), Is.Null);
        }

        [Test]
        public void Resolve_NullOrEmpty_ReturnsNull()
        {
            Assert.That(ProtocolBinderLogic.Resolve(null), Is.Null);
            Assert.That(ProtocolBinderLogic.Resolve(string.Empty), Is.Null);
            Assert.That(ProtocolBinderLogic.Resolve("   "), Is.Null);
        }

        [Test]
        public void Resolve_GarbageFullName_DoesNotThrow()
        {
            Assert.DoesNotThrow(() => ProtocolBinderLogic.Resolve("RvtDevHarness.Protocol, Version=not-a-version, ,,,"));
            Assert.DoesNotThrow(() => ProtocolBinderLogic.Resolve(", , ="));
            Assert.That(ProtocolBinderLogic.Resolve(", , ="), Is.Null);
        }
    }
}
