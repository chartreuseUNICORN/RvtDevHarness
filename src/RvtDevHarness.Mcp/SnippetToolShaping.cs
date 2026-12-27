using System;
using System.Collections.Generic;
using System.Text.Json;
using ModelContextProtocol.Protocol;

namespace RvtDevHarness.Mcp
{
    /// <summary>
    /// Shapes what <c>query</c>, <c>eval</c> and <c>preview</c> print as JSON: the snippet's own answer becomes the
    /// output, and what the compiler, the code and Revit reported becomes fields beside it.
    /// </summary>
    public static class SnippetToolShaping
    {
        private static readonly string[] FeedbackFields = { "change", "diagnostics", "total", "next" };

        /// <param name="output">Replaces the snippet's answer, for a tool that words its own.</param>
        public static CallToolResult Result(ToolOutcome outcome, string? output = null, IDictionary<string, object?>? extra = null)
        {
            if (!TryRead(outcome.Stdout, out var json))
            {
                // Refused before anything was compiled: the reason is in the verb's error text.
                return CliToolRunner.ToCallToolResult(outcome, output, extra);
            }

            var feedback = Feedback(json);
            var fields = extra == null ? new Dictionary<string, object?>() : new Dictionary<string, object?>(extra);
            foreach (var pair in feedback)
            {
                fields[pair.Key] = pair.Value;
            }

            // A clean query has nothing to add to its answer; 'next' has a text line of its own.
            var shown = new Dictionary<string, object?>(feedback);
            shown.Remove("next");
            var worthText = json.TryGetProperty("kind", out var kind) && kind.GetString() == "eval" || shown.ContainsKey("diagnostics");
            return CliToolRunner.ToCallToolResult(
                outcome, output ?? Answer(json), fields, worthText && shown.Count > 0 ? JsonSerializer.Serialize(shown) : null);
        }

        /// <summary>The feedback fields that say something; an empty list or a null is left out.</summary>
        internal static Dictionary<string, object?> Feedback(string stdout) =>
            TryRead(stdout, out var json) ? Feedback(json) : new Dictionary<string, object?>();

        private static Dictionary<string, object?> Feedback(JsonElement json)
        {
            var fields = new Dictionary<string, object?>();
            var clean = !json.TryGetProperty("diagnostics", out var diagnostics) || diagnostics.ValueKind != JsonValueKind.Array ||
                diagnostics.GetArrayLength() == 0;
            foreach (var name in FeedbackFields)
            {
                if (json.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null &&
                    !(clean && (name == "diagnostics" || name == "total")))
                {
                    fields[name] = value;
                }
            }
            return fields;
        }

        private static string Answer(JsonElement json)
        {
            foreach (var name in new[] { "output", "message", "errorStack", "errorMessage", "transportProblem" })
            {
                if (json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString()!.Length > 0)
                {
                    return value.GetString()!;
                }
            }
            return string.Empty;
        }

        private static bool TryRead(string stdout, out JsonElement json)
        {
            json = default;
            if (!stdout.StartsWith("{", StringComparison.Ordinal))
            {
                return false;
            }
            try
            {
                using var document = JsonDocument.Parse(stdout);
                json = document.RootElement.Clone();
                return true;
            }
            catch (JsonException)
            {
                return false;
            }
        }
    }
}
