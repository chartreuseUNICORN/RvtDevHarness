// Wired up in ShimApp: Attach at ShimApp.cs:233 (OnStartup) and Detach at ShimApp.cs:293 (OnShutdown).

using System;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// Keeps a pending previewed change honest (change-preview design §7). A preview shows one outcome
    /// against ONE document state: the overlay, the diff summary and the human's decision all assume the
    /// model has not moved since. So while a set is awaiting-human, any document change the harness did not
    /// make — and any document closing — marks the set <c>stale</c> and clears the overlay, and the ribbon
    /// Accept then refuses it with "re-preview".
    ///
    /// Deliberately strict: a human nudging one pipe invalidates the whole proposal. The alternative
    /// (trying to decide which edits "matter") would mean the harness guessing on the human's behalf about
    /// whether the change they are about to accept is still the change they were shown.
    ///
    /// The harness's own work is excluded by <see cref="PreviewSandbox.HarnessOwnsChanges"/>, not by
    /// unsubscribing: the dry run's inner commit and the accepted replay's commit both raise
    /// <c>DocumentChanged</c>, and a scope flag cannot be defeated by an event arriving in an order we did
    /// not expect. Note the flag is set by the KERNEL around its own operations only; hot-loaded code has
    /// no way to set it for itself (it is <c>internal</c> and there is no protocol path), and if it
    /// reflected in to hold it open, the worst it buys is that its own edits do not mark its own proposal
    /// stale — it cannot make anything acceptable, issue a permit, or open the gate.
    ///
    /// Session-long, attached once from <c>OnStartup</c> like <see cref="SaveSyncGuard"/>, and every
    /// handler body is fully guarded: these run inside Revit's event pipeline and must never throw.
    /// </summary>
    public static class PreviewStaleness
    {
        private static readonly object Gate = new object();

        private static Autodesk.Revit.ApplicationServices.ControlledApplication? _attachedTo;

        /// <summary>Whether the session-long subscription is currently attached. Diagnostics/tests only.</summary>
        public static bool IsAttached
        {
            get { lock (Gate) { return _attachedTo != null; } }
        }

        /// <summary>
        /// Subscribes <c>DocumentChanged</c> and <c>DocumentClosing</c> on the session's
        /// ControlledApplication. Idempotent and never throws — a failure here is logged and leaves the
        /// shim running, with the log recording explicitly that staleness detection is NOT active.
        /// </summary>
        public static void Attach(UIControlledApplication application)
        {
            try
            {
                if (application == null)
                {
                    SafeLog("PreviewStaleness.Attach called with a null UIControlledApplication; staleness detection NOT active.", null, isError: true);
                    return;
                }

                lock (Gate)
                {
                    if (_attachedTo != null)
                    {
                        SafeLog("PreviewStaleness.Attach called again; already attached, ignoring.", null);
                        return;
                    }

                    var controlled = application.ControlledApplication;
                    if (controlled == null)
                    {
                        SafeLog("PreviewStaleness.Attach found no ControlledApplication; staleness detection NOT active.", null, isError: true);
                        return;
                    }

                    controlled.DocumentChanged += OnDocumentChanged;
                    controlled.DocumentClosing += OnDocumentClosing;
                    _attachedTo = controlled;

                    SafeLog("PreviewStaleness attached: a pending previewed change is discarded when the model changes outside the harness.", null);
                }
            }
            catch (Exception ex)
            {
                SafeLog("PreviewStaleness.Attach failed; the session is running WITHOUT preview staleness detection.", ex);
            }
        }

        /// <summary>Unsubscribes both events. Idempotent; never throws.</summary>
        public static void Detach()
        {
            try
            {
                lock (Gate)
                {
                    var controlled = _attachedTo;
                    if (controlled == null)
                    {
                        return;
                    }

                    controlled.DocumentChanged -= OnDocumentChanged;
                    controlled.DocumentClosing -= OnDocumentClosing;
                    _attachedTo = null;

                    SafeLog("PreviewStaleness detached.", null);
                }
            }
            catch (Exception ex)
            {
                SafeLog("PreviewStaleness.Detach failed.", ex);
            }
        }

        private static void OnDocumentChanged(object? sender, DocumentChangedEventArgs e)
        {
            try
            {
                if (PreviewSandbox.HarnessOwnsChanges)
                {
                    // Our own dry run or our own accepted replay. Not staleness.
                    return;
                }

                MarkStale(DescribeTransactions(e));
            }
            catch (Exception ex)
            {
                SafeLog("PreviewStaleness: the DocumentChanged handler failed.", ex);
            }
        }

        private static void OnDocumentClosing(object? sender, DocumentClosingEventArgs e)
        {
            try
            {
                // Any document closing invalidates a pending proposal: even if it is not the one that was
                // previewed, the active document is about to change underneath the overlay.
                MarkStale("document closing");

                // Revit gives a reopened file a new key, so these layers could never be drawn or cleared again.
                if (e?.Document != null)
                {
                    DataOverlayState.Store.Clear(DataOverlayServer.KeyOf(e.Document), 0, null);
                }
            }
            catch (Exception ex)
            {
                SafeLog("PreviewStaleness: the DocumentClosing handler failed.", ex);
            }
        }

        /// <summary>
        /// Marks the pending set stale and clears the overlay, when (and only when) something is actually
        /// awaiting a human. <see cref="PendingChangeStore.MarkStale"/> is itself a no-op in any other
        /// state, so the check here only avoids the overlay clear, the refresh and the log line.
        /// </summary>
        private static void MarkStale(string reason)
        {
            var store = PendingChangeState.Store;
            if (!string.Equals(store.State, PendingChangeStates.AwaitingHuman, StringComparison.Ordinal))
            {
                return;
            }

            store.MarkStale();
            PreviewOverlayState.Store.Clear();

            try
            {
                RibbonState.Refresh();
            }
            catch (Exception ex)
            {
                SafeLog("PreviewStaleness: refreshing the ribbon after marking a change stale failed.", ex);
            }

            SafeLog("PreviewStaleness: the pending previewed change is STALE (" + reason + "); the overlay was cleared and Accept will refuse it.", null);
        }

        private static string DescribeTransactions(DocumentChangedEventArgs? e)
        {
            try
            {
                var names = e?.GetTransactionNames();
                if (names == null || names.Count == 0)
                {
                    return "model changed outside the harness";
                }

                return "model changed outside the harness: " + string.Join(", ", names);
            }
            catch
            {
                return "model changed outside the harness";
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
                // Staleness behaviour must never depend on logging succeeding.
            }
        }
    }
}
