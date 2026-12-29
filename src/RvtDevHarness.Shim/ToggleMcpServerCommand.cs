using System;
using System.Globalization;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// Ribbon command that starts or stops the out-of-process MCP server. Manifest-loaded into the
    /// never-reloaded shim, exactly like the gate and save/sync-guard toggles, so this click is the ONLY
    /// way the server is spawned at runtime (the one other caller is the human's startup.json
    /// <c>mcpAutoStart</c>, applied once when Revit has initialized, in <c>ShimApp</c>) — nothing reachable
    /// over the pipe or HTTP, and no hot-loaded core, can reach <see cref="McpServerLauncher"/>.
    ///
    /// Starting the server grants no new authority: the child is a separate process that talks to this
    /// session through the same loopback listeners as the CLI, so the transaction gate, the save/sync
    /// guard, <c>QuerySandbox</c> and <c>RailSnapshot</c> apply to everything it asks for, unchanged.
    ///
    /// No dialogs, by design: a modal on the UI thread would block every harness request. The refreshed
    /// button label (via <see cref="RibbonState.Refresh"/>) is the human's feedback, and the shim log
    /// carries the detail. <c>Result.Succeeded</c> is returned even on failure so Revit does not pop its own
    /// error dialog — which also means Revit discards the <c>message</c> set below, so it is only ever a
    /// diagnostic breadcrumb, never the way an outcome reaches the human.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class ToggleMcpServerCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                var launcher = McpServerState.Launcher;
                if (launcher == null)
                {
                    message = "MCP launcher unavailable (see shim log)";
                    try { ShimLog.Error("ToggleMcpServerCommand: no launcher was built at startup."); } catch { /* ignore */ }
                }
                else if (launcher.IsRunning)
                {
                    launcher.Stop();
                    message = "MCP server stopped.";
                }
                else if (launcher.Start())
                {
                    message = "MCP server running on 127.0.0.1:" +
                        launcher.Port.ToString(CultureInfo.InvariantCulture) + ".";
                }
                else
                {
                    message = launcher.Status == McpServerStatus.NotInstalled
                        ? "MCP server is not installed (run `rvtharness install-mcp`); see shim log."
                        : "MCP server failed to start; see shim log.";
                }

                RibbonState.Refresh();
            }
            catch (Exception ex)
            {
                message = ex.Message;
                try { ShimLog.Error("ToggleMcpServerCommand: unexpected failure.", ex); } catch { /* ignore */ }
            }

            return Result.Succeeded;
        }
    }
}
