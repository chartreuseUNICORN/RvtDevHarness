using System;
using System.Collections.Generic;
using RvtDevHarness.Core.Docs;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Core.Docs
{
    /// <summary>
    /// The Revit-free stand-in for the core's <c>DocSessionFactory</c>, compiled ONLY into this test project (same
    /// pattern as the <c>PreviewCapturerFactory</c> stand-in in PreviewHandlerTests.cs). The real factory casts the
    /// work item's object to a Revit <c>UIApplication</c> and cannot compile here. This one hands back the "UI app"
    /// itself when a test put an <see cref="IDocSession"/> there (router-level tests set
    /// <c>FakeHarnessKernel.UiApp</c> to a <see cref="RvtDevHarness.Tests.Unit.DocFakeSession"/>), else an empty fake.
    /// </summary>
    internal static class DocSessionFactory
    {
        internal static IDocSession Create(object uiApp) =>
            uiApp as IDocSession ?? new RvtDevHarness.Tests.Unit.DocFakeSession();
    }
}

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// Scriptable <see cref="IDocSession"/> that simulates a small set of open documents and records every call, so
    /// the tests can assert both the response and that a refused request made no Revit-side call.
    /// </summary>
    internal sealed class DocFakeSession : IDocSession
    {
        public List<DocInfo> Docs { get; } = new List<DocInfo>();

        /// <summary>Every call, as "Method" or "Method:arg".</summary>
        public List<string> Calls { get; } = new List<string>();

        public DocFileProbe Probe { get; set; } = new DocFileProbe { IsSavedInCurrentVersion = true, Format = "2024" };

        /// <summary>When set, <see cref="Activate"/> returns this instead of simulating a clean switch.</summary>
        public DocActivateOutcome? ActivateResult { get; set; }

        /// <summary>When set, <see cref="OpenFile"/> runs this on <see cref="Docs"/> instead of simulating a clean open.</summary>
        public Action<List<DocInfo>, string>? OpenBehavior { get; set; }

        /// <summary>When set, <see cref="CloseUnmodified"/> returns this instead of closing.</summary>
        public DocCloseOutcome? CloseResult { get; set; }

        /// <summary>When set, the named method ("ListDocuments", "ProbeFile", "Activate", "OpenFile", "CloseUnmodified") throws <see cref="ThrowWith"/>.</summary>
        public string? ThrowOn { get; set; }

        public Exception? ThrowWith { get; set; }

        public DocInfo? LastCloseTarget { get; private set; }
        public DocInfo? LastActivateTarget { get; private set; }
        public string? LastOpenPath { get; private set; }

        public DocFakeSession Add(string title, string path, bool active = false, bool modified = false, bool linked = false,
            bool workshared = false, string? centralPath = null)
        {
            Docs.Add(new DocInfo
            {
                Title = title,
                Path = path,
                Active = active,
                Modified = modified,
                Linked = linked,
                Workshared = workshared,
                CentralPath = centralPath,
            });
            return this;
        }

        public int CountOf(string method)
        {
            var n = 0;
            foreach (var call in Calls)
            {
                if (call == method || call.StartsWith(method + ":", StringComparison.Ordinal))
                {
                    n++;
                }
            }
            return n;
        }

        public IList<DocInfo> ListDocuments()
        {
            Record("ListDocuments");
            var copy = new List<DocInfo>();
            for (var i = 0; i < Docs.Count; i++)
            {
                var d = Docs[i];
                copy.Add(new DocInfo
                {
                    Handle = i,
                    Title = d.Title,
                    Path = d.Path,
                    Active = d.Active,
                    Workshared = d.Workshared,
                    Detached = d.Detached,
                    CentralPath = d.CentralPath,
                    Modified = d.Modified,
                    Linked = d.Linked,
                    Family = d.Family,
                    ReadOnlyFile = d.ReadOnlyFile,
                });
            }
            return copy;
        }

        public DocFileProbe ProbeFile(string path)
        {
            Record("ProbeFile", path);
            return Probe;
        }

        public DocActivateOutcome Activate(DocInfo target)
        {
            Record("Activate", target.Title);
            LastActivateTarget = target;
            if (ActivateResult != null)
            {
                return ActivateResult;
            }

            for (var i = 0; i < Docs.Count; i++)
            {
                Docs[i].Active = i == target.Handle;
            }
            return new DocActivateOutcome { CountBefore = Docs.Count, CountAfter = Docs.Count, ActiveIsTarget = true };
        }

        public DocOpenOutcome OpenFile(string path)
        {
            Record("OpenFile", path);
            LastOpenPath = path;
            var before = Docs.Count;
            if (OpenBehavior != null)
            {
                OpenBehavior(Docs, path);
                return new DocOpenOutcome { CountBefore = before, CountAfter = Docs.Count };
            }

            foreach (var d in Docs)
            {
                d.Active = false;
            }
            Docs.Add(new DocInfo { Title = System.IO.Path.GetFileNameWithoutExtension(path), Path = path, Active = true });
            return new DocOpenOutcome { CountBefore = before, CountAfter = Docs.Count };
        }

        public DocCloseOutcome CloseUnmodified(DocInfo target)
        {
            Record("CloseUnmodified", target.Title);
            LastCloseTarget = target;
            if (CloseResult.HasValue)
            {
                return CloseResult.Value;
            }

            Docs.RemoveAt(target.Handle);
            return DocCloseOutcome.Closed;
        }

        private void Record(string method, string? arg = null)
        {
            Calls.Add(arg == null ? method : method + ":" + arg);
            if (ThrowOn == method && ThrowWith != null)
            {
                throw ThrowWith;
            }
        }
    }

    /// <summary>
    /// Minimal <see cref="IHarnessKernel"/> for the doc ops: a settable gate and Revit version, and a
    /// <see cref="Dispatch"/> that runs the work inline with <see cref="UiApp"/> and records what it was given.
    /// (The shared <c>FakeHarnessKernel</c> has a fixed closed gate.)
    /// </summary>
    internal sealed class DocFakeKernel : IHarnessKernel
    {
        public string RevitVersion { get; set; } = "2024";
        public int ProcessId => 4242;
        public bool GateOpen { get; set; }
        public bool SaveGuardActive => true;

        public object UiApp { get; set; } = new object();

        public int DispatchCalls { get; private set; }
        public string? LastOpLabel { get; private set; }
        public string? LastRequestId { get; private set; }
        public long LastTimeoutMs { get; private set; }
        public int OnQueuedCalls { get; private set; }
        public List<string> LogCalls { get; } = new List<string>();

        public PipeResponse Dispatch(string opLabel, string requestId, long timeoutMs, Func<object, PipeResponse> uiWork, Action? onQueued)
        {
            DispatchCalls++;
            LastOpLabel = opLabel;
            LastRequestId = requestId;
            LastTimeoutMs = timeoutMs;
            if (onQueued != null)
            {
                OnQueuedCalls++;
                onQueued();
            }
            return uiWork(UiApp);
        }

        public HotLoadOutcome InvokeHotLoaded(string assemblyPath, string fullClassName, object uiApp, Func<object?, string>? formatReturned) =>
            throw new NotSupportedException("doc ops never hot-load");

        public PreviewOutcome InvokePreview(string assemblyPath, string fullClassName, object uiApp, IPreviewCapturer capturer, string label, bool append) =>
            throw new NotSupportedException("doc ops never preview");

        public bool ClearPendingChange(object uiApp) => throw new NotSupportedException("doc ops never clear previews");

        public string FormatResult(object? value) => value?.ToString() ?? "null";

        public void Log(string level, string message, Exception? ex) => LogCalls.Add(level + ":" + message);

        public IDisposable SubscribeAppEvents(IHarnessAppEventSink sink) =>
            throw new NotSupportedException("doc ops never subscribe to events");

        public string InvokePython(string op, string requestJson, string? runId, long timeoutMs) =>
            throw new NotSupportedException("doc ops never call Python");

        /// <summary>A real store, with one document.</summary>
        internal RvtDevHarness.Shim.DataOverlayStore Overlays { get; } = new RvtDevHarness.Shim.DataOverlayStore();

        public string? SetOverlayLayer(object uiApp, OverlayLayer layer) => Overlays.Set(1, layer, DateTime.UtcNow);

        public int ClearOverlayLayers(object uiApp, long viewId, string? name) => Overlays.Clear(1, viewId, name);

        public IList<OverlayLayerInfo> DescribeOverlayLayers(object uiApp) => Overlays.Describe(1);

        public PythonHostIdentity? PythonHost => null;
    }
}
