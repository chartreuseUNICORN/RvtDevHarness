using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using RvtDevHarness.Cli.Commands;

namespace RvtDevHarness.Mcp
{
    /// <summary>
    /// The LLM-facing tool surface: a thin façade over the <c>rvtharness</c> CLI verbs, run in-process.
    /// Every tool returns the verb's stdout as text plus structured content carrying the CLI exit code,
    /// whose meanings are: 0 ok; 1 failure; 2 no Revit; 3 no shim pipe / no HTTP port; 4 shim stale
    /// (restart Revit); 5 busy or timeout; 6 stale impl load; 7 usage/config error or snippet refused by
    /// preflight; 8 transaction gate closed; 9 core contract mismatch.
    /// </summary>
    [McpServerToolType]
    public sealed class HarnessTools
    {
        private const string RepoDescription =
            "Absolute path of a directory containing hotreload.json; defaults to the server's --repo.";

        private const string ExitCodeTail =
            " Exit code in structuredContent: 0 ok; 2 no Revit; 3 no shim / no HTTP port; 5 busy or timed out " +
            "(a modal dialog may be blocking Revit's UI thread); 6 stale load; 7 usage/config error or preflight refusal; " +
            "8 transaction gate closed - a human must click \"Open Gate\" on the RvtDevHarness ribbon; 9 core contract mismatch.";

        private const string SnippetContract =
            "The snippet is C# - either a single expression or a block of statements. In scope: 'app' (UIApplication), " +
            "'uidoc' (UIDocument, may be null), 'doc' (Document, may be null) and 'result' (assign it to return a value). " +
            "Default usings: System, System.Collections.Generic, System.Linq, Autodesk.Revit.DB, Autodesk.Revit.UI.";

        [McpServerTool(Name = "harness_status")]
        [Description("Reports whether Revit is running, whether the harness shim is loaded, and the state of the " +
                     "transaction gate and save/sync guard. Start here before any other harness tool." + ExitCodeTail)]
        public static CallToolResult HarnessStatus(
            CliToolRunner runner,
            [Description("Target a specific Revit process id (only needed when several Revit sessions are running).")] int? pid = null,
            [Description("Revit version year, e.g. \"2024\". Defaults to the live session's version or hotreload.json.")] string? revitVersion = null,
            [Description(RepoDescription)] string? repo = null)
        {
            return CliToolRunner.ToCallToolResult(runner.Run(new StatusCommand(), HarnessToolArgs.Status(pid, revitVersion), repo));
        }

        [McpServerTool(Name = "revit_query")]
        [Description("Runs a READ-ONLY C# snippet inside the live Revit session and returns its serialized result. " +
                     "Execution always happens inside a harness-owned transaction that is rolled back, so the model is " +
                     "never modified; this works even while the transaction gate is closed. Use this to inspect the " +
                     "model. " + SnippetContract + ExitCodeTail)]
        public static CallToolResult RevitQuery(
            CliToolRunner runner,
            [Description("The read-only C# snippet to evaluate.")] string snippet,
            [Description("Extra namespaces to import, in addition to the defaults.")] string[]? usings = null,
            [Description("Target a specific Revit process id.")] int? pid = null,
            [Description("Revit version year, e.g. \"2024\".")] string? revitVersion = null,
            [Description("Timeout in seconds (default 30).")] int? timeoutSeconds = null,
            [Description(RepoDescription)] string? repo = null)
        {
            return CliToolRunner.ToCallToolResult(
                runner.Run(new QueryCommand(), HarnessToolArgs.Query(snippet, usings, pid, revitVersion, timeoutSeconds), repo));
        }

        [McpServerTool(Name = "revit_eval")]
        [Description("Runs a C# snippet that MAY MODIFY the Revit model. This is gated: unless a human has clicked " +
                     "\"Open Gate\" on the RvtDevHarness ribbon the call is refused with exit code 8 - report that to " +
                     "the user rather than retrying. " + SnippetContract + ExitCodeTail)]
        public static CallToolResult RevitEval(
            CliToolRunner runner,
            [Description("The C# snippet to execute.")] string snippet,
            [Description("Name of a Revit Transaction to auto-wrap the snippet in (required for any model change).")] string? transaction = null,
            [Description("Extra namespaces to import, in addition to the defaults.")] string[]? usings = null,
            [Description("Target a specific Revit process id.")] int? pid = null,
            [Description("Revit version year, e.g. \"2024\".")] string? revitVersion = null,
            [Description("Timeout in seconds (default 120).")] int? timeoutSeconds = null,
            [Description(RepoDescription)] string? repo = null)
        {
            return CliToolRunner.ToCallToolResult(
                runner.Run(new EvalCommand(), HarnessToolArgs.Eval(snippet, transaction, usings, pid, revitVersion, timeoutSeconds), repo));
        }

        [McpServerTool(Name = "revit_run")]
        [Description("Executes a command declared in the repo's hotreload.json inside the live Revit session. " +
                     "Set rebuild=true to rebuild and hot-reload the assembly first (the usual edit/run loop). " +
                     "Gated the same way as revit_eval unless the command is marked read-only." + ExitCodeTail)]
        public static CallToolResult RevitRun(
            CliToolRunner runner,
            [Description("Command name from hotreload.json; omit to use the single/default command.")] string? name = null,
            [Description("Rebuild and hot-reload the assembly before executing (uses the 'reload-run' verb).")] bool rebuild = false,
            [Description("Target a specific Revit process id.")] int? pid = null,
            [Description("Revit version year, e.g. \"2024\".")] string? revitVersion = null,
            [Description("Timeout in seconds (default 120).")] int? timeoutSeconds = null,
            [Description(RepoDescription)] string? repo = null)
        {
            return CliToolRunner.ToCallToolResult(
                runner.Run(
                    rebuild ? (RvtDevHarness.Cli.ICommand)new ReloadRunCommand() : new RunCommand(),
                    HarnessToolArgs.Run(name, rebuild, pid, revitVersion, timeoutSeconds),
                    repo));
        }

        [McpServerTool(Name = "harness_build")]
        [Description("Builds a command's project from hotreload.json without touching Revit. Use it to check that an " +
                     "edit compiles before running it." + ExitCodeTail)]
        public static CallToolResult HarnessBuild(
            CliToolRunner runner,
            [Description("Command name from hotreload.json; omit to build the single/default command.")] string? name = null,
            [Description(RepoDescription)] string? repo = null)
        {
            return CliToolRunner.ToCallToolResult(runner.Run(new BuildCommand(), HarnessToolArgs.Build(name), repo));
        }

        [McpServerTool(Name = "harness_reload_core")]
        [Description("Hot-swaps the harness's own core assembly in the live Revit session, with no Revit restart. " +
                     "Exit code 9 means the core was built against a different protocol contract than the installed " +
                     "shim - the shim must be reinstalled by a human with Revit closed." + ExitCodeTail)]
        public static CallToolResult HarnessReloadCore(
            CliToolRunner runner,
            [Description("Target a specific Revit process id.")] int? pid = null,
            [Description("Revit version year, e.g. \"2024\".")] string? revitVersion = null,
            [Description("Timeout in seconds (default 120).")] int? timeoutSeconds = null,
            [Description(RepoDescription)] string? repo = null)
        {
            return CliToolRunner.ToCallToolResult(
                runner.Run(new ReloadCoreCommand(), HarnessToolArgs.ReloadCore(pid, revitVersion, timeoutSeconds), repo));
        }

        [McpServerTool(Name = "harness_test")]
        [Description("Runs the repo's test runner as configured by 'testRunner' in hotreload.json. Extra arguments " +
                     "are passed through to that script verbatim." + ExitCodeTail)]
        public static CallToolResult HarnessTest(
            CliToolRunner runner,
            [Description("Arguments passed through to the test runner script.")] string[]? args = null,
            [Description(RepoDescription)] string? repo = null)
        {
            return CliToolRunner.ToCallToolResult(runner.Run(new TestCommand(), HarnessToolArgs.Test(args), repo));
        }

        [McpServerTool(Name = "harness_logs")]
        [Description("Reads the tail of the harness shim's log. The first place to look when a run or eval failed " +
                     "inside Revit, since the shim logs the real exception there." + ExitCodeTail)]
        public static CallToolResult HarnessLogs(
            CliToolRunner runner,
            [Description("How many trailing log entries to show.")] int tail = 50,
            [Description("Show only warnings and errors.")] bool errorsOnly = false,
            [Description("Show only entries since the last run/eval this CLI issued.")] bool sinceRun = false,
            [Description("Read a specific log file instead of the default shim log.")] string? file = null,
            [Description(RepoDescription)] string? repo = null)
        {
            return CliToolRunner.ToCallToolResult(runner.Run(new LogsCommand(), HarnessToolArgs.Logs(tail, errorsOnly, sinceRun, file), repo));
        }

        [McpServerTool(Name = "harness_config")]
        [Description("Shows the repo's hotreload.json as the harness resolves it - which commands exist, their " +
                     "projects and assemblies. Use it to discover valid names for revit_run and harness_build." + ExitCodeTail)]
        public static CallToolResult HarnessConfig(
            CliToolRunner runner,
            [Description("Also validate that every declared project and assembly path exists.")] bool validate = true,
            [Description(RepoDescription)] string? repo = null)
        {
            return CliToolRunner.ToCallToolResult(runner.Run(new ConfigCommand(), HarnessToolArgs.Config(validate), repo));
        }
    }
}
