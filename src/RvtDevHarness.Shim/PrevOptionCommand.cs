using System;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// The human's "◀ Prev Option" ribbon button: cycles the overlay backwards through the pending
    /// alternatives an agent proposed (change-preview design §8), and the fallback surface for that
    /// decision when the modeless options bar cannot attach. Purely a selection change — nothing is
    /// loaded, nothing is replayed, and <see cref="AcceptChangeCommand"/> still commits whichever option
    /// is showing. No dialogs.
    ///
    /// The body lives in <see cref="PreviewDecisions.Cycle"/>, shared with the options bar.
    ///
    /// Revit shows a non-empty <c>message</c> in a modal dialog when Execute returns Cancelled or Failed
    /// (H1.5-1), so every non-Succeeded return leaves <c>message</c> EMPTY; the outcome text goes to the shim
    /// log only (one INFO line here, next to the one <see cref="PreviewDecisions.Cycle"/> writes).
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class PrevOptionCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                var result = PreviewDecisions.Cycle(commandData?.Application, forward: false, origin: "ribbon", message: out var outcome);
                if (result != Result.Succeeded)
                {
                    PreviewRibbon.SafeInfo("PrevOptionCommand: " + result + " (message withheld from Revit): " + outcome);
                    message = string.Empty;
                    return result;
                }

                message = outcome;
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                PreviewRibbon.SafeError("PrevOptionCommand: unexpected failure.", ex);
                message = string.Empty;
                return Result.Cancelled;
            }
        }
    }
}
