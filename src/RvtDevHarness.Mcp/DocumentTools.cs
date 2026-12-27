using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using RvtDevHarness.Cli.Commands;

namespace RvtDevHarness.Mcp
{
    /// <summary>
    /// Document navigation in the live Revit session: a thin façade over <c>rvtharness doc
    /// &lt;list|recent|open|switch|close&gt;</c> (WP-DOC), run in-process like <see cref="HarnessTools"/>.
    /// The "exactly one target" rule is checked here first and refused with exit 7 without running the CLI;
    /// the CLI and the core repeat every check, and the core owns the gate decision.
    /// </summary>
    [McpServerToolType]
    public sealed class DocumentTools
    {
        private const int UsageExitCode = RvtDevHarness.Protocol.ExitCodes.UsageOrConfig;

        private const string RefusalNote =
            " When the harness refuses, error.name says why (e.g. not-found): act on the message instead of retrying.";

        private const string SessionChangeNote =
            " This CHANGES THE USER'S REVIT SESSION and needs the transaction gate open, which only the user can do.";

        [McpServerTool(Name = "revit_doc_list", ReadOnly = true, Destructive = false, OpenWorld = false,
            UseStructuredContent = true, OutputSchemaType = typeof(ToolEnvelope))]
        [Description("Lists every document open in the live Revit session with its title, path, and whether it is " +
                     "active, workshared, modified (unsaved changes) or linked. Start here before revit_doc_switch or " +
                     "revit_doc_close. Read-only; works while the transaction gate is closed." + RefusalNote)]
        public static CallToolResult RevitDocList(
            CliToolRunner runner,
            [Description(HarnessTools.SessionParameter)] string? session = null,
            [Description("Timeout in seconds (default 60).")] int? timeoutSeconds = null)
        {
            return CliToolRunner.ToCallToolResult(
                runner.Run(new DocCommand(), DocumentToolArgs.List(timeoutSeconds, session), null, toolName: "revit_doc_list"));
        }

        [McpServerTool(Name = "revit_doc_recent", ReadOnly = true, Destructive = false, OpenWorld = false,
            UseStructuredContent = true, OutputSchemaType = typeof(ToolEnvelope))]
        [Description("Lists Revit's recent-files list for the running Revit version, each entry with a 1-based index " +
                     "and whether the file still exists. Pass an index to revit_doc_open's 'index' to open that file. " +
                     "Revit may only rewrite this list when it exits, so files opened in the current session can be " +
                     "missing from it. Read-only; works while the transaction gate is closed." + RefusalNote)]
        public static CallToolResult RevitDocRecent(
            CliToolRunner runner,
            [Description(HarnessTools.SessionParameter)] string? session = null,
            [Description("Timeout in seconds (default 60).")] int? timeoutSeconds = null)
        {
            return CliToolRunner.ToCallToolResult(
                runner.Run(new DocCommand(), DocumentToolArgs.Recent(timeoutSeconds, session), null, toolName: "revit_doc_recent"));
        }

        [McpServerTool(Name = "revit_doc_open", Destructive = false, OpenWorld = false,
            UseStructuredContent = true, OutputSchemaType = typeof(ToolEnvelope))]
        [Description("Opens a Revit file (.rvt, .rfa, .rte, .rft) in the live session and makes it the active " +
                     "document; a file that is already open is just reported. Give exactly one of 'path' or 'index'." +
                     SessionChangeNote +
                     " Refuses central models (open a local copy instead) and files saved by a later Revit version. " +
                     "Revit's own dialogs (upgrade, missing links) may appear during the open and need the human: a " +
                     "timeout then means ask the human to check Revit, not retry." + RefusalNote)]
        public static CallToolResult RevitDocOpen(
            CliToolRunner runner,
            [Description("Absolute path to the .rvt/.rfa/.rte/.rft file to open. Give this or 'index', not both.")] string? path = null,
            [Description("1-based index into revit_doc_recent's list. Give this or 'path', not both.")] int? index = null,
            [Description(HarnessTools.SessionParameter)] string? session = null,
            [Description("Timeout in seconds (default 300).")] int? timeoutSeconds = null)
        {
            if (!DocumentToolArgs.TryValidateOpen(path, index, out var error))
            {
                return CliToolRunner.ToCallToolResult(new ToolOutcome(UsageExitCode, string.Empty, error!));
            }
            return CliToolRunner.ToCallToolResult(
                runner.Run(new DocCommand(), DocumentToolArgs.Open(path, index, timeoutSeconds, session), null, toolName: "revit_doc_open"));
        }

        [McpServerTool(Name = "revit_doc_switch", Destructive = false, OpenWorld = false,
            UseStructuredContent = true, OutputSchemaType = typeof(ToolEnvelope))]
        [Description("Makes an already-open document the active one (see revit_doc_list). Give exactly one of 'path' " +
                     "or 'title'; a title shared by several open documents is refused as ambiguous (use 'path'). " +
                     "Switching to the document that is already active changes nothing." +
                     SessionChangeNote + RefusalNote)]
        public static CallToolResult RevitDocSwitch(
            CliToolRunner runner,
            [Description("Absolute path of the open document to activate. Give this or 'title', not both.")] string? path = null,
            [Description("Exact title of the open document to activate, as revit_doc_list reports it. Give this or 'path', not both.")] string? title = null,
            [Description(HarnessTools.SessionParameter)] string? session = null,
            [Description("Timeout in seconds (default 60).")] int? timeoutSeconds = null)
        {
            if (!DocumentToolArgs.TryValidatePathOrTitle("revit_doc_switch", path, title, out var error))
            {
                return CliToolRunner.ToCallToolResult(new ToolOutcome(UsageExitCode, string.Empty, error!));
            }
            return CliToolRunner.ToCallToolResult(
                runner.Run(new DocCommand(), DocumentToolArgs.Switch(path, title, timeoutSeconds, session), null, toolName: "revit_doc_switch"));
        }

        [McpServerTool(Name = "revit_doc_close", Destructive = false, OpenWorld = false,
            UseStructuredContent = true, OutputSchemaType = typeof(ToolEnvelope))]
        [Description("Closes an open document WITHOUT SAVING. Give exactly one of 'path' or 'title'. Refuses the " +
                     "active document (call revit_doc_switch to another document first) and any document with unsaved " +
                     "changes (it is never saved and never discarded; ask the human)." +
                     SessionChangeNote + RefusalNote)]
        public static CallToolResult RevitDocClose(
            CliToolRunner runner,
            [Description("Absolute path of the open document to close. Give this or 'title', not both.")] string? path = null,
            [Description("Exact title of the open document to close, as revit_doc_list reports it. Give this or 'path', not both.")] string? title = null,
            [Description(HarnessTools.SessionParameter)] string? session = null,
            [Description("Timeout in seconds (default 60).")] int? timeoutSeconds = null)
        {
            if (!DocumentToolArgs.TryValidatePathOrTitle("revit_doc_close", path, title, out var error))
            {
                return CliToolRunner.ToCallToolResult(new ToolOutcome(UsageExitCode, string.Empty, error!));
            }
            return CliToolRunner.ToCallToolResult(
                runner.Run(new DocCommand(), DocumentToolArgs.Close(path, title, timeoutSeconds, session), null, toolName: "revit_doc_close"));
        }
    }

    /// <summary>
    /// Builds the <c>rvtharness doc</c> argument vectors: always <c>doc &lt;verb&gt; --json</c>, then the target,
    /// then <c>--timeout</c> and <c>--session</c>. A null or blank <c>path</c>/<c>title</c> counts as absent. The builders
    /// themselves do not rewrite or check a path; the <c>revit_doc_*</c> tools refuse a relative (non-fully-qualified)
    /// path with exit 7 in <see cref="TryValidateOpen"/>/<see cref="TryValidatePathOrTitle"/> before any builder is
    /// reached, because the CLI would resolve it against the MCP server's working directory (the server is spawned
    /// by Revit), not the agent's.
    /// </summary>
    public static class DocumentToolArgs
    {
        public static string[] List(int? timeoutSeconds, string? session = null) => Build("list", null, null, null, timeoutSeconds, session);

        public static string[] Recent(int? timeoutSeconds, string? session = null) => Build("recent", null, null, null, timeoutSeconds, session);

        public static string[] Open(string? path, int? index, int? timeoutSeconds, string? session = null) =>
            Build("open", path, index, null, timeoutSeconds, session);

        public static string[] Switch(string? path, string? title, int? timeoutSeconds, string? session = null) =>
            Build("switch", path, null, title, timeoutSeconds, session);

        public static string[] Close(string? path, string? title, int? timeoutSeconds, string? session = null) =>
            Build("close", path, null, title, timeoutSeconds, session);

        public static bool TryValidateOpen(string? path, int? index, out string? error)
        {
            error = null;
            if (Present(path) == index.HasValue)
            {
                error = "revit_doc_open needs exactly one of 'path' or 'index'.";
                return false;
            }
            return TryValidateAbsolute("revit_doc_open", path, out error);
        }

        public static bool TryValidatePathOrTitle(string toolName, string? path, string? title, out string? error)
        {
            error = null;
            if (Present(path) == Present(title))
            {
                error = toolName + " needs exactly one of 'path' or 'title'.";
                return false;
            }
            return TryValidateAbsolute(toolName, path, out error);
        }

        /// <summary>A present path must be fully qualified (audit M4); a relative one would resolve in the wrong cwd.</summary>
        private static bool TryValidateAbsolute(string toolName, string? path, out string? error)
        {
            error = null;
            if (Present(path) && !System.IO.Path.IsPathFullyQualified(path!))
            {
                error = toolName + ": path must be absolute (got '" + path + "').";
                return false;
            }
            return true;
        }

        private static string[] Build(string verb, string? path, int? index, string? title, int? timeoutSeconds, string? session)
        {
            var args = new List<string> { "doc", verb, "--json" };
            if (Present(path)) { args.Add("--path"); args.Add(path!); }
            if (index.HasValue) { args.Add("--index"); args.Add(Text(index.Value)); }
            if (Present(title)) { args.Add("--title"); args.Add(title!); }
            if (timeoutSeconds.HasValue) { args.Add("--timeout"); args.Add(Text(timeoutSeconds.Value)); }
            if (Present(session)) { args.Add("--session"); args.Add(session!.Trim()); }
            return args.ToArray();
        }

        private static bool Present(string? value) => !string.IsNullOrWhiteSpace(value);

        private static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);
    }
}
