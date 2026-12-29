using System;
using System.Collections.Generic;
using System.IO;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Cli.Commands
{
    /// <summary>
    /// <c>rvtharness reload-core [--session ID] [--pid N] [--revit-version V] [--timeout S] [--json] [--pipe NAME]</c> —
    /// hot-swaps the harness CORE (<c>RvtDevHarness.Core.dll</c>) inside a live Revit without a restart:
    /// build the config's <c>core</c> entry, send <c>core-reload</c> over the PIPE (HTTP lives in the core's
    /// half of the world and may be down mid-swap), then gate on the same freshness canary
    /// <c>reload-run</c> uses — the loaded core's stamp must match the just-built sidecar, else exit 6.
    ///
    /// Deliberate differences from <see cref="ReloadRunCommand"/>: it resolves ONLY the <c>core</c> entry
    /// (never <c>lastRun</c>), and it never writes <c>last-run.json</c> — reloading the core is not a run,
    /// and the ribbon's "Re-run last" must not be able to re-fire it.
    /// </summary>
    public sealed class ReloadCoreCommand : ICommand
    {
        public string Name => "reload-core";

        public int Run(string[] args, CliEnvironment env)
        {
            var valueOptions = new[] { "--session", "--pid", "--revit-version", "--timeout", "--pipe" };
            var flagOptions = new[] { "--json" };

            if (!ArgParsing.TryParse(args, valueOptions, flagOptions, out var values, out var flags, out var error))
            {
                env.Error.WriteLine(error);
                return ExitCodes.UsageOrConfig;
            }

            var jsonOutput = flags.Contains("--json");

            long timeoutMs = 120000;
            if (values.TryGetValue("--timeout", out var timeoutText))
            {
                if (!ArgParsing.TryParseInt(timeoutText, out var timeoutSeconds) || timeoutSeconds <= 0)
                {
                    env.Error.WriteLine($"Invalid --timeout value '{timeoutText}'.");
                    return ExitCodes.UsageOrConfig;
                }
                timeoutMs = timeoutSeconds * 1000L;
            }

            // Resolve the target first (the discovered session's Revit version feeds the effective-version
            // rule that expands the core entry's tokens). A discovery failure is deferred until after the
            // build, exactly as reload-run does, so a config error still wins the exit code.
            var target = RunPlumbing.ResolveTarget(values, env);
            values.TryGetValue("--revit-version", out var flagVersion);

            var resolved = ConfigResolver.ResolveCore(flagVersion, target.Session, env, out var resolveExit);
            if (resolved == null)
            {
                if (resolveExit != ExitCodes.Ok)
                {
                    return resolveExit;
                }

                // No "core" entry: this repo consumes the installed default core. Report what is actually
                // loaded over there and succeed — there is nothing to reload and nothing went wrong.
                return ReportInstalledCore(target, env, jsonOutput);
            }

            // 1. Build the core (SkipAddinDeploy) and capture the just-built sidecar stamp.
            var buildExit = BuildCommand.Build(resolved, env, out var sidecarStamp, out _);
            if (buildExit != ExitCodes.Ok)
            {
                return buildExit;
            }

            if (!File.Exists(resolved.ResolvedAssemblyPath))
            {
                env.Error.WriteLine($"Built core assembly not found at '{resolved.ResolvedAssemblyPath}'.");
                return ExitCodes.UsageOrConfig;
            }

            if (!target.Resolved)
            {
                env.Error.WriteLine(target.Message);
                return target.ExitCode;
            }

            // 2. Send core-reload over the pipe. fullClassName is empty by contract: the shim discovers the
            //    single IHarnessCore type in the assembly itself.
            var request = new RunRequest
            {
                Op = Ops.CoreReload,
                Id = Guid.NewGuid().ToString("N").Substring(0, 8),
                AssemblyPath = resolved.ResolvedAssemblyPath,
                FullClassName = string.Empty,
                TimeoutMs = timeoutMs,
            };

            var clientTimeout = TimeSpan.FromMilliseconds(timeoutMs) + TimeSpan.FromSeconds(15);
            var pipeResult = PipeClient.ExecuteRun(target.PipeName!, request, clientTimeout);

            return Report(pipeResult, resolved.ResolvedAssemblyPath, sidecarStamp, env, jsonOutput);
        }

        /// <summary>
        /// Maps the pipe outcome onto an exit code and prints it (human or <c>--json</c>). Never saves
        /// last-run: see the class remarks.
        /// </summary>
        private static int Report(
            PipeClientResult pipeResult, string assemblyPath, string? sidecarStamp, CliEnvironment env, bool jsonOutput)
        {
            int exitCode;
            var lines = new List<string>();
            var errorLines = new List<string>();
            string? payloadStamp = null;
            string? message = null;

            if (pipeResult.Result != null)
            {
                payloadStamp = pipeResult.Result.Stamp;
                message = pipeResult.Result.Message;

                if (pipeResult.ExitCode != ExitCodes.Ok || !pipeResult.Result.Ok)
                {
                    exitCode = pipeResult.ExitCode == ExitCodes.Ok ? ExitCodes.Failure : pipeResult.ExitCode;
                    errorLines.Add($"Core reload failed: {message}");
                }
                else if (!BuildStamp.IsMatch(sidecarStamp, payloadStamp))
                {
                    exitCode = ExitCodes.StaleImplLoad;
                    errorLines.Add("Stale impl load: the loaded assembly's stamp does not match the freshly built sidecar.");
                    errorLines.Add($"  sidecar stamp: {sidecarStamp ?? "(missing)"}");
                    errorLines.Add($"  payload stamp: {(string.IsNullOrEmpty(payloadStamp) ? "(missing)" : payloadStamp)}");
                }
                else
                {
                    exitCode = ExitCodes.Ok;
                    lines.Add(
                        $"Core reloaded: {assemblyPath}  stamp {payloadStamp}  " +
                        $"contract v{ContractVersionFromSummary(message)}");
                    lines.Add(message ?? string.Empty);
                    lines.Add($"Canary OK: sidecar and payload stamp match ({sidecarStamp}).");
                }
            }
            else if (pipeResult.Error != null)
            {
                var e = pipeResult.Error;
                message = e.Message;

                if (string.Equals(e.Code, ErrorCodes.ContractMismatch, StringComparison.Ordinal))
                {
                    exitCode = ExitCodes.CoreContractMismatch;
                    errorLines.Add(e.Message);
                }
                else if (string.Equals(e.Code, ErrorCodes.Busy, StringComparison.Ordinal))
                {
                    exitCode = ExitCodes.BusyOrTimeout;
                    errorLines.Add("a run is in flight; retry when it completes");
                }
                else
                {
                    exitCode = PipeClient.MapErrorExitCode(e.Code);
                    errorLines.Add($"Error [{e.Code}]: {e.Message}");
                    if (!string.IsNullOrEmpty(e.Stack))
                    {
                        errorLines.Add(e.Stack!);
                    }
                }
            }
            else
            {
                exitCode = pipeResult.ExitCode;
                message = pipeResult.TransportProblem;
                if (message != null)
                {
                    errorLines.Add(message);
                }
            }

            if (jsonOutput)
            {
                env.Out.WriteLine(JsonCodec.Serialize(new Dictionary<string, object?>
                {
                    ["exitCode"] = (long)exitCode,
                    ["assemblyPath"] = assemblyPath,
                    ["stamp"] = payloadStamp,
                    ["sidecarStamp"] = sidecarStamp,
                    ["message"] = message,
                }));
                return exitCode;
            }

            foreach (var line in lines)
            {
                env.Out.WriteLine(line);
            }
            foreach (var line in errorLines)
            {
                env.Error.WriteLine(line);
            }

            return exitCode;
        }

        /// <summary>
        /// Pulls <c>contractVersion</c> out of the shim's JSON reload summary. Best-effort: the message is
        /// informational, so anything unparseable degrades to <c>?</c> rather than failing the reload.
        /// </summary>
        private static string ContractVersionFromSummary(string? summary)
        {
            if (string.IsNullOrEmpty(summary))
            {
                return "?";
            }

            try
            {
                if (JsonCodec.Parse(summary!) is Dictionary<string, object?> raw &&
                    raw.TryGetValue("contractVersion", out var value))
                {
                    switch (value)
                    {
                        case long l: return l.ToString(System.Globalization.CultureInfo.InvariantCulture);
                        case double d: return ((long)d).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    }
                }
            }
            catch (FormatException)
            {
                // Not JSON (an older shim, or a hand-written message) — fall through.
            }

            return "?";
        }

        /// <summary>
        /// The no-<c>core</c>-entry path: probe the selected session's <c>/ping</c> (when it published an
        /// HTTP port) and report which core that Revit is actually running. Always exit 0 — a consumer repo
        /// having no core entry is the expected, healthy state.
        /// </summary>
        private static int ReportInstalledCore(TargetResolution target, CliEnvironment env, bool jsonOutput)
        {
            var port = target.Session?.Stamp?.HttpPort ?? 0;
            PingResultResponse? ping = null;
            if (port > 0)
            {
                ping = env.HttpTransport.Ping(port, TimeSpan.FromSeconds(2), out _);
            }

            var assembly = string.IsNullOrEmpty(ping?.CoreAssembly) ? "(unknown: no HTTP port)" : ping!.CoreAssembly;
            var stamp = ping?.CoreStamp ?? string.Empty;
            var contract = ping?.CoreContractVersion ?? 0;

            var message =
                $"No \"core\" entry in hotreload.json — this repo uses the installed core at {assembly} " +
                $"(stamp {stamp}, contract v{contract}). " +
                "Add a \"core\" entry only if you are developing RvtDevHarness itself.";

            if (jsonOutput)
            {
                env.Out.WriteLine(JsonCodec.Serialize(new Dictionary<string, object?>
                {
                    ["exitCode"] = (long)ExitCodes.Ok,
                    ["coreEntry"] = false,
                    ["coreAssembly"] = assembly,
                    ["coreStamp"] = stamp,
                    ["coreContractVersion"] = contract,
                    ["message"] = message,
                }));
            }
            else
            {
                env.Out.WriteLine(message);
            }

            return ExitCodes.Ok;
        }
    }
}
