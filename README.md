# RvtDevHarness

A hot-reload dev harness that lets an LLM agent (or a human) **edit → compile → hot-reload →
execute** Revit add-in commands, and run tests, against a **live, human-owned** Revit session —
with **no Revit restart** on impl-DLL rebuilds and **no security-dialog re-prompt**. It closes the
two verbs the agentic Revit loop was missing: *reload* (any add-in change used to force a full Revit
restart) and *execute* (running one `IExternalCommand` on demand and reading its result, outside the
test path). The impl DLL is hot-loaded per invocation via a named pipe into a running Revit process;
the only never-reloadable component — a tiny manifest-loaded shim — is kept as small and stable as
possible.

---

## Architecture

Three components plus consumer templates. The split isolates the one never-reloadable piece (the
shim) from everything the agent iterates on (the impl DLL, hot-loaded per invocation).

```
  ┌─────────┐  invokes   ┌──────────────┐   JSONL over          ┌───────────────────────────┐
  │  agent  │───────────▶│  rvtharness  │   named pipe          │      Shim (in Revit)      │
  │  (LLM)  │            │  CLI (net8)  │══════════════════════▶│  PipeServer thread        │
  └─────────┘            └──────────────┘  \\.\pipe\            │   claims 1 work-item slot │
       ▲                        ▲          rvtharness.<pid>     │   ExternalEvent.Raise()   │
       │  exit code +           │  result payload (JSONL:       │        │                  │
       │  stdout JSON           │  ack, then result)            │        ▼ UI thread        │
       └────────────────────────┴──────────────────────────────│  HarnessEventHandler:     │
                                                                │   hot-load impl DLL       │
                                                                │   build ExternalCommand-  │
                                                                │   Data (reflection)       │
                                                                │   invoke Execute          │
                                                                └───────────────────────────┘
```

- **Shim** (`src\RvtDevHarness.Shim`) — a tiny manifest-loaded `IExternalApplication`, multi-targeted
  net48 (Revit 2023-2024) / net8.0-windows (2025-2026) / net10.0-windows (2027). The **only** component loaded the old way (at Revit
  startup via a `.addin` manifest) and the only one whose change forces a restart. At `OnStartup` it
  creates one long-lived `ExternalEvent`, starts the pipe server, writes a session stamp, probes
  whether it can construct an `ExternalCommandData`, and builds a one-button "Re-run last" ribbon.
  Repo-agnostic: one machine-wide install per Revit version serves every consumer repo.
- **CLI** (`src\RvtDevHarness.Cli`, `rvtharness`) — net8 console, **no Revit references**. The
  LLM-facing interface: resolves `hotreload.json`, discovers sessions (process enumeration + a
  pipe-exists probe + session stamps), drives the pipe, maps outcomes to exit codes.
- **Protocol** (`src\RvtDevHarness.Protocol`) — netstandard2.0, **zero dependencies**. Message
  records, a hand-rolled flat JSON codec (deliberately avoids the Revit-preloaded-JSON version
  conflict class), pipe naming, session stamp, `hotreload.json` model, build-stamp canary,
  `ExitCodes`, `RevitVersionMap` (the token scheme). Shared by shim and CLI.

Per invocation, `reload-run hello` → CLI resolves `hello` from `hotreload.json` → connects to
`\\.\pipe\rvtharness.<pid>` → the shim's pipe thread claims a single work-item slot, raises the
`ExternalEvent`, acks, and awaits a `TaskCompletionSource` → the handler runs on the UI thread,
hot-loads the impl (net48 temp-copy + `LoadFile`; net8 collectible ALC + `LoadFromStream`),
reflection-constructs `ExternalCommandData`, invokes `Execute`, returns the payload → CLI prints it
and maps to an exit code.

---

## CLI commands

| Command | Flags | Behavior |
|---|---|---|
| `status` | `[--session ID] [--pid N] [--revit-version V] [--json]` | Discover Revit sessions with a shim pipe, report the selected session's freshness + `hotreload.json` validity. Read-only. |
| `sessions` | `[--json]` | List every running Revit with its session id, year, window title and MCP state. Contacts no session, so it answers while Revit is busy. Exit 0 even when empty. |
| `config` | `[--validate]` | Print the resolved `hotreload.json`, or `--validate` it (exit 0 = OK, else 7). |
| `build` | `[name] [--revit-version V] [--json]` | `dotnet build -p:SkipAddinDeploy=true`; reports the freshness-canary sidecar stamp. |
| `run` | `[name] [--session ID] [--pid N] [--revit-version V] [--timeout S] [--json] [--pipe NAME]` | Hot-load + execute over the pipe **without** building. No name = re-run last. |
| `reload-run` | `[name] [--session ID] [--pid N] [--revit-version V] [--timeout S] [--json] [--pipe NAME]` | The core verb: build → run → gate on the canary (payload stamp vs disk sidecar). |
| `query` | `"<expr\|stmts>" \| --file P` `[--using NS,...] [--session ID] [--pid N] [--revit-version V] [--timeout S] [--port N] [--json]` | Compile a **read-only** snippet to a scratch project and run it over HTTP; result is JSON-serialized. Exempt from the transaction gate. |
| `eval` | `"<stmts>" \| --file P` `[--using NS,...] [--transaction "name"] [--session ID] [--pid N] [--revit-version V] [--timeout S] [--port N] [--json]` | Same pipeline, but **model-mutating**: the human-controlled transaction gate must be open (else exit 8). `--transaction` wraps the body in a started/committed `Transaction`. |
| `skill` | `show\|install <file> [--path P]` | Print or replace the `rvtharness` Claude skill file (backs up the old one). Pure file I/O; no Revit session needed. |
| `test` | `[args...]` | **Delegates** to the repo's `testRunner` script from `hotreload.json`; passes its exit code through verbatim; forwards extra args. |
| `logs` | `[--since-run] [--errors] [--file PATH] [--tail N]` | Render a CLEF log human-readably (source: `--file` > config `logs.clef` > shim's own CLEF). Default tail 50. |
| `install-shim` | `--revit-version V [--source DIR]` | Deploy the shim to `%LOCALAPPDATA%\RvtDevHarness\shim\<V>\` + write the `.addin` manifest to `%APPDATA%\…\Addins\<V>\`. Refuses to redeploy while Revit runs unless byte-identical. |

`run`, `reload-run` and the ribbon's **Re-run last** all dispatch through the same transaction gate as
`eval`: a command type that does not carry `[RvtDevHarness.HarnessQuery]` now requires the gate to be
open, and comes back as exit 8 otherwise.

### Exit codes (`RvtDevHarness.Protocol.ExitCodes`)

| Code | Meaning |
|---|---|
| **0** | ok |
| **1** | failure (build / test / command threw) |
| **2** | no Revit running |
| **3** | Revit running but no shim pipe / no HTTP port for `query`-`eval` (shim not loaded, or its HTTP listener never bound) |
| **4** | shim stale (rebuilt/redeployed since Revit started → human restarts Revit) |
| **5** | busy / `ExternalEvent` timeout (Revit likely on a modal dialog) |
| **6** | stale impl load (freshness-canary mismatch) |
| **7** | usage / config error, ambiguous session (pass `--session`, see `rvtharness sessions`), or a snippet refused by preflight |
| **8** | transaction gate closed — a human must click **Open Gate** on the RvtDevHarness ribbon |
| **9** | core contract mismatch (reinstall the shim) |
| **10** | unauthorized (session token missing or rejected; update CLI and shim together) |
| **11** | no Python host registered |

---

## Quickstart (dev loop against this repo's sample)

Prerequisite: the shim is installed for your Revit version (`rvtharness install-shim
--revit-version 2024`, with Revit closed) and the human has started Revit and approved the dialog
once. This repo's own `hotreload.json` (at the root) drives the `RvtDevHarness.SampleAddin` commands:
`hello`, `throw`, `static-state`, `ui-app`.

```
rvtharness status                  # confirm a session with a shim pipe (exit 0)
rvtharness reload-run hello        # build sample -> hot-load -> Execute -> canary OK
# ...edit HelloCommand.Execute's greeting in samples\RvtDevHarness.SampleAddin\...
rvtharness reload-run hello        # new greeting returned from the SAME live session, no restart
rvtharness run throw               # exit 1 with the full stack from inside Revit
rvtharness logs --since-run        # what was logged during that run
```

For **adopting the harness in your own add-in repo**, see `templates\README.md`.

An MCP client can drive the same loop directly — see "MCP" below.

---

## Repo layout

```
RvtDevHarness\
├── RvtDevHarness.sln, Directory.Build.props
├── hotreload.json                       self-test / dogfood config (drives the sample commands)
├── src\
│   ├── RvtDevHarness.Protocol\          Messages, JsonCodec, PipeNaming, SessionStamp,
│   │                                     HotReloadConfig, BuildStamp, ExitCodes, RevitVersionMap
│   ├── RvtDevHarness.Shim\              ShimApp, PipeServer, HarnessEventHandler, loaders,
│   │                                     ReRunLastCommand, ShimLog, .addin (net48 + net8 + net10)
│   └── RvtDevHarness.Cli\               Program (hand-rolled args), RevitDiscovery, PipeClient,
│                                         Commands\* (status/config/build/run/reload-run/test/
│                                         logs/install-shim)
├── samples\RvtDevHarness.SampleAddin\   HelloCommand, ThrowCommand, StaticStateCommand,
│                                         UiAppCommand (duck-typed Execute(UIApplication) fallback)
├── templates\                           hotreload.sample.json, HotReload.targets (canary),
│                                         ensure-rvtharness-shim.ps1, README.md (adoption guide)
├── tests\
│   ├── RvtDevHarness.Tests.Unit\        net8 NUnit, Revit-free
│   └── RvtDevHarness.Tests.Revit\       ricaun harness; link-compiles the loader sources
└── scripts\                             run-unit-tests.ps1, run-revit-tests.ps1,
                                          ensure-revittest-app.ps1
```

---

## Testing

### Unit tests (Revit-free, ~199 tests)

```powershell
scripts\run-unit-tests.ps1
```

Runs `tests\RvtDevHarness.Tests.Unit` (net8 NUnit) and writes TRX under
`logs\dev\testresults\unit-latest.trx`. No Revit required.

### In-Revit dogfood tests (5 tests, need a live Revit 2024 + listener)

```powershell
scripts\run-revit-tests.ps1
```

Runs `tests\RvtDevHarness.Tests.Revit` (5 tests: Hello / StaticState / Throw / Canary /
ShimCoexistence) inside a **live Revit 2024** session via the ricaun.RevitTest harness. It preflights
the test listener (`ensure-revittest-app.ps1`, shared-AddInId arbitration), builds the sample impl +
test project with `SkipAddinDeploy`, cross-checks the TRX counters, and self-heals the listener
afterward. With no Revit running it exits **2**; with Revit but no listener pipe, **3** — ask the
human to start (or restart) Revit 2024 and approve the dialog. The tests dogfood the loader sources
directly (link-compiled), never a blocking round-trip through the pipe from the UI thread (that would
deadlock).

---

## MCP

`RvtDevHarness.Mcp.exe` (`src\RvtDevHarness.Mcp`, net8, no Revit references) exposes the same
`status`/`query`/`eval`/`run`/`build`/`reload-core`/`test`/`logs`/`config` loop as MCP tools. `serve` is
a loopback Streamable-HTTP server started only by the shim's ribbon "MCP Server" button; `stdio` is an
MCP server-over-stdio that Claude Code/Desktop launch directly and that itself bridges to `serve` over
HTTP — nothing MCP-shaped runs inside Revit. This repo's own `.mcp.json` wires the `stdio` bridge in for
Claude Code. Run `rvtharness install-mcp --print-config` for the Claude Desktop/Code config snippets.
Use `install-mcp --config-only` when a Claude Code or Claude Desktop session already has the bridge
open, since the running exe is locked and a redeploy would otherwise be refused.
Step-by-step client setup (Claude Desktop config, `mcp.json` repo allow-list, per-session steps,
troubleshooting): [CONNECTIONS.md](CONNECTIONS.md).
Full architecture, security notes, and the live-verification log: design doc §20. Operational details
(tool→verb table, ribbon labels, client wiring): the `rvtharness` skill's "MCP" section.

This repo's checked-in `.mcp.json` uses Claude Code's documented `${CLAUDE_PROJECT_DIR:-.}` expansion
for `--repo` (env-var expansion in `.mcp.json` is documented at
https://code.claude.com/docs/en/mcp; `CLAUDE_PROJECT_DIR` is set in the spawned server's own
environment rather than Claude Code's, so a project-scoped `.mcp.json` entry must supply the `:-.`
fallback — which also makes the bridge fall back to its own cwd, matching the bridge's own default),
so it works unmodified on any machine/clone; only the `${LOCALAPPDATA}` exe path is machine-local,
expanded the same way. `rvtharness install-mcp --repo <path> --write-mcp-json` regenerates this same
portable `.mcp.json` entry if it's ever missing or out of date.

## Verified matrix (2024/2025 live 2026-07-23; others build-only)

| Revit | Runtime | Status |
|---|---|---|
| **2023** | net48 | **Builds clean** (`Debug R23`, 32-bit ElementId `#if R23` branch); not live-tested - see `.claude\worklog\hv-session.md`. |
| **2024** | net48 | **Live-proven** — full `reload-run` loop, throw/static-state, timeout/abandon path, exit-4-by-design, in-Revit dogfood 5/5, shim⇄listener coexistence. |
| **2025** | net8 | **Live-proven** — net8 shim loaded, `canConstructCommandData=True`, tokenized `Debug R25`/`net8.0-windows`, collectible-ALC fresh statics, steady `alcLeaks: 1`, dual-session routing with 2024. |
| **2026** | net8 | **Builds clean, live pending** (`.claude\worklog\hv-session.md`) — the `Debug R26` configuration compiles; no live Revit 2026 session was exercised. |
| **2027** | net10.0-windows | **Builds clean, unit-tested** (`Debug R27`); live verification deferred until Revit 2027 is installed. |

Run `pwsh -File scripts\build-matrix.ps1` to build every supported year.

Revit 2025.5 and 2026.5 run on .NET 10 instead of .NET 8
([Autodesk](https://blog.autodesk.io/autodesk-desktop-products-2025-2026-net-10-updates/)). The harness keeps
its net8.0-windows builds for both years, because those also load on the earlier updates. Run
`scripts\run-unit-tests.ps1 -Net10` to test that build on the .NET 10 runtime. It has not been checked in a live
2025.5 or 2026.5 session.

`ExternalCommandData` reflection-construct is **verified on 2024 and 2025**; a duck-typed
`Execute(UIApplication)` fallback exists for versions where the probe reports false (design §9).

---

## Further reading

- **Design doc** (authoritative architecture, threading model, session-ownership, exit-code
  rationale, full live-verification logs, unverified-assumptions register):
  `C:\Users\mattycakes\.claude\docs\revit-hot-reload-design.md`.
- **Adoption guide** (wire the harness into your own add-in repo):
  [`templates\README.md`](templates/README.md).
