using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using RvtDevHarness.Graph;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Cli.Commands
{
    /// <summary>
    /// <c>rvtharness graph</c>: the model graph of a live Revit session. <c>scan</c>, <c>status</c> and <c>cancel</c> ask the core
    /// (<c>core.graph.*</c>, over the pipe); the scan runs in short steps on Revit's UI thread and changes nothing in the model. Every
    /// other verb is a <see cref="GraphToolbox"/> tool answered from the session's graph file, without Revit's UI thread, so it also
    /// works while Revit is busy. Output is JSON on stdout; on stderr, a note when the graph may lag the model.
    /// </summary>
    public sealed class GraphCommand : ICommand
    {
        public string Name => "graph";

        internal const string UsageLine =
            "graph <scan [--wait]|status|cancel|guide|TOOL [ARGS-JSON | --args JSON | --file PATH]> [--session ID] [--pid N] [--pipe NAME] [--timeout S]";

        public static readonly IReadOnlyList<string> Tools =
            new[] { "overview", "find", "get", "trace", "impact", "path", "relate", "near", "sql" };

        // Only one client at a time can hold the pipe. Not worth waiting for: the answer only gets a note.
        private static readonly TimeSpan FreshnessConnectTimeout = TimeSpan.FromMilliseconds(300);
        private static readonly TimeSpan FreshnessTimeout = TimeSpan.FromSeconds(2);

        /// <summary>Test seam: how long <c>scan --wait</c> sleeps between two status requests.</summary>
        internal static int PollMs = 500;

        public int Run(string[] args, CliEnvironment env)
        {
            var verb = args.Length > 0 ? args[0] : "";
            if (verb == "--help" || verb == "-h")
            {
                env.Out.WriteLine("Usage: rvtharness " + UsageLine);
                env.Out.WriteLine("Tools: " + string.Join(", ", Tools) + ". 'graph guide' explains them.");
                return ExitCodes.Ok;
            }

            var isTool = Tools.Contains(verb);
            if (!isTool && verb != "scan" && verb != "status" && verb != "cancel" && verb != "guide")
                return Usage(env, (verb.Length == 0 ? "" : $"Unknown graph verb '{verb}'. ") + "Usage: rvtharness " + UsageLine);

            var rest = args.Skip(1).ToList();
            string? toolArgs = null;
            if (isTool && rest.Count > 0 && rest[0].TrimStart().StartsWith("{", StringComparison.Ordinal))
            {
                toolArgs = rest[0];
                rest.RemoveAt(0);
            }

            var valueOptions = new List<string> { "--session", "--pid", "--pipe", "--revit-version", "--timeout" };
            if (isTool) valueOptions.AddRange(new[] { "--args", "--file" });
            var flagOptions = verb == "scan" ? new[] { "--wait" } : Array.Empty<string>();
            if (!ArgParsing.TryParse(rest.ToArray(), valueOptions, flagOptions, out var values, out var flags, out var error))
                return Usage(env, error!);

            if (verb == "guide")
            {
                env.Out.WriteLine(GraphToolbox.Guide);
                env.Out.WriteLine(GraphToolbox.SqlGuide);
                return ExitCodes.Ok;
            }

            var timeout = TimeSpan.FromSeconds(verb == "scan" ? 600 : 60);
            if (values.TryGetValue("--timeout", out var timeoutText))
            {
                if (!ArgParsing.TryParseInt(timeoutText, out var seconds) || seconds <= 0)
                    return Usage(env, $"Invalid --timeout value '{timeoutText}'.");
                timeout = TimeSpan.FromSeconds(seconds);
            }

            if ((toolArgs != null ? 1 : 0) + (values.ContainsKey("--args") ? 1 : 0) + (values.ContainsKey("--file") ? 1 : 0) > 1)
                return Usage(env, "Give the tool arguments once: as JSON, with --args or with --file.");
            if (values.TryGetValue("--args", out var argsOption)) toolArgs = argsOption;
            if (values.TryGetValue("--file", out var file))
            {
                try
                {
                    toolArgs = File.ReadAllText(Path.Combine(env.WorkingDirectory, file));
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
                {
                    return Usage(env, $"Cannot read --file '{file}': {ex.Message}");
                }
            }

            var target = RunPlumbing.ResolveTarget(values, env);
            if (!target.Resolved)
            {
                env.Error.WriteLine(target.Message ?? "No target.");
                return target.ExitCode;
            }

            if (isTool) return CallTool(verb, toolArgs, target, timeout, env);
            if (verb == "scan") return Scan(target, flags.Contains("--wait"), timeout, env);
            return Report(Ask(verb, target, timeout, null), env);
        }

        private static int Usage(CliEnvironment env, string message)
        {
            env.Error.WriteLine(message);
            return ExitCodes.UsageOrConfig;
        }

        // ---- tools -------------------------------------------------------------------------------------------------

        private static int CallTool(string tool, string? toolArgs, TargetResolution target, TimeSpan timeout, CliEnvironment env)
        {
            if (!target.TargetPid.HasValue) return Usage(env, "The graph tools need --session or --pid; --pipe does not say which session's graph to read.");

            // Asked before the files are read, so that what it says is not newer than the answer.
            var status = Status(Ask("status", target, FreshnessTimeout, FreshnessConnectTimeout));
            GraphAnswer answer;
            using (var cts = new CancellationTokenSource(timeout))
            {
                answer = Service(target, env).Call(tool, toolArgs, cts.Token);
            }

            env.Out.WriteLine(answer.Json);
            if (!answer.Ok)
            {
                if (answer.Json.Contains("\"" + GraphService.NotScanned + "\"", StringComparison.Ordinal))
                {
                    env.Error.WriteLine(Text(status, "state") == "building"
                        ? $"The first scan is still running ({Number(Bag(status, "counts"), "nodes")} nodes so far). Try again when it is done."
                        : "Scan the model first: revit_graph_scan, or rvtharness graph scan.");
                }

                return ExitCodes.Failure;
            }

            var note = answer.Note ?? FreshnessNote(status);
            if (note != null) env.Error.WriteLine("Note: " + note);
            return ExitCodes.Ok;
        }

        private static GraphService Service(TargetResolution target, CliEnvironment env)
        {
            var ticks = target.Session?.Stamp?.StartedUtcTicks ?? 0;
            var started = ticks > 0 && ticks <= DateTime.MaxValue.Ticks ? new DateTime(ticks, DateTimeKind.Utc) : (DateTime?)null;
            return new GraphService(GraphService.SessionRoot(env.LocalAppDataRoot, target.TargetPid!.Value), started);
        }

        /// <summary>What the core's status says about edits that are not in the graph; null when it is up to date.</summary>
        internal static string? FreshnessNote(Dictionary<string, object?>? status)
        {
            if (status == null) return "Revit was busy or did not answer, so recent edits may be missing from the graph.";
            if (Text(status, "state") == "building") return "A new scan is running; this answer is from the scan before it.";
            var stale = Bag(status, "stale");
            if (Flag(stale, "journalOff")) return "Edits made since the scan are not followed (the harness core was reloaded, or the last scan did not finish); scan again.";
            if (Flag(stale, "needsRebuild")) return "Some edits could not be followed; scan again.";
            if (Flag(stale, "deltaFailing")) return "Recent edits could not be added to the graph: " + Text(status, "lastError");
            var pending = Number(status, "pendingDeltaIds");
            return pending > 0 ? $"{pending} changed elements are not in the graph yet; they are added when Revit is idle." : null;
        }

        // ---- scan, status, cancel ----------------------------------------------------------------------------------

        private static int Scan(TargetResolution target, bool wait, TimeSpan timeout, CliEnvironment env)
        {
            GraphService.DeleteEndedSessions(env.LocalAppDataRoot, env.ProcessLister.GetRevitPids);

            var deadline = DateTime.UtcNow + timeout;
            var started = Ask("build", target, TimeSpan.FromSeconds(30), null);
            if (!wait || started.ExitCode != ExitCodes.Ok) return Report(started, env);

            while (true)
            {
                Thread.Sleep(PollMs);
                var reply = Ask("status", target, TimeSpan.FromSeconds(30), null);
                var status = Status(reply);
                if (status != null && Text(status, "state") != "building")
                {
                    if (Text(status, "state") == "idle" && target.TargetPid.HasValue)
                    {
                        var loaded = Service(target, env).CatchUp();
                        if (!loaded.Ok)
                        {
                            env.Out.WriteLine(loaded.Json);
                            return ExitCodes.Failure;
                        }
                    }

                    var exit = Report(reply, env);
                    return exit == ExitCodes.Ok && Text(status, "state") != "idle" ? ExitCodes.Failure : exit;
                }

                // Another request can hold the pipe for a while; only running out of time ends the wait.
                if (DateTime.UtcNow < deadline) continue;
                env.Error.WriteLine("The scan is still running; see 'rvtharness graph status'.");
                return ExitCodes.BusyOrTimeout;
            }
        }

        private static PipeClientResult Ask(string op, TargetResolution target, TimeSpan timeout, TimeSpan? connectTimeout)
        {
            var request = new CoreOpRequest { Op = Ops.CorePrefix + "graph." + op, Id = Guid.NewGuid().ToString("N").Substring(0, 8) };
            return PipeClient.Execute(target.PipeName!, request, timeout, connectTimeout);
        }

        private static Dictionary<string, object?>? Status(PipeClientResult reply)
        {
            if (reply.Core == null || !reply.Core.Ok) return null;
            try
            {
                return JsonCodec.Parse(reply.Core.Data) as Dictionary<string, object?>;
            }
            catch (FormatException)
            {
                return null;
            }
        }

        private static int Report(PipeClientResult reply, CliEnvironment env)
        {
            if (reply.Core != null)
            {
                env.Out.WriteLine(reply.Core.Data);
                return reply.Core.Ok ? ExitCodes.Ok : ExitCodes.Failure;
            }

            if (reply.Error != null)
            {
                env.Error.WriteLine($"Error [{reply.Error.Code}]: {reply.Error.Message}");
                if (reply.Error.Code == ErrorCodes.NoCore)
                    env.Error.WriteLine("No harness core is loaded: run rvtharness reload-core (no Revit restart needed).");
                return PipeClient.MapErrorExitCode(reply.Error.Code);
            }

            env.Error.WriteLine(reply.TransportProblem ?? "Unexpected response from the shim.");
            return reply.ExitCode == ExitCodes.Ok ? ExitCodes.Failure : reply.ExitCode;
        }

        private static string? Text(Dictionary<string, object?>? bag, string key) => bag != null && bag.TryGetValue(key, out var v) ? v as string : null;

        private static bool Flag(Dictionary<string, object?>? bag, string key) => bag != null && bag.TryGetValue(key, out var v) && v is true;

        private static long Number(Dictionary<string, object?>? bag, string key) => bag != null && bag.TryGetValue(key, out var v) && v is long n ? n : 0;

        private static Dictionary<string, object?>? Bag(Dictionary<string, object?>? bag, string key) =>
            bag != null && bag.TryGetValue(key, out var v) ? v as Dictionary<string, object?> : null;
    }
}
