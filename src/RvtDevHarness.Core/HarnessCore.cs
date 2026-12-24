using System;
using System.Collections.Generic;
using System.Threading;
using RvtDevHarness.Core.Graph;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Core
{
    /// <summary>
    /// The one <see cref="IHarnessCore"/> implementation in this assembly - the hot-loadable half of the
    /// harness (design section 19). The kernel discovers it by looking for exactly one public,
    /// non-abstract type implementing the interface and activating it through its public parameterless
    /// constructor, so this type must stay public, non-abstract, single, and constructible with no
    /// arguments.
    ///
    /// TRUST BOUNDARY: this is harness code INSIDE the trust boundary. It is long-lived, it runs on
    /// transport threads, and it is not constrained by the type-based gate decision (that invariant covers
    /// hot-loaded impls only). It still cannot open the transaction gate or lift the save/sync guard -
    /// <see cref="IHarnessKernel"/> exposes both read-only and has no setter anywhere - and every impl it
    /// invokes goes through the kernel's CommandInvoker with the gate decision, the QuerySandbox and the
    /// RailSnapshot bracket.
    /// </summary>
    public sealed partial class HarnessCore : IHarnessCore
    {
        private readonly CoreStatus _status = new CoreStatus();

        // The model-graph change sink's slot (WP-KG.6b): composed into AppEventSink once, filled by the Revit-facing
        // part (HarnessCore.Graph.cs) at Start and cleared at Stop, so a stopped core keeps no Revit-side sink.
        private readonly SwitchableAppEventSink _graphSlot = new SwitchableAppEventSink();

        // Written on the UI thread by Start/Stop, read on transport threads by HandleRequest, so both are
        // volatile: a request thread must never see a half-published router, nor a stale one after Stop.
        // Nulling on Stop is also a pinning rule (design section 19): the kernel nulls its reference to a
        // swapped-out core before disposing its load context, and a stopped core must not keep the kernel
        // (or its own router) alive on the other side of that.
        private volatile CoreRouter? _router;
        private volatile IHarnessKernel? _kernel;

        // The app-event registration taken in Start and disposed in Stop. Written on the UI thread by
        // Start/Stop only; Stop takes it with Interlocked.Exchange so a second Stop disposes nothing.
        private IDisposable? _appEvents;

        // The model-graph build loop and ops (WP-KG.5c). Created in Start (no I/O, no Revit), shut down in Stop
        // with Interlocked.Exchange so a second Stop does nothing.
        private GraphOps? _graph;

        /// <summary>Test seam: the graph ops created by <see cref="Start"/>; null before it and after <see cref="Stop"/>.</summary>
        internal GraphOps? Graph => _graph;

        /// <summary>The sink subscribed in <see cref="Start"/> via
        /// <see cref="IHarnessKernel.SubscribeAppEvents"/>: a composite of the original no-op sink (kept, so a
        /// core without a graph source stays idle-silent) and the graph slot, which holds the model-graph change
        /// sink once the Revit-facing part attached it. It runs on the Revit UI thread inside a kernel bracket,
        /// so it must never call the kernel's Python bridge or its work-item dispatcher (both wait on the UI
        /// thread, which would freeze Revit), must not enter a request scope, and must tolerate the harness's
        /// own events (preview rollback, Python sandbox rollback and close, Accept replay) and a document that
        /// vanishes mid-callback.</summary>
        internal IHarnessAppEventSink AppEventSink { get; }

        /// <summary>
        /// The kernel activates this type through the public parameterless constructor (see the type summary).
        /// Touches nothing outside the object: it only composes the sink.
        /// </summary>
        public HarnessCore()
        {
            AppEventSink = new CompositeAppEventSink(new NoOpAppEventSink(), _graphSlot);
        }

        /// <summary>
        /// Implemented by the Revit-facing part (HarnessCore.Graph.cs, compiled into Core only): gives the graph its
        /// Revit source and fills the sink slot. Unimplemented in builds without that part (the Revit-free unit
        /// tests), where the call is erased.
        /// </summary>
        partial void AttachRevitGraph(GraphOps graph, SwitchableAppEventSink slot);

        /// <inheritdoc />
        public int ContractVersion => ProtocolConstants.ContractVersion;

        /// <summary>
        /// Wires the core to the kernel. Touches NO Revit API: on the autoload path this runs inside the
        /// add-in's OnStartup, where there is no UIApplication, no active document and no valid Revit API
        /// context at all. Anything Revit-shaped happens later, from <see cref="HandleRequest"/> via
        /// <see cref="IHarnessKernel.Dispatch"/>.
        /// </summary>
        public void Start(IHarnessKernel kernel)
        {
            if (kernel == null)
            {
                throw new ArgumentNullException(nameof(kernel));
            }

            _status.MarkStarted(DateTime.UtcNow);
            _kernel = kernel;
            _graph = GraphOps.ForKernel(kernel);
            _router = new CoreRouter(kernel, _status, _graph);

            // Wiring failure must not stop the core: graph ops then answer "no source" and the sink slot stays empty.
            try { AttachRevitGraph(_graph, _graphSlot); }
            catch (Exception ex) { SafeLog(kernel, "ERROR", "graph wiring failed: " + ex.Message); }

            // Honoured only because Start runs inside the kernel's start scope (WP-1.6a). The kernel
            // contract says SubscribeAppEvents never throws; Start must still succeed if it does.
            try { _appEvents = kernel.SubscribeAppEvents(AppEventSink); }
            catch (Exception ex) { _appEvents = null; SafeLog(kernel, "ERROR", "app-event subscription failed: " + ex.Message); }

            SafeLog(kernel, "INFO", "core started (v" + CoreStatus.CoreVersion + ", contract v" +
                ProtocolConstants.ContractVersion + ").");
        }

        /// <summary>
        /// Disposes the app-event registration (the kernel also revokes it after this returns, so a core
        /// that forgets cannot pin its load context), drops the router and the kernel reference. No UI work;
        /// it blocks up to ~0.9 s joining the graph build thread.
        /// </summary>
        public void Stop()
        {
            var kernel = _kernel;
            var events = Interlocked.Exchange(ref _appEvents, null);
            try { events?.Dispose(); } catch (Exception) { }
            // Clear the slot first: no further event may reach the graph sink once the graph is shutting down.
            _graphSlot.Target = null;
            var graph = Interlocked.Exchange(ref _graph, null);
            try { graph?.Shutdown(900); } catch (Exception) { }
            _router = null;
            _kernel = null;

            SafeLog(kernel, "INFO", "core stopped.");
        }

        /// <summary>
        /// Transport-thread entry point; <paramref name="op"/> is authoritative. Returns only
        /// Protocol-declared <see cref="PipeResponse"/> subclasses and never throws - after
        /// <see cref="Stop"/> it answers with an error rather than a NullReferenceException, because the
        /// kernel (or an abandoned work item) can still reach a stopped core while a swap is in progress.
        /// </summary>
        public PipeResponse HandleRequest(string op, string requestJson, Action? onQueued)
        {
            var router = _router;
            if (router == null)
            {
                return new ErrorResponse
                {
                    Code = ErrorCodes.NoCore,
                    Message = "the harness core is not started; run rvtharness reload-core",
                };
            }

            return router.Route(op, requestJson, onQueued);
        }

        /// <inheritdoc />
        public IDictionary<string, object?> DescribeStatus() => _status.Describe();

        private static void SafeLog(IHarnessKernel? kernel, string level, string message)
        {
            try
            {
                kernel?.Log(level, message, null);
            }
            catch (Exception)
            {
                // Logging must never take a core entry point down.
            }
        }

        private sealed class NoOpAppEventSink : IHarnessAppEventSink
        {
            public bool WantsIdle => false;

            public void OnDocumentOpened(object document)
            {
            }

            public void OnDocumentClosing(object document)
            {
            }

            public void OnDocumentChanged(object document, object eventArgs)
            {
            }

            public void OnIdle(int budgetMs)
            {
            }
        }
    }
}
