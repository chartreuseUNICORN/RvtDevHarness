using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace RvtDevHarness.Mcp
{
    /// <summary>
    /// Pure builders for the argument vectors handed to the CLI command objects. Kept free of MCP types so
    /// the exact CLI surface each tool drives is unit-testable on its own. Every option is emitted only
    /// when its value is supplied, and only options the target verb actually accepts are ever emitted.
    /// </summary>
    public static class HarnessToolArgs
    {
        public static string[] Status(int? pid, string? revitVersion, string? session = null)
        {
            var args = new List<string> { "status", "--json" };
            AddTarget(args, pid, revitVersion, session);
            return args.ToArray();
        }

        public static string[] Query(string snippet, IEnumerable<string>? usings, int? pid, string? revitVersion, int? timeoutSeconds, string? session = null)
        {
            return Snippet("query", snippet, usings, null, pid, revitVersion, timeoutSeconds, session: session);
        }

        public static string[] Eval(string snippet, string? transaction, IEnumerable<string>? usings, int? pid, string? revitVersion, int? timeoutSeconds, string? session = null)
        {
            return Snippet("eval", snippet, usings, transaction, pid, revitVersion, timeoutSeconds, session: session);
        }

        /// <summary>
        /// <c>preview</c> is <c>eval</c>'s dry-run twin: same snippet plumbing, plus the option's label and
        /// whether it joins the pending set (<c>--append</c>) or replaces it.
        /// </summary>
        public static string[] Preview(
            string snippet,
            string? transaction,
            string? label,
            bool append,
            IEnumerable<string>? usings,
            int? pid,
            string? revitVersion,
            int? timeoutSeconds,
            string? session = null)
        {
            return Snippet("preview", snippet, usings, transaction, pid, revitVersion, timeoutSeconds, label, append, session);
        }

        /// <summary><c>preview --clear</c>: no snippet, no build — it only ever withdraws a pending proposal.</summary>
        public static string[] PreviewClear(int? pid, string? revitVersion, int? timeoutSeconds, string? session = null)
        {
            var args = new List<string> { "preview", "--clear", "--json" };
            AddTimeout(args, timeoutSeconds);
            AddTarget(args, pid, revitVersion, session);
            return args.ToArray();
        }

        /// <summary>
        /// A command name goes into the CLI vector as its first argument, where a leading dash would make it an
        /// option: <c>--pipe</c> there would choose the pipe the run is sent to.
        /// </summary>
        public static bool TryValidateCommandName(string tool, string? name, out string? error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(name) || !name!.TrimStart().StartsWith("-", StringComparison.Ordinal))
            {
                return true;
            }

            error = tool + " 'name' must be a command name from hotreload.json, not an option: '" + Echo(name) + "'.";
            return false;
        }

        public static string[] Run(string? name, bool rebuild, int? pid, string? revitVersion, int? timeoutSeconds, string? session = null)
        {
            var args = new List<string>();
            args.Add(rebuild ? "reload-run" : "run");
            if (!string.IsNullOrWhiteSpace(name))
            {
                args.Add(name!);
            }
            args.Add("--json");
            AddTimeout(args, timeoutSeconds);
            AddTarget(args, pid, revitVersion, session);
            return args.ToArray();
        }

        public static string[] Build(string? name)
        {
            var args = new List<string> { "build" };
            if (!string.IsNullOrWhiteSpace(name))
            {
                args.Add(name!);
            }
            args.Add("--json");
            return args.ToArray();
        }

        public static string[] ReloadCore(int? pid, string? revitVersion, int? timeoutSeconds, string? session = null)
        {
            var args = new List<string> { "reload-core", "--json" };
            AddTimeout(args, timeoutSeconds);
            AddTarget(args, pid, revitVersion, session);
            return args.ToArray();
        }

        // "shim" maps to shim.clef, not the plain-text shim.log: LogsCommand parses CLEF only, so shim.log would
        // always render zero entries (audit F3). "clef" is kept as an alias of "shim".
        private static readonly Dictionary<string, string> LogFileNames = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["shim"] = "shim.clef", ["clef"] = "shim.clef", ["cli"] = "cli.log",
        };

        private const int MaxEchoLength = 80;
        private const int MaxTestFilterLength = 200;
        private const int MaxTestProjectLength = 260;

        /// <summary>Bounds a rejected value before it is echoed back in an error message (audit F7).</summary>
        private static string Echo(string? v)
        {
            if (v == null)
            {
                return string.Empty;
            }
            return v.Length <= MaxEchoLength ? v : v.Substring(0, MaxEchoLength) + "…";
        }

        /// <summary>
        /// True when the value would be read as an option name rather than a value — by PowerShell's
        /// <c>-File</c> binder (<c>-filter -project</c> fails MissingArgument) or by <c>dotnet test</c>.
        /// Leading spaces are skipped first so <c>" -x"</c> cannot slip past (audit F4).
        /// </summary>
        private static bool StartsWithDash(string v) => v.TrimStart(' ').StartsWith("-", StringComparison.Ordinal);

        // %LOCALAPPDATA%\RvtDevHarness\logs — same computation as ShimLog.LogDir (Shim\ShimLog.cs:41-44) and
        // LogsCommand's fallback (Cli\Commands\LogsCommand.cs:88); duplicated because Mcp must not reference
        // Shim, and LogsCommand exposes no static for it.
        public static string ShimLogDir => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RvtDevHarness", "logs");

        public static bool TryResolveLogFile(string? file, out string? resolvedPath, out string? error)
        {
            resolvedPath = null; error = null;
            if (string.IsNullOrWhiteSpace(file)) { return true; }
            if (!LogFileNames.TryGetValue(file, out var fileName))
            {
                error = "harness_logs 'file' must be one of: shim, clef, cli. Got '" + Echo(file) + "'.";
                return false;
            }
            resolvedPath = Path.Combine(ShimLogDir, fileName);
            return true;
        }

        // Anchored with \z, not $: in .NET '$' also matches before a final '\n', which let one trailing LF through
        // (audit F2). These sets must never admit '"', '%', '^' or CR/LF — TestCommand.QuoteArg's double quotes
        // keep cmd.exe metacharacters inert for a .cmd/.bat runner only when those four are absent.
        private static readonly Regex TestFilterPattern = new Regex(@"^[A-Za-z0-9_.~|&!()=* -]{0,200}\z", RegexOptions.Compiled);
        private static readonly Regex TestProjectCharPattern = new Regex(@"^[A-Za-z0-9_.\\/ -]{1,260}\z", RegexOptions.Compiled);
        private const string TestProjectAnchor = @"C:\__rvtharness_anchor__";

        public static bool TryValidateTestFilter(string? filter, out string? error)
        {
            error = null;
            if (string.IsNullOrEmpty(filter)) { return true; }
            if (StartsWithDash(filter!))
            {
                error = "harness_test 'filter' must not start with '-': '" + Echo(filter) + "'.";
                return false;
            }
            if (filter!.Length > MaxTestFilterLength)
            {
                error = "harness_test 'filter' must be at most 200 characters (got " + Text(filter.Length) + ").";
                return false;
            }
            if (!TestFilterPattern.IsMatch(filter))
            {
                error = "harness_test 'filter' contains characters outside [A-Za-z0-9_.~|&!()=* -]: '" + Echo(filter) + "'.";
                return false;
            }
            return true;
        }

        public static bool TryValidateTestProject(string? project, out string? error)
        {
            error = null;
            if (string.IsNullOrEmpty(project)) { return true; }
            if (StartsWithDash(project!))
            {
                error = "harness_test 'project' must not start with '-': '" + Echo(project) + "'.";
                return false;
            }
            if (project!.Length > MaxTestProjectLength)
            {
                error = "harness_test 'project' must be 1–260 characters (got " + Text(project.Length) + ").";
                return false;
            }
            if (Path.IsPathRooted(project))
            {
                error = "harness_test 'project' must be relative, not rooted: '" + Echo(project) + "'.";
                return false;
            }
            if (!TestProjectCharPattern.IsMatch(project))
            {
                error = "harness_test 'project' contains characters outside [A-Za-z0-9_.\\/ -]: '" + Echo(project) + "'.";
                return false;
            }
            var full = Path.GetFullPath(Path.Combine(TestProjectAnchor, project));
            if (!full.StartsWith(TestProjectAnchor + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                error = "harness_test 'project' escapes its base directory: '" + Echo(project) + "'.";
                return false;
            }
            return true;
        }

        public static string[] Test(string? filter, string? project)
        {
            var result = new List<string> { "test" };
            if (!string.IsNullOrWhiteSpace(filter)) { result.Add("-filter"); result.Add(filter!); }
            if (!string.IsNullOrWhiteSpace(project)) { result.Add("-project"); result.Add(project!); }
            return result.ToArray();
        }

        public static string[] Logs(int? tail, bool errorsOnly, bool sinceRun, string? file)
        {
            var args = new List<string> { "logs" };
            if (tail.HasValue)
            {
                args.Add("--tail");
                args.Add(Text(tail.Value));
            }
            if (errorsOnly)
            {
                args.Add("--errors");
            }
            if (sinceRun)
            {
                args.Add("--since-run");
            }
            if (!string.IsNullOrWhiteSpace(file))
            {
                args.Add("--file");
                args.Add(file!);
            }
            return args.ToArray();
        }

        public static string[] Config(bool validate)
        {
            return validate ? new[] { "config", "--validate" } : new[] { "config" };
        }

        private static string[] Snippet(
            string verb,
            string snippet,
            IEnumerable<string>? usings,
            string? transaction,
            int? pid,
            string? revitVersion,
            int? timeoutSeconds,
            string? label = null,
            bool append = false,
            string? session = null)
        {
            var args = new List<string> { verb, snippet ?? string.Empty, "--json" };

            var joined = JoinUsings(usings);
            if (joined != null)
            {
                args.Add("--using");
                args.Add(joined);
            }

            if (!string.IsNullOrWhiteSpace(transaction))
            {
                args.Add("--transaction");
                args.Add(transaction!);
            }

            if (!string.IsNullOrWhiteSpace(label))
            {
                args.Add("--label");
                args.Add(label!);
            }

            if (append)
            {
                args.Add("--append");
            }

            AddTimeout(args, timeoutSeconds);
            AddTarget(args, pid, revitVersion, session);
            return args.ToArray();
        }

        private static void AddTimeout(List<string> args, int? timeoutSeconds)
        {
            if (timeoutSeconds.HasValue)
            {
                args.Add("--timeout");
                args.Add(Text(timeoutSeconds.Value));
            }
        }

        private static void AddTarget(List<string> args, int? pid, string? revitVersion, string? session)
        {
            if (!string.IsNullOrWhiteSpace(session))
            {
                args.Add("--session");
                args.Add(session!.Trim());
            }
            if (pid.HasValue)
            {
                args.Add("--pid");
                args.Add(Text(pid.Value));
            }
            if (!string.IsNullOrWhiteSpace(revitVersion))
            {
                args.Add("--revit-version");
                args.Add(revitVersion!.Trim());
            }
        }

        private static string? JoinUsings(IEnumerable<string>? usings)
        {
            if (usings == null)
            {
                return null;
            }

            var kept = new List<string>();
            foreach (var u in usings)
            {
                if (!string.IsNullOrWhiteSpace(u))
                {
                    kept.Add(u.Trim());
                }
            }

            return kept.Count == 0 ? null : string.Join(",", kept);
        }

        private static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);
    }
}
