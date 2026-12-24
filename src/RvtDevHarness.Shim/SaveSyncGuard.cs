using System;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// Default-on protection against hot-loaded code (or anything else in the session) persisting work
    /// to disk (design section 3). While <see cref="Active"/> is true the shim cancels the three
    /// cancellable pre-events - <c>DocumentSaving</c>, <c>DocumentSavingAs</c> and
    /// <c>DocumentSynchronizingWithCentral</c> - and logs the attempt with the document title.
    ///
    /// Like <see cref="TransactionGate"/>, the override is human-only: <see cref="Allow"/> and
    /// <see cref="Restore"/> are reachable solely from the ribbon
    /// (<see cref="AllowSaveAndSyncCommand"/>). There is deliberately no protocol op, request field or
    /// environment switch that lifts it, so an LLM driving the CLI cannot disarm it. The one exception is
    /// the START state: the human's hand-edited <c>startup.json</c> can ask for the guard to start lifted,
    /// applied once in <c>ShimApp.OnStartup</c> through the one-shot <see cref="AllowAtStartup"/>.
    ///
    /// Event handlers run inside Revit's save pipeline: none of them may throw, so every handler body
    /// is fully guarded and a logging failure is swallowed.
    /// </summary>
    public static class SaveSyncGuard
    {
        private static readonly object Gate = new object();

        private static ControlledApplicationHolder? _attachedTo;

        /// <summary>
        /// How many Python runs are in flight (WP-1.12). While any is, every save-type event is cancelled even
        /// when the human lifted the guard; the guard state and this counter are independent causes and neither
        /// touches the other. In memory only, one instance, never reassigned; no protocol path, request field or
        /// ribbon command clears it. internal members only: hygiene, not a boundary against NonPublic reflection.
        /// </summary>
        private static readonly PyRunFlag PythonRun = new PyRunFlag();

        /// <summary>
        /// Whether Save / SaveAs / Sync-to-Central are currently blocked. Starts true (armed). The flag
        /// itself lives in the Revit-free <see cref="SaveSyncGuardState"/> so <see cref="RailSnapshot"/>
        /// can read/restore it without dragging Revit into the unit tests.
        /// </summary>
        public static bool Active => SaveSyncGuardState.IsActive;

        /// <summary>
        /// Lifts the guard for the rest of the session. Human-only (ribbon). internal: hygiene, not a
        /// boundary against reflection. RailSnapshot detects a guard left lifted (the flag compare); a lift,
        /// Save and re-arm inside one run, or a direct write to the flag state, is a residual
        /// (RailSnapshot.cs 'RESIDUAL RISK').
        /// </summary>
        internal static void Allow()
        {
            SaveSyncGuardState.Set(false);
            SafeLog("SaveSyncGuard DISARMED by the ribbon: Save/SaveAs/SynchronizeWithCentral are now allowed.", null);
        }

        /// <summary>
        /// Lifts the guard at Revit start because the human's hand-edited <c>startup.json</c> asked for it
        /// (<c>saveSyncGuardActive: false</c>). Called ONLY by <c>ShimApp.OnStartup</c>, before the ExternalEvent,
        /// the core autoload and either transport exist (source-pinned). One-shot: the flag write goes through
        /// <see cref="SaveSyncGuardState.TryLiftAtStartup"/>, which refuses once <see cref="StartupRailSeal"/> is
        /// sealed, so this can never become a runtime way to lift the guard. A refusal is logged at ERROR and
        /// changes nothing. Never throws. internal: hygiene, not a boundary against NonPublic reflection.
        /// </summary>
        /// <param name="source">What asked for it (the startup.json path); logged.</param>
        /// <returns>True when the guard was lifted; false when the call was refused.</returns>
        internal static bool AllowAtStartup(string source)
        {
            var label = string.IsNullOrEmpty(source) ? "(unknown source)" : source;
            try
            {
                if (SaveSyncGuardState.TryLiftAtStartup())
                {
                    SafeLog("SECURITY: SaveSyncGuard LIFTED at startup by " + label +
                            " (no ribbon click): Save/SaveAs/SynchronizeWithCentral are not blocked until a human re-arms it.", null, isError: true);
                    return true;
                }

                SafeLog("SECURITY: SaveSyncGuard startup lift REFUSED: the startup apply is sealed; the guard is unchanged (requested by " + label + ").", null, isError: true);
                return false;
            }
            catch (Exception ex)
            {
                SafeLog("SECURITY: SaveSyncGuard startup lift by " + label + " failed; the guard is unchanged.", ex);
                return false;
            }
        }

        /// <summary>
        /// Re-arms the guard. Human-only (ribbon). internal: hygiene, not a boundary against NonPublic
        /// reflection.
        /// </summary>
        internal static void Restore()
        {
            SaveSyncGuardState.Set(true);
            SafeLog("SaveSyncGuard re-armed: Save/SaveAs/SynchronizeWithCentral are blocked again.", null);
        }

        /// <summary>A Python run begins (called only by <c>PySandbox.Run</c>, before the run). Never throws, never logs.</summary>
        internal static void BeginPythonRun()
        {
            PythonRun.BeginRun();
        }

        /// <summary>A Python run ended (called only from the <c>finally</c> of <c>PySandbox.Run</c>). Never throws, never logs.</summary>
        internal static void EndPythonRun()
        {
            PythonRun.EndRun();
        }

        /// <summary>
        /// How many Python runs are in flight (WP-1.12 A1): read only by <c>PySandbox.Run</c>, before its Begin and
        /// after its End, to detect a depth that changed across the run. Read-only: nothing sets the counter to a value.
        /// </summary>
        internal static int PythonRunDepth => PythonRun.Depth;

        /// <summary>
        /// Subscribes the three pre-events on the session's ControlledApplication. Idempotent and
        /// never throws - a failure here is logged and leaves the shim running (but unguarded, which
        /// the log records explicitly). internal: hygiene, not a boundary against NonPublic reflection
        /// (only <c>ShimApp.OnStartup</c> calls it).
        /// </summary>
        internal static void Attach(UIControlledApplication application)
        {
            try
            {
                if (application == null)
                {
                    SafeLog("SaveSyncGuard.Attach called with a null UIControlledApplication; guard NOT attached.", null);
                    return;
                }

                lock (Gate)
                {
                    if (_attachedTo != null)
                    {
                        SafeLog("SaveSyncGuard.Attach called again; already attached, ignoring.", null);
                        return;
                    }

                    var controlled = application.ControlledApplication;
                    if (controlled == null)
                    {
                        SafeLog("SaveSyncGuard.Attach found no ControlledApplication; guard NOT attached.", null);
                        return;
                    }

                    controlled.DocumentSaving += OnDocumentSaving;
                    controlled.DocumentSavingAs += OnDocumentSavingAs;
                    controlled.DocumentSynchronizingWithCentral += OnDocumentSynchronizingWithCentral;
                    _attachedTo = new ControlledApplicationHolder(controlled);

                    SafeLog($"SaveSyncGuard attached (active={SaveSyncGuardState.IsActive}): Save/SaveAs/SynchronizeWithCentral pre-events subscribed.", null);
                }
            }
            catch (Exception ex)
            {
                SafeLog("SaveSyncGuard.Attach failed; the session is running WITHOUT the save/sync guard.", ex);
            }
        }

        /// <summary>
        /// Unsubscribes the three pre-events. Never throws. internal: hygiene, not a boundary against
        /// NonPublic reflection (only <c>ShimApp.OnShutdown</c> calls it). Unhooking leaves
        /// <see cref="SaveSyncGuardState.IsActive"/> unchanged, so <see cref="RailSnapshot"/> cannot see it:
        /// it must never be reachable by public-only reflection from hot-loaded code.
        /// </summary>
        internal static void Detach(UIControlledApplication application)
        {
            try
            {
                lock (Gate)
                {
                    var holder = _attachedTo;
                    if (holder == null)
                    {
                        return;
                    }

                    var controlled = holder.Application;
                    controlled.DocumentSaving -= OnDocumentSaving;
                    controlled.DocumentSavingAs -= OnDocumentSavingAs;
                    controlled.DocumentSynchronizingWithCentral -= OnDocumentSynchronizingWithCentral;
                    _attachedTo = null;

                    SafeLog("SaveSyncGuard detached.", null);
                }
            }
            catch (Exception ex)
            {
                SafeLog("SaveSyncGuard.Detach failed.", ex);
            }
        }

        private static void OnDocumentSaving(object? sender, DocumentSavingEventArgs e)
        {
            Block(e, "Save", e?.Document?.Title);
        }

        private static void OnDocumentSavingAs(object? sender, DocumentSavingAsEventArgs e)
        {
            Block(e, "SaveAs", e?.Document?.Title);
        }

        private static void OnDocumentSynchronizingWithCentral(object? sender, DocumentSynchronizingWithCentralEventArgs e)
        {
            Block(e, "SynchronizeWithCentral", e?.Document?.Title);
        }

        /// <summary>
        /// The single cancel decision. Revit documents these pre-events as cancellable EXCEPT when
        /// raised during application close, so <c>Cancellable</c> is checked before <c>Cancel()</c>;
        /// a non-cancellable occurrence is logged as an error because the operation will proceed.
        /// Must never throw - it runs inside Revit's save pipeline.
        /// </summary>
        private static void Block(RevitAPIPreEventArgs? args, string operation, string? documentTitle)
        {
            try
            {
                var guardActive = SaveSyncGuardState.IsActive;
                var reason = PySandboxDecision.DecideSave(guardActive, PythonRun.InFlight);
                if (args == null || !PySandboxDecision.ShouldCancel(reason))
                {
                    return;
                }

                var title = string.IsNullOrEmpty(documentTitle) ? "(unknown document)" : documentTitle;
                var why = PySandboxDecision.SaveRefusalText(reason);

                if (args.Cancellable)
                {
                    args.Cancel();
                    SafeLog(
                        why.Length == 0
                            ? $"SaveSyncGuard blocked {operation} of '{title}'"
                            : $"SECURITY: SaveSyncGuard blocked {operation} of '{title}': {why}",
                        null,
                        isError: why.Length != 0);
                }
                else
                {
                    SafeLog(
                        $"SaveSyncGuard could NOT block {operation} of '{title}': the event is not cancellable, so the operation proceeds.",
                        null,
                        isError: true);
                }
            }
            catch (Exception ex)
            {
                // Fail closed (WP-1.12 A1, audit N3): a decision that could not be made still cancels a cancellable event.
                try
                {
                    if (args != null && args.Cancellable)
                    {
                        args.Cancel();
                    }
                }
                catch
                {
                    // Nothing may escape into Revit's save pipeline.
                }

                SafeLog($"SaveSyncGuard handler for {operation} failed.", ex, isError: true);
            }
        }

        private static void SafeLog(string message, Exception? ex, bool isError = false)
        {
            try
            {
                if (ex != null || isError)
                {
                    ShimLog.Error(message, ex);
                }
                else
                {
                    ShimLog.Info(message);
                }
            }
            catch
            {
                // Guard behaviour must never depend on logging succeeding.
            }
        }

        /// <summary>Holds the ControlledApplication the handlers were subscribed on, so Detach unsubscribes from the same instance.</summary>
        private sealed class ControlledApplicationHolder
        {
            public ControlledApplicationHolder(Autodesk.Revit.ApplicationServices.ControlledApplication application)
            {
                Application = application;
            }

            public Autodesk.Revit.ApplicationServices.ControlledApplication Application { get; }
        }
    }
}
