using System;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// Ribbon command behind the ONE gate toggle button (design section 2; button id
    /// <c>RvtDevHarnessOpenGate</c>, kept from when it only opened). The class name and the button id are
    /// unchanged on purpose: the E1 <c>PostCommand</c> probe and the unit pins address them.
    ///
    /// Gate CLOSED: a click opens it. This is the ONLY way the gate opens at runtime: it is manifest-loaded into
    /// the never-reloaded shim and reachable only by a human click - no protocol op, no CLI verb, no request field
    /// can reach <see cref="TransactionGate.Open"/>. The one other opener is startup-only:
    /// <see cref="TransactionGate.OpenAtStartup"/>, applied in <c>ShimApp.OnStartup</c> from the human's
    /// startup.json <c>transactionGateOpen</c> and refused once <see cref="StartupRailSeal"/> is sealed (before
    /// any request path exists). A run can post this command (design §8.1 E1), so the open
    /// direction first asks <see cref="HumanCommandContext"/> and refuses a run-posted invocation
    /// (<see cref="Result.Cancelled"/>, a SECURITY log line, gate unchanged). A refusal leaves <c>message</c>
    /// EMPTY: Revit shows a non-empty <c>message</c> in a modal dialog when Execute returns Cancelled (H1.5-1),
    /// and a modal blocks the UI thread. The reason reaches the shim log only, through the SECURITY line
    /// <see cref="HumanCommandContext.TryAllow"/> writes.
    ///
    /// Gate OPEN: a click closes it, never refused. Closing lowers privilege (it also revokes any unconsumed
    /// replay permit), so - exactly like re-arming in <see cref="AllowSaveAndSyncCommand"/> - guarding it would
    /// only lock the human out. A run that posts this command while the gate is open can close it; the
    /// separate, unguarded Close Gate button this toggle replaces already allowed exactly that.
    ///
    /// No dialogs; the outcome shows up in the button label and icon (<see cref="RibbonState.Refresh"/>) and
    /// in the shim log.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class OpenTransactionGateCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                if (!TransactionGate.IsOpen)
                {
                    if (!HumanCommandContext.TryAllow("OpenTransactionGate", commandData != null,
                            HarnessEventHandlerState.Handler?.IsBusy == true, out var refusal))
                    {
                        message = string.Empty;
                        return Result.Cancelled;
                    }

                    TransactionGate.Open();
                    message = "Transaction gate is OPEN: hot-loaded commands may modify the model.";
                }
                else
                {
                    TransactionGate.Close();
                    message = "Transaction gate is CLOSED: only [RvtDevHarness.HarnessQuery] types may run.";
                }

                RibbonState.Refresh();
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
