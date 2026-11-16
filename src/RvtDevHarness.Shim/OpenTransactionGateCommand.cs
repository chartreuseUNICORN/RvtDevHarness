using System;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// Ribbon command that opens the transaction gate (design section 2). This is the ONLY way the gate
    /// opens: it is manifest-loaded into the never-reloaded shim and reachable only by a human click -
    /// no protocol op, no CLI verb, no request field can reach <see cref="TransactionGate.Open"/>.
    /// No dialogs; the outcome shows up in the button label and the shim log. A run can post this command
    /// (design §8.1 E1), so it first asks <see cref="HumanCommandContext"/> and refuses a run-posted invocation
    /// (<see cref="Result.Cancelled"/>, a SECURITY log line, gate unchanged).
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class OpenTransactionGateCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                if (!HumanCommandContext.TryAllow("OpenTransactionGate", commandData != null,
                        HarnessEventHandlerState.Handler?.IsBusy == true, out var refusal))
                {
                    message = "Open Gate refused: " + refusal;
                    return Result.Cancelled;
                }

                TransactionGate.Open();
                RibbonState.Refresh();
                message = "Transaction gate is OPEN: hot-loaded commands may modify the model.";
            }
            catch (Exception ex)
            {
                message = ex.Message;
                try { ShimLog.Error("OpenTransactionGateCommand: unexpected failure.", ex); } catch { /* ignore */ }
            }

            return Result.Succeeded;
        }
    }
}
