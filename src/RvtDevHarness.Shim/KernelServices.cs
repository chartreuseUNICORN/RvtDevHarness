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
        /// Contract v3 stub: no event source is wired yet, so this registers nothing and hands back a
        /// no-op registration. A null <paramref name="sink"/> is accepted. Never throws.
        /// </summary>
        public IDisposable SubscribeAppEvents(IHarnessAppEventSink sink) => NoOpRegistration.Instance;

        /// <summary>
        /// Contract v3 stub: no Python host can register yet, so every call answers
        /// <see cref="ErrorCodes.PyHostUnavailable"/>. Deliberately logs nothing: <paramref name="requestJson"/>
        /// may later carry a token. Never throws.
        /// </summary>
        public string InvokePython(string op, string requestJson, string? runId, long timeoutMs) =>
            new ErrorResponse
            {
                Code = ErrorCodes.PyHostUnavailable,
                Message = "no Python host is registered",
                RunId = runId,
            }.Encode();

        /// <summary>Contract v3 stub: no Python host is registered.</summary>
        public PythonHostIdentity? PythonHost => null;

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
