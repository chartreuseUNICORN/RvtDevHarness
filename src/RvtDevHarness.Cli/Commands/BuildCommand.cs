using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Cli.Commands
{
    /// <summary>
    /// <c>rvtharness build [name] [--json]</c> — builds a hotreload.json command's project with
    /// <c>-p:SkipAddinDeploy=true</c> (never clobbers a DLL an open Revit holds locked, design §3) and
    /// reports the freshness-canary sidecar stamp. Exit 1 on build failure; 0 on success even if the
    /// sidecar is absent (a warning that HotReload.targets may not be imported).
    /// </summary>
    public sealed class BuildCommand : ICommand
    {
        public string Name => "build";

        public int Run(string[] args, CliEnvironment env)
        {
            if (!TryParse(args, out var name, out var flagVersion, out var json, out var error))
            {
                env.Error.WriteLine(error);
                return ExitCodes.UsageOrConfig;
            }

            // build does no session discovery; its effective version is the --revit-version flag, else config.
            var resolved = ConfigResolver.Resolve(name, flagVersion, session: null, env, out var exitCode);
            if (resolved == null)
            {
                return exitCode;
            }

            var outcome = Build(resolved, env, out var stamp, out var sidecarPresent);
            if (json)
            {
                env.Out.WriteLine(JsonCodec.Serialize(new Dictionary<string, object?>
                {
                    ["name"] = resolved.Name,
                    ["project"] = resolved.ResolvedProjectPath,
                    ["assemblyPath"] = resolved.ResolvedAssemblyPath,
                    ["exitCode"] = (long)outcome,
                    ["stamp"] = stamp,
                    ["sidecarPresent"] = sidecarPresent,
                }));
            }

            return outcome;
        }

        /// <summary>
        /// Runs the build for <paramref name="resolved"/> and reads back the sidecar stamp. Shared with
        /// <c>reload-run</c> and the snippet compiler, which passes <paramref name="log"/> to keep the output off
        /// stdout. Returns the process exit-mapped code (0 ok, 1 build failure, 7 missing project).
        /// </summary>
        internal static int Build(ResolvedEntry resolved, CliEnvironment env, out string? stamp, out bool sidecarPresent, TextWriter? log = null)
        {
            log ??= env.Out;
            stamp = null;
            sidecarPresent = false;

            if (string.IsNullOrEmpty(resolved.ResolvedProjectPath))
            {
                env.Error.WriteLine($"Command '{resolved.Name}' has no 'project' in hotreload.json; cannot build.");
                return ExitCodes.UsageOrConfig;
            }

            var arguments = $"build \"{resolved.ResolvedProjectPath}\" -p:SkipAddinDeploy=true";
            if (!string.IsNullOrEmpty(resolved.Entry.Configuration))
            {
                arguments += $" -c \"{resolved.Entry.Configuration}\"";
            }

            log.WriteLine($"Building '{resolved.Name}': dotnet {arguments}");
            var workingDir = Path.GetDirectoryName(resolved.ConfigPath);
            var exit = env.ProcessRunner.Run("dotnet", arguments, workingDir, log);
            if (exit != 0)
            {
                env.Error.WriteLine($"Build failed (dotnet exit {exit}).");
                return ExitCodes.Failure;
            }

            stamp = BuildStamp.TryReadSidecar(resolved.ResolvedAssemblyPath);
            sidecarPresent = stamp != null;
            if (sidecarPresent)
            {
                log.WriteLine($"Build OK. Stamp: {stamp}");
            }
            else
            {
                log.WriteLine(
                    $"Build OK, but no sidecar stamp found next to '{resolved.ResolvedAssemblyPath}' " +
                    "(is HotReload.targets imported by the project?).");
            }

            return ExitCodes.Ok;
        }

        private static bool TryParse(string[] args, out string? name, out string? revitVersion, out bool json, out string? error)
        {
            name = null;
            revitVersion = null;
            json = false;
            error = null;

            var rest = args;
            if (args.Length > 0 && !args[0].StartsWith("--", StringComparison.Ordinal))
            {
                name = args[0];
                rest = args.Skip(1).ToArray();
            }

            if (!ArgParsing.TryParse(rest, new[] { "--revit-version" }, new[] { "--json" }, out var values, out var flags, out error))
            {
                return false;
            }

            values.TryGetValue("--revit-version", out revitVersion);
            json = flags.Contains("--json");
            return true;
        }
    }
}
