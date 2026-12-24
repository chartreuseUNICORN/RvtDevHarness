using System;
using System.Collections.Generic;
using System.Linq;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Cli.Commands
{
    /// <summary>The result of executing a resolved run over the pipe: an exit code plus the raw pipe outcome.</summary>
    internal sealed class RunExecution
    {
        public int ExitCode { get; set; }
        public PipeClientResult? PipeResult { get; set; }
    }

    /// <summary>
    /// The resolved run target: either an explicit <c>--pipe</c> name, or the pipe of a discovered session.
    /// When resolution fails (bad <c>--pid</c>, no Revit, no shim pipe, stale shim), <see cref="PipeName"/>
    /// is null and <see cref="ExitCode"/>/<see cref="Message"/> carry the failure — but callers defer that
    /// failure until after they have expanded/validated the config, so a config error still wins the exit code
    /// (preserving the pre-refactor ordering where the assembly-missing check ran before discovery).
    /// </summary>
    internal sealed class TargetResolution
    {
        public string? PipeName { get; set; }
        public int? TargetPid { get; set; }
        public DiscoveredSession? Session { get; set; }
        public int ExitCode { get; set; } = ExitCodes.Ok;
        public string? Message { get; set; }

        public bool Resolved => PipeName != null;
    }

    /// <summary>
    /// Shared run plumbing used by both <see cref="RunCommand"/> and <see cref="ReloadRunCommand"/>:
    /// resolves the target pipe (explicit <c>--pipe</c>, or discovery via <c>--pid</c>/<c>--revit-version</c>),
    /// sends the run request, prints the result (human or <c>--json</c>), and saves last-run on success.
    /// Factored out so reload-run reuses run's behavior verbatim instead of copy-pasting it (design §5).
    /// </summary>
    internal static class RunPlumbing
    {
        /// <summary>
        /// The single "effective Revit version" rule (design §3): an explicit <c>--revit-version</c> flag wins,
        /// else the discovered/selected live session's version, else the config's <c>revitVersion</c>.
        /// </summary>
        public static string EffectiveVersion(string? flagVersion, string? sessionVersion, string configVersion)
        {
            if (!string.IsNullOrEmpty(flagVersion))
            {
                return flagVersion!;
            }
            if (!string.IsNullOrEmpty(sessionVersion))
            {
                return sessionVersion!;
            }
            return configVersion;
        }

        /// <summary>
        /// Resolves the run target from <c>--pipe</c> (verbatim, no discovery) or discovery via
        /// <c>--pid</c>/<c>--revit-version</c>. Never writes to the console — a failure is returned as an
        /// unresolved <see cref="TargetResolution"/> for the caller to surface after its own config checks.
        /// </summary>
        public static TargetResolution ResolveTarget(Dictionary<string, string> values, CliEnvironment env)
        {
            if (values.TryGetValue("--pipe", out var pipeOverride))
            {
                if (values.ContainsKey("--session"))
                {
                    return new TargetResolution
                    {
                        ExitCode = ExitCodes.UsageOrConfig,
                        Message = "--pipe and --session both choose the target. Pass only one.",
                    };
                }
                return new TargetResolution { PipeName = pipeOverride };
            }

            int? pidArg = null;
            if (values.TryGetValue("--pid", out var pidText))
            {
                if (!ArgParsing.TryParseInt(pidText, out var pidValue))
                {
                    return new TargetResolution
                    {
                        ExitCode = ExitCodes.UsageOrConfig,
                        Message = $"Invalid --pid value '{pidText}'.",
                    };
                }
                pidArg = pidValue;
            }
            values.TryGetValue("--revit-version", out var revitVersionArg);
            values.TryGetValue("--session", out var sessionArg);

            var discovery = new RevitDiscovery(env).Discover(pidArg, revitVersionArg, sessionArg);
            if (discovery.ExitCode != ExitCodes.Ok || discovery.Session == null)
            {
                return new TargetResolution
                {
                    ExitCode = discovery.ExitCode,
                    Message = discovery.Message,
                    Session = discovery.Session,
                };
            }

            return new TargetResolution
            {
                PipeName = PipeNaming.ForPid(discovery.Session.Pid),
                TargetPid = discovery.Session.Pid,
                Session = discovery.Session,
            };
        }

        /// <summary>
        /// Sends the resolved run request over <paramref name="target"/>'s pipe, prints the outcome
        /// (human or <c>--json</c>), and saves last-run on success. The target must already be resolved.
        /// </summary>
        public static RunExecution ExecuteRun(
            string effectiveName,
            string resolvedAssembly,
            string resolvedClass,
            long timeoutMs,
            TargetResolution target,
            HashSet<string> flags,
            CliEnvironment env)
        {
            var pipeName = target.PipeName!;
            var targetPid = target.TargetPid;

            var request = new RunRequest
            {
                Id = Guid.NewGuid().ToString("N").Substring(0, 8),
                AssemblyPath = resolvedAssembly,
                FullClassName = resolvedClass,
                TimeoutMs = timeoutMs,
            };

            var clientTimeout = TimeSpan.FromMilliseconds(timeoutMs) + TimeSpan.FromSeconds(15);
            var pipeResult = PipeClient.ExecuteRun(pipeName, request, clientTimeout);

            var jsonOutput = flags.Contains("--json");
            if (jsonOutput)
            {
                WriteJson(env, effectiveName, resolvedAssembly, resolvedClass, targetPid, pipeName, pipeResult);
            }
            else
            {
                WriteHuman(env, effectiveName, resolvedClass, targetPid, pipeName, pipeResult);
            }

            if (pipeResult.ExitCode == ExitCodes.Ok)
            {
                new LastRun
                {
                    Name = effectiveName,
                    AssemblyPath = resolvedAssembly,
                    FullClassName = resolvedClass,
                    TimeoutMs = timeoutMs,
                }.Save();
            }

            return new RunExecution { ExitCode = pipeResult.ExitCode, PipeResult = pipeResult };
        }

        private static void WriteHuman(
            CliEnvironment env, string name, string fullClassName, int? targetPid, string pipeName, PipeClientResult pipeResult)
        {
            env.Out.WriteLine($"Command: {name} ({fullClassName})");
            env.Out.WriteLine(targetPid.HasValue ? $"Target: pid {targetPid.Value}" : $"Target: pipe {pipeName}");

            if (pipeResult.Result != null)
            {
                var r = pipeResult.Result;
                env.Out.WriteLine($"Result: {r.RevitResult}");
                env.Out.WriteLine($"Message: {r.Message}");
                env.Out.WriteLine($"Stamp: {r.Stamp}");
                env.Out.WriteLine($"Duration: {r.DurationMs}ms");
                env.Out.WriteLine($"ALC leaks: {r.AlcLeaks}");
                if (!string.IsNullOrEmpty(r.TempFolder))
                {
                    env.Out.WriteLine($"Temp folder: {r.TempFolder}");
                }
            }
            else if (pipeResult.Error != null)
            {
                var e = pipeResult.Error;
                env.Out.WriteLine($"Error [{e.Code}]: {e.Message}");
                if (!string.IsNullOrEmpty(e.Stack))
                {
                    env.Out.WriteLine(e.Stack);
                }
                if (e.Code == ErrorCodes.NoCore)
                {
                    env.Out.WriteLine("No harness core is loaded: run rvtharness reload-core (no Revit restart needed).");
                }
            }
            else if (pipeResult.TransportProblem != null)
            {
                env.Out.WriteLine(pipeResult.TransportProblem);
            }

            env.Out.WriteLine($"Exit code: {pipeResult.ExitCode}");
        }

        private static void WriteJson(
            CliEnvironment env, string name, string assemblyPath, string fullClassName,
            int? targetPid, string pipeName, PipeClientResult pipeResult)
        {
            var obj = new Dictionary<string, object?>
            {
                ["name"] = name,
                ["assemblyPath"] = assemblyPath,
                ["fullClassName"] = fullClassName,
                ["pid"] = targetPid.HasValue ? (object?)(long)targetPid.Value : null,
                ["pipe"] = pipeName,
                ["exitCode"] = (long)pipeResult.ExitCode,
            };

            if (pipeResult.Result != null)
            {
                var r = pipeResult.Result;
                obj["ok"] = r.Ok;
                obj["revitResult"] = r.RevitResult;
                obj["message"] = r.Message;
                obj["stamp"] = r.Stamp;
                obj["durationMs"] = r.DurationMs;
                obj["alcLeaks"] = r.AlcLeaks;
                obj["tempFolder"] = r.TempFolder;
            }
            else if (pipeResult.Error != null)
            {
                var e = pipeResult.Error;
                obj["errorCode"] = e.Code;
                obj["errorMessage"] = e.Message;
                obj["errorStack"] = e.Stack;
            }
            else if (pipeResult.TransportProblem != null)
            {
                obj["transportProblem"] = pipeResult.TransportProblem;
            }

            env.Out.WriteLine(JsonCodec.Serialize(obj));
        }
    }
}
