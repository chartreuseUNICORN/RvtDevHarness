using RvtDevHarness.Cli.Snippets;

namespace RvtDevHarness.Cli.Commands
{
    /// <summary>
    /// <c>rvtharness eval "&lt;statements&gt;" [--file P] [--using NS,...] [--transaction "name"] [--session ID] [--pid N]
    /// [--revit-version V] [--timeout S] [--port N] [--json]</c> — compiles a model-mutating snippet and
    /// sends it to the shim over HTTP. The generated type is NOT marked read-only, so the shim's transaction
    /// gate must be open (a human clicks the RvtDevHarness ribbon gate toggle; it reads 'Gate CLOSED' and one
    /// click opens it) or the run returns exit 8.
    /// </summary>
    public sealed class EvalCommand : ICommand
    {
        private readonly ISnippetCompiler _compiler;

        public EvalCommand() : this(new DotnetBuildSnippetCompiler())
        {
        }

        /// <summary>Test seam: injects a compiler so the verb can be exercised without a real dotnet build.</summary>
        public EvalCommand(ISnippetCompiler compiler)
        {
            _compiler = compiler;
        }

        public string Name => "eval";

        public int Run(string[] args, CliEnvironment env) => SnippetPlumbing.Run(SnippetKind.Eval, args, env, _compiler);
    }
}
