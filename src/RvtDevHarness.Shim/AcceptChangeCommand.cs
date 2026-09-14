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
                var result = PreviewDecisions.Accept(commandData?.Application, "ribbon", out var outcome);
                message = outcome;
                return result;
            }
            catch (Exception ex)
            {
                // PreviewDecisions.Accept is documented never to throw; belt and braces so a ribbon click
                // can never throw back into Revit's command pipeline.
                message = "Accept failed: " + ex.Message;
                PreviewRibbon.SafeError("AcceptChangeCommand: unexpected failure.", ex);
                return Result.Cancelled;
            }
        }
    }
}
