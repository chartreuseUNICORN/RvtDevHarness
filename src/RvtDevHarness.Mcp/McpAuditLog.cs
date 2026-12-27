using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;

namespace RvtDevHarness.Mcp
{
    /// <summary>
    /// Zero-dependency NDJSON audit log for <see cref="CliToolRunner"/>: one line per CLI invocation
    /// under <c>%LOCALAPPDATA%\RvtDevHarness\audit\mcp-&lt;yyyyMMdd&gt;.ndjson</c>, open-append-flush-close
    /// per write, following the shape of the shim's own <c>ShimLog</c> (<c>src\RvtDevHarness.Shim\ShimLog.cs</c>)
    /// but writing NDJSON instead of CLEF, and living here instead of the shim because the audit log is
    /// written only by the MCP process.
    ///
    /// A single MCP tool call may emit several lines sharing the same <c>tool</c> value: <c>revit_eval</c>
    /// and <c>revit_preview</c> each run a <c>status</c> probe (and <c>revit_eval</c> sometimes an
    /// <c>eval</c> or a <c>preview</c>) through the same <see cref="CliToolRunner.Run"/> path, so one
    /// agent-facing call can produce two or three audit lines. <c>durationMs</c> includes time spent
    /// waiting for <see cref="CliToolRunner"/>'s serialising gate, not just the command's own execution.
    ///
    /// Model-supplied free text (a snippet, an NUnit filter, a preview label, a transaction name, or the
    /// extra <c>--using</c> namespaces) is never written in cleartext - see <see cref="Redact"/> - because
    /// this file is durable and sits under the user's own profile, where a human may later copy or share
    /// it without re-reading it line by line. <see cref="Record"/> must never throw: logging a call must
    /// never be the reason the call itself fails to return its real outcome to the MCP client.
    /// </summary>
    public sealed class McpAuditLog
    {
        private readonly string _dir;
        private readonly object _gate = new object();
        private static int _warned;

        // Default System.Text.Json escaping is HTML-safe and writes "<"/">" as "<"/">", so a
        // human grepping the file for the literal "<len=" placeholder (spec §9 Done) finds nothing.
        // UnsafeRelaxedJsonEscaping still escapes '"', '\' and control characters - it only relaxes the
        // extra HTML-safe set - and every field here is either our own literal text or a redacted
        // placeholder, never markup rendered in a browser, so the relaxed escaper is safe here.
        private static readonly JsonSerializerOptions SerializerOptions = new JsonSerializerOptions
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

        public McpAuditLog(string auditDir)
        {
            _dir = auditDir;
        }

        /// <summary>Production default: %LOCALAPPDATA%\RvtDevHarness\audit</summary>
        public static McpAuditLog CreateDefault() =>
            new McpAuditLog(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "RvtDevHarness", "audit"));

        public void Record(string? toolName, string[] args, int exitCode, long durationMs, string? session = null)
        {
            try
            {
                Directory.CreateDirectory(_dir);
                var path = Path.Combine(_dir, $"mcp-{DateTime.UtcNow:yyyyMMdd}.ndjson");
                var line = BuildLine(toolName, args, exitCode, durationMs, session);
                lock (_gate)
                {
                    using var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                    using var w = new StreamWriter(fs, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                    w.WriteLine(line);
                    w.Flush();
                }
            }
            catch (Exception)
            {
                // Record must never throw: a tool call's real outcome still has to reach the MCP client
                // even when the audit write itself fails (disk full, directory replaced by a file,
                // permissions). Warn at most once per process so a persistently broken audit dir does not
                // spam stderr on every call.
                if (Interlocked.Exchange(ref _warned, 1) == 0)
                {
                    Console.Error.WriteLine("McpAuditLog: failed to write a line.");
                }
            }
        }

        public static string BuildLine(string? toolName, string[] args, int exitCode, long durationMs, string? session = null)
        {
            var fields = new Dictionary<string, object?>
            {
                ["ts"] = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                ["tool"] = toolName,
                ["redactedArgs"] = Redact(args),
                ["argsHash"] = HashArgs(args),
                ["runId"] = null,            // Phase 3 mints this; always null until then (WP-0.3 invariant)
                ["session"] = session,       // the pinned server's own session; null when the verb targets none
                ["exitCode"] = exitCode,
                ["durationMs"] = durationMs,
            };
            return JsonSerializer.Serialize(fields, SerializerOptions);
        }

        public static string HashArgs(string[] args)
        {
            var joined = string.Join("\0", args ?? Array.Empty<string>());
            var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(joined));
            return Convert.ToHexString(bytes).ToLowerInvariant();
        }

        public static string[] Redact(string[] args)
        {
            // rule: verbs and flag NAMES pass through literally; the values below are model-supplied
            // free text and are replaced by "<len=N>" (N = UTF-16 char count of the original value).
            //   - args[1] when args[0] is "query", "eval" or "preview"  -> the snippet
            //   - the value immediately following "-filter"            -> NUnit filter expression
            //   - the value immediately following "--label"            -> preview option label
            //   - the value immediately following "--transaction"      -> transaction name
            //   - the value immediately following "--using"            -> extra using namespaces
            //   - the value immediately following "--spec"             -> visualization arguments
            //   - the value immediately following "--session", unless it has the shape of a session id
            var result = (string[])args.Clone();
            if (result.Length > 1 && (result[0] == "query" || result[0] == "eval" || result[0] == "preview"))
            {
                result[1] = Tag(result[1]);
            }
            for (var i = 0; i < result.Length - 1; i++)
            {
                if (result[i] == "-filter" || result[i] == "--label" || result[i] == "--transaction" || result[i] == "--using" || result[i] == "--spec")
                {
                    result[i + 1] = Tag(result[i + 1]);
                }
                else if (result[i] == "--session" && !RvtDevHarness.Cli.SessionId.IsWellFormed(result[i + 1]))
                {
                    result[i + 1] = Tag(result[i + 1]);
                }
            }
            return result;
        }

        private static string Tag(string value) => $"<len={(value ?? string.Empty).Length}>";
    }
}
