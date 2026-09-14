using System;
using System.Globalization;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Shim
{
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
    /// * Matching is ordinal and case-sensitive apart from a tolerated trailing slash; anything else
    ///   falls through to "unknown route" rather than being guessed at.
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

        /// <summary>
        /// The op a POST to <paramref name="absolutePath"/> dispatches as, or null when the path is not
        /// one of the six dispatch routes. A trailing slash is tolerated; matching is otherwise
        /// ordinal and case-sensitive.
        ///
        /// This is an explicit ALLOW-LIST, not a pattern. <c>/core/reload</c> (the kernel/core split) and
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
                default: return null;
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
        /// </summary>
        public static bool RequiresRunPayload(string? op) =>
            !string.Equals(op, Ops.PreviewClear, StringComparison.Ordinal);

        /// <summary>True for <c>GET /ping</c> (and <c>GET /ping/</c>) only.</summary>
        public static bool IsPing(string method, string absolutePath) =>
            string.Equals(method, "GET", StringComparison.Ordinal) &&
            string.Equals(Normalize(absolutePath), "/ping", StringComparison.Ordinal);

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
