using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using RvtDevHarness.Cli;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Mcp
{
    /// <summary>
    /// The SDK-handler-free heart of the stdio bridge: it answers <c>harness_sessions</c> itself, decides which
    /// Revit session every other call goes to (<see cref="SessionRouter"/>), keeps one upstream connection per
    /// session, relays the four supported operations, and degrades to a static catalog plus an explanatory error
    /// whenever no Revit-owned MCP server is there.
    /// <para>
    /// Security shape: the only thing that can cause an outbound connection is a <see cref="SessionEntry"/> the
    /// <see cref="ISessionSource"/> produced from a live Revit pid plus a range-checked port, and the connect seam
    /// turns that int into a fixed loopback URI. The caller's <c>session</c> is only compared with ids from that
    /// listing. Tool names are checked against a catalog before they are relayed, so an arbitrary name from the
    /// MCP client is never forwarded. Nothing here writes to stdout: diagnostics go through the injected log
    /// action, which the host points at stderr, because stdout is the MCP framing channel.
    /// </para>
    /// </summary>
    public sealed class BridgeCore : IAsyncDisposable
    {
        private readonly ISessionSource _sessions;
        private readonly Func<int, CancellationToken, Task<IUpstream>> _connect;
        private readonly StaticCatalog _catalog;
        private readonly string? _defaultRepo;
        private readonly Action<string> _log;
        private readonly int? _pinnedPid;

        // Guards the three fields below and every Slot field. Never held across an await, so a session that is slow
        // to connect cannot hold up a call to another one.
        private readonly object _sync = new object();
        private readonly Dictionary<string, Slot> _slots = new Dictionary<string, Slot>(StringComparer.Ordinal);
        private readonly HashSet<string> _used = new HashSet<string>(StringComparer.Ordinal);
        private bool _disposed;

        /// <summary>The connection to one session's MCP server.</summary>
        private sealed class Slot
        {
            public Slot(int pid, int port)
            {
                Pid = pid;
                Port = port;
            }

            public int Pid { get; }

            public int Port { get; }

            /// <summary>Serialises connecting, so concurrent calls to one session share a single connection.</summary>
            public SemaphoreSlim Connecting { get; } = new SemaphoreSlim(1, 1);

            public IUpstream? Upstream { get; set; }
            public HashSet<string>? ToolNames { get; set; }

            /// <summary>The session is gone or moved port: a connect still in progress must not be kept.</summary>
            public bool Retired { get; set; }
        }

        /// <summary>The argument name the bridge fills in for the client when it was not supplied.</summary>
        public const string RepoArgument = "repo";

        public const string SessionArgument = "session";
        public const string PidArgument = "pid";
        public const string RevitVersionArgument = "revitVersion";

        /// <param name="pinnedPid">The bridge's <c>--pid</c>: the only Revit it may use. Null for "any the caller names".</param>
        public BridgeCore(
            ISessionSource sessions,
            Func<int, CancellationToken, Task<IUpstream>> connect,
            StaticCatalog catalog,
            string? defaultRepo,
            Action<string> log,
            int? pinnedPid = null)
        {
            _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
            _connect = connect ?? throw new ArgumentNullException(nameof(connect));
            _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));

            // The bridge is launched with `--repo .` by the portable project .mcp.json entry, and this
            // value is injected into every tool call as the upstream's working directory — so it is made
            // absolute here, once, rather than travelling as a relative path a different process resolves
            // against a different directory.
            _defaultRepo = RepoPath.Normalize(defaultRepo);
            _log = log ?? (_ => { });
            _pinnedPid = pinnedPid;
        }

        /// <summary>The message every not-active answer carries, so the client always learns the one fix.</summary>
        public static string NotActiveMessage(string? problem)
        {
            return "RvtDevHarness MCP server is not active — click 'MCP Server' on the RvtDevHarness ribbon in Revit. ("
                + (problem ?? "no active RvtDevHarness MCP server") + ")";
        }

        // ---- relayed operations -------------------------------------------------------------------

        public async Task<ListToolsResult> ListToolsAsync(CancellationToken cancellationToken = default)
        {
            var target = AnyActive(Refresh());
            if (target == null)
            {
                return new ListToolsResult { Tools = _catalog.Tools() };
            }

            var outcome = await RelayAsync(target, "list_tools", u => u.ListToolsAsync(cancellationToken), cancellationToken)
                .ConfigureAwait(false);
            return new ListToolsResult { Tools = outcome.Failure == null ? outcome.Value! : _catalog.Tools() };
        }

        public async Task<ListResourcesResult> ListResourcesAsync(CancellationToken cancellationToken = default)
        {
            var target = AnyActive(Refresh());
            if (target == null)
            {
                return new ListResourcesResult { Resources = _catalog.Resources() };
            }

            var outcome = await RelayAsync(target, "list_resources", u => u.ListResourcesAsync(cancellationToken), cancellationToken)
                .ConfigureAwait(false);
            return new ListResourcesResult { Resources = outcome.Failure == null ? outcome.Value! : _catalog.Resources() };
        }

        public async Task<CallToolResult> CallToolAsync(
            string name, IDictionary<string, JsonElement>? args, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(name))
            {
                return Refusal(ExitCodes.UsageOrConfig, SessionChoice.BadArguments, "A tool call must name a tool.", null);
            }

            var entries = Refresh();

            // Answered here, before any routing: this is the call that has to work when nothing is on, when several
            // sessions are, and when a session is busy. It opens no connection and reads no token.
            if (string.Equals(name, SessionListing.ToolName, StringComparison.Ordinal))
            {
                return SessionListing.Answer(entries);
            }

            // The server drops an argument it does not know, so a misspelled 'session' would silently mean "any".
            var unknown = args?.Keys.FirstOrDefault(key => key != RepoArgument &&
                (!_catalog.Declares(name, key) || (SelectorMeantBy(key) ?? key) != key));
            if (unknown != null)
            {
                var meant = SelectorMeantBy(unknown);
                return Refusal(
                    ExitCodes.UsageOrConfig,
                    SessionChoice.BadArguments,
                    $"{name} has no argument '{SessionId.Echo(unknown)}'" + (meant != null ? $"; did you mean '{meant}'" : string.Empty) +
                    ". Nothing was run.",
                    entries);
            }

            SessionEntry target;
            var forwarded = WithDefaultRepo(args);
            if (_catalog.TargetsSession(name))
            {
                if (!TryReadSelector(args, out var selector, out var badArgument))
                {
                    return Refusal(ExitCodes.UsageOrConfig, SessionChoice.BadArguments, badArgument!, entries);
                }

                // Choosing and recording are one step, so two concurrent first calls cannot both look like the first.
                SessionChoice choice;
                lock (_sync)
                {
                    choice = SessionRouter.Choose(entries, selector, _pinnedPid, _catalog.MayChange(name), _used);
                    if (choice.Entry != null)
                    {
                        _used.Add(choice.Entry.Id!);
                    }
                }

                if (choice.Entry == null)
                {
                    return Refusal(choice.ExitCode, choice.Code!, choice.Message!, entries);
                }
                target = choice.Entry;

                // Only a port is dialled, and another Revit's server may have taken it over since the listing. Naming
                // the chosen session makes such a server refuse the call. The pid covers tools without 'session'.
                forwarded[SessionArgument] = JsonSerializer.SerializeToElement(target.Id);
                forwarded[PidArgument] = JsonSerializer.SerializeToElement(target.Pid);
            }
            else
            {
                // Build, test, config and logs never touch Revit; any active server can answer them.
                var any = AnyActive(entries);
                if (any == null)
                {
                    var none = SessionRouter.Choose(entries, SessionSelector.None, _pinnedPid, mayChange: false, Array.Empty<string>());
                    return Refusal(none.ExitCode, none.Code!, none.Message!, entries);
                }
                target = any;
            }

            if (!_catalog.ToolNames().Contains(name))
            {
                var known = await IsUpstreamToolAsync(target, name, cancellationToken).ConfigureAwait(false);
                if (known.Failure != null)
                {
                    return Refusal(known.Failure, entries);
                }

                if (!known.Value)
                {
                    // Never relay a name the catalog does not contain: the bridge advertises a fixed surface, so
                    // an unrecognised name is a client error, not something to pass through to Revit.
                    return Refusal(ExitCodes.UsageOrConfig, SessionChoice.BadArguments, $"unknown tool '{SessionId.Echo(name)}'.", null);
                }
            }

            var outcome = await RelayAsync(
                target, "call_tool", u => u.CallToolAsync(name, forwarded.Count == 0 ? null : forwarded, cancellationToken), cancellationToken)
                .ConfigureAwait(false);
            return outcome.Failure == null ? outcome.Value! : Refusal(outcome.Failure, entries);
        }

        public async Task<ReadResourceResult> ReadResourceAsync(string uri, CancellationToken cancellationToken = default)
        {
            var target = AnyActive(Refresh());
            if (target == null)
            {
                return NotActiveResource(uri, NotActiveMessage(null));
            }

            var outcome = await RelayAsync(target, "read_resource", u => u.ReadResourceAsync(uri, cancellationToken), cancellationToken)
                .ConfigureAwait(false);
            return outcome.Failure == null ? outcome.Value! : NotActiveResource(uri, outcome.Failure.Message);
        }

        // ---- connection management ----------------------------------------------------------------

        /// <summary>Why a relayed operation did not produce the server's own answer.</summary>
        private sealed class Failure
        {
            public Failure(int exitCode, string code, string message)
            {
                ExitCode = exitCode;
                Code = code;
                Message = message;
            }

            public int ExitCode { get; }
            public string Code { get; }
            public string Message { get; }
        }

        private readonly struct Relayed<T>
        {
            public Relayed(T? value, Failure? failure)
            {
                Value = value;
                Failure = failure;
            }

            public T? Value { get; }
            public Failure? Failure { get; }
        }

        /// <summary>The active session with the lowest pid (the pinned one when pinned), for work no session owns.</summary>
        private SessionEntry? AnyActive(IReadOnlyList<SessionEntry> entries) =>
            entries.Where(e => e.McpOn && (_pinnedPid == null || e.Pid == _pinnedPid.Value))
                .OrderBy(e => e.Pid)
                .FirstOrDefault();

        /// <summary>
        /// Runs one operation against one session. A failure drops that session's connection only, so the NEXT
        /// request to it reconnects and calls to other sessions are unaffected.
        /// </summary>
        private async Task<Relayed<T>> RelayAsync<T>(
            SessionEntry target, string operation, Func<IUpstream, Task<T>> run, CancellationToken cancellationToken)
        {
            IUpstream? upstream = null;
            Slot? slot = null;
            try
            {
                slot = SlotFor(target);
                upstream = await ConnectedAsync(slot, target, cancellationToken).ConfigureAwait(false);
                return new Relayed<T>(await run(upstream).ConfigureAwait(false), null);
            }
            catch (Exception ex) when (IsUpstreamFailure(ex, cancellationToken))
            {
                _log($"{operation} failed against session {target.Id}: {Describe(ex)}");
                if (slot != null && upstream != null)
                {
                    Drop(slot, upstream);
                }
                return new Relayed<T>(default, FailureFor(target, ex));
            }
        }

        private Slot SlotFor(SessionEntry target)
        {
            lock (_sync)
            {
                if (_disposed)
                {
                    throw new ObjectDisposedException(nameof(BridgeCore), "the bridge is shutting down");
                }

                // Another call may have seen the session on a different port; this call's own listing decides.
                if (!_slots.TryGetValue(target.Id!, out var slot) || slot.Port != target.McpPort)
                {
                    if (slot != null)
                    {
                        slot.Retired = true;
                        if (slot.Upstream != null)
                        {
                            _ = SafeDisposeAsync(slot.Upstream);
                            slot.Upstream = null;
                        }
                    }

                    slot = new Slot(target.Pid, target.McpPort);
                    _slots[target.Id!] = slot;
                }
                return slot;
            }
        }

        private async Task<IUpstream> ConnectedAsync(Slot slot, SessionEntry target, CancellationToken cancellationToken)
        {
            await slot.Connecting.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                lock (_sync)
                {
                    if (slot.Upstream != null)
                    {
                        return slot.Upstream;
                    }
                }

                var upstream = await _connect(slot.Port, cancellationToken).ConfigureAwait(false);

                bool keep;
                lock (_sync)
                {
                    keep = !slot.Retired && !_disposed;
                    if (keep)
                    {
                        slot.Upstream = upstream;
                        slot.ToolNames = null;
                    }
                }

                if (!keep)
                {
                    await SafeDisposeAsync(upstream).ConfigureAwait(false);
                    throw new InvalidOperationException("the session closed or moved while connecting");
                }

                _log($"connected to the MCP server of session {target.Id} on 127.0.0.1:{slot.Port}");
                return upstream;
            }
            finally
            {
                slot.Connecting.Release();
            }
        }

        /// <summary>
        /// Every call re-reads the directory, so "Revit restarted" (a new id), "the button was toggled" and "the
        /// server moved to another port" are all self-healing. Drops the connections whose session is gone, off or
        /// moved, and returns the listing the call should use.
        /// </summary>
        private IReadOnlyList<SessionEntry> Refresh()
        {
            var entries = _sessions.List();
            var now = entries.ToDictionary(e => e.Pid);

            var doomed = new List<IUpstream>();
            lock (_sync)
            {
                foreach (var pair in _slots.ToList())
                {
                    var entry = now.GetValueOrDefault(pair.Value.Pid);

                    // No id means the stamp could not be read just now, which says nothing about the session: keep the
                    // connection rather than cut off a call another agent has in progress.
                    if (entry != null && (entry.Id == null || (entry.Id == pair.Key && entry.McpPort == pair.Value.Port)))
                    {
                        continue;
                    }

                    _slots.Remove(pair.Key);
                    pair.Value.Retired = true;
                    if (pair.Value.Upstream != null)
                    {
                        doomed.Add(pair.Value.Upstream);
                        pair.Value.Upstream = null;
                    }
                    _log($"session {pair.Key} closed or moved; dropping its connection");
                }
            }

            foreach (var upstream in doomed)
            {
                // Not awaited: closing a connection to a dead server can hang, and harness_sessions must not.
                _ = SafeDisposeAsync(upstream);
            }

            return entries;
        }

        /// <summary>Drops a failed connection unless a newer one already took its place.</summary>
        private void Drop(Slot slot, IUpstream failed)
        {
            lock (_sync)
            {
                if (ReferenceEquals(slot.Upstream, failed))
                {
                    slot.Upstream = null;
                    slot.ToolNames = null;
                }
            }

            _ = SafeDisposeAsync(failed);
        }

        private static async Task SafeDisposeAsync(IUpstream upstream)
        {
            try
            {
                await upstream.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception)
            {
                // A dead upstream frequently throws on teardown; that is not worth surfacing.
            }
        }

        public async ValueTask DisposeAsync()
        {
            List<IUpstream> open;
            lock (_sync)
            {
                _disposed = true;
                open = _slots.Values.Where(s => s.Upstream != null).Select(s => s.Upstream!).ToList();
                foreach (var slot in _slots.Values)
                {
                    slot.Retired = true;
                    slot.Upstream = null;
                }
                _slots.Clear();
            }

            foreach (var upstream in open)
            {
                await SafeDisposeAsync(upstream).ConfigureAwait(false);
            }
        }

        // ---- helpers ------------------------------------------------------------------------------

        /// <summary>
        /// Whether the server itself advertises a tool the compiled-in catalog (the primary allow-list) does not
        /// know. The server's list is cached for the life of its connection.
        /// </summary>
        private async Task<Relayed<bool>> IsUpstreamToolAsync(SessionEntry target, string name, CancellationToken cancellationToken)
        {
            lock (_sync)
            {
                if (_slots.TryGetValue(target.Id!, out var slot) && slot.Port == target.McpPort && slot.ToolNames != null)
                {
                    return new Relayed<bool>(slot.ToolNames.Contains(name), null);
                }
            }

            var listed = await RelayAsync(target, "list_tools", u => u.ListToolsAsync(cancellationToken), cancellationToken)
                .ConfigureAwait(false);
            if (listed.Failure != null)
            {
                return new Relayed<bool>(false, listed.Failure);
            }

            var names = new HashSet<string>(listed.Value!.Select(t => t.Name), StringComparer.Ordinal);
            lock (_sync)
            {
                if (_slots.TryGetValue(target.Id!, out var slot) && slot.Port == target.McpPort && slot.Upstream != null)
                {
                    slot.ToolNames = names;
                }
            }
            return new Relayed<bool>(names.Contains(name), null);
        }

        /// <summary>
        /// Reads the three session selectors. A value of the wrong type is an error, never "not supplied": ignoring
        /// it could send the call to a session the caller did not mean.
        /// </summary>
        private static bool TryReadSelector(IDictionary<string, JsonElement>? args, out SessionSelector selector, out string? error)
        {
            selector = SessionSelector.None;
            error = null;

            if (!TryReadText(args, SessionArgument, out var session, out error) ||
                !TryReadText(args, RevitVersionArgument, out var revitVersion, out error))
            {
                return false;
            }

            int? pid = null;
            if (args != null && args.TryGetValue(PidArgument, out var element) &&
                element.ValueKind != JsonValueKind.Null && element.ValueKind != JsonValueKind.Undefined)
            {
                if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt32(out var number))
                {
                    error = "'pid' must be a whole number. Nothing was run.";
                    return false;
                }
                pid = number;
            }

            selector = new SessionSelector(session, pid, revitVersion);
            return true;
        }

        private static string? SelectorMeantBy(string key)
        {
            switch (key.Replace("_", string.Empty).Replace("-", string.Empty).ToLowerInvariant())
            {
                case "session":
                case "sessionid":
                    return SessionArgument;
                case "pid":
                case "revitpid":
                case "processid":
                    return PidArgument;
                case "revitversion":
                case "revityear":
                    return RevitVersionArgument;
                default:
                    return null;
            }
        }

        private static bool TryReadText(IDictionary<string, JsonElement>? args, string name, out string? value, out string? error)
        {
            value = null;
            error = null;
            if (args == null || !args.TryGetValue(name, out var element) ||
                element.ValueKind == JsonValueKind.Null || element.ValueKind == JsonValueKind.Undefined)
            {
                return true;
            }

            if (element.ValueKind != JsonValueKind.String)
            {
                error = $"'{name}' must be a string. Nothing was run.";
                return false;
            }

            value = element.GetString();
            return true;
        }

        /// <summary>
        /// The bridge owns <c>repo</c>: when a default repo is configured, the upstream always sees that
        /// default, regardless of what the client sent (overwrite, not merge); with no default configured,
        /// any client-supplied <c>repo</c> is stripped instead. A client-supplied value is never forwarded
        /// unchanged, so a compromised MCP client cannot redirect a call at an arbitrary repo.
        /// </summary>
        private Dictionary<string, object?> WithDefaultRepo(IDictionary<string, JsonElement>? args)
        {
            var forwarded = new Dictionary<string, object?>(StringComparer.Ordinal);
            if (args != null)
            {
                foreach (var pair in args)
                {
                    forwarded[pair.Key] = pair.Value;
                }
            }

            if (_defaultRepo != null)
            {
                forwarded[RepoArgument] = JsonSerializer.SerializeToElement(_defaultRepo);
            }
            else
            {
                forwarded.Remove(RepoArgument);
            }

            return forwarded;
        }

        /// <summary>
        /// A bridge-made error in the same envelope the server uses, so an agent reads <c>exitCode</c> either way.
        /// <paramref name="entries"/> rides along so that a refused call already contains what to do next.
        /// </summary>
        private static CallToolResult Refusal(int exitCode, string code, string message, IReadOnlyList<SessionEntry>? entries)
        {
            var extra = new Dictionary<string, object?>();
            if (entries != null)
            {
                extra["sessions"] = SessionListing.ToJson(entries);
            }

            return CliToolRunner.ToCallToolResult(
                new ToolOutcome(exitCode, message, string.Empty) { ErrorCode = code }, null, extra);
        }

        private static CallToolResult Refusal(Failure failure, IReadOnlyList<SessionEntry> entries) =>
            Refusal(failure.ExitCode, failure.Code, failure.Message, entries);

        /// <summary>
        /// A 401 is a token problem, not a server that is off: "click the button" would send the human the wrong
        /// way (finding 1.3c-ii F9).
        /// </summary>
        private static Failure FailureFor(SessionEntry target, Exception ex)
        {
            for (Exception? e = ex; e != null; e = e.InnerException)
            {
                if (e is HttpRequestException http && http.StatusCode == HttpStatusCode.Unauthorized)
                {
                    return new Failure(
                        ExitCodes.Unauthorized,
                        ErrorCodes.Unauthorized,
                        $"The MCP server of session {target.Id} rejected the session token. Ask the user to turn the 'MCP Server' " +
                        "ribbon button off and on in that Revit; if it happens again, the installed shim and MCP server are " +
                        "different builds and both need updating (install-shim with Revit closed, and install-mcp).");
                }
            }

            // The connection can die after the server received the call, so never claim that nothing ran.
            return new Failure(
                ExitCodes.Failure,
                "mcp-unreachable",
                NotActiveMessage($"session {target.Id}: {Describe(ex)}. If this call could change the model, check its state before repeating it"));
        }

        /// <summary>
        /// A resource read that could not reach Revit comes back as the explanatory text rather than a
        /// protocol error: that is what <see cref="HarnessResources"/> already does for a missing file, and
        /// an MCP client shows the text to the model where an exception would only show a failure.
        /// </summary>
        private static ReadResourceResult NotActiveResource(string uri, string message)
        {
            return new ReadResourceResult
            {
                Contents = new List<ResourceContents>
                {
                    new TextResourceContents
                    {
                        Uri = uri,
                        MimeType = "text/plain",
                        Text = message,
                    },
                },
            };
        }

        /// <summary>
        /// A dead, restarted or wrong-protocol server on the other end surfaces as any of
        /// <see cref="HttpRequestException"/>, <see cref="IOException"/>, <see cref="McpException"/>,
        /// <see cref="JsonException"/>, a socket error, a disposed transport or a timeout - and the exact
        /// type depends on where in the SDK the connection died. So the bridge fails closed on ANY
        /// exception from the upstream, turning it into the explanatory not-active answer and dropping the
        /// connection. The one exclusion is a cancellation the CALLER asked for: that is the MCP client
        /// abandoning its own request, not the upstream failing, and it is rethrown.
        /// </summary>
        private static bool IsUpstreamFailure(Exception ex, CancellationToken cancellationToken)
        {
            if (ex is OperationCanceledException)
            {
                return !cancellationToken.IsCancellationRequested;
            }

            return true;
        }

        private static string Describe(Exception ex)
        {
            return $"{ex.GetType().Name}: {ex.Message}";
        }
    }
}
