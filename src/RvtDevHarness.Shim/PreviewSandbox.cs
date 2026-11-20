using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// What one <see cref="PreviewSandbox.Run"/> produced: the dry run's outcome, the element ids it
    /// touched, whether the kernel-owned group was actually rolled back, and any capturer failure.
    /// </summary>
    public sealed class PreviewSandboxResult
    {
        public PreviewSandboxResult(InvokeOutcome outcome, PreviewChangeIds ids, bool rolledBack, string? captureError)
        {
            Outcome = outcome ?? throw new ArgumentNullException(nameof(outcome));
            Ids = ids ?? new PreviewChangeIds();
            RolledBack = rolledBack;
            CaptureError = captureError;
        }

        /// <summary>The invocation outcome of the previewed type itself.</summary>
        public InvokeOutcome Outcome { get; }

        /// <summary>Ids the dry run added/modified/deleted, plus the inner transaction names. Never null.</summary>
        public PreviewChangeIds Ids { get; }

        /// <summary>
        /// TRUE only when the kernel-owned <see cref="TransactionGroup"/> was actually rolled back and
        /// Revit reported <see cref="TransactionStatus.RolledBack"/>. The caller MUST treat false as a
        /// failure and register nothing: false means the document may still carry the dry run's changes.
        /// It is also false whenever the sandbox never opened (a fail-closed refusal), where the
        /// accompanying <see cref="Outcome"/> is already unsuccessful.
        /// </summary>
        public bool RolledBack { get; }

        /// <summary>Text of a capturer failure, when one occurred; null otherwise. Never fatal.</summary>
        public string? CaptureError { get; }

        /// <summary>A result for a path that never opened the sandbox: unsuccessful outcome, nothing rolled back.</summary>
        public static PreviewSandboxResult Failed(InvokeOutcome outcome)
            => new PreviewSandboxResult(outcome, new PreviewChangeIds(), rolledBack: false, captureError: null);
    }

    /// <summary>
    /// The always-rolled-back dry-run sandbox for <c>[RvtDevHarness.HarnessPreview]</c> types
    /// (change-preview design §2/§3). Sibling of <see cref="QuerySandbox"/>, with one deliberate
    /// difference that is the whole point of the feature:
    ///
    ///   * <see cref="QuerySandbox"/> is SKIPPED when the transaction gate is open, because a human has
    ///     permitted mutation and wrapping an eval-grade session in a rollback would discard work they
    ///     asked for.
    ///   * this sandbox is NEVER skipped. A preview's entire meaning is "do not persist", so the gate's
    ///     state is neither read nor consulted here or in <see cref="CommandInvoker.InvokePreview"/>.
    ///     Skipping it with the gate open would silently turn <c>preview</c> into a second <c>eval</c>.
    ///
    /// The wrapper is a <see cref="TransactionGroup"/> rather than a <see cref="Transaction"/> because the
    /// previewed snippet needs its OWN transaction to commit (that commit is what makes Revit produce the
    /// real geometry we then show the human); the group rolls that commit back wholesale. The group is
    /// rolled back on EVERY exit path — normal return, error outcome, or an exception on its way out to
    /// <see cref="CommandInvoker"/> — and the caller is told, via
    /// <see cref="PreviewSandboxResult.RolledBack"/>, whether Revit actually confirmed it.
    ///
    /// Capture is scoped to this one request: <c>DocumentChanged</c> is subscribed immediately before the
    /// group opens and unsubscribed in the <c>finally</c>, and only events for THIS document with
    /// <see cref="UndoOperation.TransactionCommitted"/> are counted — the group's own rollback raises
    /// <see cref="UndoOperation.TransactionGroupRolledBack"/> and must not be mistaken for a change.
    ///
    /// Everything the sandbox cannot do fails CLOSED: no active document, a read-only document, a document
    /// that already has a transaction open, or a group that will not start, all produce an error outcome
    /// and run nothing. There is deliberately no "run it unsandboxed" fallback (unlike
    /// <see cref="QuerySandbox"/>, where an unsandboxed read-only document is harmless).
    /// </summary>
    internal static class PreviewSandbox
    {
        private const string GroupName = "rvtharness preview (rolled back)";

        // Nesting depth rather than a bare bool: a scope must never clear a flag an outer scope set.
        // Volatile-read through Interlocked because the staleness subscription reads it from Revit's
        // DocumentChanged callback.
        private static int _ownDepth;

        /// <summary>
        /// True while the harness itself is the author of the document changes Revit is reporting — a dry
        /// run inside this sandbox, or a human-accepted replay that wrapped itself in
        /// <see cref="OwnChanges"/>. <see cref="PreviewStaleness"/> reads it so the harness's own work does
        /// not mark its own pending change stale. Never a permission decision.
        /// </summary>
        public static bool HarnessOwnsChanges => Volatile.Read(ref _ownDepth) > 0;

        /// <summary>
        /// Marks the harness as the author of document changes until the returned scope is disposed.
        /// Re-entrant and exception-safe. Used by <see cref="Run"/> and by the ribbon Accept replay.
        /// </summary>
        internal static IDisposable OwnChanges() => new OwnChangesScope();

        /// <summary>
        /// Runs <paramref name="body"/> inside the always-rolled-back preview group on the active document,
        /// capturing what Revit produced. Never throws on its own account; an exception out of
        /// <paramref name="body"/> propagates to <see cref="CommandInvoker.InvokePreview"/>'s handler ONLY
        /// AFTER the rollback has run (mirroring <see cref="QuerySandbox"/>).
        /// </summary>
        public static PreviewSandboxResult Run(
            UIApplication uiApp,
            string fullClassName,
            string? stamp,
            IPreviewCapturer capturer,
            Func<InvokeOutcome> body)
        {
            if (body == null)
            {
                throw new ArgumentNullException(nameof(body));
            }

            Document? doc;
            Autodesk.Revit.ApplicationServices.Application? app;
            try
            {
                doc = uiApp?.ActiveUIDocument?.Document;
                app = uiApp?.Application;
            }
            catch (Exception ex)
            {
                // We could not even establish WHAT would be sandboxed, so we cannot claim the dry run is
                // contained. Fail closed rather than run a preview-marked type unsandboxed.
                SafeError("preview sandbox: could not read the active document.", ex);
                return Unavailable("the active document could not be read (" + ex.Message + ")", stamp);
            }

            if (doc == null)
            {
                return Unavailable("there is no active document to preview against", stamp);
            }

            if (app == null)
            {
                return Unavailable("the Revit Application could not be read, so changes could not be captured", stamp);
            }

            var title = SafeTitle(doc);

            if (doc.IsReadOnly)
            {
                // Nothing to preview: the snippet's own transaction cannot start on a read-only document,
                // and running it anyway would produce a confusing "empty preview" instead of a clear error.
                return Unavailable("'" + title + "' is read-only", stamp);
            }

            if (doc.IsModifiable)
            {
                // A transaction is already open, so Revit would refuse the group and we could not guarantee
                // the rollback. The outer transaction is not ours to end.
                return Unavailable("a transaction is already open on '" + title + "'", stamp);
            }

            var added = new HashSet<long>();
            var modified = new HashSet<long>();
            var deleted = new HashSet<long>();
            var transactionNames = new List<string>();

            void OnDocumentChanged(object? sender, DocumentChangedEventArgs e) =>
                Record(e, doc, added, modified, deleted, transactionNames);

            var handler = new EventHandler<DocumentChangedEventArgs>(OnDocumentChanged);

            InvokeOutcome? outcome = null;
            var rolledBack = false;
            string? captureError = null;
            var sw = Stopwatch.StartNew();

            try
            {
                app.DocumentChanged += handler;

                using (OwnChanges())
                using (var group = new TransactionGroup(doc, GroupName))
                {
                    TransactionStatus started;
                    try
                    {
                        started = group.Start();
                    }
                    catch (Exception ex)
                    {
                        SafeError("preview sandbox: TransactionGroup.Start threw on '" + title + "'.", ex);
                        return Unavailable("the dry-run transaction group could not be started on '" + title + "'", stamp);
                    }

                    if (started != TransactionStatus.Started)
                    {
                        return Unavailable("the dry-run transaction group could not be started on '" + title + "'", stamp);
                    }

                    try
                    {
                        outcome = body();

                        if (outcome != null && outcome.Success)
                        {
                            // "After" state: captured while the group is still open, so the document shows
                            // what the snippet actually produced. A capturer failure is recorded and never
                            // fatal — and, being inside the try, never skips the rollback below.
                            captureError = TryCapture(
                                () => capturer?.CaptureAfter(doc, BuildIds(added, modified, deleted, transactionNames)),
                                "CaptureAfter");
                        }
                    }
                    finally
                    {
                        // NEVER Commit, never Assimilate. Rolling back is the whole point, so it runs on
                        // every exit path: normal return, error outcome, or an exception in flight.
                        rolledBack = RollBack(group, title);
                        sw.Stop();
                        SafeInfo("preview sandbox: '" + fullClassName + "' dry run rolled back (" +
                                 (rolledBack ? "confirmed" : "NOT CONFIRMED") + ") in " + sw.ElapsedMilliseconds + " ms.");
                    }
                }
            }
            finally
            {
                try
                {
                    app.DocumentChanged -= handler;
                }
                catch (Exception ex)
                {
                    SafeError("preview sandbox: could not unsubscribe the DocumentChanged capture handler.", ex);
                }
            }

            var ids = BuildIds(added, modified, deleted, transactionNames);

            if (outcome != null && outcome.Success)
            {
                // "Before" state: only meaningful now that the group is rolled back — modified and deleted
                // elements are back under their original ids.
                var beforeError = TryCapture(() => capturer?.CaptureBefore(doc, ids), "CaptureBefore");
                captureError = Combine(captureError, beforeError);
            }

            return new PreviewSandboxResult(
                outcome ?? InvokeOutcome.Error(ErrorCodes.Exception, "the preview body produced no outcome.", stamp: stamp),
                ids,
                rolledBack,
                captureError);
        }

        /// <summary>
        /// Rolls the group back when it is still open, and reports whether Revit CONFIRMED the rollback.
        /// A false answer is logged as SECURITY: it means the dry run's changes may still be in the
        /// document, which the caller must treat as a failed preview rather than something to offer the
        /// human for acceptance. Never throws.
        /// </summary>
        private static bool RollBack(TransactionGroup group, string title)
        {
            try
            {
                if (!group.HasStarted())
                {
                    // Never opened: there is nothing in the document to undo, but nothing was confirmed
                    // either. The caller's outcome is already a failure on this path.
                    return false;
                }

                if (group.GetStatus() != TransactionStatus.Started)
                {
                    SafeError("SECURITY: preview sandbox on '" + title + "' found its transaction group in status '" +
                              group.GetStatus() + "' instead of Started; it was NOT rolled back by the harness.");
                    return false;
                }

                var status = group.RollBack();
                if (status == TransactionStatus.RolledBack)
                {
                    return true;
                }

                SafeError("SECURITY: preview sandbox rollback on '" + title + "' returned '" + status +
                          "' instead of RolledBack; the dry run's changes may still be in the document.");
                return false;
            }
            catch (Exception ex)
            {
                SafeError("SECURITY: preview sandbox rollback of the dry-run transaction group on '" + title + "' FAILED.", ex);
                return false;
            }
        }

        /// <summary>
        /// Folds one <c>DocumentChanged</c> event into the capture sets. Two filters matter:
        /// the event must be for THIS document (a preview says nothing about other open documents), and
        /// its operation must be <see cref="UndoOperation.TransactionCommitted"/> — the sandbox's own
        /// rollback raises <see cref="UndoOperation.TransactionGroupRolledBack"/> for the same ids, and
        /// counting that would double-report every change (and, on the undo of a rollback, invent some).
        /// Runs inside Revit's event pipeline: it must never throw.
        /// </summary>
        private static void Record(
            DocumentChangedEventArgs? e,
            Document sandboxedDocument,
            HashSet<long> added,
            HashSet<long> modified,
            HashSet<long> deleted,
            List<string> transactionNames)
        {
            try
            {
                if (e == null || e.Operation != UndoOperation.TransactionCommitted)
                {
                    return;
                }

                if (!IsSameDocument(e.GetDocument(), sandboxedDocument))
                {
                    return;
                }

                Collect(e.GetAddedElementIds(), added);
                Collect(e.GetModifiedElementIds(), modified);
                Collect(e.GetDeletedElementIds(), deleted);

                var names = e.GetTransactionNames();
                if (names != null)
                {
                    foreach (var name in names)
                    {
                        if (!string.IsNullOrEmpty(name) && !transactionNames.Contains(name))
                        {
                            transactionNames.Add(name);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                SafeError("preview sandbox: the DocumentChanged capture handler failed; the captured diff may be incomplete.", ex);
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
                    // ElementId.Value is the 64-bit accessor available on both 2024 and 2025
                    // (IntegerValue is obsolete on 2025).
#if R23
                    // Revit 2023's ElementId has no Value (64-bit arrives in 2024); IntegerValue is its 32-bit accessor.
                    into.Add(id.IntegerValue);
#else
                    into.Add(id.Value);
#endif
                }
            }
        }

        /// <summary>
        /// Whether <paramref name="candidate"/> is the document this sandbox opened its group on. Reference
        /// identity first (what Revit normally hands back), then <see cref="object.Equals(object)"/>, then a
        /// Title+PathName fallback for the case where Revit hands out a different wrapper for the same
        /// document. A comparison failure answers FALSE — an unattributable change is not counted.
        /// </summary>
        private static bool IsSameDocument(Document? candidate, Document sandboxed)
        {
            try
            {
                if (candidate == null)
                {
                    return false;
                }

                if (ReferenceEquals(candidate, sandboxed) || candidate.Equals(sandboxed))
                {
                    return true;
                }

                return string.Equals(candidate.Title, sandboxed.Title, StringComparison.Ordinal)
                    && string.Equals(candidate.PathName, sandboxed.PathName, StringComparison.Ordinal);
            }
            catch
            {
                return false;
            }
        }

        private static PreviewChangeIds BuildIds(
            HashSet<long> added, HashSet<long> modified, HashSet<long> deleted, List<string> transactionNames)
        {
            return new PreviewChangeIds
            {
                Added = Sorted(added),
                Modified = Sorted(modified),
                Deleted = Sorted(deleted),
                TransactionNames = transactionNames.ToArray(),
            };
        }

        private static long[] Sorted(HashSet<long> ids)
        {
            var array = new long[ids.Count];
            ids.CopyTo(array);
            Array.Sort(array);
            return array;
        }

        /// <summary>
        /// Runs one capturer call. The capturer is CORE code, not kernel code, so a throw from it must
        /// never turn into a failed rollback or an unhandled exception on the UI thread — it is recorded
        /// and the preview continues without geometry. Returns null on success, the failure text otherwise.
        /// </summary>
        private static string? TryCapture(Action capture, string what)
        {
            try
            {
                capture();
                return null;
            }
            catch (Exception ex)
            {
                SafeError("preview sandbox: the core's " + what + " failed; the preview continues without it.", ex);
                return what + " failed: " + ex.Message;
            }
        }

        private static string? Combine(string? first, string? second)
        {
            if (string.IsNullOrEmpty(first)) return second;
            if (string.IsNullOrEmpty(second)) return first;
            return first + "; " + second;
        }

        private static PreviewSandboxResult Unavailable(string reason, string? stamp)
        {
            // ErrorCodes.Exception, deliberately NOT GateClosed/NotAPreview: the gate plays no part in a
            // preview, so reporting a gate code here would send the CLI (and the agent reading it) off to
            // ask a human to open a gate that would change nothing.
            return PreviewSandboxResult.Failed(
                InvokeOutcome.Error(ErrorCodes.Exception, "preview sandbox unavailable: " + reason + ".", stamp: stamp));
        }

        private static string SafeTitle(Document doc)
        {
            try
            {
                var title = doc.Title;
                return string.IsNullOrEmpty(title) ? "(untitled document)" : title;
            }
            catch
            {
                return "(unknown document)";
            }
        }

        private static void SafeInfo(string message)
        {
            try
            {
                ShimLog.Info(message);
            }
            catch
            {
                // The sandbox must never depend on logging succeeding.
            }
        }

        private static void SafeError(string message, Exception? ex = null)
        {
            try
            {
                ShimLog.Error(message, ex);
            }
            catch
            {
                // The sandbox must never depend on logging succeeding.
            }
        }

        private sealed class OwnChangesScope : IDisposable
        {
            private bool _disposed;

            public OwnChangesScope()
            {
                Interlocked.Increment(ref _ownDepth);
            }

            public void Dispose()
            {
                if (_disposed)
                {
                    return;
                }
                _disposed = true;

                Interlocked.Decrement(ref _ownDepth);
            }
        }
    }
}
