using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Mcp
{
    /// <summary>
    /// The full text of recent results that were too long to return at once, so an agent reads the rest without running
    /// the call again. In memory only: it ends with this process.
    /// </summary>
    internal sealed class ResultStore
    {
        /// <summary>One per process, because the tools that fill it are static.</summary>
        public static ResultStore Shared { get; } = new ResultStore();

        private const int MaxResults = 20;
        private const long MaxChars = 32 * 1024 * 1024;

        private readonly LinkedList<(string Id, string Text)> _results = new LinkedList<(string, string)>();

        /// <summary>Keeps a text and returns its id. The oldest ones make room.</summary>
        public string Add(string text)
        {
            var id = Guid.NewGuid().ToString("N").Substring(0, 12);
            lock (_results)
            {
                _results.AddFirst((id, text));
                while (_results.Count > 1 && (_results.Count > MaxResults || _results.Sum(r => (long)r.Text.Length) > MaxChars))
                {
                    _results.RemoveLast();
                }
            }
            return id;
        }

        public string? Find(string? id)
        {
            lock (_results)
            {
                return _results.FirstOrDefault(r => r.Id == id).Text;
            }
        }
    }

    [McpServerToolType]
    public sealed class ResultTool
    {
        public const string ToolName = "harness_result";

        [McpServerTool(Name = ToolName, ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
            UseStructuredContent = true, OutputSchemaType = typeof(ToolEnvelope))]
        [Description("Reads more of a result that was too long to return at once. When a result has truncated=true, pass its " +
                     "result_id and next_offset. Runs nothing again. Only the last 20 long results are kept, until the MCP " +
                     "server stops.")]
        public static CallToolResult HarnessResult(
            [Description("The result_id of the truncated result.")] string result_id,
            [Description("Character to start from; a negative number counts from the end (-4000: the last 4000).")] int offset = 0,
            [Description(HarnessTools.SessionParameter)] string? session = null)
            => Read(ResultStore.Shared, result_id, offset) ??
               CliToolRunner.ToCallToolResult(new ToolOutcome(
                   ExitCodes.UsageOrConfig, string.Empty,
                   "No kept result has this id. It is too old, its MCP server restarted, or it came from another session. Run the call again."));

        /// <summary>One page of a kept result, or null when this process does not hold it.</summary>
        internal static CallToolResult? Read(ResultStore store, string? id, int offset)
        {
            var text = store.Find(id);
            if (text == null)
            {
                return null;
            }

            var start = offset < 0 ? Math.Max(0, text.Length + offset) : Math.Min(text.Length, offset);
            if (start > 0 && start < text.Length && char.IsLowSurrogate(text[start]))
            {
                start++;
            }

            var (page, more) = HarnessToolResult.CapUtf8(text.Substring(start), CliToolRunner.MaxOutputBytes);
            var end = start + page.Length;
            var extra = new Dictionary<string, object?>
            {
                ["result_id"] = id,
                ["offset"] = start,
                ["total_length"] = text.Length,
            };
            if (more)
            {
                extra["truncated"] = true;
                extra["next_offset"] = end;
                extra["next"] = "Pass offset=" + end.ToString(CultureInfo.InvariantCulture) + " for more.";
            }
            return CliToolRunner.ToCallToolResult(new ToolOutcome(ExitCodes.Ok, page, string.Empty), null, extra);
        }
    }
}
