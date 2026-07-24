using System;
using System.Collections.Generic;
using System.IO;

namespace RvtDevHarness.Protocol
{
    /// <summary>
    /// Freshness canary support: a build stamps a GUID/ticks into the impl assembly's metadata
    /// and a sidecar file, so a stale (non-hot-reloaded) load can be detected explicitly instead
    /// of producing phantom results. Sidecar convention: next to "Foo.dll" sits "Foo.stamp.json"
    /// containing {"stamp":"&lt;value&gt;"}.
    /// </summary>
    public static class BuildStamp
    {
        /// <summary>Assembly-level metadata key ([assembly: AssemblyMetadata(MetadataKey, "...")]) carrying the stamp.</summary>
        public const string MetadataKey = "RvtHarness.BuildStamp";

        /// <summary>Reads the sidecar stamp file next to an assembly; null if missing or corrupt.</summary>
        public static string? TryReadSidecar(string assemblyPath)
        {
            var dir = Path.GetDirectoryName(assemblyPath);
            var nameWithoutExt = Path.GetFileNameWithoutExtension(assemblyPath);
            var sidecarPath = Path.Combine(dir ?? string.Empty, nameWithoutExt + ".stamp.json");

            if (!File.Exists(sidecarPath))
            {
                return null;
            }

            try
            {
                var raw = JsonCodec.Parse(File.ReadAllText(sidecarPath)) as Dictionary<string, object?>;
                return raw != null ? PipeRequest.GetString(raw, "stamp") : null;
            }
            catch (FormatException)
            {
                return null;
            }
        }

        /// <summary>True only if both stamps are non-null/non-empty and equal (ordinal).</summary>
        public static bool IsMatch(string? sidecarStamp, string? loadedStamp)
        {
            if (string.IsNullOrEmpty(sidecarStamp) || string.IsNullOrEmpty(loadedStamp))
            {
                return false;
            }
            return string.Equals(sidecarStamp, loadedStamp, StringComparison.Ordinal);
        }
    }
}
