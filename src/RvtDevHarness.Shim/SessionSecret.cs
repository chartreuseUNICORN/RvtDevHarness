using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// The per-session bearer secret (Phase 1 item 2; threat-model row 1). Generated once at shim
    /// startup, published ONLY in the current-user-ACL'd file <c>sessions\&lt;pid&gt;.token</c> and
    /// compared in constant time against the <c>X-RvtHarness-Token</c> header on every HTTP request
    /// but a minimal <c>GET /ping</c>.
    ///
    /// Confidentiality rules this type enforces:
    /// * The token is 32 bytes from <see cref="RandomNumberGenerator"/>, held as 64 lower-case hex
    ///   characters. The same text is the file content, the header value and (WP-1.2b) the pipe
    ///   envelope's <c>token</c>.
    /// * There is no <c>ToString</c> and no public member that returns it. <see cref="Reveal"/> is
    ///   internal and its callers in <c>src</c> are <see cref="Publish"/> and
    ///   <c>McpServerLauncher.CreateDefault</c> (the MCP child's environment, WP-1.3c-i).
    /// * Every log line this type writes excludes the token, a prefix of it and any hash of it.
    /// * <see cref="Publish"/> fails closed: any failure returns null and the caller must not start an
    ///   unauthenticated transport.
    ///
    /// Revit-free and logger-free (an <c>Action&lt;string, Exception?&gt;</c> seam stands in for
    /// <c>ShimLog</c>, like <see cref="HttpPortProbe"/>), so it is link-compiled into the unit tests.
    /// </summary>
    public sealed class SessionSecret
    {
        /// <summary>The request header that carries the token over HTTP.</summary>
        public const string HeaderName = "X-RvtHarness-Token";

        /// <summary>Secret size in bytes.</summary>
        public const int ByteLength = 32;

        /// <summary>Secret size as lower-case hex characters.</summary>
        public const int HexLength = 64;

        private readonly string _hex;

        private SessionSecret(string hex)
        {
            _hex = hex;
        }

        /// <summary>A fresh secret from the OS cryptographic RNG.</summary>
        public static SessionSecret Generate()
        {
            byte[] buf = new byte[ByteLength];
            using (RandomNumberGenerator rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(buf);
            }

            return new SessionSecret(BitConverter.ToString(buf).Replace("-", string.Empty).ToLowerInvariant());
        }

        /// <summary>
        /// Wraps a known value (test vectors). Throws <see cref="ArgumentException"/> unless
        /// <paramref name="hex"/> is exactly 64 characters of <c>[0-9a-f]</c>.
        /// </summary>
        internal static SessionSecret FromHex(string hex)
        {
            if (hex == null || hex.Length != HexLength)
            {
                throw new ArgumentException("A session secret is exactly " + HexLength + " lower-case hex characters.", nameof(hex));
            }

            for (int i = 0; i < hex.Length; i++)
            {
                char c = hex[i];
                bool ok = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f');
                if (!ok)
                {
                    throw new ArgumentException("A session secret is exactly " + HexLength + " lower-case hex characters.", nameof(hex));
                }
            }

            return new SessionSecret(hex);
        }

        /// <summary>
        /// The token text. Callers in src: <see cref="Publish"/> and <c>McpServerLauncher.CreateDefault</c>
        /// (the MCP child's environment, WP-1.3c-i).
        /// </summary>
        internal string Reveal() => _hex;

        /// <summary>True when <paramref name="candidate"/> equals the secret (constant time).</summary>
        public bool Matches(string? candidate) => FixedTimeEquals(candidate, _hex);

        /// <summary>
        /// The ONE comparer, for both TFMs (<c>CryptographicOperations.FixedTimeEquals</c> is net8-only).
        /// No early exit: a length mismatch makes <c>diff</c> non-zero but the loop still runs
        /// <c>expected.Length</c> times, and the iteration count depends only on the SECRET's (public,
        /// fixed) length. An absent or empty expected value never matches anything.
        /// </summary>
        public static bool FixedTimeEquals(string? provided, string? expected)
        {
            if (provided == null || expected == null || expected.Length == 0)
            {
                return false;
            }

            int diff = provided.Length ^ expected.Length;
            for (int i = 0; i < expected.Length; i++)
            {
                diff |= (i < provided.Length ? provided[i] : 0) ^ expected[i];
            }

            return diff == 0;
        }

        /// <summary>The token file for <paramref name="pid"/> beside its <c>.json</c> session stamp.</summary>
        public static string PathFor(string sessionDir, int pid) =>
            Path.Combine(sessionDir, pid.ToString(CultureInfo.InvariantCulture) + ".token");

        /// <summary>
        /// Generates a secret and publishes it as <c>&lt;sessionDir&gt;\&lt;pid&gt;.token</c>: exactly the
        /// 64 ASCII hex bytes (no newline, no BOM), created in ONE call with a protected DACL holding a
        /// single Allow-FullControl ACE for the current user, so the file never exists with an inherited
        /// ACL. <paramref name="sessionDir"/> is required (null/empty/whitespace throws
        /// <see cref="ArgumentException"/>: a programmer error, never defaulted to %LOCALAPPDATA%).
        /// Everything else never throws: any failure returns null (fail closed) after one log line that
        /// never contains the token. A stale file from a previous run with the same pid is deleted
        /// first; if that delete fails the stale file is left alone, never read, reused or overwritten.
        /// </summary>
        public static SessionSecret? Publish(string sessionDir, int pid, Action<string, Exception?> log)
        {
            if (string.IsNullOrWhiteSpace(sessionDir))
            {
                throw new ArgumentException("A session directory is required.", nameof(sessionDir));
            }

            string? path = null;
            bool created = false;
            try
            {
                path = PathFor(sessionDir, pid);
                Directory.CreateDirectory(sessionDir);

                // Stale file from a crashed run with this pid. File.Delete is a no-op when absent; if it
                // throws (sharing violation / access) the stale file stays and we fail closed.
                File.Delete(path);

                SecurityIdentifier sid;
                using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
                {
                    sid = identity.User ?? throw new InvalidOperationException("The current Windows identity has no user SID.");
                }

                FileSecurity fs = new FileSecurity();
                fs.SetOwner(sid);
                fs.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, AccessControlType.Allow));
                fs.SetAccessRuleProtection(true, false);

                SessionSecret secret = Generate();
                byte[] bytes = new UTF8Encoding(false).GetBytes(secret.Reveal());

#if NETFRAMEWORK
                using (FileStream f = new FileStream(path, FileMode.CreateNew, FileSystemRights.FullControl, FileShare.None, 4096, FileOptions.None, fs))
#else
                using (FileStream f = new FileInfo(path).Create(FileMode.CreateNew, FileSystemRights.FullControl, FileShare.None, 4096, FileOptions.None, fs))
#endif
                {
                    created = true;
                    f.Write(bytes, 0, bytes.Length);
                    f.Flush();
                }

                SafeLog(log, "SESSION SECRET: token file written to " + path, null);
                return secret;
            }
            catch (Exception ex)
            {
                SafeLog(log, "SESSION SECRET: could not publish the token file (fail closed)", ex);

                // Only a file THIS call created is a partial file of ours; a stale file we could not
                // delete, or one a racing process created, is never touched here.
                if (created && path != null)
                {
                    try
                    {
                        File.Delete(path);
                    }
                    catch (Exception)
                    {
                        // best effort
                    }
                }

                return null;
            }
        }

        /// <summary>Removes the token file. No-op when absent; a failure is logged, never thrown.</summary>
        public static void Delete(string sessionDir, int pid, Action<string, Exception?> log)
        {
            try
            {
                File.Delete(PathFor(sessionDir, pid));
            }
            catch (Exception ex)
            {
                SafeLog(log, "SESSION SECRET: could not delete the token file", ex);
            }
        }

        /// <summary>
        /// The request JSON with a top-level <c>token</c> member removed, for logs and for the body
        /// forwarded to the core. Null when <paramref name="json"/> is null, unparseable or not an
        /// object. A body with no <c>token</c> key is returned UNCHANGED (verbatim path preserved).
        /// </summary>
        public static string? WithoutToken(string? json)
        {
            if (json == null)
            {
                return null;
            }

            Dictionary<string, object?>? dict;
            try
            {
                dict = JsonCodec.Parse(json) as Dictionary<string, object?>;
            }
            catch (Exception)
            {
                return null;
            }

            if (dict == null)
            {
                return null;
            }

            if (!dict.ContainsKey("token"))
            {
                return json;
            }

            dict.Remove("token");
            return JsonCodec.Serialize(dict);
        }

        private static void SafeLog(Action<string, Exception?> log, string message, Exception? ex)
        {
            try
            {
                log?.Invoke(message, ex);
            }
            catch (Exception)
            {
                // Publishing must never fail because logging failed.
            }
        }
    }
}
