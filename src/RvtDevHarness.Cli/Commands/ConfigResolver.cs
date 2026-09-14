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
    /// build inputs (project + configuration) the plain <c>run</c> path does not. <see cref="ResolveCore"/>
    /// does the same for the optional top-level <c>core</c> entry, which is deliberately NOT a command.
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

            var config = LoadConfig(env, out var configPath, out var loadExit);
            if (config == null)
            {
                exitCode = loadExit;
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

            return ExpandAndValidate(
                configPath!, config, effectiveName!, entry, isCore: false, flagVersion, session, env, out exitCode);
        }

        /// <summary>
        /// Resolves the config's optional top-level <c>core</c> entry — and ONLY that entry. It never falls
        /// back to <c>lastRun</c> or to any named command: the harness core is not a dev command, and
        /// silently reloading someone's impl as a core would be both wrong and dangerous.
        ///
        /// Returns a <see cref="ResolvedEntry"/> named <c>core</c> on success; null with
        /// <paramref name="exitCode"/> == <see cref="ExitCodes.Ok"/> when the config loads fine but has no
        /// <c>core</c> entry (the normal case — a consumer repo uses the installed default core, and the
        /// caller reports that); null with a non-zero <paramref name="exitCode"/> (after writing an error)
        /// when the config is missing/unloadable or the core entry's tokens cannot be expanded.
        /// </summary>
        public static ResolvedEntry? ResolveCore(
            string? flagVersion, DiscoveredSession? session, CliEnvironment env, out int exitCode)
        {
            exitCode = ExitCodes.Ok;

            var config = LoadConfig(env, out var configPath, out var loadExit);
            if (config == null)
            {
                exitCode = loadExit;
                return null;
            }

            if (config.Core == null)
            {
                return null;
            }

            return ExpandAndValidate(
                configPath!, config, "core", config.Core, isCore: true, flagVersion, session, env, out exitCode);
        }

        /// <summary>Finds and loads hotreload.json; null (error written, non-zero exit) when that fails.</summary>
        private static HotReloadConfig? LoadConfig(CliEnvironment env, out string? configPath, out int exitCode)
        {
            exitCode = ExitCodes.Ok;

            configPath = HotReloadConfig.FindConfig(env.WorkingDirectory);
            if (configPath == null)
            {
                env.Error.WriteLine("No hotreload.json found (searched from the current directory upward).");
                exitCode = ExitCodes.UsageOrConfig;
                return null;
            }

            try
            {
                return HotReloadConfig.Load(configPath);
            }
            catch (Exception ex) when (ex is FormatException || ex is IOException)
            {
                env.Error.WriteLine($"Failed to load '{configPath}': {ex.Message}");
                exitCode = ExitCodes.UsageOrConfig;
                return null;
            }
        }

        /// <summary>
        /// Computes the effective Revit version, expands <paramref name="entry"/>'s tokens against it, and
        /// resolves its assembly/project paths against the config directory.
        /// </summary>
        private static ResolvedEntry? ExpandAndValidate(
            string configPath,
            HotReloadConfig config,
            string effectiveName,
            CommandEntry entry,
            bool isCore,
            string? flagVersion,
            DiscoveredSession? session,
            CliEnvironment env,
            out int exitCode)
        {
            exitCode = ExitCodes.Ok;

            var described = isCore ? "the core entry" : $"command '{effectiveName}'";
            var prefix = isCore ? "Core entry" : $"Command '{effectiveName}'";

            var effectiveVersion = RunPlumbing.EffectiveVersion(flagVersion, session?.Stamp?.RevitVersion, config.RevitVersion);

            // The effective version must be a supported Revit year we can map to a TFM, else {tfm}/{rv} cannot expand.
            try
            {
                RevitVersionMap.TfmFor(effectiveVersion);
            }
            catch (ArgumentException)
            {
                env.Error.WriteLine(
                    $"Cannot resolve {described}: Revit version '{effectiveVersion}' is not a supported " +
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
                    $"{prefix} has unresolved token(s) for Revit {effectiveVersion}: " +
                    $"{string.Join(", ", unresolved)}.");
                exitCode = ExitCodes.UsageOrConfig;
                return null;
            }

            return new ResolvedEntry
            {
                ConfigPath = configPath,
                Name = effectiveName,
                Entry = expanded,
                ResolvedAssemblyPath = HotReloadConfig.ResolvePath(configPath, expanded.AssemblyPath),
                ResolvedProjectPath = string.IsNullOrEmpty(expanded.Project)
                    ? null
                    : HotReloadConfig.ResolvePath(configPath, expanded.Project!),
            };
        }
    }
}
