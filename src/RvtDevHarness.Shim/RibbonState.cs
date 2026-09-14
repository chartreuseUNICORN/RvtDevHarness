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
    /// For change preview the primary surface is NOT a button: <see cref="PreviewOptionsBar"/> — the WPF
    /// strip in the slot Revit's own Options Bar uses — carries Accept/Reject/cycle (change-preview design
    /// §8). <see cref="Refresh"/> drives it, and the four preview PushButtons here are the FALLBACK: they
    /// are hidden once the bar attaches and stay visible, labelled as before, when Revit's visual tree did
    /// not match and the bar could not attach.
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

        /// <summary>The "Accept Change" button, or null when the ribbon could not be built.</summary>
        public static PushButton? AcceptButton { get; set; }

        /// <summary>The "Reject Change" button, or null when the ribbon could not be built.</summary>
        public static PushButton? RejectButton { get; set; }

        /// <summary>The "◀ Prev Option" button, or null when the ribbon could not be built.</summary>
        public static PushButton? PrevButton { get; set; }

        /// <summary>The "Next ▶ Option" button, or null when the ribbon could not be built.</summary>
        public static PushButton? NextButton { get; set; }

        /// <summary>Longest option label the buttons show before it is elided.</summary>
        private const int MaxLabelChars = 12;

        /// <summary>
        /// Re-labels the buttons to reflect <see cref="TransactionGate.IsOpen"/>,
        /// <see cref="SaveSyncGuard.Active"/>, <see cref="McpServerState"/>'s launcher status and the
        /// pending previewed change. Never throws.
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

                // The options bar is the PRIMARY change-preview surface; the four ribbon buttons are only
                // the fallback for a Revit whose visual tree the bar could not find. Refresh the bar first,
                // then either hide the buttons (bar attached) or label them (bar not attached). Every button
                // is guarded on its own: a Revit that refuses one Visible setter must not cost the rest.
                var model = PreviewOptionsBarModel.From(PendingChangeState.Store);
                PreviewOptionsBar.Refresh(model);

                if (PreviewOptionsBar.IsAttached)
                {
                    HidePreviewButtons();
                }
                else
                {
                    RefreshPreviewButtons();
                }
            }
            catch (Exception ex)
            {
                try { ShimLog.Error("RibbonState.Refresh failed; button labels may be stale.", ex); } catch { /* ignore */ }
            }
        }

        /// <summary>
        /// Hides the four change-preview buttons once <see cref="PreviewOptionsBar"/> has attached, so the
        /// human has ONE decision surface rather than two that disagree. Each setter is guarded on its own —
        /// <c>RibbonItem.Visible</c> is a Revit call and a single refusal must not leave the other three
        /// visible. Purely cosmetic: the commands behind the buttons are unchanged and still refuse on their
        /// own terms if something reaches them.
        /// </summary>
        private static void HidePreviewButtons()
        {
            TryHide(AcceptButton);
            TryHide(RejectButton);
            TryHide(PrevButton);
            TryHide(NextButton);
        }

        private static void TryHide(PushButton? button)
        {
            if (button == null)
            {
                return;
            }

            try
            {
                button.Visible = false;
            }
            catch (Exception ex)
            {
                try { ShimLog.Error("RibbonState: hiding a fallback preview button failed; it stays visible.", ex); } catch { /* ignore */ }
            }
        }

        /// <summary>
        /// Labels the four change-preview buttons from <see cref="PendingChangeState"/>. The FALLBACK path,
        /// used only while <see cref="PreviewOptionsBar"/> has not attached. The shim opens no
        /// dialogs, so this text is the whole of the human's feedback: how many options are pending, which
        /// one the light-blue overlay is currently showing, and — via "(none)" — that a click would do
        /// nothing. Revit gives no way to grey a PushButton out from here, so "(none)" stands in for
        /// "disabled"; the commands themselves refuse and log rather than relying on the label.
        /// </summary>
        private static void RefreshPreviewButtons()
        {
            var accept = AcceptButton;
            var reject = RejectButton;
            var prev = PrevButton;
            var next = NextButton;

            if (accept == null && reject == null && prev == null && next == null)
            {
                return;
            }

            var store = PendingChangeState.Store;
            var awaiting = string.Equals(store.State, PendingChangeStates.AwaitingHuman, StringComparison.Ordinal);
            var count = store.OptionCount;

            if (!awaiting || count < 1)
            {
                if (accept != null) { accept.ItemText = "Accept\nChange (none)"; }
                if (reject != null) { reject.ItemText = "Reject\nChange (none)"; }
                if (prev != null) { prev.ItemText = "◀ Prev\n(none)"; }
                if (next != null) { next.ItemText = "Next ▶\n(none)"; }
                return;
            }

            if (accept != null)
            {
                var position = (store.SelectedIndex + 1).ToString(CultureInfo.InvariantCulture) + "/" +
                    count.ToString(CultureInfo.InvariantCulture);
                var label = Elide(store.Selected?.Label);
                accept.ItemText = label.Length == 0
                    ? "Accept\nChange (" + position + ")"
                    : "Accept\nChange (" + position + " " + label + ")";
            }

            if (reject != null)
            {
                reject.ItemText = "Reject\nChange";
            }

            if (count == 1)
            {
                if (prev != null) { prev.ItemText = "◀ Prev\n(1 option)"; }
                if (next != null) { next.ItemText = "Next ▶\n(1 option)"; }
            }
            else
            {
                if (prev != null) { prev.ItemText = "◀ Prev\nOption"; }
                if (next != null) { next.ItemText = "Next ▶\nOption"; }
            }
        }

        /// <summary>Trims an option label to <see cref="MaxLabelChars"/>, adding an ellipsis when it had to cut.</summary>
        private static string Elide(string? label)
        {
            if (string.IsNullOrEmpty(label))
            {
                return string.Empty;
            }

            var trimmed = label!.Trim();
            if (trimmed.Length <= MaxLabelChars)
            {
                return trimmed;
            }

            return trimmed.Substring(0, MaxLabelChars - 1) + "…";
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
