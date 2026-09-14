using System;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// The human's "Reject Change" ribbon button (change-preview design §7), and the fallback surface for
    /// the decision when the modeless options bar cannot attach. Withdraws the pending set without
    /// replaying anything: nothing was ever applied to the document, so this only forgets the retained
    /// bytes and takes the overlay down. No dialogs; the outcome is the log plus the ribbon text.
    ///
    /// The body lives in <see cref="PreviewDecisions.Reject"/>, shared with the options bar.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class RejectChangeCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                var result = PreviewDecisions.Reject(commandData?.Application, "ribbon", out var outcome);
                message = outcome;
                return result;
            }
            catch (Exception ex)
            {
                message = "Reject failed: " + ex.Message;
                PreviewRibbon.SafeError("RejectChangeCommand: unexpected failure.", ex);
                return Result.Cancelled;
            }
        }
    }
}
