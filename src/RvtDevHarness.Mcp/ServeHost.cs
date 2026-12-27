using System;
using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.HostFiltering;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using RvtDevHarness.Cli;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Mcp
{
    /// <summary>
    /// Builds and runs the loopback Streamable-HTTP MCP server. Everything external is injected
    /// (<see cref="CliToolRunner"/>, <see cref="ResourcePaths"/>, the port) so the whole host can be stood
    /// up in-process by a test.
    /// </summary>
    public static class ServeHost
    {
        /// <summary>The MCP server name both transports advertise; the stdio bridge must not differ from it.</summary>
        public const string ServerName = "rvtharness";

        /// <summary>
        /// Shared with <see cref="StdioHost"/> so the bridged and direct surfaces describe the harness - and
        /// its human-only gate - identically. The bridge appends one sentence about the not-active case.
        /// </summary>
        public const string ServerInstructions =
            "This server drives a live, human-owned Autodesk Revit session: read the model with revit_query, change it with " +
            "revit_eval or revit_run, look up the Revit API with revit_api, and build and hot-reload add-in code. " +
            "To show something in the view, use revit_show, revit_overlay or revit_analysis instead of writing code. " +
            "Several Revit sessions can be open: call harness_sessions first, pick the one the user means by its window title or " +
            "year, and pass its id as 'session' on every call. " +
            "Model changes are behind a gate only the user can open, by clicking 'Gate CLOSED' on the RvtDevHarness ribbon; " +
            "there is no way to open it from here. " +
            "Every result has ok, output and exitCode. On failure, error.name says what went wrong, error.retry says whether " +
            "calling again can help (after_fix, after_user: the user must act first, later) and next says what to do. " +
            "If truncated is true, read the rest with harness_result. " +
            "Exit codes: 0 ok; 1 failed; 2 no Revit; 3 no shim; 4 shim stale; 5 busy or timed out (a dialog may be open in " +
            "Revit); 6 stale load; 7 bad arguments or refused code; 8 gate closed; 9 core contract mismatch; 10 unauthorized " +
            "(CLI and shim are different builds); 11 no Python host.";

        /// <summary>
        /// The environment variable the shim's ribbon launcher puts the session token in (WP-1.3c). Mirrors
        /// <c>McpServerLauncher.TokenEnvVar</c> (shim) and <c>SessionToken.EnvVarName</c> (CLI).
        /// </summary>
        public const string TokenEnvVar = "RVTHARNESS_TOKEN";

        /// <summary>The one 401 body: identical for a missing, wrong, malformed or duplicated header, so there is no oracle.</summary>
        private const string UnauthorizedBody = "Unauthorized: bearer token required.";

        private const string BearerPrefix = "Bearer ";

        /// <summary>
        /// Reads the session token from <see cref="TokenEnvVar"/>. Valid only when it is exactly 64 characters, each
        /// in <c>[0-9a-f]</c> (ordinal). <paramref name="token"/> is the value when valid, else <c>""</c>. Never throws
        /// on bad input and never echoes the value.
        /// </summary>
        public static bool TryReadToken(Func<string, string?> getEnv, out string token)
        {
            token = string.Empty;
            if (getEnv == null)
            {
                return false;
            }

            var value = getEnv(TokenEnvVar);
            if (value == null || value.Length != 64)
            {
                return false;
            }

            foreach (var c in value)
            {
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
                {
                    return false;
                }
            }

            token = value;
            return true;
        }

        /// <summary>
        /// True only for exactly <c>"Bearer " + token</c>: case-sensitive scheme, exactly one space, no padding
        /// (stricter than RFC 7235 on purpose - the bridge sends exactly this). The length check compares against a
        /// public constant, and the value comparison is <see cref="CryptographicOperations.FixedTimeEquals"/>.
        /// </summary>
        public static bool BearerMatches(string? headerValue, byte[] expected)
        {
            if (headerValue == null || expected == null || expected.Length == 0)
            {
                return false;
            }

            if (headerValue.Length != BearerPrefix.Length + expected.Length ||
                !headerValue.StartsWith(BearerPrefix, StringComparison.Ordinal))
            {
                return false;
            }

            var candidate = Encoding.UTF8.GetBytes(headerValue.Substring(BearerPrefix.Length));
            if (candidate.Length != expected.Length)
            {
                return false;
            }

            return CryptographicOperations.FixedTimeEquals(candidate, expected);
        }

        /// <summary>
        /// Composes the web application. <paramref name="bearerToken"/> is the session token every request except
        /// <c>GET /healthz</c> must present as <c>Authorization: Bearer &lt;token&gt;</c>; null (or anything that is not
        /// 64 lower-case hex) means "refuse everything", <c>/healthz</c> included. <paramref name="portOverride"/>
        /// (0 for "any free loopback port") lets a test bind without racing the configured port.
        /// </summary>
        public static WebApplication Build(ServeOptions options, CliToolRunner runner, ResourcePaths paths, string? bearerToken, int? portOverride = null, SessionListing? sessions = null)
        {
            // Captured ONLY by the Bearer middleware's closure below: never registered in DI, never passed to a
            // logger, and the copy CreateBuilder imports from the environment into IConfiguration is overwritten
            // with null right after (the process environment itself keeps the variable for the in-process CLI
            // fallback).
            var expected = bearerToken != null && TryReadToken(_ => bearerToken, out var validToken)
                ? Encoding.ASCII.GetBytes(validToken)
                : null;

            var port = portOverride ?? options.Port;

            var builder = WebApplication.CreateBuilder(new string[0]);

            builder.Configuration["AllowedHosts"] = "127.0.0.1;localhost";
            builder.Configuration[TokenEnvVar] = null;
            builder.WebHost.ConfigureKestrel(k =>
            {
                k.Listen(IPAddress.Loopback, port);
                k.Limits.MaxRequestBodySize = 1024 * 1024; // 1 MiB
            });

            // Logging goes to stderr only: the shim's launcher reads nothing from stdout, and a future stdio
            // bridge needs stdout kept clean for the MCP framing. The shim forwards every stderr line it reads
            // from this process into shim.clef as "mcp: ...", so ASP.NET Core's per-request logging would put
            // ~8 Info lines in the shim log for every /healthz poll the launcher makes; the framework's own
            // hosting/request categories are therefore filtered to Warning while everything else - notably
            // ModelContextProtocol and RvtDevHarness.Mcp - stays at the default Information.
            builder.Logging.ClearProviders();
            builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
            builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
            builder.Logging.AddFilter("Microsoft.Hosting", LogLevel.Warning);

            // Belt-and-braces over the AllowedHosts configuration above: a Host header naming anything but
            // loopback is rejected by the host-filtering middleware with 400.
            builder.Services.PostConfigure<HostFilteringOptions>(o =>
            {
                o.AllowedHosts = new[] { "127.0.0.1", "localhost" };
                o.AllowEmptyHosts = false;
            });

            builder.Services.AddSingleton(runner);
            builder.Services.AddSingleton(paths);
            builder.Services.AddSingleton(sessions ?? new SessionListing(SessionDirectory.CreateDefault()));
            builder.Services.AddSingleton(RevitApiLookup.CreateDefault(options.Repo, options.RevitPid > 0 ? options.RevitPid : (int?)null));
            builder.Services.AddSingleton(options);
            builder.Services.AddHostedService<ParentWatchdog>();

            builder.Services
                .AddMcpServer(o =>
                {
                    o.ServerInfo = new ModelContextProtocol.Protocol.Implementation
                    {
                        Name = ServerName,
                        Version = ServerVersion(),
                    };
                    o.ServerInstructions = ServerInstructions;
                })
                .WithHttpTransport(t => t.Stateless = true)
                .WithTools<HarnessTools>()
                .WithTools<DocumentTools>()
                .WithTools<VisualizationTools>()
                .WithTools<RevitApiTool>()
                .WithTools<ResultTool>()
                .WithRequestFilters(f => f.AddCallToolFilter(RefuseUnknownArguments(runner.PinnedPid)))
                .WithResources<HarnessResources>();

            var app = builder.Build();

            // Host-port check: AllowedHosts entries are name-only (port excluded), so the host-filtering
            // middleware above cannot enforce the port. Learn the bound port from the live connection, not
            // the `port` local, since portOverride: 0 leaves `port` at 0 in tests.
            app.Use(async (context, next) =>
            {
                var hostPort = context.Request.Host.Port;
                if (hostPort is null || hostPort.Value != context.Connection.LocalPort)
                {
                    context.Response.StatusCode = StatusCodes.Status400BadRequest;
                    await context.Response.WriteAsync("Bad Request: Host port mismatch.");
                    return;
                }

                await next(context);
            });

            // DNS-rebinding defence for browser-hosted clients: a cross-origin page can reach loopback, so
            // refuse any request carrying an Origin header at all.
            app.Use(async (context, next) =>
            {
                var origin = context.Request.Headers["Origin"].ToString();
                if (!string.IsNullOrEmpty(origin))
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    await context.Response.WriteAsync("Forbidden: cross-origin request.");
                    return;
                }

                await next(context);
            });

            // Bearer (WP-1.3c): after the Host/Origin refusals (a browser page or a rebinding attempt is refused
            // whatever it sends) and BEFORE the Content-Type check, routing and any body read, so an
            // unauthenticated caller learns nothing about routes. The one exempt route is an exact GET /healthz
            // (the shim launcher's header-less liveness probe; its body is only {"ok":true}), and only when a
            // token is configured. The 401 body is a constant and never echoes the supplied value.
            app.Use(async (context, next) =>
            {
                if (expected != null &&
                    HttpMethods.IsGet(context.Request.Method) &&
                    string.Equals(context.Request.Path.Value, "/healthz", StringComparison.OrdinalIgnoreCase))
                {
                    await next(context);
                    return;
                }

                if (expected == null || !BearerMatches(context.Request.Headers["Authorization"].ToString(), expected))
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    context.Response.Headers["WWW-Authenticate"] = "Bearer";
                    await context.Response.WriteAsync(UnauthorizedBody);
                    return;
                }

                await next(context);
            });

            // POST /mcp must be JSON: reject anything else with 415 before it reaches the MCP handler.
            // Segment-prefix match, not path equality: routing also sends /mcp/ and /MCP/ to MapMcp("/mcp"),
            // and the SDK's own check accepts any +json media type, so an equality test is bypassable.
            app.Use(async (context, next) =>
            {
                if (HttpMethods.IsPost(context.Request.Method) &&
                    context.Request.Path.StartsWithSegments("/mcp", StringComparison.OrdinalIgnoreCase))
                {
                    var mediaType = context.Request.ContentType?.Split(';')[0].Trim();
                    if (!string.Equals(mediaType, "application/json", StringComparison.OrdinalIgnoreCase))
                    {
                        context.Response.StatusCode = StatusCodes.Status415UnsupportedMediaType;
                        await context.Response.WriteAsync("Unsupported Media Type: application/json required.");
                        return;
                    }
                }

                await next(context);
            });

            app.MapMcp("/mcp");

            app.MapGet("/healthz", () => Results.Json(new
            {
                ok = true,
            }));

            return app;
        }

        /// <summary>
        /// Refuses a call with an argument its tool does not have. The SDK drops one silently, so a misspelled
        /// <c>session</c>, or a <c>pid</c> from before sessions had ids, would run in a Revit the caller did not mean.
        /// </summary>
        private static McpRequestFilter<CallToolRequestParams, CallToolResult> RefuseUnknownArguments(int? pinnedPid) =>
            next => async (request, cancellationToken) =>
            {
                var problem = ToolArguments.Problem(
                    (request.MatchedPrimitive as McpServerTool)?.ProtocolTool, request.Params?.Arguments, pinnedPid);
                return problem == null
                    ? await next(request, cancellationToken).ConfigureAwait(false)
                    : CliToolRunner.ToCallToolResult(
                        new ToolOutcome(ExitCodes.UsageOrConfig, string.Empty, problem.Value.Message) { ErrorCode = problem.Value.Code });
            };

        /// <summary>
        /// Runs the server to completion. Returns non-zero promptly - without retrying - when the port
        /// cannot be bound, because the shim's launcher relies on that to move to the next port.
        /// </summary>
        public static int Run(ServeOptions options)
        {
            try
            {
                // No token, no server: never fall back to unauthenticated. The value is never echoed.
                if (!TryReadToken(Environment.GetEnvironmentVariable, out var token))
                {
                    Console.Error.WriteLine("rvtharness MCP server refuses to start: RVTHARNESS_TOKEN is missing or is not 64 lower-case hex characters (the ribbon launcher sets it).");
                    return ExitCodes.UsageOrConfig;
                }

                var runner = new CliToolRunner(CliToolRunner.CreateProductionEnvironment, options.Repo, McpAuditLog.CreateDefault(), SessionPin.ForServer(options.RevitPid));
                var paths = ResourcePaths.CreateDefault(options.Repo);
                var app = Build(options, runner, paths, token);
                app.Run();
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"rvtharness MCP server failed to start on 127.0.0.1:{options.Port}: {ex.Message}");
                return 1;
            }
        }

        /// <summary>The version both transports report in <c>serverInfo</c>.</summary>
        public static string ServerVersion()
        {
            return typeof(ServeHost).Assembly.GetName().Version?.ToString() ?? "0.0.0";
        }
    }

    /// <summary>
    /// Ties the server's lifetime to Revit's: when the owning Revit process is gone, this server has
    /// nothing to serve, so it shuts itself down rather than lingering as an orphan.
    /// </summary>
    public sealed class ParentWatchdog : BackgroundService
    {
        private static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);

        private readonly ServeOptions _options;
        private readonly IHostApplicationLifetime _lifetime;
        private readonly ILogger<ParentWatchdog> _log;

        public ParentWatchdog(ServeOptions options, IHostApplicationLifetime lifetime, ILogger<ParentWatchdog> log)
        {
            _options = options;
            _lifetime = lifetime;
            _log = log;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (_options.RevitPid <= 0)
            {
                return;
            }

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(Interval, stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                if (!ParentAlive(_options.RevitPid))
                {
                    _log.LogInformation("Revit process {Pid} is gone; stopping the MCP server.", _options.RevitPid);
                    _lifetime.StopApplication();
                    return;
                }
            }
        }

        private static bool ParentAlive(int pid)
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                return !process.HasExited;
            }
            catch (ArgumentException)
            {
                return false;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }
    }
}
