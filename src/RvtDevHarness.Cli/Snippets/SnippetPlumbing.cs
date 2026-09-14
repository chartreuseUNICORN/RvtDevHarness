using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RvtDevHarness.Cli.Commands;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Cli.Snippets
{
    /// <summary>
    /// Everything <c>rvtharness query</c> and <c>rvtharness eval</c> do, shared (design §1):
    /// parse args -> textual pre-checks -> generate the wrapper -> compile a scratch project ->
    /// POST it to the shim's HTTP listener -> print -> freshness-canary gate.
    ///
    /// Deliberately NOT built on <see cref="RunPlumbing"/>'s printers: those are tied to a pipe target and
    /// to last-run persistence, neither of which applies to a snippet (a snippet is not re-runnable by
    /// name, so it must never overwrite the <c>run</c> verb's last-run record).
    /// </summary>
    public static class SnippetPlumbing
    {
        private const long DefaultQueryTimeoutMs = 30000;
        private const long DefaultEvalTimeoutMs = 120000;

        public static int Run(SnippetKind kind, string[] args, CliEnvironment env, ISnippetCompiler compiler)
        {
            var verb = kind == SnippetKind.Query ? "query" : "eval";

            string? positional = null;
            var rest = args;
            if (args.Length > 0 && !args[0].StartsWith("--", StringComparison.Ordinal))
            {
                positional = args[0];
                rest = args.Skip(1).ToArray();
            }

            var valueOptions = new[] { "--file", "--using", "--transaction", "--pid", "--revit-version", "--timeout", "--port" };
            var flagOptions = new[] { "--json" };

            if (!ArgParsing.TryParse(rest, valueOptions, flagOptions, out var values, out var flags, out var parseError))
            {
                env.Error.WriteLine(parseError);
                PrintUsage(env, verb);
                return ExitCodes.UsageOrConfig;
            }

            // --transaction is an eval-only concept: a query is read-only by construction.
            if (kind == SnippetKind.Query && values.ContainsKey("--transaction"))
            {
                env.Error.WriteLine("--transaction is not valid for 'query' (queries are read-only); use 'rvtharness eval'.");
                return ExitCodes.UsageOrConfig;
            }

            if (!TryReadSource(positional, values, env, out var source))
            {
                PrintUsage(env, verb);
                return ExitCodes.UsageOrConfig;
            }

            var problems = SnippetPreflight.Check(source, kind);
            if (problems.Count > 0)
            {
                foreach (var problem in problems)
                {
                    env.Error.WriteLine(problem);
                }
                return ExitCodes.UsageOrConfig;
            }

            var timeoutMs = kind == SnippetKind.Query ? DefaultQueryTimeoutMs : DefaultEvalTimeoutMs;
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
                if (!ArgParsing.TryParseInt(portText, out var portValue) || portValue <= 0)
                {
                    env.Error.WriteLine($"Invalid --port value '{portText}'.");
                    return ExitCodes.UsageOrConfig;
                }
                portOverride = portValue;
            }

            // Resolve the target first: a live session's Revit version feeds the effective-version rule, and
            // its stamp carries the HTTP port. Discovery failure is deferred until after the compile, so a
            // snippet that does not even compile reports that rather than "no Revit".
            var target = RunPlumbing.ResolveTarget(values, env);
            values.TryGetValue("--revit-version", out var flagVersion);

            var effectiveVersion = RunPlumbing.EffectiveVersion(
                flagVersion, target.Session?.Stamp?.RevitVersion, ConfigRevitVersion(env));
            if (string.IsNullOrEmpty(effectiveVersion))
            {
                env.Error.WriteLine(
                    "Cannot determine the Revit version to compile the snippet against; pass --revit-version <YYYY> " +
                    "(or set 'revitVersion' in hotreload.json, or run against a live Revit session).");
                return ExitCodes.UsageOrConfig;
            }

            try
            {
                RevitVersionMap.TfmFor(effectiveVersion);
            }
            catch (ArgumentException)
            {
                env.Error.WriteLine(
                    $"Revit version '{effectiveVersion}' is not a supported Revit year " +
                    $"({RevitVersionMap.MinSupportedYear}-{RevitVersionMap.MaxSupportedYear}); pass --revit-version <YYYY>.");
                return ExitCodes.UsageOrConfig;
            }

            values.TryGetValue("--transaction", out var transactionName);
            var wrapper = SnippetWrapper.Generate(source, kind, ParseUsings(values), transactionName);

            var build = compiler.Compile(wrapper, effectiveVersion, env, out var compileExit);
            if (compileExit != ExitCodes.Ok)
            {
                return compileExit;
            }

            // --port names the shim's HTTP listener outright, so it is also the escape hatch for a session
            // discovery cannot see (a stale/missing session stamp, a Revit the process lister does not
            // enumerate). When it is given, a failed target resolution must NOT abort the run: we proceed
            // with the explicit port and an unknown pid. Without --port, discovery stays authoritative and
            // its exit code surfaces unchanged. Note the effective Revit version was already resolved
            // above WITHOUT a live session in that case (--revit-version, else hotreload.json, else exit 7
            // before anything is compiled).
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

            var request = new RunRequest
            {
                Id = Guid.NewGuid().ToString("N").Substring(0, 8),
                Op = kind == SnippetKind.Query ? Ops.Query : Ops.Eval,
                AssemblyPath = build.AssemblyPath,
                FullClassName = SnippetWrapper.FullClassName,
                TimeoutMs = timeoutMs,
            };

            var path = kind == SnippetKind.Query ? "/query" : "/eval";
            var clientTimeout = TimeSpan.FromMilliseconds(timeoutMs) + TimeSpan.FromSeconds(15);
            var result = env.HttpTransport.Execute(port, path, request, clientTimeout);

            var jsonOutput = flags.Contains("--json");
            if (jsonOutput)
            {
                WriteJson(env, verb, target.TargetPid, port, result);
            }
            else
            {
                WriteHuman(env, verb, target.TargetPid, port, portIsExplicit, result);
            }

            if (result.ExitCode != ExitCodes.Ok || result.Result == null)
            {
                return result.ExitCode;
            }

            // Freshness canary, the same gate reload-run applies: the stamp baked into the loaded assembly
            // must match the sidecar the just-finished build wrote, else the shim ran a stale copy.
            var payloadStamp = result.Result.Stamp;
            if (!BuildStamp.IsMatch(build.SidecarStamp, payloadStamp))
            {
                env.Error.WriteLine(
                    "Stale impl load: the loaded assembly's stamp does not match the freshly built sidecar.");
                env.Error.WriteLine($"  sidecar stamp: {build.SidecarStamp ?? "(missing)"}");
                env.Error.WriteLine($"  payload stamp: {(string.IsNullOrEmpty(payloadStamp) ? "(missing)" : payloadStamp)}");
                return ExitCodes.StaleImplLoad;
            }

            if (!jsonOutput)
            {
                env.Out.WriteLine($"Canary OK: sidecar and payload stamp match ({build.SidecarStamp}).");
            }

            return ExitCodes.Ok;
        }

        private static bool TryReadSource(
            string? positional, Dictionary<string, string> values, CliEnvironment env, out string source)
        {
            source = string.Empty;
            values.TryGetValue("--file", out var file);

            if (positional != null && file != null)
            {
                env.Error.WriteLine("Pass the snippet either positionally or with --file, not both.");
                return false;
            }

            if (file != null)
            {
                var path = Path.IsPathRooted(file) ? file : Path.Combine(env.WorkingDirectory, file);
                if (!File.Exists(path))
                {
                    env.Error.WriteLine($"Snippet file not found: '{path}'.");
                    return false;
                }

                try
                {
                    source = File.ReadAllText(path);
                }
                catch (IOException ex)
                {
                    env.Error.WriteLine($"Failed to read snippet file '{path}': {ex.Message}");
                    return false;
                }

                return true;
            }

            if (string.IsNullOrWhiteSpace(positional))
            {
                env.Error.WriteLine("No snippet given.");
                return false;
            }

            source = positional!;
            return true;
        }

        private static IReadOnlyList<string> ParseUsings(Dictionary<string, string> values)
        {
            if (!values.TryGetValue("--using", out var text) || string.IsNullOrWhiteSpace(text))
            {
                return Array.Empty<string>();
            }

            return text.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(part => part.Trim())
                .Where(part => part.Length > 0)
                .ToList();
        }

        /// <summary>The <c>revitVersion</c> from a hotreload.json found from the working directory upward, else "".</summary>
        private static string ConfigRevitVersion(CliEnvironment env)
        {
            var configPath = HotReloadConfig.FindConfig(env.WorkingDirectory);
            if (configPath == null)
            {
                return string.Empty;
            }

            try
            {
                return HotReloadConfig.Load(configPath).RevitVersion ?? string.Empty;
            }
            catch (Exception ex) when (ex is FormatException || ex is IOException)
            {
                return string.Empty;
            }
        }

        private static void WriteHuman(
            CliEnvironment env, string verb, int? pid, int port, bool portIsExplicit, PipeClientResult result)
        {
            env.Out.WriteLine($"Kind: {verb}");
            env.Out.WriteLine(pid.HasValue
                ? $"Target: pid {pid.Value} (http port {port})"
                : portIsExplicit
                    ? $"Target: http port {port} (explicit)"
                    : $"Target: http port {port}");

            if (result.Result != null)
            {
                var r = result.Result;
                env.Out.WriteLine($"Result: {r.RevitResult}");
                env.Out.WriteLine("Output:");
                env.Out.WriteLine(r.Message);
                env.Out.WriteLine($"Stamp: {r.Stamp}");
                env.Out.WriteLine($"Duration: {r.DurationMs}ms");
            }
            else if (result.Error != null)
            {
                var e = result.Error;
                env.Out.WriteLine($"Error [{e.Code}]: {e.Message}");
                if (!string.IsNullOrEmpty(e.Stack))
                {
                    env.Out.WriteLine(e.Stack);
                }
                if (e.Code == ErrorCodes.GateClosed)
                {
                    env.Out.WriteLine("Ask the human to click 'Open Gate' on the RvtDevHarness ribbon.");
                }
                if (e.Code == ErrorCodes.NoCore)
                {
                    env.Out.WriteLine("No harness core is loaded: run rvtharness reload-core (no Revit restart needed).");
                }
            }
            else if (result.TransportProblem != null)
            {
                env.Out.WriteLine(result.TransportProblem);
            }

            env.Out.WriteLine($"Exit code: {result.ExitCode}");
        }

        private static void WriteJson(CliEnvironment env, string verb, int? pid, int port, PipeClientResult result)
        {
            var obj = new Dictionary<string, object?>
            {
                ["kind"] = verb,
                ["pid"] = pid.HasValue ? (object?)(long)pid.Value : null,
                ["port"] = (long)port,
                ["exitCode"] = (long)result.ExitCode,
            };

            if (result.Result != null)
            {
                var r = result.Result;
                obj["ok"] = r.Ok;
                obj["revitResult"] = r.RevitResult;
                obj["output"] = r.Message;
                obj["stamp"] = r.Stamp;
                obj["durationMs"] = r.DurationMs;
            }
            else if (result.Error != null)
            {
                var e = result.Error;
                obj["errorCode"] = e.Code;
                obj["errorMessage"] = e.Message;
                obj["errorStack"] = e.Stack;
            }
            else if (result.TransportProblem != null)
            {
                obj["transportProblem"] = result.TransportProblem;
            }

            env.Out.WriteLine(JsonCodec.Serialize(obj));
        }

        private static void PrintUsage(CliEnvironment env, string verb)
        {
            var transaction = verb == "eval" ? " [--transaction \"name\"]" : string.Empty;
            env.Error.WriteLine(
                $"Usage: rvtharness {verb} \"<snippet>\" | --file <path> [--using NS,...]{transaction} " +
                "[--pid N] [--revit-version V] [--timeout S] [--port N] [--json]");
        }
    }
}
