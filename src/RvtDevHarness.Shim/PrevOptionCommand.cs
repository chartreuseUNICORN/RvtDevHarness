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
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class PrevOptionCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                var result = PreviewDecisions.Cycle(commandData?.Application, forward: false, origin: "ribbon", message: out var outcome);
                message = outcome;
                return result;
            }
            catch (Exception ex)
            {
                message = "Cycling options failed: " + ex.Message;
                PreviewRibbon.SafeError("PrevOptionCommand: unexpected failure.", ex);
                return Result.Cancelled;
            }
        }
    }
}
