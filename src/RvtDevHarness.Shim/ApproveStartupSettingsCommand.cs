using System;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// Ribbon command "Approve Startup": records the human's approval of the startup.json values the button shows
    /// (<see cref="StartupApprovalPrompt"/>). It takes effect at the NEXT Revit start and never touches the live
    /// gate, save/sync guard or MCP server.
    ///
    /// It lets a later session start more permissive, so like the gate toggle it asks
    /// <see cref="HumanCommandContext"/> first and refuses a run-posted invocation. No dialogs: a refusal leaves
    /// <c>message</c> empty (Revit shows a non-empty one in a modal on Cancelled) and the reason goes to the log.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class ApproveStartupSettingsCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                if (!HumanCommandContext.TryAllow("ApproveStartupSettings", commandData != null,
                        HarnessEventHandlerState.Handler?.IsBusy == true, out var refusal))
                {
                    message = string.Empty;
                    return Result.Cancelled;
                }

                StartupApprovalPrompt.Click(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    line => ShimLog.Info(line),
                    (line, ex) => ShimLog.Error(line, ex));
                RibbonState.Refresh();
            }
            catch (Exception ex)
            {
                try { ShimLog.Error("ApproveStartupSettingsCommand: unexpected failure.", ex); } catch { /* ignore */ }
            }

            return Result.Succeeded;
        }
    }
}
