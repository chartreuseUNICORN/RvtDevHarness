using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Cli.Commands
{
    /// <summary>
    /// <c>rvtharness skill show|install [--path P]</c> — lets an LLM push a revised Claude skill file
    /// (a Markdown file with YAML frontmatter) as one standalone request. <c>show</c> prints the target
    /// file's contents; <c>install &lt;sourceFile&gt;</c> validates the frontmatter, backs up the existing
    /// target (if any) alongside it as a timestamped <c>.bak-*</c> copy, and writes the new content.
    /// Target resolution: <c>--path</c> wins; otherwise it is
    /// <c>&lt;repo root containing hotreload.json&gt;\.claude\skills\rvtharness\SKILL.md</c>. Either way the
    /// resolved target must live under a <c>.claude\skills</c> folder.
    /// </summary>
    public sealed class SkillCommand : ICommand
    {
        private const string UsageLine = "Usage: rvtharness skill show|install <sourceFile> [--path P]";

        public string Name => "skill";

        public int Run(string[] args, CliEnvironment env)
        {
            if (args.Length == 0)
            {
                env.Error.WriteLine(UsageLine);
                return ExitCodes.UsageOrConfig;
            }

            var verb = args[0];
            var rest = args.Skip(1).ToArray();

            switch (verb)
            {
                case "show":
                    return RunShow(rest, env);
                case "install":
                    return RunInstall(rest, env);
                default:
                    env.Error.WriteLine(UsageLine);
                    return ExitCodes.UsageOrConfig;
            }
        }

        private int RunShow(string[] args, CliEnvironment env)
        {
            var valueOptions = new[] { "--path" };
            if (!ArgParsing.TryParse(args, valueOptions, Array.Empty<string>(), out var values, out _, out var error))
            {
                env.Error.WriteLine(error);
                return ExitCodes.UsageOrConfig;
            }

            if (!TryResolveTarget(values, env, out var target, out var resolveError))
            {
                env.Error.WriteLine(resolveError);
                return ExitCodes.UsageOrConfig;
            }

            if (!File.Exists(target))
            {
                env.Error.WriteLine($"Skill file not found at '{target}'.");
                return ExitCodes.UsageOrConfig;
            }

            var bytes = File.ReadAllBytes(target);
            env.Out.Write(DecodeWithoutBom(bytes));
            return ExitCodes.Ok;
        }

        private int RunInstall(string[] args, CliEnvironment env)
        {
            string? sourceFile = null;
            var rest = args;
            if (args.Length > 0 && !args[0].StartsWith("--", StringComparison.Ordinal))
            {
                sourceFile = args[0];
                rest = args.Skip(1).ToArray();
            }

            var valueOptions = new[] { "--path" };
            if (!ArgParsing.TryParse(rest, valueOptions, Array.Empty<string>(), out var values, out _, out var error))
            {
                env.Error.WriteLine(error);
                return ExitCodes.UsageOrConfig;
            }

            if (sourceFile == null)
            {
                env.Error.WriteLine(UsageLine);
                return ExitCodes.UsageOrConfig;
            }

            string resolvedSource;
            try
            {
                resolvedSource = Path.IsPathRooted(sourceFile)
                    ? sourceFile
                    : Path.GetFullPath(Path.Combine(env.WorkingDirectory, sourceFile));
            }
            catch (Exception ex) when (IsPathResolutionFailure(ex))
            {
                env.Error.WriteLine($"Could not resolve the source path '{sourceFile}': {ex.Message}");
                return ExitCodes.UsageOrConfig;
            }

            if (!File.Exists(resolvedSource))
            {
                env.Error.WriteLine($"Source file not found at '{resolvedSource}'.");
                return ExitCodes.UsageOrConfig;
            }

            var content = StripBom(File.ReadAllBytes(resolvedSource));

            if (!TryValidateFrontmatter(DecodeWithoutBom(content), out var validationError))
            {
                env.Error.WriteLine(validationError);
                return ExitCodes.UsageOrConfig;
            }

            if (!TryResolveTarget(values, env, out var target, out var resolveError))
            {
                env.Error.WriteLine(resolveError);
                return ExitCodes.UsageOrConfig;
            }

            var targetDir = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(targetDir))
            {
                Directory.CreateDirectory(targetDir!);
            }

            string? backupPath = null;
            if (File.Exists(target))
            {
                var stamp = DateTime.UtcNow.ToString("yyyyMMddTHHmmssZ");
                backupPath = target + ".bak-" + stamp;
                File.Copy(target, backupPath, overwrite: true);
            }

            File.WriteAllBytes(target, content);

            env.Out.WriteLine($"Installed skill to {target}");
            if (backupPath != null)
            {
                env.Out.WriteLine($"Backup: {backupPath}");
            }

            return ExitCodes.Ok;
        }

        /// <summary>
        /// Resolves the target skill file path: <c>--path</c> (absolute, or relative to
        /// <paramref name="env"/>'s working directory) if given, else
        /// <c>&lt;repo root&gt;\.claude\skills\rvtharness\SKILL.md</c> using the repo root that contains
        /// hotreload.json (found via <see cref="HotReloadConfig.FindConfig"/>). Refuses (returns false) if no
        /// hotreload.json can be found and no <c>--path</c> was given, if the resolved path is not under a
        /// <c>.claude\skills</c> folder, or if it names an existing directory.
        ///
        /// A path the platform cannot resolve at all (an embedded null, a device path the runtime
        /// rejects, an over-long path, an I/O failure while normalizing) is a refusal like any other —
        /// it must never escape as an unhandled exception, because <see cref="Program"/> would map that
        /// to exit 1 instead of the usage/config exit 7 this command reports for every other bad input.
        /// </summary>
        private static bool TryResolveTarget(
            Dictionary<string, string> values, CliEnvironment env, out string target, out string error)
        {
            target = string.Empty;
            error = string.Empty;

            string full;
            try
            {
                if (values.TryGetValue("--path", out var pathValue))
                {
                    full = Path.IsPathRooted(pathValue)
                        ? pathValue
                        : Path.GetFullPath(Path.Combine(env.WorkingDirectory, pathValue));
                }
                else
                {
                    var configPath = HotReloadConfig.FindConfig(env.WorkingDirectory);
                    if (configPath == null)
                    {
                        error = "No hotreload.json found; pass --path.";
                        return false;
                    }

                    var repoRoot = Path.GetDirectoryName(Path.GetFullPath(configPath)) ?? env.WorkingDirectory;
                    full = Path.Combine(repoRoot, ".claude", "skills", "rvtharness", "SKILL.md");
                }

                full = Path.GetFullPath(full);
            }
            catch (Exception ex) when (IsPathResolutionFailure(ex))
            {
                error = $"Could not resolve the skill target path: {ex.Message}";
                return false;
            }

            var normalized = full.Replace('/', '\\');
            if (normalized.IndexOf(@"\.claude\skills\", StringComparison.OrdinalIgnoreCase) < 0)
            {
                error = "target must be under a .claude\\skills folder";
                return false;
            }

            if (Directory.Exists(full))
            {
                error = $"Target '{full}' is a directory.";
                return false;
            }

            target = full;
            return true;
        }

        /// <summary>
        /// Validates YAML frontmatter: the first non-empty line must be exactly <c>---</c>; subsequent lines
        /// up to the next <c>---</c> line are the frontmatter and must contain non-empty <c>name:</c> and
        /// <c>description:</c> keys.
        /// </summary>
        private static bool TryValidateFrontmatter(string content, out string error)
        {
            return TryParseFrontmatter(content, out _, out _, out _, out error);
        }

        /// <summary>
        /// Parses YAML frontmatter: the first non-empty line must be exactly <c>---</c>; subsequent lines up to
        /// the next <c>---</c> line are the frontmatter and must contain non-empty <c>name:</c> and
        /// <c>description:</c> keys. On success <paramref name="body"/> is everything after the closing
        /// delimiter. Internal so the unit suite can run the real skill file through the same path
        /// <c>install</c> uses.
        /// </summary>
        internal static bool TryParseFrontmatter(
            string content, out string name, out string description, out string body, out string error)
        {
            name = string.Empty;
            description = string.Empty;
            body = string.Empty;
            error = string.Empty;
            var lines = content.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n');

            var i = 0;
            while (i < lines.Length && lines[i].Trim().Length == 0)
            {
                i++;
            }

            if (i >= lines.Length || lines[i].Trim() != "---")
            {
                error = "Invalid skill file: the first non-empty line must be exactly '---' (frontmatter start).";
                return false;
            }
            i++;

            var frontmatterLines = new List<string>();
            var foundClosing = false;
            for (; i < lines.Length; i++)
            {
                if (lines[i].Trim() == "---")
                {
                    foundClosing = true;
                    break;
                }
                frontmatterLines.Add(lines[i]);
            }

            if (!foundClosing)
            {
                error = "Invalid skill file: frontmatter is missing its closing '---' line.";
                return false;
            }

            string? parsedName = null;
            string? parsedDescription = null;
            foreach (var line in frontmatterLines)
            {
                var trimmed = line.TrimStart();
                if (trimmed.StartsWith("name:", StringComparison.Ordinal))
                {
                    parsedName = trimmed.Substring("name:".Length).Trim();
                }
                else if (trimmed.StartsWith("description:", StringComparison.Ordinal))
                {
                    parsedDescription = trimmed.Substring("description:".Length).Trim();
                }
            }

            if (string.IsNullOrEmpty(parsedName))
            {
                error = "Invalid skill file: frontmatter is missing a non-empty 'name:' key.";
                return false;
            }

            if (string.IsNullOrEmpty(parsedDescription))
            {
                error = "Invalid skill file: frontmatter is missing a non-empty 'description:' key.";
                return false;
            }

            body = string.Join("\n", lines.Skip(i + 1));
            name = parsedName;
            description = parsedDescription;
            return true;
        }

        /// <summary>
        /// The exception set <see cref="Path.GetFullPath(string)"/> / <see cref="Path.Combine(string,string)"/>
        /// raise for a path the platform will not resolve. <see cref="PathTooLongException"/> derives from
        /// <see cref="IOException"/> and is listed for documentation value only.
        /// </summary>
        private static bool IsPathResolutionFailure(Exception ex)
        {
            return ex is ArgumentException
                || ex is NotSupportedException
                || ex is PathTooLongException
                || ex is IOException;
        }

        /// <summary>Strips a leading UTF-8 BOM, if present, leaving the rest of the bytes untouched.</summary>
        private static byte[] StripBom(byte[] bytes)
        {
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            {
                return bytes.Skip(3).ToArray();
            }
            return bytes;
        }

        private static string DecodeWithoutBom(byte[] bytes)
        {
            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetString(StripBom(bytes));
        }
    }
}
