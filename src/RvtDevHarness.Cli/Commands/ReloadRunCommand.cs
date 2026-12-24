using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Cli.Commands
{
    /// <summary>
    /// <c>rvtharness reload-run [name] [--session ID] [--pid N] [--revit-version V] [--timeout S] [--json] [--pipe NAME]</c> —
    /// the core hot-reload verb: build the impl (reusing <see cref="BuildCommand"/>), run it over the pipe
    /// (reusing <see cref="RunPlumbing"/>), then gate on the freshness canary — the loaded assembly's stamp
    /// (in the run payload) must match the just-built sidecar, else exit 6 (design §3/§5/§6).
    /// </summary>
    public sealed class ReloadRunCommand : ICommand
    {
        public string Name => "reload-run";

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

            long timeoutMs = 120000;
            if (values.TryGetValue("--timeout", out var timeoutText))
            {
                if (!ArgParsing.TryParseInt(timeoutText, out var timeoutSeconds) || timeoutSeconds <= 0)
                {
                    env.Error.WriteLine($"Invalid --timeout value '{timeoutText}'.");
                    return ExitCodes.UsageOrConfig;
                }
                timeoutMs = timeoutSeconds * 1000L;
            }

            // Resolve the run target first: a discovered session's Revit version feeds the effective-version
            // rule that expands the entry's tokens (so the build uses the right Configuration and the canary
            // sidecar is read next to the expanded assembly). Discovery failure is deferred until after build.
            var target = RunPlumbing.ResolveTarget(values, env);
            values.TryGetValue("--revit-version", out var flagVersion);

            var resolved = ConfigResolver.Resolve(name, flagVersion, target.Session, env, out var resolveExit);
            if (resolved == null)
            {
                return resolveExit;
            }

            // 1. Build (SkipAddinDeploy) and capture the just-built sidecar stamp.
            var buildExit = BuildCommand.Build(resolved, env, out var sidecarStamp, out _);
            if (buildExit != ExitCodes.Ok)
            {
                return buildExit;
            }

            if (!File.Exists(resolved.ResolvedAssemblyPath))
            {
                env.Error.WriteLine($"Built assembly not found at '{resolved.ResolvedAssemblyPath}'.");
                return ExitCodes.UsageOrConfig;
            }

            if (!target.Resolved)
            {
                env.Error.WriteLine(target.Message);
                return target.ExitCode;
            }

            // 2. Run over the pipe (shared plumbing).
            var execution = RunPlumbing.ExecuteRun(
                resolved.Name, resolved.ResolvedAssemblyPath, resolved.Entry.FullClassName, timeoutMs, target, flags, env);

            if (execution.ExitCode != ExitCodes.Ok || execution.PipeResult?.Result == null)
            {
                // A non-OK run (transport/busy/command failure) short-circuits the canary gate.
                return execution.ExitCode;
            }

            // 3. Canary gate: the payload stamp (from the loaded assembly) must match the disk sidecar.
            var payloadStamp = execution.PipeResult.Result.Stamp;
            if (!BuildStamp.IsMatch(sidecarStamp, payloadStamp))
            {
                env.Error.WriteLine(
                    "Stale impl load: the loaded assembly's stamp does not match the freshly built sidecar.");
                env.Error.WriteLine($"  sidecar stamp: {sidecarStamp ?? "(missing)"}");
                env.Error.WriteLine($"  payload stamp: {(string.IsNullOrEmpty(payloadStamp) ? "(missing)" : payloadStamp)}");
                return ExitCodes.StaleImplLoad;
            }

            env.Out.WriteLine($"Canary OK: sidecar and payload stamp match ({sidecarStamp}).");
            return ExitCodes.Ok;
        }
    }
}
