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
    ///
    /// Revit shows a non-empty <c>message</c> in a modal dialog when Execute returns Cancelled or Failed
    /// (H1.5-1), so every non-Succeeded return leaves <c>message</c> EMPTY; the outcome text goes to the shim
    /// log only (one INFO line here, next to the one <see cref="PreviewDecisions.Reject"/> writes).
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class RejectChangeCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                var result = PreviewDecisions.Reject(commandData?.Application, "ribbon", out var outcome);
                if (result != Result.Succeeded)
                {
                    PreviewRibbon.SafeInfo("RejectChangeCommand: " + result + " (message withheld from Revit): " + outcome);
                    message = string.Empty;
                    return result;
                }

                message = outcome;
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                PreviewRibbon.SafeError("RejectChangeCommand: unexpected failure.", ex);
                message = string.Empty;
                return Result.Cancelled;
            }
        }
    }
}
