using System;
using System.Collections.Generic;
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
    public sealed class HarnessCore : IHarnessCore
    {
        private readonly CoreStatus _status = new CoreStatus();

        // Written on the UI thread by Start/Stop, read on transport threads by HandleRequest, so both are
        // volatile: a request thread must never see a half-published router, nor a stale one after Stop.
        // Nulling on Stop is also a pinning rule (design section 19): the kernel nulls its reference to a
        // swapped-out core before disposing its load context, and a stopped core must not keep the kernel
        // (or its own router) alive on the other side of that.
        private volatile CoreRouter? _router;
        private volatile IHarnessKernel? _kernel;

        /// <summary>The sink this core would subscribe with <see cref="IHarnessKernel.SubscribeAppEvents"/>;
        /// a no-op for now (nothing subscribes yet).</summary>
        internal IHarnessAppEventSink AppEventSink { get; } = new NoOpAppEventSink();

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
            _router = new CoreRouter(kernel, _status);

            SafeLog(kernel, "INFO", "core started (v" + CoreStatus.CoreVersion + ", contract v" +
                ProtocolConstants.ContractVersion + ").");
        }

        /// <summary>
        /// Drops the router and the kernel reference. Returns immediately: no blocking, no UI. There is
        /// nothing subscribed to unsubscribe from yet - a later core that subscribes to Revit events must
        /// unsubscribe HERE, since the kernel logs a Stop slower than ~1s at ERROR and swaps regardless.
        /// </summary>
        public void Stop()
        {
            var kernel = _kernel;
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
