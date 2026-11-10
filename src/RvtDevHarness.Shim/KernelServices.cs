using System;
using System.Collections.Generic;
using Autodesk.Revit.UI;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// The kernel's side of the kernel/core contract (design §19): the ONE object a hot-loaded
    /// <see cref="IHarnessCore"/> is given, and therefore the complete list of things a core can ask the
    /// never-reloadable shim to do.
    ///
    /// What it deliberately does NOT offer: any way to open the transaction gate or lift the save/sync
    /// guard. <see cref="GateOpen"/> and <see cref="SaveGuardActive"/> are read-only views, read LIVE on
    /// every call so a core cannot cache a stale "open" from before a human closed it, and there is no
    /// setter anywhere on <see cref="IHarnessKernel"/>. The rails stay exactly what they were before the
    /// split: human-only, flipped from the ribbon, unreachable from any protocol path.
    ///
    /// What it does offer is the same funnel every transport already used: one dispatch path onto the UI
    /// thread (<see cref="Dispatch"/> → <see cref="RequestDispatcher"/> → the single work-item slot) and
    /// one hot-load path for impls (<see cref="InvokeHotLoaded"/> → <see cref="ImplLoader"/> +
    /// <see cref="CommandInvoker"/>, which still owns the type-side gate decision, the
    /// <see cref="QuerySandbox"/> and the <see cref="RailSnapshot"/> bracket). The core routes and shapes;
    /// it never gets its own queue, its own loader, or its own gate decision.
    ///
    /// Every member is safe to call from a transport thread except <see cref="InvokeHotLoaded"/>, which
    /// must be called from inside a <see cref="Dispatch"/> work item; none of them throws out to the core.
    /// <see cref="InvokePython"/> must also be called from a TRANSPORT thread, never from inside a
    /// <see cref="Dispatch"/> work item (the single slot is then occupied and it answers <c>busy</c>; it
    /// cannot deadlock); <see cref="InvokePreview"/> and <see cref="ClearPendingChange"/> keep the
    /// work-item rule.
    ///
    /// Python (WP-1.5c): the gate decision for a Python run is <see cref="PySandbox"/>'s, made from kernel
    /// state it reads itself (never from the op, the request or anything the host returns), and this class
    /// offers no way to open the gate or lift the guard for Python either. The host's identity is
    /// SELF-ASSERTED by whoever registered it: <see cref="PythonHost"/> is evidence for status, a
    /// "same identity" replacement line proves nothing, and neither is an authorisation input.
    /// </summary>
    public sealed class KernelServices : IHarnessKernel
    {
        private readonly RequestDispatcher _dispatcher;
        private readonly string _revitVersion;
        private readonly int _processId;

        public KernelServices(RequestDispatcher dispatcher, string revitVersion, int processId)
        {
            _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
            _revitVersion = revitVersion ?? string.Empty;
            _processId = processId;
        }

        /// <inheritdoc />
        public string RevitVersion => _revitVersion;

        /// <inheritdoc />
        public int ProcessId => _processId;

        /// <summary>
        /// Live read of the human-controlled transaction gate. Visibility only — there is no way back
        /// through this interface to change it (design §2).
        /// </summary>
        public bool GateOpen => TransactionGate.IsOpen;

        /// <summary>
        /// Live read of the save/sync guard. Visibility only, for the same reason as
        /// <see cref="GateOpen"/> (design §3).
        /// </summary>
        public bool SaveGuardActive => SaveSyncGuard.Active;

        /// <summary>
        /// Adapts the core's Revit-free <c>Func&lt;object, PipeResponse&gt;</c> to the kernel's
        /// <c>Func&lt;UIApplication, PipeResponse&gt;</c> and hands it to the ONE dispatcher. Everything
        /// about queueing, busy, ack and timeout (design §6) stays where it was; the core cannot reach
        /// the ExternalEvent, claim the slot, or raise anything itself.
        ///
        /// PINNING (net8): the closure below captures <paramref name="uiWork"/>, which belongs to the
        /// core's collectible load context. A work item abandoned on a client timeout keeps that capture
        /// alive until the handler next fires, so an old core can stay pinned across a swap — accepted and
        /// surfaced as <c>coreAlcLeaks</c> rather than silently tolerated (design §19 pinning rules).
        /// </summary>
        public PipeResponse Dispatch(string opLabel, string requestId, long timeoutMs, Func<object, PipeResponse> uiWork, Action? onQueued)
        {
            var id = requestId ?? string.Empty;

            if (uiWork == null)
            {
                return new ErrorResponse
                {
                    Id = id,
                    Code = ErrorCodes.Exception,
                    Message = "the core dispatched no work.",
                };
            }

            try
            {
                return _dispatcher.Dispatch(
                    string.IsNullOrEmpty(opLabel) ? "core" : opLabel,
                    id,
                    timeoutMs,
                    app => uiWork(app),
                    onQueued);
            }
            catch (Exception ex)
            {
                // Dispatch itself only throws if onQueued (a transport callback) did; surface it as an
                // error response rather than letting it unwind through core code.
                SafeError("KernelServices.Dispatch failed for '" + opLabel + "'.", ex);
                return new ErrorResponse
                {
                    Id = id,
                    Code = ErrorCodes.Exception,
                    Message = ex.Message,
                    Stack = ex.ToString(),
                };
            }
        }

        /// <summary>
        /// The ONE place an <see cref="InvokeOutcome"/> + <see cref="LoadedImpl"/> becomes a
        /// <see cref="HotLoadOutcome"/>. MUST run on the UI thread (from inside a <see cref="Dispatch"/>
        /// work item) — <paramref name="uiApp"/> is the <see cref="UIApplication"/> that work item received.
        ///
        /// Load → invoke → dispose, with the dispose in a <c>finally</c> and BEFORE the outcome is shaped,
        /// so <see cref="LoadedImpl.AlcLeaksAfterDispose"/> is measured after the context unload and is
        /// meaningful to the caller. The gate decision, the query sandbox and the rail bracket all stay
        /// inside <see cref="CommandInvoker.Invoke"/>: the core supplies a path, a class name and an
        /// optional formatter, and buys no exemption by doing so.
        ///
        /// Never throws. A <paramref name="uiApp"/> that is not a <see cref="UIApplication"/> (a core
        /// calling this off the dispatch path, or passing the wrong object) is reported as a failed
        /// outcome — an exception crossing back into core code would be unhandleable there.
        /// </summary>
        public HotLoadOutcome InvokeHotLoaded(string assemblyPath, string fullClassName, object uiApp, Func<object?, string>? formatReturned)
        {
            var app = uiApp as UIApplication;
            if (app == null)
            {
                return Failure(
                    ErrorCodes.Exception,
                    "InvokeHotLoaded requires the UIApplication from a kernel dispatch work item; got " +
                    (uiApp == null ? "null" : uiApp.GetType().FullName) + ".");
            }

            if (string.IsNullOrEmpty(assemblyPath))
            {
                return Failure(ErrorCodes.LoadFailed, "no assemblyPath was supplied.");
            }

            LoadedImpl impl;
            try
            {
                impl = ImplLoader.Load(assemblyPath, LogDelegate);
            }
            catch (Exception ex)
            {
                return Failure(ErrorCodes.LoadFailed, "Failed to load '" + assemblyPath + "': " + ex.Message, ex.ToString());
            }

            // WP-1.5a carry-forward C3: hot-loaded code reaches PythonBridge.RegisterPythonHost with
            // public-only reflection, so the Python host slot is snapshotted around the impl's execution.
            var hostSlotRead = TryReadPythonHost(out var hostBefore);

            InvokeOutcome outcome;
            try
            {
                outcome = CommandInvoker.Invoke(impl.LoadedAssembly, fullClassName, app, suppliedCommandData: null, formatReturned: formatReturned);
            }
            catch (Exception ex)
            {
                // CommandInvoker.Invoke is documented never to throw; belt and braces so a kernel bug
                // cannot escape into the core's call stack.
                outcome = InvokeOutcome.Error(ErrorCodes.Exception, ex.Message, ex.ToString());
            }
            finally
            {
                try
                {
                    impl.Dispose();
                }
                catch (Exception ex)
                {
                    SafeError("KernelServices: disposing the hot-loaded impl failed.", ex);
                }

                if (hostSlotRead)
                {
                    DropPythonHostIfChanged(hostBefore, "run/query/eval");
                }
            }

            if (!outcome.Success)
            {
                return new HotLoadOutcome
                {
                    Success = false,
                    ErrorCode = outcome.ErrorCode ?? ErrorCodes.Exception,
                    Message = outcome.Message,
                    Stack = outcome.Stack,
                    Stamp = outcome.Stamp,
                    RevitResultName = outcome.RevitResultName,
                    Ok = false,
                    DurationMs = outcome.DurationMs,
                    AlcLeaks = impl.AlcLeaksAfterDispose,
                    ImplFolder = impl.ImplFolder,
                };
            }

            return new HotLoadOutcome
            {
                Success = true,
                ErrorCode = null,
                Message = outcome.Message,
                Stack = null,
                Stamp = outcome.Stamp,
                RevitResultName = outcome.RevitResultName,
                Ok = outcome.RawResult == Result.Succeeded,
                DurationMs = outcome.DurationMs,
                AlcLeaks = impl.AlcLeaksAfterDispose,
                ImplFolder = impl.ImplFolder,
            };
        }

        /// <summary>The wrapper message prefix the CLI emits when Revit itself refused the previewed change (design §5).</summary>
        private const string RefusedPrefix = "rvtharness-preview-refused:";

        /// <summary>
        /// The kernel's half of the change-preview loop (design §2). MUST run on the UI thread (from inside
        /// a <see cref="Dispatch"/> work item).
        ///
        /// Load → <see cref="CommandInvoker.InvokePreview"/> (which requires the preview marker, never reads
        /// the transaction gate, and always rolls its dry-run group back) → dispose → record.
        ///
        /// What the core cannot influence, whatever it passes:
        ///   * whether the dry run is sandboxed. There is no unsandboxed branch on this path at all;
        ///   * whether an option becomes acceptable. An option is recorded ONLY when the invocation
        ///     succeeded AND Revit confirmed the rollback AND the wrapper did not report a refusal. A
        ///     not-rolled-back group registers nothing and is logged as SECURITY, because the human would
        ///     otherwise be shown an "accept" for a change that is already in the document;
        ///   * whether a replay may happen. Nothing here issues a replay permit — that is a ribbon click.
        ///
        /// The retained bytes (not the assembly path) are what a later Accept replays, so the change-set id
        /// the human sees identifies exactly the code that ran. Never throws.
        /// </summary>
        public PreviewOutcome InvokePreview(string assemblyPath, string fullClassName, object uiApp, IPreviewCapturer capturer, string label, bool append)
        {
            try
            {
                var app = uiApp as UIApplication;
                if (app == null)
                {
                    return ErrorPreview(Failure(
                        ErrorCodes.Exception,
                        "InvokePreview requires the UIApplication from a kernel dispatch work item; got " +
                        (uiApp == null ? "null" : uiApp.GetType().FullName) + "."));
                }

                if (string.IsNullOrEmpty(assemblyPath))
                {
                    return ErrorPreview(Failure(ErrorCodes.LoadFailed, "no assemblyPath was supplied."));
                }

                if (capturer == null)
                {
                    return ErrorPreview(Failure(ErrorCodes.Exception, "InvokePreview requires an IPreviewCapturer."));
                }

                LoadedImpl impl;
                try
                {
                    impl = ImplLoader.Load(assemblyPath, LogDelegate);
                }
                catch (Exception ex)
                {
                    return ErrorPreview(Failure(ErrorCodes.LoadFailed, "Failed to load '" + assemblyPath + "': " + ex.Message, ex.ToString()));
                }

                PreviewSandboxResult sandbox;
                byte[] bytes;
                byte[]? pdbBytes;
                string? stamp;
                long alcLeaks;
                string? implFolder;

                // WP-1.5a carry-forward C3, as in InvokeHotLoaded: the previewed impl is hot-loaded code too.
                var hostSlotRead = TryReadPythonHost(out var hostBefore);

                try
                {
                    // Read BEFORE the invocation and before the dispose: LoadedImpl clears its assembly
                    // reference on Dispose (net8 collectible-context hygiene), and these bytes are the
                    // thing a human-accepted replay re-loads.
                    bytes = impl.Bytes;
                    pdbBytes = impl.PdbBytes;
                    stamp = BuildStamp.TryReadAssemblyMetadata(impl.LoadedAssembly);

                    sandbox = CommandInvoker.InvokePreview(impl.LoadedAssembly, fullClassName, app, capturer);
                }
                catch (Exception ex)
                {
                    // CommandInvoker.InvokePreview is documented never to throw; belt and braces so a kernel
                    // bug cannot escape into the core's call stack.
                    bytes = new byte[0];
                    pdbBytes = null;
                    stamp = null;
                    sandbox = PreviewSandboxResult.Failed(InvokeOutcome.Error(ErrorCodes.Exception, ex.Message, ex.ToString()));
                }
                finally
                {
                    try
                    {
                        impl.Dispose();
                    }
                    catch (Exception ex)
                    {
                        SafeError("KernelServices: disposing the previewed impl failed.", ex);
                    }

                    if (hostSlotRead)
                    {
                        DropPythonHostIfChanged(hostBefore, "preview");
                    }

                    alcLeaks = impl.AlcLeaksAfterDispose;
                    implFolder = impl.ImplFolder;
                }

                var outcome = sandbox.Outcome;

                if (!outcome.Success)
                {
                    return new PreviewOutcome
                    {
                        Invocation = ToHotLoadOutcome(outcome, alcLeaks, implFolder),
                        State = "error",
                        Ids = sandbox.Ids,
                        Capture = SafeCaptureResult(capturer),
                    };
                }

                if (!sandbox.RolledBack)
                {
                    // The dry run's changes may still be in the document. Registering an option here would
                    // offer the human an "Accept" for something already applied, and a "Reject" that does
                    // not undo it. Fail loudly instead.
                    SafeError(
                        "SECURITY: the preview transaction group for '" + fullClassName +
                        "' was not confirmed rolled back; nothing was registered and no option is offered.",
                        null);

                    return new PreviewOutcome
                    {
                        Invocation = Failure(ErrorCodes.Exception, "preview group was not rolled back; nothing registered"),
                        State = "error",
                        Ids = sandbox.Ids,
                        Capture = SafeCaptureResult(capturer),
                    };
                }

                var capture = SafeCaptureResult(capturer);
                var ids = sandbox.Ids;
                var invocation = ToHotLoadOutcome(outcome, alcLeaks, implFolder);

                // Revit itself refused the change (the wrapper's failure preprocessor rolled the inner
                // transaction back). Terminal on arrival: there is nothing to accept, so no option is
                // recorded and the overlay is left exactly as it was.
                if ((outcome.Message ?? string.Empty).StartsWith(RefusedPrefix, StringComparison.Ordinal))
                {
                    return new PreviewOutcome
                    {
                        Invocation = invocation,
                        State = "previewed-refused",
                        Ids = ids,
                        Capture = capture,
                    };
                }

                var added = ids.Added?.Length ?? 0;
                var modified = ids.Modified?.Length ?? 0;
                var deleted = ids.Deleted?.Length ?? 0;

                if (added == 0 && modified == 0 && deleted == 0)
                {
                    // The snippet ran and changed nothing. Also nothing to accept.
                    return new PreviewOutcome
                    {
                        Invocation = invocation,
                        State = "previewed-empty",
                        Ids = ids,
                        Capture = capture,
                    };
                }

                var option = new PendingOption(
                    label: string.IsNullOrEmpty(label) ? Ops.Preview : label,
                    bytes: bytes,
                    pdbBytes: pdbBytes,
                    className: fullClassName ?? string.Empty,
                    stamp: stamp,
                    summary: capture?.Summary ?? new Dictionary<string, object?>(),
                    mesh: capture?.Mesh,
                    added: added,
                    modified: modified,
                    deleted: deleted,
                    createdUtc: DateTime.UtcNow);

                var store = PendingChangeState.Store;
                var index = append ? store.Append(option) : store.Replace(option);

                // The overlay always shows the SELECTED option, which an append does not change.
                PreviewOverlayState.Store.Set(store.Selected?.Mesh);
                RefreshActiveView(app);
                SafeRefreshRibbon();

                return new PreviewOutcome
                {
                    Invocation = invocation,
                    ChangeSetId = option.Id,
                    State = PendingChangeStates.AwaitingHuman,
                    Ids = ids,
                    Capture = capture,
                    OptionIndex = index,
                    OptionCount = store.OptionCount,
                };
            }
            catch (Exception ex)
            {
                SafeError("KernelServices.InvokePreview failed.", ex);
                return ErrorPreview(Failure(ErrorCodes.Exception, ex.Message, ex.ToString()));
            }
        }

        /// <summary>
        /// Withdraws the pending change set and clears the overlay. MUST run on the UI thread. This is the
        /// ONLY pending-change transition a protocol path can drive, and it can only ever make the harness
        /// LESS permissive — there is no protocol way to create, select or accept an option. Never throws.
        /// </summary>
        public bool ClearPendingChange(object uiApp)
        {
            try
            {
                var had = PendingChangeState.Store.Clear();
                PreviewOverlayState.Store.Clear();
                RefreshActiveView(uiApp as UIApplication);
                SafeRefreshRibbon();
                return had;
            }
            catch (Exception ex)
            {
                SafeError("KernelServices.ClearPendingChange failed.", ex);
                return false;
            }
        }

        /// <summary>Reads the capturer's result without letting a throwing core property break the preview.</summary>
        private static PreviewCaptureResult? SafeCaptureResult(IPreviewCapturer? capturer)
        {
            try
            {
                return capturer?.Result;
            }
            catch (Exception ex)
            {
                SafeError("KernelServices: reading IPreviewCapturer.Result failed; the preview continues without a capture.", ex);
                return null;
            }
        }

        /// <summary>Redraws the active view so the overlay change is visible. Guarded: no active document is normal.</summary>
        private static void RefreshActiveView(UIApplication? app)
        {
            try
            {
                app?.ActiveUIDocument?.RefreshActiveView();
            }
            catch (Exception ex)
            {
                SafeError("KernelServices: RefreshActiveView failed; the overlay may not redraw until the next view change.", ex);
            }
        }

        private static void SafeRefreshRibbon()
        {
            try
            {
                RibbonState.Refresh();
            }
            catch (Exception ex)
            {
                SafeError("KernelServices: refreshing the ribbon after a preview transition failed.", ex);
            }
        }

        private static PreviewOutcome ErrorPreview(HotLoadOutcome invocation) => new PreviewOutcome
        {
            Invocation = invocation,
            State = "error",
        };

        private static HotLoadOutcome ToHotLoadOutcome(InvokeOutcome outcome, long alcLeaks, string? implFolder) => new HotLoadOutcome
        {
            Success = outcome.Success,
            ErrorCode = outcome.Success ? null : (outcome.ErrorCode ?? ErrorCodes.Exception),
            Message = outcome.Message,
            Stack = outcome.Success ? null : outcome.Stack,
            Stamp = outcome.Stamp,
            RevitResultName = outcome.RevitResultName,
            Ok = outcome.Success && outcome.RawResult == Result.Succeeded,
            DurationMs = outcome.DurationMs,
            AlcLeaks = alcLeaks,
            ImplFolder = implFolder,
        };

        /// <summary>The shim's duck-typed result serializer. Never throws (a failure degrades to a message).</summary>
        public string FormatResult(object? value)
        {
            try
            {
                return ResultSerializer.ToMessage(value);
            }
            catch (Exception ex)
            {
                return "(result formatter failed: " + ex.Message + ")";
            }
        }

        /// <summary>
        /// Writes one core log line through <see cref="ShimLog"/>, prefixed so core lines are greppable
        /// apart from kernel lines. Unknown levels are logged at Info rather than dropped. Never throws:
        /// this is called from core code that has no way to handle a logging failure.
        /// </summary>
        public void Log(string level, string message, Exception? ex)
        {
            try
            {
                var text = "core: " + (message ?? string.Empty);
                switch ((level ?? string.Empty).Trim().ToUpperInvariant())
                {
                    case "ERROR":
                    case "ERR":
                    case "FATAL":
                    case "WARN":
                    case "WARNING":
                        ShimLog.Error(text, ex);
                        break;
                    case "DEBUG":
                    case "DBG":
                    case "TRACE":
                    case "VERBOSE":
                        ShimLog.Debug(text, ex);
                        break;
                    default:
                        if (ex != null)
                        {
                            ShimLog.Error(text, ex);
                        }
                        else
                        {
                            ShimLog.Info(text);
                        }
                        break;
                }
            }
            catch (Exception)
            {
                // Logging must never throw back into the core.
            }
        }

        /// <summary>
        /// Registers <paramref name="sink"/> with the kernel's <see cref="AppEventRelay"/>. Honoured only while a
        /// core's Start runs (<see cref="CoreHost"/> opens the scope); otherwise an inert registration. A null
        /// <paramref name="sink"/> is accepted. Never throws.
        /// </summary>
        public IDisposable SubscribeAppEvents(IHarnessAppEventSink sink)
        {
            try
            {
                return AppEventRelayState.Relay.Subscribe(sink);
            }
            catch (Exception ex)
            {
                SafeError("KernelServices.SubscribeAppEvents failed.", ex);
                return NoOpRegistration.Instance;
            }
        }

        /// <summary>
        /// Runs ONE request through the registered Python host (WP-1.5c): liveness → the host read ONCE →
        /// op shape check → the keep flag → the ONE dispatcher / ExternalEvent → <see cref="PySandbox.Run"/>
        /// on the UI thread, inside the <see cref="HarnessEventHandler"/> <see cref="RailSnapshot"/> bracket.
        /// MUST be called from a transport thread: from inside a work item the single slot is occupied and
        /// the answer is <c>busy</c> (no deadlock). A run that outlives <paramref name="timeoutMs"/> is NOT
        /// cancelled; its answer is lost (dispatcher <c>Abandoned</c> semantics).
        /// <para>
        /// Returns a full <see cref="PipeResponse"/> envelope, ALWAYS: an <see cref="ErrorResponse"/>
        /// (<c>"type":"error"</c>, carrying <paramref name="runId"/>) or, on success, a
        /// <see cref="CoreResultResponse"/> (<c>"type":"result"</c>, <c>"op":"core.py"</c>) whose
        /// <c>data</c> is the host's JSON object merged with the kernel's keys. The host's object is nested
        /// under <c>data</c>, so nothing the host returns can sit at the envelope's top level: pick the
        /// variant by the envelope's <c>type</c> (kernel-written, via <see cref="PipeResponse.Parse"/>), never by
        /// keys inside <c>data</c> (WP-1.5b carry-forward C5).
        /// </para>
        /// Never throws. Never logs <paramref name="requestJson"/>, the host's answer or its stack; the op
        /// reaches the log only as the dispatcher's label, and only after the shape check.
        /// </summary>
        public string InvokePython(string op, string requestJson, string? runId, long timeoutMs)
        {
            try
            {
                // 1. Only the live kernel copy serves Python (PythonBridge.MarkLive, ShimApp.OnStartup).
                if (!PythonBridge.IsLive)
                {
                    return PyError(ErrorCodes.PyHostUnavailable, "the Python bridge is not live in this shim copy", runId);
                }

                // 2. Read ONCE: a registration landing mid-call takes effect for the NEXT call; this call keeps
                // the delegate it read, and PySandbox never reads the registry again.
                var host = PythonBridge.Registry.Current;
                if (host == null)
                {
                    return PyError(ErrorCodes.PyHostUnavailable, "no Python host is registered", runId);
                }

                // 3. Shape check; constant text, the client's op is never echoed.
                if (!PySandboxDecision.IsSafeOp(op))
                {
                    return PyError(ErrorCodes.Exception, "invalid python op", runId);
                }

                // 4. The keep flag, computed on EXACTLY the string forwarded to the host below (null and
                // garbage give false: roll back). It can only lower privilege; PySandbox decides from the gate.
                var forwarded = requestJson ?? string.Empty;
                var keep = PySandboxDecision.ParseKeep(forwarded);

                // 5. The ONE work-item slot and the ONE ExternalEvent. The WorkItem is built on this thread,
                // so it inherits the caller's request scope for log tagging (WP-1.7); busy, timeout and the
                // degraded-startup denial come back as ErrorResponses and are passed on unchanged in code.
                var id = "py-" + Guid.NewGuid().ToString("N").Substring(0, 8);
                var response = _dispatcher.Dispatch("py:" + op, id, timeoutMs, app => PySandbox.Run(app, host, op, forwarded, runId, keep), null);

                // 6.
                return UnwrapPython(response, runId);
            }
            catch (Exception ex)
            {
                SafeError("KernelServices.InvokePython failed.", ex);
                return PyError(ErrorCodes.Exception, ex.Message, runId, ex.ToString());
            }
        }

        /// <summary>
        /// Identity of the registered Python host, or null. Always a NEW, re-sanitised
        /// <see cref="PythonHostIdentity"/>: the registry's own record has public setters, so handing it out
        /// would let a core (or anything that mutated it) rewrite what the next log line prints
        /// (WP-1.5a carry-forward C1). SELF-ASSERTED by the registrant: evidence, never an authorisation
        /// input. Never throws.
        /// </summary>
        public PythonHostIdentity? PythonHost
        {
            get
            {
                try
                {
                    var r = PythonBridge.Registry.Current;
                    if (r == null)
                    {
                        return null;
                    }

                    var stored = r.Identity;
                    return new PythonHostIdentity
                    {
                        ExtensionPath = PythonHostRegistry.Sanitize(stored.ExtensionPath, PythonHostRegistry.MaxExtensionPathLength),
                        Engine = PythonHostRegistry.Sanitize(stored.Engine, PythonHostRegistry.MaxEngineLength),
                        RegisteredAtUtc = stored.RegisteredAtUtc,
                    };
                }
                catch (Exception ex)
                {
                    SafeError("KernelServices.PythonHost failed.", ex);
                    return null;
                }
            }
        }

        /// <summary>An <see cref="ErrorResponse"/> envelope for the Python path; always carries <paramref name="runId"/>.</summary>
        private static string PyError(string code, string message, string? runId, string? stack = null) =>
            new ErrorResponse
            {
                Code = code,
                Message = message,
                Stack = stack,
                RunId = runId,
            }.Encode();

        /// <summary>
        /// Turns the dispatcher's answer into the string <see cref="InvokePython"/> returns, always a full
        /// envelope (see there). An error keeps its code and text; the internal <c>py-</c> work-item id is
        /// dropped (the caller stamps its own). A success is re-encoded as a <see cref="CoreResultResponse"/>
        /// and read back once: if the frame cannot be read back as a successful core result (for example the
        /// host's object is nested too deeply to ride one level down inside <c>data</c>), the caller gets an
        /// explicit error rather than a silent <c>"ok":false,"data":null</c>. Runs on the transport thread.
        /// </summary>
        private static string UnwrapPython(PipeResponse? response, string? runId)
        {
            if (response is ErrorResponse e)
            {
                if (string.IsNullOrEmpty(e.RunId))
                {
                    e.RunId = runId;
                }

                e.Id = string.Empty;
                return e.Encode();
            }

            if (response is CoreResultResponse r)
            {
                var envelope = new CoreResultResponse { Op = r.Op, Ok = r.Ok, Data = r.Data }.Encode();

                bool framed;
                try
                {
                    framed = PipeResponse.Parse(envelope) is CoreResultResponse back && back.Ok == r.Ok;
                }
                catch (Exception)
                {
                    framed = false;
                }

                if (framed)
                {
                    return envelope;
                }

                return PyError(
                    ErrorCodes.Exception,
                    "the Python run finished but its result could not be framed for the wire (nested too deeply or not re-encodable); " +
                    "whether its changes were kept is in 'rvtharness logs' (the python sandbox line) - inspect the model",
                    runId);
            }

            return PyError(ErrorCodes.Exception, "the Python run produced no usable response", runId);
        }

        /// <summary>
        /// Reads the Python host slot before hot-loaded code runs (WP-1.5a carry-forward C3). False when it
        /// could not be read, in which case no comparison is made afterwards. Never throws.
        /// </summary>
        private static bool TryReadPythonHost(out PythonHostRegistry.Registration? current)
        {
            try
            {
                current = PythonBridge.Registry.Current;
                return true;
            }
            catch (Exception ex)
            {
                current = null;
                SafeError("KernelServices: could not read the Python host slot before a hot-loaded execution.", ex);
                return false;
            }
        }

        /// <summary>
        /// After hot-loaded code ran: if the Python host slot no longer holds the registration it held before
        /// (reference comparison; every registration is a new object), hot-loaded code registered or cleared
        /// a host - it has no legitimate reason to. The slot is CLEARED (fail closed: the registry has no way
        /// to put the previous registration back, so Python answers <c>py-host-unavailable</c> until the
        /// real host registers again, e.g. a pyRevit Reload) and a SECURITY line is logged with kernel-assigned
        /// generations only, never the self-asserted identity. Not a decision input for any rail. Work the
        /// impl deferred past this point (Idling, another thread) is outside the window, as for
        /// <see cref="RailSnapshot"/>. Never throws.
        /// </summary>
        private static void DropPythonHostIfChanged(PythonHostRegistry.Registration? before, string context)
        {
            try
            {
                var after = PythonBridge.Registry.Current;
                if (ReferenceEquals(before, after))
                {
                    return;
                }

                PythonBridge.Registry.Clear();
                SafeError(
                    "SECURITY: the Python host slot changed while hot-loaded code ran (" + context + "; generation " +
                    (before == null ? "none" : before.Generation.ToString(System.Globalization.CultureInfo.InvariantCulture)) + " -> " +
                    (after == null ? "none" : after.Generation.ToString(System.Globalization.CultureInfo.InvariantCulture)) +
                    "). Hot-loaded code has no reason to register a Python host; the slot was cleared and Python requests " +
                    "answer py-host-unavailable until the Python host registers again.",
                    null);
            }
            catch (Exception ex)
            {
                SafeError("KernelServices: checking the Python host slot after a hot-loaded execution failed.", ex);
            }
        }

        private sealed class NoOpRegistration : IDisposable
        {
            public static readonly NoOpRegistration Instance = new NoOpRegistration();

            public void Dispose()
            {
            }
        }

        private static HotLoadOutcome Failure(string code, string message, string? stack = null) => new HotLoadOutcome
        {
            Success = false,
            ErrorCode = code,
            Message = message,
            Stack = stack,
            RevitResultName = string.Empty,
            Ok = false,
        };

        private static readonly Action<string, Exception?> LogDelegate = SafeLog;

        private static void SafeLog(string message, Exception? ex)
        {
            try
            {
                if (ex != null)
                {
                    ShimLog.Error(message, ex);
                }
                else
                {
                    ShimLog.Info(message);
                }
            }
            catch (Exception)
            {
                // logging must never throw on the UI thread
            }
        }

        private static void SafeError(string message, Exception? ex)
        {
            try
            {
                ShimLog.Error(message, ex);
            }
            catch (Exception)
            {
                // ignore
            }
        }
    }
}
