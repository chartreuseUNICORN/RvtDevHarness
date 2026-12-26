using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace RvtDevHarness.Mcp
{
    /// <summary>
    /// Which of the two paths <c>revit_eval</c> takes. Pure, so the rule an agent depends on - "a closed
    /// gate is not an error any more, it is a preview" - is pinned by a test rather than by reading code.
    /// </summary>
    public static class EvalPreviewDecision
    {
        /// <summary>True when the snippet should be applied straight away; false when it should be previewed.</summary>
        public static bool Decide(bool gateOpen, bool previewRequested)
        {
            return gateOpen && !previewRequested;
        }
    }

    /// <summary>
    /// The fields of one <c>rvtharness preview --json</c> response the MCP surface reports on. Parsed
    /// leniently: an unreadable or non-preview payload yields <c>null</c> and the caller falls back to the
    /// verb's raw stdout, so a CLI shape change degrades instead of throwing.
    /// </summary>
    public sealed class PreviewSummary
    {
        public string ChangeSetId { get; set; } = string.Empty;
        public string State { get; set; } = string.Empty;
        public string Label { get; set; } = string.Empty;
        public long OptionIndex { get; set; }
        public long OptionCount { get; set; }
        public long Added { get; set; }
        public long Modified { get; set; }
        public long Deleted { get; set; }
        public string Overlay { get; set; } = string.Empty;
        public long Triangles { get; set; }
        public List<string> Failures { get; } = new List<string>();
        public string Message { get; set; } = string.Empty;

        /// <summary>Parses the single JSON object the preview verb writes to stdout; null when it cannot.</summary>
        public static PreviewSummary? Parse(string? stdout)
        {
            if (string.IsNullOrWhiteSpace(stdout))
            {
                return null;
            }

            try
            {
                using var document = JsonDocument.Parse(stdout!);
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    return null;
                }

                var summary = new PreviewSummary
                {
                    ChangeSetId = Text(root, "changeSetId"),
                    State = Text(root, "state"),
                    Label = Text(root, "label"),
                    OptionIndex = Number(root, "optionIndex"),
                    OptionCount = Number(root, "optionCount"),
                    Added = Number(root, "added"),
                    Modified = Number(root, "modified"),
                    Deleted = Number(root, "deleted"),
                    Overlay = Text(root, "overlay"),
                    Triangles = Number(root, "triangles"),
                    Message = Text(root, "message"),
                };

                if (root.TryGetProperty("failures", out var failures) && failures.ValueKind == JsonValueKind.Array)
                {
                    foreach (var failure in failures.EnumerateArray())
                    {
                        if (failure.ValueKind == JsonValueKind.String)
                        {
                            summary.Failures.Add(failure.GetString() ?? string.Empty);
                        }
                    }
                }

                // A payload with no state at all is some other verb's JSON (or an error bag): not a preview.
                return summary.State.Length == 0 ? null : summary;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static string Text(JsonElement root, string name)
        {
            return root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString() ?? string.Empty
                : string.Empty;
        }

        private static long Number(JsonElement root, string name)
        {
            return root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number)
                ? number
                : 0;
        }
    }

    /// <summary>
    /// Turns preview JSON into what an MCP client actually reads: prose that tells the agent a human now
    /// owns the decision, plus the structured fields it should branch on. Pure and static - the tools do
    /// the I/O, this does the wording.
    /// </summary>
    public static class PreviewToolShaping
    {
        /// <summary>The instruction block that stops an agent from treating a preview as a failed eval.</summary>
        public static string EvalPreamble(bool gateOpen, bool previewRequested)
        {
            var reason = previewRequested
                ? "a preview was explicitly requested"
                : "the transaction gate is CLOSED";

            return
                $"This change was PREVIEWED, not applied, because {reason}. The proposed geometry is drawn " +
                "light blue at 80% transparency in Revit's active 3D view. Ask the human to review it and " +
                "click **Accept** or **Reject** on the RvtDevHarness options bar (under the ribbon), then call " +
                "harness_status and read pendingChange.state. Do not retry revit_eval for this change." +
                string.Empty;
        }

        /// <summary>The full <c>revit_eval</c> preview text: the preamble, then what the dry run produced.</summary>
        public static string EvalText(PreviewSummary? summary, string rawStdout, bool gateOpen, bool previewRequested)
        {
            var text = new StringBuilder();
            if (summary == null)
            {
                // No recognisable preview payload: say what happened and hand the agent the verb's own output.
                text.Append(EvalPreamble(gateOpen, previewRequested));
                text.Append(Environment.NewLine).Append(Environment.NewLine);
                text.Append(rawStdout ?? string.Empty);
                return text.ToString();
            }

            text.Append(PreambleFor(summary, gateOpen, previewRequested));
            text.Append(Environment.NewLine).Append(Environment.NewLine);
            AppendSummary(text, summary);
            return text.ToString();
        }

        /// <summary>One line per option for <c>revit_preview</c>: "2/3 taller-wall: awaiting-human +1 ~0 -0 ...".</summary>
        public static string OptionLine(int oneBasedIndex, int optionCount, string label, PreviewSummary? summary)
        {
            var line = new StringBuilder();
            line.Append(Num(oneBasedIndex)).Append('/').Append(Num(optionCount)).Append(' ');
            line.Append(string.IsNullOrWhiteSpace(label) ? "(unlabelled)" : label.Trim());

            if (summary == null)
            {
                line.Append(": no preview payload was returned");
                return line.ToString();
            }

            line.Append(": ").Append(summary.State);
            line.Append("  +").Append(Num(summary.Added))
                .Append(" ~").Append(Num(summary.Modified))
                .Append(" -").Append(Num(summary.Deleted));

            if (summary.Overlay.Length > 0)
            {
                line.Append("  overlay ").Append(summary.Overlay)
                    .Append(" (").Append(Num(summary.Triangles)).Append(" triangles)");
            }

            if (summary.ChangeSetId.Length > 0)
            {
                line.Append("  change set ").Append(summary.ChangeSetId);
            }

            foreach (var failure in summary.Failures)
            {
                line.Append(Environment.NewLine).Append("    failure: ").Append(failure);
            }

            return line.ToString();
        }

        /// <summary>What the agent should tell the human once a multi-option set is pending.</summary>
        public static string OptionsEpilogue(int optionCount)
        {
            var cycling = optionCount > 1
                ? "The human can cycle between the options with **<<** / **>>** on the " +
                  "RvtDevHarness options bar (under the ribbon); **Accept** commits whichever option is shown. "
                : string.Empty;

            return
                "Nothing has been applied to the model. The selected option is drawn light blue at 80% " +
                "transparency in Revit's active 3D view. " + cycling +
                "Ask the human to review and click **Accept** or **Reject**, then call " +
                "harness_status and read pendingChange.state.";
        }

        /// <summary>The structured fields the eval/preview paths add on top of exitCode/stdout/stderr.</summary>
        public static Dictionary<string, object?> EvalStructured(bool previewed, bool gateOpen, PreviewSummary? summary)
        {
            var extra = new Dictionary<string, object?>
            {
                ["previewed"] = previewed,
                ["gateOpen"] = gateOpen,
            };

            if (previewed)
            {
                extra["changeSetId"] = summary?.ChangeSetId ?? string.Empty;
                extra["state"] = summary?.State ?? string.Empty;
            }

            return extra;
        }

        /// <summary>One entry of <c>revit_preview</c>'s structured <c>options</c> array.</summary>
        public static Dictionary<string, object?> OptionStructured(
            string label, PreviewSummary? summary, IDictionary<string, object?>? feedback = null)
        {
            var option = new Dictionary<string, object?>
            {
                ["label"] = label,
                ["state"] = summary?.State ?? string.Empty,
                ["changeSetId"] = summary?.ChangeSetId ?? string.Empty,
                ["added"] = summary?.Added ?? 0,
                ["modified"] = summary?.Modified ?? 0,
                ["deleted"] = summary?.Deleted ?? 0,
                ["overlay"] = summary?.Overlay ?? string.Empty,
            };
            if (feedback != null && feedback.TryGetValue("diagnostics", out var diagnostics))
            {
                option["diagnostics"] = diagnostics;
            }
            return option;
        }

        /// <summary>
        /// Only <c>awaiting-human</c> leaves something pending; a refused or empty dry run needs no human,
        /// and telling the agent to go fetch one would strand the conversation.
        /// </summary>
        private static string PreambleFor(PreviewSummary summary, bool gateOpen, bool previewRequested)
        {
            switch (summary.State)
            {
                case "previewed-refused":
                    return
                        "This change was PREVIEWED, not applied, and Revit REFUSED it during the dry run - " +
                        "see the failures below. Nothing is pending and no overlay was drawn; fix the snippet " +
                        "and preview again.";
                case "previewed-empty":
                    return
                        "This change was PREVIEWED, not applied, and it changed nothing: the dry run added, " +
                        "modified and deleted no elements. Nothing is pending and no overlay was drawn.";
                default:
                    return EvalPreamble(gateOpen, previewRequested);
            }
        }

        private static void AppendSummary(StringBuilder text, PreviewSummary summary)
        {
            text.Append("State: ").Append(summary.State).Append(Environment.NewLine);

            if (summary.ChangeSetId.Length > 0)
            {
                text.Append("Change set: ").Append(summary.ChangeSetId)
                    .Append(" (option ").Append(Num(summary.OptionIndex + 1))
                    .Append('/').Append(Num(summary.OptionCount))
                    .Append(", \"").Append(summary.Label).Append("\")")
                    .Append(Environment.NewLine);
            }

            text.Append("Added ").Append(Num(summary.Added))
                .Append("  Modified ").Append(Num(summary.Modified))
                .Append("  Deleted ").Append(Num(summary.Deleted))
                .Append(Environment.NewLine);

            if (summary.Overlay.Length > 0)
            {
                text.Append("Overlay: ").Append(summary.Overlay)
                    .Append(" (").Append(Num(summary.Triangles)).Append(" triangles)")
                    .Append(Environment.NewLine);
            }

            if (summary.Failures.Count > 0)
            {
                text.Append("Failures:").Append(Environment.NewLine);
                foreach (var failure in summary.Failures)
                {
                    text.Append("  ").Append(failure).Append(Environment.NewLine);
                }
            }

            text.Append("Message:").Append(Environment.NewLine).Append(summary.Message);
        }

        private static string Num(long value) => value.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Reads the one field of <c>rvtharness status --json</c> the eval flow branches on.</summary>
    public static class StatusJson
    {
        /// <summary>
        /// <c>gateOpen</c> lives on the SELECTED session (the status payload also lists every candidate).
        /// Null when the status payload has no selected session, no ping, or is unreadable - the caller
        /// treats that as "cannot apply", which routes to a preview rather than to a guess.
        /// </summary>
        public static bool? ReadGateOpen(string? statusStdout)
        {
            if (string.IsNullOrWhiteSpace(statusStdout))
            {
                return null;
            }

            try
            {
                using var document = JsonDocument.Parse(statusStdout!);
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                {
                    return null;
                }

                if (!document.RootElement.TryGetProperty("selected", out var selected) ||
                    selected.ValueKind != JsonValueKind.Object)
                {
                    return null;
                }

                if (!selected.TryGetProperty("gateOpen", out var gateOpen))
                {
                    return null;
                }

                return gateOpen.ValueKind switch
                {
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    _ => (bool?)null,
                };
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }
}
