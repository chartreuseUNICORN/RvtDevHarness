using System;
using System.Globalization;
using Autodesk.Revit.UI;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// Holds the two state-bearing ribbon buttons created in <see cref="ShimApp"/> so the gate/guard
    /// commands can relabel them after a human flips either switch. This is the ONLY feedback channel
    /// the shim has for those toggles - the harness never opens a dialog (design: no TaskDialog /
    /// MessageBox anywhere in the shim), so the button text is what tells the human the current state.
    ///
    /// Purely cosmetic: nothing here participates in an authorization decision, and every member is
    /// failure-tolerant, because a headless or partially built ribbon must never break the gate.
    /// </summary>
    public static class RibbonState
    {
        /// <summary>The "Open Gate" button, or null when the ribbon could not be built.</summary>
        public static PushButton? GateButton { get; set; }

        /// <summary>The "Allow Save/Sync" button, or null when the ribbon could not be built.</summary>
        public static PushButton? SaveGuardButton { get; set; }

        /// <summary>The "MCP Server" button, or null when the ribbon could not be built.</summary>
        public static PushButton? McpButton { get; set; }

        /// <summary>
        /// Re-labels the buttons to reflect <see cref="TransactionGate.IsOpen"/>,
        /// <see cref="SaveSyncGuard.Active"/> and <see cref="McpServerState"/>'s launcher status.
        /// Never throws.
        /// </summary>
        public static void Refresh()
        {
            try
            {
                var gate = GateButton;
                if (gate != null)
                {
                    gate.ItemText = TransactionGate.IsOpen ? "Open\nGate (OPEN)" : "Open\nGate (CLOSED)";
                }

                var guard = SaveGuardButton;
                if (guard != null)
                {
                    guard.ItemText = SaveSyncGuard.Active ? "Allow\nSave/Sync (BLOCKED)" : "Allow\nSave/Sync (ALLOWED)";
                }

                var mcp = McpButton;
                if (mcp != null)
                {
                    mcp.ItemText = McpLabel();
                }
            }
            catch (Exception ex)
            {
                try { ShimLog.Error("RibbonState.Refresh failed; button labels may be stale.", ex); } catch { /* ignore */ }
            }
        }

        /// <summary>
        /// The "MCP Server" button's caption for the current launcher state. A null launcher (startup
        /// could not build one) reads N/A rather than pretending the server is merely off.
        /// </summary>
        private static string McpLabel()
        {
            var launcher = McpServerState.Launcher;
            if (launcher == null)
            {
                return "MCP\nServer (N/A)";
            }

            switch (launcher.Status)
            {
                case McpServerStatus.NotInstalled:
                    return "MCP\nServer (NOT INSTALLED)";
                case McpServerStatus.Running:
                    return "MCP\nServer (ON :" + launcher.Port.ToString(CultureInfo.InvariantCulture) + ")";
                default:
                    return "MCP\nServer (OFF)";
            }
        }
    }
}
