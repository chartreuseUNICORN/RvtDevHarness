using System;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// The harness's human-controlled permission gate (design §2). Closed at every session start and
    /// openable ONLY by a human clicking the ribbon (<see cref="OpenTransactionGateCommand"/>) — there is
    /// deliberately no protocol op, request field, or environment switch that can open it, so an LLM
    /// driving the CLI cannot open it for itself.
    ///
    /// Enforcement lives at the single dispatch point, <see cref="CommandInvoker.Invoke"/>, so the pipe
    /// and the (later) HTTP transport share one decision and no second path can bypass it.
    ///
    /// State is process-wide and deliberately not persisted: it is a gate, not a setting, and must
    /// re-close on every Revit restart. Revit-free (link-compiled into the unit tests).
    /// </summary>
    public static class TransactionGate
    {
        // volatile: written on the Revit UI thread (ribbon) and read on pipe/HTTP worker threads.
        private static volatile bool _isOpen;

        /// <summary>Whether model-modifying hot-loaded code is currently allowed to run. Starts false.</summary>
        public static bool IsOpen => _isOpen;

        /// <summary>Opens the gate. Called only from the human-driven ribbon command.</summary>
        public static void Open()
        {
            _isOpen = true;
            SafeLog("TransactionGate opened by the ribbon: model-modifying commands are now allowed.");
        }

        /// <summary>Closes the gate. Called only from the human-driven ribbon command.</summary>
        public static void Close()
        {
            _isOpen = false;
            SafeLog("TransactionGate closed: only [RvtDevHarness.HarnessQuery] types may run.");
        }

        private static void SafeLog(string message)
        {
            try
            {
                ShimLog.Info(message);
            }
            catch
            {
                // A gate transition must never fail because logging failed.
            }
        }
    }
}
