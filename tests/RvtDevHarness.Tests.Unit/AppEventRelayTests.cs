using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using NUnit.Framework;
using RvtDevHarness.Protocol;
using RvtDevHarness.Shim;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// The kernel's app-event relay (WP-1.6a): owner-scoped registration that is honoured only inside a
    /// core's Start, rail-bracketed, exception-isolated and budget-timed delivery, and wholesale revocation.
    /// Every test builds its own relay with a capturing log, so nothing touches <c>ShimLog</c> or the real
    /// <c>%LOCALAPPDATA%</c>. The rails are process-wide statics, so SetUp/TearDown restore the safe
    /// defaults exactly as <see cref="RailSnapshotTests"/> does.
    /// </summary>
    [TestFixture]
    public class AppEventRelayTests
    {
        private List<(string Message, Exception? Ex)> _log = null!;

        [SetUp]
        public void SetUp()
        {
            RestoreDefaults();
            _log = new List<(string Message, Exception? Ex)>();
        }

        [TearDown]
        public void TearDown() => RestoreDefaults();

        private static void RestoreDefaults()
        {
            // Close() also revokes any unconsumed replay permit, so this restores all three rails.
            TransactionGate.Close();
            SaveSyncGuardState.Set(true);
            PendingChangeState.Store.Clear();
            PreviewOverlayState.Store.Clear();
        }

        private AppEventRelay NewRelay(int eventBudgetMs = 50, int idleBudgetMs = 25)
            => new AppEventRelay((m, ex) => _log.Add((m, ex)), eventBudgetMs, idleBudgetMs);

        private int LogCount(string fragment) => _log.Count(l => l.Message.Contains(fragment));

        /// <summary>Registers <paramref name="sink"/> inside a fresh start scope and returns the registration.</summary>
        private static IDisposable RegisterInStart(AppEventRelay relay, IHarnessAppEventSink sink, out long owner)
        {
            owner = relay.NewOwner();
            using (relay.EnterStart(owner))
            {
                return relay.Subscribe(sink);
            }
        }

        private static IDisposable RegisterInStart(AppEventRelay relay, IHarnessAppEventSink sink) => RegisterInStart(relay, sink, out _);

        private sealed class RecordingSink : IHarnessAppEventSink
        {
            internal readonly List<string> Calls = new List<string>();
            internal object? Opened, Closing, ChangedDoc, ChangedArgs;
            internal int IdleBudget = -1;
            internal bool Wants;

            /// <summary>Runs inside each callback with its name (throw, tamper, re-raise, sleep).</summary>
            internal Action<string>? Hook;

            /// <summary>Overrides <see cref="WantsIdle"/> when set.</summary>
            internal Func<bool>? WantsHook;

            public void OnDocumentOpened(object document)
            {
                Calls.Add("opened");
                Opened = document;
                Hook?.Invoke("opened");
            }

            public void OnDocumentClosing(object document)
            {
                Calls.Add("closing");
                Closing = document;
                Hook?.Invoke("closing");
            }

            public void OnDocumentChanged(object document, object eventArgs)
            {
                Calls.Add("changed");
                ChangedDoc = document;
                ChangedArgs = eventArgs;
                Hook?.Invoke("changed");
            }

            public bool WantsIdle => WantsHook != null ? WantsHook() : Wants;

            public void OnIdle(int budgetMs)
            {
                Calls.Add("idle");
                IdleBudget = budgetMs;
                Hook?.Invoke("idle");
            }
        }

        [Test]
        public void Subscribe_OutsideStartScope_IsInertAndLogs()
        {
            var relay = NewRelay();
            var sink = new RecordingSink { Wants = true };

            var reg = relay.Subscribe(sink);
            relay.RaiseDocumentOpened(new object());
            relay.RaiseIdle();

            Assert.That(relay.Count, Is.EqualTo(0));
            Assert.That(sink.Calls, Is.Empty);
            Assert.That(_log, Has.Count.EqualTo(1));
            Assert.That(_log[0].Message, Does.Contain("Start"));
            Assert.DoesNotThrow(() => reg.Dispose());
        }

        [Test]
        public void Subscribe_NullSink_IsInert()
        {
            var relay = NewRelay();

            IDisposable reg;
            using (relay.EnterStart(relay.NewOwner()))
            {
                reg = relay.Subscribe(null);
            }

            Assert.That(reg, Is.Not.Null);
            Assert.That(relay.Count, Is.EqualTo(0));
            Assert.That(_log, Is.Empty);
            Assert.DoesNotThrow(() => reg.Dispose());
            Assert.DoesNotThrow(() => reg.Dispose());
        }

        [Test]
        public void Subscribe_InsideStartScope_DeliversAllFourEvents()
        {
            var relay = NewRelay();
            var sink = new RecordingSink { Wants = false };
            RegisterInStart(relay, sink);
            Assert.That(relay.Count, Is.EqualTo(1));

            var doc1 = new object();
            var doc2 = new object();
            var doc3 = new object();
            var args = new object();

            relay.RaiseDocumentOpened(doc1);
            relay.RaiseDocumentClosing(doc2);
            relay.RaiseDocumentChanged(doc3, args);
            relay.RaiseIdle();

            Assert.That(ReferenceEquals(sink.Opened, doc1), Is.True);
            Assert.That(ReferenceEquals(sink.Closing, doc2), Is.True);
            Assert.That(ReferenceEquals(sink.ChangedDoc, doc3), Is.True);
            Assert.That(ReferenceEquals(sink.ChangedArgs, args), Is.True);
            Assert.That(sink.Calls, Is.EqualTo(new[] { "opened", "closing", "changed" }), "OnIdle must not run while WantsIdle is false");

            sink.Wants = true;
            relay.RaiseIdle();

            Assert.That(sink.Calls, Is.EqualTo(new[] { "opened", "closing", "changed", "idle" }));
            Assert.That(sink.IdleBudget, Is.EqualTo(25));
            Assert.That(relay.Count, Is.EqualTo(1));
            Assert.That(_log, Is.Empty);
        }

        [Test]
        public void NullDocument_IsNotForwarded()
        {
            var relay = NewRelay();
            var sink = new RecordingSink();
            RegisterInStart(relay, sink);

            relay.RaiseDocumentOpened(null);
            relay.RaiseDocumentClosing(null);
            relay.RaiseDocumentChanged(null, new object());
            relay.RaiseDocumentChanged(new object(), null);

            Assert.That(sink.Calls, Is.Empty);
        }

        [Test]
        public void Dispose_IsIdempotent_AndStopsDelivery()
        {
            var relay = NewRelay();
            var sink = new RecordingSink { Wants = true };
            var reg = RegisterInStart(relay, sink);

            relay.RaiseDocumentOpened(new object());
            Assert.That(sink.Calls, Has.Count.EqualTo(1));

            reg.Dispose();
            Assert.DoesNotThrow(() => reg.Dispose());

            relay.RaiseDocumentOpened(new object());
            relay.RaiseDocumentClosing(new object());
            relay.RaiseDocumentChanged(new object(), new object());
            relay.RaiseIdle();

            Assert.That(relay.Count, Is.EqualTo(0));
            Assert.That(sink.Calls, Has.Count.EqualTo(1));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static IDisposable RegisterAndDispose(AppEventRelay relay, out WeakReference sinkRef)
        {
            var sink = new RecordingSink();
            sinkRef = new WeakReference(sink);
            var reg = RegisterInStart(relay, sink);
            Assert.That(relay.Count, Is.EqualTo(1), "the registration must be real before it is disposed");
            reg.Dispose();
            return reg;
        }

        [Test]
        public void Dispose_DoesNotKeepSinkReachable()
        {
            var relay = NewRelay();

            var reg = RegisterAndDispose(relay, out var sinkRef);

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            Assert.That(sinkRef.IsAlive, Is.False, "a disposed registration (or the relay) still references the sink");
            Assert.That(reg, Is.Not.Null);
            GC.KeepAlive(reg);
            GC.KeepAlive(relay);
        }

        [Test]
        public void RevokeOwner_RemovesOnlyThatOwner()
        {
            var relay = NewRelay();
            var a = new RecordingSink();
            var b = new RecordingSink();
            RegisterInStart(relay, a, out var ownerA);
            RegisterInStart(relay, b, out var ownerB);
            Assert.That(ownerA, Is.Not.EqualTo(ownerB));
            Assert.That(relay.Count, Is.EqualTo(2));

            Assert.That(relay.RevokeOwner(ownerA), Is.EqualTo(1));
            Assert.That(relay.RevokeOwner(0), Is.EqualTo(0));

            relay.RaiseDocumentOpened(new object());

            Assert.That(relay.Count, Is.EqualTo(1));
            Assert.That(a.Calls, Is.Empty);
            Assert.That(b.Calls, Is.EqualTo(new[] { "opened" }));
            Assert.That(relay.RevokeOwner(ownerA), Is.EqualTo(0), "revoking twice finds nothing");
        }

        [Test]
        public void StartScope_NestsAndRestores_EvenAfterThrow()
        {
            var relay = NewRelay();
            var outer = relay.NewOwner();
            var inner = relay.NewOwner();
            var third = relay.NewOwner();

            using (relay.EnterStart(outer))
            {
                var innerScope = relay.EnterStart(inner);
                try
                {
                    relay.Subscribe(new RecordingSink());
                    innerScope.Dispose();

                    using (relay.EnterStart(third))
                    {
                        innerScope.Dispose(); // idempotent: a second Dispose must not restore 'outer' over 'third'
                        relay.Subscribe(new RecordingSink());
                    }

                    relay.Subscribe(new RecordingSink());

                    Assert.Throws<InvalidOperationException>(() =>
                    {
                        using (relay.EnterStart(inner))
                        {
                            throw new InvalidOperationException("Start threw");
                        }
                    });

                    relay.Subscribe(new RecordingSink());
                }
                finally
                {
                    innerScope.Dispose();
                }
            }

            // After the outer scope no owner is active.
            relay.Subscribe(new RecordingSink());

            Assert.That(relay.RevokeOwner(inner), Is.EqualTo(1), "only the first subscribe ran in the inner scope");
            Assert.That(relay.RevokeOwner(third), Is.EqualTo(1), "a second Dispose of a finished scope must not clobber a newer scope");
            Assert.That(relay.RevokeOwner(outer), Is.EqualTo(2), "the outer owner was restored after the inner scope, also after a throw");
            Assert.That(relay.Count, Is.EqualTo(0));
            Assert.That(LogCount("Start"), Is.EqualTo(1), "the subscribe after the outer scope was ignored");
        }

        [Test]
        public void SinkThrows_IsIsolated_RevokedAndLogged()
        {
            var relay = NewRelay();
            var boom = new InvalidOperationException("sink failure");
            var first = new RecordingSink { Hook = _ => throw boom };
            var second = new RecordingSink();
            RegisterInStart(relay, first);
            RegisterInStart(relay, second);

            Assert.DoesNotThrow(() => relay.RaiseDocumentChanged(new object(), new object()));

            Assert.That(second.Calls, Is.EqualTo(new[] { "changed" }));
            Assert.That(relay.Count, Is.EqualTo(1));
            Assert.That(_log.Any(l => ReferenceEquals(l.Ex, boom)), Is.True, "the log must carry the sink's exception");

            relay.RaiseDocumentOpened(new object());
            Assert.That(first.Calls, Is.EqualTo(new[] { "changed" }), "a revoked sink receives nothing more");
            Assert.That(second.Calls, Is.EqualTo(new[] { "changed", "opened" }));
        }

        [Test]
        public void WantsIdleThrows_RevokesSink()
        {
            var relay = NewRelay();
            var boom = new InvalidOperationException("WantsIdle failure");
            var bad = new RecordingSink { WantsHook = () => throw boom };
            var good = new RecordingSink { Wants = true };
            RegisterInStart(relay, bad);
            RegisterInStart(relay, good);

            Assert.DoesNotThrow(() => relay.RaiseIdle());

            Assert.That(relay.Count, Is.EqualTo(1));
            Assert.That(good.Calls, Is.EqualTo(new[] { "idle" }));
            Assert.That(bad.Calls, Is.Empty);
            Assert.That(_log.Any(l => ReferenceEquals(l.Ex, boom)), Is.True);
        }

        [Test]
        public void SinkOpensGate_RestoredAndRevoked()
        {
            var relay = NewRelay();
            var sink = new RecordingSink { Hook = _ => TransactionGate.Open() };
            RegisterInStart(relay, sink);
            var tamperBefore = RailSnapshot.TamperCount;
            var securityBefore = RailSnapshot.SecurityLineCount;

            relay.RaiseDocumentOpened(new object());

            Assert.That(TransactionGate.IsOpen, Is.False);
            Assert.That(RailSnapshot.TamperCount - tamperBefore, Is.EqualTo(1));
            Assert.That(RailSnapshot.SecurityLineCount - securityBefore, Is.EqualTo(2));
            Assert.That(relay.Count, Is.EqualTo(0));
            Assert.That(_log.Any(l => l.Message.StartsWith("SECURITY:", StringComparison.Ordinal)), Is.True);
        }

        [Test]
        public void SinkLiftsGuard_RestoredAndRevoked()
        {
            var relay = NewRelay();
            var sink = new RecordingSink { Hook = _ => SaveSyncGuardState.Set(false) };
            RegisterInStart(relay, sink);
            var tamperBefore = RailSnapshot.TamperCount;

            relay.RaiseDocumentClosing(new object());

            Assert.That(SaveSyncGuardState.IsActive, Is.True);
            Assert.That(RailSnapshot.TamperCount - tamperBefore, Is.EqualTo(1));
            Assert.That(relay.Count, Is.EqualTo(0));
            Assert.That(_log.Any(l => l.Message.StartsWith("SECURITY:", StringComparison.Ordinal)), Is.True);
        }

        [Test]
        public void SlowSink_IsLoggedUpToCap_NotRevoked()
        {
            var relay = NewRelay(eventBudgetMs: 1);
            var sink = new RecordingSink { Hook = _ => Thread.Sleep(5) };
            RegisterInStart(relay, sink);

            for (var i = 0; i < 25; i++)
            {
                relay.RaiseDocumentChanged(new object(), new object());
            }

            Assert.That(sink.Calls, Has.Count.EqualTo(25));
            Assert.That(LogCount("(budget 1ms)"), Is.EqualTo(AppEventRelay.MaxOverrunLogsPerSink));
            Assert.That(relay.Count, Is.EqualTo(1));
        }

        [Test]
        public void Reentrancy_IsBoundedAtMaxDepth()
        {
            var relay = NewRelay();
            var doc = new object();
            var args = new object();
            var sink = new RecordingSink();
            sink.Hook = name =>
            {
                if (name == "changed")
                {
                    relay.RaiseDocumentChanged(doc, args);
                }
            };
            RegisterInStart(relay, sink);

            relay.RaiseDocumentChanged(doc, args);

            Assert.That(sink.Calls, Has.Count.EqualTo(AppEventRelay.MaxDepth));
            Assert.That(LogCount("too deep"), Is.EqualTo(1));
            Assert.That(relay.Count, Is.EqualTo(1));

            relay.RaiseDocumentChanged(doc, args);

            Assert.That(sink.Calls, Has.Count.EqualTo(2 * AppEventRelay.MaxDepth), "the depth counter unwound after the first raise");
            Assert.That(LogCount("too deep"), Is.EqualTo(1), "logged once per relay");
        }

        [Test]
        public void MaxSinks_Exceeded_IsInert()
        {
            var relay = NewRelay();
            var sinks = new List<RecordingSink>();
            var owner = relay.NewOwner();
            using (relay.EnterStart(owner))
            {
                for (var i = 0; i < AppEventRelay.MaxSinks; i++)
                {
                    var s = new RecordingSink();
                    sinks.Add(s);
                    relay.Subscribe(s);
                }

                Assert.That(relay.Count, Is.EqualTo(AppEventRelay.MaxSinks));

                var ninth = new RecordingSink();
                var reg = relay.Subscribe(ninth);
                Assert.That(relay.Count, Is.EqualTo(AppEventRelay.MaxSinks));

                relay.RaiseDocumentOpened(new object());
                Assert.That(ninth.Calls, Is.Empty);
                Assert.That(sinks.All(s => s.Calls.Count == 1), Is.True);

                reg.Dispose();
                Assert.That(relay.Count, Is.EqualTo(AppEventRelay.MaxSinks), "disposing the inert registration removes nothing");
            }

            Assert.That(_log, Has.Count.EqualTo(1));
        }

        [Test]
        public void NewOwner_IsMonotonicAndNonZero()
        {
            var relay = NewRelay();

            var first = relay.NewOwner();
            var second = relay.NewOwner();
            var third = relay.NewOwner();

            Assert.That(first, Is.EqualTo(1));
            Assert.That(second, Is.GreaterThan(first));
            Assert.That(third, Is.GreaterThan(second));
        }

        /// <summary>
        /// Deviation from the spec (reported): sink code delivered INSIDE a start scope (an event raised while
        /// a new core's Start runs on the UI thread) must not be able to register under that new core's
        /// owner, or an old core's sink would survive its own core's revocation and pin its context.
        /// </summary>
        [Test]
        public void Subscribe_FromInsideADelivery_IsInert_EvenInsideAStartScope()
        {
            var relay = NewRelay();
            var smuggled = new RecordingSink();
            var oldSink = new RecordingSink();
            oldSink.Hook = _ => relay.Subscribe(smuggled);
            RegisterInStart(relay, oldSink, out var oldOwner);

            var newOwner = relay.NewOwner();
            using (relay.EnterStart(newOwner))
            {
                relay.RaiseDocumentChanged(new object(), new object());

                // The scope is intact for the core whose Start is running.
                relay.Subscribe(new RecordingSink());
            }

            Assert.That(oldSink.Calls, Is.EqualTo(new[] { "changed" }));
            Assert.That(relay.RevokeOwner(newOwner), Is.EqualTo(1), "only the new core's own subscribe was honoured");
            Assert.That(relay.RevokeOwner(oldOwner), Is.EqualTo(1));
            Assert.That(relay.Count, Is.EqualTo(0));
            Assert.That(LogCount("Start"), Is.EqualTo(1));
        }
    }
}
