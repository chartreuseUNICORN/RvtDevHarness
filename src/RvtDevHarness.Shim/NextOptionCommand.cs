using System;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// The human's "Next ▶ Option" ribbon button: cycles the overlay forwards through the pending
    /// alternatives an agent proposed (change-preview design §8), and the fallback surface for that
    /// decision when the modeless options bar cannot attach. See <see cref="PreviewDecisions.Cycle"/> for
    /// the shared body; <see cref="AcceptChangeCommand"/> commits whichever option is showing.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class NextOptionCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                var result = PreviewDecisions.Cycle(commandData?.Application, forward: true, origin: "ribbon", message: out var outcome);
                message = outcome;
                return result;
            }
            catch (Exception ex)
            {
                message = "Cycling options failed: " + ex.Message;
                PreviewRibbon.SafeError("NextOptionCommand: unexpected failure.", ex);
                return Result.Cancelled;
            }
        }
    }
}
