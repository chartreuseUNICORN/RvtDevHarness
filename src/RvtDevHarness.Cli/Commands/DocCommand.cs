using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Cli.Commands
{
    /// <summary>
    /// <c>rvtharness doc &lt;list|recent|open|switch|close&gt; [--path P | --index N | --title T]
    /// [--session ID] [--pid N] [--pipe NAME] [--timeout S] [--json]</c> — document navigation in the live Revit session. Sends one
    /// <c>core.doc.&lt;verb&gt;</c> request over the PIPE (wire contract: WP-DOC §1) and reports the core's answer.
    ///
    /// Target-option rules are checked here before anything contacts Revit (exit 7): list/recent take none; open takes
    /// exactly one of <c>--path</c>/<c>--index</c>; switch/close take exactly one of <c>--path</c>/<c>--title</c>. A
    /// relative <c>--path</c> is made absolute against the CLI's working directory. The core repeats every check and
    /// owns the gate decision (open/switch/close need the human-opened gate; exit 8 otherwise).
    /// </summary>
    public sealed class DocCommand : ICommand
    {
        public string Name => "doc";

        internal const string UsageLine =
            "doc <list|recent|open|switch|close> [--path P | --index N | --title T] [--session ID] [--pid N] [--pipe NAME] [--timeout S] [--json]";

        private static readonly string[] Verbs = { "list", "recent", "open", "switch", "close" };

        public int Run(string[] args, CliEnvironment env)
        {
            if (args.Length == 1 && (args[0] == "--help" || args[0] == "-h"))
            {
                env.Out.WriteLine("Usage: rvtharness " + UsageLine);
                return ExitCodes.Ok;
            }

            if (args.Length == 0 || Array.IndexOf(Verbs, args[0]) < 0)
            {
                env.Error.WriteLine(args.Length == 0
                    ? "Usage: rvtharness " + UsageLine
                    : $"Unknown doc verb '{args[0]}'. Usage: rvtharness {UsageLine}");
                return ExitCodes.UsageOrConfig;
            }

            var verb = args[0];
            var rest = new string[args.Length - 1];
            Array.Copy(args, 1, rest, 0, rest.Length);

            var valueOptions = new[] { "--session", "--pid", "--pipe", "--timeout", "--path", "--index", "--title" };
            var flagOptions = new[] { "--json" };
            if (!ArgParsing.TryParse(rest, valueOptions, flagOptions, out var values, out var flags, out var error))
            {
                env.Error.WriteLine(error);
                return ExitCodes.UsageOrConfig;
            }

            var jsonOutput = flags.Contains("--json");

            long timeoutMs = verb == "open" ? 300000 : 60000;
            if (values.TryGetValue("--timeout", out var timeoutText))
            {
                if (!ArgParsing.TryParseInt(timeoutText, out var timeoutSeconds) || timeoutSeconds <= 0)
                {
                    env.Error.WriteLine($"Invalid --timeout value '{timeoutText}'.");
                    return ExitCodes.UsageOrConfig;
                }
                timeoutMs = timeoutSeconds * 1000L;
            }

            var request = new CoreOpRequest
            {
                Op = Ops.CorePrefix + "doc." + verb,
                Id = Guid.NewGuid().ToString("N").Substring(0, 8),
                TimeoutMs = timeoutMs,
            };

            if (!ApplyTarget(verb, values, env, request, out var targetError))
            {
                env.Error.WriteLine(targetError);
                return ExitCodes.UsageOrConfig;
            }

            var target = RunPlumbing.ResolveTarget(values, env);
            if (!target.Resolved)
            {
                return Emit(request.Op, target.ExitCode, null, "no-target", target.Message ?? "No target.", env, jsonOutput);
            }

            var clientTimeout = TimeSpan.FromMilliseconds(timeoutMs) + TimeSpan.FromSeconds(15);
            var pipeResult = PipeClient.Execute(target.PipeName!, request, clientTimeout);
            return Report(request.Op, pipeResult, env, jsonOutput);
        }

        /// <summary>Validates the verb's target options and copies them onto <paramref name="request"/>.</summary>
        private static bool ApplyTarget(
            string verb, Dictionary<string, string> values, CliEnvironment env, CoreOpRequest request, out string error)
        {
            error = string.Empty;
            var hasPath = values.TryGetValue("--path", out var path);
            var hasIndex = values.TryGetValue("--index", out var indexText);
            var hasTitle = values.TryGetValue("--title", out var title);

            switch (verb)
            {
                case "list":
                case "recent":
                    if (hasPath || hasIndex || hasTitle)
                    {
                        error = $"'doc {verb}' takes no --path, --index or --title.";
                        return false;
                    }
                    return true;

                case "open":
                    if (hasTitle)
                    {
                        error = "'doc open' takes --path or --index, not --title.";
                        return false;
                    }
                    if (hasPath == hasIndex)
                    {
                        error = "'doc open' needs exactly one of --path P or --index N.";
                        return false;
                    }
                    if (hasIndex)
                    {
                        if (!long.TryParse(indexText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index) || index < 1)
                        {
                            error = $"Invalid --index value '{indexText}' (an integer >= 1).";
                            return false;
                        }
                        request.Index = index;
                        return true;
                    }
                    break;

                default: // switch, close
                    if (hasIndex)
                    {
                        error = $"'doc {verb}' takes --path or --title, not --index.";
                        return false;
                    }
                    if (hasPath == hasTitle)
                    {
                        error = $"'doc {verb}' needs exactly one of --path P or --title T.";
                        return false;
                    }
                    if (hasTitle)
                    {
                        if (string.IsNullOrEmpty(title))
                        {
                            error = "--title must not be empty.";
                            return false;
                        }
                        request.Title = title;
                        return true;
                    }
                    break;
            }

            // --path (open, switch, close).
            if (string.IsNullOrWhiteSpace(path))
            {
                error = "--path must not be empty.";
                return false;
            }
            try
            {
                request.Path = Path.GetFullPath(Path.Combine(env.WorkingDirectory, path!));
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                error = $"Invalid --path value '{path}': {ex.Message}";
                return false;
            }
            return true;
        }

        /// <summary>Reports the answer to any <c>core.*</c> op. <paramref name="writeHuman"/> prints a success without <c>--json</c>.</summary>
        internal static int Report(
            string op, PipeClientResult pipeResult, CliEnvironment env, bool jsonOutput,
            Action<string, Dictionary<string, object?>, TextWriter>? writeHuman = null)
        {
            if (pipeResult.Core != null)
            {
                var core = pipeResult.Core;
                object? data = null;
                try
                {
                    data = JsonCodec.Parse(core.Data);
                }
                catch (FormatException)
                {
                    // Data is re-serialized by the codec, so this is not expected; report what we have.
                }

                var bag = data as Dictionary<string, object?>;
                if (core.Ok)
                {
                    return Emit(op, ExitCodes.Ok, data, null, null, env, jsonOutput, writeHuman: writeHuman);
                }

                if (bag != null && bag.ContainsKey("refused"))
                {
                    var code = Str(bag, "refused");
                    var message = Str(bag, "message");
                    return Emit(op, ExitCodes.Failure, data, code, message, env, jsonOutput, refused: true);
                }

                return Emit(op, ExitCodes.Failure, data, "failed", $"{op} failed: {core.Data}", env, jsonOutput);
            }

            if (pipeResult.Error != null)
            {
                var e = pipeResult.Error;
                var exitCode = PipeClient.MapErrorExitCode(e.Code);
                return Emit(op, exitCode, null, e.Code, e.Message, env, jsonOutput, stack: e.Stack);
            }

            if (pipeResult.TransportProblem != null)
            {
                return Emit(op, pipeResult.ExitCode, null, "transport", pipeResult.TransportProblem, env, jsonOutput);
            }

            // A run/preview-shaped reply to a core.* request: the peer is not speaking this contract.
            var exit = pipeResult.ExitCode == ExitCodes.Ok ? ExitCodes.Failure : pipeResult.ExitCode;
            return Emit(op, exit, null, "unexpected-response", $"Unexpected response to {op}.", env, jsonOutput);
        }

        /// <summary>
        /// Prints one outcome. Errors always go to stderr (also with <c>--json</c>, where stdout carries only the
        /// JSON object); success text goes to stdout.
        /// </summary>
        internal static int Emit(
            string op, int exitCode, object? data, string? errorCode, string? errorMessage,
            CliEnvironment env, bool jsonOutput, bool refused = false, string? stack = null,
            Action<string, Dictionary<string, object?>, TextWriter>? writeHuman = null)
        {
            if (errorCode != null)
            {
                if (refused)
                {
                    env.Error.WriteLine($"Refused ({errorCode}): {errorMessage}");
                }
                else if (errorCode == "no-target" || errorCode == "transport" || errorCode == "unexpected-response")
                {
                    env.Error.WriteLine(errorMessage);
                }
                else
                {
                    env.Error.WriteLine($"Error [{errorCode}]: {errorMessage}");
                    if (!string.IsNullOrEmpty(stack))
                    {
                        env.Error.WriteLine(stack);
                    }
                    if (errorCode == ErrorCodes.GateClosed)
                    {
                        env.Error.WriteLine(
                            "The transaction gate is closed: ask the human to click the RvtDevHarness ribbon gate toggle " +
                            "('Gate CLOSED') to open it, then retry.");
                    }
                    else if (errorCode == ErrorCodes.NoCore)
                    {
                        env.Error.WriteLine("No harness core is loaded: run rvtharness reload-core (no Revit restart needed).");
                    }
                }
            }

            if (jsonOutput)
            {
                env.Out.WriteLine(JsonCodec.Serialize(new Dictionary<string, object?>
                {
                    ["exitCode"] = (long)exitCode,
                    ["op"] = op,
                    ["ok"] = exitCode == ExitCodes.Ok,
                    ["data"] = data,
                    ["error"] = errorCode == null
                        ? null
                        : new Dictionary<string, object?> { ["code"] = errorCode, ["message"] = errorMessage },
                }));
                return exitCode;
            }

            if (exitCode == ExitCodes.Ok && data is Dictionary<string, object?> bag)
            {
                (writeHuman ?? WriteHuman)(op, bag, env.Out);
            }

            return exitCode;
        }

        private static void WriteHuman(string op, Dictionary<string, object?> data, TextWriter output)
        {
            switch (op.Substring((Ops.CorePrefix + "doc.").Length))
            {
                case "list":
                {
                    var docs = List(data, "documents");
                    foreach (var item in docs)
                    {
                        if (item is Dictionary<string, object?> doc)
                        {
                            output.WriteLine(DocLine(doc));
                        }
                    }
                    var count = Long(data, "count") ?? docs.Count;
                    output.WriteLine(count == 1 ? "1 document open." : $"{count} documents open.");
                    break;
                }

                case "recent":
                {
                    var files = List(data, "files");
                    foreach (var item in files)
                    {
                        if (item is Dictionary<string, object?> f)
                        {
                            // exists is null for a UNC path: the Core never probes a share on the transport thread.
                            var exists = Bool(f, "exists");
                            var suffix = exists == false ? "  (missing)"
                                : exists == null && f.TryGetValue("exists", out var raw) && raw == null ? "  (not checked)"
                                : string.Empty;
                            output.WriteLine($"  {Long(f, "index")}  {Str(f, "path")}{suffix}");
                        }
                    }
                    if (files.Count == 0)
                    {
                        output.WriteLine("  (no recent files)");
                    }
                    var version = Str(data, "revitVersion");
                    var iniPath = Str(data, "iniPath");
                    if (Bool(data, "iniFound") == true)
                    {
                        output.WriteLine($"Recent list (Revit {version}): {iniPath}  last written {Str(data, "iniLastWriteUtc")}");
                    }
                    else
                    {
                        output.WriteLine($"Recent list (Revit {version}) not found: {iniPath}");
                    }
                    var note = Str(data, "note");
                    if (!string.IsNullOrEmpty(note))
                    {
                        output.WriteLine($"Note: {note}");
                    }
                    break;
                }

                case "open":
                {
                    var doc = Dict(data, "document");
                    var sentence = Bool(data, "alreadyOpen") == true
                        ? $"Already open: {Describe(doc)}"
                        : $"Opened {Describe(doc)}";
                    if (Str(data, "resolvedFrom") == "recent")
                    {
                        sentence += $" from recent file {Long(data, "recentIndex")}";
                    }
                    var upgradedFrom = Str(data, "upgradedFrom");
                    if (!string.IsNullOrEmpty(upgradedFrom))
                    {
                        sentence += $", upgraded from Revit {upgradedFrom}";
                    }
                    output.WriteLine(sentence + ".");
                    break;
                }

                case "switch":
                {
                    var doc = Dict(data, "document");
                    output.WriteLine(Bool(data, "changed") == false
                        ? $"{Describe(doc)} is already the active document."
                        : $"Switched to {Describe(doc)}.");
                    break;
                }

                case "close":
                {
                    var remaining = Long(data, "remaining");
                    output.WriteLine(
                        $"Closed {Describe(Dict(data, "closed"))}; {remaining} document{(remaining == 1 ? string.Empty : "s")} remain{(remaining == 1 ? "s" : string.Empty)} open.");
                    break;
                }
            }
        }

        private static string DocLine(Dictionary<string, object?> doc)
        {
            var flags = new List<string>();
            if (Bool(doc, "workshared") == true) flags.Add("workshared");
            if (Bool(doc, "detached") == true) flags.Add("detached");
            if (Bool(doc, "modified") == true) flags.Add("modified");
            if (Bool(doc, "linked") == true) flags.Add("linked");
            if (Bool(doc, "family") == true) flags.Add("family");
            if (Bool(doc, "readOnlyFile") == true) flags.Add("read-only file");

            var marker = Bool(doc, "active") == true ? "*" : " ";
            var path = Str(doc, "path");
            var line = $"{marker} {Str(doc, "title")}  {(string.IsNullOrEmpty(path) ? "(unsaved)" : path)}";
            return flags.Count == 0 ? line : $"{line}  [{string.Join(", ", flags)}]";
        }

        private static string Describe(Dictionary<string, object?>? doc)
        {
            if (doc == null)
            {
                return "the document";
            }
            var path = Str(doc, "path");
            return $"'{Str(doc, "title")}' ({(string.IsNullOrEmpty(path) ? "unsaved" : path)})";
        }

        private static string? Str(Dictionary<string, object?> bag, string key)
            => bag.TryGetValue(key, out var v) && v is string s ? s : null;

        private static bool? Bool(Dictionary<string, object?> bag, string key)
            => bag.TryGetValue(key, out var v) && v is bool b ? b : (bool?)null;

        private static long? Long(Dictionary<string, object?> bag, string key)
        {
            if (!bag.TryGetValue(key, out var v)) return null;
            switch (v)
            {
                case long l: return l;
                case double d: return (long)d;
                default: return null;
            }
        }

        private static Dictionary<string, object?>? Dict(Dictionary<string, object?> bag, string key)
            => bag.TryGetValue(key, out var v) ? v as Dictionary<string, object?> : null;

        private static List<object?> List(Dictionary<string, object?> bag, string key)
            => bag.TryGetValue(key, out var v) && v is List<object?> list ? list : new List<object?>();
    }
}
