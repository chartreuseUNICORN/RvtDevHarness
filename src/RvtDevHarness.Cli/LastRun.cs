using System;
using System.Collections.Generic;
using System.IO;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Cli
{
    /// <summary>
    /// Machine-level record of the last successful <c>rvtharness run</c>, written on every success so a
    /// name-less <c>run</c> can re-run it, and so the shim's "Re-run last" ribbon button can too
    /// (design doc §4).
    /// </summary>
    public sealed class LastRun
    {
        public string Name { get; set; } = string.Empty;
        public string AssemblyPath { get; set; } = string.Empty;
        public string FullClassName { get; set; } = string.Empty;
        public long TimeoutMs { get; set; } = 120000;

        /// <summary>Test hook: overrides the base directory so tests never touch %LOCALAPPDATA%.</summary>
        internal static string? BaseDirOverride { get; set; }

        private static string BaseDir => BaseDirOverride ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "RvtDevHarness");

        /// <summary>Absolute path of the last-run.json record. Internal so <c>logs --since-run</c> can read its LastWriteTimeUtc as a marker.</summary>
        internal static string FilePath => Path.Combine(BaseDir, "last-run.json");

        public void Save()
        {
            Directory.CreateDirectory(BaseDir);
            var obj = new Dictionary<string, object?>
            {
                ["name"] = Name,
                ["assemblyPath"] = AssemblyPath,
                ["fullClassName"] = FullClassName,
                ["timeoutMs"] = TimeoutMs,
            };
            File.WriteAllText(FilePath, JsonCodec.Serialize(obj));
        }

        /// <summary>Loads the last-run record; null if missing, corrupt, or unreadable.</summary>
        public static LastRun? TryLoad()
        {
            if (!File.Exists(FilePath))
            {
                return null;
            }

            try
            {
                var raw = JsonCodec.Parse(File.ReadAllText(FilePath)) as Dictionary<string, object?>;
                if (raw == null)
                {
                    return null;
                }

                return new LastRun
                {
                    Name = GetString(raw, "name") ?? string.Empty,
                    AssemblyPath = GetString(raw, "assemblyPath") ?? string.Empty,
                    FullClassName = GetString(raw, "fullClassName") ?? string.Empty,
                    TimeoutMs = GetLong(raw, "timeoutMs", 120000),
                };
            }
            catch (Exception ex) when (ex is FormatException || ex is IOException)
            {
                return null;
            }
        }

        private static string? GetString(Dictionary<string, object?> raw, string key)
        {
            return raw.TryGetValue(key, out var value) ? value as string : null;
        }

        private static long GetLong(Dictionary<string, object?> raw, string key, long defaultValue)
        {
            if (raw.TryGetValue(key, out var value))
            {
                switch (value)
                {
                    case long l: return l;
                    case double d: return (long)d;
                }
            }
            return defaultValue;
        }
    }
}
