using System;
using System.Threading;
using Autodesk.Revit.UI;

namespace RvtDevHarness.Shim
{
    /// <summary>The four human decisions the options bar can request on a pending change set.</summary>
    internal enum PreviewDecisionKind
    {
        Accept = 0,
        Reject = 1,
        Prev = 2,
        Next = 3,
    }

    /// <summary>
    /// The handler behind the kernel's SECOND <see cref="ExternalEvent"/> (change-preview design §7/§9).
    /// Its only job is to carry a human's click on the modeless preview options bar into valid Revit API
    /// context: a WPF click handler runs outside API context, where any Revit API call throws, so an
    /// ExternalEvent is the only safe path.
    ///
    /// It holds ONE pending decision at a time. A second click while a decision is still queued is dropped,
    /// not queued: a double click must never buy two decisions (two Accepts would be two replays).
    ///
    /// <see cref="Execute"/> never throws — it runs on Revit's UI thread inside Revit's own event pump.
    /// </summary>
    internal sealed class PreviewDecisionHandler : IExternalEventHandler
    {
        private const int None = -1;

        // The single pending slot. Written by the WPF UI thread through TrySetPending / TryClearPending and
        // taken by Execute; every transition is interlocked so a click and a pump can never both win it.
        private int _pending = None;

        /// <summary>
        /// Atomically claims the single pending slot for <paramref name="kind"/>; false when a decision is
        /// already queued.
        /// </summary>
        internal bool TrySetPending(PreviewDecisionKind kind)
        {
            return Interlocked.CompareExchange(ref _pending, (int)kind, None) == None;
        }

        /// <summary>
        /// Releases the pending slot iff <paramref name="kind"/> still occupies it — used when the raise was
        /// refused, so a dropped request cannot leave a decision armed for the next unrelated raise. A slot
        /// <see cref="Execute"/> has already taken is left alone.
        /// </summary>
        internal void TryClearPending(PreviewDecisionKind kind)
        {
            Interlocked.CompareExchange(ref _pending, None, (int)kind);
        }

        public void Execute(UIApplication app)
        {
            try
            {
                var raw = Interlocked.Exchange(ref _pending, None);
                if (raw == None)
                {
                    PreviewRibbon.SafeInfo("PreviewDecisionHandler.Execute fired with no pending decision; ignoring.");
                    return;
                }

                var kind = (PreviewDecisionKind)raw;
                string message;
                Result result;

                switch (kind)
                {
                    case PreviewDecisionKind.Accept:
                        result = PreviewDecisions.Accept(app, Origin, out message);
                        break;
                    case PreviewDecisionKind.Reject:
                        result = PreviewDecisions.Reject(app, Origin, out message);
                        break;
                    case PreviewDecisionKind.Prev:
                        result = PreviewDecisions.Cycle(app, forward: false, origin: Origin, message: out message);
                        break;
                    case PreviewDecisionKind.Next:
                        result = PreviewDecisions.Cycle(app, forward: true, origin: Origin, message: out message);
                        break;
                    default:
                        PreviewRibbon.SafeInfo("PreviewDecisionHandler: unknown decision kind " + raw + "; ignoring.");
                        return;
                }

                // The options bar has no status area of its own and no dialog is permitted in shim code, so
                // the log IS the outcome channel for this surface.
                PreviewRibbon.SafeInfo("PreviewDecisionHandler: " + kind + " -> " + result + ": " + message);
            }
            catch (Exception ex)
            {
                // Execute must never throw back into Revit's event pump.
                PreviewRibbon.SafeError("PreviewDecisionHandler.Execute failed.", ex);
            }
        }

        public string GetName() => "RvtDevHarness.PreviewDecisionHandler";

        /// <summary>Log-only label for the calling surface; never a permission input.</summary>
        private const string Origin = "options-bar";
    }

    /// <summary>
    /// The kernel-private holder for the preview-decision <see cref="ExternalEvent"/> and its handler.
    ///
    /// TRUST ARGUMENT. This event is a human-only control surface, exactly like the four preview ribbon
    /// commands it shares its bodies with:
    ///   * it is created ONCE in <see cref="ShimApp.OnStartup"/>, in the never-reloadable kernel, and torn
    ///     down in <c>OnShutdown</c>;
    ///   * both the event and the handler live in this private static holder. They are NOT exposed through
    ///     <see cref="KernelServices"/> or <c>IHarnessKernel</c> — the only surface a hot-loaded core gets —
    ///     and nothing in Core or Protocol names this type;
    ///   * no protocol op, request field, CLI verb or MCP tool routes to <see cref="Request"/>. Its only
    ///     callers are the options bar's own WPF click handlers, which a human clicks;
    ///   * the <c>RvtDevHarness.Shim</c> assembly stays unresolvable from hot-loaded code (design §19.4), so
    ///     a snippet cannot reach this type by reflection through the binder either.
    /// Raising it therefore still issues no replay permit and opens no gate: all it does is schedule the
    /// same <see cref="PreviewDecisions"/> body a ribbon click would run, with the same rails.
    ///
    /// THREADING. Revit serializes external-event handlers on the UI thread, so
    /// <see cref="PreviewDecisionHandler.Execute"/> can never interleave with a
    /// <see cref="HarnessEventHandler"/> work item — one pump, one handler at a time. The in-flight-request
    /// refusal inside <see cref="PreviewDecisions.Accept"/> stays as belt-and-braces (and still covers the
    /// case where a request's own work item is mid-flight but not yet pumped).
    ///
    /// <see cref="Request"/> is callable from the WPF UI thread while a request work item is executing: it
    /// touches only interlocked state and <see cref="ExternalEvent.Raise"/>, and never blocks.
    /// </summary>
    internal static class PreviewDecisionEvents
    {
        private static readonly object Sync = new object();

        private static ExternalEvent? _event;
        private static PreviewDecisionHandler? _handler;

        /// <summary>
        /// Publishes the event created in <see cref="ShimApp.OnStartup"/>. Called exactly once; passing
        /// nulls records the degraded state in which the options bar is unavailable and the ribbon buttons
        /// remain the only decision surface.
        /// </summary>
        internal static void Initialize(ExternalEvent? evt, PreviewDecisionHandler? handler)
        {
            lock (Sync)
            {
                _event = evt;
                _handler = handler;
            }
        }

        /// <summary>
        /// Drops the event and handler at shutdown. The event is disposed inside its own try/catch —
        /// <c>ExternalEvent</c> inherits <c>APIObject.Dispose</c> — because a disposal failure must not cost
        /// the rest of <c>OnShutdown</c> its teardown.
        /// </summary>
        internal static void Shutdown()
        {
            ExternalEvent? evt;

            lock (Sync)
            {
                evt = _event;
                _event = null;
                _handler = null;
            }

            try
            {
                evt?.Dispose();
            }
            catch (Exception ex)
            {
                PreviewRibbon.SafeError("PreviewDecisionEvents: disposing the preview decision ExternalEvent failed.", ex);
            }
        }

        /// <summary>
        /// Queues one human decision for execution in valid API context. THE only entry point the options
        /// bar's click handlers call.
        ///
        /// Answers false — with an INFO log line and no dialog — when the event was never created, when a
        /// decision is already pending (a double click must never buy two decisions), or when
        /// <see cref="ExternalEvent.Raise"/> answers anything but <see cref="ExternalEventRequest.Accepted"/>;
        /// in that last case the pending slot is released again so the dropped request cannot ride along on
        /// some later raise. Never throws.
        /// </summary>
        internal static bool Request(PreviewDecisionKind kind)
        {
            ExternalEvent? evt;
            PreviewDecisionHandler? handler;

            lock (Sync)
            {
                evt = _event;
                handler = _handler;
            }

            if (evt == null || handler == null)
            {
                PreviewRibbon.SafeInfo(
                    "PreviewDecisionEvents: " + kind + " ignored; the preview decision ExternalEvent is unavailable. " +
                    "Use the RvtDevHarness ribbon buttons instead.");
                return false;
            }

            if (!handler.TrySetPending(kind))
            {
                PreviewRibbon.SafeInfo(
                    "PreviewDecisionEvents: " + kind + " ignored; a decision is already pending (one at a time).");
                return false;
            }

            ExternalEventRequest raised;
            try
            {
                raised = evt.Raise();
            }
            catch (Exception ex)
            {
                handler.TryClearPending(kind);
                PreviewRibbon.SafeError("PreviewDecisionEvents: raising the preview decision event for " + kind + " failed.", ex);
                return false;
            }

            if (raised != ExternalEventRequest.Accepted)
            {
                handler.TryClearPending(kind);
                PreviewRibbon.SafeInfo("PreviewDecisionEvents: " + kind + " was not queued (Raise returned " + raised + ").");
                return false;
            }

            return true;
        }
    }
}
