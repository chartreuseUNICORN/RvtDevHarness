using System.Globalization;

namespace RvtDevHarness.Shim
{
    /// <summary>What a state-bearing ribbon button's icon shows.</summary>
    public enum RibbonIndicatorState
    {
        /// <summary>Gate closed / Save/Sync blocked / server off, not installed or not available: an EMPTY circle (outline only).</summary>
        Off,

        /// <summary>The permissive state (gate open / saves allowed / server running): a GREEN filled circle.</summary>
        On,
    }

    /// <summary>
    /// The Revit-free half of the ribbon's state display: which indicator (empty or green circle) and which
    /// caption the gate toggle, the Save/Sync toggle and the MCP Server button show for a given state, and the colours the icons are
    /// drawn in. <c>RibbonIcons</c> (WPF) draws the circles and <c>RibbonState</c> (Revit) puts
    /// text and images on the buttons; every decision a human reads off those three buttons is made here, so this
    /// file link-compiles into the net8 unit tests like <see cref="PreviewOptionsBarModel"/>.
    ///
    /// Purely cosmetic: nothing here participates in an authorization decision. Only <c>System.*</c> and the
    /// shim's own Revit-free <see cref="McpServerStatus"/> may be used here.
    /// </summary>
    public static class RibbonIndicator
    {
        // Ribbon backgrounds the colours were checked against (WCAG relative-luminance contrast, pinned in
        // RibbonIndicatorTests): light theme #F0F0F0..#FFFFFF, dark theme assumed around #3B4453 (darker only
        // helps). No single flat grey reaches 3:1 against both #F0F0F0 and #3B4453, so the empty circle is
        // drawn TWO-TONE: a dark outer ring that carries it on the light theme and a light inner ring that
        // carries it on the dark theme. The green disc works the same way: its rim carries it on light, its
        // fill on dark.

        /// <summary>Fill of the "on" disc (#2EA043): about 3.4:1 on white, 3.0:1 on #F0F0F0, 2.9:1 on #3B4453, 4.0:1 on #2B2F36.</summary>
        public const int OnFillRgb = 0x2EA043;

        /// <summary>Rim of the "on" disc (#1A7F37), a darker green: about 5.1:1 on white and 4.5:1 on #F0F0F0.</summary>
        public const int OnRimRgb = 0x1A7F37;

        /// <summary>Outer ring of the "off" circle (#5C5C5C), for the light theme: about 5.9:1 on #F0F0F0.</summary>
        public const int OffOuterRgb = 0x5C5C5C;

        /// <summary>Inner ring of the "off" circle (#C4C4C4), for the dark theme: about 5.6:1 on #3B4453.</summary>
        public const int OffInnerRgb = 0xC4C4C4;

        /// <summary>Open gate: green; closed gate: empty.</summary>
        public static RibbonIndicatorState ForGate(bool isOpen) => isOpen ? RibbonIndicatorState.On : RibbonIndicatorState.Off;

        /// <summary>
        /// Running MCP server: green. Stopped, not installed, or no launcher at all (<paramref name="status"/>
        /// null, the "N/A" state): empty.
        /// </summary>
        public static RibbonIndicatorState ForMcp(McpServerStatus? status) =>
            status == McpServerStatus.Running ? RibbonIndicatorState.On : RibbonIndicatorState.Off;

        /// <summary>Save/Sync guard armed (blocking): empty; lifted (saves allowed): green.</summary>
        public static RibbonIndicatorState ForSaveGuard(bool isBlocked) => isBlocked ? RibbonIndicatorState.Off : RibbonIndicatorState.On;

        /// <summary>Whether the indicator is the filled disc (true) or the outline-only ring (false).</summary>
        public static bool IsFilled(RibbonIndicatorState state) => state == RibbonIndicatorState.On;

        /// <summary>The gate toggle's caption: the current state, which is also what a click will change.</summary>
        public static string GateLabel(bool isOpen) => isOpen ? "Gate\nOPEN" : "Gate\nCLOSED";

        /// <summary>The Save/Sync toggle's caption: the current state, which is also what a click will change.</summary>
        public static string SaveGuardLabel(bool isBlocked) => isBlocked ? "Save/Sync\nBLOCKED" : "Save/Sync\nALLOWED";

        /// <summary>The suffix a state-bearing button's tooltip carries when startup.json set that switch's initial state.</summary>
        public const string StartupToolTipSuffix = "(initial state set by startup.json)";

        /// <summary>The gate toggle's tooltip text before the startup suffix.</summary>
        public const string GateToolTipBase = "Transaction gate: a click opens a closed gate and closes an open one.";

        /// <summary>The Save/Sync toggle's tooltip text before the startup suffix.</summary>
        public const string SaveGuardToolTipBase = "Save/Sync guard: a click lifts an armed guard and re-arms a lifted one.";

        /// <summary>The MCP Server button's tooltip text before the startup suffix.</summary>
        public const string McpToolTipBase = "MCP server: a click starts a stopped server and stops a running one.";

        /// <summary>The "Startup Settings" button's caption (a fixed label: the button carries no state).</summary>
        public const string EditStartupSettingsLabel = "Startup\nSettings";

        /// <summary>The "Startup Settings" button's tooltip. Says plainly that a click changes nothing in this session.</summary>
        public const string EditStartupSettingsToolTip =
            "Opens %LOCALAPPDATA%\\RvtDevHarness\\startup.json in Notepad (creates it with the defaults if missing). " +
            "Changes apply at the NEXT Revit start only; this button never changes the current gate, save/sync guard or MCP server. " +
            "Starting with the gate open or Save/Sync allowed also needs a click on Approve Startup after you save the file.";

        /// <summary>
        /// The "Approve Startup" caption. It carries the values themselves, not only "needed", so the human reads
        /// what a click approves without hovering.
        /// </summary>
        internal static string ApproveStartupLabel(StartupApprovalStatus status, string values)
        {
            switch (status)
            {
                case StartupApprovalStatus.Needed:
                    return "APPROVE startup:\n" + values;
                case StartupApprovalStatus.Approved:
                    return "Startup approved:\n" + values;
                default:
                    return "Approve\nStartup (none)";
            }
        }

        /// <summary>The "Approve Startup" tooltip for the same state.</summary>
        internal static string ApproveStartupToolTip(StartupApprovalStatus status, string values)
        {
            switch (status)
            {
                case StartupApprovalStatus.Needed:
                    return "startup.json asks to start Revit with " + values + ", and this version of the file is NOT approved, so Revit starts with the defaults. " +
                           "Click to approve it for the NEXT Revit start. If the file changed since, the click only shows the new values.";
                case StartupApprovalStatus.Approved:
                    return "This version of startup.json (" + values + ") is approved and applies at each Revit start. Any edit to the file needs a new approval.";
                default:
                    return "Nothing to approve. After you save a startup.json that opens the gate or allows Save/Sync, click once to show its values and again to approve them.";
            }
        }

        /// <summary>
        /// The tooltip for a state-bearing button: <paramref name="baseText"/>, plus
        /// <see cref="StartupToolTipSuffix"/> when startup.json set that switch to a non-default initial state.
        /// </summary>
        public static string StartupToolTip(string baseText, bool setByStartupJson) =>
            setByStartupJson ? baseText + " " + StartupToolTipSuffix : baseText;

        /// <summary>
        /// The "MCP Server" button's caption. A null <paramref name="status"/> (startup could not build a
        /// launcher) reads N/A rather than pretending the server is merely off.
        /// </summary>
        public static string McpLabel(McpServerStatus? status, int port)
        {
            switch (status)
            {
                case null:
                    return "MCP\nServer (N/A)";
                case McpServerStatus.NotInstalled:
                    return "MCP\nServer (NOT INSTALLED)";
                case McpServerStatus.Running:
                    return "MCP\nServer (ON :" + port.ToString(CultureInfo.InvariantCulture) + ")";
                default:
                    return "MCP\nServer (OFF)";
            }
        }
    }
}
