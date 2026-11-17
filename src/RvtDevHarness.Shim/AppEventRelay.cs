using System;
using System.Diagnostics;
using System.Threading;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// The kernel's relay between Revit application events and a hot-loaded core's
    /// <see cref="IHarnessAppEventSink"/>s (WP-1.6a; the Revit event source is attached in WP-1.6b).
    /// Revit-free on purpose, so it is link-compiled into the unit tests.
    ///
    /// <para><b>Registration is owner-scoped.</b> <see cref="Subscribe"/> is honoured only on a thread that
    /// is inside <see cref="EnterStart"/>, i.e. while <c>CoreHost</c> runs the core's
    /// <see cref="IHarnessCore.Start"/>; every registration is tagged with that core's owner id, and
    /// <c>CoreHost</c> revokes the owner wholesale when the core fails to start, is swapped out or is shut
    /// down. A subscribe from anywhere else (a transport thread, a stale work item, a background thread,
    /// or sink code running inside a delivery) gets an inert registration. So no delegate into an
    /// unloaded core's load context can remain registered.</para>
    ///
    /// <para><b>Every delivery is bracketed.</b> Each call into a sink (including the
    /// <see cref="IHarnessAppEventSink.WantsIdle"/> getter) runs between <see cref="RailSnapshot.Capture"/>
    /// and <see cref="RailSnapshot.RestoreIfChanged"/>; a sink that changed the gate, the guard or the
    /// replay permit is reported by the bracket (a change toward more permissive reverted, toward less permissive
    /// kept) and revoked here. A sink that throws is isolated (the other
    /// sinks still receive the event) and revoked. A slow sink is logged (capped per sink), not revoked.
    /// Re-entrant delivery is bounded at <see cref="MaxDepth"/>.</para>
    ///
    /// <para>The relay gives a sink no capability: no UIApplication, no kernel reference, no way to cancel
    /// an event, and nothing that opens the gate, lifts the guard or issues a permit. It never enters a
    /// request scope (there is no request) and never calls the kernel's Python bridge or its work-item
    /// dispatcher: both wait on the UI thread, which a delivery already occupies.</para>
    ///
    /// <para>Threading: <c>Raise*</c> run on the Revit UI thread and never take the lock (the delivery
    /// list is a copy-on-write array in a volatile field). <see cref="Subscribe"/>, <see cref="RevokeOwner"/>
    /// and <see cref="Registration.Dispose"/> mutate under one lock and may run on any thread. The start
    /// scope and the depth counter are <c>[ThreadStatic]</c>; there is one production relay
    /// (<see cref="AppEventRelayState"/>).</para>
    /// </summary>
    internal sealed class AppEventRelay
    {
        internal const int MaxSinks = 8, MaxOverrunLogsPerSink = 20, MaxDepth = 3;

        private static readonly Registration[] NoRegistrations = new Registration[0];

        /// <summary>The owner of the start scope this thread is in; 0 = none.</summary>
        [ThreadStatic]
        private static long _startOwner;

        /// <summary>How many deliveries are active on this thread (re-entrancy bound).</summary>
        [ThreadStatic]
        private static int _depth;

        private readonly Action<string, Exception?> _log;
        private readonly int _eventBudgetMs;
        private readonly int _idleBudgetMs;
        private readonly object _lock = new object();

        private volatile Registration[] _regs = NoRegistrations;
        private long _lastOwner;
        private int _depthLogged;

        internal AppEventRelay(Action<string, Exception?> log, int eventBudgetMs, int idleBudgetMs)
        {
            _log = log ?? throw new ArgumentNullException(nameof(log));
            _eventBudgetMs = eventBudgetMs;
            _idleBudgetMs = idleBudgetMs;
        }

        private enum AppEventKind
        {
            Opened,
            Closing,
            Changed,
            Idle,
        }

        /// <summary>Live registrations.</summary>
        internal int Count => _regs.Length;

        /// <summary>A fresh owner id for one core's lifetime. The first is 1; never 0.</summary>
        internal long NewOwner() => Interlocked.Increment(ref _lastOwner);

        /// <summary>
        /// Opens the start scope for <paramref name="owner"/> on THIS thread. Disposing it restores the scope
        /// that was active before (scopes nest); a second Dispose does nothing. Dispose on the thread that
        /// entered it (a <c>using</c> block).
        /// </summary>
        internal IDisposable EnterStart(long owner)
        {
            var scope = new StartScope(_startOwner);
            _startOwner = owner;
            return scope;
        }

        /// <summary>
        /// Registers <paramref name="sink"/> under the current start scope's owner. Outside a start scope,
        /// for a null sink, or past <see cref="MaxSinks"/>, returns an inert registration. Never throws.
        /// </summary>
        internal IDisposable Subscribe(IHarnessAppEventSink? sink)
        {
            try
            {
                if (sink == null)
                {
                    return InertRegistration.Instance;
                }

                var owner = _startOwner;
                if (owner == 0)
                {
                    SafeLog("SubscribeAppEvents ignored: a sink may be registered only while the core's Start runs.", null);
                    return InertRegistration.Instance;
                }

                lock (_lock)
                {
                    var current = _regs;
                    if (current.Length < MaxSinks)
                    {
                        var registration = new Registration(this, sink, owner);
                        var next = new Registration[current.Length + 1];
                        Array.Copy(current, next, current.Length);
                        next[current.Length] = registration;
                        _regs = next;
                        return registration;
                    }
                }

                SafeLog("SubscribeAppEvents ignored: the kernel already holds " + MaxSinks + " app-event sinks.", null);
                return InertRegistration.Instance;
            }
            catch (Exception ex)
            {
                SafeLog("SubscribeAppEvents failed; an inert registration was returned.", ex);
                return InertRegistration.Instance;
            }
        }

        /// <summary>
        /// Revokes every registration of <paramref name="owner"/> (drops the sink references). Owner 0 is a
        /// no-op. Returns how many were revoked. Never throws.
        /// </summary>
        internal int RevokeOwner(long owner)
        {
            if (owner == 0)
            {
                return 0;
            }

            try
            {
                var revoked = 0;
                lock (_lock)
                {
                    var current = _regs;
                    var keep = 0;
                    for (var i = 0; i < current.Length; i++)
                    {
                        if (current[i].Owner != owner)
                        {
                            keep++;
                        }
                    }

                    if (keep == current.Length)
                    {
                        return 0;
                    }

                    var next = keep == 0 ? NoRegistrations : new Registration[keep];
                    var j = 0;
                    for (var i = 0; i < current.Length; i++)
                    {
                        var r = current[i];
                        if (r.Owner != owner)
                        {
                            next[j++] = r;
                        }
                        else
                        {
                            r.ClearSink();
                            revoked++;
                        }
                    }

                    _regs = next;
                }

                return revoked;
            }
            catch (Exception ex)
            {
                SafeLog("AppEventRelay: revoking the sinks of owner " + owner + " failed.", ex);
                return 0;
            }
        }

        internal void RaiseDocumentOpened(object? document)
        {
            if (document != null)
            {
                Deliver(AppEventKind.Opened, document, null);
            }
        }

        internal void RaiseDocumentClosing(object? document)
        {
            if (document != null)
            {
                Deliver(AppEventKind.Closing, document, null);
            }
        }

        internal void RaiseDocumentChanged(object? document, object? eventArgs)
        {
            if (document != null && eventArgs != null)
            {
                Deliver(AppEventKind.Changed, document, eventArgs);
            }
        }

        internal void RaiseIdle() => Deliver(AppEventKind.Idle, null, null);

        /// <summary>The one delivery loop. Never throws. Allocation-free when nothing is registered or no sink wants idle.</summary>
        private void Deliver(AppEventKind kind, object? a, object? b)
        {
            var snap = _regs;
            if (snap.Length == 0)
            {
                return;
            }

            if (_depth >= MaxDepth)
            {
                if (Interlocked.Exchange(ref _depthLogged, 1) == 0)
                {
                    SafeLog("app-event delivery nested too deep; dropped (logged once).", null);
                }

                return;
            }

            // Sink code runs with NO start scope, even when the event is raised while a core's Start runs:
            // otherwise an old core's sink could register itself under the new core's owner and survive
            // its own core's revocation.
            var priorOwner = _startOwner;
            _startOwner = 0;
            _depth++;
            try
            {
                for (var i = 0; i < snap.Length; i++)
                {
                    DeliverOne(snap[i], kind, a, b);
                }
            }
            finally
            {
                _depth--;
                _startOwner = priorOwner;
            }
        }

        private void DeliverOne(Registration r, AppEventKind kind, object? a, object? b)
        {
            var sink = r.Sink;
            if (sink == null)
            {
                return;
            }

            var rails = RailSnapshot.Capture();
            var started = Stopwatch.GetTimestamp();
            var called = true;
            var failed = false;
            var changed = false;
            try
            {
                switch (kind)
                {
                    case AppEventKind.Opened:
                        sink.OnDocumentOpened(a!);
                        break;
                    case AppEventKind.Closing:
                        sink.OnDocumentClosing(a!);
                        break;
                    case AppEventKind.Changed:
                        sink.OnDocumentChanged(a!, b!);
                        break;
                    case AppEventKind.Idle:
                        if (sink.WantsIdle)
                        {
                            sink.OnIdle(_idleBudgetMs);
                        }
                        else
                        {
                            called = false;
                        }

                        break;
                }
            }
            catch (Exception ex)
            {
                failed = true;
                SafeLog("app-event sink threw from " + Name(kind) + "; its registration is revoked.", ex);
            }
            finally
            {
                changed = RailSnapshot.RestoreIfChanged(rails, Label(kind));
            }

            if (changed)
            {
                SafeLog("SECURITY: an app-event sink changed the gate/guard/permit during " + Name(kind) + "; a change toward more permissive was reverted, one toward less permissive kept, and its registration is revoked.", null);
                r.Dispose();
                return;
            }

            if (failed)
            {
                r.Dispose();
                return;
            }

            if (!called)
            {
                return;
            }

            var elapsedMs = (Stopwatch.GetTimestamp() - started) * 1000 / Stopwatch.Frequency;
            var budget = kind == AppEventKind.Idle ? _idleBudgetMs : _eventBudgetMs;
            if (elapsedMs > budget && r.OverrunLogs < MaxOverrunLogsPerSink)
            {
                r.OverrunLogs++;
                SafeLog("app-event sink took " + elapsedMs + "ms in " + Name(kind) + " (budget " + budget + "ms).", null);
            }
        }

        private void Remove(Registration registration)
        {
            lock (_lock)
            {
                try
                {
                    var current = _regs;
                    var index = Array.IndexOf(current, registration);
                    if (index >= 0)
                    {
                        Registration[] next;
                        if (current.Length == 1)
                        {
                            next = NoRegistrations;
                        }
                        else
                        {
                            next = new Registration[current.Length - 1];
                            Array.Copy(current, 0, next, 0, index);
                            Array.Copy(current, index + 1, next, index, current.Length - index - 1);
                        }

                        _regs = next;
                    }
                }
                finally
                {
                    registration.ClearSink();
                }
            }
        }

        private static string Name(AppEventKind kind)
        {
            switch (kind)
            {
                case AppEventKind.Opened: return "DocumentOpened";
                case AppEventKind.Closing: return "DocumentClosing";
                case AppEventKind.Changed: return "DocumentChanged";
                default: return "Idle";
            }
        }

        /// <summary>The RailSnapshot label: a kernel constant (no sink-supplied text), allocation-free.</summary>
        private static string Label(AppEventKind kind)
        {
            switch (kind)
            {
                case AppEventKind.Opened: return "app-event:DocumentOpened";
                case AppEventKind.Closing: return "app-event:DocumentClosing";
                case AppEventKind.Changed: return "app-event:DocumentChanged";
                default: return "app-event:Idle";
            }
        }

        private void SafeLog(string message, Exception? ex)
        {
            try
            {
                _log(message, ex);
            }
            catch
            {
                // The relay never throws because logging failed.
            }
        }

        /// <summary>
        /// One sink's registration, handed to the core as an <see cref="IDisposable"/>. Holds the relay (a
        /// kernel type) and, until disposed or revoked, the sink; afterwards NO reference to the sink or
        /// anything in the core's load context.
        /// </summary>
        private sealed class Registration : IDisposable
        {
            private readonly AppEventRelay _relay;
            private volatile IHarnessAppEventSink? _sink;

            internal Registration(AppEventRelay relay, IHarnessAppEventSink sink, long owner)
            {
                _relay = relay;
                _sink = sink;
                Owner = owner;
            }

            internal long Owner { get; }

            /// <summary>Over-budget lines logged for this sink (UI thread only).</summary>
            internal int OverrunLogs { get; set; }

            internal IHarnessAppEventSink? Sink => _sink;

            internal void ClearSink() => _sink = null;

            /// <summary>Idempotent; never throws.</summary>
            public void Dispose()
            {
                try
                {
                    _relay.Remove(this);
                }
                catch
                {
                    _sink = null;
                }
            }
        }

        private sealed class StartScope : IDisposable
        {
            private readonly long _previous;
            private int _disposed;

            internal StartScope(long previous)
            {
                _previous = previous;
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) == 0)
                {
                    _startOwner = _previous;
                }
            }
        }

        private sealed class InertRegistration : IDisposable
        {
            internal static readonly InertRegistration Instance = new InertRegistration();

            public void Dispose()
            {
            }
        }
    }

    /// <summary>Process-wide holder of the one relay, same shape as <c>PendingChangeState</c>.</summary>
    internal static class AppEventRelayState
    {
        /// <summary>The kernel's relay: 50 ms per document event, 25 ms per idle tick.</summary>
        internal static AppEventRelay Relay { get; } = new AppEventRelay(LogToShim, 50, 25);

        private static void LogToShim(string message, Exception? ex)
        {
            try
            {
                ShimLog.Error(message, ex);
            }
            catch
            {
                // Logging must never throw on the UI thread.
            }
        }
    }
}
