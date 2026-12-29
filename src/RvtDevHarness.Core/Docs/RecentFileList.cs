using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace RvtDevHarness.Core.Docs
{
    /// <summary>One <c>FileN=</c> entry of Revit's recent file list.</summary>
    internal sealed class RecentFileEntry
    {
        /// <summary>The N of <c>FileN=</c>. Not renumbered: gaps in the ini stay gaps here.</summary>
        public int Index { get; set; }

        public string Path { get; set; } = string.Empty;

        /// <summary>
        /// <c>File.Exists(Path)</c> at read time for a local path; null (not probed) for a UNC path (<c>\\server\...</c>):
        /// this runs on the transport thread and the pipe server is single-instance, so one unreachable share would
        /// stall all CLI traffic for the length of an SMB timeout.
        /// </summary>
        public bool? Exists { get; set; }
    }

    /// <summary>Everything <c>core.doc.recent</c> reports, and what <c>core.doc.open --index</c> resolves against.</summary>
    internal sealed class RecentFileSnapshot
    {
        public string RevitVersion { get; set; } = string.Empty;

        /// <summary>The ini path that was probed; null when no path could be formed.</summary>
        public string? IniPath { get; set; }

        public bool IniFound { get; set; }

        public DateTime? IniLastWriteUtc { get; set; }

        /// <summary>Whether a <c>[Recent File List]</c> section was present.</summary>
        public bool SectionFound { get; set; }

        /// <summary>Whether the ini existed but could not be read.</summary>
        public bool ReadFailed { get; set; }

        public List<RecentFileEntry> Files { get; set; } = new List<RecentFileEntry>();

        /// <summary>Human-readable explanation when the list is empty for a reason other than "no entries".</summary>
        public string? Note { get; set; }

        /// <summary>True when the list could be read at all (open --index refuses with recent-unavailable otherwise).</summary>
        public bool Available => IniFound && SectionFound && !ReadFailed;
    }

    /// <summary>
    /// Reads Revit's per-user recent file list from
    /// <c>%APPDATA%\Autodesk\Revit\Autodesk Revit &lt;year&gt;\Revit.ini</c>, section <c>[Recent File List]</c>,
    /// keys <c>File1=</c>...<c>FileN=</c>. No Revit API call; runs on the TRANSPORT thread for <c>core.doc.recent</c>.
    ///
    /// Verified on one machine for 2024/2025/2026 (side-session research): UTF-16 LE with BOM, CRLF line endings,
    /// N not capped (2024 had 35 entries). UNVERIFIED: Revit 2023's section name (that machine's 2023 ini had no such
    /// section; assumed the same as later years) and 2027 entirely; that <c>File1</c> is the most recent entry; and
    /// when Revit rewrites the ini (on every open, or only at exit) - the snapshot carries the ini's last-write time
    /// so a caller can judge staleness. All three are live checks.
    ///
    /// <see cref="Parse"/> is a pure function over text so the rules are unit-tested with strings; <see cref="Read"/>
    /// is the thin file reader. Neither throws.
    /// </summary>
    internal static class RecentFileList
    {
        internal const string SectionName = "Recent File List";

        /// <summary>Upper bound on the ini size read; Revit.ini is a few KB to a few hundred KB.</summary>
        internal const long MaxIniBytes = 8L * 1024 * 1024;

        /// <summary>
        /// Parses ini text: case-insensitive section and key match, entries ordered by N ascending, empty values
        /// skipped, a duplicate N keeps its first value, a missing N is simply absent. <c>exists</c> is left null.
        /// </summary>
        internal static List<RecentFileEntry> Parse(string? text, out bool sectionFound)
        {
            sectionFound = false;
            var byIndex = new SortedDictionary<int, string>();
            if (string.IsNullOrEmpty(text))
            {
                return new List<RecentFileEntry>();
            }

            var inSection = false;
            var lines = text!.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.None);
            foreach (var rawLine in lines)
            {
                var line = rawLine.Trim();
                if (line.Length == 0 || line[0] == ';' || line[0] == '#')
                {
                    continue;
                }

                if (line[0] == '[')
                {
                    var close = line.IndexOf(']');
                    var name = close > 0 ? line.Substring(1, close - 1).Trim() : string.Empty;
                    inSection = string.Equals(name, SectionName, StringComparison.OrdinalIgnoreCase);
                    if (inSection)
                    {
                        sectionFound = true;
                    }
                    continue;
                }

                if (!inSection)
                {
                    continue;
                }

                var eq = line.IndexOf('=');
                if (eq <= 0)
                {
                    continue;
                }

                var key = line.Substring(0, eq).Trim();
                var value = line.Substring(eq + 1).Trim();
                if (value.Length == 0 || !TryParseFileKey(key, out var n))
                {
                    continue;
                }

                if (!byIndex.ContainsKey(n))
                {
                    byIndex.Add(n, value);
                }
            }

            var result = new List<RecentFileEntry>(byIndex.Count);
            foreach (var pair in byIndex)
            {
                result.Add(new RecentFileEntry { Index = pair.Key, Path = pair.Value });
            }
            return result;
        }

        /// <summary>"File7" (any case) -> 7. N must be 1..int.MaxValue, ASCII digits only.</summary>
        internal static bool TryParseFileKey(string key, out int n)
        {
            n = 0;
            if (key == null || key.Length <= 4 || !key.StartsWith("File", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            for (var i = 4; i < key.Length; i++)
            {
                if (key[i] < '0' || key[i] > '9')
                {
                    return false;
                }
            }

            return int.TryParse(key.Substring(4), NumberStyles.None, CultureInfo.InvariantCulture, out n) && n >= 1;
        }

        /// <summary>
        /// The ini path for a Revit year under <paramref name="appDataRoot"/>; null unless the year is exactly four
        /// ASCII digits (which also keeps a malformed version string from steering the path) and the root is non-empty.
        /// </summary>
        internal static string? IniPathFor(string? revitVersion, string? appDataRoot)
        {
            if (!IsFourDigitYear(revitVersion) || string.IsNullOrEmpty(appDataRoot))
            {
                return null;
            }

            return System.IO.Path.Combine(appDataRoot!, "Autodesk", "Revit", "Autodesk Revit " + revitVersion, "Revit.ini");
        }

        internal static bool IsFourDigitYear(string? revitVersion)
        {
            if (revitVersion == null || revitVersion.Length != 4)
            {
                return false;
            }

            foreach (var c in revitVersion)
            {
                if (c < '0' || c > '9')
                {
                    return false;
                }
            }
            return true;
        }

        /// <summary>
        /// Decodes the ini bytes: a BOM wins (UTF-16 LE/BE, UTF-8); without one, a zero second byte after a non-zero
        /// first byte is taken as UTF-16 LE (Revit's format), anything else as UTF-8.
        /// </summary>
        internal static string DecodeIniBytes(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0)
            {
                return string.Empty;
            }

            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            {
                return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
            }

            if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            {
                return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
            }

            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            {
                return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
            }

            if (bytes.Length >= 2 && bytes[0] != 0 && bytes[1] == 0)
            {
                return Encoding.Unicode.GetString(bytes);
            }

            return Encoding.UTF8.GetString(bytes);
        }

        /// <summary>The current user's list for <paramref name="revitVersion"/>, with <c>exists</c> from <see cref="File.Exists"/>.</summary>
        internal static RecentFileSnapshot ReadForCurrentUser(string? revitVersion)
        {
            string? appData;
            try
            {
                appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            }
            catch (Exception)
            {
                appData = null;
            }

            return Read(revitVersion, appData, File.Exists);
        }

        /// <summary>Reads and parses the ini under <paramref name="appDataRoot"/>. Never throws.</summary>
        internal static RecentFileSnapshot Read(string? revitVersion, string? appDataRoot, Func<string, bool> exists)
        {
            var snapshot = new RecentFileSnapshot { RevitVersion = revitVersion ?? string.Empty };

            if (!IsFourDigitYear(revitVersion))
            {
                snapshot.Note = "the Revit version '" + (revitVersion ?? string.Empty) +
                    "' is not a four-digit year, so no Revit.ini path can be formed";
                return snapshot;
            }

            var iniPath = IniPathFor(revitVersion, appDataRoot);
            if (iniPath == null)
            {
                snapshot.Note = "the per-user application data folder is unavailable, so no Revit.ini path can be formed";
                return snapshot;
            }

            snapshot.IniPath = iniPath;

            string text;
            try
            {
                var info = new FileInfo(iniPath);
                if (!info.Exists)
                {
                    snapshot.Note = "no Revit.ini at " + iniPath;
                    return snapshot;
                }

                snapshot.IniFound = true;
                snapshot.IniLastWriteUtc = info.LastWriteTimeUtc;

                if (info.Length > MaxIniBytes)
                {
                    snapshot.ReadFailed = true;
                    snapshot.Note = "Revit.ini is larger than " + MaxIniBytes + " bytes; not read";
                    return snapshot;
                }

                // FileShare.ReadWrite|Delete: Revit may hold the ini open while it runs.
                byte[] bytes;
                using (var stream = new FileStream(iniPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var buffer = new MemoryStream())
                {
                    stream.CopyTo(buffer);
                    bytes = buffer.ToArray();
                }

                text = DecodeIniBytes(bytes);
            }
            catch (Exception ex)
            {
                snapshot.ReadFailed = true;
                snapshot.Note = "Revit.ini could not be read: " + ex.Message;
                return snapshot;
            }

            var entries = Parse(text, out var sectionFound);
            snapshot.SectionFound = sectionFound;
            if (!sectionFound)
            {
                snapshot.Note = "no [" + SectionName + "] section in " + iniPath +
                    (revitVersion == "2023" ? "; Revit 2023's location of the list is unverified" : string.Empty);
                return snapshot;
            }

            foreach (var entry in entries)
            {
                // A UNC path is never probed (see RecentFileEntry.Exists): exists stays null.
                entry.Exists = IsUnc(entry.Path) ? (bool?)null : SafeExists(exists, entry.Path);
            }

            snapshot.Files = entries;
            return snapshot;
        }

        /// <summary>True for a path starting with two separators (<c>\\server\share</c>, <c>//server/share</c>).</summary>
        internal static bool IsUnc(string? path) =>
            path != null && path.Length >= 2 && (path[0] == '\\' || path[0] == '/') && (path[1] == '\\' || path[1] == '/');

        private static bool SafeExists(Func<string, bool> exists, string path)
        {
            try
            {
                return exists != null && exists(path);
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}
