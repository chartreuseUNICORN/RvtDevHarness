using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// Zero-dependency logger for the shim: a human-readable <c>shim.log</c> plus a CLEF-compact
    /// <c>shim.clef</c> (built with <see cref="JsonCodec"/>) under
    /// <c>%LOCALAPPDATA%\RvtDevHarness\logs\</c>, enriched with the Revit PID (<c>Session</c>) and a
    /// per-session <c>RunId</c>. Always on — this is a dev tool.
    ///
    /// This replaces a prior Serilog-based implementation. A live Revit journal showed
    /// "Assembly version conflict — Addin's module Serilog of version 4.2.0.0 conflicts with same
    /// preloaded module of version 2.0.0.0" (another add-in on the machine preloads an older
    /// Serilog); net48 cannot load two versions of the same assembly side by side, so Serilog itself
    /// killed the shim's startup and this logger never initialized. The shim must depend on nothing
    /// that other add-ins commonly preload — Revit API + RvtDevHarness.Protocol only — so this class
    /// is deliberately hand-rolled and Revit-free (link-compiled into the net8 unit-test project the
    /// same way <see cref="LoaderNet48"/> is).
    ///
    /// Each write opens both files with <see cref="FileMode.Append"/> + <see cref="FileShare.ReadWrite"/>,
    /// writes one line, flushes, and closes — no handles held between writes. Low volume (shim, not
    /// hot-loaded impls), so simplicity beats perf. Logging must NEVER throw: all I/O is try/caught
    /// and a failure is silently dropped (best-effort <see cref="Trace.WriteLine(string)"/>).
    /// </summary>
    public static class ShimLog
    {
        private static readonly object Gate = new object();
        private static bool _initialized;
        private static int _pid;
        private static string _runId = string.Empty;
        private static string _logPath = string.Empty;
        private static string _clefPath = string.Empty;

        /// <summary>Fixed log directory: %LOCALAPPDATA%\RvtDevHarness\logs.</summary>
        public static string LogDir => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "RvtDevHarness",
            "logs");

        /// <summary>
        /// Creates <see cref="LogDir"/>, assigns a fresh per-session RunId, and opens this session for
        /// logging. Idempotent; safe to call more than once (only the first call takes effect). Never
        /// throws — on failure, <see cref="Info"/>/<see cref="Error"/>/<see cref="Debug"/> remain
        /// no-ops for the rest of the process.
        /// </summary>
        public static void Init(int pid)
        {
            lock (Gate)
            {
                if (_initialized)
                {
                    return;
                }

                try
                {
                    Directory.CreateDirectory(LogDir);
                    _pid = pid;
                    _runId = Guid.NewGuid().ToString("N").Substring(0, 8);
                    _logPath = Path.Combine(LogDir, "shim.log");
                    _clefPath = Path.Combine(LogDir, "shim.clef");
                    _initialized = true;
                }
                catch
                {
                    // Logging must never throw; if init fails there is nowhere to log to, so stay
                    // uninitialized and let subsequent calls be silent no-ops.
                }
            }
        }

        /// <summary>Logs at Information level (the CLEF line omits <c>@l</c> at this level).</summary>
        public static void Info(string message) => Write("INF", "Information", message, null);

        /// <summary>Logs at Debug level.</summary>
        public static void Debug(string message, Exception? ex = null) => Write("DBG", "Debug", message, ex);

        /// <summary>Logs at Error level. Covers warnings/fatals too — this logger has three levels.</summary>
        public static void Error(string message, Exception? ex = null) => Write("ERR", "Error", message, ex);

        /// <summary>
        /// Kept for call-site compatibility with the prior Serilog-based logger's shutdown hook. Files
        /// are opened, written, flushed, and closed per write, so there is nothing to flush here.
        /// </summary>
        public static void CloseAndFlush()
        {
            // Intentionally a no-op — see class remarks.
        }

        private static void Write(string levelAbbrev, string levelName, string message, Exception? ex)
        {
            try
            {
                lock (Gate)
                {
                    if (!_initialized)
                    {
                        return;
                    }

                    var timestamp = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture);
                    var textLine = $"{timestamp} [{levelAbbrev}] (S{_pid}/{_runId}) {message}";
                    if (ex != null)
                    {
                        textLine += Environment.NewLine + ex;
                    }
                    AppendLine(_logPath, textLine);

                    AppendLine(_clefPath, BuildClefLine(message, levelName, ex, _pid, _runId));
                }
            }
            catch
            {
                try
                {
                    Trace.WriteLine("ShimLog: failed to write a log line.");
                }
                catch
                {
                    // Logging must never throw, full stop.
                }
            }
        }

        /// <summary>
        /// Pure builder for one CLEF-compact JSON line (no file I/O), independently unit-testable:
        /// <c>@t</c> (UTC round-trip timestamp), <c>@mt</c> (message), <c>@l</c> (only when
        /// <paramref name="levelName"/> is not <c>"Information"</c>), <c>@x</c> (exception ToString
        /// when present), <c>Session</c> (pid), <c>RunId</c>.
        /// </summary>
        internal static string BuildClefLine(string message, string levelName, Exception? ex, int pid, string runId)
        {
            var clef = new Dictionary<string, object?>
            {
                ["@t"] = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                ["@mt"] = message,
            };

            if (!string.Equals(levelName, "Information", StringComparison.Ordinal))
            {
                clef["@l"] = levelName;
            }

            if (ex != null)
            {
                clef["@x"] = ex.ToString();
            }

            clef["Session"] = pid;
            clef["RunId"] = runId;

            return JsonCodec.Serialize(clef);
        }

        private static void AppendLine(string path, string line)
        {
            using var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            using var writer = new StreamWriter(fs, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            writer.WriteLine(line);
            writer.Flush();
        }
    }
}
