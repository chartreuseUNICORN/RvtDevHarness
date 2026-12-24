using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// The four change-preview decisions a HUMAN can take on a pending set (change-preview design §7/§8),
    /// factored out of the ribbon commands so that every human control surface runs the same bodies: the
    /// manifest-loaded ribbon buttons (<see cref="AcceptChangeCommand"/>, <see cref="RejectChangeCommand"/>,
    /// <see cref="PrevOptionCommand"/>, <see cref="NextOptionCommand"/>) and the modeless options bar, which
    /// reaches them through <see cref="PreviewDecisionEvents"/> so its click lands in valid API context.
    ///
    /// Sharing the bodies does not widen the trust surface. <see cref="Accept"/> is still the ONLY path that
    /// replays a previewed change for real, and it is still reachable only from a human click: this class is
    /// <c>internal</c> to the never-reloadable shim, it is not exposed through <see cref="KernelServices"/> or
    /// <c>IHarnessKernel</c>, no protocol op or CLI verb routes here, and the <c>RvtDevHarness.Shim</c>
    /// assembly stays unresolvable from hot-loaded code (design §19.4). No protocol path can issue the
    /// one-shot replay permit <see cref="Replay"/> takes out here, exactly as with
    /// <see cref="OpenTransactionGateCommand"/>.
    ///
    /// Accept replays the bytes the human was shown (the change-set id is their SHA-256), never whatever the
    /// CLI's shared scratch path holds now, and it neither reads nor changes the global transaction gate:
    /// accepting one change must not leave the session more permissive than the human left it.
    ///
    /// No dialogs, ever (a modal here would block the UI thread and time out every in-flight request): every
    /// refusal is one log line (SECURITY for a run-posted Accept, INFO otherwise; a failure is an ERROR line)
    /// plus the <c>message</c> out parameter. That text never reaches Revit on a non-Succeeded result: Revit
    /// shows a non-empty command <c>message</c> in a modal dialog on Cancelled/Failed (H1.5-1), so the ribbon
    /// commands log it and hand Revit an empty one, and the options bar logs it too. Only a Succeeded
    /// outcome's text is handed to Revit.
    ///
    /// The <c>origin</c> argument is LOG-ONLY ("ribbon" or "options-bar"). It is never a permission input and
    /// no rail decision is ever made from it — both surfaces are equally human, and both are equally refused
    /// when a request holds the work-item slot.
    /// </summary>
    internal static class PreviewDecisions
    {
        /// <summary>
        /// The human's "Accept Change" decision. Refuses while a harness request holds the single work-item
        /// slot, refuses when nothing is awaiting a human, and otherwise replays the retained bytes.
        /// </summary>
        internal static Result Accept(UIApplication? uiApp, string origin, out string message)
        {
            message = string.Empty;
            PreviewRibbon.SafeInfo("PreviewDecisions.Accept: requested from " + Describe(origin) + ".");

            try
            {
                // A run can post the Accept command (design §8.1 E1). Asked before anything else, so a refused
                // Accept neither reads nor consumes the human's pending change and issues no replay permit.
                if (!HumanCommandContext.TryAllow("AcceptChange", uiApp != null,
                        HarnessEventHandlerState.Handler?.IsBusy == true, out var refusal))
                {
                    message = "Accept refused: " + refusal;
                    return Result.Cancelled;
                }

                var store = PendingChangeState.Store;

                // (a) A request holding the single work-item slot may be mid-transaction on this document.
                // Replaying underneath it would interleave two writers on the UI thread.
                if (HarnessEventHandlerState.Handler?.IsBusy == true)
                {
                    message = "Accept refused: a harness request is in flight. Try again when it finishes.";
                    PreviewRibbon.SafeInfo("PreviewDecisions.Accept: refused: a harness request is in flight.");
                    return Result.Cancelled;
                }

                // (b) Nothing awaiting a human: none/stale/already-resolved all land here. Deliberately
                // strict — a stale set describes a document state that no longer exists.
                if (!store.TryBeginAccept(out var option) || option == null)
                {
                    message = "Accept refused: nothing is awaiting a human (state=" + store.State + "). Re-preview the change.";
                    PreviewRibbon.SafeInfo("PreviewDecisions.Accept: refused: nothing is awaiting a human (state=" + store.State + ").");
                    return Result.Cancelled;
                }

                var approval = StartupApprovalRail.Capture();
                try
                {
                    return Replay(uiApp, option, ref message);
                }
                finally
                {
                    // Around the whole replay, so it also covers the impl's unload.
                    StartupApprovalRail.RemoveIfChanged(approval, option.ClassName);
                }
            }
            catch (Exception ex)
            {
                message = "Accept failed: " + ex.Message;
                PreviewRibbon.SafeError("PreviewDecisions.Accept: unexpected failure.", ex);
                return Result.Cancelled;
            }
        }

        /// <summary>
        /// The human's "Reject Change" decision. Withdraws the pending set without replaying anything:
        /// nothing was ever applied to the document, so this only forgets the retained bytes and takes the
        /// overlay down.
        /// </summary>
        internal static Result Reject(UIApplication? uiApp, string origin, out string message)
        {
            message = string.Empty;
            PreviewRibbon.SafeInfo("PreviewDecisions.Reject: requested from " + Describe(origin) + ".");

            try
            {
                var store = PendingChangeState.Store;

                if (!store.TryBeginAccept(out var option) || option == null)
                {
                    message = "Reject: nothing is pending (state=" + store.State + ").";
                    PreviewRibbon.SafeInfo("PreviewDecisions.Reject: nothing pending (state=" + store.State + ").");
                    return Result.Cancelled;
                }

                store.Resolve(PendingChangeStates.Rejected, null);
                PreviewRibbon.ClearOverlayAndRefresh(uiApp);

                message = "Change rejected: '" + option.Label + "' was discarded. Nothing was applied.";
                PreviewRibbon.SafeInfo("PreviewDecisions.Reject: rejected option '" + option.Label + "' (" + option.Id + ").");
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                message = "Reject failed: " + ex.Message;
                PreviewRibbon.SafeError("PreviewDecisions.Reject: unexpected failure.", ex);
                return Result.Cancelled;
            }
        }

        /// <summary>
        /// The human's "◀ Prev Option" / "Next ▶ Option" decision: cycles the overlay through the pending
        /// alternatives an agent proposed (change-preview design §8). Purely a selection change — nothing is
        /// loaded, nothing is replayed, and <see cref="Accept"/> still commits whichever option is showing.
        /// </summary>
        internal static Result Cycle(UIApplication? uiApp, bool forward, string origin, out string message)
        {
            message = string.Empty;

            var what = forward ? "PreviewDecisions.Next" : "PreviewDecisions.Prev";
            PreviewRibbon.SafeInfo(what + ": requested from " + Describe(origin) + ".");

            try
            {
                var store = PendingChangeState.Store;

                if (!string.Equals(store.State, PendingChangeStates.AwaitingHuman, StringComparison.Ordinal))
                {
                    message = "No previewed change to cycle (state=" + store.State + ").";
                    PreviewRibbon.SafeInfo(what + ": nothing pending (state=" + store.State + ").");
                    return Result.Cancelled;
                }

                if (store.OptionCount < 2)
                {
                    message = "Only one option was proposed; there is nothing to cycle to.";
                    PreviewRibbon.SafeInfo(what + ": only " + store.OptionCount.ToString(CultureInfo.InvariantCulture) + " option(s); nothing to cycle to.");
                    return Result.Cancelled;
                }

                var moved = forward ? store.Next() : store.Prev();
                if (!moved)
                {
                    message = "The pending set changed; nothing to cycle to.";
                    PreviewRibbon.SafeInfo(what + ": the store refused the cycle (state=" + store.State + ").");
                    return Result.Cancelled;
                }

                var selected = store.Selected;
                PreviewRibbon.ShowOverlayAndRefresh(uiApp, selected?.Mesh);

                var position = (store.SelectedIndex + 1).ToString(CultureInfo.InvariantCulture) + "/" +
                    store.OptionCount.ToString(CultureInfo.InvariantCulture);
                var label = selected?.Label ?? string.Empty;

                message = "Showing option " + position + " '" + label + "'.";
                PreviewRibbon.SafeInfo(what + ": showing option " + position + " '" + label + "'.");
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                message = "Cycling options failed: " + ex.Message;
                PreviewRibbon.SafeError(what + ": unexpected failure.", ex);
                return Result.Cancelled;
            }
        }

        /// <summary>
        /// Loads the retained bytes, replays the previewed type with <c>DocumentChanged</c> capture on, and
        /// resolves the pending set from what Revit actually produced. Owns the permit's whole lifetime: it
        /// is issued only once the bytes have loaded — so a load failure issues none — and revoked in the
        /// <c>finally</c>, BEFORE the impl is unloaded, if the replay never got far enough to consume it.
        ///
        /// Takes the <see cref="UIApplication"/> directly rather than an <see cref="ExternalCommandData"/>,
        /// because the options bar reaches this through an ExternalEvent handler and has no command data of
        /// its own. The null-UIApplication refusal stays BEFORE any permit is issued.
        /// </summary>
        private static Result Replay(UIApplication? uiApp, PendingOption option, ref string message)
        {
            if (uiApp == null)
            {
                // No UIApplication means no context to replay into; refuse before a permit is issued.
                message = "Accept refused: Revit supplied no UIApplication for this decision.";
                PreviewRibbon.SafeInfo("PreviewDecisions.Accept: refused: no UIApplication for this decision.");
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
                PreviewRibbon.SafeError("PreviewDecisions.Accept: could not read the active document; the replay diff will not be captured.", ex);
            }

            var added = new HashSet<long>();
            var modified = new HashSet<long>();
            var deleted = new HashSet<long>();

            void OnDocumentChanged(object? sender, DocumentChangedEventArgs e) => Record(e, doc, added, modified, deleted);
            var handler = new EventHandler<DocumentChangedEventArgs>(OnDocumentChanged);

            InvokeOutcome? outcome = null;
            LoadedImpl? impl = null;
            var permitIssued = false;
            var unloadTampered = false;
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
                    // after its own marker check. Loading itself (LoadFromStream on net8, Assembly.LoadFile
                    // on net48) runs no impl code, and Replay's checks before its rail bracket read metadata
                    // only (GetType, GetCustomAttributesData), so the impl's first code (module initializer,
                    // static constructors) runs inside that bracket. Issuing after the load keeps the
                    // permit's armed window short, and a load that fails leaves no permit behind at all.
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
                                PreviewRibbon.SafeError("PreviewDecisions.Accept: could not unsubscribe the DocumentChanged capture handler.", ex);
                            }
                        }
                    }
                }
            }
            finally
            {
                sw.Stop();

                // A permit that nothing consumed (the type was refused, or the replay threw before the
                // marker check) must not survive this decision. A load failure now issues none at all, so
                // the usual case here is nothing to do; a permit still pending when none was issued can only
                // have been minted by something else, and is destroyed just the same — never honoured.
                // Revoked BEFORE the unload below, so unload code never runs with a permit armed (and the
                // unload bracket's snapshot then holds "no permit", so a permit armed by unload code is
                // reverted and reported as tamper rather than silently matching a pending one).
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
                    PreviewRibbon.SafeError("PreviewDecisions.Accept: revoking the unused replay permit failed.", ex);
                }

                // The unload can run impl code (AssemblyLoadContext.Unloading, finalizers) AFTER the replay's
                // own bracket restored the rails, so it runs inside a bracket of its own (WP-1.4e). Never throws.
                unloadTampered = RailSnapshot.DisposeBracketed(impl, option.ClassName + " (unload)");

                // On R25 the impl's Unloading handler runs inside that dispose, after Replay's own stamp.
                HumanCommandContext.MarkHarnessActivity();
            }

            var result = outcome ?? InvokeOutcome.Error(ErrorCodes.Exception, "the replay produced no outcome");
            if (unloadTampered)
            {
                // A tampered unload turns even a successful replay into the rail-tamper error (Rejected below).
                var parts = RailTamper.ToErrorParts(option.ClassName, result.Success, result.Message, result.Stack);
                result = InvokeOutcome.Error(RailTamper.ErrorCode, parts.Message, parts.Stack, result.Stamp);
            }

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
                // Exception: after a rail-tamper report the replay may already have committed, so the
                // human is told to inspect the model (the state stays Rejected; no Protocol change).
                divergence = "replay failed: " + Describe(outcome);
                state = PendingChangeStates.Rejected;
                store.Resolve(state, divergence);
                message = "Accept failed: " + divergence + (RailTamper.IsReport(outcome.Message)
                    ? " The rails were tampered with; the change MAY HAVE BEEN APPLIED - inspect the model."
                    : " Nothing was accepted.");
                PreviewRibbon.SafeError(
                    "PreviewDecisions.Accept: replay of '" + option.ClassName + "' (" + option.Id + ") FAILED after " +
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

            PreviewRibbon.ClearOverlayAndRefresh(uiApp);

            PreviewRibbon.SafeInfo(
                "PreviewDecisions.Accept: state=" + state +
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
                PreviewRibbon.SafeError("PreviewDecisions.Accept: the DocumentChanged capture handler failed; the replay diff may be incomplete.", ex);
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
#if R23
                    // Revit 2023's ElementId has no Value (64-bit arrives in 2024); IntegerValue is its 32-bit accessor.
                    into.Add(id.IntegerValue);
#else
                    into.Add(id.Value);
#endif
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

        /// <summary>Log-only rendering of the calling surface; never a permission input.</summary>
        private static string Describe(string origin)
        {
            return string.IsNullOrEmpty(origin) ? "(unknown surface)" : origin;
        }

        private static readonly Action<string, Exception?> LogDelegate = (m, ex) =>
        {
            if (ex != null)
            {
                PreviewRibbon.SafeError(m, ex);
            }
            else
            {
                PreviewRibbon.SafeInfo(m);
            }
        };
    }

    /// <summary>
    /// The bits the preview decisions share: guarded logging and the "overlay, view, ribbon" refresh
    /// sequence <see cref="KernelServices"/> runs after a preview transition. Every member swallows its own
    /// failures — a cosmetic refresh must never fail a human's decision, and there is no dialog to report it
    /// in.
    /// </summary>
    internal static class PreviewRibbon
    {
        /// <summary>Takes the overlay down, redraws the open views and relabels the buttons.</summary>
        internal static void ClearOverlayAndRefresh(UIApplication? uiApp)
        {
            try
            {
                PreviewOverlayState.Store.Clear();
            }
            catch (Exception ex)
            {
                SafeError("Preview ribbon: clearing the overlay failed.", ex);
            }

            RedrawOpenViews(uiApp);
            RefreshRibbon();
        }

        /// <summary>Shows <paramref name="mesh"/> (null draws nothing), redraws the open views and relabels the buttons.</summary>
        internal static void ShowOverlayAndRefresh(UIApplication? uiApp, PreviewMesh? mesh)
        {
            try
            {
                PreviewOverlayState.Store.Set(mesh);
            }
            catch (Exception ex)
            {
                SafeError("Preview ribbon: setting the overlay mesh failed.", ex);
            }

            RedrawOpenViews(uiApp);
            RefreshRibbon();
        }

        /// <summary>
        /// Redraws every open view of the active document (not only the active one, so a plan tiled next to a
        /// 3D view picks up the overlay change too). Guarded: no active document is normal.
        /// </summary>
        internal static void RedrawOpenViews(UIApplication? uiApp)
        {
            try
            {
                uiApp?.ActiveUIDocument?.UpdateAllOpenViews();
            }
            catch (Exception ex)
            {
                SafeError("Preview ribbon: UpdateAllOpenViews failed; the overlay may not redraw until the next view change.", ex);
            }
        }

        internal static void RefreshRibbon()
        {
            try
            {
                RibbonState.Refresh();
            }
            catch (Exception ex)
            {
                SafeError("Preview ribbon: refreshing the ribbon failed; the button labels may be stale.", ex);
            }
        }

        internal static void SafeInfo(string message)
        {
            try { ShimLog.Info(message); } catch { /* logging must never break a human's click */ }
        }

        internal static void SafeError(string message, Exception? ex)
        {
            try { ShimLog.Error(message, ex); } catch { /* logging must never break a human's click */ }
        }
    }
}
