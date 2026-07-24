using System;
using System.IO;
using System.Linq;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Cli.Commands
{
    /// <summary>
    /// <c>rvtharness test [args...]</c> — delegates to the consumer repo's test runner named by
    /// hotreload.json's <c>testRunner</c> (a script path relative to the config file). The runner's
    /// exit code is passed through VERBATIM (so a repo runner's 2/3 conventions surface unchanged);
    /// extra CLI args are forwarded to it. <c>.ps1</c> runners launch via
    /// <c>powershell -ExecutionPolicy Bypass -File</c>; <c>.cmd</c>/<c>.bat</c>/<c>.exe</c> run directly.
    /// </summary>
    public sealed class TestCommand : ICommand
    {
        public string Name => "test";

        public int Run(string[] args, CliEnvironment env)
        {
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

            if (string.IsNullOrWhiteSpace(config.TestRunner))
            {
                env.Error.WriteLine(
                    $"hotreload.json ('{configPath}') has no 'testRunner' entry. Add a \"testRunner\" field naming " +
                    "a script (a path relative to the config file) that runs this repo's tests.");
                return ExitCodes.UsageOrConfig;
            }

            var runnerPath = HotReloadConfig.ResolvePath(configPath, config.TestRunner!);
            if (!File.Exists(runnerPath))
            {
                env.Error.WriteLine($"testRunner script not found at '{runnerPath}'.");
                return ExitCodes.UsageOrConfig;
            }

            var passthrough = string.Join(" ", args.Select(QuoteArg));
            string fileName;
            string arguments;
            var ext = Path.GetExtension(runnerPath).ToLowerInvariant();
            if (ext == ".ps1")
            {
                fileName = "powershell";
                arguments = $"-ExecutionPolicy Bypass -File \"{runnerPath}\"";
            }
            else
            {
                // .cmd / .bat / .exe (and anything else) run directly.
                fileName = runnerPath;
                arguments = string.Empty;
            }

            if (passthrough.Length > 0)
            {
                arguments = arguments.Length > 0 ? arguments + " " + passthrough : passthrough;
            }

            var workingDir = Path.GetDirectoryName(configPath);
            env.Out.WriteLine($"Running test runner: {fileName} {arguments}".TrimEnd());

            // Passthrough the runner's exit code verbatim — do NOT remap it.
            return env.ProcessRunner.Run(fileName, arguments, workingDir, env.Out);
        }

        /// <summary>Wraps an argument in double quotes when it contains whitespace or is empty, so it survives as one token.</summary>
        private static string QuoteArg(string arg)
        {
            if (arg.Length == 0 || arg.Any(char.IsWhiteSpace))
            {
                return "\"" + arg.Replace("\"", "\\\"") + "\"";
            }
            return arg;
        }
    }
}
