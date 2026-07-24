using System;
using System.IO;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Cli.Commands
{
    /// <summary>
    /// <c>rvtharness config [--validate]</c> — resolves hotreload.json from the current directory
    /// upward and either prints a summary or validates it.
    /// </summary>
    public sealed class ConfigCommand : ICommand
    {
        public string Name => "config";

        public int Run(string[] args, CliEnvironment env)
        {
            var flagOptions = new[] { "--validate" };

            if (!ArgParsing.TryParse(args, Array.Empty<string>(), flagOptions, out _, out var flags, out var error))
            {
                env.Error.WriteLine(error);
                return ExitCodes.UsageOrConfig;
            }

            var configPath = HotReloadConfig.FindConfig(env.WorkingDirectory);
            if (configPath == null)
            {
                env.Error.WriteLine("No hotreload.json found (searched from the current directory upward).");
                return ExitCodes.UsageOrConfig;
            }

            HotReloadConfig config;
            try
            {
                config = HotReloadConfig.Load(configPath);
            }
            catch (Exception ex) when (ex is FormatException || ex is IOException)
            {
                env.Error.WriteLine($"Failed to load '{configPath}': {ex.Message}");
                return ExitCodes.UsageOrConfig;
            }

            if (flags.Contains("--validate"))
            {
                var problems = config.Validate();
                if (problems.Count > 0)
                {
                    foreach (var problem in problems)
                    {
                        env.Out.WriteLine(problem);
                    }
                    return ExitCodes.UsageOrConfig;
                }

                env.Out.WriteLine("OK");
                return ExitCodes.Ok;
            }

            env.Out.WriteLine($"Config: {configPath}");
            env.Out.WriteLine($"Version: {config.Version}");
            env.Out.WriteLine($"Revit version: {config.RevitVersion}");
            env.Out.WriteLine($"Last run: {config.LastRun ?? "(none)"}");
            env.Out.WriteLine($"Test runner: {config.TestRunner ?? "(none)"}");
            env.Out.WriteLine("Commands:");
            foreach (var kvp in config.Commands)
            {
                var resolvedAssembly = HotReloadConfig.ResolvePath(configPath, kvp.Value.AssemblyPath);
                env.Out.WriteLine($"  {kvp.Key}: {resolvedAssembly} -> {kvp.Value.FullClassName}");
            }
            if (config.Logs != null)
            {
                env.Out.WriteLine($"Logs: clef={config.Logs.Clef ?? "(none)"}, marker={config.Logs.Marker ?? "(none)"}");
            }

            return ExitCodes.Ok;
        }
    }
}
