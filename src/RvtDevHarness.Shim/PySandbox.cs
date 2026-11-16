using System;
using System.Collections.Generic;
using System.Diagnostics;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// The kernel-owned transaction scope around ONE Python host run (WP-1.5b; plan Phase 1 item 12). Python has
    /// no loaded type and no read-only marker, so the C# rails map onto it like this: EVERY run is wrapped in one
    /// <see cref="TransactionGroup"/> per modifiable open document, and the groups are assimilated only when
    /// <see cref="PySandboxDecision.Decide"/> says Keep - the gate open at start (captured before the host runs)
    /// AND at end, the open-epoch unchanged, no rail reverted, the host healthy and the request asking for
    /// <c>"tx":"keep"</c>. Anything else rolls every group back, so with the gate closed a Python run has
    /// <see cref="QuerySandbox"/> semantics (reads work, changes vanish). The request can only LOWER privilege.
    /// <para>
    /// Sibling of <see cref="PreviewSandbox"/> (same fail-closed preconditions, same <c>DocumentChanged</c>
    /// capture filter, same confirmed-rollback helper) with two differences: it wraps every eligible document,
    /// not only the active one, and it can keep. Documents the run opened are closed afterwards without saving.
    /// </para>
    /// <para>
    /// Inert until WP-1.5c wires <c>KernelServices.InvokePython</c> to it. It must run on the Revit UI thread
    /// inside a <c>RequestDispatcher.Dispatch</c> work item (the <c>HarnessEventHandler</c> outer
    /// <see cref="RailSnapshot"/> bracket). It never opens the gate, lifts the guard, or issues or consumes a
    /// permit; it never re-reads the host registry (the caller's <c>host</c> snapshot is the only
    /// delegate it calls) and never reads the host's self-asserted identity.
    /// </para>
    /// </summary>
    internal static class PySandbox
    {
        private const string GroupName = "rvtharness python run";

        private const int MaxTitleLength = 260;

        /// <summary>
        /// Runs <paramref name="host"/>'s dispatch delegate for <paramref name="op"/> inside the kernel's groups
        /// and returns either an <see cref="ErrorResponse"/> (every one carries <paramref name="runId"/>) or a
        /// <see cref="CoreResultResponse"/> whose <c>Data</c> is the host's JSON object merged with the kernel's
        /// <c>tx_count/txNames/delta/openedDocs/kept</c>. Never throws.
        /// </summary>
        internal static PipeResponse Run(UIApplication uiApp, PythonHostRegistry.Registration host,
                                         string op, string requestJson, string? runId, bool keepRequested)
        {
            try
            {
                return RunCore(uiApp, host, op, requestJson, runId, keepRequested);
            }
            catch (Exception ex)
            {
                // Every step in RunCore catches on its own and ends its groups in a finally; this only keeps an
                // unforeseen kernel failure off Revit's UI thread.
                SafeError("python sandbox: unexpected failure.", ex);
                return Error(ErrorCodes.Exception,
                             "python sandbox failed unexpectedly; any document groups it had started were ended as logged - inspect the model and 'rvtharness logs'",
                             runId);
            }
        }

        private static PipeResponse RunCore(UIApplication uiApp, PythonHostRegistry.Registration host,
                                            string op, string requestJson, string? runId, bool keepRequested)
        {
            // Defense in depth: WP-1.5c checks the op before dispatching; it also labels logs here.
            if (!PySandboxDecision.IsSafeOp(op))
            {
                return Error(ErrorCodes.Exception, "invalid python op", runId);
            }

            var label = "python:" + op;
            var logRunId = RunScope.Sanitize(runId) ?? "(none)";
            var generation = host?.Generation ?? 0;

            // B1: the delegate is the one the caller read; the registry is never read again here.
            var dispatch = host?.Dispatch;
            if (dispatch == null)
            {
                return Error(ErrorCodes.PyHostUnavailable, "no Python host is registered", runId);
            }

            // ---- 1. Preconditions: fail closed, the host is NOT called ----------------------------------------
            Autodesk.Revit.ApplicationServices.Application? app;
            try
            {
                app = uiApp?.Application;
            }
            catch (Exception ex)
            {
                SafeError("python sandbox: could not read the Revit Application.", ex);
                app = null;
            }

            if (app == null)
            {
                return Unavailable("the Revit Application could not be read", label, logRunId, runId);
            }

            var openAtStart = new List<Document>();
            var eligible = new List<Document>();
            var titles = new List<string>();
            string? uninspectable = null;
            try
            {
                foreach (Document d in app.Documents)
                {
                    try
                    {
                        if (d == null || !d.IsValidObject)
                        {
                            continue;
                        }

                        openAtStart.Add(d);

                        // Linked and read-only documents cannot be modified, so they need no group. Family
                        // documents ARE wrapped: an unwrapped open family document would be a model change that
                        // survives a closed gate.
                        if (d.IsLinked || d.IsReadOnly)
                        {
                            continue;
                        }

                        eligible.Add(d);
                        titles.Add(SafeTitle(d));
                    }
                    catch (Exception ex)
                    {
                        // A document we cannot classify might be modifiable and would then run unwrapped.
                        SafeError("python sandbox: could not inspect an open document.", ex);
                        uninspectable = "an open document could not be inspected";
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                SafeError("python sandbox: could not enumerate the open documents.", ex);
                uninspectable = "the open documents could not be enumerated";
            }

            if (uninspectable != null)
            {
                return Unavailable(uninspectable, label, logRunId, runId);
            }

            for (var i = 0; i < eligible.Count; i++)
            {
                bool modifiable;
                try
                {
                    modifiable = eligible[i].IsModifiable;
                }
                catch (Exception ex)
                {
                    SafeError("python sandbox: could not read IsModifiable on '" + titles[i] + "'.", ex);
                    return Unavailable("'" + titles[i] + "' could not be inspected", label, logRunId, runId);
                }

                if (modifiable)
                {
                    // A transaction is already open: Revit would refuse the group and the outer transaction is
                    // not ours to end (PreviewSandbox precondition).
                    return Unavailable("a transaction is already open on '" + titles[i] + "'", label, logRunId, runId);
                }
            }

            // ---- 2. Start state, captured ONCE, before anything of the host's can run ------------------------
            var rails = RailSnapshot.Capture();
            var gateOpenAtStart = rails.GateOpen;
            var epochAtStart = rails.GateEpoch;

            // ---- 3. Capture state and handlers ----------------------------------------------------------------
            var n = eligible.Count;
            var added = NewSets(n);
            var modified = NewSets(n);
            var deleted = NewSets(n);
            var txNames = new PyTxNameSet();
            var txCount = 0;
            var capturing = false;
            var opened = new List<Document>();
            var openedTitles = new List<string>();

            void OnChanged(object? sender, DocumentChangedEventArgs e)
            {
                try
                {
                    // Only the host's own commits count: the groups' rollback (TransactionGroupRolledBack) and
                    // anything raised while the kernel ends the groups are not the host's changes.
                    if (!capturing || e == null || e.Operation != UndoOperation.TransactionCommitted)
                    {
                        return;
                    }

                    var index = IndexOf(e.GetDocument(), eligible);
                    if (index < 0)
                    {
                        return;
                    }

                    Collect(e.GetAddedElementIds(), added[index]);
                    Collect(e.GetModifiedElementIds(), modified[index]);
                    Collect(e.GetDeletedElementIds(), deleted[index]);

                    var names = e.GetTransactionNames();
                    if (names != null)
                    {
                        foreach (var name in names)
                        {
                            txNames.Add(name);
                        }
                    }

                    txCount++;
                }
                catch (Exception ex)
                {
                    SafeError("python sandbox: the DocumentChanged capture handler failed; the reported delta may be incomplete.", ex);
                }
            }

            void OnOpened(object? sender, DocumentOpenedEventArgs e)
            {
                try
                {
                    var d = e?.Document;
                    if (d == null || !d.IsValidObject)
                    {
                        return;
                    }

                    foreach (var known in opened)
                    {
                        if (ReferenceEquals(known, d))
                        {
                            return;
                        }
                    }

                    opened.Add(d);
                    openedTitles.Add(SafeTitle(d));
                }
                catch (Exception ex)
                {
                    SafeError("python sandbox: the DocumentOpened handler failed; a document the run opened may stay open.", ex);
                }
            }

            var changedHandler = new EventHandler<DocumentChangedEventArgs>(OnChanged);
            var openedHandler = new EventHandler<DocumentOpenedEventArgs>(OnOpened);
            var changedSubscribed = false;
            var openedSubscribed = false;

            var groups = new List<TransactionGroup>();
            var groupTitles = new List<string>();

            Exception? hostEx = null;
            var hostFailed = false;
            Dictionary<string, object?>? hostObj = null;
            var railsTampered = false;
            var verdict = PyVerdict.Rollback;
            var reason = "not-run";
            Finalized finalized;
            var sw = Stopwatch.StartNew();

            try
            {
                try
                {
                    app.DocumentChanged += changedHandler;
                    changedSubscribed = true;
                    app.DocumentOpened += openedHandler;
                    openedSubscribed = true;
                }
                catch (Exception ex)
                {
                    SafeError("python sandbox: could not subscribe to the document events.", ex);
                    return Unavailable("the document events could not be subscribed", label, logRunId, runId);
                }

                // ---- 4. One group per eligible document --------------------------------------------------------
                for (var i = 0; i < n; i++)
                {
                    var started = false;
                    TransactionGroup? group = null;
                    try
                    {
                        group = new TransactionGroup(eligible[i], GroupName);
                        started = group.Start() == TransactionStatus.Started;
                    }
                    catch (Exception ex)
                    {
                        SafeError("python sandbox: TransactionGroup.Start threw on '" + titles[i] + "'.", ex);
                    }

                    if (!started)
                    {
                        SafeDispose(group);
                        var startUnconfirmed = FinalizeGroups(groups, groupTitles, PyVerdict.Rollback).Unconfirmed;
                        if (startUnconfirmed != null)
                        {
                            return Error(ErrorCodes.Exception, UnconfirmedMessage(startUnconfirmed), runId);
                        }

                        return Unavailable("the transaction group could not be started on '" + titles[i] + "'",
                                           label, logRunId, runId);
                    }

                    groups.Add(group!);
                    groupTitles.Add(titles[i]);
                }

                try
                {
                    // ---- 5. The host -------------------------------------------------------------------------
                    capturing = true;
                    string? hostJson = null;
                    try
                    {
                        hostJson = dispatch(op, requestJson ?? string.Empty, runId ?? string.Empty);
                    }
                    catch (Exception ex)
                    {
                        // A healthy host catches BaseException itself, so anything escaping (a stale delegate
                        // after a pyRevit Reload included) is a host failure.
                        hostFailed = true;
                        hostEx = ex;
                    }
                    finally
                    {
                        capturing = false;
                    }

                    if (!hostFailed)
                    {
                        hostObj = PySandboxDecision.TryParseHostObject(hostJson);
                        if (hostObj == null)
                        {
                            hostFailed = true;
                        }
                    }

                    // ---- 6. End state read FIRST, then the rail check, then the verdict -----------------------
                    var gateOpenAtEnd = TransactionGate.IsOpen;
                    var epochAtEnd = TransactionGate.Epoch;
                    railsTampered = RailSnapshot.RestoreIfChanged(rails, label);

                    var input = new PyDecisionInput(keepRequested, gateOpenAtStart, gateOpenAtEnd,
                                                    epochAtStart, epochAtEnd, railsTampered, hostFailed);
                    reason = PySandboxDecision.Reason(input);
                    verdict = PySandboxDecision.Decide(input);
                }
                finally
                {
                    // ---- 7. End every group, in reverse start order. verdict is Rollback unless the decision
                    // above completed with Keep.
                    finalized = FinalizeGroups(groups, groupTitles, verdict);
                }
            }
            finally
            {
                capturing = false;
                if (changedSubscribed)
                {
                    try
                    {
                        app.DocumentChanged -= changedHandler;
                    }
                    catch (Exception ex)
                    {
                        SafeError("python sandbox: could not unsubscribe the DocumentChanged handler.", ex);
                    }
                }

                if (openedSubscribed)
                {
                    try
                    {
                        app.DocumentOpened -= openedHandler;
                    }
                    catch (Exception ex)
                    {
                        SafeError("python sandbox: could not unsubscribe the DocumentOpened handler.", ex);
                    }
                }

                foreach (var group in groups)
                {
                    SafeDispose(group);
                }
            }

            // ---- 8. Close what the run opened (no group is open any more), never saving ---------------------
            var openedDocs = CloseOpened(opened, openedTitles, openAtStart);

            var deltas = new List<PyDocDelta>(n);
            for (var i = 0; i < n; i++)
            {
                deltas.Add(new PyDocDelta(titles[i], Sorted(added[i]), Sorted(modified[i]), Sorted(deleted[i])));
            }

            var kept = PySandboxDecision.IsKept(verdict, finalized.KeepFailed != null, finalized.Unconfirmed != null);
            sw.Stop();

            // ---- 10. One line. Never the request, the host's response, its exception text or its identity. ---
            var closedCount = 0;
            foreach (var o in openedDocs)
            {
                if (o.Closed)
                {
                    closedCount++;
                }
            }

            SafeInfo("python sandbox: '" + label + "' run '" + logRunId + "' host generation " + generation +
                     ": " + reason + " -> " + (kept ? "kept" : verdict == PyVerdict.Keep ? "KEEP FAILED" : "rolled back") +
                     "; groups " + groups.Count + ", tx " + txCount + ", opened " + openedDocs.Count +
                     " (closed " + closedCount + ") in " + sw.ElapsedMilliseconds + " ms.");

            // ---- 9. The answer -------------------------------------------------------------------------------
            switch (PySandboxDecision.SelectAnswer(finalized.Unconfirmed != null, finalized.KeepFailed != null, railsTampered, hostFailed, hostEx != null))
            {
                case PyAnswer.Unconfirmed:
                    return Error(ErrorCodes.Exception, UnconfirmedMessage(finalized.Unconfirmed!), runId);

                case PyAnswer.KeepFailed:
                    return Error(ErrorCodes.Exception,
                                 "python sandbox: keep was approved but assimilating '" + finalized.KeepFailed +
                                 "' did not complete; other documents were finalized as logged - inspect the model",
                                 runId);

                case PyAnswer.RailTamper:
                    return Error(RailTamper.ErrorCode,
                                 RailTamper.Message(label, null) +
                                 " For this Python run the document transaction groups were rolled back; files, saves and static state are outside that rollback.",
                                 runId);

                case PyAnswer.HostThrew when hostEx != null:
                {
                    var typeName = RunScope.Sanitize(SafeTypeName(hostEx)) ?? "Exception";
                    SafeError("python sandbox: the Python host threw " + typeName + " during '" + label + "'; the run was rolled back.");
                    return new ErrorResponse
                    {
                        Code = ErrorCodes.PyHostUnavailable,
                        Message = "the Python host failed (" + typeName + ": " + RailTamper.SanitizeQuoted(SafeMessage(hostEx)) +
                                  "); the run was rolled back. If pyRevit was just reloaded, retry once it finished.",
                        Stack = PySandboxDecision.SanitizeStack(SafeToString(hostEx)),
                        RunId = runId,
                    };
                }

                case PyAnswer.HostNotObject:
                    return Error(ErrorCodes.Exception,
                                 "the Python host returned a response that is not a JSON object; the run was rolled back",
                                 runId);

                case PyAnswer.Success:
                    break;

                default:
                    return Error(ErrorCodes.Exception, "python sandbox: unexpected answer state", runId);
            }

            string data;
            try
            {
                data = PySandboxDecision.Merge(hostObj!, txCount, txNames.Names, deltas, openedDocs, kept, txNames.Truncated);
            }
            catch (Exception ex)
            {
                // Unreachable after TryParseHostObject validated the host part; reported, never thrown.
                SafeError("python sandbox: merging the kernel's keys into the host's response failed.", ex);
                return Error(ErrorCodes.Exception,
                             "python sandbox: the result could not be built; the run's changes were " +
                             (kept ? "KEPT" : "rolled back") + " - inspect the model",
                             runId);
            }

            return new CoreResultResponse { Op = Ops.CorePrefix + "py", Ok = true, Data = data };
        }

        /// <summary>What ending the groups produced: the first document whose rollback was not confirmed, and the first whose keep failed.</summary>
        private readonly struct Finalized
        {
            internal Finalized(string? unconfirmed, string? keepFailed)
            {
                Unconfirmed = unconfirmed;
                KeepFailed = keepFailed;
            }

            internal string? Unconfirmed { get; }
            internal string? KeepFailed { get; }
        }

        /// <summary>
        /// Ends every started group in REVERSE start order. Keep assimilates each group (success only when Revit
        /// reports <see cref="TransactionStatus.Committed"/>); a group that will not assimilate is rolled back and
        /// recorded. Before any assimilation every group must still be Started, otherwise ALL are rolled back (no
        /// partial keep over a group the kernel no longer controls). Rollback rolls every group back. The groups
        /// are never committed. Never throws.
        /// </summary>
        private static Finalized FinalizeGroups(List<TransactionGroup> groups, List<string> titles, PyVerdict verdict)
        {
            string? unconfirmed = null;
            string? keepFailed = null;
            var plan = PySandboxDecision.PlanFinalize(verdict, groups.Count, i => GroupStillStarted(groups[i], titles[i]));
            var keep = plan.Keep;
            if (plan.KeepFailedIndex >= 0)
            {
                SafeError("python sandbox: the group on '" + titles[plan.KeepFailedIndex] + "' is no longer Started; keep is withdrawn and every group is rolled back.");
                keepFailed = titles[plan.KeepFailedIndex];
            }

            for (var i = groups.Count - 1; i >= 0; i--)
            {
                var group = groups[i];
                var title = titles[i];

                if (!keep)
                {
                    if (!RollBack(group, title))
                    {
                        unconfirmed ??= title;
                    }

                    continue;
                }

                try
                {
                    var status = group.Assimilate();
                    if (status == TransactionStatus.Committed)
                    {
                        continue;
                    }

                    SafeError("python sandbox: assimilating the group on '" + title + "' returned '" + status + "'; rolling it back.");
                }
                catch (Exception ex)
                {
                    SafeError("python sandbox: assimilating the group on '" + title + "' threw; rolling it back.", ex);
                }

                keepFailed ??= title;
                if (!RollBack(group, title))
                {
                    unconfirmed ??= title;
                }
            }

            return new Finalized(unconfirmed, keepFailed);
        }

        /// <summary>True only when the group is still Started. A failure to read the status is logged and answers false (fail closed).</summary>
        private static bool GroupStillStarted(TransactionGroup group, string title)
        {
            try
            {
                return group.HasStarted() && group.GetStatus() == TransactionStatus.Started;
            }
            catch (Exception ex)
            {
                SafeError("python sandbox: could not read the status of the group on '" + title + "'.", ex);
                return false;
            }
        }

        /// <summary>
        /// Copy of <c>PreviewSandbox.RollBack</c>: rolls the group back when it is still open and reports whether
        /// Revit CONFIRMED it. A false answer is logged as SECURITY: the run's changes may still be in the
        /// document. Never throws.
        /// </summary>
        private static bool RollBack(TransactionGroup group, string title)
        {
            try
            {
                if (!group.HasStarted())
                {
                    return false;
                }

                if (group.GetStatus() != TransactionStatus.Started)
                {
                    SafeError("SECURITY: python sandbox on '" + title + "' found its transaction group in status '" +
                              group.GetStatus() + "' instead of Started; it was NOT rolled back by the harness.");
                    return false;
                }

                var status = group.RollBack();
                if (status == TransactionStatus.RolledBack)
                {
                    return true;
                }

                SafeError("SECURITY: python sandbox rollback on '" + title + "' returned '" + status +
                          "' instead of RolledBack; the run's changes may still be in the document.");
                return false;
            }
            catch (Exception ex)
            {
                SafeError("SECURITY: python sandbox rollback of the transaction group on '" + title + "' FAILED.", ex);
                return false;
            }
        }

        /// <summary>
        /// Closes, WITHOUT saving, every document the run opened that was not open before it. Already-closed
        /// documents count as closed; linked documents belong to their host model and are left alone; a document
        /// that was open at the start is never closed. A close that fails (the active document cannot be closed
        /// by the API) is recorded and logged, not retried. Never throws.
        /// </summary>
        private static List<PyOpenedDoc> CloseOpened(List<Document> opened, List<string> openedTitles, List<Document> openAtStart)
        {
            var result = new List<PyOpenedDoc>(opened.Count);
            for (var k = 0; k < opened.Count; k++)
            {
                var d = opened[k];
                var title = openedTitles[k];
                bool closed;
                try
                {
                    if (!d.IsValidObject)
                    {
                        closed = true;
                    }
                    else if (IndexOf(d, openAtStart) >= 0)
                    {
                        // Not the run's document: never closed by the harness and not reported as opened.
                        continue;
                    }
                    else if (d.IsLinked)
                    {
                        closed = false;
                    }
                    else
                    {
                        closed = d.Close(false);
                    }
                }
                catch (Exception ex)
                {
                    SafeError("python sandbox: closing '" + title + "' (opened by the run) threw.", ex);
                    closed = false;
                }

                if (!closed)
                {
                    SafeError("python sandbox: WARNING '" + title + "' was opened by the run and is still open; the harness did not save it.");
                }

                result.Add(new PyOpenedDoc(title, closed));
            }

            return result;
        }

        private static string UnconfirmedMessage(string title) =>
            "python sandbox: the rollback of '" + title +
            "' was not confirmed; its changes may still be in the document (SECURITY logged)";

        private static int IndexOf(Document? candidate, List<Document> docs)
        {
            if (candidate == null)
            {
                return -1;
            }

            for (var i = 0; i < docs.Count; i++)
            {
                if (IsSameDocument(candidate, docs[i]))
                {
                    return i;
                }
            }

            return -1;
        }

        /// <summary>Copy of <c>PreviewSandbox.IsSameDocument</c>: reference, Equals, then Title+PathName. A failure answers false.</summary>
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

        private static HashSet<long>[] NewSets(int count)
        {
            var sets = new HashSet<long>[count];
            for (var i = 0; i < count; i++)
            {
                sets[i] = new HashSet<long>();
            }

            return sets;
        }

        private static long[] Sorted(HashSet<long> ids)
        {
            var array = new long[ids.Count];
            ids.CopyTo(array);
            Array.Sort(array);
            return array;
        }

        private static PipeResponse Unavailable(string reason, string label, string logRunId, string? runId)
        {
            SafeInfo("python sandbox: '" + label + "' run '" + logRunId + "' refused before the host ran: " + reason + ".");
            return Error(ErrorCodes.Exception, "python sandbox unavailable: " + reason, runId);
        }

        private static ErrorResponse Error(string code, string message, string? runId) =>
            new ErrorResponse { Code = code, Message = message, RunId = runId };

        /// <summary>The document title, sanitised to one bounded line (it reaches logs and the answer).</summary>
        private static string SafeTitle(Document doc)
        {
            try
            {
                var title = PythonHostRegistry.Sanitize(doc.Title, MaxTitleLength);
                return title.Length == 0 ? "(untitled document)" : title;
            }
            catch
            {
                return "(unknown document)";
            }
        }

        private static string SafeTypeName(Exception ex)
        {
            try
            {
                return ex.GetType().Name;
            }
            catch
            {
                return "Exception";
            }
        }

        private static string SafeMessage(Exception ex)
        {
            try
            {
                return ex.Message ?? string.Empty;
            }
            catch
            {
                return "(the exception message could not be read)";
            }
        }

        private static string? SafeToString(Exception ex)
        {
            try
            {
                return ex.ToString();
            }
            catch
            {
                return null;
            }
        }

        private static void SafeDispose(IDisposable? disposable)
        {
            try
            {
                disposable?.Dispose();
            }
            catch (Exception ex)
            {
                SafeError("python sandbox: disposing a transaction group failed.", ex);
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
    }
}
