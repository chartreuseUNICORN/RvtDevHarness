# Execution strategy — agent-loop hardening plan

Plan under execution: `.claude\worklog\we-need-to-harden-adaptive-mist.md` (7 phases). This document is the
operating manual for executing it with the orchestrator → project-manager → software-engineer chain, an
independent auditor on every work package, and a researcher ahead of every external-API touch. Agents read
this file; keep it current.

Status (2026-11-09): Phase 0 complete on branch `feat/mcp-hardening` (off `main` at `a934530`). WP-0.1, 0.2a, 0.2b, 0.3, 0.4 and 0.5 are implemented, audited PASS and committed (`68679f9` carries 0.3+0.4; `03de69e` carries 0.5; earlier commits carry 0.1/0.2a/0.2b). Unit suite 1041/1041. The H0 human checkpoint passed on Revit 2024 on 2026-11-09 (rows H0.0–H0.7 in `docs\agent-loop-design.md` §3, three findings in its §4). Phase 0 was merged to `main` on 2026-11-10 (PR #4, merge `d779eb9`) and `feat/kernel-v3` was cut from it; Phase 1 status is under "Phase 1 outcome" and "H1 progress" in §4. The user has given a standing OK to commit each Phase 1 WP locally once its audit passes (no push/PR without asking). Update 2026-11-16: PR #5 (Phase 1) merged to `main` (`0a674c8`). Phase 1.5 (binding-before-Phase-3 hardening, branch `feat/kernel-hardening-1.5`) and Phase 2 (branch `feat/pyrevit-bridge`, worktree `..\RvtDevHarness-pyrevit`) are planned; the deferred H1 rows run first. Plan: `~\.claude\plans\pull-main-and-generate-purrfect-puzzle.md`. Update 2026-11-16 (WP-1.16): Phase 1.5 WPs 1.10a-d, 1.11a, 1.11b, 1.13, 1.14, 1.15, 1.15b and 1.15c are committed; 1.12 is in audit; outcome, residuals and the Phase 2/3 spec invariants are in `docs\agent-loop-design.md` §12; the H1.5 human checklist is `.claude\worklog\h1.5-session.md`.

---

## 1. Plan review — what the review found and what it changes

Verified against the working tree (librarian pass, 17 claims, all TRUE):

| Plan claim | Evidence |
|---|---|
| Shim HTTP checks only loopback | `src\RvtDevHarness.Shim\HttpServer.cs:214` |
| `TransactionGate.Open()` / `SaveSyncGuard.Allow()` public static | `TransactionGate.cs:31`, `SaveSyncGuard.cs:35` |
| Pipe has no ACL | `PipeServer.cs:92-97` (`PipeOptions.None`) |
| MCP serve: `AllowEmptyHosts=true`, no bearer; Origin rejected only when non-loopback | `ServeHost.cs:70`, `:96-107` |
| `harness_logs.file` is an arbitrary path | `HarnessTools.cs:371` |
| 11 tools, zero annotations, every one takes `repo` | `HarnessTools.cs` |
| MCP SDK 2.2.0 | `RvtDevHarness.Mcp.csproj:15` |
| ContractVersion 2, wire `v` | `Messages.cs:16`, `:103` |
| Exit codes 0-9, highest 9 (`CoreContractMismatch`) | `ExitCodes.cs` |
| `RailSnapshot` captures GateOpen, SaveGuardActive, ReplayPermitPending; no epoch | `RailSnapshot.cs:83` |
| `serve` child gets `--port --pid [--repo]` on argv, no env | `McpServerLauncher.cs:648-656` |
| CoreRouter ops: run, query, eval, preview, preview-clear | `CoreRouter.cs:45-62` |
| `testRunner` runs a `.ps1` under `-ExecutionPolicy Bypass` | `hotreload.json:36`, `Cli\Commands\TestCommand.cs:61` |
| All 14 named test classes exist; no `tests\python`, no `pyrevit\` | `tests\RvtDevHarness.Tests.Unit\` |

Corrections and decisions the review adds to the plan:

1. **Delegation caveat is stale.** `security-executor`, `mech-executor`, `task-rabbit` exist at user level. This
   strategy replaces them for this programme with four project roles (§2). The plan's "python" rows map to
   `software-engineer` with the Python 2/3 rules in the brief.
2. **Design doc location.** `C:\Users\mattycakes\.claude\docs\revit-hot-reload-design.md` DOES exist on this
   machine (plan says it does not). Decision: the design and live-verification log for this programme go in
   **`docs\agent-loop-design.md`** in-repo, following the `docs\change-preview-design.md` precedent; the user doc
   gets a one-paragraph §21 pointer. Human to confirm at H0.
3. **Phase 1 is split into 8 WPs** (§4) so every step builds green. Adding members to `IHarnessKernel`/`IHarnessCore`
   is breaking for Core regardless of "additive" JSON, so the lockstep is inherent; the contract bump lands in
   WP-1.1 and the live `reload-core` path is unusable from then until H1. All Phase 1 verification is unit-level
   until the restart.
4. **Spikes are classified** (§5): S10, S13, S14 need no Revit and run early as engineer throwaways in the
   scratchpad; S1-S9, S11, S12 are bundled into human checkpoints.
5. **`py_eval` needs Phase 3's `PyRouter` + CLI `py` verbs**, so checkpoint H2 (bridge live) sits after WP-3.3,
   not at the end of Phase 2.
6. **Removing the model-supplied `repo` (WP-0.2) changes the documented MCP surface** (`rvtharness` skill,
   `.mcp.json`, `templates\README.md`). WP-0.5 updates them; `SKILL.md` is not test-protected, so the human checks
   its frontmatter at H0.
7. **Routing conflict, resolved in the user's favour.** CLAUDE.md sends gate/guard/HTTP work to
   `security-executor` (opus/high); the requested pattern uses `software-engineer` (sonnet/high) everywhere.
   Compensating control: every `[sec]` WP gets a **blocking** `auditor` pass (opus) with exhaustive abuse probes,
   and the FIRST audit FAIL on a `[sec]` WP escalates the fix to `security-executor` instead of a second sonnet
   attempt. `[mech]` WPs get two sonnet attempts before escalation.
8. **pyRevit facts are now cited** in `research\RS-06-pyrevit-internals.md`: CLI syntax
   `pyrevit extensions paths add <path>`, startup-script discovery, `execute_command_cls(...)` signature, the
   Routes `eval`. Four items stay unverified (startup.py executor, reload pickup, `paths` removal verb, full
   `EXEC_PARAMS` list) and are folded into spike 14 and RS-06b.
9. **Branch state.** The session opened on `main` (the preview branch was merged as PR #3). Work happens on
   per-phase branches (§7); nothing is committed without the user's say.

---

## 2. Roles and the dispatch chain

| Role | Agent (`.claude\agents\`) | Model / effort | Gets | Returns |
|---|---|---|---|---|
| Orchestrator | this session (Fable) | — | the plan, this strategy | WP boundaries, spec acceptance, audit acceptance, commits, human checkpoints |
| Researcher | `researcher` | haiku | a fixed question list + sources to pull | `research\RS-nn-<topic>.md`: quoted signatures with URL/`path:line` |
| Project manager | `project-manager` | sonnet / low | WP id, plan items, file set, analog, fact sheets | `wp\WP-x.y.md` spec (10 fixed headings, ≤250 lines) |
| Software engineer | `software-engineer` | sonnet / high | the spec path | code + verbatim build/test output |
| Auditor | `auditor` | opus / medium, read-and-run | spec path, engineer report, diff range | PASS/FAIL + findings table, saved to `audits\WP-x.y.md` |
| Escalation | `security-executor` (user-level) | opus / high | spec + audit findings | fix (only after a `[sec]` audit FAIL) |

Subagents never spawn agents. Every handoff passes through the orchestrator, which is the only party that sees
all three reports for a WP.

Agent registration: the four project agents under `.claude\agents\` (auditor, project-manager, researcher, software-engineer) register as agent types once the session's type list is refreshed; in the session that created them they first appeared only after a later refresh (2026-11-06). If a role is absent from the current type list, dispatch `general-purpose` with `model` pinned to the role's model and the role file's body inlined into the brief; `security-executor` is a user-level type and is always available.

Per-WP loop (one WP = one spec = one engineer = one audit):

1. **Gap check.** If the WP's plan items name an external API not already quoted in a fact sheet, dispatch
   `researcher` first (§6 lists the sheets). Never let the PM or engineer read raw sources.
2. **Spec.** Dispatch `project-manager` with: WP id, plan item numbers, the file set from §4, the analog, the
   fact sheet paths, sibling WPs running concurrently. Orchestrator reviews the spec against the tightness
   checklist (§3). One rejection round allowed; then the orchestrator fixes the spec itself.
3. **Build.** Dispatch `software-engineer` with the spec path. Orchestrator checks the report against the spec's
   Done list before auditing (a visible miss goes straight back to the engineer, naming the gap). The engineer
   brief always carries this boilerplate: never `git stash`, `git reset`, `git checkout --` or `git clean`
   (siblings' uncommitted edits share the tree; prove a red case by inverting the assertion or building a copy);
   on MSB3027/MSB3021 file-in-use retry once before reporting; use `--no-build` for repeated test runs after the
   first green build.
4. **Audit.** Dispatch `auditor` with spec path, engineer report, `git diff <base>..HEAD -- <files>`. Save the
   report under `audits\`. PASS → accept. FAIL → re-dispatch the engineer (same agent via SendMessage keeps its
   context) with the findings table; `[sec]` FAIL → `security-executor`. After two fix cycles, stop and report to
   the human with the audit trail.
5. **Accept.** Orchestrator marks the WP done in §4, records the audit, and commits only when the user asks
   (suggested cadence: one commit per accepted WP, requested at phase end).
6. **Phase end** → human checkpoint (§5), then the live-verification rows go into `docs\agent-loop-design.md`.

Concurrency: at most 2 engineers at once, only on WPs the schedule marks as the same parallel group, with each
brief naming the sibling's file set. Researchers and the PM may run alongside an engineer freely.

---

## 3. Tightness rules — what "tight and specific" means here

A spec is accepted only if:

- **Scope cap:** ≤ 6 files changed (tests included), ≤ ~400 diff lines, one build cluster (shim | Core | CLI |
  Mcp | Python). Larger → the PM reports "needs splitting" and the orchestrator splits.
- **File table is exhaustive**; nothing outside it may change. The auditor diffs against it.
- **Signatures are spelled out** for every new or changed member; behaviour is numbered rules with error paths.
- **Every external call is quoted** from a fact sheet or an existing repo usage (`path:line`), or marked
  `UNVERIFIED` and listed under Research gaps (which blocks dispatch of the engineer until resolved).
- **Tests name the red case** (what fails before the change) and the assertion.
- **Verification is literal commands** with expected observations, drawn from the definition of done: both shim
  TFMs (`-c "Debug R24"`, `"Debug R25"`), both Core TFMs, Mcp (`-c Debug`), CLI, `scripts\run-unit-tests.ps1`
  green, `tests\RvtDevHarness.Tests.Revit` builds; Python WPs add `scripts\run-python-tests.ps1`.
- **Rails quoted:** the CLAUDE.md "do not weaken" items the WP touches, verbatim, plus the threat-model row. The
  threat-model row enumerates every entry point the change guards and each variant of it (path forms and case,
  every runner or launcher type, every caller), naming the rule that covers each (2026-11-06: WP-0.1 said
  "exact `/mcp`" and missed `/mcp/`; WP-0.2b validated against the `.ps1` runner and missed `.cmd`/`.bat`).
- **Existing behaviour is quoted, not assumed:** any claim the spec relies on about what a consumer renders, a
  launcher parses or a caller passes is quoted from the consuming code (`path:line`) (2026-11-06: WP-0.2b promised
  `shim.log` output that `LogsCommand` cannot render).
- **Done and diff criteria are scoped to the WP's file table**, never to the whole tree: sibling WPs stay
  uncommitted until phase end, so a "diff lists only these paths" criterion over the tree is uncheckable (all
  three Phase 0 auditors flagged it).
- **Invariants shared with sibling WPs** are literal strings in both specs (token header name, file names, env
  var, exit-code numbers, op names). The orchestrator writes these into the briefs; the PM copies them.

Engineer reports are accepted only with verbatim test counts (`Failed: 0`) and the diff limited to the table.

---

## 4. Work-package schedule

Tags: `[sec]` blocking audit + escalation rule; `[mech]` conformance audit. "Group" = may run concurrently with
the same letter. "Needs" = research sheets (§6) and prior WPs.

### Phase 0 — MCP/CLI hardening and tool contract (branch `feat/mcp-hardening`; no Revit restart)

| WP | Tag | Plan items | Files (src\RvtDevHarness.Mcp unless noted) | Needs | Group |
|---|---|---|---|---|---|
| 0.1 | sec | P0-1 | `ServeHost.cs`; tests `ServeHostIntegrationTests.cs` | RS-02 | A |
| 0.2a | sec | P0-2 (`repo`) | `HarnessTools.cs` (drop `repo`), `BridgeCore.cs` (overwrite/strip), `Program.cs` (allow-list check at start of `serve` and `stdio`, exit 7), new `RepoPolicy.cs`; tests `BridgeCoreTests`, new `RepoPolicyTests`. Split 2026-11-06: the single-WP spec hit 359 lines / 9 files. `RepoPath.cs` and `HarnessResources.cs` need no change. | — | A (disjoint from 0.1) |
| 0.2b | sec | P0-2 (`file`, test args) | `HarnessTools.cs` (`HarnessLogs` enum `shim|clef|cli`, `HarnessTest` `filter`/`project`), `HarnessToolArgs.cs`, `scripts\run-unit-tests.ps1` (+ `TestCommand.cs` if token form changes); tests `HarnessToolArgsTests` | after 0.2a (same file) | B |
| 0.3 | mech | P0-3, P0-4 | `HarnessTools.cs` (attributes), new `HarnessToolResult.cs`, `CliToolRunner.cs` (`ToCallToolResult`, 16 KB cap), `StaticCatalog.cs`; tests `StaticCatalogTests`, `CliToolRunnerTests` | RS-01; after 0.2 | B |
| 0.4 | mech | P0-5 | `CliToolRunner.cs` (bounded queue → exit 5), new `McpAuditLog.cs`; tests `CliToolRunnerTests` | after 0.3 | C |
| 0.5 | mech | — (review item 6) | `.claude\skills\rvtharness\SKILL.md`, `templates\README.md`, `.mcp.json` if `repo` wiring changes; new `docs\agent-loop-design.md` skeleton with the live-verification table | after 0.2 | B |

Invariants to pin in briefs: the `allowedRepos` file path `%LOCALAPPDATA%\RvtDevHarness\mcp.json`; the `logs.file`
enum values `shim | clef | cli`; the envelope keys `{exitCode, exitName, runId, ok, summary, data, truncated,
stdoutTail, stdout, stderr}`; `runId` may be null until Phase 3.

Phase 0 outcome (2026-11-06): all six WPs done and audited. Carry-forwards recorded in `docs\agent-loop-design.md` §4: from 0.3, the wire-level annotation test does not assert the tool count of eleven, stderr and flattened extras are uncapped, no `outputSchema` is advertised (needs a DTO that covers flattened extras; RS-01b), `Tail(s, 1)` on a surrogate pair returns empty; from 0.4, audit findings F2/F4/F6/F7/F8/F9 and re-audit notes R1/R2 (see `.claude\worklog\audits\WP-0.4.md`). Lesson for specs: write pwsh steps with `$env:LOCALAPPDATA`, never `%LOCALAPPDATA%`, which pwsh does not expand (WP-0.4 A2 step 9 led the engineer to report a present file as absent).

**H0 checkpoint** (human): rebuild Mcp, `rvtharness install-mcp`, toggle the ribbon "MCP Server" button off/on.
Verify with curl: bad Host → 400, any `Origin` → 403, `text/plain` → 415, >1 MiB → 413; Claude Code tools still
work; `SKILL.md` frontmatter still parses (`rvtharness skill`). Confirm the design-doc location decision. `mcp.json` needs both `repo` and `allowedRepos`; `repo` is read at Revit startup, so restart Revit after writing it.

### Phase 1 — the single restart cycle (branch `feat/kernel-v3`)

Pre-step **S10** (no Revit): engineer throwaway console under the scratchpad probing whether a second same-user
`HttpListener` can register a longer prefix on the shim's port and intercept; researcher RS-04 first. Outcome
fixes WP-1.2's design (bearer vs HMAC). Default if the probe is inconclusive: bearer + loopback + Host check,
and record the question in the design doc's unverified register.

| WP | Tag | Plan items | Files | Needs | Group |
|---|---|---|---|---|---|
| 1.1 | mech | P1-1 | Protocol: `Messages.cs` (v=2, ContractVersion=3, `runId`/`token` on `PipeRequest`, `runId` on responses, `CoreResultResponse`, `Ops.CorePrefix`), `ExitCodes.cs` (+`Unauthorized`=10, `PyHostUnavailable`=11), `HarnessContract.cs` (`IHarnessAppEventSink`, `SubscribeAppEvents`, `InvokePython`, `PythonHostIdentity`); Core `HarnessCore.cs` (contract 3, no-op sink); Shim `KernelServices.cs` (stub members that return `PyHostUnavailable`/no-op); tests `MessagesTests`, `JsonCodecTests` | — | solo |
| 1.2 | sec | P1-2, P1-3, P1-4 | Shim: new `SessionSecret.cs`, `HttpRouting.cs`, `HttpServer.cs`, `PipeServer.cs`, `ShimApp.cs` (token lifecycle); tests `HttpRoutingTests`, new `SessionSecretTests` (ACL readback) | RS-03, S10; after 1.1 | D |
| 1.4 | sec | P1-7, P1-11 | Shim: `TransactionGate.cs` (internal `Open`, epoch), `SaveSyncGuard.cs` (internal `Allow`), `RailSnapshot.cs` (epoch + permit), `ImplLoader.cs` (+ `LoaderNet48`/`LoaderAlc` if the name check lives there), `RvtDevHarness.Shim.csproj` (InternalsVisibleTo Tests.Revit); tests: the existing RailSnapshot/TransactionGate/ImplLoader test files | — ; after 1.1 | D (disjoint from 1.2) |
| 1.3 | sec | P1-5, P1-10 | CLI `HttpTransport`, pipe client, `SessionLocator` (Mcp), `McpServerLauncher.cs` (shim, env var), `ServeHost.cs` (bearer), `McpClientUpstream.cs`; tests `HttpTransportTests`, `PipeClientTests`, `SessionLocatorTests`, `McpServerLauncherTests`, `ServeHostIntegrationTests` | after 1.2 | E |
| 1.7 | mech | P1-9 | Shim `ShimLog.cs` (`RunScope`, CLEF `HarnessRun`/`ReqId`), `HarnessEventHandler.cs`, `RequestDispatcher.cs`; tests `ShimLogTests` | after 1.1 | E (disjoint from 1.3) |
| 1.8 | mech | P1-1 (route) | Shim `HttpRouting.cs` (`POST /core/{name}`, `^[a-z0-9.-]{1,64}$`), `RequestDispatcher.cs`; Core `CoreRouter.cs` (`core.*` → `CoreResultResponse`); tests `HttpRoutingTests`, CoreRouter tests | after 1.2, 1.7 | F |
| 1.5 | sec | P1-6, P1-12 | Shim: new `PythonBridge.cs`, `PythonHostRegistry.cs`, `PySandbox.cs` + Revit-free `PySandboxDecision.cs`, `KernelServices.cs` (`InvokePython`), `HarnessEventHandler.cs` (work item); tests new `PythonBridgeTests`, `PythonHostRegistryTests`, `PySandboxDecisionTests` (link-compiled) | RS-05; after 1.4, 1.7 | F (disjoint from 1.8 except `HarnessEventHandler` → run 1.8 first) |
| 1.6 | sec | P1-8 | Shim: new `AppEventRelay.cs`, `KernelServices.cs`, `CoreHost.cs`, `CoreHostLogic.cs`, `ShimApp.cs`; Core `HarnessCore.cs` (sink forward); tests `CoreHostLogicTests` | RS-05; after 1.5 | solo |

Invariants to pin: header `X-RvtHarness-Token`; token file `sessions\<pid>.token` under the existing session
dir; env var `RVTHARNESS_TOKEN`; exit codes 10/11 as above; `Ops.CorePrefix = "core."`; the epoch is a
monotonically increasing `long` on `TransactionGate`.

Phase-1 definition of done before H1: all of §3's commands green on the branch; `rvtharness install-shim`
refused while Revit is open is still intact; `templates\` consumers still build.

Phase 1 outcome (2026-11-10): **implemented, audited, and H1 passed (2026-11-16).** WPs were split during the phase (1.2 → a/b, 1.3 → a/b/c-i/c-ii, 1.4 → a-e, 1.5 → a/b/c, 1.6 → a/b, 1.8 → a/b) and follow-ups 1.9a-d were added from audit findings; reasons are in `docs\agent-loop-design.md` §6. Residual risks, open decisions and the H1 script are in the same doc (§5-§9). Every WP below has a code commit and a worklog commit (spec and audit) on `feat/kernel-v3`.

H1 progress (2026-11-11): the H1 minimum pass was run live on 2026-11-10 on Revit 2024 (46 rows, all passed) and Revit 2025 (32 rows, 31 passed, one deviation: H1-E3). The fixture rows, Group F, the pyRevit rows, H1-A11, H1-A22, H1-B9, H1-A17 and the Claude Desktop half of H1-B6 were not run, and the human has not yet decided whether the minimum pass is accepted as H1. Three commits followed (nothing pushed): `40b337b` (H1 verification guide, session script and fixtures), `1007235` (H1 results for Revit 2024 and 2025) and `7c4ff3c` (H1 follow-ups). The H1-E3 finding (startup core load context stays alive on Revit 2025) is open and recorded in `docs\agent-loop-design.md` §7.3.

H1 close-out (2026-11-15/16): the human agreed a scope on 2026-11-15 (the minimum pass A12, D10, D13, D14, plus the security and rail fixture rows A10, A20, A23, C3, C5, C7, C8, C18 and F1-F6) and the rows were run live on Revit 2024 (pid 34720) and Revit 2025 (pid 31736) at `cc24ac0` with the shim installed on 2026-11-10 (`src\` unchanged since `4bc9c32`). All in-scope rows passed except H1-A10 on Revit 2025 (deviation H1F-A10-1, minor: by-design net8 DACL, because the runtime builds the DACL for `CurrentUserOnly`; expected text corrected); C5 was recorded and A12 (run once, on 2024) was human-confirmed. The H1-E3 experiment identified the trigger: the startup-core pin on Revit 2025 appears when a Revit document event (open, create) arrives while a core is current, not at startup and not from requests or idle time; the prime suspect is the app-event delivery path to the core, and the Phase 3 direction is to release what that path keeps referencing on swap. The deferred rows and the binding before-Phase-3 items are in `docs\agent-loop-design.md` §11. Push and PR await the human.

| WP | Commit | Worklog commit | Audit verdict |
|---|---|---|---|
| 1.1 | `f925270` | `a10e328` | PASS |
| 1.2a | `88e1af9` | `eddffff` | PASS |
| 1.2b | `a075edb` | `c0384ae` | PASS (re-audit; first audit FAIL, F1 pipe response loss, fixed) |
| 1.3a | `83e1fe5` | `4bfcde3` | PASS (re-audit; first audit FAIL, F1 proxy header leak, fixed) |
| 1.3b | `d95a7e4` | `5f66c8b` | PASS |
| 1.3c-i | `30e4b7a` | `82ebf85` | PASS |
| 1.3c-ii | `787b51c` | `3d7abd7` | PASS |
| 1.4a | `fc3374a` | `f156235` | PASS |
| 1.4b | `a68fd09` | `8f50ad1` | PASS |
| 1.4c | `27d94da` | `bbc43db` | PASS |
| 1.4d | `b503773` | `94241d3` | PASS |
| 1.4e | `e1fe2cf` | `4120982` | PASS (re-audit; first audit FAIL, F1 public `SaveSyncGuard.Detach`, fixed) |
| 1.5a | `97cf021` | `38cb763` | PASS |
| 1.5b | `d7743f8` | `7a26849` | PASS (escalation E1 raised, not counted) |
| 1.5c | `e94f1c7` | `93f3d12` | PASS |
| 1.6a | `ff74c1d` | `60a1189` | PASS |
| 1.6b | `e660f07` | `1d32ca7` | PASS |
| 1.7 | `664a26c` | `aac8f12` | PASS |
| 1.8a | `f8ef946` | `5f66c8b` | PASS |
| 1.8b | `1391854` | `77b25f7` | PASS |
| 1.9a | `1c69d68` | `ece3f92` | PASS (0 blockers, 1 minor F1, 7 notes F2-F8) |
| 1.9b | `84fa770` | `1975efc` | PASS (re-audit; first audit FAIL, F1 host-slot check ran before the impl unload, fixed; re-audit 0 blockers, 1 minor R1, 6 notes R2-R6) |
| 1.9c | `eea35e3` | `a4bc5ef` | PASS |
| 1.9d | `16085a4` | `1243750` | PASS |

**H1 checkpoint** (human): close Revit → agent runs `install-shim`, `install-mcp`, redeploys the CLI → human
starts Revit, approves the security dialog. Live verification 1 (401/403/415 on `/core/...`, serve 401 without
bearer); spikes S1 (identity/IsLive), S2 (C# reflection tamper via `revit_eval` → SECURITY + revert), S10 live
readback of the pipe ACL. Rows go into `docs\agent-loop-design.md`.

### Phase 1.5 — binding-before-Phase-3 hardening (branch `feat/kernel-hardening-1.5`; one restart at the end)

WP numbering continues the Phase 1 follow-ups (the 1.9a–d precedent). All of these are shim or Protocol work, and
all go through the blocking-audit `[sec]` path unless tagged otherwise.

| WP | Tag | Closes | Files (cluster) | Needs | Group |
|---|---|---|---|---|---|
| 1.10 | sec | §8.1 E1 (ribbon commands reachable from runs), fixture finding (b) | `OpenTransactionGateCommand.cs`, `AllowSaveAndSyncCommand.cs`, new Revit-free `HumanCommandContext.cs` (refuse while a harness work item is in flight or within N ms after it ends, and refuse null `commandData`), `HarnessEventHandler.cs` (in-flight marker); tests (link-compiled) | D12.23 result, RS-14 | K |
| 1.11a | sec | 1.5b F2 (case-insensitive merge), F7/F8 (cap and sanitise `Stack`, `HashSet` and cap for `txNames`), F3 + decision 8.13 (verdict-to-finalize wiring tests that kill both surviving mutants) | `PySandboxDecision.cs`, `PySandbox.cs` (wiring extracted to a testable seam only as far as F3 needs), `PySandboxDecisionTests.cs` | — | L (disjoint from K) |
| 1.11b | sec | 1.5b F1 (track, close and report created documents) | `PySandbox.cs`, `AppEventRevitSource.cs` if the subscription lives there; tests | RS-14; after 1.11a | M |
| 1.12 | sec | 1.5b F4(c) (a document opened by the script can be saved while the human has lifted the guard), fixture finding (c) | `SaveSyncGuard.cs` (per-run save refusal while a Python run is in flight, whatever the lift state), `PySandbox.cs` hook; new fixture under `tests\h1-fixtures`; tests | RS-14; after 1.11b | N |
| 1.13 | sec | 1.9b F5 (sanitiser maps bidi and C1 characters), 1.9b R1 (drop "(expected after a pyRevit Reload)"), 1.9b N1 (re-sanitise in the line builders), fixture finding (a) (finalizer registration: record as a residual, or add the host-slot pair to the work-item bracket, R1 option 2) | `PythonHostRegistry.cs`, `HarnessEventHandler.cs` (only if option 2), `PythonHostRegistryTests.cs` | — | L (disjoint) |
| 1.14 | sec | 1.6b F1, `Dispatch` half (refuse sink calls on the UI thread); §8.2 Protocol doc comment ("an `ErrorResponse` or a `CoreResultResponse`") | `RequestDispatcher.cs`, `HarnessContract.cs` (doc comment only, so `ContractVersion` stays 3), tests | — | K (disjoint) |
| 1.15 | sec | H1-E3 (R25 core pinned after a document event) | first a `debugger` root-cause on a unit repro of the app-event path (`AppEventRelay`, `CoreHost`); then a WP that releases the held reference on swap. Files fixed by the debugger report | after 1.14 | solo |
| 1.16 | mech | §4.F4(a,b,d) residual text; record 1.7 F7, 1.5c N5 and 1.9b N2 as **Phase 3 / Phase 2 spec invariants** (they are rules for code that does not exist yet, not shim work) | `docs\agent-loop-design.md`, `execution-strategy.md` | after all of the above | — |

**Phase 1.5 WP status (2026-11-16):** 1.12 DONE (`888232c`, with amendment A1; live rows S1-S8 pending at H1.5). 1.16 DONE (`a46bd19`). Candidate follow-up WP **ShimCode hardening** (unicode escapes, `#if`, recursive `AllShimFiles`, interpolation holes, declared-types map; closes 1.10d F1/F3/N1 and 1.12 A1-F1/A1-N2): PENDING, to be scheduled before Phase 3.

The Phase 1.5 definition of done is the CLAUDE.md DoD: both shim TFMs, both Core TFMs, Mcp, CLI,
`scripts\run-unit-tests.ps1` green, and `Tests.Revit` builds.

**H1.5 checkpoint (human):**
1. Close Revit.
2. The agent runs `install-shim`, `install-mcp` and rebuilds the CLI.
3. The human restarts Revit and approves the dialog.
4. Re-run D12.23 (the gate must stay closed), the E3 row on R25, the new 1.11b/1.12 fixture rows, and a smoke of
   A12, D10, D13 and D14.

Then PR `feat/kernel-hardening-1.5` → `main`.

**Step 1 — deferred H1 rows run first.** Before any new code lands, the deferred §11(a) rows run on the shim that is
already installed: H1-A11, A17, A22, B6 (Claude Desktop half), B9, C9, C12–C17, C19–C21, D1–D9, D11, D12.1–D12.27,
D15–D17, E8–E10, G3.
- The agent (`mech-executor`) extends `scripts\h1\Invoke-H1Closeout.ps1` with a `-Rows Deferred` set, for the rows
  it can script.
- The human runs the rows that need hands, using `docs\h1-verification-guide.md`.
- Results go into `docs\agent-loop-design.md` §9.8.
- **D12.23 (the `PostCommand` probe for §8.1 E1) is mandatory.** Its result decides how WP-1.10 is built.
- Check: every row in §11(a) has a result in §9.8, and deviations are filed in §7.

### Phase 2 — pyRevit bridge extension (branch `feat/pyrevit-bridge` in worktree `..\RvtDevHarness-pyrevit`; pyRevit Reload only, no shim change)

Pre-steps: RS-07, RS-06b, RS-14 (Revit API for 1.10/1.11b); S14 (no Revit).

Invariants to write verbatim into every Phase 2 brief:
- identity `"<engine>|<extensionPath>"`;
- request `tx` ∈ {`"rollback"` (default), `"keep"`}; the kernel keeps only on `"keep"`;
- snippets that manage their own transactions set `"ownTx": true`. **This is an orchestrator decision**: the
  plan's `commit`/`own` modes are renamed to the kernel's wire vocabulary;
- the host returns a JSON object, and catches `BaseException`;
- the bridge is resolved from the loaded assembly whose simple name is exactly `RvtDevHarness.Shim`, with
  `IsLive` required (1.9b N2);
- `register()` runs on the Revit UI thread only (1.9b F6);
- the Python 2/3 rules from plan P2-8.

| WP | Tag | Plan items / closes | Files (cluster) | Needs | Group |
|---|---|---|---|---|---|
| 2.1 | mech | P2-2 | CLI: new `InstallPyrevitCommand.cs` (holds both `install-pyrevit` and `uninstall-pyrevit`, through `IProcessRunner`, safe while Revit is open, ends by telling the human to run pyRevit Reload), `Program.cs` registration, new `InstallPyrevitCommandTests.cs` (`FakeProcessRunner`) | S14, RS-06b | G |
| 2.2a | sec | P2-1, P2-3, P2-4 (registration and dispatch table with stub ops) | new `pyrevit\RvtDevHarness.extension\startup.py`, `lib\rvtharness_py\{__init__,pyhost}.py`, `tests\python\{fakes,test_pyhost}.py` (a fake `clr`/`PythonBridge`), new `scripts\run-python-tests.ps1` (CPython `unittest`) | RS-06b, RS-07 | G (disjoint tree) |
| 2.2b | sec | P2-5 `runlog.py`, P2-7 `integrity.py` | `lib\rvtharness_py\{runlog,integrity}.py`, `tests\python\{test_runlog,test_integrity}.py`, `pyhost.py` hook-up | after 2.2a | H |
| 2.3a | mech | P2-6 `evaluate.py` + `serialize.py` (`py.eval` wired into the dispatch table) | `lib\rvtharness_py\{evaluate,serialize}.py`, tests, `pyhost.py` table entry | after 2.2b | I |
| 2.3b | sec | P2-6 preflight | CLI `SnippetPreflight.cs` (new `SnippetKind.Python`: the save/sync rules only), `SnippetPreflightTests.cs` | — | H (disjoint) |
| 2.4 | sec | 1.3c-ii F5 (scrub exceptions after connect) | Mcp `McpClientUpstream.cs`, `BridgeCore.cs` (error text path), tests | — | I (disjoint) |
| 2.5 | mech | 1.5c F2 (`status` shows the Python host identity and generation, plus a doc sentence saying the identity is self-asserted) | Core `CoreStatus.cs` (read through `IHarnessKernel`; the PM checks that the contract exposes it, and **if it does not, the WP moves to Phase 1.5** as a Protocol change); CLI `StatusCommand.cs`; `.claude\skills\rvtharness\SKILL.md` sentence (check its frontmatter by hand) | — | after 2.1 |

Concurrency: at most 2 engineers in total across both phases. Pair a Phase 1.5 `[sec]` WP with a Phase 2 WP;
their trees are disjoint (shim vs `pyrevit\`/CLI/Mcp), but each brief names the other's file set.

Phase 2 definition of done: the CLAUDE.md DoD, plus `scripts\run-python-tests.ps1` green.

**Phase 2 smoke (human, in the same session as H1.5 if it is ready):**
1. `rvtharness install-pyrevit`, then pyRevit Reload.
2. `rvtharness status` shows the host identity (after 2.5 and `reload-core`).
3. A `py.eval` with `tx:"rollback"` through the closeout script's `InvokePython` path returns `kept:false`.
4. Reload again: the host re-registers and the generation goes up.

Full H2 stays after WP-3.3, as the strategy has it. Then PR `feat/pyrevit-bridge` → `main`, after Phase 1.5 merges
(rebase onto it).

Python brief rules (plan P2-8) go verbatim into every Python WP brief: no `StringIO`/`unicode`/`basestring`/
`iteritems`/py2 `except` syntax; `__func__`/`__globals__`/`__self__`; decode before `json.loads`; `exec(code, ns)`.

### Phase 3 — run ledger, streaming, `py_*` tools (branch `feat/run-ledger`; MCP toggle + `reload-core`)

Pre-step **S13** (no Revit): engineer throwaway test in `ServeHostIntegrationTests` style checking that stateless
Streamable HTTP delivers mid-call progress; if not, WP-3.4 sets `Stateless=false`.

| WP | Tag | Plan items | Files | Needs | Group |
|---|---|---|---|---|---|
| 3.1 | mech | P3-1 | CLI new `Runs\RunId.cs`, `Runs\RunLedger.cs`, `--json` runId; tests `RunLedgerTests` | — | I |
| 3.3 | mech (audited) | P3-4 | Core new `PyRouter.cs` (+ ledger writers for `events.ndjson`/`result.json`); CLI new `PyCommand.cs` verbs; tests `PyRouterTests` (link-compiled) | after 1.5, 1.8, 3.1 | I (disjoint) |
| 3.2 | mech | P3-2, P3-3 | CLI new `WatchCommand.cs`, `RunsCommand.cs`, `logs --run/--follow`; tests `WatchCommandTests` on fixtures | after 3.1 | J |
| 3.4 | mech | P3-5 | Mcp `CliToolRunner.cs` (progress/log/ledger fan-out, `detach`), new `RunTools.cs`, `PyTools.cs`, resource `rvtharness://runs/{runId}`, `ServeHost.cs`/`StaticCatalog.cs` registration; tests `RunToolsTests`, `StaticCatalogTests` | RS-01, S13; after 3.1, 3.3 | J (disjoint) |
| 3.5 | sec | P3-6 | Mcp `IUpstream.cs`, `McpClientUpstream.cs`, `BridgeCore.cs`; tests `BridgeCoreTests` | after 3.4 | solo |
| 3.6 | mech | P3-7 | new `templates\hooks\user-prompt-submit.*`, `templates\README.md` | after 3.2 | with 3.5 |

**H2 checkpoint** (after 3.3; human): `install-pyrevit`, pyRevit Reload; `status` shows the host; live
verification 2 and 3 (bridge unloaded → `PyHostUnavailable`; gate behaviour on `py_eval`; tamper snippet);
spikes S3, S2 (Python reflection), S12 (`settrace`/`f_locals`), S11 (forms stub reachability).

**H3 checkpoint** (end of Phase 3): live verification 5 (detach, `watch` under Monitor, `run_wait`).

### Phases 4–7 — parallel streams after H3 (specs commissioned when reached)

| Stream | Branch | WPs (outline) | Needs |
|---|---|---|---|
| Python loop | `feat/py-devloop` | 4.1 `reloader.py`; 4.2 `testing.py` `RevitTestCase`; 4.3 `py_test` target/source/select; 4.4 fixtures capture/verify/apply; 4.5 `trace.py` + `repro.py`; 4.6 `templates\README.md` pyRevit section | RS-05 (TransactionGroup nesting, FailuresProcessing), S12, S4-S6 at H3 |
| Headless | same branch, after 4.2 | 5.1 `headless\{bundle,builtins,formsstub,outputrec}.py`; 5.2 `dialogs.py`; 5.3 `py_run_command` emulated/native + timing | RS-06b (`EXEC_PARAMS`), S7, S11 |
| Liminal KG | `feat/liminal-graph` | 6.1 machine/repo config; 6.2 `SchemaGraphBuilder` stepwise on Idling + `DocKey` + `GraphWriter`; 6.3 `core.graph.*`/`core.inspect`; 6.4 `tools\liminal\extract.py` (L2); 6.5 `graph join`; 6.6 L3 `RunGraphBuilder`; 6.7 CLI/MCP surfaces + SessionStart hook template | RS-08 (2024/2025/2026 member check), 1.6 relay, S8, S9 |
| API KG | `feat/api-graph` | 7.1 `ApiGraphBuilder` (MetadataLoadContext); 7.2 `api_shape/member/path`; 7.3 `api_verify`; 7.4 fakes export + `LIB\fakes\`; 7.5 pyRevit layer | RS-09; Revit closed is fine |

Concurrency rule holds: two engineers max, disjoint trees (`pyrevit\` vs `src\RvtDevHarness.Core\LiminalGraph\`
vs `src\RvtDevHarness.Cli\ApiGraph\`). **H4**: live verification 6, 7, 8.

---

## 5. Human checkpoints and spike mapping

| Checkpoint | Human does | Agent verifies live | Spikes |
|---|---|---|---|
| H0 (after Phase 0) | toggle "MCP Server"; confirm design-doc location | curl refusals; tools work; SKILL frontmatter | — |
| H1 (after Phase 1) | close Revit; start Revit after reinstall; approve dialog | live verification 1 | S1, S2 (C#), S10 readback |
| H2 (after WP-3.3) | pyRevit Reload after `install-pyrevit` | live verification 2, 3 | S3, S2 (Python), S11, S12 |
| H3 (after Phase 3) | none beyond watching | live verification 4, 5 | S4, S5, S6, S7 |
| H4 (after 4–7) | open a large workshared model | live verification 6, 7, 8 | S8, S9 |

No-Revit spikes, run before their dependent WP: S10 (before 1.2), S13 (before 3.4), S14 (before 2.1).
Live probes before Phase 2 use `revit_query`/`revit_eval` with the gate closed (QuerySandbox rolls back);
after H2 they use `py_eval` with `tx:"rollback"`. The agent never launches, kills or reinstalls over a live Revit.

---

## 6. Research sheets (researcher: haiku), commissioned before the WP that needs them

| Sheet | Questions | Blocks |
|---|---|---|
| RS-01 MCP C# SDK 2.2.0 | `McpServerToolAttribute` properties (`ReadOnly`, `Destructive`, `Idempotent`, `OpenWorld`, `UseStructuredContent`, `OutputSchemaType`?), `ResourceLinkBlock`, `IProgress<ProgressNotificationValue>`, logging notifications, `Stateless` option, Tasks support | 0.3, 3.4 |
| RS-02 ASP.NET Core host filtering / Kestrel | `HostFilteringOptions.AllowEmptyHosts/AllowedHosts`, `MaxRequestBodySize`, 415/413 handling, request-body limits per endpoint | 0.1 |
| RS-03 .NET secrets/ACL on both TFMs | `RandomNumberGenerator` fill, constant-time compare (`CryptographicOperations.FixedTimeEquals` is net8-only → net48 hand-rolled), `FileSecurity`/`File.SetAccessControl` on net48 vs `FileSystemAclExtensions` on net8, `NamedPipeServerStream(..., PipeSecurity)` net48 vs `NamedPipeServerStreamAcl.Create` net8 (`System.IO.Pipes.AccessControl`, in-box?) | 1.2 |
| RS-04 http.sys prefix precedence | longest-match routing, urlacl requirements for `127.0.0.1:<port>` by a non-admin, same-port co-registration | S10, 1.2 |
| RS-05 Revit API (2024/2025, via the `revit-api` skill) | `TransactionGroup` Start/Assimilate/RollBack/nesting, `DocumentChangedEventArgs` members, `DocumentOpened/Closing`, `Idling`, `OpenDocumentFile`, `Document.Close(bool)`, `DialogBoxShowing`/`OverrideResult`, `FailuresProcessing` | 1.5, 1.6, 4.x, 5.x |
| RS-06 pyRevit internals | **done** (`research\RS-06-pyrevit-internals.md`); RS-06b (`research\RS-06b-pyrevit-unverified.md`) for its four unverified items | 2.x, 5.x |
| RS-07 IronPython 2.7 / 3.4 / CPython | `sys.settrace`, `f_locals`, `exec`, `importlib.invalidate_caches`, `linecache`, `clr.AddReference` resolution on net48 vs ALC, bytes/str rules | 2.2a, 2.2b, 2.3a, 4.1, 4.5 |
| RS-08 Revit API for L1 | `ParameterBindings.ForwardIterator`, `Definition.GetDataType`, `InternalDefinition.BuiltInParameter`, `ExternalDefinition.GUID`, `FilteredWorksetCollector`, link/cloud path members, per version | 6.2 |
| RS-09 MetadataLoadContext | package, resolver setup for net48 reference assemblies from a net8 host, XML doc pairing | 7.1 |
| RS-14 Revit API for Phase 1.5 | DocumentCreated and which calls raise it; PostCommand/LookupCommandId for add-in buttons; ExternalCommandData via PostCommand; Document.Close on an unsaved created doc; DocumentSaving per-document cancel | 1.10, 1.11b, 1.12 |

---

## 7. Branches, commits, PRs

- Per-phase branches off `main`, each PR'd after its checkpoint, matching the repo's history (PR #1 MCP, PR #3
  preview): `feat/mcp-hardening` (Phase 0 + this strategy and the agent definitions), `feat/kernel-v3`,
  `feat/kernel-hardening-1.5`, `feat/pyrevit-bridge`, `feat/run-ledger`, then the four stream branches.
- The current branch `feat/agent-loop-hardening` holds only the strategy, the four agents and RS-06; it becomes
  `feat/mcp-hardening` when WP-0.1 starts (rename, no new branch).
- Commits only on the user's instruction. Proposed cadence: one commit per accepted WP, message
  `WP-x.y: <objective>`, with the audit verdict in the body. PR bodies via the `pr` skill.
- Never on `main`. Worktrees only when `git status` is clean (user rule).

---

## 8. Budget (rough, per WP, tokens)

| Role | Typical | Notes |
|---|---|---|
| researcher (haiku) | 60–80k | one sheet; RS-06 cost 72k |
| project-manager (sonnet/low) | 60–120k | reads the WP's files once |
| software-engineer (sonnet/high) | 150–400k | builds dominate; Phase 1 WPs at the top of the range |
| auditor (opus/medium) | 100–250k | `[sec]` at the top of the range |

Phases 0–3: 23 WPs + 3 spikes; Phases 4–7: ~20 WPs. Orchestrator context stays small because every report is
a file under `wp\`, `audits\` or `research\`.

---

## 9. First actions on approval

1. Researchers RS-01 and RS-02 in parallel (no dependencies).
2. PM specs for WP-0.1 and WP-0.2 (group A, disjoint files) once RS-02 lands; WP-0.2 can start before RS-01.
3. Engineers for 0.1 and 0.2 in parallel; auditor on each; then 0.3 → 0.4, with 0.5 beside 0.3.
4. H0 with the human; design-doc location confirmed; then rename the branch and commit on request.

---

## 10. Phase 2 / Phase 3 spec invariants carried from Phase 1.5 audits (WP-1.16, 2026-11-16)

These are rules for code that does not exist yet, not shim work. Restate each one verbatim in the brief of the WP that touches the named area. Full text and sources: `docs\agent-loop-design.md` §12.2.

**Phase 2 briefs (pyRevit bridge):**
- **1.9b N2.** `Tests.Revit` link-compiles its own public `PythonBridge` (never live; silent refusal). Phase 2 discovery must resolve the bridge from the assembly named `RvtDevHarness.Shim`, require `IsLive`, else try the next match, and log the failure on the Python side. Never bind by type name alone over `AppDomain.GetAssemblies()`.
- **1.9b F6.** `pyhost.register()` registers on the Revit UI thread only (restore-by-CAS can otherwise resurrect an older registration that points into a torn-down engine).
- **1.13 N5.** Decide whether `Sanitize` maps all of Unicode category Cf (U+061C and others); today it does not.

**Phase 3 briefs (run ledger, streaming, `py_*` tools):**
- **1.7 F7.** `--run-id` / `rvtharness watch <runId>`: validate against the `Sanitize` alphabet (`[A-Za-z0-9._:-]`) and 64-character cap, or match against `Sanitize(runId)`; document that `HarnessRun` is attribution, not authentication.
- **1.5c N5.** `PyRouter` picks the response variant by `type` through `PipeResponse.Parse` and treats `ok:false` and `data:null` from `core.py` as errors (`UnwrapPython` does not today).
- **1.14 F1 and N3.** A core or sink never calls `kernel.Dispatch` from `Stop()` (the UI-thread refusal is off after `MarkStopped`) and never retries `Dispatch` in a loop on the UI thread (`busy` is the answer, a retry loop is a freeze). Candidate kernel fix: `RequestDispatcher` captures its own UI-thread id in its constructor and `MarkStopped` does not reset it.
- **1.6b N5.** Sinks never start transactions; edits go through `CommandInvoker`/`PySandbox`.
- **H1-E3.** Find what the Revit-side document-event path keeps referencing after a core has received an event (E3-X1 ruled out the core's app-event subscription; E3-X3, only the harness add-in, is pending at H1.5).

## 11. Process rules added by the Phase 1.5 audits

- **Per-run trx paths (1.13 N8).** `scripts\run-unit-tests.ps1` writes one fixed `logs\dev\testresults\unit-latest.trx`. Engineers and auditors that run concurrently each pass their own `--results-directory` and trx name to `dotnet test` (for example `--logger "trx;LogFileName=<wp>-<role>.trx" --results-directory <scratch>`), so a skip or failure can be attributed after the fact.
- **Build exit code first (1.14 N5).** A mutant or red run checks the build exit code before trusting the test result: a sibling's `testhost` lock (MSB3027/MSB3021) makes `dotnet test` run a stale binary. Retry the build once, then report.
- **Final pin round (1.10c decision).** Source-text pins on a surface get a bounded number of rounds; what survives the last round is recorded as a residual (`docs\agent-loop-design.md` §12.3) with its compensating control (a deliberate kernel edit, a human `install-shim` and restart, and branch-end verifier plus PR review of the shim diff).


---

### Phase MV — multi-version support (Revit 2023/2026/2027; branch `feat/multi-version-support`)

Status (2026-11-19): branch cut from `origin/main` (`5f64c11`); WP-MV.0 baseline recorded below. Plan: `~\.claude\plans\cozy-splashing-mccarthy.md`. Fact sheet: `research\RS-16-revit-versions-23-26-27.md`. Chain as Phases 0-2: researcher, project-manager, software-engineer, auditor. The user's standing OK covers committing each MV WP locally after its audit PASS (worklog in a separate commit); push and PR wait for the user. Phase 2 (`feat/pyrevit-bridge`) is not included, so the Python host is out of scope.

**Context.** The harness builds and installs for Revit 2024 (net48) and 2025 (net8). Revit 2026 is half done (Shim, Core, Sample and snippet-compiler csproj already carry `Debug R26`, unverified). Target: 2023, 2026, 2027. R27 "supported" means it builds and the unit tests pass; live verification is deferred until Revit 2027 is installed. Revit 2023-2026 are installed locally; 2027 is not.

**Key facts**

| Year | TFM | Nice3point `<yr>.0.*` | Notes |
|---|---|---|---|
| 2023 | net48 | 2023.0.1 | `ElementId` 32-bit only (`ctor(int)`, `IntegerValue`; no `Value`, no `ctor(long)`). DirectContext3D, ExternalEvent, TransactionGroup, Idling, doc events present. No manifest-settings type. |
| 2026 | net8.0-windows | 2026.0.4 | `IntegerValue` removed. Adds opt-in `<ManifestSettings>` (default stays the Revit context). |
| 2027 | net10.0-windows | 2027.0.20 | Add-in folder moves to Program Files for all-users; per-user `%APPDATA%` folder behaviour UNVERIFIED. New manifest tags. BinaryFormatter always throws on .NET 9+. |

Version-specific spots: inline per-year csproj blocks (Shim, Core, SampleAddin, four `tests\h1-fixtures` csproj, embedded template in `src\RvtDevHarness.Cli\Snippets\DotnetBuildSnippetCompiler.cs` plus its doc copy, which must stay identical); `Protocol\RevitVersionMap.cs:26` `TfmFor` (net8 for every year after 2024, wrong for 2027; CLI only, `ContractVersion` stays 3); `Core\ChangeSetCapture.cs:445` `new ElementId(long)` (does not compile on R23); `scripts\h1\Invoke-H1Closeout.ps1:111` accepts only `^20(24|25)$`; `samples\snippets\*.cs` use `ElementId.Value`; docs assume two versions. Analog followed: each project's existing inline per-year blocks (no shared props file); a drift guard catches disagreeing version lists. Out of scope: multi-version `Tests.Revit` (stays 2024), the pyRevit host, Revit 2019-2022.

**Work packages.** Each WP leaves green: CLAUDE.md DoD, `scripts\build-matrix.ps1` (once MV.2 adds it), `scripts\run-unit-tests.ps1`. Max 2 engineers at once, disjoint file sets. Specs `wp\WP-MV.<n>.md`, audits `audits\`.

| WP | Role | Scope | Files | Depends on |
|---|---|---|---|---|
| MV.0 | mech | Branch from origin/main; baseline builds + unit tests; this section | `execution-strategy.md` | - |
| MV.1 | mech | `TfmFor`: net48 for <=2024, net8.0-windows for 2025-2026, net10.0-windows for >=2027; doc comments; unit cases 2023/2026/2027/2028; note every CLI caller assuming net8 after 2024 (`InstallShimCommand` bin-dir, `InstallMcpCommand`; Mcp stays net8). Proof: new tests red on old mapping then green | `RevitVersionMap.cs`, RevitVersionMap/EffectiveVersion tests, CLI callers as found | MV.0 |
| MV.2 [sec-audited] | engineer + blocking audit | Shim and Core csproj: add `Debug R23`/`Debug R27` to Configurations and `RevitVersion` derivation, per-year PropertyGroups (2023 net48 `R23`; 2027 net10.0-windows `R27`, Core `EnableDynamicLoading`), Nice3point pins `2023.0.*`/`2027.0.*` with `ExcludeAssets=runtime` (shim also AdWindows). `ChangeSetCapture.Find`: `#if R23` branch (raw id outside int range -> `Note(...)` + null, else `new ElementId((int)raw)`); one `#if` per compile break, no behaviour change on 2024/2025 (stop and report otherwise). New `scripts\build-matrix.ps1` (analog `run-unit-tests.ps1`): Shim/Core/SampleAddin x R23-R27, `-p:SkipAddinDeploy=true`, asserts each Shim bin holds only the allow-list below, non-zero exit on failure. Proof: 10 builds green (SampleAddin from MV.3), unit suite green, auditor confirms no PackageReference copies into bin and `ContractVersion` unchanged | Shim csproj, Core csproj, `ChangeSetCapture.cs`, `scripts\build-matrix.ps1` | MV.1 |
| MV.3 | mech (alongside MV.4) | R23/R27 blocks in snippet-compiler template + doc copy (identical), SampleAddin, four h1-fixture csproj; `DefineConstants` R23..R27 for snippets; fix `samples\snippets\*.cs` for every year (`#if R23` or `IntegerValue` on R23 only); drift guard unit test (Configuration lists of template, Shim, Core, SampleAddin and RevitVersionMap all list 2023..2027; else the check goes into `build-matrix.ps1`); extend `DotnetBuildSnippetCompilerTests` with R23/R27. Proof: unit suite green with red-first tests; matrix includes SampleAddin; samples build for R23 and R27 | `DotnetBuildSnippetCompiler.cs` + doc copy, SampleAddin csproj, `tests\h1-fixtures` csproj x4, `samples\snippets\*.cs`, tests | MV.2 |
| MV.4 | researcher then mech (alongside MV.3) | RS-17: is per-user `%APPDATA%\Autodesk\Revit\Addins\2027` still loaded; is the `.addin` valid under 2026/2027 schemas; any BinaryFormatter use in shim/core/CLI; does `install-shim` pick the right TFM bin folder for 2023 (legacy layout allowed) and 2027. Implement what RS-17 requires or record "no change" with citations. Widen `Invoke-H1Closeout.ps1` and `Set-H1Session.ps1` year checks to 2023-2027; net8-only rows key on `year >= 2025`. Proof: unit tests for install-shim bin-folder choice for 2023/2026/2027; both scripts accept 2023 and 2027, reject 2022 | `research\RS-17-*.md`, `InstallShimCommand.cs` (if needed), `scripts\h1\*.ps1`, tests | MV.1 |
| MV.5 | mech | Docs: CLAUDE.md DoD becomes "`scripts\build-matrix.ps1` green"; `.claude\skills\rvtharness\SKILL.md` (check frontmatter by hand); README.md, CONNECTIONS.md, `templates\README.md`, agent pack; design doc version table; new `hv-session.md` checklist and a design-doc live-verification log section. Proof: grep for "both shim TFMs" and "R24/R25" empty outside history; `rvtharness skill` parses | docs, SKILL.md, templates, `hv-session.md` | MV.2-MV.4 |

Every WP gets an auditor pass (blocking for MV.2); final step is a `verifier` pass across the branch.

**HV checkpoint (human; Revit closed for every install-shim; runs for R23 and R26, R27 deferred).**
1. `rvtharness install-shim --revit-version 2023` (then 2026), start Revit: ribbon appears; `status` shows the version and core loaded.
2. A `query` snippet runs with the gate closed; an `eval --transaction` is refused with exit 8, then succeeds after Open Gate.
3. `reload-core` succeeds and the contract matches.
4. `preview` of a wall: DirectContext3D overlay shows and the options bar attaches (exercises the AdWindows `DialogBarControl` name match on 2023 and 2026); Accept and Reject both work.
5. Save is blocked until "Allow Save/Sync".
6. R23 only: a preview on an element exercises the `ChangeSetCapture` R23 `ElementId` path; no `GetElement failed` notes in the log.

#### Baseline (2026-11-19)

Branch `feat/multi-version-support` at `5f64c113aca845fc6a3fc23b0045522f7f01f34f` (== `origin/main` after `git fetch`; the plan expected `76b221c`, main had advanced). All builds with `-p:SkipAddinDeploy=true`.

| Build | Result |
|---|---|
| Shim `Debug R24` | Build succeeded. 0 Warning(s) 0 Error(s) |
| Shim `Debug R25` | Build succeeded. 0 Warning(s) 0 Error(s) |
| Core `Debug R24` | Build succeeded. 0 Warning(s) 0 Error(s) |
| Core `Debug R25` | Build succeeded. 0 Warning(s) 0 Error(s) |
| Shim `Debug R26` (informational) | Build succeeded. 0 Warning(s) 0 Error(s) |
| Core `Debug R26` (informational) | Build succeeded. 0 Warning(s) 0 Error(s) |

Unit suite (`scripts\run-unit-tests.ps1`): `Passed!  - Failed:     0, Passed:  2823, Skipped:     1, Total:  2824, Duration: 1 m 8 s - RvtDevHarness.Tests.Unit.dll (net8.0)`

Shim bin allow-list for WP-MV.2 (zero-dependency rule; names only, pdb/deps/addin included):
- `src\RvtDevHarness.Shim\bin\Debug R24\net48\`: `RvtDevHarness.Protocol.dll`, `RvtDevHarness.Protocol.pdb`, `RvtDevHarness.Shim.addin`, `RvtDevHarness.Shim.dll`, `RvtDevHarness.Shim.pdb`
- `src\RvtDevHarness.Shim\bin\Debug R25\net8.0-windows\`: `RvtDevHarness.Protocol.dll`, `RvtDevHarness.Protocol.pdb`, `RvtDevHarness.Shim.addin`, `RvtDevHarness.Shim.deps.json`, `RvtDevHarness.Shim.dll`, `RvtDevHarness.Shim.pdb`

---

### Phase KG — model knowledge graph stage 2 (branch feat/model-graph)

Status (2026-12-17): plan approved; standing OK to commit each KG WP locally after its audit PASS (worklog in a separate commit); push and PR wait for the user.

Plan: `C:\Users\mattycakes\.claude\plans\iterative-dreaming-stardust-of-63629980-cfa1-49ea-b833-86d368ec0615.md`. Design doc: `docs\model-graph-design.md`. Fact sheets: `.claude\worklog\research\RS-24-graphql-graph-bakeoff\` (prototype), `.claude\worklog\research\RS-25-revit-api-model-graph-extraction.md`.

Supersedes Phase 6 'Liminal KG' items 6.2 and 6.3 in §4 (graph extraction in Core and core.graph.* ops); the rest of Phase 6 is unchanged.

**Work packages.**
| WP | Role | Scope / files | Proof (agent-runnable) | After |
|---|---|---|---|---|
| KG.0 | mech-executor | Rename branch to `feat/model-graph`; baseline the DoD commands (records whether issue #11, the NUnit 4.6.1 compile break, bites); new `docs\model-graph-design.md` (this Architecture section plus a live-verification log skeleton); selection doc status → "Approved 2026-12-17"; `execution-strategy.md` "Phase KG" section | Baseline output recorded verbatim; files exist | — |
| KG.1 | software-engineer | `Core\Graph\GraphBatchFormat.cs` (kinds, edge kinds, file names, NDJSON line encode/decode, manifest model, delta record); link it into Tests.Unit; `GraphBatchFormatTests.cs` (round-trip, escaping, unknown kind refused) | matrix green (Core compiles R23–R27); tests red-first then green | KG.0 |
| KG.2a | executor | New `src\RvtDevHarness.Graph` csproj (net8; links GraphBatchFormat); `GraphStore.cs`, `AsyncReadWriteLease.cs`, `SpatialGrid.cs`; sln entry; Tests.Unit ProjectReference; tests (load, adjacency both ways, BFS depth, grid on a real-extent box, lease writer-preference, cancellation) | Mcp build, unit green | KG.1 |
| KG.5 | software-engineer (beside KG.2a) | Core Revit-free: `Graph\DeltaJournal.cs` (pending set, ElementId→UniqueId map, coalescing), `Graph\BatchWriter.cs` (atomic temp+rename, manifest last, fixed root under `%LOCALAPPDATA%`), `Graph\ExtractionCursor.cs` (chunk state machine), `Graph\GraphOps.cs` (`core.graph.build`/`status`/`cancel`) registered in `CoreRouter.cs:45-48`; link-compiled tests | matrix + unit green | KG.1 |
| KG.2b | software-engineer | `GraphHost`-side loader in the Graph lib: generation and delta catch-up, binary snapshot write/load, `GraphLoader.cs`, `GraphSnapshot.cs`; tests on fixture dirs (out-of-order delta refused, torn manifest ignored) | unit green | KG.2a |
| KG.3 | executor | Graph lib: `Schema\*.cs` (types, AEC pagination, filters, `connectedElements`, `overlaps`, `summary`), `GraphQueryService.cs` (ExecuteAsync, SDL slicing, 16 KB refusal, lease middleware), cost calibration from the real ops; tests: RS-24 G11 probes (mutation refused, depth 15 refused, cost refused, `limit` 100000 refused, timeout honoured by a token-checking resolver), pagination round-trip | unit green; recorded G11 text | KG.2b |
| KG.6 | executor + revit-api skill (beside KG.3) | Core Revit side: `Graph\GraphExtractor.cs` (walks per RS-25, `#if R23` for `CreationGUID`/ElementId), `Graph\GraphAppEventSink.cs` (DocumentChanged → journal; OnIdle → delta), wiring in `HarnessCore.cs:44,68` (compose with the existing sink, don't replace it) | matrix green R23–R27; no Revit run possible → live rows in KG.8 | KG.5 |
| KG.4 `[sec]` | software-engineer → blocking auditor | Mcp: `GraphTools.cs`, `GraphHost.cs` (singleton, pid→dir), `HarnessResources.cs` (summary), `ServeHost.cs` (register, `POST /graph` behind bearer, body cap), `StaticCatalog.cs`; tests: StaticCatalog lists the new tools, `/graph` 401 without bearer / 403 with Origin / 413 over cap, 16 KB refusal | Mcp build, unit green, audit PASS | KG.3 |
| KG.7 | software-engineer | CLI `Commands\GraphCommand.cs` (4 verbs), `Program.cs` registration; tests with fake transports (MCP off → exit 2 with hint; token header present) | unit green | KG.4, KG.5 |
| KG.8 | mech-executor | `.claude\skills\rvtharness\SKILL.md` (graph section; frontmatter checked via `rvtharness skill`), `CONNECTIONS.md`, `README.md`, new `.claude\worklog\kg-session.md` live checklist, design-doc live-verification table | `rvtharness skill` parses; checklist covers every live row below | KG.7, KG.6 |
| KG.9 | verifier (opus) | Fresh-context pass across the branch against this plan | CONFIRMED or a findings list fed back | all |

#### Baseline (2026-12-17)

Branch `feat/model-graph` at `890e00a` (renamed from `research/model-knowledge-graph`). All builds with `-p:SkipAddinDeploy=true` where the script applies it.

| Build | Result |
|---|---|
| `scripts\build-matrix.ps1` (Shim/Core/Sample x R23-R27) | All 15 rows OK. `build-matrix: 15 built, 0 skipped, 0 failed`. Exit code 0 |
| Mcp `dotnet build -c Debug` | Build succeeded. 0 Warning(s) 0 Error(s). Exit code 0 |
| Tests.Revit `dotnet build -c "Debug R24"` | Build succeeded. 0 Warning(s) 0 Error(s). Exit code 0 |

Unit suite (`scripts\run-unit-tests.ps1`, exit code 0): `Passed!  - Failed:     0, Passed:  2844, Skipped:     1, Total:  2845, Duration: 1 m 8 s - RvtDevHarness.Tests.Unit.dll (net8.0)`

Issue #11 (NUnit 4.6.1 CS0121 ambiguous Assert overloads) did NOT reproduce: `tests\RvtDevHarness.Tests.Unit` pins NUnit 4.6.1 and compiled and ran clean.
