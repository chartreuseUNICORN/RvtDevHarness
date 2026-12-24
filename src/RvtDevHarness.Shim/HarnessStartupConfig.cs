using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// The per-machine START state of the transaction gate, the save/sync guard and the MCP server, read ONCE
    /// at Revit start (in <c>ShimApp.OnStartup</c>) from the human's hand-edited
    /// <c>%LOCALAPPDATA%\RvtDevHarness\startup.json</c>:
    /// <code>{ "transactionGateOpen": false, "saveSyncGuardActive": true, "mcpAutoStart": false }</code>
    /// Every key is optional and those values are the defaults; a missing file means exactly the defaults.
    ///
    /// SECURITY: this file can start a session more permissive than the default, so it is read FAIL-CLOSED and
    /// all-or-nothing. If the file is a reparse point (symbolic link or junction), unreadable, too large, not valid
    /// JSON, not a JSON object, repeats ANY known key, or ANY known key has a value other than the JSON literal
    /// <c>true</c>/<c>false</c>, the WHOLE file is ignored (gate closed,
    /// guard on, MCP off) and one ERROR line names the path. An unknown key gets a WARN line and is ignored, so
    /// a typo can only ever mean "defaults". No protocol op, CLI verb or MCP tool reads or writes this file; it
    /// is not a boundary against a process that can already write files as the Windows user (that process could
    /// equally edit <c>mcp.json</c>), which is why every non-default value is logged (see
    /// <see cref="DescribeNonDefault"/>) and shown on the ribbon.
    ///
    /// The two rail values also need the human's approval of the exact file (<see cref="StartupApproval"/>);
    /// <see cref="Load"/> only reports what the file asks for.
    ///
    /// This type only DECIDES. Applying the decision is <c>ShimApp.OnStartup</c>'s job, through the one-shot,
    /// sealed <c>TransactionGate.OpenAtStartup</c> / <c>SaveSyncGuard.AllowAtStartup</c>.
    ///
    /// Revit-free (link-compiled into the unit tests). Never throws.
    /// </summary>
    internal sealed class HarnessStartupConfig
    {
        /// <summary>Folder name under <c>%LOCALAPPDATA%</c> shared by every harness artefact.</summary>
        private const string RootFolderName = "RvtDevHarness";

        /// <summary>Name of the optional per-machine startup settings file.</summary>
        internal const string ConfigFileName = "startup.json";

        /// <summary>What <see cref="Source"/> reads when no file was applied.</summary>
        internal const string DefaultsSource = "defaults";

        /// <summary>Key: whether the transaction gate starts open. Default false.</summary>
        internal const string TransactionGateOpenKey = "transactionGateOpen";

        /// <summary>Key: whether the save/sync guard starts armed. Default true.</summary>
        internal const string SaveSyncGuardActiveKey = "saveSyncGuardActive";

        /// <summary>Key: whether the MCP server is started once Revit has initialized. Default false.</summary>
        internal const string McpAutoStartKey = "mcpAutoStart";

        /// <summary>
        /// A hand-edited three-key file is a few dozen bytes. Anything larger than this is refused whole rather
        /// than read at Revit start.
        /// </summary>
        internal const long MaxFileBytes = 64 * 1024;

        /// <summary>At most this many unknown-key WARN lines; the rest are counted in one more line.</summary>
        internal const int MaxUnknownKeyLines = 10;

        /// <summary>Longest unknown key name quoted in a log line.</summary>
        internal const int MaxQuotedKeyChars = 64;

        private const string DefaultsTail = "the WHOLE file is ignored; using defaults (gate closed, save/sync guard on, MCP off).";

        private HarnessStartupConfig(string configPath, bool appliedFromFile, bool transactionGateOpen, bool saveSyncGuardActive, bool mcpAutoStart, string contentSha256 = "")
        {
            ConfigPath = configPath ?? string.Empty;
            AppliedFromFile = appliedFromFile;
            TransactionGateOpen = transactionGateOpen;
            SaveSyncGuardActive = saveSyncGuardActive;
            McpAutoStart = mcpAutoStart;
            ContentSha256 = contentSha256;
        }

        /// <summary>Whether the gate starts open. False unless an accepted file said <c>true</c>.</summary>
        internal bool TransactionGateOpen { get; }

        /// <summary>Whether the save/sync guard starts armed. True unless an accepted file said <c>false</c>.</summary>
        internal bool SaveSyncGuardActive { get; }

        /// <summary>Whether the MCP server is started once Revit has initialized. False unless an accepted file said <c>true</c>.</summary>
        internal bool McpAutoStart { get; }

        /// <summary>The startup.json path this instance was resolved against (whether or not it existed); empty when <c>%LOCALAPPDATA%</c> was unusable.</summary>
        internal string ConfigPath { get; }

        /// <summary>True only when the file existed, was read, and was accepted (even if every value in it is a default).</summary>
        internal bool AppliedFromFile { get; }

        /// <summary>Lower-case hex SHA-256 of the exact bytes that were parsed; empty when no file was accepted.</summary>
        internal string ContentSha256 { get; }

        /// <summary>True when a rail would start more permissive than its default, which needs <see cref="StartupApproval"/>.</summary>
        internal bool RequiresApproval => TransactionGateOpen || !SaveSyncGuardActive;

        /// <summary>This configuration with the gate closed and the guard armed; everything else is kept.</summary>
        internal HarnessStartupConfig WithRailsAtDefaults() =>
            new HarnessStartupConfig(ConfigPath, AppliedFromFile, transactionGateOpen: false, saveSyncGuardActive: true, McpAutoStart, ContentSha256);

        /// <summary>True when all three values are the defaults.</summary>
        internal bool IsDefault => !TransactionGateOpen && SaveSyncGuardActive && !McpAutoStart;

        /// <summary><see cref="DefaultsSource"/> when no file was applied, otherwise the file's path. Used in log lines.</summary>
        internal string Source => AppliedFromFile ? ConfigPath : DefaultsSource;

        /// <summary>The defaults (gate closed, guard on, MCP off), not applied from any file.</summary>
        internal static HarnessStartupConfig Defaults(string configPath) =>
            new HarnessStartupConfig(configPath, appliedFromFile: false, transactionGateOpen: false, saveSyncGuardActive: true, mcpAutoStart: false);

        /// <summary>
        /// Reads <c>&lt;localAppDataRoot&gt;\RvtDevHarness\startup.json</c> under the all-or-nothing rule in the
        /// class summary. A missing file is silent and yields the defaults. Every problem is reported through
        /// <paramref name="log"/> (all lines it receives are ERROR or WARN level; WARN lines start with
        /// <c>WARN:</c>). Never throws.
        /// </summary>
        internal static HarnessStartupConfig Load(string localAppDataRoot, Action<string, Exception?> log)
        {
            if (!TryResolveConfigPath(localAppDataRoot, out var configPath, out var problem))
            {
                SafeLog(log, "HarnessStartupConfig: " + problem + ", so " + ConfigFileName +
                             " was not read; using defaults (gate closed, save/sync guard on, MCP off).");
                return Defaults(string.Empty);
            }

            try
            {
                return LoadFrom(configPath, log);
            }
            catch (Exception ex)
            {
                SafeLog(log, "HarnessStartupConfig: unexpected failure reading '" + configPath + "' (" + Describe(ex) + "); " + DefaultsTail);
                return Defaults(configPath);
            }
        }

        /// <summary>
        /// The ONE rule that turns a <c>%LOCALAPPDATA%</c> value into the startup.json path, shared by
        /// <see cref="Load"/> and the ribbon's "Startup Settings" editor so both always mean the same file. Never
        /// resolves against the current directory: an empty, whitespace or relative root is refused (false), so a
        /// file in whatever folder Revit was started from can neither decide the rails nor be created/opened.
        /// <paramref name="problem"/> is a short log fragment on refusal, empty on success. Never throws.
        /// </summary>
        internal static bool TryResolveConfigPath(string? localAppDataRoot, out string configPath, out string problem)
        {
            configPath = string.Empty;
            problem = string.Empty;
            try
            {
                var root = localAppDataRoot ?? string.Empty;
                if (root.Trim().Length == 0 || !Path.IsPathRooted(root))
                {
                    problem = "%LOCALAPPDATA% is empty or not an absolute path";
                    return false;
                }

                configPath = Path.Combine(root, RootFolderName, ConfigFileName);
                return true;
            }
            catch (Exception ex)
            {
                configPath = string.Empty;
                problem = "could not build the " + ConfigFileName + " path (" + Describe(ex) + ")";
                return false;
            }
        }

        /// <summary>
        /// The exact text the ribbon's "Startup Settings" button writes when startup.json does not exist yet:
        /// every key, set to its default, pretty-printed. It parses back through <see cref="Load"/> to exactly
        /// <see cref="Defaults"/> (pinned by a unit test), so creating it never changes what the next start does.
        /// </summary>
        internal const string DefaultFileText =
            "{\r\n" +
            "  \"" + TransactionGateOpenKey + "\": false,\r\n" +
            "  \"" + SaveSyncGuardActiveKey + "\": true,\r\n" +
            "  \"" + McpAutoStartKey + "\": false\r\n" +
            "}\r\n";

        /// <summary>What <see cref="TryCreateDefaultFile"/> did.</summary>
        internal enum DefaultFileOutcome
        {
            /// <summary>The file did not exist and was created with <see cref="DefaultFileText"/>.</summary>
            Created,

            /// <summary>The file already existed (or appeared first in a race); its content was not touched.</summary>
            AlreadyExists,

            /// <summary>Nothing usable is at the path (refused path, a reparse point, a directory, or an I/O failure); logged.</summary>
            Failed,
        }

        /// <summary>
        /// Creates <paramref name="configPath"/> (and its folder) with <see cref="DefaultFileText"/> ONLY when no
        /// file is there. The write uses <see cref="FileMode.CreateNew"/>, so it can never overwrite or truncate an
        /// existing file, even one that appears between the existence check and the create (that lost race is
        /// <see cref="DefaultFileOutcome.AlreadyExists"/>). It never reads or applies the file. Every failure is
        /// one line through <paramref name="log"/> (ERROR level). Never throws.
        /// </summary>
        internal static DefaultFileOutcome TryCreateDefaultFile(string? configPath, Action<string, Exception?> log)
        {
            var path = configPath ?? string.Empty;
            try
            {
                if (path.Trim().Length == 0 || !Path.IsPathRooted(path))
                {
                    SafeLog(log, "HarnessStartupConfig: refusing to create " + ConfigFileName + " at a path that is empty or not absolute.");
                    return DefaultFileOutcome.Failed;
                }

                if (IsReparsePoint(path))
                {
                    SafeLog(log, "HarnessStartupConfig: '" + path + "' is a reparse point (symbolic link or junction), not a plain file; nothing was created.");
                    return DefaultFileOutcome.Failed;
                }

                if (Directory.Exists(path))
                {
                    SafeLog(log, "HarnessStartupConfig: '" + path + "' is a directory, not a file; nothing was created.");
                    return DefaultFileOutcome.Failed;
                }

                if (File.Exists(path))
                {
                    return DefaultFileOutcome.AlreadyExists;
                }

                var folder = Path.GetDirectoryName(path);
                if (string.IsNullOrEmpty(folder))
                {
                    SafeLog(log, "HarnessStartupConfig: '" + path + "' has no parent folder; nothing was created.");
                    return DefaultFileOutcome.Failed;
                }

                Directory.CreateDirectory(folder);

                FileStream stream;
                try
                {
                    stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                }
                catch (IOException) when (File.Exists(path))
                {
                    // Someone created it first. Their content stands.
                    return DefaultFileOutcome.AlreadyExists;
                }

                using (stream)
                {
                    var bytes = new UTF8Encoding(false).GetBytes(DefaultFileText);
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush();
                }

                return DefaultFileOutcome.Created;
            }
            catch (Exception ex)
            {
                SafeLog(log, "HarnessStartupConfig: could not create '" + path + "' (" + Describe(ex) +
                             "). A partly written file, if one was left, is not valid JSON and so still means defaults.");
                return DefaultFileOutcome.Failed;
            }
        }

        private static HarnessStartupConfig LoadFrom(string configPath, Action<string, Exception?> log)
        {
            // Checked first, on the link itself (not followed): a symbolic link or junction at the path (even a
            // dangling one) is refused whole, so the file the human sees in the folder is the file that is read.
            if (IsReparsePoint(configPath))
            {
                SafeLog(log, "HarnessStartupConfig: '" + configPath + "' is a reparse point (symbolic link or junction), not a plain file; " + DefaultsTail);
                return Defaults(configPath);
            }

            if (!File.Exists(configPath))
            {
                // File.Exists is false for a directory (and for a path it cannot access): only a truly absent
                // path is the silent "no file" case.
                if (Directory.Exists(configPath))
                {
                    SafeLog(log, "HarnessStartupConfig: '" + configPath + "' is a directory, not a readable file; " + DefaultsTail);
                }

                return Defaults(configPath);
            }

            string? text;
            string contentSha256;
            try
            {
                text = ReadBounded(configPath, out contentSha256);
            }
            catch (Exception ex)
            {
                SafeLog(log, "HarnessStartupConfig: could not read '" + configPath + "' (" + Describe(ex) + "); " + DefaultsTail);
                return Defaults(configPath);
            }

            if (text == null)
            {
                SafeLog(log, "HarnessStartupConfig: '" + configPath + "' is larger than the " +
                             MaxFileBytes.ToString(CultureInfo.InvariantCulture) + "-byte limit; " + DefaultsTail);
                return Defaults(configPath);
            }

            object? parsed;
            try
            {
                parsed = JsonCodec.Parse(text);
            }
            catch (Exception ex)
            {
                SafeLog(log, "HarnessStartupConfig: '" + configPath + "' is not valid JSON (" + Describe(ex) + "); " + DefaultsTail);
                return Defaults(configPath);
            }

            if (!(parsed is Dictionary<string, object?> raw))
            {
                SafeLog(log, "HarnessStartupConfig: '" + configPath + "' is not a JSON object; " + DefaultsTail);
                return Defaults(configPath);
            }

            // JsonCodec keeps the LAST value of a repeated key, so "a":"bad","a":true would otherwise pass the
            // boolean check below. Any known key that appears more than once (in any spelling JsonCodec decodes to
            // that key, e.g. with \u escapes) ignores the whole file.
            if (!TryFindDuplicateKnownKeys(text, raw, out var duplicates))
            {
                SafeLog(log, "HarnessStartupConfig: '" + configPath + "' could not be checked for duplicate keys; " + DefaultsTail);
                return Defaults(configPath);
            }

            if (duplicates.Count > 0)
            {
                SafeLog(log, "HarnessStartupConfig: '" + configPath + "': " + string.Join(", ", duplicates) +
                             (duplicates.Count == 1 ? " appears" : " appear") + " more than once; " + DefaultsTail);
                return Defaults(configPath);
            }

            // All-or-nothing: every known key that is present must be a JSON boolean, or nothing is applied.
            var badKeys = new List<string>();
            var gateOpen = ReadBool(raw, TransactionGateOpenKey, false, badKeys);
            var guardActive = ReadBool(raw, SaveSyncGuardActiveKey, true, badKeys);
            var mcpAutoStart = ReadBool(raw, McpAutoStartKey, false, badKeys);

            if (badKeys.Count > 0)
            {
                SafeLog(log, "HarnessStartupConfig: '" + configPath + "': " + string.Join(", ", badKeys) +
                             (badKeys.Count == 1 ? " is" : " are") + " not the JSON literal true or false; " + DefaultsTail);
                return Defaults(configPath);
            }

            var unknown = 0;
            foreach (var key in raw.Keys)
            {
                if (IsKnownKey(key))
                {
                    continue;
                }

                unknown++;
                if (unknown <= MaxUnknownKeyLines)
                {
                    SafeLog(log, "WARN: HarnessStartupConfig: unknown key '" + QuoteKey(key) + "' in '" + configPath +
                                 "' ignored (known keys: " + TransactionGateOpenKey + ", " + SaveSyncGuardActiveKey + ", " + McpAutoStartKey + ").");
                }
            }

            if (unknown > MaxUnknownKeyLines)
            {
                SafeLog(log, "WARN: HarnessStartupConfig: " + (unknown - MaxUnknownKeyLines).ToString(CultureInfo.InvariantCulture) +
                             " more unknown keys in '" + configPath + "' ignored.");
            }

            return new HarnessStartupConfig(configPath, true, gateOpen, guardActive, mcpAutoStart, contentSha256);
        }

        /// <summary>
        /// Reads at most <see cref="MaxFileBytes"/> bytes from one open handle (so a file that grows between a size
        /// check and the read cannot get past the limit) and decodes them as UTF-8, dropping a byte-order mark.
        /// <paramref name="contentSha256"/> is the hash of those same bytes, so an approval can never be compared with
        /// a different read of the file. Returns null when the file is larger than the limit. Throws on an I/O failure (the caller logs it).
        /// </summary>
        private static string? ReadBounded(string path, out string contentSha256)
        {
            contentSha256 = string.Empty;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (stream.CanSeek && stream.Length > MaxFileBytes)
                {
                    return null;
                }

                var buffer = new byte[MaxFileBytes + 1];
                var total = 0;
                int read;
                while (total < buffer.Length && (read = stream.Read(buffer, total, buffer.Length - total)) > 0)
                {
                    total += read;
                }

                if (total > MaxFileBytes)
                {
                    return null;
                }

                using (var sha = SHA256.Create())
                {
                    contentSha256 = BitConverter.ToString(sha.ComputeHash(buffer, 0, total)).Replace("-", string.Empty).ToLowerInvariant();
                }

                using (var reader = new StreamReader(new MemoryStream(buffer, 0, total, writable: false), new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true))
                {
                    // StreamReader drops a leading BOM; the TrimStart also drops one that reached the text anyway
                    // (for example a BOM written twice).
                    return reader.ReadToEnd().TrimStart('\uFEFF');
                }
            }
        }

        /// <summary>
        /// The SECURITY / WARN lines that announce every non-default value, one per key, in a fixed order (gate,
        /// guard, MCP). Empty when <see cref="IsDefault"/>. Pure: the caller logs them (at ERROR level).
        /// </summary>
        internal IReadOnlyList<string> DescribeNonDefault()
        {
            var lines = new List<string>();
            var source = Source;

            if (TransactionGateOpen)
            {
                lines.Add("SECURITY: " + source + " sets " + TransactionGateOpenKey +
                          "=true: the transaction gate starts OPEN with no ribbon click; a ribbon click still closes it.");
            }

            if (!SaveSyncGuardActive)
            {
                lines.Add("SECURITY: " + source + " sets " + SaveSyncGuardActiveKey +
                          "=false: the save/sync guard starts LIFTED with no ribbon click (Save/SaveAs/SynchronizeWithCentral are not blocked); a ribbon click re-arms it.");
            }

            if (McpAutoStart)
            {
                lines.Add("WARN: " + source + " sets " + McpAutoStartKey +
                          "=true: the MCP server will be started once Revit has initialized, with no ribbon click.");
            }

            return lines;
        }

        /// <summary>
        /// True when something exists at <paramref name="path"/> and it is a reparse point. The attributes are read
        /// from the entry itself (a link is not followed, so a dangling link counts). False when nothing is there.
        /// Any other failure throws, and every caller treats a throw as "refuse".
        /// </summary>
        internal static bool IsReparsePoint(string path)
        {
            try
            {
                return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
            }
            catch (FileNotFoundException)
            {
                return false;
            }
            catch (DirectoryNotFoundException)
            {
                return false;
            }
        }

        /// <summary>
        /// Lists every known key that appears more than once among the top-level object's keys of
        /// <paramref name="text"/> (already accepted by <c>JsonCodec.Parse</c> as the object <paramref name="raw"/>).
        /// Each key token is decoded by <c>JsonCodec.Parse</c> itself, so an escaped spelling such as
        /// <c>"transactionGate\u004fpen"</c> counts as the key it decodes to, exactly as the parser saw it. Returns
        /// false (the caller ignores the file) when the scan does not agree with the parsed object: the text is not
        /// one top-level object, a key token does not decode to a string, or the distinct key set differs from
        /// <paramref name="raw"/>'s. Never throws.
        /// </summary>
        internal static bool TryFindDuplicateKnownKeys(string text, Dictionary<string, object?> raw, out List<string> duplicates)
        {
            duplicates = new List<string>();
            try
            {
                var keys = new List<string>();
                if (!TryScanTopLevelKeys(text, keys))
                {
                    return false;
                }

                var counts = new Dictionary<string, int>(raw.Comparer);
                foreach (var key in keys)
                {
                    counts[key] = counts.TryGetValue(key, out var n) ? n + 1 : 1;
                }

                if (counts.Count != raw.Count)
                {
                    return false;
                }

                foreach (var known in new[] { TransactionGateOpenKey, SaveSyncGuardActiveKey, McpAutoStartKey })
                {
                    if (counts.TryGetValue(known, out var n) && n > 1)
                    {
                        duplicates.Add("'" + known + "'");
                    }
                }

                return true;
            }
            catch
            {
                duplicates = new List<string>();
                return false;
            }
        }

        // A minimal walk over well-formed JSON (JsonCodec has already accepted the text): collects the top-level
        // object's key tokens, decoding each one with JsonCodec, and skips every value without interpreting it.
        // String-aware throughout, so a key name inside a string value is never taken for a key. Iterative (no
        // recursion), so nesting depth cannot overflow the stack.
        private static bool TryScanTopLevelKeys(string s, List<string> keys)
        {
            var i = 0;
            SkipJsonWhitespace(s, ref i);
            if (i >= s.Length || s[i] != '{')
            {
                return false;
            }

            i++;
            SkipJsonWhitespace(s, ref i);
            if (i < s.Length && s[i] == '}')
            {
                i++;
                SkipJsonWhitespace(s, ref i);
                return i == s.Length;
            }

            while (true)
            {
                SkipJsonWhitespace(s, ref i);
                if (i >= s.Length || s[i] != '"')
                {
                    return false;
                }

                var start = i;
                if (!SkipJsonString(s, ref i))
                {
                    return false;
                }

                if (!(JsonCodec.Parse(s.Substring(start, i - start)) is string key))
                {
                    return false;
                }

                keys.Add(key);

                SkipJsonWhitespace(s, ref i);
                if (i >= s.Length || s[i] != ':')
                {
                    return false;
                }

                i++;
                if (!SkipJsonValue(s, ref i))
                {
                    return false;
                }

                SkipJsonWhitespace(s, ref i);
                if (i >= s.Length)
                {
                    return false;
                }

                if (s[i] == ',')
                {
                    i++;
                    continue;
                }

                if (s[i] == '}')
                {
                    i++;
                    SkipJsonWhitespace(s, ref i);
                    return i == s.Length;
                }

                return false;
            }
        }

        private static void SkipJsonWhitespace(string s, ref int i)
        {
            while (i < s.Length && (s[i] == ' ' || s[i] == '\t' || s[i] == '\r' || s[i] == '\n'))
            {
                i++;
            }
        }

        // At an opening quote; leaves i just past the closing quote. A backslash always consumes the next char, so
        // an escaped quote never ends the string.
        private static bool SkipJsonString(string s, ref int i)
        {
            i++;
            while (i < s.Length)
            {
                var c = s[i];
                if (c == '\\')
                {
                    i += 2;
                    continue;
                }

                i++;
                if (c == '"')
                {
                    return true;
                }
            }

            return false;
        }

        private static bool SkipJsonValue(string s, ref int i)
        {
            SkipJsonWhitespace(s, ref i);
            if (i >= s.Length)
            {
                return false;
            }

            var c = s[i];
            if (c == '"')
            {
                return SkipJsonString(s, ref i);
            }

            if (c == '{' || c == '[')
            {
                var depth = 0;
                while (i < s.Length)
                {
                    c = s[i];
                    if (c == '"')
                    {
                        if (!SkipJsonString(s, ref i))
                        {
                            return false;
                        }

                        continue;
                    }

                    i++;
                    if (c == '{' || c == '[')
                    {
                        depth++;
                    }
                    else if (c == '}' || c == ']')
                    {
                        depth--;
                        if (depth == 0)
                        {
                            return true;
                        }
                    }
                }

                return false;
            }

            // A literal or a number: everything up to the next separator.
            var start = i;
            while (i < s.Length && s[i] != ',' && s[i] != '}' && s[i] != ']' && s[i] != ' ' && s[i] != '\t' && s[i] != '\r' && s[i] != '\n')
            {
                i++;
            }

            return i > start;
        }

        private static bool ReadBool(Dictionary<string, object?> raw, string key, bool defaultValue, List<string> badKeys)
        {
            if (!raw.TryGetValue(key, out var value))
            {
                return defaultValue;
            }

            if (value is bool b)
            {
                return b;
            }

            badKeys.Add("'" + key + "'");
            return defaultValue;
        }

        private static bool IsKnownKey(string key) =>
            string.Equals(key, TransactionGateOpenKey, StringComparison.Ordinal) ||
            string.Equals(key, SaveSyncGuardActiveKey, StringComparison.Ordinal) ||
            string.Equals(key, McpAutoStartKey, StringComparison.Ordinal);

        /// <summary>
        /// A key name from the file, made safe for one log line: control characters (a JSON key can carry an
        /// escaped newline, which would forge a second log line) become <c>?</c>, a quote becomes <c>?</c>, and
        /// the result is cut to <see cref="MaxQuotedKeyChars"/>.
        /// </summary>
        internal static string QuoteKey(string? key) => Sanitize(key, MaxQuotedKeyChars);

        private static string Sanitize(string? text, int maxChars)
        {
            if (string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }

            var sb = new StringBuilder(Math.Min(text!.Length, maxChars) + 1);
            foreach (var c in text)
            {
                if (sb.Length >= maxChars)
                {
                    sb.Append('…');
                    break;
                }

                sb.Append(char.IsControl(c) || c == '\'' || c == '\u2028' || c == '\u2029' ? '?' : c);
            }

            return sb.ToString();
        }

        private static string Describe(Exception ex) => ex.GetType().Name + ": " + Sanitize(ex.Message, 200);

        private static void SafeLog(Action<string, Exception?> log, string message)
        {
            try
            {
                log?.Invoke(message, null);
            }
            catch
            {
                // Reading a config must never fail because logging failed.
            }
        }
    }
}
