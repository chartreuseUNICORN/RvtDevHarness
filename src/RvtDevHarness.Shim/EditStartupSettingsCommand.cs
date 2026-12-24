using System;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// Ribbon command "Startup Settings" (in the panel's slide-out): opens the form that sets what the gate, the
    /// save/sync guard and the MCP server do at the NEXT Revit start. It never touches the live ones.
    ///
    /// OK on that form lets a later session start more permissive, so like the gate toggle this asks
    /// <see cref="HumanCommandContext"/> first and refuses a run-posted invocation.
    ///
    /// THE ONE EXCEPTION to "no dialogs in shim code". A modal blocks the UI thread, so for as long as the form is
    /// open this holds the single work-item slot: a request that needs Revit is answered <c>busy</c> at once instead of
    /// timing out, and no run, query, eval, preview or core reload can execute behind the form. Only a human click opens it, never a request.
    /// A refusal leaves <c>message</c> empty (Revit shows a non-empty one in a modal on Cancelled).
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class EditStartupSettingsCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                if (!HumanCommandContext.TryAllow("StartupSettings", commandData != null,
                        HarnessEventHandlerState.Handler?.IsBusy == true, out var refusal))
                {
                    message = string.Empty;
                    return Result.Cancelled;
                }

                var handler = HarnessEventHandlerState.Handler;
                var hold = HarnessEventHandler.CreateHumanFormHold();
                if (handler != null && !handler.TryClaim(hold))
                {
                    ShimLog.Info("Startup Settings: a harness request just started; the form was not opened. Click again when it is done.");
                    return Result.Succeeded;
                }

                try
                {
                    var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                    var form = StartupSettingsForm.Open(root, (line, ex) => ShimLog.Error(line, ex));
                    new StartupSettingsWindow(root, form, commandData!.Application.MainWindowHandle).ShowDialog();
                }
                finally
                {
                    handler?.Release(hold);
                }
            }
            catch (Exception ex)
            {
                try { ShimLog.Error("EditStartupSettingsCommand: unexpected failure.", ex); } catch { /* ignore */ }
            }

            return Result.Succeeded;
        }
    }
}
