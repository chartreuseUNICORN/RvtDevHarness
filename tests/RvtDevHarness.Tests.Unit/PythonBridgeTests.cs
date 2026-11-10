using System;
using System.Linq;
using System.Reflection;
using System.Threading;
using NUnit.Framework;
using RvtDevHarness.Protocol;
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

        // ---- UI thread (WP-1.5c F3) -------------------------------------------------------------------

        [Test]
        public void MarkLive_RecordsCallingThread_ResetClearsIt()
        {
            Assert.That(PythonBridge.UiThreadId, Is.EqualTo(0));

            PythonBridge.MarkLive();

            Assert.That(PythonBridge.UiThreadId, Is.EqualTo(Environment.CurrentManagedThreadId));
            Assert.That(PythonBridge.UiThreadId, Is.GreaterThan(0));

            PythonBridge.ResetForTests();

            Assert.That(PythonBridge.UiThreadId, Is.EqualTo(0));
        }

        // ---- PlanInvoke (WP-1.5c F3/F4) ---------------------------------------------------------------

        private const string GoodOp = "core.py.ping";

        private static PythonHostRegistry.Registration RegisterLiveHost(string identity = "IronPython 3.4|C:\\ext\\a")
        {
            PythonBridge.MarkLive();
            Assert.That(PythonBridge.RegisterPythonHost(Echo, identity), Is.True);
            return PythonBridge.Registry.Current!;
        }

        private static int OtherThread => PythonBridge.UiThreadId + 1;

        [Test]
        public void PlanInvoke_NotLive_HostUnavailable_ReadHostNotCalled()
        {
            var reads = 0;

            var plan = PythonBridge.PlanInvoke(OtherThread, () => { reads++; return null; }, GoodOp, "{}");

            Assert.That(plan.IsError, Is.True);
            Assert.That(plan.ErrorCode, Is.EqualTo(ErrorCodes.PyHostUnavailable));
            Assert.That(plan.ErrorMessage, Is.EqualTo("the Python bridge is not live in this shim copy"));
            Assert.That(plan.Host, Is.Null);
            Assert.That(reads, Is.EqualTo(0));
        }

        [Test]
        public void PlanInvoke_OnUiThread_RefusedBusy_ConstantMessage_ReadHostNotCalled()
        {
            var host = RegisterLiveHost();
            var reads = 0;

            var plan = PythonBridge.PlanInvoke(PythonBridge.UiThreadId, () => { reads++; return host; }, GoodOp, "{\"tx\":\"keep\"}");

            Assert.That(plan.IsError, Is.True);
            Assert.That(plan.ErrorCode, Is.EqualTo(ErrorCodes.Busy));
            Assert.That(plan.ErrorMessage, Is.EqualTo("InvokePython must not be called on the Revit UI thread"));
            Assert.That(plan.Host, Is.Null);
            Assert.That(plan.Keep, Is.False);
            Assert.That(reads, Is.EqualTo(0));
        }

        [Test]
        public void PlanInvoke_OtherThread_Allowed()
        {
            var host = RegisterLiveHost();

            var plan = PythonBridge.PlanInvoke(OtherThread, () => host, GoodOp, "{}");

            Assert.That(plan.IsError, Is.False);
            Assert.That(plan.ErrorCode, Is.Null);
            Assert.That(plan.ErrorMessage, Is.Null);
            Assert.That(plan.Host, Is.SameAs(host));
        }

        [Test]
        public void PlanInvoke_NoHost_HostUnavailable()
        {
            PythonBridge.MarkLive();

            var plan = PythonBridge.PlanInvoke(OtherThread, () => PythonBridge.Registry.Current, GoodOp, "{}");

            Assert.That(plan.IsError, Is.True);
            Assert.That(plan.ErrorCode, Is.EqualTo(ErrorCodes.PyHostUnavailable));
            Assert.That(plan.ErrorMessage, Is.EqualTo("no Python host is registered"));
        }

        [Test]
        public void PlanInvoke_ReadsHostExactlyOnce_AndReturnsThatInstance()
        {
            var first = RegisterLiveHost();
            var reads = 0;

            // Each read after the first would see a DIFFERENT registration: a second read in the planner is
            // caught both by the counter and by the instance check.
            var plan = PythonBridge.PlanInvoke(
                OtherThread,
                () =>
                {
                    reads++;
                    var seen = PythonBridge.Registry.Current;
                    PythonBridge.RegisterPythonHost(Echo, "CPython 3.12|C:\\ext\\b");
                    return seen;
                },
                GoodOp,
                "{}");

            Assert.That(plan.IsError, Is.False);
            Assert.That(reads, Is.EqualTo(1));
            Assert.That(plan.Host, Is.SameAs(first));
        }

        private const string Long65 = "<65 chars>";

        [TestCase("core.py.X\nopmark")]
        [TestCase("A")]
        [TestCase(Long65)]
        [TestCase(null)]
        public void PlanInvoke_BadOp_ConstantMessage_NoEcho(string? op)
        {
            if (op == Long65)
            {
                // Lowercase and otherwise valid: refused ONLY for being one over the 64-char limit.
                op = "opmark-" + new string('a', 58);
                Assert.That(op.Length, Is.EqualTo(65));
            }

            var host = RegisterLiveHost();

            var plan = PythonBridge.PlanInvoke(OtherThread, () => host, op, "{}");

            Assert.That(plan.IsError, Is.True);
            Assert.That(plan.ErrorCode, Is.EqualTo(ErrorCodes.Exception));
            Assert.That(plan.ErrorMessage, Is.EqualTo("invalid python op"));
            Assert.That(plan.ErrorMessage, Does.Not.Contain("opmark"));
            Assert.That(plan.Host, Is.Null);
        }

        [TestCase("{\"tx\":\"keep\"}", true)]
        [TestCase("{}", false)]
        [TestCase(null, false)]
        [TestCase("", false)]
        [TestCase("garbage", false)]
        [TestCase("{\"tx\":\"KEEP\"}", false)]
        [TestCase("{\"tx\":1}", false)]
        public void PlanInvoke_Keep_TrueOnlyForTxKeep(string? requestJson, bool keep)
        {
            var host = RegisterLiveHost();

            var plan = PythonBridge.PlanInvoke(OtherThread, () => host, GoodOp, requestJson);

            Assert.That(plan.IsError, Is.False);
            Assert.That(plan.Keep, Is.EqualTo(keep));
        }

        [TestCase("{\"tx\":\"keep\",\"x\":[1,2]}", "{\"tx\":\"keep\",\"x\":[1,2]}")]
        [TestCase("  {\"a\" : \"\\u0074\"}  ", "  {\"a\" : \"\\u0074\"}  ")]
        [TestCase("garbage", "garbage")]
        [TestCase(null, "")]
        public void PlanInvoke_Forwarded_IsExactRequest_NullBecomesEmpty(string? requestJson, string expected)
        {
            var host = RegisterLiveHost();

            var plan = PythonBridge.PlanInvoke(OtherThread, () => host, GoodOp, requestJson);

            Assert.That(plan.IsError, Is.False);
            Assert.That(plan.Forwarded, Is.EqualTo(expected));
            if (requestJson != null)
            {
                Assert.That(plan.Forwarded, Is.SameAs(requestJson), "forwarded verbatim, not re-encoded");
            }
        }

        [Test]
        public void PlanInvoke_ReadHostThrows_PlanningFailed_NeverThrows()
        {
            PythonBridge.MarkLive();
            PythonBridge.InvokePlan plan = default;

            Assert.DoesNotThrow(() => plan = PythonBridge.PlanInvoke(
                OtherThread, () => throw new InvalidOperationException("boom-marker"), GoodOp, "{\"tx\":\"keep\"}"));

            Assert.That(plan.IsError, Is.True);
            Assert.That(plan.ErrorCode, Is.EqualTo(ErrorCodes.Exception));
            Assert.That(plan.ErrorMessage, Is.EqualTo("InvokePython planning failed"));
            Assert.That(plan.Keep, Is.False);
            Assert.That(plan.Host, Is.Null);
        }

        // ---- Host-slot check (WP-1.5c F1, N1/N2) ------------------------------------------------------

        [Test]
        public void RestoreHostSlot_Unchanged_NoOp()
        {
            var a = RegisterLiveHost();
            var captured = PythonBridge.CaptureHostSlot();
            Assert.That(captured, Is.SameAs(a));

            PythonBridge.RestoreHostSlot(captured, "t");

            Assert.That(PythonBridge.Registry.Current, Is.SameAs(a));

            PythonBridge.Registry.Clear();
            var empty = PythonBridge.CaptureHostSlot();
            PythonBridge.RestoreHostSlot(empty, "t");
            Assert.That(PythonBridge.Registry.Current, Is.Null);
        }

        [Test]
        public void RestoreHostSlot_ReplacedByOther_RestoresPrevious()
        {
            var a = RegisterLiveHost();
            var captured = PythonBridge.CaptureHostSlot();

            var b = PythonBridge.Registry.Register(Echo, "IronPython 3.4|C:\\ext\\a", DateTime.UtcNow).Current;
            Assert.That(PythonBridge.Registry.Current, Is.SameAs(b));

            PythonBridge.RestoreHostSlot(captured, "t");

            Assert.That(PythonBridge.Registry.Current, Is.SameAs(a));
            Assert.That(PythonBridge.IsLive, Is.True);
        }

        [Test]
        public void RestoreHostSlot_ClearedByOther_RestoresPrevious()
        {
            var a = RegisterLiveHost();
            var captured = PythonBridge.CaptureHostSlot();

            PythonBridge.Registry.Clear();

            PythonBridge.RestoreHostSlot(captured, "t");

            Assert.That(PythonBridge.Registry.Current, Is.SameAs(a));
        }

        [Test]
        public void RestoreHostSlot_FirstRegistrationByOther_ClearsSlot()
        {
            PythonBridge.MarkLive();
            var captured = PythonBridge.CaptureHostSlot();
            Assert.That(captured, Is.Null);

            Assert.That(PythonBridge.RegisterPythonHost(Echo, "CPython 3.12|C:\\ext\\b"), Is.True);

            PythonBridge.RestoreHostSlot(captured, "t");

            Assert.That(PythonBridge.Registry.Current, Is.Null);
        }

        [Test]
        public void RestoreHostSlot_NotLive_NeverResurrects()
        {
            var a = RegisterLiveHost();
            var captured = PythonBridge.CaptureHostSlot();
            Assert.That(captured, Is.SameAs(a));

            PythonBridge.MarkStopped();

            PythonBridge.RestoreHostSlot(captured, "t");

            Assert.That(PythonBridge.Registry.Current, Is.Null);
        }

        [Test]
        public void RestoreHostSlot_NotLive_SlotChanged_Clears()
        {
            var a = RegisterLiveHost();
            var captured = PythonBridge.CaptureHostSlot();
            PythonBridge.MarkStopped();

            // NonPublic-style direct write while not live (RegisterPythonHost would refuse).
            PythonBridge.Registry.Register(Echo, "CPython 3.12|C:\\ext\\b", DateTime.UtcNow);
            Assert.That(PythonBridge.Registry.Current, Is.Not.Null.And.Not.SameAs(a));

            PythonBridge.RestoreHostSlot(captured, "t");

            Assert.That(PythonBridge.Registry.Current, Is.Null);
        }

        [Test]
        public void HostSlotChangedLine_SecurityPrefixed_KernelValuesOnly()
        {
            // The bridge's registry is process-wide and its generations are never reset (by design), so the
            // expected numbers come from the registrations themselves; consecutive registrations differ by one.
            PythonBridge.MarkLive();
            var a = PythonBridge.Registry.Register(Echo, "ENGINEMARK|C:\\PATHMARK\\a", DateTime.UtcNow).Current!;
            var b = PythonBridge.Registry.Register(Echo, "ENGINEMARK2|C:\\PATHMARK2\\b", DateTime.UtcNow).Current!;
            Assert.That(b.Generation, Is.EqualTo(a.Generation + 1));
            var ga = a.Generation.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var gb = b.Generation.ToString(System.Globalization.CultureInfo.InvariantCulture);

            var changed = PythonBridge.HostSlotChangedLine(a, b, "replay", "restored");
            var first = PythonBridge.HostSlotChangedLine(null, b, "preview", "cleared");
            var dropped = PythonBridge.HostSlotChangedLine(a, null, "run/query/eval", "restored");
            var failClosed = PythonBridge.HostSlotChangedLine(a, b, "replay", "cleared");
            var oddOutcome = PythonBridge.HostSlotChangedLine(a, b, "replay", "OUTCOMEMARK\r\nforged");

            Assert.That(changed, Is.EqualTo(
                "SECURITY: the Python host slot changed while hot-loaded code ran (replay; generation " + ga + " -> " + gb +
                "); restored to the previous state. Hot-loaded code has no reason to register a Python host."));
            Assert.That(first, Does.StartWith("SECURITY:"));
            Assert.That(first, Does.Contain("(preview; generation none -> " + gb + "); cleared (fail closed)."));
            Assert.That(dropped, Does.Contain("generation " + ga + " -> none"));

            // A clear is never described as a return to the previous state (the previous state may have held a host).
            Assert.That(failClosed, Is.EqualTo(
                "SECURITY: the Python host slot changed while hot-loaded code ran (replay; generation " + ga + " -> " + gb +
                "); cleared (fail closed). Hot-loaded code has no reason to register a Python host."));
            Assert.That(failClosed, Does.Not.Contain("previous state"));

            // The outcome argument is mapped to a constant phrase, never echoed.
            Assert.That(oddOutcome, Is.EqualTo(failClosed));
            Assert.That(oddOutcome, Does.Not.Contain("OUTCOMEMARK"));

            foreach (var line in new[] { changed, first, dropped, failClosed, oddOutcome })
            {
                Assert.That(line, Does.Not.Contain("ENGINEMARK"));
                Assert.That(line, Does.Not.Contain("PATHMARK"));
                Assert.That(line.IndexOf((char)13), Is.EqualTo(-1));
                Assert.That(line.IndexOf((char)10), Is.EqualTo(-1));
            }
        }

        [Test]
        public void HostSlotCheck_NeverChangesGateGuardOrPermit()
        {
            var a = RegisterLiveHost();
            var gateBefore = TransactionGate.IsOpen;
            var guardBefore = SaveSyncGuardState.IsActive;
            var epochBefore = TransactionGate.Epoch;
            var permitBefore = TransactionGate.ReplayPermitPending;

            var captured = PythonBridge.CaptureHostSlot();
            PythonBridge.Registry.Register(Echo, "CPython 3.12|C:\\ext\\b", DateTime.UtcNow);
            PythonBridge.RestoreHostSlot(captured, "t");

            Assert.That(PythonBridge.Registry.Current, Is.SameAs(a));
            Assert.That(TransactionGate.IsOpen, Is.EqualTo(gateBefore));
            Assert.That(SaveSyncGuardState.IsActive, Is.EqualTo(guardBefore));
            Assert.That(TransactionGate.Epoch, Is.EqualTo(epochBefore));
            Assert.That(TransactionGate.ReplayPermitPending, Is.EqualTo(permitBefore));
        }

        // ---- WP-1.9b audit F3: the UI-thread refusal on REAL threads ---------------------------------------

        [Test]
        public void PlanInvoke_RealThreads_BusyOnlyOnTheThreadMarkLiveRanOn()
        {
            // A dedicated "UI" thread runs MarkLive and stays alive (a dead thread's id may be reused) until it
            // has planned a call from itself. Every planner call passes the CALLER's own managed id, as
            // KernelServices.InvokePython does. The synthetic-id tests above cannot see a planner that compares
            // against Environment.CurrentManagedThreadId instead of the recorded id (audit mutant A1).
            using var marked = new ManualResetEventSlim(false);
            using var planFromUi = new ManualResetEventSlim(false);
            var uiId = 0;
            var fromUi = new PythonBridge.InvokePlan[1];
            Exception? uiError = null;

            var ui = new Thread(() =>
            {
                try
                {
                    PythonBridge.MarkLive();
                    uiId = Environment.CurrentManagedThreadId;
                    marked.Set();
                    if (planFromUi.Wait(TimeSpan.FromSeconds(30)))
                    {
                        fromUi[0] = PythonBridge.PlanInvoke(Environment.CurrentManagedThreadId, () => PythonBridge.Registry.Current, GoodOp, "{}");
                    }
                }
                catch (Exception ex)
                {
                    uiError = ex;
                }
            });
            ui.IsBackground = true;
            ui.Start();
            Assert.That(marked.Wait(TimeSpan.FromSeconds(30)), Is.True, "the UI thread did not mark live");

            Assert.That(PythonBridge.UiThreadId, Is.EqualTo(uiId));
            Assert.That(uiId, Is.Not.EqualTo(Environment.CurrentManagedThreadId), "the test thread must not be the recorded UI thread");
            Assert.That(PythonBridge.RegisterPythonHost(Echo, "IronPython 3.4|C:\\ext\\a"), Is.True);
            var host = PythonBridge.Registry.Current!;

            // The test thread (a transport thread, say) is allowed.
            var fromTest = PythonBridge.PlanInvoke(Environment.CurrentManagedThreadId, () => PythonBridge.Registry.Current, GoodOp, "{}");

            // So is a third real thread.
            var fromOther = new PythonBridge.InvokePlan[1];
            var other = new Thread(() => fromOther[0] = PythonBridge.PlanInvoke(Environment.CurrentManagedThreadId, () => PythonBridge.Registry.Current, GoodOp, "{}"));
            other.Start();
            Assert.That(other.Join(TimeSpan.FromSeconds(30)), Is.True);

            // The recorded thread, planning from itself, is refused.
            planFromUi.Set();
            Assert.That(ui.Join(TimeSpan.FromSeconds(30)), Is.True);
            Assert.That(uiError, Is.Null);

            Assert.That(fromTest.IsError, Is.False, "a non-UI caller must not be refused busy");
            Assert.That(fromTest.Host, Is.SameAs(host));
            Assert.That(fromOther[0].IsError, Is.False, "a non-UI caller must not be refused busy");
            Assert.That(fromOther[0].Host, Is.SameAs(host));
            Assert.That(fromUi[0].IsError, Is.True);
            Assert.That(fromUi[0].ErrorCode, Is.EqualTo(ErrorCodes.Busy));
            Assert.That(fromUi[0].ErrorMessage, Is.EqualTo("InvokePython must not be called on the Revit UI thread"));
        }

        [Test]
        public void KernelServices_InvokePython_PassesTheCallersOwnThreadId()
        {
            // KernelServices is Revit-bound (not link-compiled), so the call-site argument (audit mutant A2:
            // passing PythonBridge.UiThreadId makes every call busy) is pinned by source.
            var text = RepoSource.ReadShim("KernelServices.cs");

            Assert.That(RepoSource.Count(text, @"PlanInvoke\("), Is.EqualTo(1), "exactly one planner call site");
            Assert.That(RepoSource.Count(text, @"PythonBridge\.PlanInvoke\(Environment\.CurrentManagedThreadId,"), Is.EqualTo(1));
        }

        // ---- WP-1.9b audit F4: both SECURITY lines reach the log at Error level through the real call path ----

        [Test]
        public void RegisterPythonHost_FirstRegistration_IsLoggedOnceAtErrorLevelAsSecurity()
        {
            PythonBridge.MarkLive();
            using var log = new ShimLogCapture();

            Assert.That(PythonBridge.RegisterPythonHost(Echo, "IronPython 3.4|C:\\ext\\a"), Is.True);
            var current = PythonBridge.Registry.Current!;

            var lines = log.LinesContaining("Python host registered");
            Assert.That(lines, Has.Length.EqualTo(1));
            Assert.That(lines[0], Does.Contain(" [ERR] "), "a first registration is SECURITY, never plain info (1.5c F2)");
            Assert.That(lines[0], Does.Not.Contain("[INF]"));
            Assert.That(lines[0], Does.EndWith(" " + PythonHostRegistry.FirstRegistrationLine(current)));
            Assert.That(lines[0], Does.Contain(" SECURITY: Python host registered (generation "));
        }

        [Test]
        public void RestoreHostSlot_SlotChanged_IsLoggedOnceAtErrorLevelAsSecurity()
        {
            var legit = RegisterLiveHost();
            using var log = new ShimLogCapture();

            var before = PythonBridge.CaptureHostSlot();
            // The public route hot-loaded code reaches by public reflection.
            Assert.That(PythonBridge.RegisterPythonHost(Echo, "CPython 3.12|C:\\ext\\b"), Is.True);
            var hostile = PythonBridge.Registry.Current!;
            PythonBridge.RestoreHostSlot(before, "run/query/eval");

            Assert.That(PythonBridge.Registry.Current, Is.SameAs(legit));
            var lines = log.LinesContaining("the Python host slot changed");
            Assert.That(lines, Has.Length.EqualTo(1), "the slot change must be logged (audit mutant A5)");
            Assert.That(lines[0], Does.Contain(" [ERR] "));
            Assert.That(lines[0], Does.EndWith(" " + PythonBridge.HostSlotChangedLine(legit, hostile, "run/query/eval", "restored")));
        }

        [Test]
        public void RestoreHostSlot_NoChange_LogsNothing()
        {
            RegisterLiveHost();
            using var log = new ShimLogCapture();

            PythonBridge.RestoreHostSlot(PythonBridge.CaptureHostSlot(), "run/query/eval");

            Assert.That(log.Lines(), Is.Empty);
        }
    }
}
