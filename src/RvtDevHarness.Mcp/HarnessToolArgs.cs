using System;
using System.Collections.Generic;
using System.Globalization;

namespace RvtDevHarness.Mcp
{
    /// <summary>
    /// Pure builders for the argument vectors handed to the CLI command objects. Kept free of MCP types so
    /// the exact CLI surface each tool drives is unit-testable on its own. Every option is emitted only
    /// when its value is supplied, and only options the target verb actually accepts are ever emitted.
    /// </summary>
    public static class HarnessToolArgs
    {
        public static string[] Status(int? pid, string? revitVersion)
        {
            var args = new List<string> { "status", "--json" };
            AddTarget(args, pid, revitVersion);
            return args.ToArray();
        }

        public static string[] Query(string snippet, IEnumerable<string>? usings, int? pid, string? revitVersion, int? timeoutSeconds)
        {
            return Snippet("query", snippet, usings, null, pid, revitVersion, timeoutSeconds);
        }

        public static string[] Eval(string snippet, string? transaction, IEnumerable<string>? usings, int? pid, string? revitVersion, int? timeoutSeconds)
        {
            return Snippet("eval", snippet, usings, transaction, pid, revitVersion, timeoutSeconds);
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
            int? timeoutSeconds)
        {
            return Snippet("preview", snippet, usings, transaction, pid, revitVersion, timeoutSeconds, label, append);
        }

        /// <summary><c>preview --clear</c>: no snippet, no build — it only ever withdraws a pending proposal.</summary>
        public static string[] PreviewClear(int? pid, string? revitVersion, int? timeoutSeconds)
        {
            var args = new List<string> { "preview", "--clear", "--json" };
            AddTimeout(args, timeoutSeconds);
            AddTarget(args, pid, revitVersion);
            return args.ToArray();
        }

        public static string[] Run(string? name, bool rebuild, int? pid, string? revitVersion, int? timeoutSeconds)
        {
            var args = new List<string>();
            args.Add(rebuild ? "reload-run" : "run");
            if (!string.IsNullOrWhiteSpace(name))
            {
                args.Add(name!);
            }
            args.Add("--json");
            AddTimeout(args, timeoutSeconds);
            AddTarget(args, pid, revitVersion);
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

        public static string[] ReloadCore(int? pid, string? revitVersion, int? timeoutSeconds)
        {
            var args = new List<string> { "reload-core", "--json" };
            AddTimeout(args, timeoutSeconds);
            AddTarget(args, pid, revitVersion);
            return args.ToArray();
        }

        /// <summary><c>test</c> takes no options of its own; everything is passed through to the repo's test runner.</summary>
        public static string[] Test(IEnumerable<string>? args)
        {
            var result = new List<string> { "test" };
            if (args != null)
            {
                foreach (var arg in args)
                {
                    if (!string.IsNullOrWhiteSpace(arg))
                    {
                        result.Add(arg);
                    }
                }
            }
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
            bool append = false)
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
            AddTarget(args, pid, revitVersion);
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

        private static void AddTarget(List<string> args, int? pid, string? revitVersion)
        {
            if (pid.HasValue)
            {
                args.Add("--pid");
                args.Add(Text(pid.Value));
            }
            if (!string.IsNullOrWhiteSpace(revitVersion))
            {
                args.Add("--revit-version");
                args.Add(revitVersion!);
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
