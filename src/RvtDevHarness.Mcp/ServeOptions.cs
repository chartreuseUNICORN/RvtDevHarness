using System.Collections.Generic;
using RvtDevHarness.Cli;

namespace RvtDevHarness.Mcp
{
    /// <summary>
    /// The parsed <c>serve</c> command line: the loopback port to bind, the Revit pid whose lifetime this
    /// server is tied to, and the repo whose <c>hotreload.json</c> the CLI verbs run against by default.
    /// </summary>
    public sealed class ServeOptions
    {
        public int Port { get; set; }

        /// <summary>Revit's process id: the only session this server's tools act on (<see cref="SessionPin"/>), and
        /// the watchdog stops the server when it exits. 0 disables both.</summary>
        public int RevitPid { get; set; }

        /// <summary>Default working directory for CLI verbs. Null means "the server's own current directory".</summary>
        public string? Repo { get; set; }

        /// <summary>Option/flag names accepted by <c>serve</c>, shared with the parser and the usage text.</summary>
        public static readonly string[] ValueOptions = { "--port", "--pid", "--repo" };

        /// <summary>
        /// Pure parser over an already-tokenised argument vector. Returns false and sets
        /// <paramref name="error"/> on a bad or missing value; <c>--port</c> is required, <c>--pid</c> and
        /// <c>--repo</c> are optional.
        /// </summary>
        public static bool TryParse(string[] args, out ServeOptions options, out string? error)
        {
            options = new ServeOptions();
            error = null;

            if (!ArgParsing.TryParse(args, ValueOptions, new string[0], out var values, out _, out error))
            {
                return false;
            }

            return TryFromValues(values, out options, out error);
        }

        /// <summary>Builds options from an already-parsed option dictionary. Pure and directly testable.</summary>
        public static bool TryFromValues(IReadOnlyDictionary<string, string> values, out ServeOptions options, out string? error)
        {
            options = new ServeOptions();
            error = null;

            if (!values.TryGetValue("--port", out var portText))
            {
                error = "serve requires --port <n> (0 lets the OS choose a free loopback port).";
                return false;
            }

            if (!ArgParsing.TryParseInt(portText, out var port) || port < 0 || port > 65535)
            {
                error = $"Invalid --port value '{portText}'.";
                return false;
            }

            options.Port = port;

            if (values.TryGetValue("--pid", out var pidText))
            {
                if (!ArgParsing.TryParseInt(pidText, out var pid) || pid < 0)
                {
                    error = $"Invalid --pid value '{pidText}'.";
                    return false;
                }
                options.RevitPid = pid;
            }

            if (values.TryGetValue("--repo", out var repo) && repo.Length > 0)
            {
                options.Repo = RepoPath.Normalize(repo);
            }

            return true;
        }
    }
}
