# RvtDevHarness — project rules for agents

Hot-reload harness that lets an LLM (via the `rvtharness` CLI) build, hot-load, execute, query and
eval code against a live, human-owned Revit session, with the shim now split into a never-reloadable
kernel plus a hot-loadable core (design §19). Architecture and rationale:
`C:\Users\mattycakes\.claude\docs\revit-hot-reload-design.md`. Operational loop: the `rvtharness`
skill (`.claude\skills\rvtharness\SKILL.md`). Adoption for other repos: `templates\README.md`.

## Layout (what is safe to change)

- `src\RvtDevHarness.Shim` — now a **kernel**: the ONE never-reloadable component (manifest-loaded
  `IExternalApplication`). What stays here and why: manifest entry/`ShimApp`/`OnStartup` order
  (startup-bound); the ONE long-lived `ExternalEvent` + `HarnessEventHandler` + `RequestDispatcher`, both
  loaders + `ImplLoader` (the loading mechanism itself); `CommandInvoker` (gate decision), `QuerySandbox`,
  `TransactionGate`, `SaveSyncGuard`(+State), `RailSnapshot`, `HarnessQueryDetection`, `ResultSerializer`
  (trust boundary / startup-bound); the ribbon commands (human-only control, no protocol path can reach
  them); `ShimLog`; both transports (`PipeServer`, `HttpServer`, `HttpRouting`); the session stamp. The
  change-preview feature's kernel-owned pieces also stay here, for the same reasons: `PreviewSandbox`
  (the always-rolled-back type-based decision belongs next to `CommandInvoker`), `PendingChangeStore`
  (outlives one request, replayed by a ribbon command), `PreviewOverlayServer`/`PreviewOverlayStore`
  (a DirectContext3D server registered once at startup), `PreviewStaleness` (session-long
  `DocumentChanged`/`DocumentClosing` subscription), and the four preview ribbon commands
  (`AcceptChangeCommand`, `RejectChangeCommand`, `PrevOptionCommand`, `NextOptionCommand`) alongside the
  existing gate/guard ones — these four are now a fallback only, hidden by default; shown only while a change is pending and the
  options bar is not showing.
  Also kernel, for the same human-only-control-surface reason: `PreviewOptionsBar`/`PreviewOptionsBarModel`
  (the WPF strip injected into Revit's ribbon root grid in the slot Revit's own Options Bar uses; the
  model is Revit-free and link-compiled into the unit tests), `PreviewDecisions` (the shared Accept/
  Reject/Cycle bodies used by both the options bar and the fallback ribbon commands), and
  `PreviewDecisionEvent` (a SECOND, kernel-private long-lived `ExternalEvent` created once in
  `ShimApp.OnStartup`, because a modeless WPF click handler cannot call the Revit API directly and
  hot-loaded code cannot own an `ExternalEvent`). `ChangeSetCapture`/`PreviewHandler` (geometry/identity
  capture, op routing and shaping for `preview`/`preview-clear`) are Core, per the usual rule below. Full
  placement reasoning: `docs\change-preview-design.md` §6/§11. The Phase 1 hardening (design:
  `docs\agent-loop-design.md`) added more kernel-owned components: `SessionSecret` (the per-session token,
  generated and published at startup; startup-bound), `RailTamper` (the tamper message and response-shaping
  helpers next to `RailSnapshot`; same trust-boundary reason), `RunScope` in `ShimLog` (the per-request run
  tag; logging is startup-bound), `PythonBridge`/`PythonHostRegistry` (the one registration point for a
  Python host, which outlives core reloads; trust boundary), `PySandbox`/`PySandboxDecision` (the
  always-rolled-back sandbox and the keep decision for Python runs, next to `CommandInvoker`), and
  `AppEventRelay`/`AppEventRevitSource` (session-long Revit event subscriptions, with owner-scoped,
  rail-bracketed delivery to the core). Any
  change here needs a shim reinstall with Revit closed plus a human restart — and a **Protocol** change
  also needs a shim reinstall (the contract-version rule: shim and core must agree on
  `ProtocolConstants.ContractVersion`, checked at `reload-core` time, exit 9 on mismatch). It must stay
  **zero-dependency** (Revit API + `RvtDevHarness.Protocol` only): a live Serilog version conflict from
  another add-in once killed it. Never add a PackageReference to it — the shim may reference
  Revit-shipped `AdWindows.dll` via the reference-only `Nice3point.Revit.Api.AdWindows` package
  (`ExcludeAssets=runtime`), which is not a runtime dependency and copies nothing into bin; still never
  a PackageReference that copies anything into bin. No dialogs (`TaskDialog`/
  `MessageBox`) anywhere in shim code — a modal blocks the UI thread and every request times out. The one exception is
  the human-opened `StartupSettingsWindow`, which holds the work-item slot so requests get `busy` at once. It also
  carries the MCP server's human-ribbon-only launcher (`McpLauncherConfig`, `McpServerLauncher`,
  `ToggleMcpServerCommand`, `RibbonState`'s "MCP Server" button) — see `src\RvtDevHarness.Mcp` below. Also
  kernel: `HarnessStartupConfig` (reads the human's `startup.json`) and `StartupRailSeal` (startup-bound), and
  `EditStartupSettingsCommand`/`StartupSettingsWindow`/`StartupSettingsForm` (the human-only "Startup Settings"
  form, opened from the panel's slide-out; OK saves and approves), `StartupApproval` (the approval of one exact
  `startup.json`).
- `src\RvtDevHarness.Mcp` — net8 console, **no Revit references**. `RvtDevHarness.Mcp.exe serve` hosts a
  loopback Streamable-HTTP MCP server (spawned only by the shim's ribbon "MCP Server" button, or once at
  Revit start by the human's startup.json `mcpAutoStart` (design §24), never by a protocol path); `RvtDevHarness.Mcp.exe stdio` is an MCP server-over-stdio that is itself an MCP client
  of that HTTP server, for Claude Code/Desktop to launch directly. Both verbs are a façade over the
  `rvtharness` CLI verbs (`HarnessTools`/`HarnessResources` → `CliToolRunner` → `ICommand`, in-process) —
  nothing MCP-shaped runs inside Revit itself, to avoid a `System.Text.Json`/`Microsoft.Extensions`
  version conflict with the shim's zero-dependency rule. Design §20.
- `src\RvtDevHarness.Core` — the hot-loadable **core** (design §19): op routing (`run`/`query`/`eval`)
  and the response shaping that used to live inline in the shim, plus `DescribeStatus()`. References only
  `RvtDevHarness.Protocol` (`Private=false`) + the Revit API — never the shim. Hot-swapped in seconds via
  `rvtharness reload-core`, no Revit restart. This is where new request handling and features land. It is
  long-lived and runs on transport threads, so it is **inside the trust boundary**: it is not subject to
  the type-based gate decision (that invariant now covers hot-loaded impls only) — but any impl it invokes
  still goes through the gated `CommandInvoker` path exactly as before.
- `src\RvtDevHarness.Protocol` — netstandard2.0, zero dependencies, hand-rolled `JsonCodec`. Shared by
  shim, core and CLI, and now also carries `IHarnessKernel`/`IHarnessCore`/`HotLoadOutcome` (design §19.3).
  Additive changes only (new ops/fields with defaults); never renumber `ExitCodes`.
- `src\RvtDevHarness.Cli` — net8 console, **no Revit references**. The LLM-facing surface.

**Put new request handling and features in Core, not the shim; a shim change needs a human restart
cycle, a core change needs `reload-core`.**
- `src\RvtDevHarness.Graph` — net8 library, **no Revit references**: the model graph an agent asks about. Core's
  `Graph\` extracts it to files; this library loads those into one SQLite file per Revit session
  (`GraphLoader` → `SqliteGraphStore`) and answers from it (`GraphQueries`, `GraphToolbox`, `GraphSql`). Reached
  through `rvtharness graph` and the MCP tools `revit_graph`/`revit_graph_scan`. Queries go through `IGraphView`, so
  the storage engine can be replaced. `GraphSql` runs SQL written by an agent: keep its read-only connection and
  authorizer. `src\RvtDevHarness.Graph.GraphQL` is an earlier GraphQL surface, used by the unit tests only.
- `samples\RvtDevHarness.SampleAddin` — hot-loadable impl. Impls reference only Revit API + BCL
  (design §12): never a harness assembly. Read-only intent is declared by an attribute the impl
  defines itself, matched by name `RvtDevHarness.HarnessQueryAttribute`.
- `tests\RvtDevHarness.Tests.Unit` — Revit-free NUnit; run anytime: `scripts\run-unit-tests.ps1`.
  Revit-free shim sources are link-compiled into it; keep new shim helpers Revit-free where possible.
  Note: `SkillCommandTests` asserts against a hardcoded fixture, not the real
  `.claude\skills\rvtharness\SKILL.md` — editing that file is NOT test-protected; check its frontmatter
  by hand (or via `rvtharness skill`) after any edit.
- `tests\RvtDevHarness.Tests.Revit` — in-Revit dogfood via ricaun; needs a live Revit 2024 and a
  human. Never send a blocking pipe/HTTP `run` from a test (UI-thread deadlock); `/ping` is safe.

## Build / test conventions

- Build per project with a Revit Configuration: `dotnet build <csproj> -c "Debug R24"`, where
  `-c "Debug R23"`/`"Debug R24"` is net48, `"Debug R25"`/`"Debug R26"` is net8.0-windows and
  `"Debug R27"` is net10.0-windows. The `.sln` has no `Debug R2x` configuration — do not build the solution
  with it. Always `-p:SkipAddinDeploy=true` for impl builds (the CLI does this for you). Core builds the
  same way: `dotnet build src\RvtDevHarness.Core\RvtDevHarness.Core.csproj -c "Debug R24"` /
  `-c "Debug R27"`. MCP builds as an ordinary net8 console — one Configuration, no Revit version split:
  `dotnet build src\RvtDevHarness.Mcp\RvtDevHarness.Mcp.csproj -c Debug`. `rvtharness install-mcp` is
  Revit-open-safe (unlike `install-shim`, which needs Revit closed).
- Definition of done for any change: `pwsh -File scripts\build-matrix.ps1` green (Shim, Core and Sample
  for R23-R27, plus the shim zero-dependency bin allow-list; Sample R23/R27 rows may print SKIPPED only if
  the Sample csproj lacks them), `scripts\run-unit-tests.ps1` green, `tests\RvtDevHarness.Tests.Revit`
  builds (it stays 2024-only); behavior that needs live Revit is listed explicitly for the human to
  verify (the design doc keeps a live-verification log — extend it, don't skip it). The unit tests link-compile Revit-free Core sources (same pattern as the
  shim's `LoaderNet48`/`RailSnapshot`), so a Core-only change can still break the unit suite.
- Supported Revit years: 2023, 2024 (net48), 2025, 2026 (net8.0-windows), 2027 (net10.0-windows). 2027 is
  build + unit tests only until Revit 2027 is installed (live checks: `.claude\worklog\hv-session.md`);
  2019-2022 are not supported. The plain `Debug`/`Release` configuration means Revit 2024.
- Revit 2023 has a 32-bit ElementId: for any `ElementId.Value` or `long` constructor use an `#if R23`
  branch (`IntegerValue` / `int` ctor) and leave the other years' lines unchanged.
- Never commit unless asked. Never work on `main`; branch first.

## Safety rails the harness enforces (do not weaken)

- **Transaction gate** (`TransactionGate`, shim): closed at every Revit start unless the human's `startup.json`
  (`%LOCALAPPDATA%\RvtDevHarness\startup.json`) says otherwise; it is read once in `OnStartup`, and
  `StartupRailSeal` then makes the startup openers refuse for the rest of the session. An open gate or a
  lifted guard in that file counts only while the human's approval (`StartupApproval`, `startup.approved`, written by OK on the Startup Settings form)
  matches the file's SHA-256; a harness run that writes the approval has it deleted when the run ends
  (`StartupApprovalRail`). Accepted residual: a program running as the same Windows user, or run code that acts
  after that check, can still forge the approval. Agents never create or edit either file. A hot-loaded type that
  is not marked `[RvtDevHarness.HarnessQuery]` is refused (`gate-closed`, exit 8) until a human opens
  it with the gate toggle ("Gate CLOSED"/"Gate OPEN") on the RvtDevHarness ribbon. The decision is made on the loaded TYPE in
  `CommandInvoker.Invoke`, never on the request's op string. There is no protocol path to open it.
  A marked (query) type running while the gate is closed executes inside a shim-owned transaction
  that is always rolled back (`QuerySandbox`), so the marker buys read access only; and the shim
  snapshots gate + guard around every hot-loaded execution and reverts any change toward more
  permissive; keeps a change toward less permissive (`RailSnapshot`, logged as SECURITY).
- **Save/Sync guard** (`SaveSyncGuard`, shim): cancels `DocumentSaving`, `DocumentSavingAs`,
  `DocumentSynchronizingWithCentral` by default; only the human Save/Sync toggle (ribbon) lifts
  it for the session, or the human's `startup.json` starts it lifted (same one-time read and seal). The CLI's preflight (`SnippetPreflight`) refuses, before anything is built:
  for both verbs `.Save(`, `.SaveAs(`, `SynchronizeWithCentral`; for `query` additionally
  `Transaction`, `SubTransaction`, `TransactionGroup`, `.Delete(` and reflection (`GetMethod(`,
  `Invoke(`, `dynamic`). Preflight is defense-in-depth; the shim-side rails are the real controls.
- Loopback only: the shim's HTTP listener binds `http://127.0.0.1:<port>/` and nothing else.
- **Session token** (`SessionSecret`, shim): a 64-hex per-session secret, published owner-only at
  `sessions\<pid>.token` and never logged. The pipe requires it in the request envelope and HTTP requires it
  as `X-RvtHarness-Token`; HTTP checks run in the order Host, Origin, token, route, Content-Type. The MCP
  HTTP server requires it as a Bearer and refuses to start without it (the shim hands it to that child only
  through its environment). An unauthenticated `GET /ping` returns only `{"ok":true,"v":2}`. Exit code 10
  (`unauthorized`) means the token was missing or rejected.
- **Python runs** (`PySandbox`/`PySandboxDecision`, `PythonBridge`/`PythonHostRegistry`, shim): a Python run
  executes only through `PySandbox` on the UI thread, inside one kernel-owned rollback group per open
  document. Its changes are kept only when the request asked to keep, the human-opened gate was open at the
  start and at the end of the run, the gate epoch did not change, the rails were untouched and the host did
  not fail; otherwise everything is rolled back. No protocol path opens the gate for Python. A hot-loaded run
  cannot replace the registered Python host unnoticed: the kernel checks the host slot around hot-loaded
  executions. The check covers run, query, eval, preview, Accept replay and ribbon Re-run, and also the
  unload of the hot-loaded impl on each of those paths; a change is restored (or cleared when it cannot be
  restored) and logged SECURITY. Residuals (deferred API work, the `PostCommand` question):
  `docs\agent-loop-design.md`.
- **Preview sandbox + replay permit** (`PreviewSandbox`, `PendingChangeStore`, `TransactionGate`'s
  one-shot permit): a `[RvtDevHarness.HarnessPreview]`-marked type is refused on `/run`, `/query` and
  `/eval` regardless of gate state (`ErrorCodes.PreviewOnly`) — only `/preview` (dry-run inside a
  harness-owned `TransactionGroup` that is ALWAYS rolled back, gate never consulted) or
  the human's **Accept** (options bar, or the fallback ribbon button; one-shot replay permit, issued
  only by that human decision, consumed by `CommandInvoker.Replay`) may run one. No protocol path
  issues a permit or opens the gate for a replay.
- **Trust boundary (design §19.4):** the core is harness code INSIDE the trust boundary — long-lived,
  runs on transport threads, not subject to the type-based gate decision. What still holds: no protocol
  path opens the gate or lifts the guard; impls the core invokes still go through `CommandInvoker`
  (gate + `QuerySandbox` + `RailSnapshot`); the kernel brackets every core `Start`/`Stop` and every UI-
  thread work item with `RailSnapshot`; `last-core.json` autoload is hash-verified before use; the
  `RvtDevHarness.Shim` assembly stays unresolvable from hot-loaded code. By design, core code runs
  **unbracketed** on transport threads (`HandleRequest`, `DescribeStatus`) — bracketing there would race
  a human's own ribbon clicks.

## Session ownership

The human starts/stops Revit, approves the security dialog, opens the gate, and lifts the save guard.
The agent never launches or kills Revit and never runs `install-shim` while any Revit is open. The
agent never attaches a dump, profiler or debugger tool to a Revit process (added 2026-11-11:
`dotnet-dump collect` hung Revit 2025 and Windows closed it); if a dump is the only way forward, the
human runs it on a session with nothing unsaved. Stash
unrelated add-in manifests at session start and restore them at the end (skill: "Add-in manifest
stash"; shared-assembly rule).

## Delegation (Claude Code)

Gate/guard/preflight code and anything touching `SaveSyncGuard`, `TransactionGate`,
`HarnessQueryDetection`, `HttpServer`, `SnippetPreflight`, `CoreHost`, `KernelServices`,
`CoreHostLogic`, `ProtocolBinder*`, `HarnessEventHandler`, `RequestDispatcher`, `ServeHost`,
`BridgeCore`, `McpServerLauncher`, `ToggleMcpServerCommand`, `PreviewSandbox`, `PendingChangeStore`,
`HarnessPreviewDetection`, `AcceptChangeCommand`, `PreviewDecisions`, `PreviewDecisionEvent`,
`PreviewOptionsBar`, `PreviewStaleness`, `SessionSecret`, `RailTamper`, `PythonBridge`,
`PythonHostRegistry`, `PySandbox`, `PySandboxDecision`, `AppEventRelay`, `AppEventRevitSource`,
`HttpRouting`, `PipeServer`, `McpClientUpstream`, `SessionRouter`, `SessionPin`, `HarnessStartupConfig`,
`StartupRailSeal`, `StartupApproval`, `StartupSettingsForm`, `StartupSettingsWindow` or `EditStartupSettingsCommand` goes to `security-executor`. Mechanical
work (templates, docs, tests that follow an existing pattern) goes to `mech-executor`/`task-rabbit`.
Consult the `revit-api` skill before writing any `Autodesk.Revit.*` call; verify member names in its
reference files, never from memory.

## graphify

This project has a knowledge graph at graphify-out/ with god nodes, community structure, and cross-file relationships.

Rules:
- When graphify-out/graph.json exists, run `graphify query "<question>"` before your first grep, search or source-file read for a codebase question, and put this rule in every subagent prompt that explores code. Read raw files only for lines the graph or an earlier read already located. Use `graphify path "<A>" "<B>"` for relationships and `graphify explain "<concept>"` for focused concepts. These return a scoped subgraph, usually much smaller than GRAPH_REPORT.md or raw grep output.
- If graphify-out/wiki/index.md exists, use it for broad navigation instead of raw source browsing.
- Read graphify-out/GRAPH_REPORT.md only for broad architecture review or when query/path/explain do not surface enough context.
- After modifying code, run `graphify update .` to keep the graph current (AST-only, no API cost).
- graphify-out/ is git-ignored and regenerable: never commit it. A fresh clone or worktree has no graph until `graphify update .` is run there. Do not suggest skipping the graph rebuild or its hooks.
