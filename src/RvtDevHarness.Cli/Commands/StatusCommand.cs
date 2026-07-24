using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Cli.Commands
{
    /// <summary>
    /// <c>rvtharness status [--pid N] [--revit-version V] [--json]</c> — reports discovered Revit
    /// sessions, the selected session's freshness, and hotreload.json validity. Read-only.
    /// </summary>
    public sealed class StatusCommand : ICommand
    {
        public string Name => "status";

        public int Run(string[] args, CliEnvironment env)
        {
            var valueOptions = new[] { "--pid", "--revit-version" };
            var flagOptions = new[] { "--json" };

            if (!ArgParsing.TryParse(args, valueOptions, flagOptions, out var values, out var flags, out var error))
            {
                env.Error.WriteLine(error);
                return ExitCodes.UsageOrConfig;
            }

            int? pidArg = null;
            if (values.TryGetValue("--pid", out var pidText))
            {
                if (!ArgParsing.TryParseInt(pidText, out var pidValue))
                {
                    env.Error.WriteLine($"Invalid --pid value '{pidText}'.");
                    return ExitCodes.UsageOrConfig;
                }
                pidArg = pidValue;
            }

            values.TryGetValue("--revit-version", out var revitVersionArg);
            var jsonOutput = flags.Contains("--json");

            var result = new RevitDiscovery(env).Discover(pidArg, revitVersionArg);

            var configPath = HotReloadConfig.FindConfig(env.WorkingDirectory);
            var configProblems = new List<string>();
            if (configPath != null)
            {
                try
                {
                    var config = HotReloadConfig.Load(configPath);
                    configProblems = config.Validate().ToList();
                }
                catch (Exception ex) when (ex is FormatException || ex is IOException)
                {
                    configProblems.Add($"Failed to load '{configPath}': {ex.Message}");
                }
            }

            if (jsonOutput)
            {
                WriteJson(env, result, configPath, configProblems);
            }
            else
            {
                WriteHuman(env, result, configPath, configProblems);
            }

            // Config problems alone never change the exit code - only discovery does.
            return result.ExitCode;
        }

        private static void WriteHuman(CliEnvironment env, DiscoveryResult result, string? configPath, IReadOnlyList<string> configProblems)
        {
            env.Out.WriteLine($"Revit sessions with a shim pipe: {result.Candidates.Count}");
            foreach (var candidate in result.Candidates)
            {
                env.Out.WriteLine($"  {DescribeSession(candidate)}");
            }

            if (result.Session != null)
            {
                env.Out.WriteLine($"Selected session: {DescribeSession(result.Session)}");
            }
            else
            {
                env.Out.WriteLine("Selected session: (none)");
            }

            env.Out.WriteLine($"Status: {result.Message}");
            env.Out.WriteLine($"Exit code: {result.ExitCode}");

            if (configPath == null)
            {
                env.Out.WriteLine("hotreload.json: no hotreload.json found");
            }
            else if (configProblems.Count == 0)
            {
                env.Out.WriteLine($"hotreload.json: {configPath} (valid)");
            }
            else
            {
                env.Out.WriteLine($"hotreload.json: {configPath} ({configProblems.Count} problem(s)):");
                foreach (var problem in configProblems)
                {
                    env.Out.WriteLine($"  - {problem}");
                }
            }
        }

        private static string DescribeSession(DiscoveredSession session)
        {
            var stamp = session.Stamp;
            if (stamp == null)
            {
                return $"pid {session.Pid} (no session stamp)";
            }
            return $"pid {session.Pid}, Revit {stamp.RevitVersion}, shim {stamp.ShimVersion}, " +
                $"canConstructCommandData={stamp.CanConstructCommandData}";
        }

        private static void WriteJson(CliEnvironment env, DiscoveryResult result, string? configPath, IReadOnlyList<string> configProblems)
        {
            var sessions = result.Candidates.Select(SessionToJson).ToList<object?>();
            object? selected = result.Session != null ? SessionToJson(result.Session) : null;

            var obj = new Dictionary<string, object?>
            {
                ["exitCode"] = (long)result.ExitCode,
                ["message"] = result.Message,
                ["sessions"] = sessions,
                ["selected"] = selected,
                ["configPath"] = configPath,
                ["configProblems"] = configProblems.Cast<object?>().ToList(),
            };

            env.Out.WriteLine(JsonCodec.Serialize(obj));
        }

        private static Dictionary<string, object?> SessionToJson(DiscoveredSession session)
        {
            return new Dictionary<string, object?>
            {
                ["pid"] = (long)session.Pid,
                ["revitVersion"] = session.Stamp?.RevitVersion,
                ["shimVersion"] = session.Stamp?.ShimVersion,
                ["shimHash"] = session.Stamp?.ShimHash,
                ["canConstructCommandData"] = session.Stamp?.CanConstructCommandData,
            };
        }
    }
}
