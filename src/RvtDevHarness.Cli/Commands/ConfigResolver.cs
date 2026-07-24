using System;
using System.Collections.Generic;
using System.IO;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Cli.Commands
{
    /// <summary>A hotreload.json command entry resolved to absolute paths, for the build/reload-run paths.</summary>
    internal sealed class ResolvedEntry
    {
        public string ConfigPath { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public CommandEntry Entry { get; set; } = new CommandEntry();
        public string ResolvedAssemblyPath { get; set; } = string.Empty;

        /// <summary>Absolute project path (entry.Project resolved against the config dir); null if the entry has none.</summary>
        public string? ResolvedProjectPath { get; set; }
    }

    /// <summary>
    /// Resolves a hotreload.json command entry from a name (or the config's <c>lastRun</c> default) to
    /// absolute assembly/project paths. Shared by <c>build</c> and <c>reload-run</c>, which both need the
    /// build inputs (project + configuration) the plain <c>run</c> path does not.
    /// </summary>
    internal static class ConfigResolver
    {
        /// <summary>
        /// Finds and loads hotreload.json, resolves command <paramref name="name"/> (or the config's
        /// <c>lastRun</c> default), computes the effective Revit version
        /// (<paramref name="flagVersion"/> &gt; <paramref name="session"/> &gt; config's <c>revitVersion</c>),
        /// and expands the entry's tokens against it — so <see cref="ResolvedEntry.Entry"/> carries the
        /// expanded Configuration and <see cref="ResolvedEntry.ResolvedAssemblyPath"/> the expanded, absolute
        /// path. Returns null after writing an error and setting <paramref name="exitCode"/> (exit 7 for a
        /// missing config, an unknown command, an unexpandable version, or a token that fails to resolve).
        /// </summary>
        public static ResolvedEntry? Resolve(
            string? name, string? flagVersion, DiscoveredSession? session, CliEnvironment env, out int exitCode)
        {
            exitCode = ExitCodes.Ok;

            var configPath = HotReloadConfig.FindConfig(env.WorkingDirectory);
            if (configPath == null)
            {
                env.Error.WriteLine("No hotreload.json found (searched from the current directory upward).");
                exitCode = ExitCodes.UsageOrConfig;
                return null;
            }

            HotReloadConfig config;
            try
            {
                config = HotReloadConfig.Load(configPath);
            }
            catch (Exception ex) when (ex is FormatException || ex is IOException)
            {
                env.Error.WriteLine($"Failed to load '{configPath}': {ex.Message}");
                exitCode = ExitCodes.UsageOrConfig;
                return null;
            }

            var effectiveName = name ?? config.LastRun;
            if (string.IsNullOrEmpty(effectiveName))
            {
                env.Error.WriteLine("No command name given and no 'lastRun' default in hotreload.json.");
                exitCode = ExitCodes.UsageOrConfig;
                return null;
            }

            if (!config.Commands.TryGetValue(effectiveName!, out var entry))
            {
                var available = config.Commands.Count == 0 ? "(none)" : string.Join(", ", config.Commands.Keys);
                env.Error.WriteLine($"Command '{effectiveName}' not found in '{configPath}'. Available: {available}.");
                exitCode = ExitCodes.UsageOrConfig;
                return null;
            }

            var effectiveVersion = RunPlumbing.EffectiveVersion(flagVersion, session?.Stamp?.RevitVersion, config.RevitVersion);

            // The effective version must be a supported Revit year we can map to a TFM, else {tfm}/{rv} cannot expand.
            try
            {
                RevitVersionMap.TfmFor(effectiveVersion);
            }
            catch (ArgumentException)
            {
                env.Error.WriteLine(
                    $"Cannot resolve command '{effectiveName}': Revit version '{effectiveVersion}' is not a supported " +
                    $"Revit year ({RevitVersionMap.MinSupportedYear}-{RevitVersionMap.MaxSupportedYear}) — set " +
                    "'revitVersion' in hotreload.json, or pass --revit-version <YYYY>.");
                exitCode = ExitCodes.UsageOrConfig;
                return null;
            }

            var expanded = HotReloadConfig.ExpandEntry(entry, effectiveVersion);

            var unresolved = new List<string>();
            unresolved.AddRange(RevitVersionMap.FindUnresolvedTokens(expanded.Configuration ?? string.Empty));
            unresolved.AddRange(RevitVersionMap.FindUnresolvedTokens(expanded.AssemblyPath));
            if (unresolved.Count > 0)
            {
                env.Error.WriteLine(
                    $"Command '{effectiveName}' has unresolved token(s) for Revit {effectiveVersion}: " +
                    $"{string.Join(", ", unresolved)}.");
                exitCode = ExitCodes.UsageOrConfig;
                return null;
            }

            return new ResolvedEntry
            {
                ConfigPath = configPath,
                Name = effectiveName!,
                Entry = expanded,
                ResolvedAssemblyPath = HotReloadConfig.ResolvePath(configPath, expanded.AssemblyPath),
                ResolvedProjectPath = string.IsNullOrEmpty(expanded.Project)
                    ? null
                    : HotReloadConfig.ResolvePath(configPath, expanded.Project!),
            };
        }
    }
}
