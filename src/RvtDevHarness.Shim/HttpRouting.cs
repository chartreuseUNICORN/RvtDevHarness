using System;
using System.Collections.Generic;
using System.Globalization;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Shim
{
    /// <summary>What <see cref="HttpRouting.Evaluate"/> tells the transport to do with a request.</summary>
    public enum HttpAction
    {
        /// <summary>Answer <see cref="HttpDecision.Status"/> with an error body; read nothing.</summary>
        Reject,

        /// <summary>Unauthenticated liveness probe: answer the minimal <c>{"ok":true,"v":N}</c> body.</summary>
        PingMinimal,

        /// <summary>Authenticated ping: answer the full ping payload.</summary>
        PingFull,

        /// <summary>Continue: cap, read the body and route it as <see cref="HttpDecision.Op"/>.</summary>
        Dispatch,
    }

    /// <summary>The outcome of <see cref="HttpRouting.Evaluate"/>. Status 200 and Code "" for non-Reject.</summary>
    public sealed class HttpDecision
    {
        internal HttpDecision(HttpAction action, int status, string code, string message, string? op)
        {
            Action = action;
            Status = status;
            Code = code;
            Message = message;
            Op = op;
        }

        public HttpAction Action { get; }

        public int Status { get; }

        public string Code { get; }

        public string Message { get; }

        public string? Op { get; }
    }

    /// <summary>
    /// Routing table + binding constants for the shim's loopback HTTP transport (design §4). Pure
    /// string work, Revit-free (link-compiled into the unit tests) so the route table — which decides
    /// which op a request is dispatched as — is dogfooded without Revit.
    ///
    /// Security notes:
    /// * <see cref="PrefixFor"/> is the ONLY place an HTTP prefix is built, and it always binds the
    ///   literal loopback address. Never a wildcard (<c>+</c>, <c>*</c>), never <c>0.0.0.0</c>, and
    ///   never the name <c>localhost</c> (which http.sys would also match from a hosts-file alias).
    /// * The URL path is authoritative for the op: <see cref="OpForPost"/>'s answer replaces whatever
    ///   <c>op</c> the JSON body claimed, so a body cannot relabel itself. This is only about logging
    ///   and CLI ergonomics — the real permission decision is the type-side transaction-gate check in
    ///   <see cref="CommandInvoker.Invoke"/>, which no op string can influence.
    /// * Matching is ordinal and case-sensitive apart from a tolerated trailing slash on the six fixed
    ///   routes; anything else falls through to "unknown route" rather than being guessed at. The
    ///   six fixed routes plus <c>POST /core/{name}</c> (<see cref="CoreOpForPath"/>) are the whole table.
    /// * Every route is matched on the RAW request target (<c>HttpListenerRequest.RawUrl</c>) after
    ///   <see cref="CanonicalPath"/>, never on <c>Url.AbsolutePath</c>: on net48 (Revit 2024)
    ///   <c>AbsolutePath</c> collapses <c>//</c> and decodes <c>%2f</c>, while net8 does not, so an
    ///   allow-list matched on it would answer differently per runtime (RS-13; audit WP-1.2a F3).
    ///   Behaviour change this pins, identical on both runtimes: <c>//run</c>, <c>/run//</c>,
    ///   <c>/run%2f</c>, <c>/preview%2Fclear</c> are 404; and a query string makes a target match
    ///   nothing (<c>POST /run?x=1</c> is 404 and an unauthenticated <c>GET /ping?x=1</c> is 401), where
    ///   <c>AbsolutePath</c> used to drop the query. No in-tree client sends one.
    /// </summary>
    public static class HttpRouting
    {
        /// <summary>First loopback port tried by <see cref="HttpPortProbe"/>.</summary>
        public const int BasePort = 51100;

        /// <summary>How many consecutive ports are tried before HTTP is declared unavailable.</summary>
        public const int PortAttempts = 50;

        /// <summary>Hard cap on a request body (1 MiB). A run/query/eval payload is three short strings.</summary>
        public const long MaxBodyBytes = 1_048_576;

        /// <summary>The loopback-only listener prefix for <paramref name="port"/>.</summary>
        public static string PrefixFor(int port) =>
            "http://127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture) + "/";

        /// <summary>Longest raw request target <see cref="CanonicalPath"/> accepts.</summary>
        internal const int MaxRawUrlLength = 2048;

        /// <summary>Longest name <see cref="IsValidCoreName"/> accepts.</summary>
        internal const int MaxCoreNameLength = 64;

        /// <summary>
        /// The ONE function that turns the listener's raw request target into the path every route is
        /// matched against, identical on net48 and net8 (it reads only <c>RawUrl</c>, which both runtimes
        /// deliver unchanged, RS-13). Returns <c>""</c> (which matches no route) when the target is null
        /// or empty, longer than <see cref="MaxRawUrlLength"/>, does not start with <c>/</c>
        /// (absolute-form <c>http://...</c>, <c>*</c>, authority-form), or contains any char below
        /// <c>0x21</c> or above <c>0x7E</c> (controls, space, DEL and every non-ASCII char, whatever the
        /// machine code page decoded it from), <c>%</c>, <c>\</c> or <c>#</c>. Otherwise the target is
        /// returned UNCHANGED: query string included, no decoding, no collapsing, no case change.
        /// The non-ASCII refusal exists because the listener ANSI-decodes the raw request-target bytes, so
        /// under a UTF-8 ACP the bytes <c>C2 85</c> / <c>E2 80 A8</c> would otherwise reach the text log as
        /// U+0085 / U+2028 (line breaks to a log reader).
        /// So no escape, dot-segment or backslash spelling can ever be turned into another route, and the
        /// returned text carries no control or non-ASCII char into a log line.
        /// </summary>
        public static string CanonicalPath(string? rawUrl)
        {
            if (string.IsNullOrEmpty(rawUrl))
            {
                return string.Empty;
            }

            var raw = rawUrl!;
            if (raw.Length > MaxRawUrlLength || raw[0] != '/')
            {
                return string.Empty;
            }

            for (var i = 0; i < raw.Length; i++)
            {
                var c = raw[i];
                if (c < (char)0x21 || c > (char)0x7E || c == '%' || c == '\\' || c == '#')
                {
                    return string.Empty;
                }
            }

            return raw;
        }

        /// <summary>The constant that replaces a query string in a logged path.</summary>
        internal const string QueryLogMarker = "?<query>";

        /// <summary>
        /// <paramref name="path"/> (a <see cref="CanonicalPath"/> result) as it may appear in a log line:
        /// everything from the first <c>?</c> on is replaced by <see cref="QueryLogMarker"/>, so no query
        /// text — which a misbehaving client could use to carry the session token — ever reaches a log.
        /// Null is empty. Routing never uses this; it keeps the untruncated canonical path.
        /// </summary>
        public static string PathForLog(string? path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return string.Empty;
            }

            var q = path!.IndexOf('?');
            return q < 0 ? path : path.Substring(0, q) + QueryLogMarker;
        }

        /// <summary>
        /// The text of an <c>HttpServer</c> request log line after its fixed prefix:
        /// <c>method + " " + PathForLog(canonicalPath) + suffix</c>. This is the ONLY way an
        /// <c>HttpServer</c> request log line is built. Rules: (a) the path always goes through
        /// <see cref="PathForLog"/> inside this helper, so no caller can print a query string (which a
        /// misbehaving client could use to carry the session token); (b) a null
        /// <paramref name="method"/> or <paramref name="suffix"/> is empty; (c) it never throws; (d) it
        /// does not validate <paramref name="canonicalPath"/>: callers pass the
        /// <see cref="CanonicalPath"/> result, which already carries no control or non-ASCII char.
        /// </summary>
        public static string RequestLogText(string? method, string? canonicalPath, string? suffix)
        {
            return (method ?? string.Empty) + " " + PathForLog(canonicalPath) + (suffix ?? string.Empty);
        }

        /// <summary>
        /// The name rule for <c>POST /core/{name}</c> and for a <c>core.&lt;name&gt;</c> op on any transport:
        /// the plan's <c>^[a-z0-9.-]{1,64}$</c> evaluated to the end of the string (a trailing <c>\n</c>
        /// is not a match), tightened by three rules: the first char is <c>[a-z0-9]</c> (no <c>.</c>,
        /// <c>..</c>, <c>-x</c>), no <c>..</c> anywhere, and never <c>reload</c> (so <c>core.reload</c> can
        /// never alias the kernel's <c>core-reload</c>; <c>/core/reload</c> is the fixed route). Ordinal
        /// char-range compares only: no regex, no culture, no Unicode letter classes.
        /// </summary>
        public static bool IsValidCoreName(string? name)
        {
            if (name == null || name.Length < 1 || name.Length > MaxCoreNameLength)
            {
                return false;
            }

            var first = name[0];
            if (!((first >= 'a' && first <= 'z') || (first >= '0' && first <= '9')))
            {
                return false;
            }

            for (var i = 0; i < name.Length; i++)
            {
                var c = name[i];
                var allowed = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '.' || c == '-';
                if (!allowed)
                {
                    return false;
                }
            }

            if (name.IndexOf("..", StringComparison.Ordinal) >= 0)
            {
                return false;
            }

            return !string.Equals(name, "reload", StringComparison.Ordinal);
        }

        /// <summary>
        /// <c>core.&lt;name&gt;</c> for a path that is exactly <c>/core/</c> followed by a name that passes
        /// <see cref="IsValidCoreName"/>; null for anything else. Ordinal and case-sensitive, NO
        /// trailing-slash tolerance (<c>/core/x/</c> has the name <c>x/</c>, which is invalid), no
        /// normalisation. The result can only ever start with <see cref="Ops.CorePrefix"/>: it is never
        /// <c>run</c>/<c>query</c>/<c>eval</c>/<c>preview</c>/<c>core-reload</c>.
        /// </summary>
        public static string? CoreOpForPath(string? path)
        {
            const string prefix = "/core/";
            if (path == null || !path.StartsWith(prefix, StringComparison.Ordinal))
            {
                return null;
            }

            var name = path.Substring(prefix.Length);
            return IsValidCoreName(name) ? Ops.CorePrefix + name : null;
        }

        /// <summary>
        /// <paramref name="json"/> with its top-level <c>op</c> member set to <paramref name="op"/> (an
        /// existing key keeps its position, otherwise it is appended; every other member is kept), or
        /// null when the text is not a JSON object or cannot be re-serialised (e.g. net8 parses
        /// <c>1e999</c> to Infinity, which Serialize refuses). Never throws. Used so a <c>core.*</c>
        /// request's forwarded body carries the URL-derived op, never the one the body claimed.
        /// </summary>
        public static string? WithOp(string? json, string op)
        {
            try
            {
                if (!(JsonCodec.Parse(json!) is Dictionary<string, object?> dict))
                {
                    return null;
                }

                dict["op"] = op;
                return JsonCodec.Serialize(dict);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// The op a POST to <paramref name="absolutePath"/> dispatches as, or null when the path is not
        /// one of the six fixed dispatch routes and not <c>/core/{name}</c> with a valid name
        /// (<see cref="CoreOpForPath"/>). A trailing slash is tolerated on the six fixed routes only;
        /// matching is otherwise ordinal and case-sensitive. The fixed routes are checked first, so
        /// <c>/core/reload</c> (and <c>/core/reload/</c>) stays <see cref="Ops.CoreReload"/>.
        ///
        /// This is an explicit ALLOW-LIST: six fixed routes plus <c>POST /core/{name}</c>, whose answer can
        /// only be a <c>core.&lt;name&gt;</c> op. <c>/core/reload</c> (the kernel/core split) and
        /// <c>/preview</c> + <c>/preview/clear</c> (change preview) are each matched whole — <c>/core</c>,
        /// <c>/core/Reload</c>, <c>/core/reload/x</c>, <c>/previews</c>, <c>/preview/Clear</c> and
        /// <c>/preview/x</c> are all "unknown route" (404), exactly like the near misses of the first
        /// three. Nothing here decides a permission: the transaction gate is still decided type-side in
        /// <see cref="CommandInvoker.Invoke"/>; <c>/core/reload</c> reaches <c>CoreHost.Reload</c>, which
        /// cannot run impl code at all; and <c>/preview</c> reaches <c>CommandInvoker.InvokePreview</c>,
        /// which refuses any type not carrying the preview marker and always rolls its dry run back. In
        /// particular NO route here can issue a replay permit or run a replay — Accept is a human click
        /// (options bar, or the fallback ribbon button).
        /// </summary>
        public static string? OpForPost(string absolutePath)
        {
            switch (Normalize(absolutePath))
            {
                case "/run": return Ops.Run;
                case "/query": return Ops.Query;
                case "/eval": return Ops.Eval;
                case "/core/reload": return Ops.CoreReload;
                case "/preview": return Ops.Preview;
                case "/preview/clear": return Ops.PreviewClear;
                default: return CoreOpForPath(absolutePath);
            }
        }

        /// <summary>
        /// Whether a POST dispatched as <paramref name="op"/> must carry a run-shaped payload — an
        /// assembly path and a class name, i.e. something <c>PipeRequest.Parse</c> hands back as a
        /// <c>RunRequest</c>. Every dispatch route does except <see cref="Ops.PreviewClear"/>, which by
        /// design carries nothing beyond the base request fields (it builds nothing and loads nothing),
        /// so <c>Parse</c> returns a bare <c>PipeRequest</c> for it and the transport's shape check must
        /// not reject that.
        ///
        /// This is a SHAPE check, never a permission: the op that skips it reaches nothing but the
        /// kernel's clear-pending-change path, which loads no assembly and runs no impl code. Anything
        /// unrecognised answers true, so a route added later is payload-checked until it opts out here.
        /// A <c>core.*</c> op is also exempt: its payload is defined by the Core feature it names (shape
        /// only, never a permission; such a request reaches only the Core's handler registry).
        /// <c>core-reload</c> is NOT exempt.
        /// </summary>
        public static bool RequiresRunPayload(string? op) =>
            !string.Equals(op, Ops.PreviewClear, StringComparison.Ordinal) &&
            !(op != null && op.StartsWith(Ops.CorePrefix, StringComparison.Ordinal));

        /// <summary>True for <c>GET /ping</c> (and <c>GET /ping/</c>) only.</summary>
        public static bool IsPing(string method, string absolutePath) =>
            string.Equals(method, "GET", StringComparison.Ordinal) &&
            string.Equals(Normalize(absolutePath), "/ping", StringComparison.Ordinal);

        /// <summary>The 404 text for a route that is not in the allow-list (verbatim from the pre-auth server).</summary>
        public const string UnknownRouteMessage =
            "unknown route; use GET /ping or POST /run|/query|/eval|/core/reload|/core/<name>|/preview|/preview/clear";

        /// <summary>
        /// The body of an unauthenticated <c>GET /ping</c>: exactly <c>{"ok":true,"v":N}</c> where N is
        /// <see cref="ProtocolConstants.Version"/>. Nothing about the session (pid, hash, gate, port).
        /// </summary>
        public static string MinimalPingBody() =>
            JsonCodec.Serialize(new Dictionary<string, object?>
            {
                ["ok"] = true,
                ["v"] = (long)ProtocolConstants.Version,
            });

        /// <summary>
        /// The pure gate every HTTP request passes BEFORE any body is read. First failing check wins:
        /// <list type="number">
        /// <item>Host -> 400: exactly one value, exactly <c>127.0.0.1:&lt;boundPort&gt;</c> or
        /// <c>localhost:&lt;boundPort&gt;</c> (ordinal-ignore-case; no leading zeros, no trailing dot or
        /// space, no IPv6, no bare host). A bound port of 0 (HTTP disabled) refuses everything.</item>
        /// <item>Origin -> 403: ANY Origin header, even an empty one (a browser fetch always sends it).</item>
        /// <item>Token: exactly one value that equals the session secret (no trimming, case-sensitive,
        /// constant time). <c>GET /ping</c> answers <see cref="HttpAction.PingFull"/> when authed and
        /// <see cref="HttpAction.PingMinimal"/> otherwise (never 401: it is the liveness probe). Any
        /// other request without the token is 401, before route resolution, so an unauthenticated caller
        /// learns nothing about which routes exist.</item>
        /// <item>Route -> 404: only the six fixed POST routes of <see cref="OpForPost"/> plus
        /// <c>POST /core/{name}</c> with a valid name (<see cref="CoreOpForPath"/>), matched on
        /// <paramref name="absolutePath"/>, which the transport takes from
        /// <see cref="CanonicalPath"/>(<c>RawUrl</c>).</item>
        /// <item>Content-Type -> 415: media type (text before the first ';', trimmed) must be
        /// <c>application/json</c>.</item>
        /// </list>
        /// Note on the wire: the listener joins a duplicated header into ONE comma-separated value, so a
        /// duplicated token arrives as <c>"a, b"</c> (count 1) and is rejected because that text is not the
        /// secret; and it trims leading/trailing spaces and tabs of a header value before this method
        /// sees it. The no-trim rule applies to what this method receives.
        /// </summary>
        public static HttpDecision Evaluate(
            string method,
            string absolutePath,
            int boundPort,
            IReadOnlyList<string>? hostValues,
            IReadOnlyList<string>? originValues,
            IReadOnlyList<string>? tokenValues,
            string? contentType,
            SessionSecret secret)
        {
            if (secret == null)
            {
                throw new ArgumentNullException(nameof(secret));
            }

            if (!HostAllowed(hostValues, boundPort))
            {
                return Reject(400, ErrorCodes.Denied, "bad Host header");
            }

            if (originValues != null && originValues.Count >= 1)
            {
                return Reject(403, ErrorCodes.Denied, "cross-origin requests are refused");
            }

            bool authed = tokenValues != null && tokenValues.Count == 1 && secret.Matches(tokenValues[0]);

            if (IsPing(method, absolutePath))
            {
                return new HttpDecision(authed ? HttpAction.PingFull : HttpAction.PingMinimal, 200, string.Empty, string.Empty, null);
            }

            if (!authed)
            {
                return Reject(401, ErrorCodes.Unauthorized, "missing or invalid " + SessionSecret.HeaderName);
            }

            string? op = string.Equals(method, "POST", StringComparison.Ordinal) ? OpForPost(absolutePath) : null;
            if (op == null)
            {
                return Reject(404, ErrorCodes.Exception, UnknownRouteMessage);
            }

            if (!IsJsonMediaType(contentType))
            {
                return Reject(415, ErrorCodes.Exception, "Content-Type must be application/json");
            }

            return new HttpDecision(HttpAction.Dispatch, 200, string.Empty, string.Empty, op);
        }

        private static HttpDecision Reject(int status, string code, string message) =>
            new HttpDecision(HttpAction.Reject, status, code, message, null);

        private static bool HostAllowed(IReadOnlyList<string>? hostValues, int boundPort)
        {
            if (boundPort <= 0 || hostValues == null || hostValues.Count != 1)
            {
                return false;
            }

            string? host = hostValues[0];
            if (host == null)
            {
                return false;
            }

            string p = boundPort.ToString(CultureInfo.InvariantCulture);
            return string.Equals(host, "127.0.0.1:" + p, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(host, "localhost:" + p, StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsJsonMediaType(string? contentType)
        {
            if (string.IsNullOrEmpty(contentType))
            {
                return false;
            }

            string media = contentType!;
            int semi = media.IndexOf(';');
            if (semi >= 0)
            {
                media = media.Substring(0, semi);
            }

            return string.Equals(media.Trim(), "application/json", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Strips one trailing slash from a non-root path; null/empty become empty.</summary>
        private static string Normalize(string? absolutePath)
        {
            if (string.IsNullOrEmpty(absolutePath))
            {
                return string.Empty;
            }

            var path = absolutePath!;
            if (path.Length > 1 && path[path.Length - 1] == '/')
            {
                path = path.Substring(0, path.Length - 1);
            }

            return path;
        }
    }
}
