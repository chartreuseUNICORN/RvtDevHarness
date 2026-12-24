using RvtDevHarness.Cli.Snippets;

namespace RvtDevHarness.Cli.Commands
{
    /// <summary>
    /// <c>rvtharness query "&lt;expression or statements&gt;" [--file P] [--using NS,...] [--session ID] [--pid N]
    /// [--revit-version V] [--timeout S] [--port N] [--json]</c> — compiles a read-only snippet, sends it
    /// to the shim over HTTP, and prints the serialized result. The generated type carries
    /// <c>[RvtDevHarness.HarnessQuery]</c>, so it is exempt from the human-controlled transaction gate.
    /// </summary>
    public sealed class QueryCommand : ICommand
    {
        private readonly ISnippetCompiler _compiler;

        public QueryCommand() : this(new DotnetBuildSnippetCompiler())
        {
        }

        /// <summary>Test seam: injects a compiler so the verb can be exercised without a real dotnet build.</summary>
        public QueryCommand(ISnippetCompiler compiler)
        {
            _compiler = compiler;
        }

        public string Name => "query";

        public int Run(string[] args, CliEnvironment env) => SnippetPlumbing.Run(SnippetKind.Query, args, env, _compiler);
    }
}
