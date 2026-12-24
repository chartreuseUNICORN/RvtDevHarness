using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// Where the MCP server executable lives, which port range it may use, and (optionally) the repo it
    /// should be pointed at. Read once at shim startup from
    /// <c>%LOCALAPPDATA%\RvtDevHarness\mcp.json</c>; every key is optional and a missing/garbled file
    /// simply leaves the defaults in place.
    ///
    /// SECURITY: this file names an executable the shim will later spawn, so it is a trust input in the
    /// same family as <c>last-core.json</c> — but a much narrower one. Nothing here starts anything:
    /// a process is spawned ONLY when a human clicks the ribbon's "MCP Server" button (see
    /// <see cref="McpServerLauncher"/>) or, once per Revit start, when the human's startup.json sets
    /// <c>mcpAutoStart</c> (applied in <c>ShimApp</c> on ApplicationInitialized; design §24), there is no protocol op that reaches either this loader or the
    /// launcher, and the child gets no harness privileges — it talks to the shim over the same loopback
    /// listeners as the CLI, behind the same gate/guard rails. The loader still validates what it reads:
    /// a blank <c>exePath</c>, an out-of-range <c>port</c>, or a <c>repo</c> containing a quote character
    /// (which would let the value split the child's own command line) is refused and logged rather than
    /// used.
    ///
    /// Revit-free (link-compiled into the unit tests). Never throws.
    /// </summary>
    public sealed class McpLauncherConfig
    {
        /// <summary>Folder name under <c>%LOCALAPPDATA%</c> shared by every harness artefact.</summary>
        private const string RootFolderName = "RvtDevHarness";

        /// <summary>Name of the optional per-machine launcher config.</summary>
        public const string ConfigFileName = "mcp.json";

        /// <summary>Sub-folder <c>rvtharness install-mcp</c> deploys the server into.</summary>
        public const string McpFolderName = "mcp";

        /// <summary>File name of the MCP server executable.</summary>
        public const string McpExeFileName = "RvtDevHarness.Mcp.exe";

        /// <summary>First port the launcher will try; it probes 50 consecutive ports from here.</summary>
        public const int DefaultBasePort = 51200;

        /// <summary>Absolute path of the MCP server executable the ribbon button starts.</summary>
        public string ExePath { get; set; } = string.Empty;

        /// <summary>First loopback port to try for the child; <see cref="DefaultBasePort"/> unless overridden.</summary>
        public int BasePort { get; set; } = DefaultBasePort;

        /// <summary>Repo root handed to the child as <c>--repo</c>; null when the child should decide for itself.</summary>
        public string? Repo { get; set; }

        /// <summary>The <c>mcp.json</c> path this instance was loaded from (whether or not it existed).</summary>
        public string ConfigPath { get; set; } = string.Empty;

        /// <summary>
        /// Builds the defaults for <paramref name="localAppDataRoot"/> and overlays
        /// <c>&lt;localAppDataRoot&gt;\RvtDevHarness\mcp.json</c> when that file exists and parses. Any
        /// key that is absent, of the wrong JSON type, or out of range keeps its default and is logged.
        /// Never throws: a broken config must degrade to "use the defaults", never to a failed startup.
        /// </summary>
        public static McpLauncherConfig Load(string localAppDataRoot, Action<string, Exception?> log)
        {
            var root = localAppDataRoot ?? string.Empty;
            var config = new McpLauncherConfig
            {
                ExePath = Path.Combine(root, RootFolderName, McpFolderName, McpExeFileName),
                BasePort = DefaultBasePort,
                Repo = null,
                ConfigPath = Path.Combine(root, RootFolderName, ConfigFileName),
            };

            try
            {
                if (!File.Exists(config.ConfigPath))
                {
                    return config;
                }

                if (!(JsonCodec.Parse(File.ReadAllText(config.ConfigPath)) is Dictionary<string, object?> raw))
                {
                    SafeLog(log, "McpLauncherConfig: '" + config.ConfigPath + "' is not a JSON object; using defaults.", null);
                    return config;
                }

                ApplyExePath(config, raw, log);
                ApplyPort(config, raw, log);
                ApplyRepo(config, raw, log);
            }
            catch (Exception ex)
            {
                SafeLog(log, "McpLauncherConfig: could not read '" + config.ConfigPath + "'; using defaults.", ex);
                return new McpLauncherConfig
                {
                    ExePath = Path.Combine(root, RootFolderName, McpFolderName, McpExeFileName),
                    BasePort = DefaultBasePort,
                    Repo = null,
                    ConfigPath = Path.Combine(root, RootFolderName, ConfigFileName),
                };
            }

            return config;
        }

        private static void ApplyExePath(McpLauncherConfig config, Dictionary<string, object?> raw, Action<string, Exception?> log)
        {
            if (!raw.TryGetValue("exePath", out var value))
            {
                return;
            }

            if (!(value is string text) || string.IsNullOrWhiteSpace(text))
            {
                SafeLog(log, "McpLauncherConfig: 'exePath' in '" + config.ConfigPath + "' is not a non-empty string; keeping the default.", null);
                return;
            }

            config.ExePath = text.Trim();
        }

        private static void ApplyPort(McpLauncherConfig config, Dictionary<string, object?> raw, Action<string, Exception?> log)
        {
            if (!raw.TryGetValue("port", out var value))
            {
                return;
            }

            long port;
            switch (value)
            {
                case long l: port = l; break;
                case int i: port = i; break;
                case double d: port = (long)d; break;
                default:
                    SafeLog(log, "McpLauncherConfig: 'port' in '" + config.ConfigPath + "' is not a number; keeping " +
                        DefaultBasePort.ToString(CultureInfo.InvariantCulture) + ".", null);
                    return;
            }

            // The launcher probes 50 consecutive ports from the base, so the base must leave room below
            // 65535 as well as being a legal port in the first place.
            if (port < 1024 || port > 65535 - McpServerLauncher.PortProbeSpan)
            {
                SafeLog(log, "McpLauncherConfig: 'port' " + port.ToString(CultureInfo.InvariantCulture) + " in '" +
                    config.ConfigPath + "' is out of range; keeping " + DefaultBasePort.ToString(CultureInfo.InvariantCulture) + ".", null);
                return;
            }

            config.BasePort = (int)port;
        }

        private static void ApplyRepo(McpLauncherConfig config, Dictionary<string, object?> raw, Action<string, Exception?> log)
        {
            if (!raw.TryGetValue("repo", out var value))
            {
                return;
            }

            if (value == null)
            {
                return;
            }

            if (!(value is string text) || string.IsNullOrWhiteSpace(text))
            {
                SafeLog(log, "McpLauncherConfig: 'repo' in '" + config.ConfigPath + "' is not a non-empty string; ignoring it.", null);
                return;
            }

            // The repo is quoted into the child's command line. A value carrying a double quote could
            // close that quote and append arguments of its own, so it is refused rather than escaped -
            // no legal Windows path contains one.
            if (text.IndexOf('"') >= 0)
            {
                SafeLog(log, "McpLauncherConfig: 'repo' in '" + config.ConfigPath + "' contains a quote character; ignoring it.", null);
                return;
            }

            config.Repo = text.Trim();
        }

        private static void SafeLog(Action<string, Exception?> log, string message, Exception? ex)
        {
            try
            {
                log?.Invoke(message, ex);
            }
            catch
            {
                // Reading a config must never fail because logging failed.
            }
        }
    }
}
