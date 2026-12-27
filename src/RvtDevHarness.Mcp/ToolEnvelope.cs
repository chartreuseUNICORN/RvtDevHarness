using System.Collections.Generic;
using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Mcp
{
    /// <summary>
    /// The fields every tool result carries in its structured content, published as each tool's output schema. Tools
    /// add fields of their own, so the schema never forbids others. Built by <see cref="CliToolRunner"/>.
    /// </summary>
    public sealed class ToolEnvelope
    {
        [JsonPropertyName("ok"), JsonRequired]
        public bool Ok { get; set; }

        [JsonPropertyName("exitCode"), JsonRequired]
        public int ExitCode { get; set; }

        [JsonPropertyName("exitName")]
        public string? ExitName { get; set; }

        [JsonPropertyName("output"), Description("What the tool returned.")]
        public string? Output { get; set; }

        [JsonPropertyName("stderr"), Description("Warnings and error text beside the output.")]
        public string? Stderr { get; set; }

        [JsonPropertyName("error"), Description("Null when ok.")]
        public ToolError? Error { get; set; }

        [JsonPropertyName("next"), Description("What to do now, when something is needed.")]
        public string? Next { get; set; }

        [JsonPropertyName("truncated"), Description("The output was cut; read the rest with harness_result.")]
        public bool Truncated { get; set; }

        [JsonPropertyName("result_id")]
        public string? ResultId { get; set; }

        [JsonPropertyName("next_offset")]
        public int? NextOffset { get; set; }

        [JsonPropertyName("total_length")]
        public int? TotalLength { get; set; }

        [JsonPropertyName("session"), Description("The Revit session the call ran in.")]
        public string? Session { get; set; }

        [JsonPropertyName("change"), Description("For code that ran in Revit: kept, rolled_back, none or unknown.")]
        public string? Change { get; set; }

        [JsonPropertyName("diagnostics"), Description("Compile errors, exceptions and Revit warnings or errors, worst first.")]
        public List<ToolDiagnostic>? Diagnostics { get; set; }
    }

    public sealed class ToolError
    {
        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("retry"), Description("after_fix, after_user (the user must act first) or later.")]
        public string? Retry { get; set; }
    }

    public sealed class ToolDiagnostic
    {
        [JsonPropertyName("stage"), Description("compile, exception or revit.")]
        public string? Stage { get; set; }

        [JsonPropertyName("severity"), Description("error or warning.")]
        public string? Severity { get; set; }

        [JsonPropertyName("code")]
        public string? Code { get; set; }

        [JsonPropertyName("message")]
        public string? Message { get; set; }

        [JsonPropertyName("line"), Description("Line of the snippet you sent.")]
        public int? Line { get; set; }

        [JsonPropertyName("element_ids")]
        public List<long>? ElementIds { get; set; }

        [JsonPropertyName("count")]
        public int? Count { get; set; }
    }

    /// <summary>What to call a failure, whether calling again can help, and the step that comes first.</summary>
    internal sealed class ErrorGuide
    {
        private const string AfterFix = "after_fix";
        private const string AfterUser = "after_user";
        private const string Later = "later";

        public string Name { get; }
        public string Retry { get; }
        public string? Next { get; }

        private ErrorGuide(string name, string retry, string? next)
        {
            Name = name;
            Retry = retry;
            Next = next;
        }

        /// <param name="code">The specific error code, when there is one; it names the error better than the exit code.</param>
        public static ErrorGuide For(int exitCode, string? code)
        {
            // The bridge's own refusals already say what to do in their message.
            switch (code)
            {
                case SessionChoice.McpOff:
                case SessionChoice.NoRevit:
                case "mcp-unreachable":
                    return new ErrorGuide(code, AfterUser, null);
                case SessionChoice.SessionGone:
                case SessionChoice.SessionChanged:
                case SessionChoice.SessionMismatch:
                case SessionChoice.AmbiguousSession:
                case SessionChoice.BadArguments:
                case "not-in-api":
                    return new ErrorGuide(code, AfterFix, null);
                case ErrorCodes.NoCore:
                    return new ErrorGuide(code, AfterFix, "Call harness_reload_core, then try again. No Revit restart is needed.");
            }

            switch (exitCode)
            {
                case ExitCodes.NoRevit:
                    return new ErrorGuide(code ?? "no-revit", AfterUser, "Ask the user to start Revit.");
                case ExitCodes.NoShimPipe:
                    return new ErrorGuide(code ?? "no-shim", AfterUser,
                        "The harness add-in is not answering in Revit. Ask the user to check that it loaded, or to restart Revit.");
                case ExitCodes.ShimStale:
                    return new ErrorGuide(code ?? "shim-stale", AfterUser, "Ask the user to restart Revit so that it loads the current add-in.");
                case ExitCodes.BusyOrTimeout:
                    return new ErrorGuide(code ?? "busy", Later,
                        "Revit is busy, or a dialog in it is waiting: ask the user to look. If this call could change the model, check the " +
                        "model before repeating it.");
                case ExitCodes.StaleImplLoad:
                    return new ErrorGuide(code ?? "stale-load", Later,
                        "Revit ran an older build of this code. Check the model if the code changes it, then run it once more; if it happens again, tell the user.");
                case ExitCodes.UsageOrConfig:
                    return new ErrorGuide(code ?? "bad-arguments", AfterFix, "Nothing was run. Correct what the message names.");
                case ExitCodes.GateClosed:
                    return new ErrorGuide(code ?? ErrorCodes.GateClosed, AfterUser,
                        "Ask the user to click 'Gate CLOSED' on the RvtDevHarness ribbon. Only they can open the gate.");
                case ExitCodes.CoreContractMismatch:
                    return new ErrorGuide(code ?? ErrorCodes.ContractMismatch, AfterUser,
                        "Ask the user to reinstall the shim with Revit closed.");
                case ExitCodes.Unauthorized:
                    return new ErrorGuide(code ?? ErrorCodes.Unauthorized, AfterUser,
                        "The MCP server and the installed shim are different builds. Ask the user to update both and restart Revit.");
                case ExitCodes.PyHostUnavailable:
                    return new ErrorGuide(code ?? ErrorCodes.PyHostUnavailable, AfterUser, "No Python host is running in Revit.");
                default:
                    return new ErrorGuide(code ?? "failed", AfterFix, "Read the output for the cause; harness_logs may have more.");
            }
        }

        /// <summary>The error code in a verb's JSON output (<c>errorCode</c>, or <c>error.code</c> from <c>doc</c>), or null.</summary>
        public static string? CodeIn(string stdout)
        {
            if (!stdout.StartsWith("{", System.StringComparison.Ordinal))
            {
                return null;
            }
            try
            {
                using var document = JsonDocument.Parse(stdout);
                var root = document.RootElement;
                var found = root.TryGetProperty("errorCode", out var code) ||
                    (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object && error.TryGetProperty("code", out code));
                return found && code.ValueKind == JsonValueKind.String ? code.GetString() : null;
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }
}
