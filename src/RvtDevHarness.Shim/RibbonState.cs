using System;
using System.Globalization;
using Autodesk.Revit.UI;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// Holds the state-bearing ribbon buttons created in <see cref="ShimApp"/> so the gate/guard/MCP
    /// commands can relabel them after a human flips a switch. This is the ONLY feedback channel the shim
    /// has for those toggles - the harness never opens a dialog (design: no TaskDialog / MessageBox anywhere
    /// in the shim), so the button text and icon are what tell the human the current state. The gate toggle,
    /// the Save/Sync toggle and the MCP Server button carry an indicator icon: an EMPTY circle when closed/
    /// blocked/off (and for the MCP button's NOT INSTALLED and N/A states), a GREEN filled circle when
    /// open/allowed/running. The decision and the
    /// colours are <see cref="RibbonIndicator"/> (Revit-free, unit-pinned); <see cref="RibbonIcons"/> draws them.
    ///
    /// For change preview the primary surface is NOT a button: <see cref="PreviewOptionsBar"/> — the WPF
    /// strip in the slot Revit's own Options Bar uses — carries Accept/Reject/cycle (change-preview design
    /// §8). <see cref="Refresh"/> drives it. The four preview PushButtons here are the FALLBACK and are
    /// HIDDEN BY DEFAULT (from right after the ribbon is built, see <see cref="HideFallbackPreviewButtons"/>):
    /// they are shown only while a change is pending AND the options bar is not on screen showing it
    /// (<see cref="PreviewOptionsBarModel.ShowFallbackButtons"/>), so a pending change is never stranded.
    ///
    /// Purely cosmetic: nothing here participates in an authorization decision, and every member is
    /// failure-tolerant, because a headless or partially built ribbon must never break the gate. Each
    /// button group is refreshed under its own guard, so one failing Revit setter cannot leave another
    /// group stale - in particular it cannot keep the fallback preview buttons hidden.
    /// </summary>
    public static class RibbonState
    {
        /// <summary>The gate toggle button (id <c>RvtDevHarnessOpenGate</c>), or null when the ribbon could not be built.</summary>
        public static PushButton? GateButton { get; set; }

        /// <summary>The Save/Sync guard toggle (id <c>RvtDevHarnessAllowSaveSync</c>), or null when the ribbon could not be built.</summary>
        public static PushButton? SaveGuardButton { get; set; }

        /// <summary>The "MCP Server" button, or null when the ribbon could not be built.</summary>
        public static PushButton? McpButton { get; set; }

        /// <summary>The "Approve Startup" button, or null when the ribbon could not be built.</summary>
        public static PushButton? ApproveStartupButton { get; set; }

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
        /// Re-labels (and re-iconifies) the buttons to reflect <see cref="TransactionGate.IsOpen"/>,
        /// <see cref="SaveSyncGuard.Active"/>, <see cref="McpServerState"/>'s launcher status and the
        /// pending previewed change. Never throws.
        /// </summary>
        public static void Refresh()
        {
            Guarded("gate button", RefreshGate);
            Guarded("save/sync button", RefreshSaveGuard);
            Guarded("MCP button", RefreshMcp);
            Guarded("startup approval button", RefreshApproveStartup);
            Guarded("change-preview surfaces", RefreshPreview);
        }

        /// <summary>
        /// Hides the four fallback change-preview buttons. Called by <see cref="ShimApp"/> right after the
        /// buttons are created and before the first <see cref="Refresh"/>, so they are hidden by default
        /// rather than visible until something decides otherwise. Never throws.
        /// </summary>
        internal static void HideFallbackPreviewButtons()
        {
            SetVisible(AcceptButton, false);
            SetVisible(RejectButton, false);
            SetVisible(PrevButton, false);
            SetVisible(NextButton, false);
        }

        /// <summary>
        /// Puts <see cref="RibbonIndicator.StartupToolTipSuffix"/> on the tooltip of each state-bearing button whose
        /// switch startup.json set to a NON-default initial state (gate open, guard lifted, MCP auto-start). A
        /// button whose switch started at its default is left untouched. Called once by <see cref="ShimApp"/>'s
        /// OnStartup, right after the ribbon is built. Purely cosmetic; null-tolerant (a missing button or a null
        /// <paramref name="startup"/> is skipped); never throws.
        /// </summary>
        internal static void ApplyStartupToolTips(HarnessStartupConfig? startup)
        {
            if (startup == null)
            {
                return;
            }

            var gateFromStartup = startup.TransactionGateOpen;
            var guardFromStartup = !startup.SaveSyncGuardActive;
            var mcpFromStartup = startup.McpAutoStart;

            if (gateFromStartup)
            {
                SetToolTip(GateButton, RibbonIndicator.StartupToolTip(RibbonIndicator.GateToolTipBase, true));
            }

            if (guardFromStartup)
            {
                SetToolTip(SaveGuardButton, RibbonIndicator.StartupToolTip(RibbonIndicator.SaveGuardToolTipBase, true));
            }

            if (mcpFromStartup)
            {
                SetToolTip(McpButton, RibbonIndicator.StartupToolTip(RibbonIndicator.McpToolTipBase, true));
            }
        }

        private static void SetToolTip(PushButton? button, string toolTip)
        {
            if (button == null)
            {
                return;
            }

            try
            {
                button.ToolTip = toolTip;
            }
            catch (Exception ex)
            {
                try { ShimLog.Error("RibbonState: setting a ribbon tooltip failed; the shim log still records the startup.json state.", ex); } catch { /* ignore */ }
            }
        }

        private static void RefreshGate()
        {
            var gate = GateButton;
            if (gate == null)
            {
                return;
            }

            var isOpen = TransactionGate.IsOpen;
            gate.ItemText = RibbonIndicator.GateLabel(isOpen);
            SetIndicator(gate, RibbonIndicator.ForGate(isOpen));
        }

        private static void RefreshSaveGuard()
        {
            var guard = SaveGuardButton;
            if (guard == null)
            {
                return;
            }

            var active = SaveSyncGuard.Active;
            guard.ItemText = RibbonIndicator.SaveGuardLabel(active);
            SetIndicator(guard, RibbonIndicator.ForSaveGuard(active));
        }

        private static void RefreshMcp()
        {
            var mcp = McpButton;
            if (mcp == null)
            {
                return;
            }

            // Read once: a null launcher (startup could not build one) is the N/A state.
            var launcher = McpServerState.Launcher;
            McpServerStatus? status = launcher?.Status;
            var port = launcher?.Port ?? 0;

            mcp.ItemText = RibbonIndicator.McpLabel(status, port);
            SetIndicator(mcp, RibbonIndicator.ForMcp(status));
        }

        /// <summary>Repaints from <see cref="StartupApprovalPrompt"/> only; never re-reads the file, so a refresh cannot change what a click approves.</summary>
        private static void RefreshApproveStartup()
        {
            var approve = ApproveStartupButton;
            if (approve == null)
            {
                return;
            }

            approve.ItemText = RibbonIndicator.ApproveStartupLabel(StartupApprovalPrompt.Status, StartupApprovalPrompt.ShownValues);
            StartupApprovalPrompt.MarkPainted();
            approve.ToolTip = RibbonIndicator.ApproveStartupToolTip(StartupApprovalPrompt.Status, StartupApprovalPrompt.ShownValues);
        }

        /// <summary>
        /// The options bar is the PRIMARY change-preview surface; the four ribbon buttons are only the
        /// fallback. Refresh the bar first, then label and show the buttons only when the model says a
        /// change is pending and the bar is not showing it; otherwise hide them.
        /// </summary>
        private static void RefreshPreview()
        {
            var model = PreviewOptionsBarModel.From(PendingChangeState.Store);
            PreviewOptionsBar.Refresh(model);

            if (model.ShowFallbackButtons(PreviewOptionsBar.IsShowing))
            {
                Guarded("fallback preview button labels", RefreshPreviewButtons);
                SetVisible(AcceptButton, true);
                SetVisible(RejectButton, true);
                SetVisible(PrevButton, true);
                SetVisible(NextButton, true);
            }
            else
            {
                HideFallbackPreviewButtons();
            }
        }

        private static void Guarded(string what, Action refresh)
        {
            try
            {
                refresh();
            }
            catch (Exception ex)
            {
                try { ShimLog.Error("RibbonState.Refresh: the " + what + " refresh failed; it may be stale.", ex); } catch { /* ignore */ }
            }
        }

        /// <summary>
        /// Puts the indicator icon on <paramref name="button"/>: 32x32 <c>LargeImage</c> and 16x16 <c>Image</c>.
        /// An icon that could not be drawn (null) is skipped, so the button keeps whatever it had.
        /// </summary>
        private static void SetIndicator(PushButton button, RibbonIndicatorState state)
        {
            try
            {
                var large = RibbonIcons.Large(state);
                if (large != null)
                {
                    button.LargeImage = large;
                }

                var small = RibbonIcons.Small(state);
                if (small != null)
                {
                    button.Image = small;
                }
            }
            catch (Exception ex)
            {
                try { ShimLog.Error("RibbonState: setting a ribbon indicator icon failed; the label still carries the state.", ex); } catch { /* ignore */ }
            }
        }

        /// <summary>
        /// Sets one fallback button's visibility. Each setter is guarded on its own — <c>RibbonItem.Visible</c>
        /// is a Revit call and a single refusal must not cost the other three. Purely cosmetic: the commands
        /// behind the buttons are unchanged and still refuse on their own terms if something reaches them.
        /// </summary>
        private static void SetVisible(PushButton? button, bool visible)
        {
            if (button == null)
            {
                return;
            }

            try
            {
                button.Visible = visible;
            }
            catch (Exception ex)
            {
                try
                {
                    ShimLog.Error(
                        visible
                            ? "RibbonState: showing a fallback preview button failed; a pending change may have no ribbon decision surface."
                            : "RibbonState: hiding a fallback preview button failed; it stays visible.",
                        ex);
                }
                catch { /* ignore */ }
            }
        }

        /// <summary>
        /// Labels the four change-preview buttons from <see cref="PendingChangeState"/>. The FALLBACK path,
        /// used only while a change is pending and <see cref="PreviewOptionsBar"/> is not showing it. The shim
        /// opens no dialogs, so this text is the whole of the human's feedback: how many options are pending,
        /// which one the light-blue overlay is currently showing, and — via "(none)", for a transition between
        /// the model read and this one — that a click would do nothing. Revit gives no way to grey a
        /// PushButton out from here, so "(none)" stands in for "disabled"; the commands themselves refuse and
        /// log rather than relying on the label.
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
    }
}
