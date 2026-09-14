using System;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// Ribbon command that toggles the Save/SaveAs/Sync-to-Central guard (design section 3): armed by
    /// default, lifted only by a human click here, and re-armed by clicking again. Manifest-loaded into
    /// the never-reloaded shim, so - as with the transaction gate - nothing reachable over the pipe or
    /// HTTP can disarm it. No dialogs; the button label carries the current state.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class AllowSaveAndSyncCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                if (SaveSyncGuard.Active)
                {
                    SaveSyncGuard.Allow();
                    message = "Save/SaveAs/SynchronizeWithCentral are now ALLOWED for the rest of this session.";
                }
                else
                {
                    SaveSyncGuard.Restore();
                    message = "Save/SaveAs/SynchronizeWithCentral are BLOCKED again.";
                }

                RibbonState.Refresh();
            }
            catch (Exception ex)
            {
                message = ex.Message;
                try { ShimLog.Error("AllowSaveAndSyncCommand: unexpected failure.", ex); } catch { /* ignore */ }
            }

            return Result.Succeeded;
        }
    }
}
