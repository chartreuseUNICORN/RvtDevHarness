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
    /// Element ids a preview dry run touched, as observed by the kernel's DocumentChanged capture
    /// before the dry run was rolled back. Revit-free: ids are carried as plain longs
    /// (<c>ElementId.Value</c>), never as Revit types.
    /// </summary>
    public sealed class PreviewChangeIds
    {
        /// <summary>Ids of elements the dry run created.</summary>
        public long[] Added { get; set; } = new long[0];

        /// <summary>Ids of elements the dry run modified.</summary>
        public long[] Modified { get; set; } = new long[0];

        /// <summary>Ids of elements the dry run deleted.</summary>
        public long[] Deleted { get; set; } = new long[0];

        /// <summary>Names of the transactions that committed inside the dry run, for the human-facing summary.</summary>
        public string[] TransactionNames { get; set; } = new string[0];
    }

    /// <summary>
    /// Triangulated geometry for the preview overlay, in plain arrays so the kernel can retain it
    /// without pinning the core's load context.
    /// </summary>
    public sealed class PreviewMesh
    {
        /// <summary>Vertex positions as xyz triplets, in Revit internal units (decimal feet).</summary>
        public float[] Positions { get; set; } = new float[0];

        /// <summary>Per-vertex normals as xyz triplets, parallel to <see cref="Positions"/>.</summary>
        public float[] Normals { get; set; } = new float[0];

        /// <summary>Vertex indices, three per triangle; each value indexes a VERTEX, not a float.</summary>
        public int[] Indices { get; set; } = new int[0];

        /// <summary>Lower corner of the mesh bounding box (xyz, decimal feet).</summary>
        public double[] BoundsMin { get; set; } = new double[0];

        /// <summary>Upper corner of the mesh bounding box (xyz, decimal feet).</summary>
        public double[] BoundsMax { get; set; } = new double[0];

        /// <summary>Number of triangles, i.e. <see cref="Indices"/>.Length / 3.</summary>
        public int TriangleCount { get; set; }

        /// <summary>How the geometry was produced: "drawn" | "bbox-only" | "skipped" | "none".</summary>
        public string OverlayMode { get; set; } = string.Empty;
    }

    /// <summary>
    /// What an <see cref="IPreviewCapturer"/> produced for one preview: a wire-ready summary and,
    /// when there is geometry to draw, the overlay mesh.
    /// </summary>
    public sealed class PreviewCaptureResult
    {
        /// <summary>Human- and wire-facing description of the change. MUST contain only primitives,
        /// strings, lists and nested dictionaries: it is copied verbatim into wire responses.</summary>
        public Dictionary<string, object?> Summary { get; set; } = new Dictionary<string, object?>();

        /// <summary>The overlay geometry; null when nothing is drawable.</summary>
        public PreviewMesh? Mesh { get; set; }
    }

    /// <summary>
    /// The core's geometry/identity capture, handed to the kernel for one preview.
    /// <para>
    /// Both methods are called on the UI thread by the kernel, from inside the preview sandbox.
    /// <c>document</c> is the Revit <c>Document</c> as <see cref="object"/> (the core casts it; the
    /// Protocol stays Revit-free). <see cref="CaptureAfter"/> runs while the dry-run TransactionGroup is
    /// still open, so the "after" state is what the document shows; <see cref="CaptureBefore"/> runs once
    /// the group has been rolled back, so the "before" state is back and deleted elements exist again.
    /// </para>
    /// <para>
    /// The kernel retains only <see cref="Result"/>, never the capturer itself: keeping a reference to a
    /// core-owned object would pin the core's collectible load context across a reload-core.
    /// </para>
    /// </summary>
    public interface IPreviewCapturer
    {
        /// <summary>Captures the post-change state while the dry-run group is still open.</summary>
        void CaptureAfter(object document, PreviewChangeIds ids);

        /// <summary>Captures the pre-change state after the dry-run group has been rolled back.</summary>
        void CaptureBefore(object document, PreviewChangeIds ids);

        /// <summary>The accumulated capture. Read by the kernel after both calls; must never be null.</summary>
        PreviewCaptureResult Result { get; }
    }

    /// <summary>
    /// Result of one kernel-run preview: the underlying invocation outcome plus where the option landed
    /// in the kernel's pending change set.
    /// </summary>
    public sealed class PreviewOutcome
    {
        /// <summary>The dry run's invocation outcome; <c>Success == false</c> means the preview failed
        /// and no option was recorded.</summary>
        public HotLoadOutcome Invocation { get; set; } = new HotLoadOutcome();

        /// <summary>Kernel-assigned id of the pending change set; empty when none was created.</summary>
        public string ChangeSetId { get; set; } = string.Empty;

        /// <summary>
        /// "awaiting-human" (previewed and pending a human Accept/Reject), "previewed-refused" (Revit
        /// refused the change, so no option was recorded), "previewed-empty" (the snippet ran but changed
        /// nothing). On a failure <see cref="Invocation"/>.Success is false and this carries "error".
        /// </summary>
        public string State { get; set; } = string.Empty;

        /// <summary>Ids the dry run touched; null when nothing was captured.</summary>
        public PreviewChangeIds? Ids { get; set; }

        /// <summary>The capturer's result; null when nothing was captured.</summary>
        public PreviewCaptureResult? Capture { get; set; }

        /// <summary>Zero-based index of this option within the pending set.</summary>
        public int OptionIndex { get; set; }

        /// <summary>Total number of options now pending.</summary>
        public int OptionCount { get; set; }
    }

    /// <summary>What an <see cref="OverlayBatch"/>'s positions describe.</summary>
    public static class OverlayBatchKinds
    {
        /// <summary>Nine floats per triangle.</summary>
        public const string Triangles = "triangles";

        /// <summary>Six floats per line segment.</summary>
        public const string Lines = "lines";
    }

    /// <summary>
    /// One colour's worth of overlay geometry: unindexed, so there is no index that could point outside it.
    /// </summary>
    public sealed class OverlayBatch
    {
        /// <summary>One of <see cref="OverlayBatchKinds"/>.</summary>
        public string Kind { get; set; } = OverlayBatchKinds.Triangles;

        /// <summary>xyz triplets in Revit internal units (decimal feet).</summary>
        public float[] Positions { get; set; } = new float[0];

        public byte Red { get; set; }

        public byte Green { get; set; }

        public byte Blue { get; set; }

        /// <summary>0 (opaque) to 1 (invisible).</summary>
        public double Transparency { get; set; }
    }

    /// <summary>The Temporary View Properties frame that marks a view the harness is drawing on.</summary>
    public static class VisualizationFrame
    {
        /// <summary>Followed by the name of the AI model doing the work.</summary>
        public const string TitlePrefix = "RvtDevHarness - ";
    }

    /// <summary>
    /// A named overlay the kernel draws in one view while that view shows the <see cref="VisualizationFrame"/>. Plain
    /// arrays only, so the kernel can retain it without pinning the core's load context.
    /// </summary>
    public sealed class OverlayLayer
    {
        /// <summary>Identifies the layer within its view; setting a layer replaces the one of the same name.</summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>What it shows, for a human or an agent reading the list.</summary>
        public string Title { get; set; } = string.Empty;

        /// <summary>Element id of the view it draws in.</summary>
        public long ViewId { get; set; }

        public List<OverlayBatch> Batches { get; set; } = new List<OverlayBatch>();
    }

    /// <summary>What the kernel is currently drawing for one <see cref="OverlayLayer"/>.</summary>
    public sealed class OverlayLayerInfo
    {
        public string Name { get; set; } = string.Empty;

        public string Title { get; set; } = string.Empty;

        public long ViewId { get; set; }

        public int Triangles { get; set; }

        public int Segments { get; set; }

        public DateTime CreatedUtc { get; set; }
    }

    /// <summary>
    /// Identity of the Python host registered with the kernel, surfaced for status.
    /// </summary>
    public sealed class PythonHostIdentity
    {
        /// <summary>Path of the extension that registered the host.</summary>
        public string ExtensionPath { get; set; } = string.Empty;

        /// <summary>The Python engine, e.g. "IronPython 3.4".</summary>
        public string Engine { get; set; } = string.Empty;

        /// <summary>When the host registered.</summary>
        public DateTime RegisteredAtUtc { get; set; }
    }

    /// <summary>
    /// Receiver of Revit application events, subscribed through <see cref="IHarnessKernel.SubscribeAppEvents"/>.
    /// Every parameter is <see cref="object"/> so the Protocol stays Revit-free; the receiver casts.
    /// <para>
    /// All members run on the Revit UI thread, MUST NOT throw out, and MUST NOT retain their arguments.
    /// </para>
    /// </summary>
    public interface IHarnessAppEventSink
    {
        /// <summary>A document was opened; <paramref name="document"/> is the Revit <c>Document</c>.</summary>
        void OnDocumentOpened(object document);

        /// <summary>A document is about to close; <paramref name="document"/> is the Revit <c>Document</c>.</summary>
        void OnDocumentClosing(object document);

        /// <summary>A document changed; <paramref name="eventArgs"/> is the Revit <c>DocumentChangedEventArgs</c>.</summary>
        void OnDocumentChanged(object document, object eventArgs);

        /// <summary>Whether the sink currently wants <see cref="OnIdle"/> calls.</summary>
        bool WantsIdle { get; }

        /// <summary>An idle slot; do at most about <paramref name="budgetMs"/> milliseconds of work.</summary>
        void OnIdle(int budgetMs);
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

        /// <summary>
        /// Dry-runs a preview-marked impl. MUST be called on the UI thread (from inside a
        /// <see cref="Dispatch"/> work item), with <paramref name="uiApp"/> being the UIApplication that
        /// work item received.
        /// <para>
        /// Loads the assembly, REQUIRES the type to carry the [RvtDevHarness.HarnessPreview] marker, and
        /// runs it inside a kernel-owned TransactionGroup that is ALWAYS rolled back - regardless of the
        /// transaction gate's state, which this path neither reads nor changes. The kernel retains the
        /// assembly bytes so a human can later replay the exact same code from the ribbon, records the
        /// option in its pending change set (replacing it, or appending when <paramref name="append"/> is
        /// true) and pushes <paramref name="capturer"/>'s mesh to the overlay.
        /// </para>
        /// <paramref name="capturer"/> is called at the two capture points and is NOT retained: only its
        /// <see cref="IPreviewCapturer.Result"/> crosses back into the kernel.
        /// <para>Never throws; a failure comes back as a <see cref="PreviewOutcome"/> whose
        /// <see cref="PreviewOutcome.Invocation"/> is unsuccessful.</para>
        /// </summary>
        PreviewOutcome InvokePreview(string assemblyPath, string fullClassName, object uiApp, IPreviewCapturer capturer, string label, bool append);

        /// <summary>
        /// Withdraws the kernel's pending change set and clears the preview overlay. MUST be called on
        /// the UI thread (from inside a <see cref="Dispatch"/> work item). Returns whether anything was
        /// actually pending. Never throws.
        /// </summary>
        bool ClearPendingChange(object uiApp);

        /// <summary>
        /// Draws <paramref name="layer"/> in its view of the active document, replacing that view's layer of the same
        /// name, for as long as the view shows the <see cref="VisualizationFrame"/>. MUST be called on the UI thread
        /// (from inside a <see cref="Dispatch"/> work item). It only draws: no document, transaction, gate or pending
        /// preview is touched, and opening the frame is the caller's work. Returns null, or why the layer was refused.
        /// Never throws.
        /// </summary>
        string? SetOverlayLayer(object uiApp, OverlayLayer layer);

        /// <summary>
        /// Removes overlay layers of the active document: those of one view, or of every view when
        /// <paramref name="viewId"/> is 0; only the one called <paramref name="name"/>, or all when null. Same threading
        /// rule. Returns how many were removed. Never throws.
        /// </summary>
        int ClearOverlayLayers(object uiApp, long viewId, string? name);

        /// <summary>The active document's overlay layers, oldest first. Same threading rule. Never throws.</summary>
        IList<OverlayLayerInfo> DescribeOverlayLayers(object uiApp);

        /// <summary>The kernel's result serializer; never throws.</summary>
        string FormatResult(object? value);

        /// <summary>Writes to the kernel's log. <paramref name="level"/> is a log-level name, e.g. "INFO"/"ERROR".</summary>
        void Log(string level, string message, Exception? ex);

        /// <summary>
        /// Subscribes <paramref name="sink"/> to Revit application events. Returns a registration whose
        /// <c>Dispose</c> is idempotent and unsubscribes. Never throws.
        /// </summary>
        IDisposable SubscribeAppEvents(IHarnessAppEventSink sink);

        /// <summary>
        /// Forwards a request to the registered Python host and returns JSON that is either an
        /// <see cref="ErrorResponse"/> or a <see cref="CoreResultResponse"/> (the host's keys sit under the result's
        /// <c>Data</c>). Never throws: any failure (including no host registered, or a call on the Revit UI thread,
        /// which is refused with <c>busy</c>) comes back as an <see cref="ErrorResponse"/> JSON.
        /// </summary>
        string InvokePython(string op, string requestJson, string? runId, long timeoutMs);

        /// <summary>Identity of the registered Python host; null when none is registered.</summary>
        PythonHostIdentity? PythonHost { get; }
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
