using System;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using RvtDevHarness.Shim;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// Revit-free coverage of <see cref="PythonBridge"/> (WP-1.5a, link-compiled): the only kernel type
    /// Python code calls. Process-wide static state (liveness, the registry, and the gate/guard it reads),
    /// so every test resets the bridge AND restores the closed gate / armed guard in SetUp and TearDown,
    /// same discipline as <see cref="TransactionGateTests"/>: leaving the bridge live or the gate open would
    /// silently weaken any later test that asserts the defaults.
    /// </summary>
    [TestFixture]
    public class PythonBridgeTests
    {
        private static readonly Func<string, string, string, string> Echo = (op, json, runId) => json;

        [SetUp]
        public void SetUp() => RestoreDefaults();

        [TearDown]
        public void TearDown() => RestoreDefaults();

        private static void RestoreDefaults()
        {
            PythonBridge.ResetForTests();
            TransactionGate.Close();
            SaveSyncGuardState.Set(true);
        }

        [Test]
        public void PublicSurface_IsExactlyTheFiveMembers()
        {
            var type = typeof(PythonBridge);
            var names = type
                .GetMembers(BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Select(m => m.Name)
                .ToHashSet(StringComparer.Ordinal);

            Assert.That(names, Is.EquivalentTo(new[]
            {
                "RegisterPythonHost", "IsLive", "GateIsOpen", "GuardIsArmed", "GateEpoch",
                "get_IsLive", "get_GateIsOpen", "get_GuardIsArmed", "get_GateEpoch",
            }));
            Assert.That(type.IsAbstract && type.IsSealed, Is.True, "PythonBridge must be a static class.");
            Assert.That(type.GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance), Is.Empty);
            Assert.That(
                type.GetProperties(BindingFlags.Public | BindingFlags.Static).Where(p => p.CanWrite || p.SetMethod != null),
                Is.Empty,
                "No public setter on any read-only view.");
        }

        [Test]
        public void NotLive_RegisterRefused_ReturnsFalse_RegistryEmpty()
        {
            Assert.That(PythonBridge.IsLive, Is.False);

            Assert.That(PythonBridge.RegisterPythonHost(Echo, "IronPython 3.4|C:\\ext\\a"), Is.False);
            Assert.That(PythonBridge.Registry.Current, Is.Null);
        }

        [Test]
        public void NotLive_ReadViewsAreSafeDefaults()
        {
            TransactionGate.Open();
            SaveSyncGuardState.Set(false);

            Assert.That(PythonBridge.IsLive, Is.False);
            Assert.That(PythonBridge.GateIsOpen, Is.False);
            Assert.That(PythonBridge.GuardIsArmed, Is.True);
            Assert.That(PythonBridge.GateEpoch, Is.EqualTo(0));
        }

        [Test]
        public void Live_Register_ReturnsTrue_RegistryHoldsIt_IdentityParsed()
        {
            PythonBridge.MarkLive();
            var before = DateTime.UtcNow;

            Assert.That(PythonBridge.RegisterPythonHost(Echo, "IronPython 3.4|C:\\ext\\a.extension"), Is.True);

            var current = PythonBridge.Registry.Current;
            Assert.That(current, Is.Not.Null);
            Assert.That(current!.Dispatch, Is.SameAs(Echo));
            Assert.That(current.Identity.Engine, Is.EqualTo("IronPython 3.4"));
            Assert.That(current.Identity.ExtensionPath, Is.EqualTo("C:\\ext\\a.extension"));
            Assert.That(current.Identity.RegisteredAtUtc, Is.InRange(before, DateTime.UtcNow));
        }

        [Test]
        public void Live_Register_Replacement_LastWins()
        {
            PythonBridge.MarkLive();
            Func<string, string, string, string> second = (op, json, runId) => op;

            Assert.That(PythonBridge.RegisterPythonHost(Echo, "IronPython 3.4|C:\\ext\\a"), Is.True);
            Assert.That(PythonBridge.RegisterPythonHost(second, "CPython 3.12|C:\\ext\\b"), Is.True);

            Assert.That(PythonBridge.Registry.Current!.Dispatch, Is.SameAs(second));
            Assert.That(PythonBridge.Registry.Current.Identity.Engine, Is.EqualTo("CPython 3.12"));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void Live_Register_NullDelegate_ReturnsFalse_NeverThrows(bool withIdentity)
        {
            PythonBridge.MarkLive();
            bool result = true;

            Assert.DoesNotThrow(() => result = PythonBridge.RegisterPythonHost(null, withIdentity ? "IronPython 3.4|C:\\ext\\a" : null));

            Assert.That(result, Is.False);
            Assert.That(PythonBridge.Registry.Current, Is.Null);
        }

        [Test]
        public void Live_Register_EmptyIdentity_ReturnsFalse()
        {
            PythonBridge.MarkLive();

            Assert.That(PythonBridge.RegisterPythonHost(Echo, "   "), Is.False);
            Assert.That(PythonBridge.Registry.Current, Is.Null);
        }

        [Test]
        public void Live_Register_HostileMegabyteIdentity_BoundedAndNoThrow()
        {
            PythonBridge.MarkLive();
            var chunk = "e\r\n\0\u2028\u2029\u0085\u007F";
            var hostile = string.Concat(Enumerable.Repeat(chunk, (1024 * 1024) / chunk.Length)) + "|" +
                          string.Concat(Enumerable.Repeat(chunk, (1024 * 1024) / chunk.Length));
            bool result = false;

            Assert.DoesNotThrow(() => result = PythonBridge.RegisterPythonHost(Echo, hostile));

            Assert.That(result, Is.True);
            var identity = PythonBridge.Registry.Current!.Identity;
            Assert.That(identity.Engine.Length, Is.LessThanOrEqualTo(64));
            Assert.That(identity.ExtensionPath.Length, Is.LessThanOrEqualTo(260));
            foreach (var field in new[] { identity.Engine, identity.ExtensionPath })
            {
                Assert.That(field.Any(c => c < 0x20 || c == '\u007F' || c == '\u0085' || c == '\u2028' || c == '\u2029'), Is.False);
            }
        }

        [Test]
        public void Live_ReadViews_ReflectTransactionGate()
        {
            PythonBridge.MarkLive();

            Assert.That(PythonBridge.GateIsOpen, Is.False);
            var epochBefore = PythonBridge.GateEpoch;
            Assert.That(epochBefore, Is.EqualTo(TransactionGate.Epoch));

            TransactionGate.Open();

            Assert.That(PythonBridge.GateIsOpen, Is.True);
            Assert.That(PythonBridge.GateEpoch, Is.EqualTo(epochBefore + 1));

            Assert.That(PythonBridge.GuardIsArmed, Is.True);
            SaveSyncGuardState.Set(false);
            Assert.That(PythonBridge.GuardIsArmed, Is.EqualTo(SaveSyncGuardState.IsActive));
            Assert.That(PythonBridge.GuardIsArmed, Is.False);
        }

        [Test]
        public void MarkStopped_RefusesAgain_AndClearsTheRegistry()
        {
            PythonBridge.MarkLive();
            Assert.That(PythonBridge.RegisterPythonHost(Echo, "IronPython 3.4|C:\\ext\\a"), Is.True);

            PythonBridge.MarkStopped();

            Assert.That(PythonBridge.IsLive, Is.False);
            Assert.That(PythonBridge.Registry.Current, Is.Null);
            Assert.That(PythonBridge.RegisterPythonHost(Echo, "IronPython 3.4|C:\\ext\\a"), Is.False);
            Assert.That(PythonBridge.Registry.Current, Is.Null);
        }

        [Test]
        public void Register_DoesNotChangeGateOrGuard()
        {
            PythonBridge.MarkLive();
            var gateBefore = TransactionGate.IsOpen;
            var guardBefore = SaveSyncGuardState.IsActive;
            var epochBefore = TransactionGate.Epoch;
            var permitBefore = TransactionGate.ReplayPermitPending;

            Assert.That(PythonBridge.RegisterPythonHost(Echo, "IronPython 3.4|C:\\ext\\a"), Is.True);
            Assert.That(PythonBridge.RegisterPythonHost(Echo, "CPython 3.12|C:\\ext\\b"), Is.True);

            Assert.That(TransactionGate.IsOpen, Is.EqualTo(gateBefore));
            Assert.That(SaveSyncGuardState.IsActive, Is.EqualTo(guardBefore));
            Assert.That(TransactionGate.Epoch, Is.EqualTo(epochBefore));
            Assert.That(TransactionGate.ReplayPermitPending, Is.EqualTo(permitBefore));
        }

        [Test]
        public void Register_NeverInvokesTheDelegate()
        {
            PythonBridge.MarkLive();
            var calls = 0;
            Func<string, string, string, string> counting = (op, json, runId) =>
            {
                calls++;
                return json;
            };

            Assert.That(PythonBridge.RegisterPythonHost(counting, "IronPython 3.4|C:\\ext\\a"), Is.True);
            Assert.That(PythonBridge.RegisterPythonHost(counting, "IronPython 3.4|C:\\ext\\a"), Is.True);
            PythonBridge.MarkStopped();

            Assert.That(calls, Is.EqualTo(0));
        }
    }
}
