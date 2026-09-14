using System;
using System.Collections.Generic;
using System.IO;

namespace RvtDevHarness.Cli.Commands
{
    /// <summary>
    /// The file-deployment primitives shared by <see cref="InstallShimCommand"/> and
    /// <see cref="InstallMcpCommand"/>: locating the repo root and copying a build's runtime payload.
    /// Extracted so the two installers cannot drift apart on the copy rule.
    /// </summary>
    internal static class DeployHelpers
    {
        /// <summary>Marker file that identifies the repo root.</summary>
        public const string SolutionFileName = "RvtDevHarness.sln";

        /// <summary>
        /// Walks up from <paramref name="startDir"/> until a directory containing
        /// <see cref="SolutionFileName"/> is found; null when none is.
        /// </summary>
        public static string? FindRepoRoot(string startDir)
        {
            if (string.IsNullOrWhiteSpace(startDir))
            {
                return null;
            }

            DirectoryInfo? dir;
            try
            {
                dir = new DirectoryInfo(startDir);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is IOException || ex is NotSupportedException)
            {
                return null;
            }

            while (dir != null)
            {
                if (File.Exists(Path.Combine(dir.FullName, SolutionFileName)))
                {
                    return dir.FullName;
                }
                dir = dir.Parent;
            }
            return null;
        }

        /// <summary>
        /// The shim's payload: assemblies and symbols only. The shim is loaded into Revit's process by an
        /// add-in manifest — it has no executable of its own, so <c>*.exe</c> stays out of this set.
        /// </summary>
        public static readonly string[] ShimPatterns = { "*.dll", "*.pdb" };

        /// <summary>
        /// The MCP server's payload: the shim set plus the <c>*.exe</c> apphost the ribbon launcher spawns.
        /// </summary>
        public static readonly string[] McpPatterns = { "*.dll", "*.pdb", "*.exe" };

        /// <summary>
        /// Copies the runtime payload of <paramref name="sourceDir"/> into <paramref name="destDir"/>:
        /// every file matching <paramref name="patterns"/> (see <see cref="ShimPatterns"/> /
        /// <see cref="McpPatterns"/>), plus <c>*.json</c> (the <c>.deps.json</c> /
        /// <c>.runtimeconfig.json</c> an apphost needs) EXCEPT the freshness-canary <c>*.stamp.json</c>
        /// sidecars. Top level only — see <see cref="CopyDirectoryRecursive"/> for native <c>runtimes\</c>
        /// subtrees. Overwrites; does not delete extras. Returns the count copied.
        /// <para>
        /// The pattern set is a parameter rather than a shared constant so the two installers cannot
        /// silently widen each other's payload: the shim's deploy directory is read by Revit at startup and
        /// should carry nothing it does not need.
        /// </para>
        /// </summary>
        public static int DeployFiles(string sourceDir, string destDir, string[] patterns)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var pattern in patterns)
            {
                foreach (var file in Directory.EnumerateFiles(sourceDir, pattern))
                {
                    names.Add(Path.GetFileName(file));
                }
            }

            foreach (var json in Directory.EnumerateFiles(sourceDir, "*.json"))
            {
                var fileName = Path.GetFileName(json);
                if (fileName.EndsWith(".stamp.json", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                names.Add(fileName);
            }

            Directory.CreateDirectory(destDir);

            var count = 0;
            foreach (var name in names)
            {
                File.Copy(Path.Combine(sourceDir, name), Path.Combine(destDir, name), overwrite: true);
                count++;
            }
            return count;
        }

        /// <summary>
        /// Mirrors <paramref name="sourceDir"/> (all files, all depths) into <paramref name="destDir"/>,
        /// overwriting. Used for the net8 <c>runtimes\</c> subtree, whose native assets are not flat.
        /// Returns the number of files copied; 0 when the source does not exist.
        /// </summary>
        public static int CopyDirectoryRecursive(string sourceDir, string destDir)
        {
            if (!Directory.Exists(sourceDir))
            {
                return 0;
            }

            var count = 0;
            foreach (var file in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
            {
                var relative = file.Substring(sourceDir.Length).TrimStart(
                    Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                var target = Path.Combine(destDir, relative);
                var targetDir = Path.GetDirectoryName(target);
                if (!string.IsNullOrEmpty(targetDir))
                {
                    Directory.CreateDirectory(targetDir!);
                }
                File.Copy(file, target, overwrite: true);
                count++;
            }
            return count;
        }
    }
}
