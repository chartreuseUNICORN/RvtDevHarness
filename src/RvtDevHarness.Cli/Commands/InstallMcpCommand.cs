using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Cli.Commands
{
    /// <summary>
    /// <c>rvtharness install-mcp [--source DIR] [--repo DIR] [--port N] [--print-config]
    /// [--write-desktop-config] [--write-mcp-json [PATH]] [--config-only]</c> — deploys the built
    /// <c>RvtDevHarness.Mcp</c> server to <c>%LOCALAPPDATA%\RvtDevHarness\mcp\</c> (exactly where the
    /// shim's <c>McpLauncherConfig</c> looks for it), optionally merges <c>port</c>/<c>repo</c> into
    /// <c>%LOCALAPPDATA%\RvtDevHarness\mcp.json</c>, and prints — or merges into the client config files —
    /// the three snippets a Claude Code / Claude Desktop user needs.
    ///
    /// Unlike <c>install-shim</c> this never cares whether Revit is running: nothing here is loaded into
    /// the Revit process. The one blocking condition is a live <c>RvtDevHarness.Mcp</c> process, which
    /// would hold the exe open — the human turns the ribbon's "MCP Server" button off first, and closes
    /// any Claude Code / Claude Desktop session using the bridge (its <c>stdio --repo</c> child is also
    /// an <c>RvtDevHarness.Mcp</c> process). <c>--config-only</c> sidesteps that entirely: it skips source
    /// discovery, the running-process check and the deploy/runtimes copy, and just requires the exe to
    /// already be deployed — for writing client configs while the bridge is open.
    /// </summary>
    public sealed class InstallMcpCommand : ICommand
    {
        /// <summary>Folder under <c>%LOCALAPPDATA%</c> shared by every harness artefact.</summary>
        public const string RootFolderName = "RvtDevHarness";

        /// <summary>Sub-folder the server is deployed into. Mirrors <c>McpLauncherConfig.McpFolderName</c>.</summary>
        public const string McpFolderName = "mcp";

        /// <summary>The server executable's file name. Mirrors <c>McpLauncherConfig.McpExeFileName</c>.</summary>
        public const string McpExeFileName = "RvtDevHarness.Mcp.exe";

        /// <summary>The launcher config file name. Mirrors <c>McpLauncherConfig.ConfigFileName</c>.</summary>
        public const string LauncherConfigFileName = "mcp.json";

        /// <summary>The process name (no extension) that must not be running during a deploy.</summary>
        public const string McpProcessName = "RvtDevHarness.Mcp";

        /// <summary>Lowest port <c>--port</c> accepts.</summary>
        public const int MinPort = 1024;

        /// <summary>Highest port <c>--port</c> accepts: the launcher probes 50 ports up from the base.</summary>
        public const int MaxPort = 65485;

        private const string BuildHint =
            "dotnet build src\\RvtDevHarness.Mcp\\RvtDevHarness.Mcp.csproj -c Debug";

        public string Name => "install-mcp";

        public int Run(string[] args, CliEnvironment env)
        {
            // --write-mcp-json takes an OPTIONAL path, which the shared flag/value parser cannot express;
            // peel it off first and hand the remainder to ArgParsing unchanged.
            if (!TryPeelWriteMcpJson(args, out var rest, out var writeMcpJson, out var mcpJsonPathArg, out var peelError))
            {
                env.Error.WriteLine(peelError);
                return ExitCodes.UsageOrConfig;
            }

            var valueOptions = new[] { "--source", "--repo", "--port" };
            var flagOptions = new[] { "--print-config", "--write-desktop-config", "--config-only" };
            if (!ArgParsing.TryParse(rest, valueOptions, flagOptions, out var values, out var flags, out var error))
            {
                env.Error.WriteLine(error);
                return ExitCodes.UsageOrConfig;
            }

            values.TryGetValue("--source", out var sourceArg);
            values.TryGetValue("--repo", out var repoArg);

            int? port = null;
            if (values.TryGetValue("--port", out var portText))
            {
                if (!ArgParsing.TryParseInt(portText, out var parsed) || parsed < MinPort || parsed > MaxPort)
                {
                    env.Error.WriteLine($"--port must be an integer between {MinPort} and {MaxPort}; got '{portText}'.");
                    return ExitCodes.UsageOrConfig;
                }
                port = parsed;
            }

            var configOnly = flags.Contains("--config-only");
            var writeDesktop = flags.Contains("--write-desktop-config");
            var printConfig = flags.Contains("--print-config") || writeDesktop || writeMcpJson || configOnly;

            var repoRoot = DeployHelpers.FindRepoRoot(env.WorkingDirectory);

            string exePath;

            if (configOnly)
            {
                // --config-only skips source discovery, the running-process check and the deploy entirely:
                // it only needs an exe that is already sitting where a previous (non-config-only) install
                // put it, so it works even while the bridge (an RvtDevHarness.Mcp process) holds it open.
                exePath = DeployedExePath(env.LocalAppDataRoot);
                if (!File.Exists(exePath))
                {
                    env.Error.WriteLine(
                        "MCP server is not deployed yet; run `rvtharness install-mcp` (without --config-only) first.");
                    return ExitCodes.Failure;
                }

                env.Out.WriteLine($"Config only: using deployed '{exePath}'.");
            }
            else
            {
                // 1. Resolve the source directory.
                var sourceDir = ResolveSourceDir(sourceArg, repoRoot, out var sourceError);
                if (sourceDir == null)
                {
                    env.Error.WriteLine(sourceError);
                    return ExitCodes.Failure;
                }

                // 2. Refuse while the server itself is running — its exe would be locked. Revit may keep
                //    running: the MCP server is an out-of-process child, nothing here is loaded into Revit.
                //    The Claude Code / Claude Desktop bridge is ALSO an RvtDevHarness.Mcp process (it is
                //    launched as `RvtDevHarness.Mcp.exe stdio --repo ...`), so this fires whenever either
                //    is open.
                var mcpPids = env.ProcessFinder.GetPidsByName(McpProcessName);
                if (mcpPids.Count > 0)
                {
                    env.Error.WriteLine(
                        $"{McpProcessName} is running (pids: {string.Join(", ", mcpPids)}). Turn the ribbon " +
                        "'MCP Server' button OFF in Revit and close any Claude Code / Claude Desktop session " +
                        "using the rvtharness bridge, then retry — or use --config-only to write client " +
                        "configs without redeploying.");
                    return ExitCodes.Failure;
                }

                // 3. Deploy.
                var targetDir = McpDeployDir(env.LocalAppDataRoot);
                exePath = Path.Combine(targetDir, McpExeFileName);
                int copied;
                int nativeCopied;
                try
                {
                    copied = DeployHelpers.DeployFiles(sourceDir, targetDir, DeployHelpers.McpPatterns);
                    nativeCopied = DeployHelpers.CopyDirectoryRecursive(
                        Path.Combine(sourceDir, "runtimes"), Path.Combine(targetDir, "runtimes"));
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    env.Error.WriteLine($"Could not deploy the MCP server to '{targetDir}': {ex.Message}");
                    return ExitCodes.Failure;
                }

                env.Out.WriteLine($"Deployed {copied + nativeCopied} file(s) from '{sourceDir}' to '{targetDir}'.");
                if (nativeCopied > 0)
                {
                    env.Out.WriteLine($"  (including {nativeCopied} native asset(s) under 'runtimes\\')");
                }
            }

            // 4. The repo the snippets — and the launcher config — point at.
            var repo = ResolveRepo(repoArg, repoRoot, env);

            // 5. Launcher config: only written when the human actually supplied something to store.
            if (port.HasValue || repoArg != null)
            {
                var configPath = LauncherConfigPath(env.LocalAppDataRoot);
                if (!TryMergeLauncherConfig(configPath, port, repoArg == null ? null : repo, env))
                {
                    return ExitCodes.Failure;
                }
                env.Out.WriteLine($"Updated launcher config '{configPath}'.");
            }

            // 6. Client config snippets.
            if (printConfig)
            {
                PrintSnippets(env, exePath, repo);
            }

            if (writeMcpJson)
            {
                var path = ResolveMcpJsonPath(mcpJsonPathArg, repo, env);
                // The project file is checked in and shared, so it carries the portable command AND the
                // portable repo token — never this machine's absolute path.
                if (!TryMergeClientConfig(path, McpConfigSnippets.PortableExePath, McpConfigSnippets.PortableRepo,
                        includeType: true, env, "Claude Code project config"))
                {
                    return ExitCodes.Failure;
                }
            }

            if (writeDesktop)
            {
                var path = Path.Combine(env.AppDataRoot, "Claude", "claude_desktop_config.json");
                if (!TryMergeClientConfig(path, exePath, repo, includeType: false, env, "Claude Desktop config"))
                {
                    return ExitCodes.Failure;
                }
            }

            return ExitCodes.Ok;
        }

        /// <summary>The directory the server is deployed into, for a given <c>%LOCALAPPDATA%</c> root.</summary>
        public static string McpDeployDir(string localAppDataRoot) =>
            Path.Combine(localAppDataRoot, RootFolderName, McpFolderName);

        /// <summary>The deployed exe path the shim's launcher defaults to.</summary>
        public static string DeployedExePath(string localAppDataRoot) =>
            Path.Combine(McpDeployDir(localAppDataRoot), McpExeFileName);

        /// <summary>The <c>mcp.json</c> launcher config path, for a given <c>%LOCALAPPDATA%</c> root.</summary>
        public static string LauncherConfigPath(string localAppDataRoot) =>
            Path.Combine(localAppDataRoot, RootFolderName, LauncherConfigFileName);

        // ---- source resolution -----------------------------------------------------------------

        /// <summary>
        /// <c>--source</c> verbatim when given; otherwise the newest
        /// <c>&lt;repoRoot&gt;\src\RvtDevHarness.Mcp\bin\*\net8.0\</c> directory that actually contains
        /// <see cref="McpExeFileName"/> (newest by the exe's last-write time, so a fresh Release build wins
        /// over a stale Debug one). Internal for testing.
        /// </summary>
        internal static string? ResolveSourceDir(string? sourceArg, string? repoRoot, out string error)
        {
            error = string.Empty;

            if (!string.IsNullOrWhiteSpace(sourceArg))
            {
                if (!Directory.Exists(sourceArg))
                {
                    error = $"--source directory '{sourceArg}' does not exist.";
                    return null;
                }
                if (!File.Exists(Path.Combine(sourceArg!, McpExeFileName)))
                {
                    error = $"No {McpExeFileName} in --source directory '{sourceArg}'. Build it first: {BuildHint}";
                    return null;
                }
                return sourceArg;
            }

            if (repoRoot == null)
            {
                error = $"Could not locate the repo root (no {DeployHelpers.SolutionFileName} found walking up " +
                    $"from the working directory). Pass --source <dir> pointing at the MCP server's bin output.";
                return null;
            }

            var binRoot = Path.Combine(repoRoot, "src", "RvtDevHarness.Mcp", "bin");
            var expected = Path.Combine(binRoot, "<Configuration>", "net8.0");
            if (!Directory.Exists(binRoot))
            {
                error = $"No {McpExeFileName} found under '{expected}'. Build it first: {BuildHint}";
                return null;
            }

            var survivor = Directory
                .EnumerateDirectories(binRoot)
                .Select(configDir => Path.Combine(configDir, "net8.0"))
                .Where(Directory.Exists)
                .Select(dir => new FileInfo(Path.Combine(dir, McpExeFileName)))
                .Where(f => f.Exists)
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .FirstOrDefault();

            if (survivor == null)
            {
                error = $"No {McpExeFileName} found under '{expected}'. Build it first: {BuildHint}";
                return null;
            }

            return survivor.DirectoryName;
        }

        /// <summary>
        /// The repo handed to the child as <c>--repo</c>: <c>--repo</c> made absolute against the working
        /// directory when given, else the repo root found from the working directory, else the working
        /// directory itself.
        /// </summary>
        private static string ResolveRepo(string? repoArg, string? repoRoot, CliEnvironment env)
        {
            if (!string.IsNullOrWhiteSpace(repoArg))
            {
                try
                {
                    return Path.GetFullPath(
                        Path.IsPathRooted(repoArg) ? repoArg! : Path.Combine(env.WorkingDirectory, repoArg!));
                }
                catch (Exception ex) when (ex is ArgumentException || ex is IOException || ex is NotSupportedException)
                {
                    return repoArg!;
                }
            }

            return repoRoot ?? env.WorkingDirectory;
        }

        private static string ResolveMcpJsonPath(string? pathArg, string repo, CliEnvironment env)
        {
            if (string.IsNullOrWhiteSpace(pathArg))
            {
                return Path.Combine(repo, ".mcp.json");
            }
            return Path.IsPathRooted(pathArg) ? pathArg! : Path.Combine(env.WorkingDirectory, pathArg!);
        }

        // ---- argument pre-pass -----------------------------------------------------------------

        /// <summary>
        /// Removes <c>--write-mcp-json</c> (and its optional following non-option value) from
        /// <paramref name="args"/>. Internal for testing.
        /// </summary>
        internal static bool TryPeelWriteMcpJson(
            string[] args, out string[] rest, out bool present, out string? path, out string error)
        {
            var kept = new List<string>();
            present = false;
            path = null;
            error = string.Empty;

            for (var i = 0; i < args.Length; i++)
            {
                if (!string.Equals(args[i], "--write-mcp-json", StringComparison.Ordinal))
                {
                    kept.Add(args[i]);
                    continue;
                }

                if (present)
                {
                    rest = kept.ToArray();
                    error = "Option '--write-mcp-json' may only be given once.";
                    return false;
                }

                present = true;
                if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    path = args[++i];
                }
            }

            rest = kept.ToArray();
            return true;
        }

        // ---- output ----------------------------------------------------------------------------

        private static void PrintSnippets(CliEnvironment env, string exePath, string repo)
        {
            env.Out.WriteLine();
            env.Out.WriteLine("Claude Code - project .mcp.json entry:");
            env.Out.WriteLine(McpConfigSnippets.ProjectMcpJson());
            env.Out.WriteLine();
            env.Out.WriteLine("Claude Code - user-scope command:");
            env.Out.WriteLine(McpConfigSnippets.ClaudeCodeAddCommand(exePath, repo));
            env.Out.WriteLine();
            env.Out.WriteLine("Claude Desktop - %APPDATA%\\Claude\\claude_desktop_config.json mcpServers entry:");
            env.Out.WriteLine(McpConfigSnippets.DesktopConfigEntry(exePath, repo));
        }

        // ---- JSON merges -----------------------------------------------------------------------

        /// <summary>
        /// Merges <paramref name="port"/>/<paramref name="repo"/> into the launcher config, preserving every
        /// other key (notably a hand-set <c>exePath</c>). <c>exePath</c> is never written here: the deploy
        /// target is always the path the shim already defaults to.
        /// </summary>
        private static bool TryMergeLauncherConfig(string configPath, int? port, string? repo, CliEnvironment env)
        {
            if (!TryReadObject(configPath, env, out var root))
            {
                return false;
            }

            if (port.HasValue)
            {
                root["port"] = (long)port.Value;
            }
            if (repo != null)
            {
                root["repo"] = repo;
            }

            return TryWriteJson(configPath, root, env, backup: false, out _);
        }

        /// <summary>
        /// Merges a <c>mcpServers.rvtharness</c> stdio entry into the client config at
        /// <paramref name="path"/>: every other key and every other server survives, the existing file is
        /// backed up first, and a missing file is created with just this entry.
        /// </summary>
        private static bool TryMergeClientConfig(
            string path, string exePath, string repo, bool includeType, CliEnvironment env, string label)
        {
            if (!TryReadObject(path, env, out var root))
            {
                return false;
            }

            if (!(root.TryGetValue("mcpServers", out var existing) && existing is Dictionary<string, object?> servers))
            {
                servers = new Dictionary<string, object?>(StringComparer.Ordinal);
                root["mcpServers"] = servers;
            }

            servers[McpConfigSnippets.ServerKey] = McpConfigSnippets.ServerEntry(exePath, repo, includeType);

            if (!TryWriteJson(path, root, env, backup: true, out var backupPath))
            {
                return false;
            }

            env.Out.WriteLine($"Wrote {label} '{path}' (mcpServers.{McpConfigSnippets.ServerKey}).");
            if (backupPath != null)
            {
                env.Out.WriteLine($"  Backup: {backupPath}");
            }
            return true;
        }

        /// <summary>
        /// Parses the JSON object at <paramref name="path"/>, or hands back an empty one when the file does
        /// not exist. A file that exists but is unreadable or is not a JSON object is a hard failure: a
        /// merge that silently discarded someone's config would be much worse than a refusal.
        /// </summary>
        private static bool TryReadObject(string path, CliEnvironment env, out Dictionary<string, object?> root)
        {
            root = new Dictionary<string, object?>(StringComparer.Ordinal);

            if (!File.Exists(path))
            {
                return true;
            }

            string text;
            try
            {
                text = File.ReadAllText(path);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                env.Error.WriteLine($"Could not read '{path}': {ex.Message}");
                return false;
            }

            if (string.IsNullOrWhiteSpace(text))
            {
                return true;
            }

            try
            {
                if (!(JsonCodec.Parse(text) is Dictionary<string, object?> parsed))
                {
                    env.Error.WriteLine($"'{path}' is not a JSON object; refusing to overwrite it.");
                    return false;
                }
                root = parsed;
                return true;
            }
            catch (FormatException ex)
            {
                env.Error.WriteLine($"'{path}' is not valid JSON ({ex.Message}); refusing to overwrite it.");
                return false;
            }
        }

        private static bool TryWriteJson(
            string path, Dictionary<string, object?> root, CliEnvironment env, bool backup, out string? backupPath)
        {
            backupPath = null;
            try
            {
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir!);
                }

                if (backup && File.Exists(path))
                {
                    backupPath = path + ".bak-" + DateTime.UtcNow.ToString("yyyyMMddTHHmmssZ");
                    File.Copy(path, backupPath, overwrite: true);
                }

                File.WriteAllText(path, McpConfigSnippets.Pretty(root) + Environment.NewLine);
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                env.Error.WriteLine($"Could not write '{path}': {ex.Message}");
                return false;
            }
        }
    }
}
