using System;
using System.Collections.Generic;

namespace RvtDevHarness.Protocol
{
    /// <summary>
    /// Result of one hot-loaded impl invocation, as reported by the kernel to the core.
    /// Revit-free by construction: the Revit result enum is carried as its name only.
    /// </summary>
    public sealed class HotLoadOutcome
    {
        /// <summary>Whether the load + gate check + invocation all completed without a harness-level failure.</summary>
        public bool Success { get; set; }

        /// <summary>On failure, one of <see cref="ErrorCodes"/>; null on success.</summary>
        public string? ErrorCode { get; set; }

        /// <summary>Human-readable message: the formatted result on success, the failure reason otherwise.</summary>
        public string Message { get; set; } = string.Empty;

        /// <summary>Stack trace for an exception failure; null otherwise.</summary>
        public string? Stack { get; set; }

        /// <summary>Build stamp read from the loaded assembly's metadata; null when unreadable.</summary>
        public string? Stamp { get; set; }

        /// <summary>Name of the Revit Result enum value the impl returned (e.g. "Succeeded"); empty when it did not run.</summary>
        public string RevitResultName { get; set; } = string.Empty;

        /// <summary>Whether the impl itself reported success (Result.Succeeded).</summary>
        public bool Ok { get; set; }

        /// <summary>Wall-clock duration of the invocation in milliseconds.</summary>
        public long DurationMs { get; set; }

        /// <summary>Alive-but-unloaded impl load contexts after this invocation (net8 only); 0 on net48.</summary>
        public long AlcLeaks { get; set; }

        /// <summary>Temp folder the impl was copied into, for diagnostics; null when none was used.</summary>
        public string? ImplFolder { get; set; }
    }

    /// <summary>
    /// The services the never-reloadable kernel (the shim) offers to the hot-loaded harness core.
    /// Implemented by the kernel; the core only consumes it.
    /// </summary>
    public interface IHarnessKernel
    {
        /// <summary>The Revit version the kernel is running in, e.g. "2024".</summary>
        string RevitVersion { get; }

        /// <summary>The host Revit process id.</summary>
        int ProcessId { get; }

        /// <summary>Whether the human-controlled transaction gate is currently open (read-only visibility).</summary>
        bool GateOpen { get; }

        /// <summary>Whether the Save/SaveAs/Sync-to-Central guard is armed (read-only visibility).</summary>
        bool SaveGuardActive { get; }

        /// <summary>
        /// Runs <paramref name="uiWork"/> on the Revit UI thread through the ONE work-item slot.
        /// <paramref name="opLabel"/> is for logs only - it is never a permission input.
        /// <paramref name="uiWork"/> receives the Revit UIApplication as <see cref="object"/> (the core casts it).
        /// <paramref name="onQueued"/>, when non-null, is invoked once the work item has been accepted.
        /// </summary>
        PipeResponse Dispatch(string opLabel, string requestId, long timeoutMs, Func<object, PipeResponse> uiWork, Action? onQueued);

        /// <summary>
        /// Loads, gate-checks, runs and disposes a hot-loaded impl. MUST be called on the UI thread
        /// (i.e. from inside a <see cref="Dispatch"/> work item), with <paramref name="uiApp"/> being the
        /// UIApplication handed to that work item. <paramref name="formatReturned"/>, when non-null, formats
        /// the impl's returned value; it MUST be pure and retain nothing - the object graph it walks belongs
        /// to the impl's load context and keeping a reference to any part of it pins that context.
        /// </summary>
        HotLoadOutcome InvokeHotLoaded(string assemblyPath, string fullClassName, object uiApp, Func<object?, string>? formatReturned);

        /// <summary>The kernel's result serializer; never throws.</summary>
        string FormatResult(object? value);

        /// <summary>Writes to the kernel's log. <paramref name="level"/> is a log-level name, e.g. "INFO"/"ERROR".</summary>
        void Log(string level, string message, Exception? ex);
    }

    /// <summary>
    /// The hot-loadable harness core. Exactly one public type in the core assembly implements this.
    /// <para>
    /// TRUST BOUNDARY: the core is harness code INSIDE the trust boundary - it is long-lived, runs on
    /// transport threads, and is NOT constrained by the type-based gate decision (that invariant covers
    /// hot-loaded impls only). What still holds: no protocol path opens the transaction gate or lifts the
    /// save guard; impls still go through the kernel's CommandInvoker with gate + QuerySandbox +
    /// RailSnapshot; the kernel brackets every core entry point it controls with RailSnapshot; and the
    /// autoloaded core recorded in last-core.json is hash-verified before it is loaded.
    /// </para>
    /// </summary>
    public interface IHarnessCore
    {
        /// <summary>The core's compiled-in <see cref="ProtocolConstants.ContractVersion"/>; the kernel refuses a mismatch.</summary>
        int ContractVersion { get; }

        /// <summary>
        /// Called once on the UI thread after load, bracketed by the kernel's RailSnapshot.
        /// <para>
        /// MUST NOT touch a Revit document, and must not assume one exists. On the autoload path this runs
        /// during the add-in's <c>OnStartup</c>, where there is no <c>UIApplication</c>, no active document,
        /// and no valid Revit API context at all - a core that opens a document, starts a transaction, or
        /// reads the active view here will take Revit's startup down with it. Wire up state and
        /// subscriptions here; do Revit work from <see cref="HandleRequest"/> via
        /// <see cref="IHarnessKernel.Dispatch"/>.
        /// </para>
        /// </summary>
        void Start(IHarnessKernel kernel);

        /// <summary>
        /// Called on the UI thread when this core is being swapped out or the shim shuts down.
        /// MUST return within ~1s: no blocking, no UI, and it must unsubscribe everything it subscribed to.
        /// </summary>
        void Stop();

        /// <summary>
        /// Handles one request. Runs on a TRANSPORT thread (pipe/HTTP), not the UI thread - use
        /// <see cref="IHarnessKernel.Dispatch"/> for anything that touches Revit. <paramref name="op"/> is
        /// authoritative (it comes from the URL path or the pipe op), not whatever the JSON body claims.
        /// MUST return Protocol-declared <see cref="PipeResponse"/> subclasses only, so the kernel can
        /// serialize the answer without knowing the core's types. <paramref name="onQueued"/>, when non-null,
        /// is invoked once the request has been accepted, so the transport can ack.
        /// </summary>
        PipeResponse HandleRequest(string op, string requestJson, Action? onQueued);

        /// <summary>Status bag copied by the kernel into ping's "coreStatus" (nested, capped, guarded).</summary>
        IDictionary<string, object?> DescribeStatus();
    }
}
