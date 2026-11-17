using System;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// The human's "Accept Change" ribbon button (change-preview design §7), and the fallback surface for
    /// the decision when the modeless options bar cannot attach. It is manifest-loaded into the
    /// never-reloadable shim and reachable only by a human click — no protocol op, no CLI verb and no
    /// request field can reach it, exactly as with <see cref="OpenTransactionGateCommand"/>.
    ///
    /// The body lives in <see cref="PreviewDecisions.Accept"/>, shared with the options bar so both human
    /// surfaces take the identical decision under the identical rails (the one-shot replay permit, the
    /// in-flight-request refusal, the always-rolled-back preview sandbox).
    ///
    /// No dialogs, ever (a modal here would block the UI thread and time out every in-flight request).
    /// Revit shows a non-empty <c>message</c> in a modal dialog when Execute returns Cancelled or Failed
    /// (H1.5-1), so every non-Succeeded return leaves <c>message</c> EMPTY and the outcome text goes to the
    /// shim log only: <see cref="PreviewDecisions.Accept"/> already writes the refusal reason (a SECURITY
    /// line for a run-posted Accept, an INFO/ERROR line otherwise), and this command adds one INFO line with
    /// the outcome text it withheld from Revit, the same line the options-bar surface writes.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class AcceptChangeCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                var result = PreviewDecisions.Accept(commandData?.Application, "ribbon", out var outcome);
                if (result != Result.Succeeded)
                {
                    PreviewRibbon.SafeInfo("AcceptChangeCommand: " + result + " (message withheld from Revit): " + outcome);
                    message = string.Empty;
                    return result;
                }

                message = outcome;
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                // PreviewDecisions.Accept is documented never to throw; belt and braces so a ribbon click
                // can never throw back into Revit's command pipeline. The exception goes to the log only.
                PreviewRibbon.SafeError("AcceptChangeCommand: unexpected failure.", ex);
                message = string.Empty;
                return Result.Cancelled;
            }
        }
    }
}
