using System;
using System.Linq;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Mcp
{
    /// <summary>
    /// Entry point for the RvtDevHarness MCP server. <c>serve</c> hosts a Streamable-HTTP MCP endpoint on
    /// loopback; the human-only ribbon launcher inside Revit is what starts it.
    /// </summary>
    public static class Program
    {
        public static int Main(string[] args) => Run(args);

        /// <summary>Dispatches the command line. Public so tests can drive it without spawning a process.</summary>
        public static int Run(string[] args)
        {
            if (args.Length == 0)
            {
                PrintUsage();
                return ExitCodes.UsageOrConfig;
            }

            var verb = args[0];
            var rest = args.Skip(1).ToArray();

            switch (verb)
            {
                case "serve":
                    if (!ServeOptions.TryParse(rest, out var options, out var error))
                    {
                        Console.Error.WriteLine(error);
                        PrintUsage();
                        return ExitCodes.UsageOrConfig;
                    }

                    var effectiveRepo = options.Repo ?? Environment.CurrentDirectory;
                    var policy = RepoPolicy.Check(effectiveRepo, RepoPolicy.DefaultConfigPath);
                    if (!policy.Allowed)
                    {
                        Console.Error.WriteLine(policy.Error);
                        return ExitCodes.UsageOrConfig;
                    }

                    // Pin the checked value: the runner and resources must use exactly what was allowed,
                    // not a lazily re-read Environment.CurrentDirectory that could differ by the time they run.
                    options.Repo = effectiveRepo;
                    return ServeHost.Run(options);

                case "stdio":
                    if (!BridgeOptions.TryParse(rest, out var bridgeOptions, out var bridgeError))
                    {
                        Console.Error.WriteLine(bridgeError);
                        PrintUsage();
                        return ExitCodes.UsageOrConfig;
                    }

                    // No RepoPolicy.Check here: the bridge's repo never reaches the harness (WithDefaultRepo's
                    // injected value is dropped by every tool, §5.2/§5.3), so the serve process is the only
                    // place an effective repo is chosen, and it is gated above - and only ever human-started.
                    return StdioHost.RunAsync(bridgeOptions).GetAwaiter().GetResult();

                case "--help":
                case "-h":
                case "help":
                    PrintUsage();
                    return ExitCodes.UsageOrConfig;

                default:
                    Console.Error.WriteLine($"Unknown command '{verb}'.");
                    PrintUsage();
                    return ExitCodes.UsageOrConfig;
            }
        }

        private static void PrintUsage()
        {
            var error = Console.Error;
            error.WriteLine("RvtDevHarness.Mcp - MCP server over the rvtharness dev harness");
            error.WriteLine();
            error.WriteLine("Usage:");
            error.WriteLine("  RvtDevHarness.Mcp serve --port <n> [--pid <revitPid>] [--repo <dir>]");
            error.WriteLine("  RvtDevHarness.Mcp stdio [--pid <revitPid>] [--repo <dir>]");
            error.WriteLine();
            error.WriteLine("serve hosts a Streamable-HTTP MCP endpoint at http://127.0.0.1:<port>/mcp .");
            error.WriteLine("--port 0 binds any free loopback port. --pid ties the server to that Revit process: its lifetime and its only target.");
            error.WriteLine("--repo is the directory whose hotreload.json the harness verbs default to.");
            error.WriteLine();
            error.WriteLine("stdio is the MCP entry point for a desktop client: it speaks MCP on stdin/stdout and bridges");
            error.WriteLine("to the loopback server the RvtDevHarness ribbon's \"MCP Server\" button starts inside Revit.");
            error.WriteLine("It connects lazily and reconnects on its own; while no server is running it still lists the");
            error.WriteLine("tools and answers every call with an error saying to click that ribbon button.");
            error.WriteLine("--pid limits the bridge to one Revit; without it, each tool call names its session (see harness_sessions).");
        }
    }
}
