using System;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// Ribbon command "Startup Settings": opens <c>%LOCALAPPDATA%\RvtDevHarness\startup.json</c> in Notepad,
    /// creating it with the defaults first when it is missing (never overwriting). Body:
    /// <see cref="StartupSettingsEditor.Open"/>.
    ///
    /// It grants nothing and changes nothing in the running session: it never reads or applies the file, and
    /// never touches the gate, the save/sync guard, the startup seal or the MCP server (pinned by source tests).
    /// An edit takes effect at the NEXT Revit start, through the fail-closed startup loader. That is why it is
    /// unguarded (no human-click check), like the MCP toggle.
    ///
    /// No dialogs, by design: a modal on the UI thread would block every harness request. The shim log carries
    /// the outcome, and <c>Result.Succeeded</c> is returned even on failure so Revit shows no error dialog.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class EditStartupSettingsCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                StartupSettingsEditor.Open(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    Environment.SystemDirectory,
                    StartupSettingsEditor.StartAndForget,
                    line => ShimLog.Info(line),
                    (line, ex) => ShimLog.Error(line, ex));
            }
            catch (Exception ex)
            {
                try { ShimLog.Error("EditStartupSettingsCommand: unexpected failure.", ex); } catch { /* ignore */ }
            }

            return Result.Succeeded;
        }
    }
}
