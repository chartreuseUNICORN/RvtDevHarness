using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Cli.Commands
{
    /// <summary>
    /// <c>rvtharness logs [--since-run] [--errors] [--file &lt;path&gt;] [--tail N]</c> — renders a CLEF log
    /// (one JSON object per line) human-readably. Source precedence: <c>--file</c> &gt; config <c>logs.clef</c>
    /// &gt; the shim's own <c>&lt;LocalAppDataRoot&gt;\RvtDevHarness\logs\shim.clef</c>. <c>--since-run</c> keeps
    /// entries at/after a marker instant (config <c>logs.marker</c> file mtime, else last-run.json mtime);
    /// <c>--errors</c> keeps only Warning/Error/Fatal (absent <c>@l</c> = Information and Debug are dropped).
    /// Malformed lines are skipped and counted. Reading the file at all is exit 0, even with zero matches.
    /// </summary>
    public sealed class LogsCommand : ICommand
    {
        private const int DefaultTail = 50;

        public string Name => "logs";

        /// <summary>One parsed CLEF entry we care about; <see cref="Raw"/> is the original line for round-trip rendering fidelity.</summary>
        private sealed class LogEntry
        {
            public DateTimeOffset Timestamp { get; set; }
            public string Level { get; set; } = "Information";
            public string Message { get; set; } = string.Empty;
            public string? Exception { get; set; }
        }

        public int Run(string[] args, CliEnvironment env)
        {
            var valueOptions = new[] { "--file", "--tail" };
            var flagOptions = new[] { "--since-run", "--errors" };

            if (!ArgParsing.TryParse(args, valueOptions, flagOptions, out var values, out var flags, out var error))
            {
                env.Error.WriteLine(error);
                return ExitCodes.UsageOrConfig;
            }

            var tail = DefaultTail;
            if (values.TryGetValue("--tail", out var tailText))
            {
                if (!ArgParsing.TryParseInt(tailText, out tail) || tail < 0)
                {
                    env.Error.WriteLine($"Invalid --tail value '{tailText}'.");
                    return ExitCodes.UsageOrConfig;
                }
            }

            var sinceRun = flags.Contains("--since-run");
            var errorsOnly = flags.Contains("--errors");

            // hotreload.json is optional here — it only supplies the logs.clef default and the logs.marker.
            var configPath = HotReloadConfig.FindConfig(env.WorkingDirectory);
            HotReloadConfig? config = null;
            if (configPath != null)
            {
                try
                {
                    config = HotReloadConfig.Load(configPath);
                }
                catch (Exception ex) when (ex is FormatException || ex is IOException)
                {
                    env.Error.WriteLine($"Failed to load '{configPath}': {ex.Message}");
                    return ExitCodes.UsageOrConfig;
                }
            }

            // 1. Resolve the log source.
            string logPath;
            string source;
            if (values.TryGetValue("--file", out var fileOverride))
            {
                logPath = Path.GetFullPath(fileOverride);
                source = "--file override";
            }
            else if (configPath != null && config?.Logs?.Clef is { Length: > 0 } clef)
            {
                logPath = HotReloadConfig.ResolvePath(configPath, clef);
                source = "config logs.clef";
            }
            else
            {
                logPath = Path.Combine(env.LocalAppDataRoot, "RvtDevHarness", "logs", "shim.clef");
                source = "shim CLEF (fallback)";
            }

            if (!File.Exists(logPath))
            {
                env.Error.WriteLine($"Log file not found at '{logPath}' (source: {source}).");
                return ExitCodes.UsageOrConfig;
            }

            env.Out.WriteLine($"Log source: {logPath} ({source})");

            // 2. Resolve the --since-run marker instant, if requested.
            DateTimeOffset? sinceMarker = null;
            if (sinceRun)
            {
                if (!TryResolveMarker(configPath, config, out var markerInstant, out var markerError))
                {
                    env.Error.WriteLine(markerError);
                    return ExitCodes.UsageOrConfig;
                }
                sinceMarker = markerInstant;
            }

            // 3. Read + parse.
            var entries = new List<LogEntry>();
            var malformed = 0;
            string[] lines;
            try
            {
                lines = File.ReadAllLines(logPath);
            }
            catch (IOException ex)
            {
                env.Error.WriteLine($"Failed to read '{logPath}': {ex.Message}");
                return ExitCodes.UsageOrConfig;
            }

            foreach (var line in lines)
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }
                if (TryParseEntry(line, out var entry))
                {
                    entries.Add(entry);
                }
                else
                {
                    malformed++;
                }
            }

            // 4. Filter.
            IEnumerable<LogEntry> filtered = entries;
            if (sinceMarker.HasValue)
            {
                filtered = filtered.Where(e => e.Timestamp >= sinceMarker.Value);
            }
            if (errorsOnly)
            {
                filtered = filtered.Where(IsErrorish);
            }

            // 5. Tail truncation (last N), then render.
            var selected = filtered.ToList();
            if (tail >= 0 && selected.Count > tail)
            {
                selected = selected.Skip(selected.Count - tail).ToList();
            }

            foreach (var entry in selected)
            {
                env.Out.WriteLine(Render(entry));
                if (!string.IsNullOrEmpty(entry.Exception))
                {
                    env.Out.WriteLine(entry.Exception);
                }
            }

            if (malformed > 0)
            {
                env.Out.WriteLine($"skipped {malformed} malformed lines");
            }

            return ExitCodes.Ok;
        }

        /// <summary>
        /// Marker precedence for <c>--since-run</c>: config <c>logs.marker</c> file's LastWriteTimeUtc if it
        /// exists, else the CLI's own last-run.json LastWriteTimeUtc; neither present → failure with an
        /// explanatory message. Returns the marker as a UTC <see cref="DateTimeOffset"/>.
        /// </summary>
        private static bool TryResolveMarker(
            string? configPath, HotReloadConfig? config, out DateTimeOffset marker, out string error)
        {
            marker = default;
            error = string.Empty;

            if (configPath != null && config?.Logs?.Marker is { Length: > 0 } markerRel)
            {
                var markerPath = HotReloadConfig.ResolvePath(configPath, markerRel);
                if (File.Exists(markerPath))
                {
                    marker = new DateTimeOffset(File.GetLastWriteTimeUtc(markerPath), TimeSpan.Zero);
                    return true;
                }
            }

            var lastRunPath = LastRun.FilePath;
            if (File.Exists(lastRunPath))
            {
                marker = new DateTimeOffset(File.GetLastWriteTimeUtc(lastRunPath), TimeSpan.Zero);
                return true;
            }

            error = "--since-run needs a marker: neither the config's logs.marker file nor the CLI's " +
                $"last-run.json ('{lastRunPath}') exists. Run a command first, or add a logs.marker to hotreload.json.";
            return false;
        }

        /// <summary>Parses one CLEF line into a <see cref="LogEntry"/>; false (malformed) if it is not a JSON object, has no usable @t, or fails to parse.</summary>
        private static bool TryParseEntry(string line, out LogEntry entry)
        {
            entry = null!;
            Dictionary<string, object?>? obj;
            try
            {
                obj = JsonCodec.Parse(line) as Dictionary<string, object?>;
            }
            catch (FormatException)
            {
                return false;
            }
            if (obj == null)
            {
                return false;
            }

            if (!(obj.TryGetValue("@t", out var tRaw) && tRaw is string tText) ||
                !DateTimeOffset.TryParse(
                    tText, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var timestamp))
            {
                return false;
            }

            // @l is omitted at Information level per the CLEF convention (see ShimLog).
            var level = obj.TryGetValue("@l", out var lRaw) && lRaw is string lText && lText.Length > 0
                ? lText
                : "Information";

            var message = obj.TryGetValue("@mt", out var mRaw) && mRaw is string mText ? mText : string.Empty;
            var exception = obj.TryGetValue("@x", out var xRaw) && xRaw is string xText ? xText : null;

            entry = new LogEntry
            {
                Timestamp = timestamp,
                Level = level,
                Message = message,
                Exception = exception,
            };
            return true;
        }

        /// <summary>--errors keeps everything that is NOT Information or Debug (i.e. Warning/Error/Fatal and anything unrecognized above them).</summary>
        private static bool IsErrorish(LogEntry entry)
        {
            return !(string.Equals(entry.Level, "Information", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(entry.Level, "Debug", StringComparison.OrdinalIgnoreCase));
        }

        private static string Render(LogEntry entry)
        {
            var local = entry.Timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
            return $"{local} [{Abbreviate(entry.Level)}] {entry.Message}";
        }

        /// <summary>Abbreviates a Serilog level name to the 3-letter form ShimLog's text log uses (INF/DBG/ERR/WRN/FTL).</summary>
        private static string Abbreviate(string level)
        {
            switch (level.ToLowerInvariant())
            {
                case "information": return "INF";
                case "debug": return "DBG";
                case "verbose": return "VRB";
                case "warning": return "WRN";
                case "error": return "ERR";
                case "fatal": return "FTL";
                default: return level.Length >= 3 ? level.Substring(0, 3).ToUpperInvariant() : level.ToUpperInvariant();
            }
        }
    }
}
