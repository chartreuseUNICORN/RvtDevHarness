using System;
using System.Diagnostics;
using System.Net;
using System.Reflection;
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
            "This server drives a live, human-owned Autodesk Revit session through the rvtharness dev harness: you can " +
            "build and hot-reload add-in code, read the model with revit_query, and change it with revit_eval or revit_run. " +
            "Anything that can modify the model is behind a gate only the human can open by clicking \"Open Gate\" on the " +
            "RvtDevHarness ribbon inside Revit - there is no way to open it from here, so on exit code 8 tell the user to " +
            "open the gate instead of retrying. Every tool result carries structuredContent.exitCode with the rvtharness " +
            "CLI meaning (0 ok; 2 no Revit; 3 no shim; 5 busy/timeout; 7 usage or preflight refusal; 8 gate closed; 9 core " +
            "contract mismatch; 10 unauthorized - the session token was missing or rejected, so tell the user to update the " +
            "CLI and shim together instead of retrying; 11 no Python host); read it before interpreting the text.";

        /// <summary>
        /// Composes the web application. <paramref name="portOverride"/> (0 for "any free loopback port")
        /// lets a test bind without racing the configured port.
        /// </summary>
        public static WebApplication Build(ServeOptions options, CliToolRunner runner, ResourcePaths paths, int? portOverride = null)
        {
            var port = portOverride ?? options.Port;

            var builder = WebApplication.CreateBuilder(new string[0]);

            builder.Configuration["AllowedHosts"] = "127.0.0.1;localhost";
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
        /// Runs the server to completion. Returns non-zero promptly - without retrying - when the port
        /// cannot be bound, because the shim's launcher relies on that to move to the next port.
        /// </summary>
        public static int Run(ServeOptions options)
        {
            try
            {
                var runner = new CliToolRunner(CliToolRunner.CreateProductionEnvironment, options.Repo, McpAuditLog.CreateDefault());
                var paths = ResourcePaths.CreateDefault(options.Repo);
                var app = Build(options, runner, paths);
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
