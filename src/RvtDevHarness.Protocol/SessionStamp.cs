using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace RvtDevHarness.Protocol
{
    /// <summary>
    /// A shim's "I'm alive" marker, written to disk at OnStartup so the CLI can detect a
    /// running Revit + shim without a live pipe round trip.
    /// </summary>
    public class SessionStamp
    {
        public int Pid { get; set; }
        public string RevitVersion { get; set; } = string.Empty;
        public string ShimVersion { get; set; } = string.Empty;
        public string ShimHash { get; set; } = string.Empty;
        public long StartedUtcTicks { get; set; }
        public bool CanConstructCommandData { get; set; }

        /// <summary>The shim's loopback HTTP port, or 0 when the HTTP listener is disabled/unavailable.</summary>
        public int HttpPort { get; set; }

        /// <summary>Loopback port of the RvtDevHarness MCP server spawned by the ribbon "MCP Server" button;
        /// 0 when the server is not running. Written by the shim's launcher and read by the MCP stdio bridge,
        /// which is how it finds the session to dial.</summary>
        public int McpPort { get; set; }

        /// <summary>Test hook: overrides <see cref="SessionDir"/>'s base directory so tests never touch %LOCALAPPDATA%.</summary>
        internal static string? BaseDirOverride { get; set; }

        public static string SessionDir => BaseDirOverride ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "RvtDevHarness",
            "sessions");

        private static string PathFor(int pid) => Path.Combine(SessionDir, pid.ToString(CultureInfo.InvariantCulture) + ".json");

        public void Save()
        {
            Directory.CreateDirectory(SessionDir);
            var obj = new Dictionary<string, object?>
            {
                ["pid"] = (long)Pid,
                ["revitVersion"] = RevitVersion,
                ["shimVersion"] = ShimVersion,
                ["shimHash"] = ShimHash,
                ["startedUtcTicks"] = StartedUtcTicks,
                ["canConstructCommandData"] = CanConstructCommandData,
                ["httpPort"] = (long)HttpPort,
                ["mcpPort"] = (long)McpPort,
            };
            File.WriteAllText(PathFor(Pid), JsonCodec.Serialize(obj));
        }

        public static SessionStamp? TryLoad(int pid)
        {
            var path = PathFor(pid);
            if (!File.Exists(path))
            {
                return null;
            }

            try
            {
                return FromJson(File.ReadAllText(path));
            }
            catch (FormatException)
            {
                return null;
            }
        }

        public static IEnumerable<SessionStamp> ListAll()
        {
            var results = new List<SessionStamp>();
            if (!Directory.Exists(SessionDir))
            {
                return results;
            }

            foreach (var file in Directory.EnumerateFiles(SessionDir, "*.json"))
            {
                try
                {
                    results.Add(FromJson(File.ReadAllText(file)));
                }
                catch (FormatException)
                {
                    // Skip corrupt session files.
                }
            }
            return results;
        }

        public static void Delete(int pid)
        {
            var path = PathFor(pid);
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }

        private static SessionStamp FromJson(string json)
        {
            var raw = JsonCodec.Parse(json) as Dictionary<string, object?>
                ?? throw new FormatException("Expected a JSON object.");

            return new SessionStamp
            {
                Pid = PipeRequest.GetInt(raw, "pid", 0),
                RevitVersion = PipeRequest.GetString(raw, "revitVersion") ?? string.Empty,
                ShimVersion = PipeRequest.GetString(raw, "shimVersion") ?? string.Empty,
                ShimHash = PipeRequest.GetString(raw, "shimHash") ?? string.Empty,
                StartedUtcTicks = PipeRequest.GetLong(raw, "startedUtcTicks", 0),
                CanConstructCommandData = PipeRequest.GetBool(raw, "canConstructCommandData", false),
                HttpPort = PipeRequest.GetInt(raw, "httpPort", 0),
                McpPort = PipeRequest.GetInt(raw, "mcpPort", 0),
            };
        }
    }
}
