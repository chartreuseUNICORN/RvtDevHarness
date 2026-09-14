using System;
using System.Collections.Generic;
using System.IO;

namespace RvtDevHarness.Protocol
{
    /// <summary>A single named dev command entry ("hello" -&gt; assembly/type to load and run).</summary>
    public class CommandEntry
    {
        public string AssemblyPath { get; set; } = string.Empty;
        public string FullClassName { get; set; } = string.Empty;
        public string? Project { get; set; }
        public string? Configuration { get; set; }
    }

    /// <summary>Log file locations referenced by hotreload.json.</summary>
    public class LogsConfig
    {
        public string? Clef { get; set; }
        public string? Marker { get; set; }
    }

    /// <summary>Model for a repo's hotreload.json shim configuration.</summary>
    public class HotReloadConfig
    {
        private const string FileName = "hotreload.json";

        public int Version { get; set; } = 1;
        public string RevitVersion { get; set; } = string.Empty;
        public Dictionary<string, CommandEntry> Commands { get; set; } = new Dictionary<string, CommandEntry>();
        public string? LastRun { get; set; }
        public string? TestRunner { get; set; }
        public LogsConfig? Logs { get; set; }

        /// <summary>
        /// Optional harness-core entry, read from a top-level "core" object. Shaped like a command entry
        /// (assemblyPath / project / configuration) but its fullClassName is optional and normally empty:
        /// the shim discovers the single IHarnessCore type in the assembly itself. Null when the repo has
        /// no core of its own and uses the installed default.
        /// </summary>
        public CommandEntry? Core { get; set; }

        public static HotReloadConfig Load(string path)
        {
            var json = File.ReadAllText(path);
            var raw = JsonCodec.Parse(json) as Dictionary<string, object?>
                ?? throw new FormatException("Expected a JSON object.");

            var config = new HotReloadConfig
            {
                Version = PipeRequest.GetInt(raw, "version", 1),
                RevitVersion = PipeRequest.GetString(raw, "revitVersion") ?? string.Empty,
                LastRun = PipeRequest.GetString(raw, "lastRun"),
                TestRunner = PipeRequest.GetString(raw, "testRunner"),
            };

            if (raw.TryGetValue("commands", out var commandsRaw) && commandsRaw is Dictionary<string, object?> commandsObj)
            {
                foreach (var kvp in commandsObj)
                {
                    if (kvp.Value is Dictionary<string, object?> entryRaw)
                    {
                        config.Commands[kvp.Key] = new CommandEntry
                        {
                            AssemblyPath = PipeRequest.GetString(entryRaw, "assemblyPath") ?? string.Empty,
                            FullClassName = PipeRequest.GetString(entryRaw, "fullClassName") ?? string.Empty,
                            Project = PipeRequest.GetString(entryRaw, "project"),
                            Configuration = PipeRequest.GetString(entryRaw, "configuration"),
                        };
                    }
                }
            }

            if (raw.TryGetValue("core", out var coreRaw) && coreRaw is Dictionary<string, object?> coreObj)
            {
                config.Core = new CommandEntry
                {
                    AssemblyPath = PipeRequest.GetString(coreObj, "assemblyPath") ?? string.Empty,
                    FullClassName = PipeRequest.GetString(coreObj, "fullClassName") ?? string.Empty,
                    Project = PipeRequest.GetString(coreObj, "project"),
                    Configuration = PipeRequest.GetString(coreObj, "configuration"),
                };
            }

            if (raw.TryGetValue("logs", out var logsRaw) && logsRaw is Dictionary<string, object?> logsObj)
            {
                config.Logs = new LogsConfig
                {
                    Clef = PipeRequest.GetString(logsObj, "clef"),
                    Marker = PipeRequest.GetString(logsObj, "marker"),
                };
            }

            return config;
        }

        public void Save(string path)
        {
            var obj = new Dictionary<string, object?>
            {
                ["version"] = (long)Version,
                ["revitVersion"] = RevitVersion,
            };

            var commandsObj = new Dictionary<string, object?>();
            foreach (var kvp in Commands)
            {
                commandsObj[kvp.Key] = new Dictionary<string, object?>
                {
                    ["assemblyPath"] = kvp.Value.AssemblyPath,
                    ["fullClassName"] = kvp.Value.FullClassName,
                    ["project"] = kvp.Value.Project,
                    ["configuration"] = kvp.Value.Configuration,
                };
            }
            obj["commands"] = commandsObj;

            if (Core != null)
            {
                obj["core"] = new Dictionary<string, object?>
                {
                    ["assemblyPath"] = Core.AssemblyPath,
                    ["fullClassName"] = Core.FullClassName,
                    ["project"] = Core.Project,
                    ["configuration"] = Core.Configuration,
                };
            }

            obj["lastRun"] = LastRun;
            obj["testRunner"] = TestRunner;

            if (Logs != null)
            {
                obj["logs"] = new Dictionary<string, object?>
                {
                    ["clef"] = Logs.Clef,
                    ["marker"] = Logs.Marker,
                };
            }

            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir!);
            }
            File.WriteAllText(path, JsonCodec.Serialize(obj));
        }

        /// <summary>Walks up from <paramref name="startDir"/> looking for hotreload.json; null if not found.</summary>
        public static string? FindConfig(string startDir)
        {
            var dir = new DirectoryInfo(startDir);
            while (dir != null)
            {
                var candidate = Path.Combine(dir.FullName, FileName);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
                dir = dir.Parent;
            }
            return null;
        }

        /// <summary>
        /// Returns a COPY of <paramref name="entry"/> with its tokens expanded for <paramref name="revitVersion"/>:
        /// Configuration is expanded first ({revitVersion}/{rv}/{tfm}), then AssemblyPath is expanded with the
        /// same tokens plus {configuration} bound to that already-expanded Configuration. The stored entry is
        /// never mutated. Project and FullClassName are copied verbatim (they carry no version tokens).
        /// </summary>
        public static CommandEntry ExpandEntry(CommandEntry entry, string revitVersion)
        {
            var expandedConfiguration = entry.Configuration == null
                ? null
                : RevitVersionMap.ExpandTokens(entry.Configuration, revitVersion);

            var expandedAssembly = RevitVersionMap.ExpandTokens(entry.AssemblyPath, revitVersion, expandedConfiguration);

            return new CommandEntry
            {
                AssemblyPath = expandedAssembly,
                FullClassName = entry.FullClassName,
                Project = entry.Project,
                Configuration = expandedConfiguration,
            };
        }

        /// <summary>
        /// Looks up command <paramref name="name"/> and returns a COPY of its entry with all tokens expanded
        /// for <paramref name="revitVersion"/> (see <see cref="ExpandEntry"/>); throws
        /// <see cref="KeyNotFoundException"/> if the command is not defined. The stored config is not mutated.
        /// </summary>
        public CommandEntry ResolveEntry(string name, string revitVersion)
        {
            if (!Commands.TryGetValue(name, out var entry))
            {
                throw new KeyNotFoundException($"Command '{name}' is not defined in this config.");
            }
            return ExpandEntry(entry, revitVersion);
        }

        /// <summary>Resolves a possibly-relative path against the directory containing <paramref name="configPath"/>.</summary>
        public static string ResolvePath(string configPath, string relative)
        {
            if (Path.IsPathRooted(relative))
            {
                return relative;
            }

            var configDir = Path.GetDirectoryName(Path.GetFullPath(configPath)) ?? string.Empty;
            return Path.GetFullPath(Path.Combine(configDir, relative));
        }

        /// <summary>Returns human-readable validation problems; empty if the config is well-formed.</summary>
        public IList<string> Validate()
        {
            var problems = new List<string>();

            if (Version != 1)
            {
                problems.Add($"Unsupported version '{Version}' (expected 1).");
            }

            foreach (var kvp in Commands)
            {
                if (string.IsNullOrEmpty(kvp.Value.AssemblyPath))
                {
                    problems.Add($"Command '{kvp.Key}' has a missing or empty assemblyPath.");
                }
                if (string.IsNullOrEmpty(kvp.Value.FullClassName))
                {
                    problems.Add($"Command '{kvp.Key}' has a missing or empty fullClassName.");
                }

                // Expand the entry against the config's own target version and report any token that does
                // not resolve (e.g. a {typo}, or {rv}/{tfm} against a non-year revitVersion).
                var expanded = ExpandEntry(kvp.Value, RevitVersion);
                foreach (var token in RevitVersionMap.FindUnresolvedTokens(expanded.Configuration ?? string.Empty))
                {
                    problems.Add($"Command '{kvp.Key}' has an unresolved token '{token}' in its configuration " +
                        $"(revitVersion '{RevitVersion}').");
                }
                foreach (var token in RevitVersionMap.FindUnresolvedTokens(expanded.AssemblyPath))
                {
                    problems.Add($"Command '{kvp.Key}' has an unresolved token '{token}' in its assemblyPath " +
                        $"(revitVersion '{RevitVersion}').");
                }
            }

            if (Core != null)
            {
                // fullClassName is deliberately NOT required: the shim discovers the IHarnessCore type.
                // project is optional too (a repo may point at a prebuilt core assembly).
                if (string.IsNullOrEmpty(Core.AssemblyPath))
                {
                    problems.Add("Core entry has a missing or empty assemblyPath.");
                }

                var expandedCore = ExpandEntry(Core, RevitVersion);
                foreach (var token in RevitVersionMap.FindUnresolvedTokens(expandedCore.Configuration ?? string.Empty))
                {
                    problems.Add($"Core entry has an unresolved token '{token}' in its configuration " +
                        $"(revitVersion '{RevitVersion}').");
                }
                foreach (var token in RevitVersionMap.FindUnresolvedTokens(expandedCore.AssemblyPath))
                {
                    problems.Add($"Core entry has an unresolved token '{token}' in its assemblyPath " +
                        $"(revitVersion '{RevitVersion}').");
                }
            }

            if (!string.IsNullOrEmpty(LastRun) && !Commands.ContainsKey(LastRun!))
            {
                problems.Add($"lastRun '{LastRun}' does not name a defined command.");
            }

            return problems;
        }
    }
}
