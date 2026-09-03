using System;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// Ribbon command that closes the transaction gate again (design section 2), so the human can
    /// hand the session back to a read-only-only state without restarting Revit. Manifest-loaded into
    /// the never-reloaded shim; no dialogs.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class CloseTransactionGateCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                TransactionGate.Close();
                RibbonState.Refresh();
                message = "Transaction gate is CLOSED: only [RvtDevHarness.HarnessQuery] types may run.";
            }
            catch (Exception ex)
            {
                message = ex.Message;
                try { ShimLog.Error("CloseTransactionGateCommand: unexpected failure.", ex); } catch { /* ignore */ }
            }

            return Result.Succeeded;
        }
    }
}
