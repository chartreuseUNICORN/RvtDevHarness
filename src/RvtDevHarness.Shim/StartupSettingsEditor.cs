using System;
using System.Diagnostics;
using System.IO;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// The body of the ribbon's "Startup Settings" button (<c>EditStartupSettingsCommand</c>): resolve
    /// <c>%LOCALAPPDATA%\RvtDevHarness\startup.json</c> with the same rule the startup loader uses, create it with
    /// the defaults when it is missing (never overwriting), and open it in the System32 Notepad without waiting.
    ///
    /// SECURITY: this only lets the human EDIT a file they can already edit. It never reads or applies the file
    /// and never touches the gate, the save/sync guard, the startup seal or the MCP server, so a click changes
    /// nothing in the running session; an edit takes effect at the NEXT Revit start, through the fail-closed
    /// loader. Pinned by source tests (no rail, seal, opener or launcher names here or in the command).
    ///
    /// Revit-free (link-compiled into the unit tests); the process start is injected. Never throws.
    /// </summary>
    internal static class StartupSettingsEditor
    {
        /// <summary>The editor's file name; always resolved under <see cref="Environment.SystemDirectory"/>.</summary>
        internal const string NotepadFileName = "notepad.exe";

        private const string Prefix = "EditStartupSettings: ";

        /// <summary>
        /// Runs the whole click. <paramref name="info"/> gets the normal-outcome lines, <paramref name="error"/>
        /// every refusal or failure. Returns true only when Notepad was started.
        /// </summary>
        internal static bool Open(
            string? localAppDataRoot,
            string? systemDirectory,
            Func<ProcessStartInfo, bool> start,
            Action<string> info,
            Action<string, Exception?> error)
        {
            try
            {
                if (!HarnessStartupConfig.TryResolveConfigPath(localAppDataRoot, out var configPath, out var problem))
                {
                    SafeError(error, Prefix + problem + ", so " + HarnessStartupConfig.ConfigFileName +
                                     " was neither created nor opened.", null);
                    return false;
                }

                switch (HarnessStartupConfig.TryCreateDefaultFile(configPath, (line, ex) => SafeError(error, line, ex)))
                {
                    case HarnessStartupConfig.DefaultFileOutcome.Created:
                        SafeInfo(info, Prefix + "created '" + configPath + "' with the defaults (gate closed, save/sync guard on, MCP off).");
                        break;
                    case HarnessStartupConfig.DefaultFileOutcome.AlreadyExists:
                        SafeInfo(info, Prefix + "'" + configPath + "' already exists; opening it unchanged.");
                        break;
                    default:
                        SafeError(error, Prefix + "Notepad was not started because '" + configPath + "' could not be created (see the line above).", null);
                        return false;
                }

                if (!TryBuildStartInfo(systemDirectory, configPath, out var startInfo, out var refusal))
                {
                    SafeError(error, Prefix + refusal, null);
                    return false;
                }

                if (start == null || !start(startInfo!))
                {
                    SafeError(error, Prefix + "Notepad did not start for '" + configPath + "'.", null);
                    return false;
                }

                SafeInfo(info, Prefix + "opened '" + configPath + "' in Notepad (not waited for). Edits apply at the NEXT Revit " +
                               "start only; the current gate, save/sync guard and MCP server are unchanged.");
                return true;
            }
            catch (Exception ex)
            {
                SafeError(error, Prefix + "unexpected failure; Notepad may not have started.", ex);
                return false;
            }
        }

        /// <summary>
        /// The Notepad start info: the absolute <c>&lt;systemDirectory&gt;\notepad.exe</c> (never a PATH or
        /// App-Paths lookup), no shell, the config path as ONE quoted argument. Refused (false, with
        /// <paramref name="refusal"/>) when the system directory is empty or relative, the Notepad binary is
        /// missing, or the path could not be quoted safely (empty, relative, a <c>"</c>, a control character, or a
        /// trailing backslash that would escape the closing quote). Never throws.
        /// </summary>
        internal static bool TryBuildStartInfo(string? systemDirectory, string? configPath, out ProcessStartInfo? startInfo, out string refusal)
        {
            startInfo = null;
            refusal = string.Empty;
            try
            {
                var dir = systemDirectory ?? string.Empty;
                if (dir.Trim().Length == 0 || !Path.IsPathRooted(dir))
                {
                    refusal = "the Windows system directory is empty or not an absolute path; Notepad was not started.";
                    return false;
                }

                var path = configPath ?? string.Empty;
                if (path.Trim().Length == 0 || !Path.IsPathRooted(path) || path.EndsWith("\\", StringComparison.Ordinal) || HasUnquotableChar(path))
                {
                    refusal = "the " + HarnessStartupConfig.ConfigFileName +
                              " path is empty, relative, ends in a backslash, or contains a quote or control character; Notepad was not started.";
                    return false;
                }

                var notepad = Path.Combine(dir, NotepadFileName);
                if (!File.Exists(notepad))
                {
                    refusal = "'" + notepad + "' does not exist; Notepad was not started.";
                    return false;
                }

                startInfo = new ProcessStartInfo
                {
                    FileName = notepad,
                    Arguments = "\"" + path + "\"",
                    UseShellExecute = false,
                };
                return true;
            }
            catch (Exception ex)
            {
                startInfo = null;
                refusal = "could not build the Notepad start info (" + ex.GetType().Name + "); Notepad was not started.";
                return false;
            }
        }

        /// <summary>The real starter: starts the process and returns at once (never waits, never kills it).</summary>
        internal static bool StartAndForget(ProcessStartInfo startInfo)
        {
            using (var process = Process.Start(startInfo))
            {
                return process != null;
            }
        }

        private static bool HasUnquotableChar(string path)
        {
            foreach (var c in path)
            {
                if (c == '"' || char.IsControl(c))
                {
                    return true;
                }
            }

            return false;
        }

        private static void SafeInfo(Action<string> info, string line)
        {
            try { info?.Invoke(line); } catch { /* logging must never fail the click */ }
        }

        private static void SafeError(Action<string, Exception?> error, string line, Exception? ex)
        {
            try { error?.Invoke(line, ex); } catch { /* logging must never fail the click */ }
        }
    }
}
