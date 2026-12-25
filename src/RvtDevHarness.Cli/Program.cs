using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using RvtDevHarness.Cli.Commands;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Cli
{
    /// <summary>A single rvtharness subcommand.</summary>
    public interface ICommand
    {
        string Name { get; }
        int Run(string[] args, CliEnvironment env);
    }

    /// <summary>Minimal hand-rolled argument parsing shared by the subcommands.</summary>
    public static class ArgParsing
    {
        /// <summary>
        /// Parses <paramref name="args"/> against known value-taking options and known flags.
        /// Any other token is an unknown-argument error.
        /// </summary>
        public static bool TryParse(
            string[] args,
            IReadOnlyCollection<string> valueOptions,
            IReadOnlyCollection<string> flagOptions,
            out Dictionary<string, string> values,
            out HashSet<string> flags,
            out string? error)
        {
            values = new Dictionary<string, string>(StringComparer.Ordinal);
            flags = new HashSet<string>(StringComparer.Ordinal);
            error = null;

            for (var i = 0; i < args.Length; i++)
            {
                var arg = args[i];
                if (valueOptions.Contains(arg))
                {
                    if (i + 1 >= args.Length)
                    {
                        error = $"Option '{arg}' requires a value.";
                        return false;
                    }
                    values[arg] = args[++i];
                }
                else if (flagOptions.Contains(arg))
                {
                    flags.Add(arg);
                }
                else
                {
                    error = $"Unknown argument '{arg}'.";
                    return false;
                }
            }

            return true;
        }

        public static bool TryParseInt(string text, out int value)
        {
            return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        }
    }

    public static class Program
    {
        public static int Main(string[] args)
        {
            return Run(args, CliEnvironment.CreateDefault());
        }

        /// <summary>Dispatches to a subcommand against an injected environment. Public so it is directly testable.</summary>
        public static int Run(string[] args, CliEnvironment env)
        {
            try
            {
                var commands = new List<ICommand>
                {
                    new StatusCommand(),
                    new SessionsCommand(),
                    new ConfigCommand(),
                    new BuildCommand(),
                    new RunCommand(),
                    new ReloadRunCommand(),
                    new ReloadCoreCommand(),
                    new DocCommand(),
                    new GraphCommand(),
                    new QueryCommand(),
                    new EvalCommand(),
                    new PreviewCommand(),
                    new InstallShimCommand(),
                    new InstallMcpCommand(),
                    new TestCommand(),
                    new LogsCommand(),
                    new SkillCommand(),
                };

                if (args.Length == 0)
                {
                    PrintUsage(env, commands);
                    return ExitCodes.UsageOrConfig;
                }

                var first = args[0];
                if (first == "--help" || first == "-h" || first == "help")
                {
                    PrintUsage(env, commands);
                    return ExitCodes.Ok;
                }

                var command = commands.FirstOrDefault(c => string.Equals(c.Name, first, StringComparison.Ordinal));
                if (command == null)
                {
                    env.Error.WriteLine($"Unknown command '{first}'.");
                    PrintUsage(env, commands);
                    return ExitCodes.UsageOrConfig;
                }

                var rest = args.Skip(1).ToArray();
                return command.Run(rest, env);
            }
            catch (Exception ex)
            {
                env.Error.WriteLine($"Unhandled error: {ex.Message}");
                return ExitCodes.Failure;
            }
        }

        private static void PrintUsage(CliEnvironment env, IReadOnlyList<ICommand> commands)
        {
            env.Out.WriteLine("rvtharness - Revit hot-reload dev harness CLI");
            env.Out.WriteLine();
            env.Out.WriteLine("Usage: rvtharness <command> [options]");
            env.Out.WriteLine();
            env.Out.WriteLine("Commands:");
            foreach (var command in commands)
            {
                env.Out.WriteLine($"  {command.Name}");
            }
            env.Out.WriteLine();
            env.Out.WriteLine("Document navigation (live Revit; open/switch/close need the human-opened gate):");
            env.Out.WriteLine("  rvtharness " + DocCommand.UsageLine);
            env.Out.WriteLine("    list    open documents (* = active)      recent  Revit's recent-files list");
            env.Out.WriteLine("    open    --path P | --index N (recent #)  switch  --path P | --title T");
            env.Out.WriteLine("    close   --path P | --title T (never saves; refuses a modified or active document)");
            env.Out.WriteLine();
            env.Out.WriteLine("Model graph (read-only; scan once, then ask):");
            env.Out.WriteLine("  rvtharness " + GraphCommand.UsageLine);
            env.Out.WriteLine("    'graph guide' explains the tools: " + string.Join(", ", GraphCommand.Tools));
            env.Out.WriteLine();
            env.Out.WriteLine("Exit codes:");
            env.Out.WriteLine("  0  ok");
            env.Out.WriteLine("  1  failure (build / test / command)");
            env.Out.WriteLine("  2  no Revit");
            env.Out.WriteLine("  3  Revit running but no shim pipe (run/reload-run/reload-core) / no HTTP port (query/eval)");
            env.Out.WriteLine("  4  shim stale (rebuilt/redeployed since Revit started - restart Revit)");
            env.Out.WriteLine("  5  busy / ExternalEvent timeout");
            env.Out.WriteLine("  6  stale impl load (canary mismatch)");
            env.Out.WriteLine("  7  usage / config / ambiguous-session error, or snippet refused by preflight");
            env.Out.WriteLine("  8  transaction gate closed (a human must open the gate on the RvtDevHarness ribbon)");
            env.Out.WriteLine("     (never returned by 'preview': a preview is always rolled back, so it needs no gate)");
            env.Out.WriteLine("  9  core contract mismatch (core built against a different Protocol contract - reinstall the shim)");
            env.Out.WriteLine("  10 unauthorized (the shim rejected the session token - update the CLI and the shim together: install-shim with Revit closed, restart Revit)");
            env.Out.WriteLine("  11 no Python host registered with the shim");
        }
    }
}
