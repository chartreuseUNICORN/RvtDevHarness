using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ModelContextProtocol.Server;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Mcp
{
    /// <summary>
    /// Where the resource handlers look on disk. Injected so tests can point them at a temp directory
    /// instead of the real repo and %LOCALAPPDATA%.
    /// </summary>
    public sealed class ResourcePaths
    {
        public string DefaultRepo { get; }
        public string LocalAppDataRoot { get; }

        public ResourcePaths(string defaultRepo, string localAppDataRoot)
        {
            DefaultRepo = defaultRepo;
            LocalAppDataRoot = localAppDataRoot;
        }

        public static ResourcePaths CreateDefault(string? repo)
        {
            return new ResourcePaths(
                repo ?? Environment.CurrentDirectory,
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        }

        public string SkillPath => Path.Combine(DefaultRepo, ".claude", "skills", "rvtharness", "SKILL.md");

        public string ShimLogPath => Path.Combine(LocalAppDataRoot, "RvtDevHarness", "logs", "shim.clef");
    }

    /// <summary>
    /// Read-only context an MCP client can pull without spending a tool call: the harness operating
    /// instructions, the repo's harness configuration, and the shim's log tail.
    /// </summary>
    [McpServerResourceType]
    public sealed class HarnessResources
    {
        private const int LogTailLines = 200;

        [McpServerResource(
            UriTemplate = "rvtharness://skill",
            Name = "rvtharness-skill",
            MimeType = "text/markdown")]
        [System.ComponentModel.Description("The rvtharness operating guide: the build/hot-reload/query/eval loop and the human-gated safety rails.")]
        public static string Skill(ResourcePaths paths)
        {
            return ReadTextOrExplain(paths.SkillPath, "the rvtharness skill guide");
        }

        [McpServerResource(
            UriTemplate = "rvtharness://hotreload.json",
            Name = "rvtharness-config",
            MimeType = "application/json")]
        [System.ComponentModel.Description("The repo's hotreload.json - which commands the harness can build and run.")]
        public static string Config(ResourcePaths paths)
        {
            string? path;
            try
            {
                path = HotReloadConfig.FindConfig(paths.DefaultRepo);
            }
            catch (Exception ex)
            {
                return $"Could not search for hotreload.json under '{paths.DefaultRepo}': {ex.Message}";
            }

            if (path == null)
            {
                return $"No hotreload.json found searching upward from '{paths.DefaultRepo}'.";
            }

            return ReadTextOrExplain(path, "hotreload.json");
        }

        [McpServerResource(
            UriTemplate = "rvtharness://logs/shim",
            Name = "rvtharness-shim-log",
            MimeType = "text/plain")]
        [System.ComponentModel.Description("The last 200 lines of the harness shim's CLEF log inside the live Revit session.")]
        public static string ShimLog(ResourcePaths paths)
        {
            var path = paths.ShimLogPath;
            if (!File.Exists(path))
            {
                return $"No shim log at '{path}' (the shim writes it once it has loaded inside Revit).";
            }

            try
            {
                var lines = ReadAllLinesShared(path);
                var tail = lines.Count <= LogTailLines ? lines : lines.Skip(lines.Count - LogTailLines).ToList();
                return string.Join(Environment.NewLine, tail);
            }
            catch (Exception ex)
            {
                return $"Could not read '{path}': {ex.Message}";
            }
        }

        private static string ReadTextOrExplain(string path, string what)
        {
            if (!File.Exists(path))
            {
                return $"No {what} at '{path}'.";
            }

            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                return reader.ReadToEnd();
            }
            catch (Exception ex)
            {
                return $"Could not read '{path}': {ex.Message}";
            }
        }

        /// <summary>Reads a file the shim may still have open for appending.</summary>
        private static List<string> ReadAllLinesShared(string path)
        {
            var lines = new List<string>();
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                lines.Add(line);
            }
            return lines;
        }
    }
}
