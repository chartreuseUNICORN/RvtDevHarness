using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Cli
{
    /// <summary>
    /// The outcome of looking for the per-session token (WP-1.3a). <see cref="Token"/> is the ONLY place in
    /// this assembly, besides the outgoing header/envelope, where the token value lives: <see cref="Problem"/>,
    /// <see cref="Describe"/> and every message built from them never contain the token or file content.
    /// </summary>
    internal sealed class TokenLookup
    {
        /// <summary>64 lower-case hex characters, or null when no token was found.</summary>
        public string? Token { get; set; }

        /// <summary>"file" | "env" | "caller" | "none".</summary>
        public string Source { get; set; } = "none";

        /// <summary>Why a preferred source failed. NEVER contains the token or any file content.</summary>
        public string? Problem { get; set; }

        /// <summary>User-facing one-liner naming the source (and the cause when a preferred source failed).</summary>
        public string Describe()
        {
            string source;
            switch (Source)
            {
                case "file":
                    source = "file";
                    break;
                case "env":
                    source = "env " + SessionToken.EnvVarName;
                    break;
                case "caller":
                    source = "caller";
                    break;
                default:
                    source = "none - no token was sent";
                    break;
            }

            return "Token source: " + source + "." + (Problem != null ? " " + Problem + "." : string.Empty);
        }
    }

    /// <summary>
    /// Finds the per-session token the shim publishes (<c>sessions\&lt;pid&gt;.token</c>, owner-only file) or the
    /// <c>RVTHARNESS_TOKEN</c> environment variable, so the CLI can send it on every pipe and HTTP request.
    /// The only two ways to obtain the token; no verb, flag or output exposes it. Shape follows
    /// <see cref="SessionStamp"/> (static, file in <see cref="SessionStamp.SessionDir"/>).
    /// </summary>
    internal static class SessionToken
    {
        /// <summary>Request header carrying the token over HTTP. Mirrors <c>SessionSecret.HeaderName</c> (Shim\SessionSecret.cs:35).</summary>
        internal const string HeaderName = "X-RvtHarness-Token";

        /// <summary>Environment variable fallback (plan Phase 1 item 5); no shim constant exists for it.</summary>
        internal const string EnvVarName = "RVTHARNESS_TOKEN";

        /// <summary>Token length in lower-case hex characters. Mirrors <c>SessionSecret.HexLength</c>.</summary>
        internal const int HexLength = 64;

        private static readonly Regex PipeNamePattern =
            new Regex(@"^rvtharness\.(?<p>[0-9]{1,9})\z", RegexOptions.CultureInvariant);

        /// <summary>Test hook (like <c>SessionStamp.BaseDirOverride</c>): replaces the process environment. Null in production.</summary>
        internal static Func<string, string?>? EnvOverride { get; set; }

        /// <summary>The token file name for a pid. Mirrors <c>SessionSecret.PathFor</c> (Shim\SessionSecret.cs:115).</summary>
        internal static string FileNameFor(int pid) => pid.ToString(CultureInfo.InvariantCulture) + ".token";

        /// <summary>True when <paramref name="s"/> is exactly 64 characters, each in [0-9a-f].</summary>
        internal static bool IsWellFormed(string? s)
        {
            if (s == null || s.Length != HexLength)
            {
                return false;
            }

            foreach (var c in s)
            {
                var hex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f');
                if (!hex)
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// File first (per-pid, exact for the targeted Revit), environment second (one process-wide value, so a
        /// fallback and never an override). A missing/unreadable/malformed source is not an error here: the
        /// request goes out without a token so the shim answers <c>unauthorized</c> and the user gets one
        /// actionable message.
        /// </summary>
        internal static TokenLookup Resolve(int? pid, string sessionDir, Func<string, string?> getEnv)
        {
            if (string.IsNullOrWhiteSpace(sessionDir))
            {
                throw new ArgumentException("A session directory is required.", nameof(sessionDir));
            }

            var problems = new List<string>();

            if (pid.HasValue && pid.Value > 0)
            {
                var path = Path.Combine(sessionDir, FileNameFor(pid.Value));
                var token = ReadTokenFile(path, out var fileProblem);
                if (token != null)
                {
                    return new TokenLookup { Token = token, Source = "file" };
                }

                problems.Add(fileProblem!);
            }

            var env = getEnv(EnvVarName);
            if (!string.IsNullOrEmpty(env))
            {
                if (IsWellFormed(env))
                {
                    return new TokenLookup { Token = env, Source = "env" };
                }

                problems.Add(EnvVarName + " is set but is not 64 lower-case hex characters (ignored)");
            }

            return new TokenLookup
            {
                Token = null,
                Source = "none",
                Problem = problems.Count > 0
                    ? string.Join("; ", problems)
                    : "no session pid is known and " + EnvVarName + " is not set",
            };
        }

        /// <summary>
        /// Token for a pipe client. <c>rvtharness.&lt;pid&gt;</c> (ordinal, <c>\z</c> so a trailing newline fails)
        /// selects the per-pid file; any other name (custom <c>--pipe</c>, test pipes) has no known pid -> env only.
        /// </summary>
        internal static TokenLookup ForPipe(string pipeName)
        {
            var getEnv = EnvOverride ?? Environment.GetEnvironmentVariable;
            var match = PipeNamePattern.Match(pipeName ?? string.Empty);
            if (match.Success
                && int.TryParse(match.Groups["p"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var pid)
                && pid > 0)
            {
                return Resolve(pid, SessionStamp.SessionDir, getEnv);
            }

            return Resolve(null, SessionStamp.SessionDir, getEnv);
        }

        /// <summary>
        /// Token for an HTTP client: the one session stamp advertising <paramref name="port"/> names the pid. Zero or
        /// 2+ matches never guess: env only, with a note.
        /// </summary>
        internal static TokenLookup ForPort(int port)
        {
            var getEnv = EnvOverride ?? Environment.GetEnvironmentVariable;
            if (port <= 0)
            {
                return Resolve(null, SessionStamp.SessionDir, getEnv);
            }

            List<SessionStamp> matches;
            try
            {
                matches = SessionStamp.ListAll().Where(s => s.HttpPort == port && s.Pid > 0).ToList();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                matches = new List<SessionStamp>();
            }

            if (matches.Count == 1)
            {
                return Resolve(matches[0].Pid, SessionStamp.SessionDir, getEnv);
            }

            var lookup = Resolve(null, SessionStamp.SessionDir, getEnv);
            var prefix = "no unique session stamp advertises port " + port.ToString(CultureInfo.InvariantCulture);
            lookup.Problem = lookup.Problem != null ? prefix + "; " + lookup.Problem : prefix;
            return lookup;
        }

        /// <summary>The single actionable message for an <c>unauthorized</c> reply. Never contains the token.</summary>
        internal static string UnauthorizedMessage(TokenLookup l) =>
            "The shim rejected the session token (unauthorized). " + l.Describe() +
            " Check that the CLI and the installed shim are the same build (update both in lockstep: run 'rvtharness install-shim' with Revit closed, then restart Revit), that you target the right Revit (--pid), and that sessions\\<pid>.token exists for it.";

        /// <summary>Appended to a <c>version</c> error: the CLI and the shim disagree on the protocol version.</summary>
        internal static string VersionHint =>
            " This CLI speaks protocol v" + ProtocolConstants.Version.ToString(CultureInfo.InvariantCulture) +
            "; the shim speaks a different version - update the CLI and the shim in lockstep ('rvtharness install-shim' with Revit closed, then restart Revit).";

        /// <summary>
        /// Strict read: no reading through links, length checked before any read, exactly 64 lower-case hex bytes
        /// (no newline, no BOM). Never throws; <paramref name="problem"/> names the path, never the content.
        /// </summary>
        private static string? ReadTokenFile(string path, out string? problem)
        {
            var malformed = "token file '" + path + "' is malformed (expected exactly 64 lower-case hex characters, no newline or BOM)";
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists)
                {
                    problem = "token file '" + path + "' not found";
                    return null;
                }

                if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    problem = "token file '" + path + "' is a link; refused";
                    return null;
                }

                if (info.Length != HexLength)
                {
                    problem = malformed;
                    return null;
                }

                var buffer = new byte[HexLength];
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    var read = 0;
                    while (read < HexLength)
                    {
                        var n = fs.Read(buffer, read, HexLength - read);
                        if (n <= 0)
                        {
                            break;
                        }

                        read += n;
                    }

                    if (read != HexLength)
                    {
                        problem = malformed;
                        return null;
                    }
                }

                var text = Encoding.ASCII.GetString(buffer);
                if (!IsWellFormed(text))
                {
                    problem = malformed;
                    return null;
                }

                problem = null;
                return text;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // Type name only: an exception message can quote the path or, worse, other detail.
                problem = "token file '" + path + "' could not be read (" + ex.GetType().Name + ")";
                return null;
            }
        }
    }
}
