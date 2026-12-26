using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using RvtDevHarness.Cli;

namespace RvtDevHarness.Mcp
{
    /// <summary>Finds an argument a tool does not have, so that a call which would not do what it says is refused.</summary>
    internal static class ToolArguments
    {
        /// <summary>The bridge's check, made before it chooses a session. Its own <c>repo</c> is allowed.</summary>
        public static string? Problem(string tool, StaticCatalog catalog, IDictionary<string, JsonElement>? args)
        {
            foreach (var key in args?.Keys ?? Enumerable.Empty<string>())
            {
                // A tool the catalog does not know declares everything; a misspelled selector is still refused there.
                var meant = MeantBy(key);
                if (key != BridgeCore.RepoArgument && (!catalog.Declares(tool, key) || (!catalog.ToolNames().Contains(tool) && meant != null && meant != key)))
                {
                    return Text(tool, key, meant);
                }
            }
            return null;
        }

        /// <summary>
        /// The server's check. A bridge also sends <c>repo</c>, and the <c>pid</c> of the session it chose for servers that
        /// do not know <c>session</c> yet. A pid that names another Revit is refused; one alone, with nothing to compare it
        /// with, is refused too, because this server would ignore it.
        /// </summary>
        public static (string Code, string Message)? Problem(Tool? tool, IDictionary<string, JsonElement>? args, int? pinnedPid)
        {
            if (tool == null || args == null || !tool.InputSchema.TryGetProperty("properties", out var properties))
            {
                return null;
            }

            foreach (var pair in args)
            {
                if (pair.Key == BridgeCore.RepoArgument || properties.TryGetProperty(pair.Key, out _))
                {
                    continue;
                }

                if (pair.Key == BridgeCore.PidArgument && pair.Value.ValueKind == JsonValueKind.Number && pair.Value.TryGetInt32(out var pid))
                {
                    if (pid == pinnedPid || (pinnedPid == null && args.ContainsKey(BridgeCore.SessionArgument)))
                    {
                        continue;
                    }
                    if (pinnedPid != null)
                    {
                        return (SessionChoice.SessionMismatch,
                            $"This MCP server belongs to the Revit with pid {pinnedPid.Value.ToString(CultureInfo.InvariantCulture)}, not the one " +
                            $"this call names. Call {SessionListing.ToolName} and pass 'session'. Nothing was run.");
                    }
                }
                return (SessionChoice.BadArguments, Text(tool.Name, pair.Key, MeantBy(pair.Key)));
            }
            return null;
        }

        private static string Text(string tool, string key, string? meant) =>
            $"{tool} has no argument '{SessionId.Echo(key)}'" +
            (meant != null ? $"; did you mean '{meant}'? It takes an id from {SessionListing.ToolName}" : string.Empty) +
            ". Nothing was run.";

        /// <summary>Every way of naming a Revit now goes through <c>session</c>.</summary>
        private static string? MeantBy(string key)
        {
            switch (key.Replace("_", string.Empty).Replace("-", string.Empty).ToLowerInvariant())
            {
                case "session":
                case "sessionid":
                case "pid":
                case "revitpid":
                case "processid":
                case "revitversion":
                case "revityear":
                    return BridgeCore.SessionArgument;
                default:
                    return null;
            }
        }
    }
}
