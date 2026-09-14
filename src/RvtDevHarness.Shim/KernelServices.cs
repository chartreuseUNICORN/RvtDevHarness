using System;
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
