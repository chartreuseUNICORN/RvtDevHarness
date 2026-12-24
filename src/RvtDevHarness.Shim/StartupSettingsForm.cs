using System;
using System.IO;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// What the "Startup Settings" form shows when it opens, and what its OK button does. The window itself is
    /// <c>StartupSettingsWindow</c>; everything that decides something is here.
    ///
    /// SECURITY: OK is the only place that approves a startup.json (<see cref="StartupApproval.Store"/>), and it
    /// approves only the bytes it wrote itself from the values on the form. A permissive gate or guard value that
    /// is in the file but not approved is never pre-selected: the form names it in <see cref="Notice"/> and shows
    /// the safe value, so pressing OK without reading cannot approve somebody else's edit.
    ///
    /// Nothing here changes the running session. The caller checks <c>HumanCommandContext</c> before the form
    /// opens. Used on the Revit UI thread only. Revit-free and WPF-free. Never throws.
    /// </summary>
    internal sealed class StartupSettingsForm
    {
        private const string Prefix = "Startup Settings: ";

        private const string NotSaved =
            "The settings could not be saved, so Revit will start with the gate closed and saving blocked. The shim log says why. Press OK to try again.";

        private StartupSettingsForm(bool gateOpen, bool guardActive, bool mcpAutoStart, string notice)
        {
            TransactionGateOpen = gateOpen;
            SaveSyncGuardActive = guardActive;
            McpAutoStart = mcpAutoStart;
            Notice = notice;
        }

        internal bool TransactionGateOpen { get; }

        internal bool SaveSyncGuardActive { get; }

        internal bool McpAutoStart { get; }

        /// <summary>Why the form does not show what is in the file; empty when it does.</summary>
        internal string Notice { get; }

        /// <summary>Reads the current settings for the form. Changes nothing on disk.</summary>
        internal static StartupSettingsForm Open(string? localAppDataRoot, Action<string, Exception?> log)
        {
            var file = HarnessStartupConfig.Load(localAppDataRoot ?? string.Empty, log);
            if (!file.AppliedFromFile && (File.Exists(file.ConfigPath) || Directory.Exists(file.ConfigPath)))
            {
                return From(file, "startup.json could not be read, so the defaults are shown here. Press OK to save new settings.");
            }

            if (!file.RequiresApproval ||
                (StartupApproval.IsApproved(localAppDataRoot, file.ContentSha256) && !StartupApprovalRail.RemovalOwed))
            {
                return From(file, string.Empty);
            }

            return From(file.WithRailsAtDefaults(),
                "startup.json asks for " + StartupApproval.Describe(file) +
                ", but that was not approved here, so Revit ignores it. Select it above if you want it. OK replaces the file.");
        }

        /// <summary>
        /// The OK button: drops any earlier approval, writes startup.json with exactly these values, then approves
        /// those bytes when they need it. The approval goes FIRST so that every later failure (a locked or read-only
        /// file, say) leaves the gate closed and the guard on at the next start. When it cannot be dropped, nothing
        /// is written and the human is told. Returns an empty string on success, otherwise what to tell the human.
        /// </summary>
        internal static string Save(
            string? localAppDataRoot,
            bool gateOpen,
            bool guardActive,
            bool mcpAutoStart,
            Action<string> info,
            Action<string, Exception?> error)
        {
            try
            {
                if (StartupApproval.ReadRecord(localAppDataRoot) != null && !StartupApproval.Remove(localAppDataRoot))
                {
                    error("SECURITY: " + Prefix + "the earlier approval could NOT be removed, so nothing was saved; delete %LOCALAPPDATA%\\RvtDevHarness\\" +
                          StartupApproval.RecordFileName + " by hand.", null);
                    return "Nothing was saved: the earlier approval could not be removed, so the earlier settings may still apply. Press OK to try again.";
                }

                StartupApprovalRail.RecordSettled();
                if (!HarnessStartupConfig.TryWrite(localAppDataRoot, gateOpen, guardActive, mcpAutoStart, error, out var sha256))
                {
                    return NotSaved;
                }

                // Read back through the startup loader, so OK never reports values the next start would not see.
                var saved = HarnessStartupConfig.Load(localAppDataRoot ?? string.Empty, error);
                if (!string.Equals(saved.ContentSha256, sha256, StringComparison.Ordinal) ||
                    saved.TransactionGateOpen != gateOpen || saved.SaveSyncGuardActive != guardActive || saved.McpAutoStart != mcpAutoStart)
                {
                    error(Prefix + "startup.json did not read back as it was written; nothing was approved.", null);
                    return "startup.json changed while it was being saved, so nothing was approved. Press OK to try again.";
                }

                if (!saved.RequiresApproval)
                {
                    info(Prefix + "saved (gate closed, save/sync guard on, MCP auto-start " + (mcpAutoStart ? "on" : "off") +
                         "). It applies at the NEXT Revit start; this session is unchanged.");
                    return string.Empty;
                }

                if (!StartupApproval.Store(localAppDataRoot, sha256, error))
                {
                    error(Prefix + "saved, but the approval was not stored; the gate starts closed and the guard on.", null);
                    return "Saved, but the approval could not be stored, so Revit will start with the gate closed and saving blocked. Press OK to try again.";
                }

                error("SECURITY: " + Prefix + "a human saved and approved " + StartupApproval.Describe(saved) + " (sha256 " + sha256 +
                      "). It applies at the NEXT Revit start; this session is unchanged.", null);
                return string.Empty;
            }
            catch (Exception ex)
            {
                try { error(Prefix + "unexpected failure while saving.", ex); } catch { /* ignore */ }
                return NotSaved;
            }
        }

        private static StartupSettingsForm From(HarnessStartupConfig config, string notice) =>
            new StartupSettingsForm(config.TransactionGateOpen, config.SaveSyncGuardActive, config.McpAutoStart, notice);
    }
}
