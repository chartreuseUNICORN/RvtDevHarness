using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using ModelContextProtocol.Protocol;
using RvtDevHarness.Cli;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Mcp
{
    /// <summary>What one in-process CLI verb invocation produced.</summary>
    public sealed class ToolOutcome
    {
        public int ExitCode { get; }
        public string Stdout { get; }
        public string Stderr { get; }

        /// <summary>The session a pinned server ran this against; null when the verb targets none or it is unknown.</summary>
        public string? Session { get; init; }
        public string? RevitVersion { get; init; }

        /// <summary>A short machine-readable reason for a refusal made before any verb ran.</summary>
        public string? ErrorCode { get; init; }

        public ToolOutcome(int exitCode, string stdout, string stderr)
        {
            ExitCode = exitCode;
            Stdout = stdout ?? string.Empty;
            Stderr = stderr ?? string.Empty;
        }
    }

    /// <summary>
    /// Withholds window titles from the verbs: their messages name every candidate session, including those where
    /// the human has not turned MCP on. Only <see cref="SessionListing"/> shows titles, and it hides those.
    /// </summary>
    internal sealed class UntitledProcessInspector : IRevitProcessInspector
    {
        private readonly IRevitProcessInspector _inner;

        public UntitledProcessInspector(IRevitProcessInspector inner)
        {
            _inner = inner;
        }

        public RevitProcessInfo Inspect(int pid) => new RevitProcessInfo(_inner.Inspect(pid).StartedUtc, null);
    }

    /// <summary>
    /// Runs <see cref="ICommand"/> implementations in-process against a freshly built
    /// <see cref="CliEnvironment"/>, capturing stdout/stderr instead of writing to the console.
    /// Invocations are serialised: the shim serves one request at a time, and <c>last-run.json</c> plus the
    /// snippet scratch directory are shared mutable state.
    /// </summary>
    public sealed class CliToolRunner
    {
        private readonly Func<string?, CliEnvironment> _environmentFactory;
        private readonly string? _defaultRepo;
        private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);
        private readonly McpAuditLog? _auditLog;
        private readonly SessionPin? _pin;
        private int _inFlight;
        private const int MaxQueued = 4; // waiters behind the one holding the gate

        /// <summary>Number of calls currently admitted into <see cref="Run"/> (running or waiting on the gate). Tests only.</summary>
        public int InFlight => Volatile.Read(ref _inFlight);

        /// <param name="environmentFactory">Builds a CliEnvironment for a resolved repo directory.</param>
        /// <param name="defaultRepo">Repo used when a tool call does not name one.</param>
        /// <param name="auditLog">
        /// Required - there is no default. <c>null</c> disables auditing: only for tests and for hosts
        /// that register the runner without ever invoking it (the static catalog). A production caller
        /// that wants the real ledger passes <see cref="McpAuditLog.CreateDefault"/> explicitly.
        /// </param>
        /// <param name="pin">
        /// The one Revit this runner may act on. Null only for tests and for a server started by hand without
        /// <c>--pid</c>.
        /// </param>
        public CliToolRunner(
            Func<string?, CliEnvironment> environmentFactory, string? defaultRepo, McpAuditLog? auditLog, SessionPin? pin = null)
        {
            _environmentFactory = environmentFactory ?? throw new ArgumentNullException(nameof(environmentFactory));
            _defaultRepo = defaultRepo;
            _auditLog = auditLog;
            _pin = pin;
        }

        /// <param name="args">
        /// The full CLI argument vector INCLUDING the leading verb, exactly as a user would type it. The
        /// verb is stripped before the command runs, because <see cref="RvtDevHarness.Cli.Program"/>
        /// hands each <see cref="ICommand"/> only the arguments that follow its own name.
        /// </param>
        /// <param name="toolName">
        /// The MCP tool name this invocation belongs to, recorded on every audit line this call produces.
        /// </param>
        public ToolOutcome Run(ICommand command, string[] args, string? repo, string? toolName = null)
        {
            SessionEntry? own = null;
            var pinned = _pin != null && args.Length > 0 && SessionPin.Applies(args[0]);
            if (pinned)
            {
                own = _pin!.Find();
                var bound = _pin.Bind(args, own, out var pinError);
                if (bound == null)
                {
                    var refused = new ToolOutcome(ExitCodes.UsageOrConfig, string.Empty, pinError!)
                    {
                        Session = own?.Id,
                        RevitVersion = own?.RevitVersion,
                        ErrorCode = SessionChoice.SessionMismatch,
                    };
                    _auditLog?.Record(toolName, args, refused.ExitCode, 0, own?.Id);
                    return refused;
                }
                args = bound;
            }

            var originalArgsForAudit = args; // before verb stripping: the verb itself was actually invoked.

            if (args.Length > 0 && string.Equals(args[0], command.Name, StringComparison.Ordinal))
            {
                var rest = new string[args.Length - 1];
                Array.Copy(args, 1, rest, 0, rest.Length);
                args = rest;
            }

            var resolvedRepo = string.IsNullOrWhiteSpace(repo) ? _defaultRepo : repo;

            var started = Stopwatch.StartNew();
            var inFlight = Interlocked.Increment(ref _inFlight);
            if (inFlight > MaxQueued + 1)
            {
                Interlocked.Decrement(ref _inFlight);
                var refusal = new ToolOutcome(ExitCodes.BusyOrTimeout, string.Empty,
                    $"rvtharness MCP queue is full ({MaxQueued} already waiting); try again shortly.");
                _auditLog?.Record(toolName, originalArgsForAudit, refusal.ExitCode, started.ElapsedMilliseconds, own?.Id);
                return refusal;
            }

            try
            {
                _gate.Wait();
                try
                {
                    ToolOutcome Outcome(int exitCode, string stdout, string stderr) =>
                        new ToolOutcome(exitCode, stdout, stderr) { Session = own?.Id, RevitVersion = own?.RevitVersion };

                    ToolOutcome outcome;
                    try
                    {
                        var env = _environmentFactory(resolvedRepo);
                        env.ProcessInspector = new UntitledProcessInspector(env.ProcessInspector);
                        try
                        {
                            var exitCode = command.Run(args, env);
                            outcome = Outcome(exitCode, Text(env.Out), Text(env.Error));
                        }
                        catch (Exception ex)
                        {
                            outcome = Outcome(1, Text(env.Out), Append(Text(env.Error), $"Unhandled error: {ex.Message}"));
                        }
                    }
                    catch (Exception ex)
                    {
                        outcome = Outcome(1, string.Empty, $"Unhandled error: {ex.Message}");
                    }

                    _auditLog?.Record(toolName, originalArgsForAudit, outcome.ExitCode, started.ElapsedMilliseconds, own?.Id);
                    return outcome;
                }
                finally
                {
                    _gate.Release();
                }
            }
            finally
            {
                Interlocked.Decrement(ref _inFlight);
            }
        }

        /// <summary>
        /// Shapes an outcome as an MCP tool result: human-readable text (stdout, then stderr behind a
        /// separator) plus structured content carrying the exit code the CLI would have returned.
        /// </summary>
        public static CallToolResult ToCallToolResult(ToolOutcome outcome)
        {
            return ToCallToolResult(outcome, null, null);
        }

        /// <summary>
        /// The same shaping with two seams the preview tools need: <paramref name="textOverride"/> replaces
        /// stdout as the human-readable body (stderr is still appended behind the separator), and
        /// <paramref name="extraStructured"/> adds fields alongside the envelope. Extra fields never
        /// overwrite the ten envelope keys (exitCode, exitName, runId, ok, summary, data, truncated,
        /// stdoutTail, stdout, stderr) - an agent must be able to read exitCode and ok unconditionally.
        /// </summary>
        public static CallToolResult ToCallToolResult(
            ToolOutcome outcome,
            string? textOverride,
            IEnumerable<KeyValuePair<string, object?>>? extraStructured)
        {
            var text = new StringBuilder(textOverride ?? outcome.Stdout);
            if (outcome.Stderr.Length > 0)
            {
                if (text.Length > 0 && text[text.Length - 1] != '\n')
                {
                    text.Append(Environment.NewLine);
                }
                text.Append("--- stderr ---").Append(Environment.NewLine).Append(outcome.Stderr);
            }

            var fields = new Dictionary<string, object?>(StringComparer.Ordinal);
            if (extraStructured != null)
            {
                foreach (var pair in extraStructured)
                {
                    fields[pair.Key] = pair.Value;
                }
            }

            if (outcome.Session != null)
            {
                fields["session"] = outcome.Session;
                fields["revitVersion"] = outcome.RevitVersion;
            }
            if (outcome.ErrorCode != null)
            {
                fields["errorCode"] = outcome.ErrorCode;
            }

            fields["exitCode"] = outcome.ExitCode;

            var (cappedText, textTruncated) = HarnessToolResult.CapUtf8(text.ToString(), 16384);
            var (cappedStdout, stdoutTruncated) = HarnessToolResult.CapUtf8(outcome.Stdout, 16384);
            var truncated = textTruncated || stdoutTruncated;

            fields["exitName"] = HarnessToolResult.ExitNameFor(outcome.ExitCode);
            fields["runId"] = null;          // Phase 3 mints this; always null until then
            fields["ok"] = outcome.ExitCode == 0;
            fields["summary"] = null;        // reserved for Phase 3; no tool populates it yet
            fields["data"] = null;           // reserved for Phase 3; existing per-tool extras stay flattened at top level
            fields["truncated"] = truncated;
            fields["stdoutTail"] = stdoutTruncated ? HarnessToolResult.Tail(outcome.Stdout, 4096) : null;
            fields["stdout"] = cappedStdout; // was outcome.Stdout
            fields["stderr"] = outcome.Stderr;

            var structured = JsonSerializer.SerializeToElement(fields);

            // A block of its own, so the first one stays exactly the verb's output (often JSON) and a capped
            // output can never cut the session off.
            var content = new List<ContentBlock> { new TextContentBlock { Text = cappedText } };
            if (outcome.Session != null)
            {
                content.Add(new TextContentBlock { Text = $"Session: {outcome.Session} (Revit {outcome.RevitVersion})" });
            }

            return new CallToolResult
            {
                Content = content,
                StructuredContent = structured,
                IsError = outcome.ExitCode != 0,
            };
        }

        /// <summary>
        /// The production environment factory: the same seams <see cref="CliEnvironment.CreateDefault"/>
        /// wires, but with in-memory writers and the requested repo as the working directory.
        /// </summary>
        public static CliEnvironment CreateProductionEnvironment(string? repo)
        {
            return new CliEnvironment(
                new ProcessLister(),
                new PipeProber(),
                new FileHasher(),
                new ShimLocator(),
                new StringWriter(),
                new StringWriter(),
                repo ?? Environment.CurrentDirectory);
        }

        private static string Text(TextWriter writer)
        {
            return writer is StringWriter sw ? sw.ToString() : string.Empty;
        }

        private static string Append(string existing, string line)
        {
            if (existing.Length == 0)
            {
                return line;
            }
            return existing.EndsWith("\n", StringComparison.Ordinal) ? existing + line : existing + Environment.NewLine + line;
        }
    }
}
