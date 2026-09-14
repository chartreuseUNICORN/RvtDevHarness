using System;
using System.Collections.Generic;
using System.Text;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Cli.Commands
{
    /// <summary>
    /// Pure builders for the three MCP client-config snippets <c>install-mcp</c> prints, plus the JSON
    /// pretty-printer used both for those snippets and for the files <c>--write-mcp-json</c> /
    /// <c>--write-desktop-config</c> merge into. Nothing here touches the filesystem, so every shape is
    /// directly assertable in a unit test.
    /// </summary>
    public static class McpConfigSnippets
    {
        /// <summary>The server key both client configs use for this harness.</summary>
        public const string ServerKey = "rvtharness";

        /// <summary>
        /// The portable spelling of the deployed exe for a checked-in project <c>.mcp.json</c>: Claude Code
        /// expands <c>${LOCALAPPDATA}</c>, so the same file works on any machine that ran
        /// <c>install-mcp</c>.
        /// </summary>
        public const string PortableExePath = "${LOCALAPPDATA}/RvtDevHarness/mcp/RvtDevHarness.Mcp.exe";

        /// <summary>
        /// The portable spelling of <c>--repo</c> for a checked-in project <c>.mcp.json</c>. Claude Code
        /// launches a project-scope stdio server with the project directory as its working directory and
        /// expands <c>${VAR:-default}</c> in <c>args</c>, so this resolves to the project root on every
        /// machine — where an absolute path would pin the committed file to whoever ran
        /// <c>install-mcp</c> last. The bridge turns the relative fallback into a full path itself.
        /// </summary>
        public const string PortableRepo = "${CLAUDE_PROJECT_DIR:-.}";

        /// <summary>
        /// The <c>mcpServers.rvtharness</c> value object: a stdio server invoking
        /// <paramref name="exePath"/> as <c>stdio --repo &lt;repo&gt;</c>.
        /// <paramref name="includeType"/> adds the <c>"type": "stdio"</c> key Claude Code's
        /// <c>.mcp.json</c> carries and Claude Desktop's config does not.
        /// </summary>
        public static Dictionary<string, object?> ServerEntry(string exePath, string repo, bool includeType)
        {
            var entry = new Dictionary<string, object?>(StringComparer.Ordinal);
            if (includeType)
            {
                entry["type"] = "stdio";
            }
            entry["command"] = exePath;
            entry["args"] = new List<object?> { "stdio", "--repo", repo };
            return entry;
        }

        /// <summary>
        /// Snippet 1 — the Claude Code project <c>.mcp.json</c> entry. Both the command and the repo are
        /// the portable spellings (<see cref="PortableExePath"/> / <see cref="PortableRepo"/>): this file
        /// is checked in and shared, so it must carry nothing machine-specific.
        /// </summary>
        public static string ProjectMcpJson()
        {
            var root = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["mcpServers"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    [ServerKey] = ServerEntry(PortableExePath, PortableRepo, includeType: true),
                },
            };
            return Pretty(root);
        }

        /// <summary>Snippet 2 — the Claude Code user-scope <c>claude mcp add</c> command line.</summary>
        public static string ClaudeCodeAddCommand(string exePath, string repo)
        {
            return "claude mcp add " + ServerKey + " -- \"" + exePath + "\" stdio --repo \"" + repo + "\"";
        }

        /// <summary>
        /// Snippet 3 — the fragment pasted into Claude Desktop's
        /// <c>%APPDATA%\Claude\claude_desktop_config.json</c> <c>mcpServers</c> object. Absolute exe path
        /// (Claude Desktop does not expand environment variables) and no <c>type</c> key.
        /// </summary>
        public static string DesktopConfigEntry(string exePath, string repo)
        {
            return "\"" + ServerKey + "\": { \"command\": " + JsonCodec.Serialize(exePath) +
                ", \"args\": [\"stdio\", \"--repo\", " + JsonCodec.Serialize(repo) + "] }";
        }

        /// <summary>Windows paths with forward slashes, which JSON configs read more comfortably.</summary>
        public static string ForwardSlashes(string path) => (path ?? string.Empty).Replace('\\', '/');

        /// <summary>
        /// Serializes <paramref name="value"/> with two-space indentation. Arrays whose elements are all
        /// scalars stay on one line (that is how both client configs spell <c>args</c>); everything else
        /// expands. Escaping is <see cref="JsonCodec"/>'s, so the output always round-trips.
        /// </summary>
        public static string Pretty(object? value)
        {
            var sb = new StringBuilder();
            WriteValue(sb, value, 0);
            return sb.ToString();
        }

        private static void WriteValue(StringBuilder sb, object? value, int indent)
        {
            switch (value)
            {
                case IDictionary<string, object?> obj:
                    WriteObject(sb, obj, indent);
                    break;
                case IList<object?> list:
                    WriteArray(sb, list, indent);
                    break;
                default:
                    sb.Append(JsonCodec.Serialize(value));
                    break;
            }
        }

        private static void WriteObject(StringBuilder sb, IDictionary<string, object?> obj, int indent)
        {
            if (obj.Count == 0)
            {
                sb.Append("{}");
                return;
            }

            sb.Append("{\n");
            var first = true;
            foreach (var kvp in obj)
            {
                if (!first)
                {
                    sb.Append(",\n");
                }
                first = false;
                Indent(sb, indent + 1);
                sb.Append(JsonCodec.Serialize(kvp.Key)).Append(": ");
                WriteValue(sb, kvp.Value, indent + 1);
            }
            sb.Append('\n');
            Indent(sb, indent);
            sb.Append('}');
        }

        private static void WriteArray(StringBuilder sb, IList<object?> list, int indent)
        {
            if (list.Count == 0)
            {
                sb.Append("[]");
                return;
            }

            var allScalar = true;
            foreach (var item in list)
            {
                if (item is IDictionary<string, object?> || item is IList<object?>)
                {
                    allScalar = false;
                    break;
                }
            }

            if (allScalar)
            {
                sb.Append('[');
                for (var i = 0; i < list.Count; i++)
                {
                    if (i > 0)
                    {
                        sb.Append(", ");
                    }
                    sb.Append(JsonCodec.Serialize(list[i]));
                }
                sb.Append(']');
                return;
            }

            sb.Append("[\n");
            for (var i = 0; i < list.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append(",\n");
                }
                Indent(sb, indent + 1);
                WriteValue(sb, list[i], indent + 1);
            }
            sb.Append('\n');
            Indent(sb, indent);
            sb.Append(']');
        }

        private static void Indent(StringBuilder sb, int levels) => sb.Append(' ', levels * 2);
    }
}
