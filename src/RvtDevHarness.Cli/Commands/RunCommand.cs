using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Cli.Commands
{
    /// <summary>
    /// <c>rvtharness run [name] [--session ID] [--pid N] [--revit-version V] [--timeout S] [--json] [--pipe NAME]</c> —
    /// resolves a named hotreload.json command (or the last successful run, if no name is given), sends it
    /// to the shim's run pipe, and reports the result. See design doc §5/§6. The pipe execution itself is
    /// shared with <c>reload-run</c> via <see cref="RunPlumbing"/>.
    /// </summary>
    public sealed class RunCommand : ICommand
    {
        public string Name => "run";

        public int Run(string[] args, CliEnvironment env)
        {
            string? name = null;
            var rest = args;
            if (args.Length > 0 && !args[0].StartsWith("--", StringComparison.Ordinal))
            {
                name = args[0];
                rest = args.Skip(1).ToArray();
            }

            var valueOptions = new[] { "--session", "--pid", "--revit-version", "--timeout", "--pipe" };
            var flagOptions = new[] { "--json" };

            if (!ArgParsing.TryParse(rest, valueOptions, flagOptions, out var values, out var flags, out var error))
            {
                env.Error.WriteLine(error);
                return ExitCodes.UsageOrConfig;
            }

            long? timeoutOverrideMs = null;
            if (values.TryGetValue("--timeout", out var timeoutText))
            {
                if (!ArgParsing.TryParseInt(timeoutText, out var timeoutSeconds) || timeoutSeconds <= 0)
                {
                    env.Error.WriteLine($"Invalid --timeout value '{timeoutText}'.");
                    return ExitCodes.UsageOrConfig;
                }
                timeoutOverrideMs = timeoutSeconds * 1000L;
            }

            // Resolve the run target first (explicit --pipe, or discovery via --pid/--revit-version): a
            // discovered session's Revit version feeds the effective-version rule used to expand the entry's
            // tokens. Any discovery failure is deferred so a config/assembly problem still wins the exit code.
            var target = RunPlumbing.ResolveTarget(values, env);
            values.TryGetValue("--revit-version", out var flagVersion);

            string effectiveName;
            string resolvedAssembly;
            string resolvedClass;
            long timeoutMs;

            if (name != null)
            {
                var resolved = ConfigResolver.Resolve(name, flagVersion, target.Session, env, out var resolveExit);
                if (resolved == null)
                {
                    return resolveExit;
                }

                effectiveName = resolved.Name;
                resolvedAssembly = resolved.ResolvedAssemblyPath;
                resolvedClass = resolved.Entry.FullClassName;
                timeoutMs = timeoutOverrideMs ?? 120000;

                if (!File.Exists(resolvedAssembly))
                {
                    env.Error.WriteLine($"Assembly for command '{name}' not found at '{resolvedAssembly}'.");
                    return ExitCodes.UsageOrConfig;
                }
            }
            else
            {
                var last = LastRun.TryLoad();
                if (last == null)
                {
                    env.Error.WriteLine("Nothing to re-run; pass a command name.");
                    return ExitCodes.UsageOrConfig;
                }

                effectiveName = last.Name;
                resolvedAssembly = last.AssemblyPath;
                resolvedClass = last.FullClassName;
                timeoutMs = timeoutOverrideMs ?? last.TimeoutMs;

                if (!File.Exists(resolvedAssembly))
                {
                    env.Error.WriteLine($"Assembly for last run '{last.Name}' not found at '{resolvedAssembly}'.");
                    return ExitCodes.UsageOrConfig;
                }
            }

            if (!target.Resolved)
            {
                env.Error.WriteLine(target.Message);
                return target.ExitCode;
            }

            return RunPlumbing.ExecuteRun(effectiveName, resolvedAssembly, resolvedClass, timeoutMs, target, flags, env).ExitCode;
        }
    }
}
