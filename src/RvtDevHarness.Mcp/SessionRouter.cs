using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using RvtDevHarness.Cli;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Mcp
{
    /// <summary>The selectors one tool call carried. All null means "the caller did not choose".</summary>
    public sealed class SessionSelector
    {
        public static readonly SessionSelector None = new SessionSelector(null, null, null);

        public string? Session { get; }
        public int? Pid { get; }
        public string? RevitVersion { get; }

        public SessionSelector(string? session, int? pid, string? revitVersion)
        {
            Session = string.IsNullOrWhiteSpace(session) ? null : session!.Trim();
            Pid = pid;
            RevitVersion = string.IsNullOrWhiteSpace(revitVersion) ? null : revitVersion!.Trim();
        }
    }

    /// <summary>The session a call goes to, or a refusal the agent can act on.</summary>
    public sealed class SessionChoice
    {
        public const string NoRevit = "no-revit";
        public const string McpOff = "mcp-off";
        public const string SessionGone = "session-gone";
        public const string SessionChanged = "session-changed";
        public const string SessionMismatch = "session-mismatch";
        public const string AmbiguousSession = "ambiguous-session";
        public const string BadArguments = "bad-arguments";

        public SessionEntry? Entry { get; }
        public string? Code { get; }
        public string? Message { get; }

        private SessionChoice(SessionEntry? entry, string? code, string? message)
        {
            Entry = entry;
            Code = code;
            Message = message;
        }

        public static SessionChoice Use(SessionEntry entry) => new SessionChoice(entry, null, null);

        public static SessionChoice Refuse(string code, string message) => new SessionChoice(null, code, message);

        public int ExitCode => Code == null ? ExitCodes.Ok : Code == NoRevit ? ExitCodes.NoRevit : ExitCodes.UsageOrConfig;
    }

    /// <summary>
    /// Decides which session a bridged call goes to. Pure: it sees only the directory listing, the caller's
    /// selectors and which sessions this bridge has used. It never guesses between sessions and never falls back
    /// from a named session to another one.
    /// </summary>
    public static class SessionRouter
    {
        /// <param name="all">The directory listing.</param>
        /// <param name="selector">What the caller asked for.</param>
        /// <param name="pinnedPid">The bridge's <c>--pid</c>, or null.</param>
        /// <param name="mayChange">False only for tools marked read-only.</param>
        /// <param name="used">Ids of the sessions this bridge has already sent calls to.</param>
        public static SessionChoice Choose(
            IReadOnlyList<SessionEntry> all,
            SessionSelector selector,
            int? pinnedPid,
            bool mayChange,
            IReadOnlyCollection<string> used)
        {
            if (all.Count == 0)
            {
                return SessionChoice.Refuse(SessionChoice.NoRevit, BridgeCore.NotActiveMessage("no Revit is running"));
            }

            var named = selector.Session != null || selector.Pid.HasValue;
            if (named)
            {
                return ChooseNamed(all, selector, pinnedPid);
            }

            var pool = all
                .Where(e => pinnedPid == null || e.Pid == pinnedPid.Value)
                .Where(e => selector.RevitVersion == null || e.RevitVersion == selector.RevitVersion)
                .ToList();
            var on = pool.Where(e => e.McpOn).ToList();

            if (on.Count == 0)
            {
                var scope = pinnedPid.HasValue ? " for the pinned Revit pid " + Text(pinnedPid.Value)
                    : selector.RevitVersion != null ? " for Revit " + SessionId.Echo(selector.RevitVersion)
                    : string.Empty;
                return SessionChoice.Refuse(
                    SessionChoice.McpOff, BridgeCore.NotActiveMessage("no running session" + scope + " has its MCP server on"));
            }

            if (on.Count > 1)
            {
                return SessionChoice.Refuse(
                    SessionChoice.AmbiguousSession,
                    "Several Revit sessions are available and this call did not say which one, so nothing was run. " +
                    "Pass 'session' with one of these ids; if it is not clear which one the user means, ask:\n" + Lines(on));
            }

            var only = on[0];
            var unknown = mayChange
                ? all.Where(e => e.Unreadable && (pinnedPid == null || e.Pid == pinnedPid.Value)).ToList()
                : new List<SessionEntry>();
            if (unknown.Count > 0)
            {
                return SessionChoice.Refuse(
                    SessionChoice.AmbiguousSession,
                    "Another Revit is running whose session file could not be read, so it is not certain that only one session is " +
                    "available. Nothing was run. Pass 'session' with the id you mean:\n" + Lines(on.Concat(unknown)));
            }

            if (mayChange && used.Any(id => !string.Equals(id, only.Id, StringComparison.Ordinal)))
            {
                return SessionChoice.Refuse(
                    SessionChoice.SessionChanged,
                    "Only one Revit session is available now, but it is not the only one this connection has used, so nothing " +
                    "was run. If this is the session you mean, pass it as 'session':\n" + Lines(on));
            }

            return SessionChoice.Use(only);
        }

        private static SessionChoice ChooseNamed(IReadOnlyList<SessionEntry> all, SessionSelector selector, int? pinnedPid)
        {
            var entry = selector.Session != null
                ? all.FirstOrDefault(e => e.Id != null && string.Equals(e.Id, selector.Session, StringComparison.OrdinalIgnoreCase))
                : all.FirstOrDefault(e => e.Pid == selector.Pid!.Value);

            if (entry == null)
            {
                var asked = selector.Session != null
                    ? "session '" + SessionId.Echo(selector.Session) + "'"
                    : "pid " + Text(selector.Pid!.Value);
                return SessionChoice.Refuse(
                    SessionChoice.SessionGone,
                    "There is no running Revit with " + asked + "; it was closed or restarted, or the value is wrong. " +
                    "Nothing was run. Running now:\n" + Lines(all));
            }

            var name = entry.Id ?? "pid " + Text(entry.Pid);
            if ((selector.Pid.HasValue && selector.Pid.Value != entry.Pid) ||
                (selector.RevitVersion != null && entry.RevitVersion != selector.RevitVersion))
            {
                return SessionChoice.Refuse(
                    SessionChoice.SessionMismatch,
                    "The arguments name different sessions: " + entry.Describe(hideTitleWhenMcpOff: true) +
                    " does not match the 'pid' or 'revitVersion' also given. Pass only 'session'. Nothing was run.");
            }

            if (pinnedPid.HasValue && entry.Pid != pinnedPid.Value)
            {
                return SessionChoice.Refuse(
                    SessionChoice.SessionMismatch,
                    "This connection is configured with --pid " + Text(pinnedPid.Value) + " and cannot use " + name +
                    ". Ask the user to remove --pid from the MCP client configuration. Nothing was run.");
            }

            if (!entry.McpOn)
            {
                return SessionChoice.Refuse(
                    SessionChoice.McpOff,
                    "The MCP server of session " + name + " is not active. Ask the user to click 'MCP Server' on the RvtDevHarness " +
                    "ribbon in that Revit. Nothing was run.");
            }

            return SessionChoice.Use(entry);
        }

        private static string Lines(IEnumerable<SessionEntry> entries) =>
            string.Join("\n", entries.Select(e => "  " + e.Describe(hideTitleWhenMcpOff: true)));

        private static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);
    }
}
