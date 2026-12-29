using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Threading;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Shim
{
    /// <summary>What the ribbon needs to know about the MCP server child process.</summary>
    public enum McpServerStatus
    {
        /// <summary>The configured executable is not on disk (<c>rvtharness install-mcp</c> has not run).</summary>
        NotInstalled,

        /// <summary>Installed, but no child is running right now.</summary>
        Stopped,

        /// <summary>A child process is alive and answered <c>/healthz</c>.</summary>
        Running,
    }

    /// <summary>
    /// The launcher's view of the spawned process. An interface rather than <see cref="Process"/> so the
    /// start/retry/health/stop decisions are unit-testable without spawning anything.
    /// </summary>
    public interface IChildProcess
    {
        /// <summary>True once the child has exited (and true, conservatively, if that cannot be read).</summary>
        bool HasExited { get; }

        /// <summary>The child's exit code once it has exited; null while it runs or when unreadable.</summary>
        int? ExitCode { get; }

        /// <summary>Terminates the child. Never throws.</summary>
        void Kill();

        /// <summary>Waits up to <paramref name="ms"/> for the child to exit; true when it did.</summary>
        bool WaitForExit(int ms);
    }

    /// <summary>
    /// Starts and stops the out-of-process RvtDevHarness MCP server, and publishes its loopback port in
    /// the session stamp so the MCP stdio bridge and <c>rvtharness status</c> can find it.
    ///
    /// SECURITY — human-controlled only (ribbon click or the human's startup.json), and deliberately outside every request path:
    /// <list type="bullet">
    /// <item>Nothing reaches this class over a transport. <c>ShimApp.RouteRequest</c> answers <c>ping</c>
    /// and <c>core-reload</c> itself and hands every other op to the core; neither the kernel router, the
    /// transports (<c>HttpServer</c>/<c>PipeServer</c>) nor <c>KernelServices</c> exposes the launcher, so
    /// there is no protocol op — present or future-shaped — that can start, stop or reconfigure it. The
    /// ONLY callers are <see cref="ToggleMcpServerCommand"/>, a manifest-loaded ribbon button like the gate and
    /// save/sync-guard controls, and <c>ShimApp</c>, which starts it at most once per Revit start when the
    /// human's startup.json sets <c>mcpAutoStart</c>.</item>
    /// <item>The child is a SEPARATE process with no harness privileges. It cannot open the transaction
    /// gate, lift the save/sync guard, or reach <c>CommandInvoker</c>; it talks to this Revit session
    /// through the same loopback listeners as the CLI, so every rail (<c>TransactionGate</c>,
    /// <c>SaveSyncGuard</c>, <c>QuerySandbox</c>, <c>RailSnapshot</c>) applies to its requests unchanged.
    /// Starting it therefore grants no capability the CLI did not already have.</item>
    /// <item>The one attacker-interesting input is <see cref="McpLauncherConfig"/>'s <c>mcp.json</c>, which
    /// names the executable; it is validated there and acted on only by a human click or that one startup.json auto-start.</item>
    /// <item>The session token reaches the child ONLY through its environment block
    /// (<see cref="ApplyChildEnvironment"/>, variable <see cref="TokenEnvVar"/>); it is never on argv, in
    /// any log line, in <c>mcp.json</c> or in the session stamp. Without a well-formed session secret
    /// <see cref="Start"/> fails closed and spawns nothing (WP-1.3c-i).</item>
    /// </list>
    ///
    /// Headless-safe and Revit-free (link-compiled into the unit tests): no dialogs, no Revit types, every
    /// failure logged through the injected log and swallowed. <see cref="Start"/> and <see cref="Stop"/>
    /// are called on the UI thread and serialize on one lock; <see cref="Start"/> blocks for up to
    /// <see cref="HealthTimeoutMs"/> while it waits for the child to answer.
    /// </summary>
    public sealed class McpServerLauncher
    {
        /// <summary>How many consecutive ports from <see cref="McpLauncherConfig.BasePort"/> may be tried.</summary>
        public const int PortProbeSpan = 50;

        /// <summary>How many times a start is retried on a different port after the child exits immediately.</summary>
        public const int StartAttempts = 3;

        /// <summary>Gap between <c>/healthz</c> polls.</summary>
        public const int HealthPollIntervalMs = 200;

        /// <summary>How long a freshly started child gets to answer <c>/healthz</c>.</summary>
        public const int HealthTimeoutMs = 5000;

        /// <summary>How long <see cref="Stop"/> waits for a killed child to actually go away.</summary>
        public const int StopWaitMs = 2000;

        /// <summary>
        /// The environment variable that carries the session token to the <c>serve</c> child. Mirrors
        /// <c>ServeHost.TokenEnvVar</c> (Mcp, WP-1.3c-ii) and <c>SessionToken.EnvVarName</c> (Cli); the
        /// literal is pinned by a unit test.
        /// </summary>
        public const string TokenEnvVar = "RVTHARNESS_TOKEN";

        private readonly object _gate = new object();

        private readonly McpLauncherConfig _config;
        private readonly int _revitPid;
        private readonly SessionStamp _stamp;
        private readonly Func<int, bool> _portIsFree;
        private readonly Func<string, string, string, IChildProcess?> _startProcess;
        private readonly Func<int, bool> _healthOk;
        private readonly Func<string, bool> _fileExists;
        private readonly Action<string, Exception?> _log;
        private readonly Func<string?> _tokenSource;
        private readonly Func<int, int, bool> _sleep;

        private IChildProcess? _child;
        private int _port;

        /// <summary>
        /// Every external effect is a seam so the whole start/retry/health/stop decision tree can be
        /// exercised without a real process, a real port, or a real HTTP call.
        /// </summary>
        /// <param name="config">Where the exe lives and which port range it may use.</param>
        /// <param name="revitPid">This Revit session's pid, passed to the child as <c>--pid</c>.</param>
        /// <param name="stamp">The session stamp whose <c>mcpPort</c> is published/cleared.</param>
        /// <param name="portIsFree">True when nothing is listening on that loopback port.</param>
        /// <param name="startProcess">
        /// (exePath, arguments, token) =&gt; the started child, or null when it could not start. The token
        /// is for the child's environment block ONLY (<see cref="ApplyChildEnvironment"/>); it is never
        /// part of <c>arguments</c>.
        /// </param>
        /// <param name="healthOk">True when <c>GET http://127.0.0.1:{port}/healthz</c> answered 200.</param>
        /// <param name="fileExists">Existence test for <see cref="McpLauncherConfig.ExePath"/>.</param>
        /// <param name="log">(message, exception?) sink; never allowed to throw out of here.</param>
        /// <param name="tokenSource">
        /// Returns the session token (64 lower-case hex), or null when the shim has no session secret.
        /// Read lazily inside <see cref="Start"/> only; anything other than a well-formed token makes
        /// <see cref="Start"/> fail closed. Required - there is no default that resolves a real secret.
        /// </param>
        /// <param name="sleep">
        /// (delayMs, elapsedMs) =&gt; keep waiting? Used between health polls. Null wires
        /// <see cref="Thread.Sleep(int)"/>; a test returns false to cut the wait short, which the launcher
        /// treats exactly like the health timeout expiring.
        /// </param>
        public McpServerLauncher(
            McpLauncherConfig config,
            int revitPid,
            SessionStamp stamp,
            Func<int, bool> portIsFree,
            Func<string, string, string, IChildProcess?> startProcess,
            Func<int, bool> healthOk,
            Func<string, bool> fileExists,
            Action<string, Exception?> log,
            Func<string?> tokenSource,
            Func<int, int, bool>? sleep = null)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _revitPid = revitPid;
            _stamp = stamp ?? throw new ArgumentNullException(nameof(stamp));
            _portIsFree = portIsFree ?? throw new ArgumentNullException(nameof(portIsFree));
            _startProcess = startProcess ?? throw new ArgumentNullException(nameof(startProcess));
            _healthOk = healthOk ?? throw new ArgumentNullException(nameof(healthOk));
            _fileExists = fileExists ?? throw new ArgumentNullException(nameof(fileExists));
            _log = log ?? throw new ArgumentNullException(nameof(log));
            _tokenSource = tokenSource ?? throw new ArgumentNullException(nameof(tokenSource));
            _sleep = sleep ?? DefaultSleep;
        }

        /// <summary>The config this launcher was built with (diagnostics only).</summary>
        public McpLauncherConfig Config => _config;

        /// <summary>
        /// <see cref="McpServerStatus.NotInstalled"/> when the configured exe is missing,
        /// <see cref="McpServerStatus.Running"/> when a live child is held, otherwise
        /// <see cref="McpServerStatus.Stopped"/>. Never throws.
        /// </summary>
        public McpServerStatus Status
        {
            get
            {
                lock (_gate)
                {
                    if (!Installed())
                    {
                        return McpServerStatus.NotInstalled;
                    }

                    return IsRunningUnlocked() ? McpServerStatus.Running : McpServerStatus.Stopped;
                }
            }
        }

        /// <summary>
        /// True while a started child is alive. Independent of <see cref="Status"/>'s install check on
        /// purpose: a child that outlived its own executable must still be stoppable from the ribbon.
        /// </summary>
        public bool IsRunning
        {
            get
            {
                lock (_gate)
                {
                    return IsRunningUnlocked();
                }
            }
        }

        /// <summary>The loopback port the running child answers on; 0 when nothing is running.</summary>
        public int Port
        {
            get
            {
                lock (_gate)
                {
                    return IsRunningUnlocked() ? _port : 0;
                }
            }
        }

        /// <summary>
        /// Starts the MCP server and waits for it to answer <c>/healthz</c>. Picks the first free port in
        /// <c>[BasePort, BasePort + <see cref="PortProbeSpan"/>)</c>, and retries up to
        /// <see cref="StartAttempts"/> times on a later port when the child exits immediately (which is
        /// what losing a port race looks like from here). Returns true when a child is up and the port has
        /// been published to the session stamp; false — always logged, never thrown — otherwise.
        /// Idempotent: a second call while running is a no-op that returns true.
        /// </summary>
        public bool Start()
        {
            lock (_gate)
            {
                try
                {
                    if (!Installed())
                    {
                        Log("MCP server exe not found at " + _config.ExePath + "; run `rvtharness install-mcp`", null);
                        return false;
                    }

                    if (IsRunningUnlocked())
                    {
                        Log("MCP server: already running on 127.0.0.1:" + Text(_port) + "; nothing to do.", null);
                        return true;
                    }

                    // Fail closed before anything external happens: no port probed, nothing spawned, no
                    // stamp written. The token stays in this local; it is never logged or put in argv.
                    var token = ReadToken(out var tokenProblem);
                    if (token == null)
                    {
                        Log("MCP server: no usable session secret (" + tokenProblem + "); not started - fail closed.", null);
                        return false;
                    }

                    var offset = 0;
                    for (var attempt = 1; attempt <= StartAttempts; attempt++)
                    {
                        var port = FindFreePort(offset);
                        if (port == 0)
                        {
                            Log("MCP server: no free loopback port in " + Text(_config.BasePort) + "-" +
                                Text(_config.BasePort + PortProbeSpan - 1) + "; not started.", null);
                            return false;
                        }

                        // Whatever happens on this port, the next attempt starts above it.
                        offset = port - _config.BasePort + 1;

                        var arguments = BuildArguments(port);
                        IChildProcess? child;
                        try
                        {
                            child = _startProcess(_config.ExePath, arguments, token);
                        }
                        catch (Exception ex)
                        {
                            Log("MCP server: starting '" + _config.ExePath + " " + arguments + "' threw.", ex);
                            return false;
                        }

                        if (child == null)
                        {
                            Log("MCP server: '" + _config.ExePath + " " + arguments + "' did not start.", null);
                            return false;
                        }

                        switch (AwaitHealthy(child, port))
                        {
                            case StartOutcome.Healthy:
                                _child = child;
                                _port = port;
                                PublishStampPort(port);
                                Log("MCP server started on 127.0.0.1:" + Text(port) + " (revit pid " + Text(_revitPid) + ")", null);
                                return true;

                            case StartOutcome.ExitedEarly:
                                Log("MCP server exited immediately on port " + Text(port) + " (exit code " +
                                    ExitCodeText(child) + "); attempt " + Text(attempt) + " of " + Text(StartAttempts) + ".", null);
                                continue;

                            default:
                                SafeKill(child);
                                Log("MCP server on port " + Text(port) + " did not answer /healthz within " +
                                    Text(HealthTimeoutMs) + " ms; killed it.", null);
                                return false;
                        }
                    }

                    Log("MCP server: every one of " + Text(StartAttempts) + " attempts exited immediately; not started.", null);
                    return false;
                }
                catch (Exception ex)
                {
                    Log("MCP server: Start failed.", ex);
                    return false;
                }
            }
        }

        /// <summary>
        /// Kills the child (if any), waits <see cref="StopWaitMs"/> for it to go, and ALWAYS clears
        /// <c>mcpPort</c> in the session stamp — a stale port in the stamp would send the stdio bridge at
        /// whatever binds that port next. Idempotent; never throws.
        /// </summary>
        public void Stop()
        {
            lock (_gate)
            {
                try
                {
                    var child = _child;
                    var port = _port;
                    _child = null;
                    _port = 0;

                    if (child == null)
                    {
                        Log("MCP server: nothing running to stop.", null);
                    }
                    else if (SafeHasExited(child))
                    {
                        Log("MCP server on 127.0.0.1:" + Text(port) + " had already exited.", null);
                    }
                    else
                    {
                        SafeKill(child);
                        var exited = SafeWaitForExit(child, StopWaitMs);
                        Log("MCP server on 127.0.0.1:" + Text(port) + " stopped" +
                            (exited ? "." : " (it did not exit within " + Text(StopWaitMs) + " ms)."), null);
                    }
                }
                catch (Exception ex)
                {
                    Log("MCP server: Stop failed.", ex);
                }
                finally
                {
                    ClearStampPort();
                }
            }
        }

        /// <summary>
        /// Wires the production implementations: the loopback port probe reuses
        /// <see cref="HttpPortProbe"/> (bind-and-release, so nothing is held when the child binds),
        /// the child is a redirected <see cref="Process"/>, health is an <c>HttpWebRequest</c> with a
        /// one-second timeout, and logging goes to <see cref="ShimLog"/>. <paramref name="secret"/> is the
        /// shim's session secret, null when it could not be published at startup (then every
        /// <see cref="Start"/> fails closed); it is revealed lazily, only inside <see cref="Start"/>.
        /// </summary>
        public static McpServerLauncher CreateDefault(McpLauncherConfig config, int revitPid, SessionStamp stamp, SessionSecret? secret) =>
            new McpServerLauncher(
                config,
                revitPid,
                stamp,
                DefaultPortIsFree,
                (exePath, arguments, token) => StartRealProcess(exePath, arguments, token, DefaultLog),
                DefaultHealthOk,
                File.Exists,
                DefaultLog,
                () => secret?.Reveal());

        /// <summary>
        /// Puts the session token into the child's environment block and nothing else: no other variable
        /// is added or removed, and an inherited <see cref="TokenEnvVar"/> is overwritten. Refuses a
        /// shell-executed start, for which the environment block would not apply. The exception text is
        /// constant and never carries the token.
        /// </summary>
        internal static void ApplyChildEnvironment(ProcessStartInfo startInfo, string token)
        {
            if (startInfo == null)
            {
                throw new ArgumentNullException(nameof(startInfo));
            }

            if (startInfo.UseShellExecute)
            {
                throw new InvalidOperationException("The MCP child must start with UseShellExecute=false so its environment block applies.");
            }

            startInfo.EnvironmentVariables[TokenEnvVar] = token;
        }

        /// <summary>
        /// The child's start info, built without spawning anything: no shell, no window, both streams
        /// redirected, and the session token placed in the environment block by
        /// <see cref="ApplyChildEnvironment"/> (never in <paramref name="arguments"/>). The only builder
        /// <see cref="StartRealProcess"/> uses, so the environment wiring is unit-testable.
        /// </summary>
        internal static ProcessStartInfo CreateStartInfo(string exePath, string arguments, string token)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            ApplyChildEnvironment(startInfo, token);
            return startInfo;
        }

        private enum StartOutcome
        {
            Healthy,
            ExitedEarly,
            TimedOut,
        }

        /// <summary>
        /// The token from the injected source when it is well formed; null (fail closed) when the source
        /// returns nothing, something malformed, or throws. It does not log: <paramref name="reason"/> is
        /// a short constant-shaped text for the caller's ONE fail-closed log line ("none available",
        /// "malformed", or "reading it threw " + the exception TYPE name), empty on success. It never
        /// carries the token, the exception object or the exception message.
        /// </summary>
        private string? ReadToken(out string reason)
        {
            string? token;
            try
            {
                token = _tokenSource();
            }
            catch (Exception ex)
            {
                reason = "reading it threw " + ex.GetType().Name;
                return null;
            }

            if (token == null)
            {
                reason = "none available";
                return null;
            }

            if (!IsWellFormedToken(token))
            {
                reason = "malformed";
                return null;
            }

            reason = string.Empty;
            return token;
        }

        /// <summary>Exactly 64 characters of <c>[0-9a-f]</c> (ordinal; no regex).</summary>
        private static bool IsWellFormedToken(string? s)
        {
            if (s == null || s.Length != 64)
            {
                return false;
            }

            for (var i = 0; i < s.Length; i++)
            {
                var c = s[i];
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
                {
                    return false;
                }
            }

            return true;
        }

        private bool Installed()
        {
            try
            {
                return !string.IsNullOrEmpty(_config.ExePath) && _fileExists(_config.ExePath);
            }
            catch (Exception ex)
            {
                Log("MCP server: could not test for '" + _config.ExePath + "'; treating it as not installed.", ex);
                return false;
            }
        }

        /// <summary>Caller holds <see cref="_gate"/>. Prunes a child that has exited on its own.</summary>
        private bool IsRunningUnlocked()
        {
            var child = _child;
            if (child == null)
            {
                return false;
            }

            if (SafeHasExited(child))
            {
                _child = null;
                _port = 0;
                return false;
            }

            return true;
        }

        private int FindFreePort(int offset)
        {
            var start = _config.BasePort + (offset < 0 ? 0 : offset);
            var end = _config.BasePort + PortProbeSpan;

            for (var port = start; port < end; port++)
            {
                if (port < 1 || port > 65535)
                {
                    break;
                }

                bool free;
                try
                {
                    free = _portIsFree(port);
                }
                catch (Exception ex)
                {
                    Log("MCP server: probing port " + Text(port) + " threw; treating it as busy.", ex);
                    free = false;
                }

                if (free)
                {
                    return port;
                }
            }

            return 0;
        }

        /// <summary>
        /// The child's command line. <c>--repo</c> is quoted, and a repo carrying a quote character was
        /// already refused by <see cref="McpLauncherConfig"/>; this re-checks rather than trusting that,
        /// because the config object is settable.
        /// </summary>
        private string BuildArguments(int port)
        {
            var arguments = "serve --port " + Text(port) + " --pid " + Text(_revitPid);

            var repo = _config.Repo;
            if (string.IsNullOrEmpty(repo))
            {
                return arguments;
            }

            if (repo!.IndexOf('"') >= 0)
            {
                Log("MCP server: the configured repo contains a quote character; starting without --repo.", null);
                return arguments;
            }

            return arguments + " --repo \"" + repo + "\"";
        }

        private StartOutcome AwaitHealthy(IChildProcess child, int port)
        {
            var elapsed = 0;
            while (elapsed < HealthTimeoutMs)
            {
                if (SafeHasExited(child))
                {
                    return StartOutcome.ExitedEarly;
                }

                if (SafeHealthOk(port))
                {
                    return StartOutcome.Healthy;
                }

                if (!SafeSleep(HealthPollIntervalMs, elapsed))
                {
                    break;
                }

                elapsed += HealthPollIntervalMs;
            }

            // One last look: the child may have died, or come up, during the final wait.
            if (SafeHasExited(child))
            {
                return StartOutcome.ExitedEarly;
            }

            return SafeHealthOk(port) ? StartOutcome.Healthy : StartOutcome.TimedOut;
        }

        private void PublishStampPort(int port)
        {
            try
            {
                _stamp.McpPort = port;
                _stamp.Save();
            }
            catch (Exception ex)
            {
                Log("MCP server: could not publish port " + Text(port) + " to the session stamp; " +
                    "the MCP bridge will not find it.", ex);
            }
        }

        private void ClearStampPort()
        {
            try
            {
                _stamp.McpPort = 0;
                _stamp.Save();
            }
            catch (Exception ex)
            {
                Log("MCP server: could not clear mcpPort in the session stamp.", ex);
            }
        }

        private bool SafeHasExited(IChildProcess child)
        {
            try
            {
                return child.HasExited;
            }
            catch (Exception ex)
            {
                Log("MCP server: reading the child's state threw; treating it as gone.", ex);
                return true;
            }
        }

        private bool SafeHealthOk(int port)
        {
            try
            {
                return _healthOk(port);
            }
            catch (Exception)
            {
                // A health probe fails constantly while the child boots; logging every miss would bury
                // the log. The outcome (started / timed out) is logged once by the caller.
                return false;
            }
        }

        private bool SafeSleep(int delayMs, int elapsedMs)
        {
            try
            {
                return _sleep(delayMs, elapsedMs);
            }
            catch (Exception ex)
            {
                Log("MCP server: the health-poll wait threw; giving up on this attempt.", ex);
                return false;
            }
        }

        private void SafeKill(IChildProcess child)
        {
            try
            {
                child.Kill();
            }
            catch (Exception ex)
            {
                Log("MCP server: killing the child threw.", ex);
            }
        }

        private bool SafeWaitForExit(IChildProcess child, int ms)
        {
            try
            {
                return child.WaitForExit(ms);
            }
            catch (Exception ex)
            {
                Log("MCP server: waiting for the child to exit threw.", ex);
                return false;
            }
        }

        private string ExitCodeText(IChildProcess child)
        {
            try
            {
                var code = child.ExitCode;
                return code.HasValue ? Text(code.Value) : "unknown";
            }
            catch (Exception)
            {
                return "unknown";
            }
        }

        private void Log(string message, Exception? ex) => SafeLog(_log, message, ex);

        private static bool DefaultSleep(int delayMs, int elapsedMs)
        {
            Thread.Sleep(delayMs);
            return true;
        }

        /// <summary>
        /// Reuses <see cref="HttpPortProbe"/> for a single port. The probe can only bind-and-keep, so the
        /// listener it hands back is closed before this returns — the point is to learn whether the port
        /// is claimable, not to hold it. That leaves a small race with whatever binds next, which is why
        /// <see cref="Start"/> confirms with <c>/healthz</c> and retries on a later port.
        /// </summary>
        private static bool DefaultPortIsFree(int port)
        {
            HttpListener? listener = null;
            try
            {
                return HttpPortProbe.TryBind(() => new HttpListener(), port, 1, DefaultLog, out listener) == port;
            }
            catch (Exception ex)
            {
                DefaultLog("MCP server: probing loopback port " + Text(port) + " threw; treating it as busy.", ex);
                return false;
            }
            finally
            {
                try
                {
                    listener?.Close();
                }
                catch (Exception)
                {
                    // Already disposed by a failed Start(), or never started.
                }
            }
        }

        /// <summary>
        /// <c>GET http://127.0.0.1:{port}/healthz</c> with a one-second timeout. <c>HttpWebRequest</c> is
        /// in-box on net48 and net8 alike, which matters here: the shim must stay zero-dependency.
        /// Loopback only, no proxy, and any failure is just "not healthy yet".
        /// </summary>
        private static bool DefaultHealthOk(int port)
        {
            try
            {
#pragma warning disable SYSLIB0014 // WebRequest.Create is obsolete on net8; it is the only in-box client shared with net48.
                var request = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + Text(port) + "/healthz");
#pragma warning restore SYSLIB0014
                request.Method = "GET";
                request.Timeout = 1000;
                request.ReadWriteTimeout = 1000;
                request.Proxy = null;

                using (var response = (HttpWebResponse)request.GetResponse())
                {
                    return response.StatusCode == HttpStatusCode.OK;
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// Spawns the real child: no shell, no window, both streams redirected. stderr is forwarded to the
        /// log line by line as <c>mcp: &lt;line&gt;</c>; stdout is read and discarded, because a child
        /// whose stdout pipe fills up blocks forever. The session token goes into the child's environment
        /// block only (<see cref="ApplyChildEnvironment"/>).
        /// </summary>
        private static IChildProcess? StartRealProcess(string exePath, string arguments, string token, Action<string, Exception?> log)
        {
            var startInfo = CreateStartInfo(exePath, arguments, token);

            try
            {
                var workingDirectory = Path.GetDirectoryName(exePath);
                if (!string.IsNullOrEmpty(workingDirectory) && Directory.Exists(workingDirectory))
                {
                    startInfo.WorkingDirectory = workingDirectory!;
                }
            }
            catch (Exception ex)
            {
                SafeLog(log, "MCP server: could not resolve a working directory for '" + exePath + "'.", ex);
            }

            var process = new Process { StartInfo = startInfo };
            process.OutputDataReceived += (_, __) => { /* drained and discarded so the pipe never fills */ };
            process.ErrorDataReceived += (_, e) =>
            {
                if (!string.IsNullOrEmpty(e.Data))
                {
                    SafeLog(log, "mcp: " + e.Data, null);
                }
            };

            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            return new RealChildProcess(process, log);
        }

        private static void DefaultLog(string message, Exception? ex)
        {
            try
            {
                if (ex != null)
                {
                    ShimLog.Error(message, ex);
                }
                else
                {
                    ShimLog.Info(message);
                }
            }
            catch (Exception)
            {
                // Logging must never throw out of the launcher.
            }
        }

        private static void SafeLog(Action<string, Exception?> log, string message, Exception? ex)
        {
            try
            {
                log?.Invoke(message, ex);
            }
            catch (Exception)
            {
                // Same rule, for the injected sink.
            }
        }

        private static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);

        /// <summary>The production <see cref="IChildProcess"/>: a thin, never-throwing skin over <see cref="Process"/>.</summary>
        private sealed class RealChildProcess : IChildProcess
        {
            private readonly Process _process;
            private readonly Action<string, Exception?> _log;

            public RealChildProcess(Process process, Action<string, Exception?> log)
            {
                _process = process;
                _log = log;
            }

            public bool HasExited
            {
                get
                {
                    try
                    {
                        return _process.HasExited;
                    }
                    catch (Exception ex)
                    {
                        SafeLog(_log, "MCP server: reading the child's HasExited threw; treating it as gone.", ex);
                        return true;
                    }
                }
            }

            public int? ExitCode
            {
                get
                {
                    try
                    {
                        return _process.HasExited ? (int?)_process.ExitCode : null;
                    }
                    catch (Exception)
                    {
                        return null;
                    }
                }
            }

            public void Kill()
            {
                try
                {
                    if (!_process.HasExited)
                    {
                        // Kill() only - Kill(bool entireProcessTree) does not exist on net48.
                        _process.Kill();
                    }
                }
                catch (Exception ex)
                {
                    SafeLog(_log, "MCP server: killing the child threw.", ex);
                }
            }

            public bool WaitForExit(int ms)
            {
                bool exited;
                try
                {
                    exited = _process.WaitForExit(ms);
                }
                catch (Exception ex)
                {
                    SafeLog(_log, "MCP server: waiting for the child to exit threw.", ex);
                    return false;
                }

                if (exited)
                {
                    try
                    {
                        _process.Dispose();
                    }
                    catch (Exception)
                    {
                        // The handle is released with the session at worst.
                    }
                }

                return exited;
            }
        }
    }
}
