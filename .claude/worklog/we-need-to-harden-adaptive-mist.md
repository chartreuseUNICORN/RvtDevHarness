# Plan: Harden the RvtDevHarness MCP surface, add a pyRevit Python dev loop, and add two knowledge graphs

## Context

Developer agents work mostly in Python on pyRevit, with some C#, JS and TS. The Python is IronPython 2.7 today, moving to IronPython 3.4 or CPython 3. The agents reach a live, human-owned Revit through **RvtDevHarness**, which has four parts: a C# kernel (the shim), a hot-loadable Core, a CLI and a net8 MCP server.

**Scope rule.** RvtDevHarness supports pyRevit as a platform, but it depends on no particular pyRevit extension or other agent harness.
- Everything Python-side that this plan needs ships from this repo: a small **bridge extension** with no UI, plus a library that runs on both Python 2 and 3.
- A machine without pyRevit, or one where pyRevit has not loaded the bridge, keeps every C# tool. The `py_*` tools then return `PyHostUnavailable`.

Today the agent loop has six gaps:
1. **Transport.** The loopback surfaces have no auth, so a browser page can POST to them.
2. **Rails.** `TransactionGate.Open()` and `SaveSyncGuard.Allow()` are public static. Any code in the same AppDomain can call them, including every pyRevit script. RailSnapshot only brackets C# hot-loaded runs.
3. **Tool contract.** MCP tools return untyped `{exitCode, stdout, stderr}` with no safety annotations.
4. **Feedback.** Agents learn what happened by reading logs after the fact: no run ids, no streaming, no notifications.
5. **Python.** The harness runs only C#. There is no Python execution path, module reload, in-Revit test runner, function-level testing, or headless command execution.
6. **Grounding.** Agents have no grounding in the current model or in the "shape" of Revit API data.

The intended outcome is one MCP surface for the agent. Python runs in pyRevit's own engine; C# runs on the shim and Core. On that surface:
- **Fast loop.** The agent gets a low-friction loop with no Revit restart: run a bespoke test for `function_a`, trace it, or run a pushbutton headless with timings.
- **Live feedback.** Results stream back, correlated by run id.
- **Grounding.** A liminal model graph and a Revit API graph ground the agent.
- **Safety.** No rail is weakened.

### Decisions (from interrogation)

| Topic | Decision |
|---|---|
| Liminal KG layers | All three: L1 live model schema, L2 code-to-model bridge, L3 run history |
| Liminal trigger | Both: build in Revit on document open (config, **default true**) and inject a summary at agent session start |
| Python engine | Any. The bridge library must run on IronPython 2.7, IronPython 3.4 and CPython 3. The engine stays the user's per-attachment pyRevit choice |
| Headless | Live session, no UI. The bundle runs in the open Revit, supplied inputs replace forms, and timing and output are captured |
| Python backend | **One MCP server.** The `py_*` tools live in RvtDevHarness.Mcp. A call flows: `py_*` → `rvtharness py <verb>` → shim `POST /core/py.<verb>` → the kernel's one ExternalEvent → kernel `PySandbox` → a Python host function. **RvtDevHarness's own pyRevit bridge extension** registers that host function at pyRevit startup. The harness never uses pyRevit Routes (research #1) |
| Gate | **One gate, one button.** The kernel's TransactionGate governs Python runs too. Every Python run executes inside a **kernel-owned TransactionGroup**, kept only if the gate stayed open for the whole run and its open-epoch did not change. Otherwise the group rolls back. RailSnapshot brackets the run |
| Test resources | All four: rolled-back sandbox setup, captured fixtures as preconditions, fixture .rvt/.rfa model files, out-of-Revit fakes |
| Feedback | Run ID + stream/wait: a run id on every submission, MCP progress and log notifications, `rvtharness watch <runId>` for the Claude Code Monitor, and `run_result`/`run_wait` |

## Market research: three aspects to improve

I compared the harness with three groups:
- **The MCP spec.** Version 2025-11-25 and its security best practices.
- **Revit MCP servers.**
  - Autodesk's Revit 2027 Public MCP Server (tech preview).
  - mcp-servers-for-revit. PolicyLayer rates its `send_code_to_revit` tool as high-risk Execute.
  - pyRevit-Routes-based servers.
- **Agent-tooling patterns.** DAP debugger MCPs, code-graph MCPs, and Claude Code Monitor and Channels.

The harness already beats the community servers on safety: it has human-only gates, a save guard and sandboxes. Three gaps remain.

### 1. Transport and authorization of the loopback surfaces

The spec says local HTTP MCP servers SHOULD require auth, MUST validate Origin, and should validate Host. CVE-2026-11624 shows what happens otherwise: DNS rebinding against a loopback MCP server.

- **Shim HTTP** (51100+, `HttpServer.cs:213`) checks only that the caller's address is loopback. It has no token, no Origin check and no Host check.
- **MCP `serve`** has no token, allows a missing Origin, and sets `AllowEmptyHosts=true`.
- **pyRevit Routes, the transport most pyRevit agent tooling uses, cannot be hardened from inside an extension.** I verified this against pyRevit-Master:
  - `router.py:58-60` evaluates typed URL segments as code while matching a route. It rewrites `<int:x>` to `(.+)`, then runs `eval('int(%s)' % val)`. So for any extension that registers a typed route, a plain GET runs code in Revit, and an `<img src>` on a web page is enough to send that GET.
  - Request headers never reach handlers, so a token or Origin check requires patching the server.
  - `while event_hndlr.IsPending` has no deadline (`server.py:128`).
  - `allow_reuse_address = True` (`server.py:251`) lets another process co-bind the port.
  - `callbackUrl` allows server-side request forgery (SSRF).

  So the harness's Python path goes through the shim's own transport.
- **Python can open the C# rails.** `TransactionGate.Open()` (`TransactionGate.cs:31`) and `SaveSyncGuard.Allow()` (`SaveSyncGuard.cs:35`) are **public static**. pyRevit IronPython runs in the same AppDomain, so any pyRevit script can call them.
- **The named pipe has no ACL** (`PipeServer.cs:92-97`, `PipeOptions.None`).
- **Tool arguments reach too far.**
  - Every MCP tool takes a model-supplied `repo`. That repo's `hotreload.json` `testRunner` runs a `.ps1` under ExecutionPolicy Bypass, so the model can steer code execution.
  - `harness_logs.file` reads any path (`HarnessTools.cs:371`), so the model can steer file reads.

### 2. The tool contract and agent-safety metadata

The 2025-11-25 spec defines four things that every mature server ships:
- tool annotations (`readOnlyHint`, `destructiveHint`, `idempotentHint`, `openWorldHint`),
- typed `outputSchema` with `structuredContent`,
- bounded outputs with resource links,
- validated arguments.

Our 11 tools fall short on all four, and nothing is logged:
- They have no annotations.
- They return raw CLI stdout, with no size cap.
- The test arguments flow verbatim into a `.ps1` that runs under ExecutionPolicy Bypass.
- There is no audit trail of tool calls.

### 3. Observability and async execution

The spec offers progress and logging notifications and experimental Tasks ("call now, fetch later"). The C# SDK supports Tasks. Claude Code's Monitor tool can stream a command's output into the agent.

We have none of this:
- no end-to-end correlation id (the shim RunId is per session),
- no notifications, and the stdio bridge forwards none,
- no follow mode,
- no way to wait on or fetch a run's result.

As a result, agents tail logs by time window.

The DAP debugger MCPs (mcp-debugger, mcp-debugpy) cover CPython only. For IronPython the plan therefore uses in-process tracing and captures locals at the exception.

## Threat model (three separate controls; do not conflate them)

| Control | Stops | Does not stop |
|---|---|---|
| **Per-session bearer token** on the shim HTTP, the pipe and MCP `serve`, plus Origin rejection, a Host check and JSON-only POST | Browser CSRF and DNS rebinding; other Windows users | The agent itself. It runs as the same user, can read the token file, and is a legitimate client |
| **The human-only gate and guard**: one in-memory TransactionGate and SaveSyncGuard, ribbon-only. No protocol path and no public member can open them | The agent writing to the model or saving | — |
| **A kernel-owned rollback group around every Python run** (`PySandbox`, like `PreviewSandbox`) | Python keeping model changes while the gate is closed, including a snippet that commits its own transaction | Effects outside the document's undo scope: files, the shared-parameter path, static state. Saves are still blocked by the guard |
| **Snapshot and restore around every hot-loaded execution**: RailSnapshot, now including a gate **open-epoch**, wraps C# impls and Python runs alike | In-process code that reflects to flip a rail, including code that opens and re-closes the gate inside one run. It is detect-and-revert, logged as SECURITY, and the run's group rolls back | Determined in-process code within one run. Reflection can always reach members, so this is defence in depth, not a sandbox |

## Delivery overview

| Phase | Where | Blast radius | Delegate |
|---|---|---|---|
| 0. MCP and CLI hardening; tool contract | Mcp, CLI | Rebuild, then toggle the "MCP Server" button. No Revit restart | security-executor (ServeHost, BridgeCore, args); mech (annotations) |
| 1. **The single restart cycle.** Protocol v3, token, pipe ACL, internal `Open`/`Allow`, gate epoch, `PythonBridge` + host registry, `PySandbox`, event relay, per-request run id in logs | Shim + Protocol + Core + CLI in lockstep | **Revit closed, then `install-shim`, then the human restarts Revit** | security-executor |
| 2. pyRevit bridge extension + `install-pyrevit` | `pyrevit\` (new, this repo), CLI | A pyRevit Reload | python (lib); security-executor reviews `pyhost` and `integrity` |
| 3. Run ledger, streaming, `py_*` tools | CLI, Mcp, Core | MCP toggle, `reload-core` | mech; the bridge relay is security-executor |
| 4. Python dev loop: reload, test runner, test resources, characterization | Bridge library | `py_reload` (a pyRevit Reload only for the bridge itself) | python |
| 5. Headless command execution | Bridge library | Same as Phase 4 | python |
| 6. Liminal KG (L1 in Core, L2, L3, session injection) | Core, CLI, `tools\`, `templates\` | `reload-core` | mech |
| 7. API KG | CLI, Mcp | CLI/MCP rebuild | mech |

Phases 0 and 1 come first. Phases 4-7 can then run in parallel. Every shim-touching item is batched into Phase 1, so the human restarts Revit once.

> **Delegation caveat.** CLAUDE.md sends gate, guard, HTTP and bridge work to `security-executor`, and mechanical work to `mech-executor` or `task-rabbit`. None of the three is defined in `.claude/agents/` in this repo or registered in this session. Before execution, restore them or confirm they exist; otherwise that work runs in the main session under the same review discipline.
>
> **"python"** in the table means the bridge-library work packages. The `software-engineer`, `test-auditor` and `revit-prober` agents registered in this session are written for a different pyRevit repo: `revit-prober` probes through that repo's own routes, and the other two assume its layout. Do not use them as they stand. Run the Python work in the main session or a `general-purpose` agent, with a brief that cites this plan's Python 2/3 rules (Phase 2 item 8).
>
> **Live probes for the spikes** go through RvtDevHarness's own tools:
> - before Phase 2: `revit_query` and `revit_eval` (C#, gate closed, so `QuerySandbox` rolls everything back);
> - after Phase 2: `py_eval` with `tx:"rollback"`.

---

## Phase 0: MCP and CLI hardening plus the tool contract (no Revit restart)

1. **`src\RvtDevHarness.Mcp\ServeHost.cs`** [sec]
   - Set `AllowEmptyHosts=false`. The allowed hosts are exactly `127.0.0.1:{port}` and `localhost:{port}`.
   - **Reject any request that carries an `Origin`.** MCP clients send none; browsers always do.
   - POST `/mcp` requires `Content-Type: application/json`, otherwise return 415.
   - Cap Kestrel `MaxRequestBodySize` at 1 MiB.
   - Shrink `/healthz` to what `McpServerLauncher.DefaultHealthOk` needs.
2. **Remove the model-supplied `repo` and `file` arguments** [sec].
   - Files: `HarnessTools.cs`, `HarnessToolArgs.cs`, `RepoPath.cs`, `BridgeCore.cs`.
   - The repo comes from the launcher's `--repo` or the bridge's own working directory. It is checked against an `allowedRepos` list in `%LOCALAPPDATA%\RvtDevHarness\mcp.json`, which holds canonical full paths and rejects reparse points.
   - `BridgeCore.WithDefaultRepo` **overwrites** the repo, never merges it.
   - `harness_logs.file` becomes an enum (`shim | clef | cli`) that resolves only under `ShimLog.LogDir`.
   - `harness_test` arguments get a schema: `filter` must match a safe-character regex, and `project` must stay inside the repo.
3. **Tool annotations** [mech].
   - Each tool gets `[McpServerTool(ReadOnly, Destructive, Idempotent, OpenWorld=false, UseStructuredContent=true, OutputSchemaType=typeof(HarnessToolResult))]`. I verified these names against SDK 2.2.0.

   | Tools | Annotation |
   |---|---|
   | status, query, logs, config | ReadOnly |
   | eval, run | Destructive |
   | preview | not destructive (always rolled back) |
   | preview_clear | Idempotent |
   | build, reload_core, test | not ReadOnly, not destructive |

4. **Typed envelope** [mech].
   - Add `HarnessToolResult`: `{exitCode, exitName, runId, ok, summary, data, truncated, stdoutTail}`. The legacy `stdout` and `stderr` keys stay for compatibility.
   - Output is capped at about 16 KB. The remainder is reachable through a `ResourceLinkBlock` pointing to `rvtharness://runs/{runId}` (Phase 3).
   - The change lands in `CliToolRunner.ToCallToolResult`.
5. **Audit log and backpressure** [mech].
   - Append each tool call to `%LOCALAPPDATA%\RvtDevHarness\audit\mcp-YYYYMMDD.ndjson` as `{ts, tool, redactedArgs, argsHash, runId, exitCode, durationMs}`.
   - Bound the `CliToolRunner` semaphore queue. When it is full, return exit 5 (busy) immediately instead of queueing without limit.
6. **Tests.**
   - Extend `ServeHostIntegrationTests` to cover a bad Host, an Origin header, the wrong Content-Type and an oversized body.
   - Extend `HarnessToolArgsTests`, `CliToolRunnerTests`, `BridgeCoreTests` and `StaticCatalogTests` (annotations present).
   - Add `RepoPolicyTests`.

## Phase 1: the single restart cycle (shim, Protocol v3, lockstep Core, CLI and MCP)

Order of work:
1. Build everything and get the unit tests green.
2. **The human closes Revit.**
3. The agent runs `install-shim` and `install-mcp` and redeploys the CLI.
4. **The human starts Revit.**

All items are security-executor work unless marked otherwise.

1. **Protocol v3, additive only** (`Messages.cs`, `HarnessContract.cs`, `ExitCodes`).
   - `ContractVersion` goes from 2 to 3, and the wire version `v` from 1 to 2.
   - `PipeRequest` gets optional `runId` and `token`. `RunResultResponse` and `ErrorResponse` get an optional `runId`.
   - A new **generic Core-routed op namespace**:
     - `Ops.CorePrefix = "core."`
     - `CoreResultResponse {op, ok, data(raw JSON)}`
     - an HTTP route `POST /core/{name}`, where the name matches `^[a-z0-9.-]{1,64}$`

     **After this, future Core features need no shim change.**
   - Add `ErrorCodes.Unauthorized` and `ErrorCodes.PyHostUnavailable`, each with a new exit code appended at the next free number. Never renumber.
   - Add `IHarnessKernel.SubscribeAppEvents(IHarnessAppEventSink)`. The sink's members are object-typed, so Protocol stays Revit-free. The sink receives DocumentOpened, Closing and Changed, plus `WantsIdle`/`OnIdle(budgetMs)`.
   - Add `IHarnessKernel.InvokePython(op, requestJson, runId, timeoutMs)` (item 12).
2. **`SessionSecret.cs` (new).**
   - A 32-byte `RandomNumberGenerator` token generated in `ShimApp.OnStartup`.
   - Written to `sessions\<pid>.token` with a protected DACL that grants only the current user's SID. The APIs are in-box on both TFMs, so the shim stays zero-dependency.
   - Checked with a constant-time compare, and deleted at shutdown.
   - Never placed on argv or in the stamp.
3. **`HttpRouting.cs` / `HttpServer.cs`.**
   - Every route requires the `X-RvtHarness-Token` header. `GET /ping` without a token returns only `{ok, v}`.
   - Host must be `127.0.0.1:port` or `localhost:port`. Any `Origin` gets 403. POST must be `application/json`, otherwise 415.
4. **`PipeServer.cs`.**
   - The pipe ACL grants only the current user. On net48 this uses the `NamedPipeServerStream` overload that takes a `PipeSecurity`; on net8 it uses `NamedPipeServerStreamAcl.Create`.
   - The envelope `token` is required.
5. **`McpServerLauncher.cs`.**
   - The token reaches the `serve` child in the `RVTHARNESS_TOKEN` environment variable, never on argv.
   - `ServeHost` requires `Authorization: Bearer`, compares it in constant time, and refuses everything when the variable is absent.
   - The stdio bridge (`McpClientUpstream`, `SessionLocator`) reads the token file and sends the header.
6. **`PythonBridge.cs` (new public static facade; the only kernel type Python code calls).**
   - `RegisterPythonHost(Func<string,string,string,string> dispatch, string identity)`.
     - The delegate takes op, request JSON and runId, and returns response JSON.
     - The last registration wins. A replacement is logged as SECURITY, and `status` shows the identity: extension path, engine and time.
   - Read-only properties: `IsLive`, `GateIsOpen`, `GuardIsArmed`, `GateEpoch`.
   - **It has no member that opens the gate or lifts the guard.** It refuses everything if `IsLive` is false, for example when a second copy of the shim assembly is loaded.
7. **Make `TransactionGate.Open()` and `SaveSyncGuard.Allow()` `internal`.**
   - The ribbon commands are in the same assembly. `Tests.Revit/DogfoodTests` gets `InternalsVisibleTo`.
   - Add a loader rule: **refuse any hot-loaded impl whose assembly simple name starts with `RvtDevHarness.`**, so an impl cannot spoof the InternalsVisibleTo name.
   - Raw reflection can still reach them; snapshot and restore remain the backstop.
8. **`AppEventRelay.cs` (new).**
   - The kernel subscribes once at startup to `Idling`, `DocumentOpened`, `DocumentClosing` and `DocumentChanged`, and forwards each event to the Core sink.
   - Each forward runs inside `RailSnapshot.Capture()` / `RestoreIfChanged` with a try/catch, and logs any tick that runs over budget.
   - `CoreHost.Stop` and `Reload` dispose the registration, so the old core's ALC is never pinned.
   - Wired through `KernelServices`, `CoreHost` and `CoreHostLogic`.
9. **`ShimLog.cs` / `HarnessEventHandler.cs`** [mech].
   - A `[ThreadStatic] RunScope` is entered per request, on both the transport thread and the UI work item.
   - CLEF records gain `HarnessRun` and `ReqId` properties. Text lines get `[run=<id>]`.
   - The per-session `RunId` key is unchanged.
10. **Lockstep.**
    - The CLI's `HttpTransport` and pipe client send the token and `runId`, and map `Unauthorized` to the new exit code. The error message tells the user to update.
    - `HarnessCore` declares contract 3.
11. **`TransactionGate` open-epoch.**
    - A counter increments on every `Open()`. `RailSnapshot` captures and compares it.
    - If the gate opens and closes inside one run, the epoch changes. That is logged as SECURITY, and the run's commit fails.
    - The replay permit joins the snapshot.
12. **Python host path.** This is kernel-owned, because it is the gate decision for Python.
    - **`PythonHostRegistry`** holds the registered delegate and its identity. It outlives core reloads.
    - **`InvokePython`** marshals onto the one ExternalEvent and runs the delegate inside `PySandbox`.
      - If no host is registered, or the host throws a stale-delegate error (for example during a pyRevit Reload), it returns `PyHostUnavailable`.
    - **`PySandbox.cs`** sits next to `PreviewSandbox` and `CommandInvoker`. It works in three steps:
      1. *Before the run:* it opens a `TransactionGroup` on every open, modifiable, non-linked project document, and records `GateEpoch`.
      2. *During the run:* it collects added, modified and deleted ids and transaction names from `DocumentChanged`, and tracks documents opened through `DocumentOpened`.
      3. *After the run:*
         - It **assimilates only if** all four conditions hold:
           - the request's `tx` asks to keep the changes;
           - the gate was open at both start and end;
           - the epoch is unchanged;
           - RailSnapshot saw no change.

           Otherwise it rolls back.
         - It closes documents opened during the run with `Close(false)`.
         - It merges `{tx_count, txNames, delta, openedDocs, kept}` into the host's response.
    - **The request can only lower privilege.** With the gate closed, `tx` is ignored and the group always rolls back. The gate decision rests on kernel state, never on the op string.
    - **Placement.** `PythonHostRegistry` and `PySandbox` are kernel code, for the same reasons as `PreviewSandbox` and `PendingChangeStore`. Routing and shaping of `core.py.*` go in Core (Phase 3).
13. **Tests.**
    - Extend `MessagesTests`, `JsonCodecTests`, `HttpRoutingTests`, `PipeClientTests`, `HttpTransportTests`, `SessionLocatorTests`, `ShimLogTests`, `CoreHostLogicTests` and `McpServerLauncherTests` (env var set, argv clean).
    - Add new Revit-free, link-compiled tests:
      - `SessionSecretTests`, including the ACL readback;
      - `PythonBridgeTests`;
      - `PythonHostRegistryTests`;
      - `PySandboxDecisionTests`, which test the keep/rollback decision as a pure function of gate × epoch × snapshot × tx.

---

## Phase 2: pyRevit bridge extension (this repo; pyRevit Reload)

Here EXT = `pyrevit\RvtDevHarness.extension` (new in this repo) and LIB = `EXT\lib\rvtharness_py`.

1. **What EXT contains.** EXT has a `startup.py` and `lib\`, and no ribbon UI; gate and guard stay on the RvtDevHarness ribbon. It never registers pyRevit Routes.
2. **`rvtharness install-pyrevit` / `uninstall-pyrevit`** (new CLI verbs, safe while Revit is open).
   - They add or remove `pyrevit\` as a pyRevit extension search path through the pyRevit CLI (spike 14 confirms the syntax). Then they tell the human to click pyRevit Reload.
   - `rvtharness status` reports whether a Python host is registered, and its identity.
3. **`startup.py`** calls `rvtharness_py.pyhost.register()`. If the shim is not loaded, it logs once and does nothing.
4. **`LIB\pyhost.py`.**
   - It runs `clr.AddReference("RvtDevHarness.Shim")`, then `PythonBridge.RegisterPythonHost(dispatch, identity)`.
   - The dispatch op table: `py.eval`, `py.test`, `py.trace`, `py.reload`, `py.run_command`, `py.fixture.capture|verify|apply`.
   - It returns the envelope `{ok, run_id, ms, ..., error?:{type, message, traceback, locals?}}` and catches `BaseException`.
   - Before each run, it prepends the consumer repo's `python.roots` (from the request) to `sys.path`.
   - pyRevit re-runs `startup.py` on every Reload, so the host re-registers.
5. **`LIB\runlog.py`.**
   - It appends events to `%LOCALAPPDATA%\RvtDevHarness\runs\<runId>\events.ndjson` under a lock, flushing one line per event.
   - Event types: `started`, `log{stream, text}`, `test{id, status, ms, message}`, `dialog`, `failure`, `security`, `finished`.
   - The run id always comes from the request; the CLI mints it.
6. **`LIB\evaluate.py`.**
   - **Namespace:** `doc`, `uidoc`, `app`, `DB`, `UI` and `result`, plus `revit` from `pyrevit` when it can be imported.
   - **`tx`:** `rollback` (the default), `commit`, or `own` (the snippet manages its own transactions). The kernel's keep decision applies to every mode.
   - **Robustness:** the stdout buffer works on both Python 2 and 3, and the error handler catches `BaseException`.
   - **Save/sync screening:** the CLI runs `SnippetPreflight` on Python source too. Its save and sync patterns are plain string matches, so they work for any language. The guard is still the real control.
   - **`serialize.py`:** depth-limited conversion to JSON, with `{type, len, sample}` summaries for large collections.
   - **Exception locals:** captured from the failing frame, if spike 12 shows frames are available.
7. **`LIB\integrity.py`.**
   - At load, it snapshots the `rvtharness_py.*` module dicts, each function's `__code__`, and the `__import__` and `open` builtins.
   - After every run, it restores anything that changed and emits a `security` event. This stops a snippet from monkeypatching the harness code that runs the next snippet.
8. **Python 2/3 compatibility rules for all of LIB.**
   - Do not use `StringIO`, `unicode`, `basestring`, `iteritems` or Python 2 `except` syntax.
   - Use `__func__`, `__globals__` and `__self__`.
   - Decode bytes before `json.loads`, and call `exec(code, ns)`.
   - CI runs LIB's own tests under CPython with fakes. Spike 3 covers IronPython 2.7 and 3.4 in Revit.

## Phase 3: Run ledger, streaming, `py_*` tools (CLI, Mcp, Core)

1. **`Cli\Runs\RunId.cs` and `RunLedger.cs`.**
   - The CLI mints run ids as `yyyyMMddTHHmmssfff-<8hex>`, or accepts `--run-id`.
   - Files go in `%LOCALAPPDATA%\RvtDevHarness\runs\<runId>\`:

     | File | Content | Writer |
     |---|---|---|
     | `request.json` | the request, redacted | CLI |
     | `cli.ndjson` | CLI events | CLI |
     | `events.ndjson` | in-Revit events | Core and `runlog.py` |
     | `result.json` | the final result | Core, when the work item finishes, even if the caller already timed out |

   - Prune runs older than 14 days, and keep at most 500.
   - `--json` output always includes `runId`.
2. **`rvtharness watch <runId>`.**
   - It merges `cli.ndjson`, `events.ndjson`, and the `shim.clef` lines for this run (matched on `HarnessRun`).
   - It prints one line per event, and exits with the run's exit code when `result.json` lands.
   - `--timeout` bounds the wait. It is built to run under the Claude Code **Monitor** tool.
3. **Run history verbs:** **`rvtharness runs [--since] [--failed] [--unseen]`** and **`logs --run <id> --follow`**.
4. **`rvtharness py <eval|test|trace|reload|run-command|fixture>`** sends `POST /core/py.<verb>`.
   - Core's new `PyRouter` validates and shapes the request, attaches the repo's `python` config, and calls `kernel.InvokePython`.
   - `--timeout` is capped at 600 s.
5. **MCP.**
   - `CliToolRunner` copies each output line to three places: `IProgress<ProgressNotificationValue>`, logging notifications and the ledger.
   - With `detach: true`, a call returns `{runId}` immediately.
   - `RunTools.cs` adds `run_status`, `run_result` and `run_wait`. `run_wait` waits at most 50 s, then returns `pending`.
   - A new resource exposes `rvtharness://runs/{runId}`.
   - `PyTools.cs` is a thin façade over `rvtharness py`. The new tools are registered in `ServeHost` and `StaticCatalog`.
6. **Bridge relay** [sec].
   - `IUpstream.CallToolAsync` takes an `IProgress`.
   - `McpClientUpstream` registers notification handlers and relays progress and logging to the stdio client.
7. **Alert hook (opt-in template under `templates\hooks\`).** A `UserPromptSubmit` hook runs `rvtharness runs --unseen --brief`. It injects a summary of runs that finished since the agent's last turn, which catches detached and timed-out runs.
8. **Spike 13 must pass before streaming ships.** It checks whether stateless Streamable HTTP delivers mid-call notifications. If it does not, switch `serve` to `Stateless=false`.
9. **Tests.**
   - `RunLedgerTests`.
   - `WatchCommandTests`, run against fixture files.
   - `RunToolsTests`.
   - The relay, in `BridgeCoreTests`.
   - `PyRouterTests`, link-compiled.

## Phase 4: Python dev loop (bridge library)

A consumer repo opts in through a `python` block in its `hotreload.json`:
- `roots` lists the code roots;
- `tests` defaults to `tests\python`;
- `fixtures` defaults to `tests\fixtures`;
- `models` defaults to `tests\models`.

1. **`py_reload`** (`LIB\reloader.py`).
   - It purges the `sys.modules` entries whose `__file__` is under `roots`.
   - It never purges `pyrevit`, `clr`, `System` or `rvtharness_py`'s core modules (`pyhost`, `integrity`, `runlog`).
   - It clears `linecache`, calls `importlib.invalidate_caches()` on 3.x, and re-snapshots integrity.
   - It flags modules that hold .NET event subscriptions instead of purging them.
   - It returns `{purged, kept, flagged}`.
   - **The loop is edit, `py_reload`, re-run, with no pyRevit or Revit reload.** Only a change to the bridge itself needs a pyRevit Reload.
2. **`LIB\testing.py`** provides `RevitTestCase(unittest.TestCase)`.
   - Each test runs in a nested `TransactionGroup` inside the kernel group, rolled back after the test.
   - A per-run `FailuresProcessing` handler keeps warnings from going modal.
   - `fixture = "name"` applies `<fixtures>\<name>.json` inside the test's group.
   - `model =` and `family =` open `<models>\*.rvt|.rfa`, and close them with `Close(False)`.
   - Helpers: `self.doc`, `assertParam` and `assertNoFailures`. A `requires_revit` flag defaults to True.
   - Plain `unittest.TestCase` suites run unchanged.
3. **`py_test`** takes `{target, source?, select?, repeat?, fail_fast?, where:"revit"|"local"}`.
   - `target` is `"path::Class::test"` or `"pkg.module:function_a"`.
   - **`source` takes a bespoke test inline.** This is the `function_a` workflow: write a ten-line test against `function_a` and run only that.
   - Per-test events stream through `runlog`.
   - The result is `{summary, tests:[{id, status, ms, message, traceback, locals}]}`.
   - `where:"local"` runs under CPython with `rvtharness_py.fakes.install()` (Phase 7), and runs only tests marked `requires_revit=False`.
4. **The four test resources.**

   | Resource | Mechanism |
   |---|---|
   | Rolled-back sandbox setup | The kernel group plus a nested group per test. Setup code can create anything; nothing persists |
   | Captured fixtures | `py_fixture_capture` writes a spec, which the repo commits under `fixtures`. `fixture=` applies a spec as a precondition. `py_fixture_verify` diffs the live model against a spec. `py_fixture_apply` runs a dry run unless asked otherwise |
   | Fixture model files | `*.rvt` and `*.rfa` files under `models`, opened per test class and closed without saving. Spike 4 |
   | Out-of-Revit fakes | Strict fakes generated from the API KG (Phase 7). A fixture spec seeds a `FakeDocument`, so captured fixtures feed the fakes |

5. **Characterization.**
   - **`py_trace`** (`LIB\trace.py`) takes `{target:"module:func"|bundle, args?, code?, roots?, max_events?}`.
     - It uses `settrace` on the run thread, filtered to the roots.
     - It records calls, returns and exceptions. Reprs are capped at 200 characters, and Revit objects become `{type, id, name}`.
     - It stops at 5,000 events.
     - If spike 12 shows `settrace` is unavailable, it wraps calls instead.
   - **`repro_stub`** (`LIB\repro.py`) is returned as text and never written to a file. Element ids become a fixture capture, primitives become literals, and observed return values become assertions.
   - **Exception locals** appear in every error envelope.
   - **`revit_inspect`** (Phase 6, `core.inspect`) shows an element's shape.
6. **Adoption.** `templates\README.md` gets a pyRevit section covering:
   - the `python` block in `hotreload.json`;
   - `install-pyrevit`;
   - writing a `RevitTestCase`;
   - running existing unittest suites through `py_test`.

## Phase 5: Headless command execution (bridge library)

1. **The `LIB\headless\` package.**

   | Module | Job |
   |---|---|
   | `bundle.py` | Resolves a `.pushbutton` folder or a `script.py`, and reads `bundle.yaml` |
   | `builtins.py` | Sets and restores the pyRevit `EXEC_PARAMS` builtins (`__revit__`, `__commandpath__`, `__shiftclick__`, …) |
   | `formsstub.py` | Swaps `sys.modules["pyrevit.forms"]` for the run. Each call answers from `inputs["<fn>#<n>"]`, then `inputs["<fn>"]`. An unanswered prompt raises `UnansweredPrompt(BaseException)`, which is recorded, so the run fails fast and never blocks |
   | `outputrec.py` | Replaces `script.get_output` and `get_results` with recorders. The `SystemExit` raised by `script.exit` counts as a normal exit |
   | `dialogs.py` | Subscribes to `DialogBoxShowing` per run. It answers from the request's DialogId→code map; otherwise it tries `OverrideResult(1)`, then `8`. It records every dialog. Its `FailuresProcessing` handler calls `SetProcessingResult` only when `IsTransactionBeingCommitted()` is true |

2. **`py_run_command`.**
   - Request: `{bundle, entry?, args?, inputs?, dialogs?, mode:"emulated"|"native", tx, repeat?, warmup?:1}`.
   - The response adds `{result, stdout, output, prompts, dialogs, failures, tx_count, txNames, delta, timing:{setup_ms, runs_ms[], median, p95, rollback_ms}}`.
   - **Emulated** is the default. It runs `script.py` as `__main__`, or imports it and calls `entry(*args)`. Each repeat runs in its own nested group.
   - **Native** goes through pyRevit's `execute_command_cls`. It suits only bundles that never prompt.
3. **"Formal" performance.**
   - Timings are measured in the live session with the harness group open. Rollback time is reported separately from execution time.
   - Use them to compare runs on the same model for regressions. As absolute production numbers they are approximate.
   - Commit-path timings need the gate open.

## Phase 6: Liminal knowledge graph (Core, CLI, `tools\`, `templates\`)

1. **Config.**
   - Machine level: `%LOCALAPPDATA%\RvtDevHarness\harness.json` holds `liminalGraph.buildOnModelOpen` (**default `true`**), `sliceBudgetMs: 20` and `outputDir`.
   - Repo level: `hotreload.json` holds `liminalGraph: {injectOnSessionStart: true, codeRoots: [...]}`.
   - `Core\Config\HarnessMachineConfig.cs` and the CLI both read these.
2. **L1, the live model schema, in Core.** It ships through `reload-core` and uses the Phase 1 event relay.
   - **`Core\LiminalGraph\SchemaGraphBuilder.cs`** is a stepwise `IEnumerator`. On Idling it works in time slices of at most `sliceBudgetMs`. It walks:
     - categories, families and types;
     - parameter definitions: `StorageType`, `Definition.GetDataType()`, `InternalDefinition.BuiltInParameter`, `ExternalDefinition.GUID`;
     - parameter bindings: `ParameterBindings.ForwardIterator` with `ElementBinding.Categories`;
     - worksets (`FilteredWorksetCollector` when `IsWorkshared`);
     - links;
     - counts and sample ElementIds.
   - **`DocKey.cs`** combines `CreationGUID` with `PathName` or the cloud path.
   - **`GraphWriter.cs`** writes `graphs\<docKey>\l1.json` as graphify-compatible node-link JSON.
   - `DocumentChanged` marks the graph dirty, and the next idle rebuilds it.
   - Read-only ops:
     - `core.graph.status|build|path`;
     - `core.inspect`, which returns an element's class, category and type id, and its params with storage types.
   - The Revit member names above are verified for 2024. Re-verify them for 2025 and 2026 with the `revit-api` skill before writing code.
3. **L2, the code-to-model bridge** (`tools\liminal\extract.py`, new in this repo).
   - It runs on graphify's Python 3.12. That environment ships tree-sitter grammars for **Python, C#, JavaScript and TypeScript** (verified), so one extractor covers all four languages. Tree-sitter also parses py2 syntax that `ast` cannot.
   - It extracts:
     - `BuiltInCategory.*` and `BuiltInParameter.*` chains;
     - `LookupParameter` and `get_Parameter` arguments;
     - `OfClass` and `OfCategory`;
     - GUID literals;
     - family and type name literals, at low confidence;
     - module constants, one hop.
   - Each hit links to the nearest enclosing graphify definition node, matched by `source_file` and line. Existing node ids are reused.
   - The output is an overlay, `graphify-out\liminal.json`, shaped `{schema:"liminal.l2/1", graph_sha256, refs:[...]}`. `graph.json` is never modified.
4. **Join, with no Revit needed.** `rvtharness graph join` reads `l1.json` and `liminal.json` and reports:
   - parameters and categories the code references but the model lacks;
   - storage-type mismatches;
   - shared-parameter GUIDs that are not bound.
5. **L3, run history** (`RunGraphBuilder`, built from the run ledger).
   - Nodes: runs, tests, functions, exceptions and elements.
   - Typical queries: "tests covering function_a" and "last failing runs touching param X".
6. **Surfaces.**
   - CLI: `rvtharness graph summary` (capped at 40 lines and 2 KB) and `rvtharness graph query`.
   - MCP: the `graph_query` tool (ReadOnly) and the resource `rvtharness://graph/summary`.
   - Session start: a **SessionStart hook template** (`templates\hooks\`) runs `rvtharness graph summary --hook` when `injectOnSessionStart` is true. The hook is language-neutral.

## Phase 7: API knowledge graph (CLI, Mcp; works with Revit closed)

1. **`Cli\ApiGraph\ApiGraphBuilder.cs`.**
   - It reads the installed Revit 2024-2027 `RevitAPI.dll` and `RevitAPIUI.dll`, plus their XML docs, through `System.Reflection.MetadataLoadContext` (a CLI-only package).
   - The resolver uses the net48 Framework64 for 2024 and the net8 runtime for 2025 and later.
   - Each node carries a `versions` list.
   - Edges:
     - EXTRACTED: `declares`, `returns`, `param_of`, `inherits`, `obsoleted_by`;
     - INFERRED: ElementId-typed references.
   - The output is `apikg\api-graph.json.gz` plus an index, built with `rvtharness api build`.
2. **Tools (all ReadOnly).**

   | Tool | Returns |
   |---|---|
   | `api_shape(type)` | Members, storage and nullable shape, per-version deltas |
   | `api_member(type.member)` | Overloads, docs, obsoletion |
   | `api_path(from, to)` | A BFS answer to questions like "how do I get from a `Wall` to its `Level`" |
   | `api_verify` | Checks code against the graph (see below) |

   `api_verify` handles each language differently:
   - **C#:** a compile-only check through `SnippetWrapper` and `ISnippetCompiler`.
   - **Python:** the L2 extractor resolves `DB.X.Y` chains against the graph and gives each hit a confidence level.
3. **Fakes export.** `rvtharness api export --format fakes` writes `{revit, types, enums}`, which `LIB\fakes\` consumes. The fakes are strict:
   - an unknown attribute raises an `AttributeError` that names the real type;
   - a wrong argument count raises `TypeError`;
   - read-only properties stay read-only;
   - enums use the real values.

   One parse feeds both the graph and the fakes.
4. **pyRevit layer (optional).** Run graphify AST-only over the installed `pyrevitlib` into `apikg\pyrevit\graph.json`. `api_shape` falls back to it for `pyrevit.*` symbols.

---

## Tool catalog by the five areas

| Area | Tools (new in bold) |
|---|---|
| Issue characterization | **`py_trace`** (with `repro_stub`), **`revit_inspect`**, **`py_fixture_capture`/`_verify`**, `revit_query`, **`run_result`**, **`graph_query`** (L3: "what failed last time"), `harness_logs` |
| Test development | **`py_test`** (inline `source`, selectors, `where:"local"`), **`py_fixture_apply`** (dry run by default), fixture model files, fakes via **`api` export**, `harness_test` (C#) |
| Code verification | **`py_eval`**, **`py_reload`**, **`py_test`** on a function target, `revit_eval`, `revit_preview`, **`api_verify`**, **`api_shape`/`api_member`/`api_path`** |
| Feedback | runId on every result, MCP progress and logging notifications, **`run_status`/`run_result`/`run_wait`**, `rvtharness watch` under Monitor, the opt-in `UserPromptSubmit` alert hook |
| Command execution | **`py_run_command`** (emulated or native, inputs, dialogs, repeat with median and p95), `revit_run`, `harness_build`/`harness_reload_core` |

Annotations:
- **Destructive:** `py_eval`, `py_trace`, `py_fixture_apply` and `py_run_command`. They keep changes only when the human has opened the gate.
- **Not destructive (always rolled back):** `py_test`.
- **Idempotent:** `py_reload`.
- **ReadOnly:** every other new tool.

## Live-Revit spikes (probe each with the harness's own tools, per the delegation caveat, before building on it)

| # | Verify |
|---|---|
| 1 | `PythonBridge` identity and `IsLive` on 2026+, including when two copies of the shim assembly are loaded |
| 2 | IronPython cannot call the now-internal `Open`/`Allow`. A reflection-based tamper through `py_eval` produces SECURITY, a revert and a rolled-back group |
| 3 | `clr.AddReference("RvtDevHarness.Shim")` resolves the already-loaded shim on 2024 (netfx) and 2025+ (net8 ALC), under IPY2712 and IPY342. The registered delegate is replaced cleanly across a pyRevit Reload, and a stale one reports `PyHostUnavailable` |
| 4 | `TransactionGroup` on several open documents at once, and `OpenDocumentFile`/`Close(false)` while a group is open |
| 5 | What `DocumentChanged` reports inside a group for inner commits, and what a group rollback emits |
| 6 | `EditFamily` and `LoadFamily` roll back inside a group |
| 7 | `DialogBoxShowing` fires for an add-in's `TaskDialog.Show` and for Revit warnings, and accepts codes 1 and 8 |
| 8 | Idling cost of the L1 build on a large workshared model, and `DocumentChanged` volume |
| 9 | L1 on linked and cloud documents (DocKey, `DocumentOpened`), and a core reload during an L1 build |
| 10 | Pipe ACL readback, and whether an http.sys registration with a longer prefix on the shim port can intercept requests. If it can, sign requests with HMAC over (ts, method, path, body hash) instead of sending the bearer token |
| 11 | The `pyrevit.forms` stub reaches a bundle's `from pyrevit import forms` under 2.7 and 3.4 |
| 12 | `sys.settrace` and frame `f_locals` work in pyRevit's persistent startup engine |
| 13 | Stateless Streamable HTTP delivers mid-call progress |
| 14 | The pyRevit CLI command that adds an extension search path, and whether a pyRevit Reload picks it up without a Revit restart |

## Verification

**Every change.** Per the CLAUDE.md definition of done:
- both shim TFMs (`-c "Debug R24"`, `"Debug R25"`) and both Core TFMs build clean;
- `RvtDevHarness.Mcp` and the CLI build;
- `scripts\run-unit-tests.ps1` is green;
- `tests\RvtDevHarness.Tests.Revit` builds.

**Bridge library.**
- New `scripts\run-python-tests.ps1` runs `tests\python\` under CPython against the fakes. Add it to the definition of done.
- Red-run each new test on clean HEAD in a worktree: every new test must fail there. The fakes must refuse whatever live Revit refuses.
- In Revit, a self-test suite runs through `py_test`.

**End-to-end, live.** The human runs these, and each result goes in the live-verification log.
1. **Transport refusals.** curl `/core/...` gets 401 without a token, 403 with an `Origin` header, and 415 as `text/plain`. MCP `serve` without a bearer token gets 401.
2. **Bridge.**
   - Run `install-pyrevit`, then a pyRevit Reload. `rvtharness status` shows the Python host and its identity.
   - With the bridge unloaded, `py_eval` returns `PyHostUnavailable`, and every C# tool still works.
3. **Gate behaviour on `py_eval`.**
   - With the gate closed, `tx:"commit"` and `tx:"own"` report the delta with `kept:false`.
   - After the human opens the gate, `commit` keeps the change.
   - A tamper snippet produces SECURITY and `kept:false`.
4. **The `function_a` loop.**
   - `py_test` with an inline `source` fails, with structured output.
   - The agent edits the module, calls `py_reload`, re-runs, and the test passes.
   - Neither pyRevit nor Revit reloads at any point.
5. **Feedback.** `py_test` with `detach` returns a runId. `rvtharness watch <runId>` under Monitor streams one line per test. `run_wait` returns the result after a CLI timeout.
6. **Headless.** `py_run_command` on a forms-driven pushbutton, with `inputs` and `repeat:5`, returns median and p95. An unanswered prompt fails fast.
7. **Liminal graph.** Opening a model builds L1 within budget, with no UI stutter above 20 ms per tick. `graph status` shows it, and a new agent session gets the summary injected.
8. **API graph.** With Revit closed, `api_shape Autodesk.Revit.DB.Wall` works, and `api_verify` flags a snippet that uses a wrong member.

**Where the log goes.** CLAUDE.md names the design doc `C:\Users\mattycakes\.claude\docs\revit-hot-reload-design.md`, but that path is not on this machine. Create `docs\agent-loop-design.md` in this repo to hold this design and its live-verification log. Confirm the canonical location with the human.

## Open risks and decisions

- **The token does not stop the agent.** Any same-user process can read the token. The gate is the control on the agent.
- **Reflection** can reach internals. `PySandbox`, RailSnapshot with the epoch, and the integrity checks detect and revert; they do not contain.
- **The sandbox does not revert** files, borrowed worksets, the shared-parameter path, static state, or threads and Idling handlers a snippet leaves behind.
- **The host can be replaced.** Any pyRevit extension can call `RegisterPythonHost`. A replacement is logged as SECURITY and shows in `status`, but nothing prevents it, because pyRevit gives the bridge no stronger identity.
- **A long Python run blocks the Revit UI**, as any ExternalEvent does. A CLI timeout does not cancel the run; the ledger and `run_wait` recover the result.
- **Version skew.** After the contract bump, an old CLI gets `Unauthorized` or exit 9. Update the CLI in lockstep.
- **Engines.** The bridge runs on IPY2712 and IPY342. Switching engines is the user's per-attachment pyRevit choice, and it affects every extension at once.
- **The API graph is large.** Return slices, never the whole graph. 2027 has no Core TFM yet, so the API graph covers 2027 but live L1 does not.
- **L2 name-literal matches** produce false positives. They are low confidence and never count as `graph join` failures.
- **pyRevit Routes `eval` (research #1) is outside this plan.** The harness never uses Routes. Report the `eval` to pyRevit upstream. Until it is fixed, any installed extension that registers a typed route is exposed.
- **JS/TS assumption.** No Revit-specific JS/TS runtime tooling is planned. L2 extraction and `api_shape` cover JS/TS sources, and the in-Revit tools are language-neutral over JSON. Say so if a JS/TS Revit runtime (for example a WebView panel) needs first-class support.

## Critical files

- **Kernel:**
  - `src\RvtDevHarness.Shim\` — `HttpServer.cs`, `HttpRouting.cs`, `PipeServer.cs`, `TransactionGate.cs`, `SaveSyncGuard.cs`, `RailSnapshot.cs`, `ShimApp.cs`, `McpServerLauncher.cs`, `ShimLog.cs`, `HarnessEventHandler.cs`, `KernelServices.cs`, `CoreHost.cs`;
  - new: `SessionSecret.cs`, `PythonBridge.cs`, `PythonHostRegistry.cs`, `PySandbox.cs`, `AppEventRelay.cs`.
- **Protocol:** `src\RvtDevHarness.Protocol\Messages.cs`, `HarnessContract.cs`.
- **Core:** `src\RvtDevHarness.Core\CoreRouter.cs`, `HarnessCore.cs`; new `PyRouter.cs`, `Config\`, `LiminalGraph\`.
- **MCP:** `src\RvtDevHarness.Mcp\` — `ServeHost.cs`, `HarnessTools.cs`, `HarnessToolArgs.cs`, `RepoPath.cs`, `CliToolRunner.cs`, `BridgeCore.cs`, `McpClientUpstream.cs`, `StaticCatalog.cs`; new `RunTools.cs`, `PyTools.cs`, `ApiTools.cs`.
- **CLI:** `src\RvtDevHarness.Cli\` — `Program.cs`, `HttpTransport`, `SnippetPreflight`; new `Runs\`, `WatchCommand`, `Py*Command`, `InstallPyrevitCommand`, `ApiGraph\`, `Graph*Command`.
- **pyRevit bridge (new):**
  - `pyrevit\RvtDevHarness.extension\startup.py`;
  - `lib\rvtharness_py\` — `pyhost.py`, `runlog.py`, `evaluate.py`, `serialize.py`, `integrity.py`, `reloader.py`, `testing.py`, `trace.py`, `repro.py`, `headless\`, `fakes\`;
  - its tests in `tests\python\`.
- **Tools and templates:** `tools\liminal\extract.py`, `templates\README.md`, `templates\hooks\`.
- **Read only (pyRevit internals):** `pyrevitlib\pyrevit\loader\sessionmgr.py`, `script.py`, `output\__init__.py`, `forms\__init__.py`. `routes\server\router.py` and `server.py` were used for research only.

## Sources

- MCP security best practices (2025-11-25): https://modelcontextprotocol.io/specification/2025-11-25/basic/security_best_practices
- MCP progress utility: https://modelcontextprotocol.io/specification/2025-11-25/basic/utilities/progress
- 2025-11-25 spec update summary: https://workos.com/blog/mcp-2025-11-25-spec-update
- C# SDK Tasks: https://csharp.sdk.modelcontextprotocol.io/concepts/tasks/tasks.html
- CVE-2026-11624 (DNS rebinding against a loopback MCP server): https://www.sentinelone.com/vulnerability-database/cve-2026-11624/
- Python SDK transport security (Host/Origin): https://py.sdk.modelcontextprotocol.io/v2/api/mcp/server/transport_security/
- mcp-servers-for-revit (Python): https://github.com/mcp-servers-for-revit/mcp-server-for-revit-python
- revit-mcp listing: https://glama.ai/mcp/servers/mcp-servers-for-revit/revit-mcp
- PolicyLayer risk rating of `send_code_to_revit`: https://policylayer.com/tools/mcp-servers-for-revit-revit-mcp/send-code-to-revit
- Autodesk Revit public MCP server: https://www.autodesk.com/blogs/aec/2026/06/17/revit-public-mcp-server/
- Revit 2027 What's New: https://help.autodesk.com/cloudhelp/2027/ENU/Revit-WhatsNew/files/GUID-97697CBF-0E11-484E-96E5-4277E3E8D61F.htm
- mcp-debugger (DAP): https://github.com/debugmcpdev/mcp-debugger
- mcp-debugpy: https://lobehub.com/mcp/markomanninen-mcp-debugpy
- pyRevit batch processing: https://pyrevitlabs.notion.site/Batch-Process-Revit-Models-d2c336a656684e2ebbc12371b70ac109
- Claude Code Channels reference: https://code.claude.com/docs/en/channels-reference.md
- CodeGraph for coding agents: https://dev.to/max_quimby/codegraph-the-missing-knowledge-graph-for-5-coding-agents-3b11
- MCP tool annotations: https://azukiazusa.dev/en/blog/mcp-tool-annotations
