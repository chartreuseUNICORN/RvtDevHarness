using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Cli
{
    /// <summary>What Windows reports about a Revit process. Either value is null when it cannot be read.</summary>
    public sealed class RevitProcessInfo
    {
        public static readonly RevitProcessInfo Unknown = new RevitProcessInfo(null, null);

        public DateTime? StartedUtc { get; }
        public string? WindowTitle { get; }

        public RevitProcessInfo(DateTime? startedUtc, string? windowTitle)
        {
            StartedUtc = startedUtc;
            WindowTitle = windowTitle;
        }
    }

    /// <summary>Reads a Revit process's start time and main window title from the OS. Never throws. Injectable for tests.</summary>
    public interface IRevitProcessInspector
    {
        RevitProcessInfo Inspect(int pid);
    }

    /// <summary>
    /// Production <see cref="IRevitProcessInspector"/>. Asks Windows only, never Revit, so it answers while
    /// Revit's UI thread is busy. The title is a hint: .NET guesses which window is the main one.
    /// </summary>
    public sealed class RevitProcessInspector : IRevitProcessInspector
    {
        public RevitProcessInfo Inspect(int pid)
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                if (!string.Equals(process.ProcessName, "Revit", StringComparison.OrdinalIgnoreCase))
                {
                    return RevitProcessInfo.Unknown;
                }

                return new RevitProcessInfo(
                    Read(() => (DateTime?)process.StartTime.ToUniversalTime()),
                    Read(() => process.MainWindowTitle));
            }
            catch (Exception ex) when (IsProcessFailure(ex))
            {
                return RevitProcessInfo.Unknown;
            }
        }

        /// <summary>Each value is read on its own: an elevated Revit can refuse one and still give the other.</summary>
        private static T? Read<T>(Func<T?> read)
        {
            try
            {
                return read();
            }
            catch (Exception ex) when (IsProcessFailure(ex))
            {
                return default;
            }
        }

        private static bool IsProcessFailure(Exception ex) =>
            ex is ArgumentException || ex is InvalidOperationException || ex is Win32Exception || ex is NotSupportedException;
    }

    /// <summary>
    /// The id agents use to name a Revit session: <c>&lt;year&gt;-&lt;pid&gt;-&lt;4 hex&gt;</c>, e.g.
    /// <c>2024-56060-a3f1</c>. The suffix is derived from the session's start time, so an id kept across a Revit
    /// restart stops matching even when Windows reuses the pid. It names a session and grants nothing; it is only
    /// ever compared with ids this class produced, never parsed into a pid, port or path.
    /// </summary>
    public static class SessionId
    {
        private static readonly Regex Pattern =
            new Regex(@"^[0-9]{4}-[0-9]{1,10}-[0-9a-f]{4}\z", RegexOptions.CultureInvariant);

        /// <summary>The id for a stamp, or null when there is no stamp or it names no Revit year.</summary>
        public static string? For(int pid, SessionStamp? stamp)
        {
            if (stamp == null)
            {
                return null;
            }

            var ticks = Encoding.ASCII.GetBytes(stamp.StartedUtcTicks.ToString(CultureInfo.InvariantCulture));
            var suffix = Convert.ToHexString(SHA256.HashData(ticks), 0, 2).ToLowerInvariant();
            var id = stamp.RevitVersion + "-" + pid.ToString(CultureInfo.InvariantCulture) + "-" + suffix;
            return IsWellFormed(id) ? id : null;
        }

        public static bool IsWellFormed(string? id) => id != null && Pattern.IsMatch(id);

        /// <summary>Caller input, bounded and stripped of control characters, for echoing in an error message.</summary>
        public static string Echo(string? id)
        {
            var text = WindowTitle.Clean(id, 60);
            return text ?? string.Empty;
        }
    }

    /// <summary>Makes a window title safe to print: it contains file names chosen by other people.</summary>
    internal static class WindowTitle
    {
        internal const int MaxLength = 200;

        /// <summary>
        /// Replaces control, line-separator and invisible formatting characters (bidi overrides included) with
        /// spaces, trims, and caps the length. Null when nothing readable is left.
        /// </summary>
        internal static string? Clean(string? title, int maxLength = MaxLength)
        {
            if (string.IsNullOrEmpty(title))
            {
                return null;
            }

            var text = new StringBuilder(Math.Min(title!.Length, maxLength));
            foreach (var c in title)
            {
                switch (char.GetUnicodeCategory(c))
                {
                    case UnicodeCategory.Control:
                    case UnicodeCategory.Format:
                    case UnicodeCategory.LineSeparator:
                    case UnicodeCategory.ParagraphSeparator:
                        text.Append(' ');
                        break;
                    default:
                        text.Append(c);
                        break;
                }
            }

            var clean = text.ToString().Trim();
            if (clean.Length > maxLength)
            {
                var cut = maxLength;
                if (char.IsHighSurrogate(clean[cut - 1]))
                {
                    cut--;
                }
                clean = clean.Substring(0, cut) + "…";
            }

            return clean.Length == 0 ? null : clean;
        }
    }

    /// <summary>One running Revit as the directory describes it.</summary>
    public sealed class SessionEntry
    {
        /// <summary>The session id, or null when the session has no usable stamp and so cannot be named.</summary>
        public string? Id { get; }
        public int Pid { get; }
        public SessionStamp? Stamp { get; }

        /// <summary>Main window title, already cleaned. A hint, never an identifier.</summary>
        public string? WindowTitle { get; }

        /// <summary>Why the session cannot be used, or null.</summary>
        public string? Problem { get; }

        /// <summary>There is a session file but it could not be read, so whether MCP is on is unknown.</summary>
        public bool Unreadable { get; }

        public SessionEntry(
            int pid, SessionStamp? stamp, string? windowTitle = null, string? problem = null, bool unreadable = false)
        {
            Unreadable = unreadable;
            Pid = pid;
            Stamp = stamp;
            Id = SessionId.For(pid, stamp);
            WindowTitle = Cli.WindowTitle.Clean(windowTitle);
            Problem = problem;
        }

        public string? RevitVersion => string.IsNullOrEmpty(Stamp?.RevitVersion) ? null : Stamp!.RevitVersion;

        /// <summary>The session's MCP server port, or 0 when that server is off or the stamp is unusable.</summary>
        public int McpPort =>
            Id != null && Stamp!.McpPort >= 1 && Stamp.McpPort <= 65535 ? Stamp.McpPort : 0;

        public bool McpOn => McpPort != 0;

        /// <summary>
        /// The JSON shape shared by <c>rvtharness sessions --json</c> and the <c>harness_sessions</c> tool. With
        /// <paramref name="hideTitleWhenMcpOff"/> the title is left out until a human turned MCP on there.
        /// </summary>
        public Dictionary<string, object?> ToJson(bool hideTitleWhenMcpOff)
        {
            return new Dictionary<string, object?>
            {
                ["session"] = Id,
                ["revitVersion"] = RevitVersion,
                ["pid"] = (long)Pid,
                ["windowTitle"] = hideTitleWhenMcpOff && !McpOn ? null : WindowTitle,
                ["startedUtc"] = StartedUtcText(),
                ["mcp"] = McpOn ? "on" : "off",
                ["mcpPort"] = McpOn ? (object?)(long)McpPort : null,
                ["problem"] = Problem,
            };
        }

        /// <summary>One line for people: id, year, title and MCP state.</summary>
        public string Describe(bool hideTitleWhenMcpOff)
        {
            var title = hideTitleWhenMcpOff && !McpOn ? null : WindowTitle;
            var text = new StringBuilder();
            text.Append(Id ?? "(no id)");
            text.Append("  Revit ").Append(RevitVersion ?? "unknown");
            text.Append(", pid ").Append(Pid.ToString(CultureInfo.InvariantCulture));
            text.Append(McpOn
                ? ", MCP on :" + McpPort.ToString(CultureInfo.InvariantCulture)
                : ", MCP off");
            if (title != null)
            {
                text.Append(", \"").Append(title).Append('"');
            }
            if (Problem != null)
            {
                text.Append("  [").Append(Problem).Append(']');
            }
            return text.ToString();
        }

        private string? StartedUtcText()
        {
            var ticks = Stamp?.StartedUtcTicks ?? 0;
            return ticks > 0 && ticks <= DateTime.MaxValue.Ticks
                ? new DateTime(ticks, DateTimeKind.Utc).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)
                : null;
        }
    }

    /// <summary>Lists the running Revit sessions. Injectable so the MCP bridge can be tested without processes.</summary>
    public interface ISessionSource
    {
        IReadOnlyList<SessionEntry> List();
    }

    /// <summary>
    /// The directory of running Revit sessions. Purely passive: it reads the process list, the session stamps, pipe
    /// existence and window titles. It sends no request, reads no token and never waits for Revit's UI thread.
    /// <para>
    /// The pid always comes from the process list. A stamp that names a different pid, or that is older than the
    /// process now owning its pid, is reported as a problem and not used.
    /// </para>
    /// </summary>
    public sealed class SessionDirectory : ISessionSource
    {
        /// <summary>Clock slack between the OS process start time and the stamp the shim writes later.</summary>
        private static readonly TimeSpan StartTolerance = TimeSpan.FromSeconds(2);

        private const string NoFileProblem = "no session file (the shim is not installed or not loaded in this Revit)";
        private const string UnreadableProblem = "the session file could not be read";
        private const int ReadAttempts = 3;
        private const int ReadRetryDelayMs = 15;

        private readonly IProcessLister _lister;
        private readonly IPipeProber _pipes;
        private readonly IRevitProcessInspector _inspector;

        public SessionDirectory(IProcessLister lister, IPipeProber pipes, IRevitProcessInspector inspector)
        {
            _lister = lister ?? throw new ArgumentNullException(nameof(lister));
            _pipes = pipes ?? throw new ArgumentNullException(nameof(pipes));
            _inspector = inspector ?? throw new ArgumentNullException(nameof(inspector));
        }

        public static SessionDirectory CreateDefault() =>
            new SessionDirectory(new ProcessLister(), new PipeProber(), new RevitProcessInspector());

        public static SessionDirectory For(CliEnvironment env) =>
            new SessionDirectory(env.ProcessLister, env.PipeProber, env.ProcessInspector);

        /// <summary>Every running Revit, ordered by pid.</summary>
        public IReadOnlyList<SessionEntry> List() =>
            _lister.GetRevitPids().Distinct().OrderBy(pid => pid).Select(Describe).ToList();

        /// <summary>The entry for one pid, or null when that pid is not a running Revit.</summary>
        public SessionEntry? Find(int pid) => _lister.GetRevitPids().Contains(pid) ? Describe(pid) : null;

        private SessionEntry Describe(int pid)
        {
            var info = _inspector.Inspect(pid);
            var stamp = LoadStamp(pid, info, out var problem);
            if (problem == null && !_pipes.ShimPipeExists(pid))
            {
                problem = "the shim is not answering (no pipe)";
            }
            else if (problem == NoFileProblem && _pipes.ShimPipeExists(pid))
            {
                problem = "the shim is loaded but its session file is missing; turning 'MCP Server' off and on in that Revit writes it again";
            }
            return new SessionEntry(pid, stamp, info.WindowTitle, problem, unreadable: stamp == null && problem == UnreadableProblem);
        }

        private static SessionStamp? LoadStamp(int pid, RevitProcessInfo info, out string? problem)
        {
            var stamp = ReadStamp(pid, out problem);
            if (stamp == null)
            {
                return null;
            }

            if (stamp.Pid != pid)
            {
                problem = "the session file names a different process";
                return null;
            }

            if (info.StartedUtc.HasValue &&
                stamp.StartedUtcTicks < (info.StartedUtc.Value - StartTolerance).Ticks)
            {
                problem = "the session file is left over from an earlier Revit; the shim has not started in this one";
                return null;
            }

            return stamp;
        }

        /// <summary>
        /// The shim rewrites its stamp in place (MCP ON/OFF), so a read can hit a sharing violation or half a file.
        /// Both clear within milliseconds; retry briefly before calling the stamp unreadable.
        /// </summary>
        private static SessionStamp? ReadStamp(int pid, out string? problem)
        {
            problem = null;
            var path = Path.Combine(SessionStamp.SessionDir, pid.ToString(CultureInfo.InvariantCulture) + ".json");

            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    var stamp = SessionStamp.TryLoad(pid);
                    if (stamp != null)
                    {
                        return stamp;
                    }

                    if (!File.Exists(path))
                    {
                        problem = NoFileProblem;
                        return null;
                    }
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    // Being rewritten right now, or gone between the check and the read.
                }

                if (attempt >= ReadAttempts)
                {
                    problem = UnreadableProblem;
                    return null;
                }

                Thread.Sleep(ReadRetryDelayMs);
            }
        }
    }
}
