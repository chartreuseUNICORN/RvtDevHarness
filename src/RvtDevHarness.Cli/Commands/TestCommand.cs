using System;
using System.IO;
using System.Linq;
using System.Text;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Cli.Commands
{
    /// <summary>
    /// <c>rvtharness test [args...]</c> — delegates to the consumer repo's test runner named by
    /// hotreload.json's <c>testRunner</c> (a script path relative to the config file). The runner's
    /// exit code is passed through VERBATIM (so a repo runner's 2/3 conventions surface unchanged);
    /// extra CLI args are forwarded to it, each one double-quoted (see <see cref="QuoteArg"/>). <c>.ps1</c> runners launch via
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

        /// <summary>
        /// Wraps EVERY forwarded argument in double quotes, unconditionally, so it reaches the runner as
        /// exactly one token whatever it contains.
        /// <para>
        /// Escaping follows the MSVC / <c>CommandLineToArgvW</c> rules (the same algorithm as dotnet/runtime's
        /// <c>PasteArguments.AppendArgument</c>, minus its unquoted fast path), which is what
        /// <c>powershell -File</c> and <c>.exe</c> runners parse: an embedded <c>"</c> becomes <c>\"</c>; a run
        /// of N backslashes is doubled (2N) when it ends the value, because it would otherwise escape the
        /// closing quote (<c>tests\Foo\</c> → <c>"tests\Foo\\"</c>), and becomes 2N+1 before an embedded
        /// <c>"</c>; backslashes anywhere else are literal and emitted as-is.
        /// </para>
        /// <para>
        /// <c>.cmd</c>/<c>.bat</c> runners are parsed by <c>cmd.exe</c> instead, where a double-quoted
        /// <c>&amp; | ( ) &lt; &gt; ^</c> is literal — so quoting is what keeps a value like <c>x&amp;whoami</c>
        /// from running a second command. cmd.exe does NOT honour <c>\"</c> (every <c>"</c> toggles its quote
        /// state) and still expands <c>%VAR%</c> (and, if delayed expansion is enabled, <c>!VAR!</c>) inside
        /// quotes, so for a <c>.cmd</c>/<c>.bat</c> runner this quoting is safe only for values free of
        /// <c>"</c>, <c>%</c>, <c>^</c> and CR/LF. The MCP surface guarantees that by validating
        /// <c>filter</c>/<c>project</c> against closed character sets (<c>HarnessToolArgs</c>); <c>%</c>,
        /// <c>^</c> and <c>"</c> MUST stay outside those sets. A runner script that re-expands its arguments
        /// unquoted (e.g. <c>%~1</c> on a command line) re-exposes them to cmd.exe — that is the runner's own
        /// responsibility.
        /// </para>
        /// </summary>
        private static string QuoteArg(string arg)
        {
            var quoted = new StringBuilder(arg.Length + 2);
            quoted.Append('"');
            var i = 0;
            while (i < arg.Length)
            {
                var c = arg[i];
                if (c == '\\')
                {
                    var run = 0;
                    while (i < arg.Length && arg[i] == '\\')
                    {
                        run++;
                        i++;
                    }

                    if (i == arg.Length)
                    {
                        // The closing quote follows: double the run so it stays literal.
                        quoted.Append('\\', run * 2);
                    }
                    else if (arg[i] == '"')
                    {
                        // An embedded quote follows: double the run, then escape the quote itself.
                        quoted.Append('\\', run * 2 + 1).Append('"');
                        i++;
                    }
                    else
                    {
                        quoted.Append('\\', run);
                    }
                    continue;
                }

                if (c == '"')
                {
                    quoted.Append('\\').Append('"');
                }
                else
                {
                    quoted.Append(c);
                }
                i++;
            }
            quoted.Append('"');
            return quoted.ToString();
        }
    }
}
