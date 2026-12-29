using System;
using System.Collections.Generic;
using System.Linq;
using ModelContextProtocol.Protocol;
using RvtDevHarness.Cli;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Mcp
{
    /// <summary>
    /// What <c>harness_sessions</c> answers, in the bridge and in serve mode alike. Reads only the passive
    /// <see cref="ISessionSource"/>: no socket, no token, no CLI verb, no Revit UI thread. Window titles are
    /// withheld for sessions where the human has not turned MCP on.
    /// </summary>
    public sealed class SessionListing
    {
        public const string ToolName = "harness_sessions";

        private readonly ISessionSource _source;

        public SessionListing(ISessionSource source)
        {
            _source = source ?? throw new ArgumentNullException(nameof(source));
        }

        public CallToolResult Answer() => Answer(_source.List());

        public static CallToolResult Answer(IReadOnlyList<SessionEntry> entries)
        {
            var on = entries.Count(e => e.McpOn);
            string advice;
            if (entries.Count == 0)
            {
                advice = "No Revit is running.";
            }
            else if (on == 0)
            {
                advice = "No session has its MCP server on. Ask the user to click 'MCP Server' on the RvtDevHarness ribbon in the Revit they want.";
            }
            else if (on == 1)
            {
                advice = "One session is available; 'session' is optional until another one is.";
            }
            else
            {
                advice = "Several sessions are available: pass 'session' on every call. If it is not clear which one the user means, ask.";
            }

            var lines = new List<string> { "Running Revit sessions: " + entries.Count };
            lines.AddRange(entries.Select(e => "  " + e.Describe(hideTitleWhenMcpOff: true)));
            lines.Add(advice);

            return CliToolRunner.ToCallToolResult(
                new ToolOutcome(ExitCodes.Ok, string.Join("\n", lines), string.Empty),
                null,
                new Dictionary<string, object?> { ["sessions"] = ToJson(entries) });
        }

        public static List<object?> ToJson(IEnumerable<SessionEntry> entries) =>
            entries.Select(e => (object?)e.ToJson(hideTitleWhenMcpOff: true)).ToList();
    }
}
