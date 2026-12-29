using System;
using System.Collections.Generic;
using System.Linq;
using RvtDevHarness.Cli.Snippets;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Cli.Commands
{
    /// <summary>
    /// <c>rvtharness preview "&lt;statements&gt;" --transaction NAME [--label L] [--append] [--file P]
    /// [--using NS,...] [--session ID] [--pid N] [--revit-version V] [--timeout S] [--port N] [--json]</c> — compiles a
    /// model-mutating snippet marked <c>[RvtDevHarness.HarnessPreview]</c> and sends it to the shim, which
    /// dry-runs it inside a harness-owned transaction group that is always rolled back. Nothing is applied:
    /// the outcome is drawn as a light-blue overlay and left pending until a human clicks Accept or
    /// Reject on the RvtDevHarness options bar (under the ribbon). The transaction gate is never
    /// consulted, so exit 8 cannot happen here.
    ///
    /// <c>rvtharness preview --clear</c> withdraws the agent's own pending proposal. It builds nothing and
    /// needs no human (removing a pending set can never change the model), so it skips preflight entirely.
    /// </summary>
    public sealed class PreviewCommand : ICommand
    {
        private const long DefaultClearTimeoutMs = 30000;

        private readonly ISnippetCompiler _compiler;

        public PreviewCommand() : this(new DotnetBuildSnippetCompiler())
        {
        }

        /// <summary>Test seam: injects a compiler so the verb can be exercised without a real dotnet build.</summary>
        public PreviewCommand(ISnippetCompiler compiler)
        {
            _compiler = compiler;
        }

        public string Name => "preview";

        public int Run(string[] args, CliEnvironment env)
        {
            if (args.Any(a => a == "--help" || a == "-h"))
            {
                SnippetPlumbing.PrintPreviewUsage(env.Out);
                return ExitCodes.Ok;
            }

            if (args.Any(a => a == "--clear"))
            {
                return RunClear(args, env);
            }

            return SnippetPlumbing.Run(SnippetKind.Preview, args, env, _compiler);
        }

        /// <summary>
        /// <c>POST /preview/clear</c>: no snippet, no build, no preflight — just a bare request telling the
        /// kernel to drop whatever is pending and clear the overlay.
        /// </summary>
        private static int RunClear(string[] args, CliEnvironment env)
        {
            var valueOptions = new[] { "--session", "--pid", "--revit-version", "--timeout", "--port" };
            var flagOptions = new[] { "--clear", "--json" };

            if (!ArgParsing.TryParse(args, valueOptions, flagOptions, out var values, out var flags, out var parseError))
            {
                env.Error.WriteLine(parseError);
                SnippetPlumbing.PrintPreviewUsage(env.Error);
                return ExitCodes.UsageOrConfig;
            }

            var timeoutMs = DefaultClearTimeoutMs;
            if (values.TryGetValue("--timeout", out var timeoutText))
            {
                if (!ArgParsing.TryParseInt(timeoutText, out var timeoutSeconds) || timeoutSeconds <= 0)
                {
                    env.Error.WriteLine($"Invalid --timeout value '{timeoutText}'.");
                    return ExitCodes.UsageOrConfig;
                }
                timeoutMs = timeoutSeconds * 1000L;
            }

            int? portOverride = null;
            if (values.TryGetValue("--port", out var portText))
            {
                if (values.ContainsKey("--session"))
                {
                    env.Error.WriteLine("--port and --session both choose the target. Pass only one.");
                    return ExitCodes.UsageOrConfig;
                }
                if (!ArgParsing.TryParseInt(portText, out var portValue) || portValue <= 0)
                {
                    env.Error.WriteLine($"Invalid --port value '{portText}'.");
                    return ExitCodes.UsageOrConfig;
                }
                portOverride = portValue;
            }

            var target = RunPlumbing.ResolveTarget(values, env);
            var portIsExplicit = false;
            if (!target.Resolved)
            {
                if (!portOverride.HasValue)
                {
                    env.Error.WriteLine(target.Message);
                    return target.ExitCode;
                }

                portIsExplicit = true;
                env.Error.WriteLine(
                    $"Target discovery did not select a session ({target.Message ?? "no session"}); " +
                    $"continuing against the explicit --port {portOverride.Value}.");
            }

            var port = portOverride ?? target.Session?.Stamp?.HttpPort ?? 0;
            if (port <= 0)
            {
                env.Error.WriteLine(
                    "The selected session's shim exposes no HTTP port (older shim, or the listener failed to bind " +
                    "- see rvtharness logs). Restart Revit after reinstalling the shim.");
                return ExitCodes.NoShimPipe;
            }

            // "preview-clear" carries no payload; the shim parses it on the bare-request branch and ignores
            // the (empty) assembly fields the transport's RunRequest shape happens to carry.
            var request = new RunRequest
            {
                Id = Guid.NewGuid().ToString("N").Substring(0, 8),
                Op = Ops.PreviewClear,
                AssemblyPath = string.Empty,
                FullClassName = string.Empty,
                TimeoutMs = timeoutMs,
            };

            var clientTimeout = TimeSpan.FromMilliseconds(timeoutMs) + TimeSpan.FromSeconds(15);
            var result = env.HttpTransport.Execute(port, "/preview/clear", request, clientTimeout);

            if (flags.Contains("--json"))
            {
                WriteClearJson(env, target.TargetPid, port, result);
            }
            else
            {
                WriteClearHuman(env, target.TargetPid, port, portIsExplicit, result);
            }

            return result.ExitCode;
        }

        /// <summary>The shim answers a clear with whichever result shape its core uses; both carry a message.</summary>
        private static string ClearMessage(PipeClientResult result)
        {
            var message = result.Preview?.Message ?? result.Result?.Message;
            return string.IsNullOrWhiteSpace(message) ? "pending change set cleared" : message!;
        }

        private static void WriteClearHuman(
            CliEnvironment env, int? pid, int port, bool portIsExplicit, PipeClientResult result)
        {
            env.Out.WriteLine("Kind: preview-clear");
            env.Out.WriteLine(pid.HasValue
                ? $"Target: pid {pid.Value} (http port {port})"
                : portIsExplicit
                    ? $"Target: http port {port} (explicit)"
                    : $"Target: http port {port}");

            if (result.Preview != null || result.Result != null)
            {
                env.Out.WriteLine(ClearMessage(result));
            }
            else if (result.Error != null)
            {
                env.Out.WriteLine($"Error [{result.Error.Code}]: {result.Error.Message}");
            }
            else if (result.TransportProblem != null)
            {
                env.Out.WriteLine(result.TransportProblem);
            }

            env.Out.WriteLine($"Exit code: {result.ExitCode}");
        }

        private static void WriteClearJson(CliEnvironment env, int? pid, int port, PipeClientResult result)
        {
            var obj = new Dictionary<string, object?>
            {
                ["kind"] = "preview-clear",
                ["pid"] = pid.HasValue ? (object?)(long)pid.Value : null,
                ["port"] = (long)port,
                ["exitCode"] = (long)result.ExitCode,
            };

            if (result.Preview != null || result.Result != null)
            {
                obj["message"] = ClearMessage(result);
            }
            else if (result.Error != null)
            {
                obj["errorCode"] = result.Error.Code;
                obj["errorMessage"] = result.Error.Message;
            }
            else if (result.TransportProblem != null)
            {
                obj["transportProblem"] = result.TransportProblem;
            }

            env.Out.WriteLine(JsonCodec.Serialize(obj));
        }
    }
}
