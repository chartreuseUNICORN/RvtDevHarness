using System;
using System.Diagnostics;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// The Revit-enforced read-only sandbox for gate-exempt query types (design §2).
    ///
    /// The <c>[RvtDevHarness.HarnessQuery]</c> marker that buys exemption from the transaction gate is
    /// declared BY THE CALLER — the CLI emits it onto the wrapper class it generates — so on its own it
    /// asserts read-only intent and enforces nothing. This class turns that assertion into something
    /// Revit enforces: while the gate is CLOSED, a query runs inside a shim-owned
    /// <see cref="Transaction"/> that is ALWAYS rolled back and never committed. Two properties follow
    /// from Revit's own transaction rules:
    ///   * a nested <see cref="Transaction.Start"/> by the query's own code fails, so it cannot open a
    ///     transaction it could commit itself;
    ///   * anything it does manage to change is discarded by the rollback.
    ///
    /// When the gate is OPEN the sandbox is skipped entirely: a human has already permitted mutation,
    /// and wrapping an <c>eval</c>-grade session in an always-rolled-back transaction would silently
    /// discard the work they asked for.
    ///
    /// The sandbox is best-effort by construction and its limits are deliberate:
    ///   * only <c>ActiveUIDocument.Document</c> is sandboxed. A query holding a reference to some OTHER
    ///     open document can still modify that one (it would need its own transaction there, which the
    ///     save/sync guard then stops from reaching disk, but the in-memory model would change).
    ///   * a read-only document needs no sandbox and gets none.
    /// Everything the sandbox cannot do fails CLOSED (a <see cref="ErrorCodes.GateClosed"/> outcome),
    /// never open.
    /// </summary>
    internal static class QuerySandbox
    {
        private const string TransactionName = "rvtharness query (sandbox, rolled back)";

        /// <summary>
        /// Runs <paramref name="body"/> inside the rolled-back sandbox transaction on the active
        /// document, or directly when no sandbox is needed (no active document / read-only document).
        /// Never throws on its own account; exceptions out of <paramref name="body"/> propagate to
        /// <see cref="CommandInvoker"/>'s handler AFTER the rollback has run.
        /// </summary>
        public static InvokeOutcome Run(UIApplication uiApp, string fullClassName, string? stamp, Func<InvokeOutcome> body)
        {
            Document? doc;
            try
            {
                doc = uiApp?.ActiveUIDocument?.Document;
            }
            catch (Exception ex)
            {
                // We could not even establish WHAT would be sandboxed, so we cannot claim the query is
                // contained. Fail closed rather than run an unsandboxed gate-exempt type.
                SafeError("query sandbox: could not read the active document.", ex);
                return InvokeOutcome.Error(
                    ErrorCodes.GateClosed,
                    "query sandbox unavailable: the active document could not be read (" + ex.Message + ").",
                    stamp: stamp);
            }

            if (doc == null)
            {
                // Nothing is active, so there is nothing for the sandbox to protect. Residual: other
                // documents may be open, and a query that reaches one of them is not sandboxed.
                ShimLog.Info("query sandbox: no active document; '" + fullClassName + "' runs without a sandbox transaction.");
                return body();
            }

            var title = SafeTitle(doc);

            if (doc.IsReadOnly)
            {
                // A read-only document cannot be modified, so a transaction would add nothing (and
                // starting one on it would fail).
                ShimLog.Info("query sandbox: '" + title + "' is read-only; no sandbox transaction needed.");
                return body();
            }

            if (doc.IsModifiable)
            {
                // A transaction is already open on the document (it cannot happen from the ExternalEvent
                // path; it can from the ribbon path). Revit forbids nesting, so we cannot own a
                // transaction we are guaranteed to roll back — and the outer one is not ours to end.
                return InvokeOutcome.Error(
                    ErrorCodes.GateClosed,
                    "query sandbox unavailable: a transaction is already open on '" + title + "'",
                    stamp: stamp);
            }

            var sw = Stopwatch.StartNew();
            using (var tx = new Transaction(doc, TransactionName))
            {
                TransactionStatus started;
                try
                {
                    started = tx.Start();
                }
                catch (Exception ex)
                {
                    SafeError("query sandbox: Transaction.Start threw on '" + title + "'.", ex);
                    return InvokeOutcome.Error(
                        ErrorCodes.GateClosed,
                        "could not open the read-only sandbox transaction",
                        stamp: stamp);
                }

                if (started != TransactionStatus.Started)
                {
                    return InvokeOutcome.Error(
                        ErrorCodes.GateClosed,
                        "could not open the read-only sandbox transaction",
                        stamp: stamp);
                }

                try
                {
                    return body();
                }
                finally
                {
                    // Never Commit. Rolling back is the whole point, so it runs on every exit path -
                    // normal return, error outcome, or an exception on its way to CommandInvoker.
                    try
                    {
                        if (tx.GetStatus() == TransactionStatus.Started)
                        {
                            tx.RollBack();
                        }
                        sw.Stop();
                        ShimLog.Info("query sandbox: rolled back " + sw.ElapsedMilliseconds + " ms");
                    }
                    catch (Exception ex)
                    {
                        SafeError("query sandbox: rollback of the sandbox transaction on '" + title + "' FAILED.", ex);
                    }
                }
            }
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

        private static void SafeError(string message, Exception? ex)
        {
            try
            {
                ShimLog.Error(message, ex);
            }
            catch
            {
                // The sandbox decision must never depend on logging succeeding.
            }
        }
    }
}
