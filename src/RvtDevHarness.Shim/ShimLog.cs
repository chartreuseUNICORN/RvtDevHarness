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
    /// Lines written on a thread inside a request scope (<see cref="RunScope"/>, entered per request on
    /// the transport thread and again on the UI-thread work item) also carry the request's run id and
    /// request id: <c>HarnessRun</c>/<c>ReqId</c> in the CLEF line and <c>[run=...]</c> in the text line.
    /// <c>RunId</c> stays the per-session id; the request's run id never reuses that key.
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

                    // The request scope belongs to the CALLING thread (Write runs on it); its ids are
                    // already sanitised when the scope was entered.
                    var scope = RunScope.Current;
                    var timestamp = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture);
                    AppendLine(_logPath, BuildTextLine(timestamp, levelAbbrev, _pid, _runId, scope?.RunId, message, ex));

                    AppendLine(_clefPath, BuildClefLine(message, levelName, ex, _pid, _runId, scope?.RunId, scope?.ReqId));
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
        /// when present), <c>Session</c> (pid), <c>RunId</c> (the per-session id), and — only when a
        /// request scope supplied them — <c>HarnessRun</c> (the request's run id) and <c>ReqId</c> (the
        /// request id). Every value goes through <see cref="JsonCodec.Serialize"/>, which escapes quotes,
        /// backslashes and control characters, so no value can break out of the one JSON line.
        /// </summary>
        internal static string BuildClefLine(string message, string levelName, Exception? ex, int pid, string runId, string? harnessRun = null, string? reqId = null)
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
            if (harnessRun != null)
            {
                clef["HarnessRun"] = harnessRun;
            }

            if (reqId != null)
            {
                clef["ReqId"] = reqId;
            }

            return JsonCodec.Serialize(clef);
        }

        /// <summary>
        /// Pure builder for one human-readable <c>shim.log</c> entry (no file I/O), independently
        /// unit-testable: <c>{timestamp} [{level}] (S{pid}/{sessionRunId}) [run={harnessRun}] {message}</c>,
        /// where the <c>[run=...]</c> tag appears ONLY when a request run id is present, followed by
        /// <see cref="Environment.NewLine"/> and the exception when there is one. The request id
        /// (<c>ReqId</c>) is carried in the CLEF line only.
        /// </summary>
        internal static string BuildTextLine(string timestamp, string levelAbbrev, int pid, string sessionRunId, string? harnessRun, string message, Exception? ex)
        {
            var textLine = $"{timestamp} [{levelAbbrev}] (S{pid}/{sessionRunId})" +
                           (harnessRun != null ? " [run=" + harnessRun + "]" : string.Empty) +
                           " " + message;
            if (ex != null)
            {
                textLine += Environment.NewLine + ex;
            }

            return textLine;
        }

        private static void AppendLine(string path, string line)
        {
            using var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            using var writer = new StreamWriter(fs, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            writer.WriteLine(line);
            writer.Flush();
        }
    }

    /// <summary>
    /// Per-thread request scope for log tagging: while one is active on a thread, every
    /// <see cref="ShimLog"/> line written FROM that thread carries the request's run id and request id
    /// (<c>HarnessRun</c>/<c>ReqId</c> in CLEF, <c>[run=...]</c> in text). Entered with a <c>using</c>
    /// per authenticated request on the transport thread, and again on the UI thread for the request's
    /// work item (a <c>[ThreadStatic]</c> set on one thread is invisible on another).
    ///
    /// LOG METADATA ONLY: the ids are client-supplied (any token holder chooses them), so they are never
    /// a permission input — no gate, guard, permit or rail decision reads this class. They are filtered
    /// exactly once, in <see cref="Enter"/> (<see cref="Sanitize"/>), so a stored id can never carry a
    /// line break, a tag-closing bracket or more than <see cref="MaxLength"/> characters into a log line.
    /// </summary>
    internal sealed class RunScope : IDisposable
    {
        /// <summary>Longest id kept; anything beyond it is dropped.</summary>
        internal const int MaxLength = 64;

        [ThreadStatic]
        private static RunScope? _current;

        private readonly RunScope? _previous;
        private bool _disposed;

        private RunScope(string? runId, string? reqId, RunScope? previous)
        {
            RunId = runId;
            ReqId = reqId;
            _previous = previous;
        }

        /// <summary>The request's run id, already sanitised, or null.</summary>
        public string? RunId { get; }

        /// <summary>The request id, already sanitised, or null.</summary>
        public string? ReqId { get; }

        /// <summary>The scope active on the calling thread, or null.</summary>
        public static RunScope? Current => _current;

        /// <summary>The calling thread's sanitised run id, or null.</summary>
        public static string? CurrentRunId => _current?.RunId;

        /// <summary>The calling thread's sanitised request id, or null.</summary>
        public static string? CurrentReqId => _current?.ReqId;

        /// <summary>
        /// Opens a scope on the calling thread (nesting the current one, restored on dispose). Never
        /// throws. Always use with <c>using</c> so a pooled or UI thread returns to no scope.
        /// </summary>
        public static RunScope Enter(string? runId, string? reqId)
        {
            var s = new RunScope(Sanitize(runId), Sanitize(reqId), _current);
            _current = s;
            return s;
        }

        /// <summary>
        /// The ONLY filter for client-supplied ids: null or empty → null; otherwise the first
        /// <see cref="MaxLength"/> chars with every char outside <c>A-Z a-z 0-9 - _ . :</c> (ordinal
        /// ranges, so non-ASCII, CR, LF, NUL, U+0085, U+2028/2029, <c>[</c> and <c>]</c> included) mapped
        /// to <c>_</c>. Idempotent.
        /// </summary>
        internal static string? Sanitize(string? value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return null;
            }

            var length = Math.Min(value!.Length, MaxLength);
            var chars = new char[length];
            for (var i = 0; i < length; i++)
            {
                var c = value[i];
                var allowed =
                    (c >= 'A' && c <= 'Z') ||
                    (c >= 'a' && c <= 'z') ||
                    (c >= '0' && c <= '9') ||
                    c == '-' || c == '_' || c == '.' || c == ':';
                chars[i] = allowed ? c : '_';
            }

            return new string(chars);
        }

        /// <summary>
        /// Ends this scope. Idempotent: a second call does nothing. Chain-aware, so out-of-order disposal
        /// never leaves an already-disposed scope current:
        /// <list type="bullet">
        /// <item>When this scope is on the calling thread's current chain (it is current, or an inner
        /// scope entered after it still is), the current scope becomes this scope's nearest
        /// NOT-yet-disposed predecessor. That also unwinds any inner scope that leaked.</item>
        /// <item>When it is not on the chain (an outer scope already unwound it, or it belongs to another
        /// thread), nothing changes: the scope that is current now belongs to someone else.</item>
        /// </list>
        /// </summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;

            for (var s = _current; s != null; s = s._previous)
            {
                if (ReferenceEquals(s, this))
                {
                    var restore = _previous;
                    while (restore != null && restore._disposed)
                    {
                        restore = restore._previous;
                    }

                    _current = restore;
                    return;
                }
            }
        }
    }
}
