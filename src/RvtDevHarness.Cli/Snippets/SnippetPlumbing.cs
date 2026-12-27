using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using RvtDevHarness.Cli.Commands;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Cli.Snippets
{
    /// <summary>
    /// Everything <c>rvtharness query</c>, <c>rvtharness eval</c> and <c>rvtharness preview</c> do,
    /// shared (design §1):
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

        /// <summary>Keys copied into the human-readable element table, in column order.</summary>
        private static readonly string[] ElementColumns = { "id", "kind", "category", "name", "typeName" };

        internal static string VerbFor(SnippetKind kind)
        {
            switch (kind)
            {
                case SnippetKind.Query: return "query";
                case SnippetKind.Preview: return "preview";
                default: return "eval";
            }
        }

        private static string? Value(Dictionary<string, string> values, string key)
        {
            return values.TryGetValue(key, out var text) ? text : null;
        }

        public static int Run(SnippetKind kind, string[] args, CliEnvironment env, ISnippetCompiler compiler)
        {
            var verb = VerbFor(kind);

            string? positional = null;
            var rest = args;
            if (args.Length > 0 && !args[0].StartsWith("--", StringComparison.Ordinal))
            {
                positional = args[0];
                rest = args.Skip(1).ToArray();
            }

            var valueOptions = kind == SnippetKind.Preview
                ? new[] { "--file", "--using", "--transaction", "--label", "--session", "--pid", "--revit-version", "--timeout", "--port", "--on-warning" }
                : new[] { "--file", "--using", "--transaction", "--on-warning", "--session", "--pid", "--revit-version", "--timeout", "--port" };
            var flagOptions = kind == SnippetKind.Preview ? new[] { "--json", "--append" } : new[] { "--json" };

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

            var onWarning = Value(values, "--on-warning");
            if (onWarning != null && (kind == SnippetKind.Query || (onWarning != "report" && onWarning != "rollback")))
            {
                env.Error.WriteLine(kind == SnippetKind.Query
                    ? "--on-warning is not valid for 'query' (queries change nothing)."
                    : $"Invalid --on-warning value '{onWarning}'; use 'report' or 'rollback'.");
                return ExitCodes.UsageOrConfig;
            }

            // A preview dry-runs inside a shim-owned TransactionGroup and captures what the snippet's own
            // transaction committed; without a transaction there is nothing to capture. Checked here so the
            // refusal costs no discovery, no build and no round trip (the wrapper throws for the same reason).
            if (kind == SnippetKind.Preview && string.IsNullOrWhiteSpace(Value(values, "--transaction")))
            {
                env.Error.WriteLine("A preview needs a transaction name: pass --transaction \"<name>\".");
                PrintUsage(env, verb);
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
            string wrapper;
            try
            {
                wrapper = SnippetWrapper.Generate(source, kind, ParseUsings(values), transactionName, onWarning == "rollback");
            }
            catch (ArgumentException ex)
            {
                // Belt and braces with the --transaction check above: the wrapper owns the rule, so its
                // refusal is surfaced as the same usage error rather than an unhandled exception.
                env.Error.WriteLine(ex.Message);
                PrintUsage(env, verb);
                return ExitCodes.UsageOrConfig;
            }

            var jsonOutput = flags.Contains("--json");
            var build = compiler.Compile(wrapper, effectiveVersion, env, out var compileExit);
            if (!jsonOutput)
            {
                // With --json, stdout is one JSON document and nothing else.
                env.Out.Write(build.Log);
            }
            if (compileExit != ExitCodes.Ok)
            {
                ReportCompileFailure(env, verb, jsonOutput, compileExit, build, source);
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

            var id = Guid.NewGuid().ToString("N").Substring(0, 8);
            RunRequest request;
            if (kind == SnippetKind.Preview)
            {
                var label = Value(values, "--label");
                request = new PreviewRequest
                {
                    Id = id,
                    AssemblyPath = build.AssemblyPath,
                    FullClassName = SnippetWrapper.FullClassName,
                    TimeoutMs = timeoutMs,
                    Label = string.IsNullOrWhiteSpace(label) ? "preview" : label!,
                    Append = flags.Contains("--append"),
                };
            }
            else
            {
                request = new RunRequest
                {
                    Id = id,
                    Op = kind == SnippetKind.Query ? Ops.Query : Ops.Eval,
                    AssemblyPath = build.AssemblyPath,
                    FullClassName = SnippetWrapper.FullClassName,
                    TimeoutMs = timeoutMs,
                };
            }

            var path = kind == SnippetKind.Query ? "/query" : kind == SnippetKind.Preview ? "/preview" : "/eval";
            var clientTimeout = TimeSpan.FromMilliseconds(timeoutMs) + TimeSpan.FromSeconds(15);
            var result = env.HttpTransport.Execute(port, path, request, clientTimeout);

            var feedback = SnippetFeedback.FromResult(kind, result, source);
            if (jsonOutput)
            {
                WriteJson(env, verb, target.TargetPid, port, result, feedback);
            }
            else
            {
                WriteHuman(env, verb, target.TargetPid, port, portIsExplicit, result, feedback);
            }

            var answered = result.Result != null || result.Preview != null;
            if (result.ExitCode != ExitCodes.Ok || !answered)
            {
                return result.ExitCode;
            }

            // Freshness canary, the same gate reload-run applies: the stamp baked into the loaded assembly
            // must match the sidecar the just-finished build wrote, else the shim ran a stale copy.
            var payloadStamp = result.Result != null ? result.Result.Stamp : result.Preview!.Stamp;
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

        private static void ReportCompileFailure(
            CliEnvironment env, string verb, bool jsonOutput, int exitCode, SnippetBuild build, string source)
        {
            var feedback = SnippetFeedback.ForCompile(build.Diagnostics, source);
            if (build.Diagnostics.Count == 0)
            {
                // Not a mistake in the snippet (no SDK, a failed restore): the log is the only explanation there is.
                feedback.Next = "The snippet project could not be built; nothing was run. Read the build log.";
            }

            if (!jsonOutput)
            {
                foreach (var line in feedback.Lines())
                {
                    env.Out.WriteLine(line);
                }
                return;
            }

            var obj = new Dictionary<string, object?>
            {
                ["kind"] = verb,
                ["exitCode"] = (long)exitCode,
                ["ok"] = false,
                ["errorCode"] = "compile-failed",
                ["errorMessage"] = build.Diagnostics.Count > 0 ? build.Diagnostics[0].Message : "the snippet project could not be built",
            };
            feedback.WriteTo(obj);
            env.Out.WriteLine(JsonCodec.Serialize(obj));
            if (build.Diagnostics.Count == 0)
            {
                env.Error.Write(build.Log);
            }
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
            CliEnvironment env, string verb, int? pid, int port, bool portIsExplicit, PipeClientResult result,
            SnippetFeedback feedback)
        {
            env.Out.WriteLine($"Kind: {verb}");
            env.Out.WriteLine(pid.HasValue
                ? $"Target: pid {pid.Value} (http port {port})"
                : portIsExplicit
                    ? $"Target: http port {port} (explicit)"
                    : $"Target: http port {port}");

            if (result.Preview != null)
            {
                WritePreview(env, result.Preview);
            }
            else if (result.Result != null)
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
                    env.Out.WriteLine("Ask the human to click the RvtDevHarness ribbon gate toggle (it reads 'Gate CLOSED'; one click opens it).");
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

            foreach (var line in feedback.Lines())
            {
                env.Out.WriteLine(line);
            }
            env.Out.WriteLine($"Exit code: {result.ExitCode}");
        }

        private static void WriteJson(
            CliEnvironment env, string verb, int? pid, int port, PipeClientResult result, SnippetFeedback feedback)
        {
            var obj = new Dictionary<string, object?>
            {
                ["kind"] = verb,
                ["pid"] = pid.HasValue ? (object?)(long)pid.Value : null,
                ["port"] = (long)port,
                ["exitCode"] = (long)result.ExitCode,
            };

            if (result.Preview != null)
            {
                // The preview response is emitted verbatim (every field the codec produced) so an agent
                // never has to guess which subset the CLI chose to forward; exitCode rides alongside.
                if (JsonCodec.Parse(result.Preview.Encode()) is Dictionary<string, object?> raw)
                {
                    foreach (var kvp in raw)
                    {
                        obj[kvp.Key] = kvp.Value;
                    }
                }
                obj["exitCode"] = (long)result.ExitCode;
            }
            else if (result.Result != null)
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

            feedback.WriteTo(obj);
            env.Out.WriteLine(JsonCodec.Serialize(obj));
        }

        /// <summary>
        /// The preview-specific body of the human output: what the dry run produced before the harness
        /// rolled it back, and what the human is now expected to do about it.
        /// </summary>
        private static void WritePreview(CliEnvironment env, PreviewResultResponse p)
        {
            env.Out.WriteLine($"Preview: {p.State}");

            if (!string.IsNullOrEmpty(p.ChangeSetId))
            {
                env.Out.WriteLine(
                    $"Change set: {p.ChangeSetId} (option {p.OptionIndex + 1}/{p.OptionCount}, \"{p.Label}\")");
            }

            env.Out.WriteLine($"Added {p.Added}  Modified {p.Modified}  Deleted {p.Deleted}");

            if (!string.IsNullOrEmpty(p.Overlay))
            {
                env.Out.WriteLine($"Overlay: {p.Overlay} ({p.Triangles} triangles)");
            }

            if (p.Failures.Count > 0)
            {
                env.Out.WriteLine("Failures:");
                foreach (var failure in p.Failures)
                {
                    env.Out.WriteLine($"  {failure}");
                }
            }

            if (p.Elements.Count > 0)
            {
                env.Out.WriteLine($"Elements ({p.Elements.Count}):");
                foreach (var element in p.Elements)
                {
                    var cells = ElementColumns
                        .Select(column => element.TryGetValue(column, out var cell) ? Cell(cell) : string.Empty)
                        .Where(cell => cell.Length > 0);
                    env.Out.WriteLine("  " + string.Join("  ", cells));
                }
            }

            env.Out.WriteLine("Message:");
            env.Out.WriteLine(p.Message);

            var hint = HintFor(p.State);
            if (hint != null)
            {
                env.Out.WriteLine(hint);
            }
        }

        /// <summary>What the agent should do next, per preview state. Null for an unrecognised state.</summary>
        private static string? HintFor(string state)
        {
            switch (state)
            {
                case "awaiting-human":
                    return "Ask the human to review the light-blue overlay in Revit and click Accept / " +
                        "Reject on the RvtDevHarness options bar, under the ribbon (<< / >> cycle options).";
                case "previewed-refused":
                    return "Revit refused the change during the dry run; nothing is pending.";
                case "previewed-empty":
                    return "The snippet changed nothing; nothing is pending.";
                default:
                    return null;
            }
        }

        /// <summary>One element-table cell: scalars bare, anything nested back through the codec.</summary>
        private static string Cell(object? value)
        {
            switch (value)
            {
                case null:
                    return string.Empty;
                case string text:
                    return text;
                case bool b:
                    return b ? "true" : "false";
                case long l:
                    return l.ToString(CultureInfo.InvariantCulture);
                case double d:
                    return d.ToString(CultureInfo.InvariantCulture);
                default:
                    return JsonCodec.Serialize(value);
            }
        }

        private static void PrintUsage(CliEnvironment env, string verb)
        {
            if (verb == "preview")
            {
                PrintPreviewUsage(env.Error);
                return;
            }

            var transaction = verb == "eval" ? " [--transaction \"name\"] [--on-warning report|rollback]" : string.Empty;
            env.Error.WriteLine(
                $"Usage: rvtharness {verb} \"<snippet>\" | --file <path> [--using NS,...]{transaction} " +
                "[--session ID] [--pid N] [--revit-version V] [--timeout S] [--port N] [--json]");
        }

        /// <summary>Both forms of the preview verb; shared with PreviewCommand's --clear and --help paths.</summary>
        internal static void PrintPreviewUsage(TextWriter writer)
        {
            writer.WriteLine(
                "Usage: rvtharness preview \"<snippet>\" | --file <path> --transaction \"name\" " +
                "[--using NS,...] [--label L] [--append] [--on-warning report|rollback] [--session ID] [--pid N] [--revit-version V] [--timeout S] " +
                "[--port N] [--json]");
            writer.WriteLine(
                "       rvtharness preview --clear [--session ID] [--pid N] [--revit-version V] [--timeout S] [--port N] [--json]");
            writer.WriteLine();
            writer.WriteLine(
                "Dry-runs the snippet inside a harness-owned transaction group that is ALWAYS rolled back, draws");
            writer.WriteLine(
                "the proposed geometry as a light-blue overlay in Revit, and leaves the change pending until a");
            writer.WriteLine(
                "human clicks Accept or Reject on the RvtDevHarness options bar (under the ribbon). The transaction gate is");
            writer.WriteLine(
                "never consulted, so a preview never returns exit 8.");
        }
    }
}
