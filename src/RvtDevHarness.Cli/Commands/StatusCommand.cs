using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Cli.Commands
{
    /// <summary>
    /// <c>rvtharness status [--pid N] [--revit-version V] [--json]</c> — reports discovered Revit
    /// sessions, the selected session's freshness, and hotreload.json validity. Read-only.
    /// </summary>
    public sealed class StatusCommand : ICommand
    {
        public string Name => "status";

        public int Run(string[] args, CliEnvironment env)
        {
            var valueOptions = new[] { "--pid", "--revit-version" };
            var flagOptions = new[] { "--json" };

            if (!ArgParsing.TryParse(args, valueOptions, flagOptions, out var values, out var flags, out var error))
            {
                env.Error.WriteLine(error);
                return ExitCodes.UsageOrConfig;
            }

            int? pidArg = null;
            if (values.TryGetValue("--pid", out var pidText))
            {
                if (!ArgParsing.TryParseInt(pidText, out var pidValue))
                {
                    env.Error.WriteLine($"Invalid --pid value '{pidText}'.");
                    return ExitCodes.UsageOrConfig;
                }
                pidArg = pidValue;
            }

            values.TryGetValue("--revit-version", out var revitVersionArg);
            var jsonOutput = flags.Contains("--json");

            var result = new RevitDiscovery(env).Discover(pidArg, revitVersionArg);

            var configPath = HotReloadConfig.FindConfig(env.WorkingDirectory);
            var configProblems = new List<string>();
            if (configPath != null)
            {
                try
                {
                    var config = HotReloadConfig.Load(configPath);
                    configProblems = config.Validate().ToList();
                }
                catch (Exception ex) when (ex is FormatException || ex is IOException)
                {
                    configProblems.Add($"Failed to load '{configPath}': {ex.Message}");
                }
            }

            // The gate/guard are live shim state, so they can only come from a round trip. Probe the
            // selected session's HTTP listener (short timeout - status must stay fast and never hang) and
            // treat any failure as informational: discovery alone decides the exit code.
            var probe = ProbeGate(env, result.Session);

            if (jsonOutput)
            {
                WriteJson(env, result, configPath, configProblems, probe);
            }
            else
            {
                WriteHuman(env, result, configPath, configProblems, probe);
            }

            // Config problems alone never change the exit code - only discovery does.
            return result.ExitCode;
        }

        /// <summary>The outcome of the optional gate/guard HTTP probe: a ping result, a problem, or neither.</summary>
        private sealed class GateProbe
        {
            public PingResultResponse? Ping { get; set; }
            public string? Problem { get; set; }
        }

        private static readonly TimeSpan PingTimeout = TimeSpan.FromSeconds(2);

        private static GateProbe ProbeGate(CliEnvironment env, DiscoveredSession? session)
        {
            var port = session?.Stamp?.HttpPort ?? 0;
            if (port <= 0)
            {
                return new GateProbe();
            }

            var ping = env.HttpTransport.Ping(port, PingTimeout, out var problem);
            return new GateProbe { Ping = ping, Problem = ping == null ? problem : null };
        }

        private static void WriteHuman(
            CliEnvironment env, DiscoveryResult result, string? configPath, IReadOnlyList<string> configProblems, GateProbe probe)
        {
            env.Out.WriteLine($"Revit sessions with a shim pipe: {result.Candidates.Count}");
            foreach (var candidate in result.Candidates)
            {
                env.Out.WriteLine($"  {DescribeSession(candidate)}");
            }

            if (result.Session != null)
            {
                env.Out.WriteLine($"Selected session: {DescribeSession(result.Session)}");
            }
            else
            {
                env.Out.WriteLine("Selected session: (none)");
            }

            if (probe.Ping != null)
            {
                env.Out.WriteLine(
                    $"Gate: {(probe.Ping.GateOpen ? "OPEN" : "CLOSED")}   " +
                    $"Save/Sync guard: {(probe.Ping.SaveGuardActive ? "ON" : "OFF")}");
                WriteCore(env, probe.Ping);
            }
            else if (probe.Problem != null)
            {
                env.Out.WriteLine($"HTTP ping failed: {probe.Problem}");
            }

            env.Out.WriteLine($"Status: {result.Message}");
            env.Out.WriteLine($"Exit code: {result.ExitCode}");

            if (configPath == null)
            {
                env.Out.WriteLine("hotreload.json: no hotreload.json found");
            }
            else if (configProblems.Count == 0)
            {
                env.Out.WriteLine($"hotreload.json: {configPath} (valid)");
            }
            else
            {
                env.Out.WriteLine($"hotreload.json: {configPath} ({configProblems.Count} problem(s)):");
                foreach (var problem in configProblems)
                {
                    env.Out.WriteLine($"  - {problem}");
                }
            }
        }

        /// <summary>
        /// Reports the live harness-core state from the ping: which core assembly is loaded, its stamp and
        /// contract version, the ALC-leak count (a non-zero count means an old core is still pinned — stale
        /// code, not just memory), and the core's own status bag one entry per line.
        /// </summary>
        private static void WriteCore(CliEnvironment env, PingResultResponse ping)
        {
            if (!ping.CoreLoaded)
            {
                env.Out.WriteLine("Core: none (run rvtharness reload-core)");
                return;
            }

            env.Out.WriteLine(
                $"Core: loaded  {ping.CoreAssembly}  stamp {ping.CoreStamp}  " +
                $"contract v{ping.CoreContractVersion}  alcLeaks {ping.CoreAlcLeaks}");

            if (ping.CoreStatus == null)
            {
                return;
            }

            foreach (var kvp in ping.CoreStatus)
            {
                env.Out.WriteLine($"  {kvp.Key}: {FormatStatusValue(kvp.Value)}");
            }
        }

        /// <summary>Scalars print bare; anything nested goes back through the codec so it stays readable.</summary>
        private static string FormatStatusValue(object? value)
        {
            switch (value)
            {
                case null:
                    return "null";
                case string s:
                    return s;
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

        private static string DescribeSession(DiscoveredSession session)
        {
            var stamp = session.Stamp;
            if (stamp == null)
            {
                return $"pid {session.Pid} (no session stamp)";
            }
            return $"pid {session.Pid}, Revit {stamp.RevitVersion}, shim {stamp.ShimVersion}, " +
                $"canConstructCommandData={stamp.CanConstructCommandData}, " +
                $"http={(stamp.HttpPort > 0 ? stamp.HttpPort.ToString(CultureInfo.InvariantCulture) : "none")}";
        }

        private static void WriteJson(
            CliEnvironment env, DiscoveryResult result, string? configPath, IReadOnlyList<string> configProblems, GateProbe probe)
        {
            var sessions = result.Candidates.Select(SessionToJson).ToList<object?>();
            Dictionary<string, object?>? selected = result.Session != null ? SessionToJson(result.Session) : null;

            if (selected != null)
            {
                if (probe.Ping != null)
                {
                    selected["gateOpen"] = probe.Ping.GateOpen;
                    selected["saveGuardActive"] = probe.Ping.SaveGuardActive;
                    selected["coreLoaded"] = probe.Ping.CoreLoaded;
                    selected["coreAssembly"] = probe.Ping.CoreAssembly;
                    selected["coreStamp"] = probe.Ping.CoreStamp;
                    selected["coreContractVersion"] = probe.Ping.CoreContractVersion;
                    selected["coreAlcLeaks"] = probe.Ping.CoreAlcLeaks;
                    selected["coreStatus"] = probe.Ping.CoreStatus;
                }
                else if (probe.Problem != null)
                {
                    selected["httpPingProblem"] = probe.Problem;
                }
            }

            var obj = new Dictionary<string, object?>
            {
                ["exitCode"] = (long)result.ExitCode,
                ["message"] = result.Message,
                ["sessions"] = sessions,
                ["selected"] = selected,
                ["configPath"] = configPath,
                ["configProblems"] = configProblems.Cast<object?>().ToList(),
            };

            env.Out.WriteLine(JsonCodec.Serialize(obj));
        }

        private static Dictionary<string, object?> SessionToJson(DiscoveredSession session)
        {
            return new Dictionary<string, object?>
            {
                ["pid"] = (long)session.Pid,
                ["revitVersion"] = session.Stamp?.RevitVersion,
                ["shimVersion"] = session.Stamp?.ShimVersion,
                ["shimHash"] = session.Stamp?.ShimHash,
                ["canConstructCommandData"] = session.Stamp?.CanConstructCommandData,
                ["httpPort"] = session.Stamp != null ? (object?)(long)session.Stamp.HttpPort : null,
            };
        }
    }
}
