using System;
using System.IO;
using System.Text;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// The human's approval of ONE exact version of <c>startup.json</c>, stored per user in
    /// <c>%LOCALAPPDATA%\RvtDevHarness\startup.approved</c> as the lower-case SHA-256 of that file's bytes.
    /// <see cref="Apply"/> is what makes it count: a startup.json that starts the gate open or the save/sync guard
    /// lifted gets those two values only while the stored hash matches the bytes that were parsed. Any other state
    /// (no record, unreadable, malformed, a link, a different hash) means "not approved" and the two rails start at
    /// their defaults. <c>mcpAutoStart</c> raises no privilege and needs no approval.
    ///
    /// The record is written only by <see cref="Store"/>, whose one caller is <see cref="StartupApprovalPrompt"/>,
    /// whose one caller is the ribbon's <c>ApproveStartupSettingsCommand</c> (source-pinned). No protocol op, CLI
    /// verb, MCP tool or core path reaches it.
    ///
    /// NOT A BOUNDARY against a program that runs as the same Windows user and sets out to forge the record: it can
    /// write a matching hash itself. No admin-only store is used on purpose (users may have no admin rights), and
    /// encrypting the record would not help, because the same user can decrypt and re-create it. What this stops
    /// is an edit to startup.json alone taking effect without the human noticing.
    ///
    /// Revit-free (link-compiled into the unit tests). Never throws.
    /// </summary>
    internal static class StartupApproval
    {
        /// <summary>The record's file name, next to startup.json.</summary>
        internal const string RecordFileName = "startup.approved";

        /// <summary>Hex characters in a SHA-256.</summary>
        internal const int HashChars = 64;

        // A record is 64 characters; anything longer than this is not one of ours and is never read further.
        private const int MaxRecordBytes = 256;

        private const string Unreadable = "<unreadable>";

        /// <summary>
        /// The configuration OnStartup may apply. Returns <paramref name="requested"/> unchanged when it leaves
        /// both rails at their defaults or when its exact bytes are approved; otherwise a copy with the gate closed
        /// and the guard armed, plus one SECURITY line. Any failure takes the second path. Also drops a stale record
        /// (<see cref="RemoveIfStale"/>).
        /// </summary>
        internal static HarnessStartupConfig Apply(HarnessStartupConfig requested, string? localAppDataRoot, Action<string, Exception?> log)
        {
            RemoveIfStale(requested, localAppDataRoot, log);
            if (!requested.RequiresApproval || IsApproved(localAppDataRoot, requested.ContentSha256))
            {
                return requested;
            }

            SafeLog(log, "SECURITY: " + requested.Source + " asks for " + Describe(requested) +
                         " but this exact version of the file has not been approved; starting with the gate closed and the save/sync guard on. " +
                         "A human can approve it with the ribbon's Approve Startup button; it then applies at the next Revit start.");
            return requested.WithRailsAtDefaults();
        }

        /// <summary>
        /// Removes a record that is not for the file as it is now. Without this, an approval would outlive the
        /// human going back to safe settings, and putting the old text back would open the rails with no click. Checked at
        /// Revit start, at Revit shutdown and on an Approve click; between an edit and the first of those, the old
        /// approval still matches the old text.
        /// </summary>
        internal static void RemoveIfStale(HarnessStartupConfig current, string? localAppDataRoot, Action<string, Exception?> log)
        {
            // A file that is there but was not accepted (locked for a moment, malformed) says nothing about what the
            // human wants now. The record is kept: it can only ever match the exact text that was approved.
            if (ReadRecord(localAppDataRoot) == null ||
                (!current.AppliedFromFile && File.Exists(current.ConfigPath)) ||
                (current.RequiresApproval && IsApproved(localAppDataRoot, current.ContentSha256)))
            {
                return;
            }

            SafeLog(log, Remove(localAppDataRoot)
                ? "StartupApproval: removed an approval that was for a different version of startup.json."
                : "SECURITY: StartupApproval: an approval for a different version of startup.json could NOT be removed; delete %LOCALAPPDATA%\\RvtDevHarness\\" +
                  RecordFileName + " by hand.");
        }

        /// <summary>Whether the stored record is exactly <paramref name="sha256"/>. Every problem is "no".</summary>
        internal static bool IsApproved(string? localAppDataRoot, string? sha256)
        {
            return IsHash(sha256) && string.Equals(ReadRecord(localAppDataRoot), sha256, StringComparison.Ordinal);
        }

        /// <summary>
        /// Records <paramref name="sha256"/> as the approved version, replacing any earlier one. Refuses a value
        /// that is not a SHA-256 and a record path that is a link. Returns true only when the record reads back.
        /// </summary>
        internal static bool Store(string? localAppDataRoot, string? sha256, Action<string, Exception?> log)
        {
            try
            {
                if (!IsHash(sha256) || !TryRecordPath(localAppDataRoot, out var path))
                {
                    SafeLog(log, "StartupApproval: nothing was approved: the startup.json hash or the %LOCALAPPDATA% path is unusable.");
                    return false;
                }

                if (HarnessStartupConfig.IsReparsePoint(path))
                {
                    SafeLog(log, "SECURITY: StartupApproval: '" + path + "' is a symbolic link or junction; nothing was approved.");
                    return false;
                }

                File.WriteAllText(path, sha256!, new UTF8Encoding(false));
                return IsApproved(localAppDataRoot, sha256);
            }
            catch (Exception ex)
            {
                SafeLog(log, "StartupApproval: the approval could not be written; nothing was approved (" + ex.GetType().Name + ").");
                return false;
            }
        }

        /// <summary>
        /// The record's raw text for a before/after comparison: null when nothing is there, a fixed marker when
        /// something is there that cannot be read as a small plain file.
        /// </summary>
        internal static string? ReadRecord(string? localAppDataRoot)
        {
            try
            {
                if (!TryRecordPath(localAppDataRoot, out var path))
                {
                    return null;
                }

                if (HarnessStartupConfig.IsReparsePoint(path) || Directory.Exists(path))
                {
                    return Unreadable;
                }

                if (!File.Exists(path))
                {
                    return null;
                }

                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    var buffer = new byte[MaxRecordBytes + 1];
                    var total = 0;
                    int read;
                    while (total < buffer.Length && (read = stream.Read(buffer, total, buffer.Length - total)) > 0)
                    {
                        total += read;
                    }

                    return total > MaxRecordBytes ? Unreadable : Encoding.ASCII.GetString(buffer, 0, total);
                }
            }
            catch (Exception)
            {
                return Unreadable;
            }
        }

        /// <summary>Removes the record (a link itself, never its target). Returns true when nothing is left there.</summary>
        internal static bool Remove(string? localAppDataRoot)
        {
            try
            {
                if (!TryRecordPath(localAppDataRoot, out var path))
                {
                    return false;
                }

                if (File.Exists(path))
                {
                    // A read-only file cannot be deleted on Windows.
                    if (!HarnessStartupConfig.IsReparsePoint(path))
                    {
                        File.SetAttributes(path, FileAttributes.Normal);
                    }
                }

                File.Delete(path);
                return ReadRecord(localAppDataRoot) == null;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>The two rail values a file asks for, in the words the ribbon and the log use.</summary>
        internal static string Describe(HarnessStartupConfig config)
        {
            var gate = config.TransactionGateOpen;
            var saves = !config.SaveSyncGuardActive;
            return gate && saves ? "gate OPEN and Save/Sync ALLOWED"
                : gate ? "gate OPEN"
                : saves ? "Save/Sync ALLOWED"
                : "nothing that needs approval";
        }

        private static bool TryRecordPath(string? localAppDataRoot, out string path)
        {
            path = string.Empty;
            if (!HarnessStartupConfig.TryResolveConfigPath(localAppDataRoot, out var configPath, out _))
            {
                return false;
            }

            var folder = Path.GetDirectoryName(configPath);
            if (string.IsNullOrEmpty(folder))
            {
                return false;
            }

            path = Path.Combine(folder!, RecordFileName);
            return true;
        }

        private static bool IsHash(string? value)
        {
            if (value == null || value.Length != HashChars)
            {
                return false;
            }

            foreach (var c in value)
            {
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
                {
                    return false;
                }
            }

            return true;
        }

        private static void SafeLog(Action<string, Exception?> log, string message)
        {
            try { log?.Invoke(message, null); } catch { /* logging must never decide the rails */ }
        }
    }

    /// <summary>The approval record before a run, and where it was read, so the check afterwards looks at the same place.</summary>
    internal readonly struct StartupApprovalSnapshot
    {
        internal StartupApprovalSnapshot(string? root, string? record)
        {
            Root = root;
            Record = record;
        }

        internal string? Root { get; }

        internal string? Record { get; }
    }

    /// <summary>
    /// The bracket that keeps a harness run from approving startup.json for itself: <see cref="Capture"/> before
    /// hot-loaded or Python code runs, <see cref="RemoveIfChanged"/> after it. A record that a run created or
    /// changed is deleted (never put back: deleting fails closed, and the human can click again) and logged
    /// SECURITY. If the delete fails, for example because the run left the file open, it is retried after every
    /// later run and at shutdown. A record that a run deleted already fails closed; it is only logged.
    ///
    /// Bracketed: every work item (run, query, eval, preview, Python, reload-core), the ribbon Re-run and the
    /// Accept replay. Not bracketed: the core's own event sinks, autoload and shutdown, because the core is inside
    /// the trust boundary (design §19.4).
    ///
    /// An approval click cannot land inside the bracket in the same Revit (both use the UI thread). One made in a
    /// SECOND Revit during a run is indistinguishable from the run's own write and is deleted too; the human clicks
    /// again.
    ///
    /// RESIDUAL RISK, same family as <see cref="RailSnapshot"/>: code that writes the record after the check (a
    /// thread, an event handler, a process it started), that kills Revit before the check, that uses NonPublic
    /// reflection on these classes, or that rewrites the ribbon button's caption through the public ribbon API is
    /// not caught. Revit-free. Never throws.
    /// </summary>
    internal static class StartupApprovalRail
    {
        /// <summary>Where the record lives; replaced only by the unit tests.</summary>
        internal static Func<string?> RootSource = DefaultRoot;

        /// <summary>SECURITY lines; replaced only by the unit tests.</summary>
        internal static Action<string> ErrorLog = DefaultErrorLog;

        /// <summary>Called after a change was handled, so the ribbon stops reading "approved". Set by ShimApp.</summary>
        internal static Action? Changed;

        // A run's record could not be deleted yet. Cleared when it is gone or a human click replaced it.
        private static bool _removalOwed;

        internal static StartupApprovalSnapshot Capture()
        {
            var root = SafeRoot();
            return new StartupApprovalSnapshot(root, StartupApproval.ReadRecord(root));
        }

        internal static bool RemoveIfChanged(StartupApprovalSnapshot before, string label)
        {
            try
            {
                var after = StartupApproval.ReadRecord(before.Root);
                if (string.Equals(before.Record, after, StringComparison.Ordinal))
                {
                    RetryOwedRemoval(before.Root);
                    return false;
                }

                string outcome;
                if (after == null)
                {
                    outcome = "deleted the startup.json approval; the file is no longer approved.";
                }
                else if (StartupApproval.Remove(before.Root))
                {
                    _removalOwed = false;
                    outcome = "wrote the startup.json approval; the approval was REMOVED and a human must approve the file again.";
                }
                else
                {
                    _removalOwed = true;
                    outcome = "wrote the startup.json approval and it could NOT be removed yet; it is retried after each run and when Revit closes. " +
                              "If no later line says it was removed, delete %LOCALAPPDATA%\\RvtDevHarness\\" +
                              StartupApproval.RecordFileName + " by hand before the next Revit start.";
                }

                SafeError("SECURITY: hot-loaded '" + label + "' " + outcome);
                try { Changed?.Invoke(); } catch { /* cosmetic */ }
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// Revit is closing and no more runs can arrive: retries an owed delete, then drops an approval that is not
        /// for the file as it is now, so putting old text back after this session cannot revive it.
        /// </summary>
        internal static void OnShutdown(Action<string, Exception?> log)
        {
            try
            {
                var root = SafeRoot();
                RetryOwedRemoval(root);
                if (StartupApproval.ReadRecord(root) != null)
                {
                    StartupApproval.RemoveIfStale(HarnessStartupConfig.Load(root ?? string.Empty, log), root, log);
                }
            }
            catch (Exception)
            {
                // A stale record is dropped at the next start instead.
            }
        }

        /// <summary>A run-written record is still on disk: it must not count as the human's approval.</summary>
        internal static bool RemovalOwed => _removalOwed;

        /// <summary>A human click just wrote the record, so there is no run-written one left to delete.</summary>
        internal static void HumanApproved() => _removalOwed = false;

        internal static void ResetForTests()
        {
            RootSource = DefaultRoot;
            ErrorLog = DefaultErrorLog;
            Changed = null;
            _removalOwed = false;
        }

        private static void RetryOwedRemoval(string? root)
        {
            if (!_removalOwed || !StartupApproval.Remove(root))
            {
                return;
            }

            _removalOwed = false;
            SafeError("SECURITY: the startup.json approval written by an earlier run was REMOVED on retry.");
            try { Changed?.Invoke(); } catch { /* cosmetic */ }
        }

        private static void SafeError(string message)
        {
            try { ErrorLog(message); } catch { /* ignore */ }
        }

        private static string? DefaultRoot() => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        private static void DefaultErrorLog(string message) => ShimLog.Error(message);

        private static string? SafeRoot()
        {
            try { return RootSource(); } catch { return null; }
        }
    }
}
