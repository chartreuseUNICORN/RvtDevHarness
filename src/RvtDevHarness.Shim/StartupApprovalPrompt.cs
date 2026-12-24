using System;

namespace RvtDevHarness.Shim
{
    /// <summary>What the ribbon's "Approve Startup" button currently shows.</summary>
    internal enum StartupApprovalStatus
    {
        /// <summary>startup.json is missing, ignored, or leaves both rails at their defaults.</summary>
        NothingToApprove,

        /// <summary>The shown version asks for a permissive rail and is not approved.</summary>
        Needed,

        /// <summary>The shown version is approved.</summary>
        Approved,
    }

    /// <summary>
    /// The body of the "Approve Startup" button. The rule it enforces: a click approves only the version of
    /// startup.json whose values the button was ALREADY showing. If the file differs from what was shown (the usual
    /// case right after an edit), the click only shows the new values, and a second click approves them. A second
    /// click within <see cref="MinShownMs"/> is ignored, so a double-click cannot approve values nobody read. "Shown"
    /// means the ribbon really painted them (<see cref="MarkPainted"/>): a failed repaint approves nothing.
    ///
    /// It never changes the running session: it writes the approval record and nothing else. The caller checks
    /// <c>HumanCommandContext</c> first. Used on the Revit UI thread only. Revit-free. Never throws.
    /// </summary>
    internal static class StartupApprovalPrompt
    {
        internal const uint MinShownMs = 1500;

        /// <summary>Test seam, same pattern as <c>HumanCommandContext.TickSource</c>.</summary>
        internal static Func<uint> TickSource = () => unchecked((uint)Environment.TickCount);

        private static string _shownHash = string.Empty;
        private static string _paintedHash = string.Empty;
        private static uint _paintedAt;

        internal static StartupApprovalStatus Status { get; private set; }

        /// <summary>The shown version's values, for the button; empty when there is nothing to approve.</summary>
        internal static string ShownValues { get; private set; } = string.Empty;

        /// <summary>Shows <paramref name="requested"/> (what the file asks for, before approval was applied).</summary>
        internal static void Show(HarnessStartupConfig requested, string? localAppDataRoot)
        {
            if (!requested.RequiresApproval)
            {
                _shownHash = string.Empty;
                ShownValues = string.Empty;
                Status = StartupApprovalStatus.NothingToApprove;
                return;
            }

            _shownHash = requested.ContentSha256;
            ShownValues = StartupApproval.Describe(requested);
            Status = StartupApproval.IsApproved(localAppDataRoot, _shownHash)
                ? StartupApprovalStatus.Approved
                : StartupApprovalStatus.Needed;
        }

        /// <summary>The button now displays <see cref="ShownValues"/>. Called by <c>RibbonState</c> after the caption was set.</summary>
        internal static void MarkPainted()
        {
            if (!string.Equals(_paintedHash, _shownHash, StringComparison.Ordinal))
            {
                _paintedHash = _shownHash;
                _paintedAt = TickSource();
            }
        }

        /// <summary>One click. Returns true only when this click approved the shown version.</summary>
        internal static bool Click(string? localAppDataRoot, Action<string> info, Action<string, Exception?> error)
        {
            try
            {
                var current = HarnessStartupConfig.Load(localAppDataRoot ?? string.Empty, error);
                if (!current.RequiresApproval || !string.Equals(current.ContentSha256, _shownHash, StringComparison.Ordinal))
                {
                    StartupApproval.RemoveIfStale(current, localAppDataRoot, error);
                    Show(current, localAppDataRoot);
                    info(Status == StartupApprovalStatus.NothingToApprove
                        ? "Approve Startup: startup.json asks for nothing that needs approval."
                        : "Approve Startup: startup.json changed since its values were shown; now showing " + ShownValues +
                          " (" + Status + "). Nothing was approved by this click.");
                    return false;
                }

                if (StartupApproval.IsApproved(localAppDataRoot, _shownHash) && !StartupApprovalRail.RemovalOwed)
                {
                    Status = StartupApprovalStatus.Approved;
                    info("Approve Startup: " + ShownValues + " is already approved.");
                    return false;
                }

                Status = StartupApprovalStatus.Needed;
                if (!string.Equals(_paintedHash, _shownHash, StringComparison.Ordinal))
                {
                    error("Approve Startup: nothing was approved because the button has not displayed the current values.", null);
                    return false;
                }

                if (unchecked(TickSource() - _paintedAt) < MinShownMs)
                {
                    info("Approve Startup: ignored a click made too soon after the values were shown.");
                    return false;
                }

                if (!StartupApproval.Store(localAppDataRoot, _shownHash, error))
                {
                    error("Approve Startup: the approval was not stored; startup.json is still not approved.", null);
                    return false;
                }

                StartupApprovalRail.HumanApproved();
                Status = StartupApprovalStatus.Approved;
                error("SECURITY: a ribbon click approved startup.json (" + ShownValues + ", sha256 " + _shownHash +
                      "). It applies at the NEXT Revit start; this session is unchanged.", null);
                return true;
            }
            catch (Exception ex)
            {
                try { error("Approve Startup: unexpected failure; check whether startup.json is approved.", ex); } catch { /* ignore */ }
                return false;
            }
        }

        /// <summary>The approval record was removed under us: stop reading "approved". Approves nothing.</summary>
        internal static void MarkNotApproved()
        {
            if (Status == StartupApprovalStatus.Approved)
            {
                Status = StartupApprovalStatus.Needed;
            }
        }

        internal static void ResetForTests()
        {
            TickSource = () => unchecked((uint)Environment.TickCount);
            _shownHash = string.Empty;
            _paintedHash = string.Empty;
            _paintedAt = 0;
            ShownValues = string.Empty;
            Status = StartupApprovalStatus.NothingToApprove;
        }
    }
}
