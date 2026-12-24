using System;
using System.Collections.Generic;
using System.Linq;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Cli.Commands
{
    /// <summary>
    /// <c>rvtharness sessions [--json]</c> - lists every running Revit with the id <c>--session</c> takes.
    /// Passive (see <see cref="SessionDirectory"/>); exit 0 whenever the listing worked, even when it is empty.
    /// </summary>
    public sealed class SessionsCommand : ICommand
    {
        public string Name => "sessions";

        public int Run(string[] args, CliEnvironment env)
        {
            if (!ArgParsing.TryParse(args, Array.Empty<string>(), new[] { "--json" }, out _, out var flags, out var error))
            {
                env.Error.WriteLine(error);
                env.Error.WriteLine("Usage: rvtharness sessions [--json]");
                return ExitCodes.UsageOrConfig;
            }

            var entries = SessionDirectory.For(env).List();

            if (flags.Contains("--json"))
            {
                env.Out.WriteLine(JsonCodec.Serialize(new Dictionary<string, object?>
                {
                    ["exitCode"] = (long)ExitCodes.Ok,
                    ["sessions"] = entries.Select(e => (object?)e.ToJson(hideTitleWhenMcpOff: false)).ToList(),
                }));
                return ExitCodes.Ok;
            }

            env.Out.WriteLine($"Running Revit sessions: {entries.Count}");
            foreach (var entry in entries)
            {
                env.Out.WriteLine("  " + entry.Describe(hideTitleWhenMcpOff: false));
            }
            if (entries.Count > 1)
            {
                env.Out.WriteLine("Pass --session <id> to choose one.");
            }
            return ExitCodes.Ok;
        }
    }
}
