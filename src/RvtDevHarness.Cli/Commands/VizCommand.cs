using System;
using System.Collections.Generic;
using System.IO;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Cli.Commands
{
    /// <summary>
    /// <c>rvtharness viz &lt;action&gt; [--spec JSON | --file PATH]</c>: temporary graphics on the active view. The
    /// arguments travel as one JSON object to <c>core.viz.&lt;action&gt;</c>, and the core checks every field of it and
    /// owns the gate decision, so a new field needs no change here.
    /// </summary>
    public sealed class VizCommand : ICommand
    {
        public string Name => "viz";

        internal const string UsageLine =
            "viz <isolate|hide|color|select|zoom|reset|overlay|overlay-list|overlay-clear|analysis|analysis-clear> " +
            "[--spec JSON | --file PATH] [--session ID] [--pid N] [--pipe NAME] [--timeout S] [--json]";

        internal static readonly string[] Actions =
        {
            "isolate", "hide", "color", "select", "zoom", "reset",
            "overlay", "overlay-list", "overlay-clear", "analysis", "analysis-clear",
        };

        public int Run(string[] args, CliEnvironment env)
        {
            if (args.Length == 1 && (args[0] == "--help" || args[0] == "-h"))
            {
                env.Out.WriteLine("Usage: rvtharness " + UsageLine);
                return ExitCodes.Ok;
            }

            if (args.Length == 0 || Array.IndexOf(Actions, args[0]) < 0)
            {
                env.Error.WriteLine((args.Length == 0 ? string.Empty : $"Unknown viz action '{args[0]}'. ") + "Usage: rvtharness " + UsageLine);
                return ExitCodes.UsageOrConfig;
            }

            var rest = new string[args.Length - 1];
            Array.Copy(args, 1, rest, 0, rest.Length);
            if (!ArgParsing.TryParse(rest, new[] { "--spec", "--file", "--session", "--pid", "--pipe", "--timeout" }, new[] { "--json" },
                    out var values, out var flags, out var error))
            {
                env.Error.WriteLine(error);
                return ExitCodes.UsageOrConfig;
            }

            var timeoutSeconds = 60;
            if (values.TryGetValue("--timeout", out var timeoutText) &&
                (!ArgParsing.TryParseInt(timeoutText, out timeoutSeconds) || timeoutSeconds <= 0))
            {
                env.Error.WriteLine($"Invalid --timeout value '{timeoutText}'.");
                return ExitCodes.UsageOrConfig;
            }

            if (!TryReadSpec(values, env, out var spec, out error))
            {
                env.Error.WriteLine(error);
                return ExitCodes.UsageOrConfig;
            }

            var json = flags.Contains("--json");
            var request = new CoreOpRequest
            {
                Op = Ops.CorePrefix + "viz." + args[0],
                Id = Guid.NewGuid().ToString("N").Substring(0, 8),
                TimeoutMs = timeoutSeconds * 1000L,
                Spec = spec,
            };

            var target = RunPlumbing.ResolveTarget(values, env);
            if (!target.Resolved)
            {
                return DocCommand.Emit(request.Op, target.ExitCode, null, "no-target", target.Message ?? "No target.", env, json);
            }

            var result = PipeClient.Execute(target.PipeName!, request, TimeSpan.FromSeconds(timeoutSeconds + 15L));
            return DocCommand.Report(request.Op, result, env, json, (_, data, output) => output.WriteLine(JsonCodec.Serialize(data)));
        }

        private static bool TryReadSpec(
            Dictionary<string, string> values, CliEnvironment env, out Dictionary<string, object?>? spec, out string? error)
        {
            spec = null;
            error = null;
            var inline = values.TryGetValue("--spec", out var text);
            if (values.TryGetValue("--file", out var file))
            {
                if (inline)
                {
                    error = "Give --spec or --file, not both.";
                    return false;
                }
                try
                {
                    text = File.ReadAllText(Path.Combine(env.WorkingDirectory, file!));
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
                {
                    error = $"Cannot read --file '{file}': {ex.Message}";
                    return false;
                }
            }
            if (text == null)
            {
                return true;
            }

            try
            {
                spec = JsonCodec.Parse(text) as Dictionary<string, object?>;
                error = spec == null ? "The arguments must be a JSON object." : null;
            }
            catch (FormatException ex)
            {
                error = "The arguments are not valid JSON: " + ex.Message;
            }
            return spec != null;
        }
    }
}
