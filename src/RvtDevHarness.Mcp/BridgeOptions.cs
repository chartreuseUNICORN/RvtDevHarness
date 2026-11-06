using System.Collections.Generic;
using RvtDevHarness.Cli;

namespace RvtDevHarness.Mcp
{
    /// <summary>
    /// The parsed <c>stdio</c> command line. The stdio bridge owns no port of its own: it is spawned by an
    /// MCP client (Claude Desktop / Claude Code) over stdin/stdout and dials the Revit-owned MCP server
    /// whose loopback port the shim published into its session stamp.
    /// </summary>
    public sealed class BridgeOptions
    {
        /// <summary>
        /// Revit process id to bridge to. Null means "discover the single active session"; supplying it is
        /// how a human disambiguates when several Revit sessions are running an MCP server.
        /// </summary>
        public int? RevitPid { get; set; }

        /// <summary>The bridge's own working-directory override. No tool call takes a <c>repo</c>
        /// argument any more (see <see cref="RepoPolicy"/>) — this value is unused by every tool; it
        /// exists only so <c>stdio</c> accepts the same <c>--repo</c> flag the human may already have
        /// scripted. Null means "the bridge's own current directory".</summary>
        public string? Repo { get; set; }

        /// <summary>Option names accepted by <c>stdio</c>, shared with the parser and the usage text.</summary>
        public static readonly string[] ValueOptions = { "--pid", "--repo" };

        /// <summary>
        /// Pure parser over an already-tokenised argument vector. Both options are optional; a malformed
        /// value is an error rather than a silently ignored argument.
        /// </summary>
        public static bool TryParse(string[] args, out BridgeOptions options, out string? error)
        {
            options = new BridgeOptions();
            error = null;

            if (!ArgParsing.TryParse(args, ValueOptions, new string[0], out var values, out _, out error))
            {
                return false;
            }

            return TryFromValues(values, out options, out error);
        }

        /// <summary>Builds options from an already-parsed option dictionary. Pure and directly testable.</summary>
        public static bool TryFromValues(IReadOnlyDictionary<string, string> values, out BridgeOptions options, out string? error)
        {
            options = new BridgeOptions();
            error = null;

            if (values.TryGetValue("--pid", out var pidText))
            {
                if (!ArgParsing.TryParseInt(pidText, out var pid) || pid <= 0)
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
