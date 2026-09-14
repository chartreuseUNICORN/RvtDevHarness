using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// The human's "Accept Change" ribbon button (change-preview design §7). This is the ONLY path that
    /// replays a previewed change for real: it is manifest-loaded into the never-reloadable shim and
    /// reachable only by a human click — no protocol op, no CLI verb and no request field can issue the
    /// one-shot replay permit it takes here, exactly as with <see cref="OpenTransactionGateCommand"/>.
    ///
    /// It replays the bytes the human was shown (the change-set id is their SHA-256), never whatever the
    /// CLI's shared scratch path holds now, and it neither reads nor changes the global transaction gate:
    /// accepting one change must not leave the session more permissive than the human left it.
    ///
    /// No dialogs, ever (a modal here would block the UI thread and time out every in-flight request):
    /// every refusal is one INFO log line plus the <c>message</c> Revit shows in its own status area.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class AcceptChangeCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                var store = PendingChangeState.Store;

                // (a) A request holding the single work-item slot may be mid-transaction on this document.
                // Replaying underneath it would interleave two writers on the UI thread.
                if (HarnessEventHandlerState.Handler?.IsBusy == true)
                {
                    message = "Accept refused: a harness request is in flight. Try again when it finishes.";
                    SafeInfo("AcceptChangeCommand: Accept refused: a harness request is in flight.");
                    return Result.Cancelled;
                }

                // (b) Nothing awaiting a human: none/stale/already-resolved all land here. Deliberately
                // strict — a stale set describes a document state that no longer exists.
                if (!store.TryBeginAccept(out var option) || option == null)
                {
                    message = "Accept refused: nothing is awaiting a human (state=" + store.State + "). Re-preview the change.";
                    SafeInfo("AcceptChangeCommand: Accept refused: nothing is awaiting a human (state=" + store.State + ").");
                    return Result.Cancelled;
                }

                return Replay(commandData, option, ref message);
            }
            catch (Exception ex)
            {
                message = "Accept failed: " + ex.Message;
                SafeError("AcceptChangeCommand: unexpected failure.", ex);
                return Result.Cancelled;
            }
        }

        /// <summary>
        /// Loads the retained bytes, replays the previewed type with <c>DocumentChanged</c> capture on, and
        /// resolves the pending set from what Revit actually produced. Owns the permit's whole lifetime: it
        /// is issued only once the bytes have loaded — so nothing that runs during the load can find one
        /// armed, and a load failure issues none — and revoked in the <c>finally</c> if the replay never
        /// got far enough to consume it.
        /// </summary>
        private static Result Replay(ExternalCommandData commandData, PendingOption option, ref string message)
        {
            var uiApp = commandData?.Application;
            if (uiApp == null)
            {
                // No UIApplication means no context to replay into; refuse before a permit is issued.
                message = "Accept refused: Revit supplied no UIApplication for this click.";
                SafeInfo("AcceptChangeCommand: Accept refused: no UIApplication on the command data.");
                return Result.Cancelled;
            }

            Autodesk.Revit.ApplicationServices.Application? app = null;
            Document? doc = null;
            try
            {
                app = uiApp.Application;
                doc = uiApp.ActiveUIDocument?.Document;
            }
            catch (Exception ex)
            {
                SafeError("AcceptChangeCommand: could not read the active document; the replay diff will not be captured.", ex);
            }

            var added = new HashSet<long>();
            var modified = new HashSet<long>();
            var deleted = new HashSet<long>();

            void OnDocumentChanged(object? sender, DocumentChangedEventArgs e) => Record(e, doc, added, modified, deleted);
            var handler = new EventHandler<DocumentChangedEventArgs>(OnDocumentChanged);

            InvokeOutcome? outcome = null;
            LoadedImpl? impl = null;
            var permitIssued = false;
            var sw = Stopwatch.StartNew();

            try
            {
                try
                {
                    impl = ImplLoader.LoadFromBytes(option.Bytes, option.PdbBytes, OriginalPathFor(option), LogDelegate);
                }
                catch (Exception ex)
                {
                    outcome = InvokeOutcome.Error(ErrorCodes.LoadFailed, "failed to load the accepted bytes: " + ex.Message, ex.ToString());
                }

                if (impl != null)
                {
                    // Issued only AFTER the bytes are loaded, and consumed inside CommandInvoker.Replay
                    // after its own marker check. Loading runs the accepted assembly's module initializer
                    // and any static constructors the loader touches; that code must never execute with a
                    // permit armed, and a load that fails must leave no permit behind at all.
                    TransactionGate.IssueReplayPermit();
                    permitIssued = true;

                    // HarnessOwnsChanges for the duration, so the replay's own commit does not mark a
                    // (newly previewed) set stale through PreviewStaleness.
                    using (PreviewSandbox.OwnChanges())
                    {
                        try
                        {
                            if (app != null)
                            {
                                app.DocumentChanged += handler;
                            }

                            outcome = CommandInvoker.Replay(impl.LoadedAssembly, option.ClassName, uiApp);
                        }
                        catch (Exception ex)
                        {
                            outcome = InvokeOutcome.Error(ErrorCodes.Exception, ex.Message, ex.ToString());
                        }
                        finally
                        {
                            try
                            {
                                if (app != null)
                                {
                                    app.DocumentChanged -= handler;
                                }
                            }
                            catch (Exception ex)
                            {
                                SafeError("AcceptChangeCommand: could not unsubscribe the DocumentChanged capture handler.", ex);
                            }
                        }
                    }
                }
            }
            finally
            {
                sw.Stop();

                try
                {
                    impl?.Dispose();
                }
                catch (Exception ex)
                {
                    SafeError("AcceptChangeCommand: disposing the replayed impl failed.", ex);
                }

                // A permit that nothing consumed (the type was refused, or the replay threw before the
                // marker check) must not survive this click. A load failure now issues none at all, so the
                // usual case here is nothing to do; a permit still pending when none was issued can only
                // have been minted by something else, and is destroyed just the same — never honoured.
                try
                {
                    if (TransactionGate.ReplayPermitPending)
                    {
                        TransactionGate.RevokeReplayPermit(permitIssued
                            ? "the accepted replay did not consume it"
                            : "a permit was pending on an Accept that issued none");
                    }
                }
                catch (Exception ex)
                {
                    SafeError("AcceptChangeCommand: revoking the unused replay permit failed.", ex);
                }
            }

            var result = outcome ?? InvokeOutcome.Error(ErrorCodes.Exception, "the replay produced no outcome");
            return Resolve(uiApp, option, result, added.Count, modified.Count, deleted.Count, sw.ElapsedMilliseconds, ref message);
        }

        /// <summary>
        /// Turns the replay's outcome into a store transition, clears the overlay and refreshes the view and
        /// the ribbon (the same sequence <see cref="KernelServices"/> uses after a preview transition).
        /// </summary>
        private static Result Resolve(
            UIApplication? uiApp,
            PendingOption option,
            InvokeOutcome outcome,
            long actualAdded,
            long actualModified,
            long actualDeleted,
            long elapsedMs,
            ref string message)
        {
            var store = PendingChangeState.Store;
            var succeeded = outcome.Success && (outcome.RawResult == null || outcome.RawResult == Result.Succeeded);

            string state;
            string? divergence;

            if (!succeeded)
            {
                // The store has no "replay-failed" state; the honest representation is that nothing was
                // accepted, with the reason recorded as the divergence note for the agent's next status.
                divergence = "replay failed: " + Describe(outcome);
                state = PendingChangeStates.Rejected;
                store.Resolve(state, divergence);
                message = "Accept failed: " + divergence + " Nothing was accepted.";
                SafeError(
                    "AcceptChangeCommand: replay of '" + option.ClassName + "' (" + option.Id + ") FAILED after " +
                    elapsedMs.ToString(CultureInfo.InvariantCulture) + "ms: " + divergence, null);
            }
            else if (actualAdded == option.Added && actualModified == option.Modified && actualDeleted == option.Deleted)
            {
                state = PendingChangeStates.Accepted;
                divergence = null;
                store.Resolve(state, null);
                message = "Change accepted: " + Counts(actualAdded, actualModified, actualDeleted) + ".";
            }
            else
            {
                state = PendingChangeStates.AcceptedDiverged;
                divergence = "expected " + Counts(option.Added, option.Modified, option.Deleted) +
                    ", got " + Counts(actualAdded, actualModified, actualDeleted);
                store.Resolve(state, divergence);

                // Design §7: NOT rolled back. The human asked for the change and it has been made;
                // divergence is information for the agent's next step, not a veto.
                message = "Change accepted with divergence (" + divergence + "). The change was applied, not rolled back.";
            }

            try
            {
                PreviewOverlayState.Store.Clear();
            }
            catch (Exception ex)
            {
                SafeError("AcceptChangeCommand: clearing the overlay failed.", ex);
            }

            RefreshActiveView(uiApp);
            RefreshRibbon();

            SafeInfo(
                "AcceptChangeCommand: state=" + state +
                ", option='" + option.Label + "' (" + option.Id + ")" +
                ", expected=" + Counts(option.Added, option.Modified, option.Deleted) +
                ", actual=" + Counts(actualAdded, actualModified, actualDeleted) +
                ", ms=" + elapsedMs.ToString(CultureInfo.InvariantCulture) +
                ", stamp=" + (outcome.Stamp ?? "(none)") +
                (divergence == null ? string.Empty : ", divergence=" + divergence));

            // Succeeded whenever the replay actually ran, divergence included.
            return succeeded ? Result.Succeeded : Result.Cancelled;
        }

        /// <summary>
        /// Folds one <c>DocumentChanged</c> event into the replay's diff. Same two filters as
        /// <see cref="PreviewSandbox"/>: this document only, and committed transactions only (an undo or a
        /// group rollback raises the same ids under a different <see cref="UndoOperation"/>). Runs inside
        /// Revit's event pipeline: never throws.
        /// </summary>
        private static void Record(
            DocumentChangedEventArgs? e,
            Document? acceptedDocument,
            HashSet<long> added,
            HashSet<long> modified,
            HashSet<long> deleted)
        {
            try
            {
                if (e == null || e.Operation != UndoOperation.TransactionCommitted)
                {
                    return;
                }

                if (acceptedDocument != null && !IsSameDocument(e.GetDocument(), acceptedDocument))
                {
                    return;
                }

                Collect(e.GetAddedElementIds(), added);
                Collect(e.GetModifiedElementIds(), modified);
                Collect(e.GetDeletedElementIds(), deleted);
            }
            catch (Exception ex)
            {
                SafeError("AcceptChangeCommand: the DocumentChanged capture handler failed; the replay diff may be incomplete.", ex);
            }
        }

        private static void Collect(ICollection<ElementId>? ids, HashSet<long> into)
        {
            if (ids == null)
            {
                return;
            }

            foreach (var id in ids)
            {
                if (id != null)
                {
                    into.Add(id.Value);
                }
            }
        }

        /// <summary>Reference identity, then Equals, then Title+PathName; a comparison failure answers false.</summary>
        private static bool IsSameDocument(Document? candidate, Document accepted)
        {
            try
            {
                if (candidate == null)
                {
                    return false;
                }

                if (ReferenceEquals(candidate, accepted) || candidate.Equals(accepted))
                {
                    return true;
                }

                return string.Equals(candidate.Title, accepted.Title, StringComparison.Ordinal)
                    && string.Equals(candidate.PathName, accepted.PathName, StringComparison.Ordinal);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// The path the loader treats as "where these bytes came from". Nothing reads it: it supplies the
        /// temp file name (net48's <c>LoaderNet48</c> takes only the leaf) and, on net8, the DIRECTORY
        /// <c>LoaderAlc</c> uses as its dependency-probe fallback and as the scoped
        /// <c>HOTRELOAD_IMPL_DIR</c> value.
        ///
        /// That fallback is why this must be ABSOLUTE. A bare file name goes through
        /// <c>Path.GetFullPath</c> inside the loader and resolves against the PROCESS working directory —
        /// Revit's, which the harness does not control and which holds hundreds of DLLs. The probe would
        /// then answer an accepted assembly's dependency reference with whatever file in that directory
        /// happens to match the requested simple name, loading it into the replay's context.
        ///
        /// A per-change-set folder under the harness's own temp root makes the probe answer nothing
        /// instead. It is deliberately NOT created: the loaders own their temp folders (net48 writes into
        /// a fresh <c>run-*</c> dir of its own; net8 stream-loads and never touches disk), and a directory
        /// that does not exist is precisely what makes <c>File.Exists(candidate)</c> false for every
        /// probe. Snippet assemblies reference only the Revit API + BCL, so there is nothing legitimate to
        /// find there anyway.
        /// </summary>
        private static string OriginalPathFor(PendingOption option)
        {
            var label = string.IsNullOrEmpty(option.Label) ? "accepted-change" : option.Label;
            var chars = label.ToCharArray();
            for (var i = 0; i < chars.Length; i++)
            {
                if (!char.IsLetterOrDigit(chars[i]) && chars[i] != '-' && chars[i] != '_')
                {
                    chars[i] = '_';
                }
            }

            var leaf = new string(chars) + ".dll";
            var id = string.IsNullOrEmpty(option.Id) ? "unknown" : option.Id;

            return Path.Combine(Path.GetTempPath(), "RvtDevHarness", "replay", id, leaf);
        }

        private static string Counts(long addedCount, long modifiedCount, long deletedCount)
        {
            return "+" + addedCount.ToString(CultureInfo.InvariantCulture) +
                " ~" + modifiedCount.ToString(CultureInfo.InvariantCulture) +
                " -" + deletedCount.ToString(CultureInfo.InvariantCulture);
        }

        private static string Describe(InvokeOutcome outcome)
        {
            var code = string.IsNullOrEmpty(outcome.ErrorCode) ? "error" : outcome.ErrorCode;
            var text = string.IsNullOrEmpty(outcome.Message) ? "(no message)" : outcome.Message;
            return code + ": " + text;
        }

        private static void RefreshActiveView(UIApplication? uiApp)
        {
            try
            {
                uiApp?.ActiveUIDocument?.RefreshActiveView();
            }
            catch (Exception ex)
            {
                SafeError("AcceptChangeCommand: RefreshActiveView failed; the overlay may linger until the next view change.", ex);
            }
        }

        private static void RefreshRibbon()
        {
            try
            {
                RibbonState.Refresh();
            }
            catch (Exception ex)
            {
                SafeError("AcceptChangeCommand: refreshing the ribbon failed; the button labels may be stale.", ex);
            }
        }

        private static readonly Action<string, Exception?> LogDelegate = (m, ex) =>
        {
            if (ex != null)
            {
                SafeError(m, ex);
            }
            else
            {
                SafeInfo(m);
            }
        };

        private static void SafeInfo(string message)
        {
            try { ShimLog.Info(message); } catch { /* logging must never break a ribbon click */ }
        }

        private static void SafeError(string message, Exception? ex)
        {
            try { ShimLog.Error(message, ex); } catch { /* logging must never break a ribbon click */ }
        }
    }
}
