using System;
using System.Globalization;
using RvtDevHarness.Cli;

namespace RvtDevHarness.Mcp
{
    /// <summary>
    /// Ties a <c>serve</c> process to the one Revit whose ribbon button started it. Every verb that targets a
    /// session is sent there, and a call naming any other session is refused before the verb runs - so turning
    /// MCP on in one Revit never gives an MCP client access to another.
    /// </summary>
    public sealed class SessionPin
    {
        /// <summary>Verbs that act on a live session (they accept <c>--pid</c>). The others never touch Revit.</summary>
        private static readonly string[] SessionVerbs =
            { "status", "query", "eval", "preview", "run", "reload-run", "reload-core", "doc", "graph" };

        private readonly Func<SessionEntry?> _find;

        public int Pid { get; }

        public SessionPin(int pid, Func<SessionEntry?> find)
        {
            if (pid <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(pid), pid, "A Revit pid is positive.");
            }

            Pid = pid;
            _find = find ?? throw new ArgumentNullException(nameof(find));
        }

        /// <summary>The pin for a server started with <c>--pid</c>, or null for one started by hand without it.</summary>
        public static SessionPin? ForServer(int revitPid)
        {
            if (revitPid <= 0)
            {
                return null;
            }

            var directory = SessionDirectory.CreateDefault();
            return new SessionPin(revitPid, () => directory.Find(revitPid));
        }

        public static bool Applies(string? verb) => verb != null && Array.IndexOf(SessionVerbs, verb) >= 0;

        /// <summary>What this server's Revit looks like right now, or null when it is gone.</summary>
        public SessionEntry? Find() => _find();

        /// <summary>
        /// Checks the caller's own selectors against this server's Revit and returns the vector to run. The pin is
        /// appended last, and the CLI parser lets the last <c>--pid</c> win, so the target does not depend on the
        /// check above having recognised every way a caller can spell a different one.
        /// </summary>
        /// <param name="args">The full vector, verb included.</param>
        /// <param name="error">Set when the call names a different session.</param>
        public string[]? Bind(string[] args, SessionEntry? own, out string? error)
        {
            error = null;
            var ownName = own?.Id ?? "pid " + Pid.ToString(CultureInfo.InvariantCulture);

            // These choose an endpoint outright and would win over the appended --pid. No tool emits them, so one in
            // the vector came from the caller's text.
            for (var i = 1; i < args.Length; i++)
            {
                if (args[i] == "--pipe" || args[i] == "--port")
                {
                    error = $"'{args[i]}' is not accepted here: this MCP server only acts on Revit session {ownName}.";
                    return null;
                }
            }

            for (var i = 1; i < args.Length - 1; i++)
            {
                var value = args[i + 1];
                bool other;
                switch (args[i])
                {
                    case "--session":
                        other = !string.Equals(value, own?.Id, StringComparison.OrdinalIgnoreCase);
                        break;
                    case "--pid":
                        other = value != Pid.ToString(CultureInfo.InvariantCulture);
                        break;
                    case "--revit-version":
                        other = value != own?.RevitVersion;
                        break;
                    default:
                        continue;
                }

                if (other)
                {
                    if (own?.Id == null)
                    {
                        error = $"The session file of this server's Revit ({ownName}) cannot be read right now, so " +
                            $"{args[i].TrimStart('-')} could not be checked and nothing was run. Try again.";
                        return null;
                    }

                    error = $"This MCP server belongs to Revit session {ownName} and cannot act on " +
                        $"{args[i].TrimStart('-')} '{SessionId.Echo(value)}'. Call harness_sessions and pass 'session'; " +
                        "each Revit needs its own 'MCP Server' ribbon button on.";
                    return null;
                }
            }

            var bound = new string[args.Length + 2];
            Array.Copy(args, bound, args.Length);
            bound[args.Length] = "--pid";
            bound[args.Length + 1] = Pid.ToString(CultureInfo.InvariantCulture);
            return bound;
        }
    }
}
