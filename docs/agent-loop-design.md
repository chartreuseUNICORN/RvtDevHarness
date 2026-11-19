# Agent-loop hardening, pyRevit bridge and knowledge graphs

Status: Phase 0 complete including H0. Phase 1 implemented, audited, and H1 passed 2026-11-16 (scope as agreed 2026-11-15; see §9.8 and §11). Branch: `feat/kernel-v3` (Phase 1). Date: 2026-11-16. Phase 1.5 (`feat/kernel-hardening-1.5`) is in progress: its outcome, residuals and the Phase 2/3 spec invariants are in §12; §11(b) now carries a status block.
Depends on: `C:\Users\mattycakes\.claude\docs\revit-hot-reload-design.md` §18-§20 (query/eval, HTTP
transport, the two human-controlled rails, the kernel/core split, the MCP server). Plan:
`.claude\worklog\we-need-to-harden-adaptive-mist.md`. Strategy: `.claude\worklog\execution-strategy.md`.

## 1. Purpose

[one paragraph: this doc carries the design decisions and the live-verification log for the 7-phase
hardening plan, the way `docs\change-preview-design.md` did for change-preview — fill in once Phase 1
lands; for now it exists to hold the phase list and the H0 log]

## 2. Phases

| Phase | Covers | Status |
|---|---|---|
| Phase 0 | MCP/CLI hardening (this phase: loopback auth checks, `allowedRepos`, removing the model-supplied `repo` argument) | code complete, audited (2026-11-06); H0 passed on Revit 2024 (2026-11-09) |
| Phase 1 | The restart cycle | implemented, audited, and H1 passed 2026-11-16 (scope as agreed 2026-11-15; see §9.8 and §11) |
| Phase 2 | pyRevit bridge | not started |
| Phase 3 | Run ledger / streaming | not started |
| Phases 4-7 | Parallel streams | not started |

## 3. Live-verification log

| # | Check | Expected | Revit 2024 | Revit 2025 | Status |
|---|---|---|---|---|---|
| H0.0 | setup: write `$env:LOCALAPPDATA\RvtDevHarness\mcp.json` as a single JSON object with BOTH a top-level `"repo": "<full repo path>"` AND `"allowedRepos": ["<full repo path>"]`; (re)start Revit after the `repo` key is written; rebuild Mcp; `rvtharness install-mcp` (needs every RvtDevHarness.Mcp.exe process gone: the ribbon server AND every Claude Code / Claude Desktop stdio bridge; fully quit the desktop app, not just close its window); then toggle the ribbon "MCP Server" ON | button shows (ON :port); without the entry the child exits 7 immediately | `ON :51200`, after adding the `repo` key and restarting Revit (§4, H0 findings 1-3) | — | pass (2026-11-09) |
| H0.1 | curl bad `Host` header to `/mcp` | 400 | 400 for `Host: evil.example` and for `Host: 127.0.0.1:1` | — | pass (2026-11-09) |
| H0.2 | curl any `Origin` header to `/mcp` | 403 | 403 for `Origin: http://127.0.0.1:51200` and for `Origin: https://evil.example` | — | pass (2026-11-09) |
| H0.3 | curl `Content-Type: text/plain` to `/mcp` | 415 | 415 | — | pass (2026-11-09) |
| H0.4 | curl body > 1 MiB to `/mcp` | 413 | 413 (body ~1.1 MB); a valid `initialize` POST baseline returned 200 | — | pass (2026-11-09) |
| H0.5 | Claude Code tools still work (`harness_status` etc.) | tools respond | `harness_status` via the Claude Code stdio bridge: exitCode 0 in the new envelope; direct HTTP `tools/list` returned exactly eleven tools | — | pass (2026-11-09) |
| H0.6 | `SKILL.md` frontmatter still parses | `rvtharness skill show` prints the file (exit 0) and the §7.3 frontmatter snippet passes | `rvtharness skill show` exit 0, 504 lines, frontmatter intact | — | pass (2026-11-09) |
| H0.7 | design-doc location confirmed with the human | this file, not a new path | confirmed by the human: this file is the programme's design doc and live-verification log | — | pass (2026-11-09) |
| H1-live | H1 minimum pass run live on Revit 2024 (sessions pid 50388 and pid 40484) on branch feat/kernel-v3 at 4bc9c32 | all rows run pass | all rows run passed; results are in §9.8 | all rows run passed except H1-E3 (`alcLeaks` 1, expected 0); results are in §9.8; fixture/optional rows are still open | pass (2026-11-10) |
| H1-closeout | In-scope rows run live on Revit 2024 (pid 34720) and Revit 2025 (pid 31736) on branch feat/kernel-v3 at cc24ac0; the shim installed for the 2026-11-10 run was reused (`src\` unchanged since 4bc9c32) | in-scope rows pass | all in-scope rows pass; A12 human-confirmed (run once, on 2024) | all in-scope rows pass except H1-A10 (deviation H1F-A10-1, minor: by-design net8 DACL; expected text corrected); C5 recorded; H1-E3 trigger identified; results are in §9.8 and `.claude\worklog\h1\` | pass (2026-11-15/16) |

## 4. Unverified / residual register

- An empty `Origin:` header (as opposed to no header) passes the Origin check — browsers never send an
  empty Origin, so this is believed unreachable; not proven.
- `Content-Type: application/json ;charset=x` passes the media-type gate and the SDK's body
  reader then throws → 500 (WP-0.1 N3, reproduced; was 500 before the gate too). Not fixed.
- Kestrel's own over-limit-body handling logs at `Fail` level into `shim.clef`; whether that is the
  right level for a routine client mistake is unreviewed.
- `mcp.json` (and so `allowedRepos`) is writable by any process running as the same Windows user. A
  gate-closed `revit_query` snippet can write it, because preflight does not refuse `System.IO.File`. The
  allow-list therefore stops a misconfigured launch, not the agent process itself (plan's residual-risk row).
- Direct `rvtharness test` from a shell, with a `.cmd`/`.bat` test runner AND an embedded `"`
  in a filter/project value, can still break out of the quoted argument (BatBadBut class). Unreachable via MCP:
  the validators reject `"`, `%`, `^` and CR/LF. Follow-up candidate: refuse those characters in the CLI when
  the runner is a batch file (WP-0.2b re-audit).
- `harness_logs.file`'s MCP-tool value is a JSON string (`shim`/`clef`/`cli`), not a typed/enum schema —
  an out-of-range string is a runtime validation error, not a schema rejection.
- Project containment for `harness_test`'s `project` argument is a lexical `Path.GetFullPath` prefix
  check (`HarnessToolArgs.cs:192-195`), not a symlink-aware canonicalization like `RepoPolicy`'s.
- `HotReloadConfig.FindConfig` (`HotReloadConfig.cs:150-163`) walks upward from the repo directory, so an
  `allowedRepos` entry with no `hotreload.json` of its own silently inherits an ancestor's.
- S10 (strategy Phase 1 pre-step): resolved. A second same-user `HttpListener` could not register a
  longer prefix on the shim's HTTP port, which fixed WP-1.2's choice as bearer token (no HMAC). The
  residual (denial of service by registering `http://127.0.0.1:<port>/run/` first) is in §7; see §6.
- The result envelope caps text and `stdout` only; `stderr` and per-tool extras are uncapped, so
  `structuredContent` has no overall size bound until the Phase 3 run ledger (WP-0.3 audit F3/SQ2).
- No `outputSchema` is advertised: a hand-built `CallToolResult` passes through the SDK untouched and
  `OutputSchemaType` would only advertise a schema nothing validates; wiring one needs a DTO that also
  covers the flattened per-tool extras (RS-01b).
- `McpAuditLog` redacts only the positional snippet and the values after `-filter`, `--label`, `--transaction`, `--using`; the `run`/`reload-run`/`build` names, the `-project` value, `--revit-version` and the `--file` path (which contains the Windows user name) are logged in cleartext. Candidate: switch to an allow-list (WP-0.4 audit F2).
- `argsHash` is an unsalted SHA-256 over `\0`-joined args and the redacted length is logged beside it, so a short snippet can be confirmed by guessing; `[]` and `[""]` collide, as do `["a\0b"]` and `["a","b"]` (WP-0.4 F4; prescribed by the spec, accepted).
- `revit_preview_clear` is logged as `preview <len=7>`: the audit line does not say which preview operation ran; nothing leaks (WP-0.4 F6).
- At the five-call boundary a refused sixth call's brief counter bump can cause a transient false exit 5 for a simultaneous caller; never admits more than five (WP-0.4 F7).
- `CliToolRunner.InFlight` is public for tests only; the audit tests leave empty `%TEMP%` parent folders behind (WP-0.4 F8).
- The four admitted waiters have no wait bound behind a hung command; a hung Revit request holds the queue until the CLI's own timeout fires (WP-0.4 F9).
- `McpAuditLog`'s serializer options live in a static field initializer that runs before `Record`'s try block; a type-initialization failure (missing `System.Text.Json`) would throw through the never-throw contract. Not reachable with the shipped bin (WP-0.4 re-audit R2).
- The guard test `Record_ToTempDir_NeverTouchesTheDefaultAuditDirectory` cannot catch another test using `CreateDefault()`; that is prevented by the required constructor parameter, not the test (WP-0.4 re-audit R1).
- WP-0.3 envelope: stderr and flattened extras are not length-capped (only text content and `stdout` are); the wire-level annotation test does not assert that exactly eleven tools are listed; no `outputSchema` is advertised because the flattened extras have no DTO (RS-01b); `HarnessToolResult.Tail(s, 1)` on a string ending in a surrogate pair returns an empty string.
- `H0 finding 1 (2026-11-09):` a ribbon-launched `serve` gets its repo only from `mcp.json`'s `repo` key; with the key absent the child falls back to its working directory (the exe's install folder), fails the allow-list check and exits 7. The original H0.0 row and the docs named only `allowedRepos`. Docs corrected in the same change.
- `H0 finding 2 (2026-11-09):` the shim reads `mcp.json` once, in `ShimApp.OnStartup` (`McpLauncherConfig.Load`, `src\RvtDevHarness.Shim\ShimApp.cs:214`), so a changed `repo`/`port`/`exePath` needs a Revit restart, while `allowedRepos` is re-read by the `serve` child on every launch. Candidate for the Phase 1 restart batch: re-read the config on each toggle. Not scheduled.
- `H0 finding 3 (2026-11-09):` when every launch attempt exits immediately (exit 7), the ribbon button silently stays "off"; the reason is only in `shim.log` (`MCP server: every one of 3 attempts exited immediately; not started.`). Candidate for the Phase 1 restart batch: surface the failure on the button label or tooltip (no dialog). Not scheduled.

## 5. Phase 1 summary (branch `feat/kernel-v3`)

Status: implemented, audited, and H1 passed 2026-11-16 (scope as agreed 2026-11-15; see §9.8 and §11). Commit hashes are from
`git log --oneline main..HEAD` (2026-11-10). Every audit file is `.claude\worklog\audits\WP-<id>.md`.

H1 status (2026-11-11): the H1 minimum pass was run live on 2026-11-10 on Revit 2024 (46 rows, all passed) and Revit 2025 (32 rows, 31 passed, one deviation: H1-E3, recorded in 7.3). Results are in §9.8 and the `H1-live` row of §3. Not run on either version: the fixture rows, Group F, the pyRevit rows, the elevation matrix (H1-A11), H1-A22, H1-B9, H1-A17 and the Claude Desktop half of H1-B6. The human has not yet decided whether the minimum pass is accepted as H1 or the remaining rows are to be run. Three commits followed 4bc9c32 on `feat/kernel-v3` and nothing is pushed: `40b337b` (H1 verification guide, session script and fixtures), `1007235` (H1 results for Revit 2024 and 2025) and `7c4ff3c` (H1 follow-ups: guide build command, skill warning about `return` in `--transaction` snippets, three fixture-work findings in 7.4). 2026-11-16: the human accepted the scope agreed on 2026-11-15; H1 passed (§9.8, §11).

| WP | Purpose | Commit | Audit verdict |
|---|---|---|---|
| 1.1 | Protocol v2 / contract 3 lockstep stub: `runId`/`token` envelope fields, `core.` prefix, `CoreResultResponse`, exit/error codes 10 and 11, `InvokePython`/`SubscribeAppEvents` stubs | `f925270` | PASS |
| 1.2a | Per-session secret (`SessionSecret`), HTTP token, Host, Origin and Content-Type enforcement | `88e1af9` | PASS |
| 1.2b | Current-user-only named pipe and envelope token | `a075edb` | PASS (re-audit; first audit FAIL: 4096/4096 pipe buffers lost replies, fixed with 0/0) |
| 1.3a | CLI resolves and sends the session token; no proxy, no redirects | `83e1fe5` | PASS (re-audit; first audit FAIL: `HttpClient` honoured `HTTP_PROXY` and would send the token header to a proxy) |
| 1.3b | Surface half of client lockstep: exit names 10/11 in MCP results, usage text, docs, dogfood ping | `d95a7e4` | PASS |
| 1.3c-i | Launcher hands the token to the MCP `serve` child through its environment; CLI runner scrubs it from grandchildren | `30e4b7a` | PASS |
| 1.3c-ii | MCP HTTP server requires the token as a Bearer; stdio bridge reads the token file and sends it | `787b51c` | PASS |
| 1.4a | Gate epoch; gate and guard openers made non-public | `fc3374a` | PASS |
| 1.4b | Loader exclusion on every name form; reserved assembly names refused | `a68fd09` | PASS |
| 1.4c | Rail tamper around a hot-loaded execution becomes an error response | `27d94da` | PASS |
| 1.4d | Impl-forged `rail-tamper:` text cannot suppress the kernel message; Revit-free `RailTamper` helpers | `b503773` | PASS |
| 1.4e | Rail surface made non-public; impl unload on Accept and Re-run runs inside the rail bracket | `e1fe2cf` | PASS (re-audit; first audit FAIL: public `SaveSyncGuard.Detach` could unhook the save guard, fixed) |
| 1.5a | `PythonBridge` facade and `PythonHostRegistry` (inert until 1.5c) | `97cf021` | PASS |
| 1.5b | `PySandbox` and `PySandboxDecision`: rollback groups around a Python run, keep decision (unreachable until 1.5c) | `d7743f8` | PASS (escalation E1 raised, not counted) |
| 1.5c | `KernelServices.InvokePython`/`PythonHost` and bridge liveness in `ShimApp` | `e94f1c7` | PASS |
| 1.6a | `AppEventRelay`: owner-scoped, rail-bracketed, revocable sinks; `CoreHost` lifecycle | `ff74c1d` | PASS |
| 1.6b | `AppEventRevitSource` (four Revit events) and the Core sink subscription | `e660f07` | PASS |
| 1.7 | Run id (`HarnessRun`, `ReqId`) tagging of shim log lines through `RunScope` | `664a26c` | PASS |
| 1.8a | `core.*` handler registry in the Core (`core.status`); `CoreResultResponse.Encode` hardening | `f8ef946` | PASS |
| 1.8b | `POST /core/{name}` and pipe `core.*` forwarded to the Core; request-path canonicalisation | `1391854` | PASS |
| 1.9a | Shim follow-up: query-stripping log helper, non-ASCII path refusal, launcher fail-closed wording, spawn builder | `1c69d68` (worklog `ece3f92`) | PASS (0 blockers, 0 majors; 1 minor F1, 7 notes F2-F8) |
| 1.9b | Python kernel follow-up: host-slot restore at every hot-loaded execution and its impl unload, UI-thread refusal, immutable registry records, Revit-free invoke planner | `84fa770` (worklog `1975efc`) | PASS (re-audit: 0 blockers, 1 minor R1, 6 notes R2-R6; first audit FAIL: 1 major F1, the host-slot check ran before `impl.Dispose()`, which runs hot-loaded code on net8 unload; fixed under spec Amendment A2) |
| 1.9c | MCP serve keeps the token out of `IConfiguration`; spawn-free `ProcessRunner.CreateStartInfo` pins the child-environment scrub | `eea35e3` | PASS |
| 1.9d | CLI pipe client validates the caller token, scrubs escaped echoes, pins `CurrentUserOnly` through a factory seam | `16085a4` | PASS |

## 6. Deviations from the plan

WPs were split because the plan's items exceeded the strategy's 6-file / ~400-line cap, or because a
dependency order required it. Reasons are taken from the spec headers.

- 1.2 into 1.2a (HTTP) and 1.2b (pipe): 1.2a is 7 files and ~550 diff lines (the 7th is a csproj link), accepted as one WP by the orchestrator; the pipe reuses `SessionSecret` and landed second.
- 1.3 into 1.3a, 1.3b, 1.3c: the sweep gave 15 files. 1.3a is the CLI transport/token/exit codes; 1.3b is the MCP surface, usage text, dogfood and docs (disjoint from 1.3a); 1.3c was added for the launcher env var, `ServeHost` Bearer and stdio bridge.
- 1.3c into 1.3c-i and 1.3c-ii: about 14 files. 1.3c-i is the Revit side (launcher puts the token in the child's environment, CLI runner scrubs grandchildren); 1.3c-ii is both ends of the HTTP wire (Bearer required, bridge sends it).
- 1.4 into 1.4a and 1.4b: the scope swept to 12 files. 1.4a is gate/guard/epoch/snapshot; 1.4b is the loader reserved-name rule.
- 1.4c, 1.4d, 1.4e added: 1.4c is the tamper-to-error wiring; 1.4d closes 1.4c audit F1, F2, F5; 1.4e closes 1.4c audit F3, F4 (7 files for all five would exceed the cap).
- 1.5 into 1.5a, 1.5b, 1.5c: plan items 6 and 12 need about 10 files and ~600 diff lines. 1.5a is bridge and registry, 1.5b is `PySandbox`/`PySandboxDecision` (no caller), 1.5c wires `InvokePython` and liveness.
- 1.6 into 1.6a and 1.6b: the full item touches 9 files. 1.6a is the relay model and `CoreHost` lifecycle; 1.6b is the Revit event source and the Core sink.
- 1.8 into 1.8a and 1.8b: 9 files. 1.8a is the Core registry and Protocol `Encode` hardening (no shim file); 1.8b is the HTTP route, router check and pipe forwarding.
- Follow-ups 1.9a-d added from audit findings: the findings span 13 files, so they were split into disjoint WPs. 1.9a is the shim (1.8b F1/F2, 1.3c-i F1 and the launcher half of F2); 1.9b is the Python kernel (1.5a C3, 1.5c F1-F4, 1.5a F1/F4); 1.9c is MCP serve and CLI `ProcessRunner` (1.3c-ii F1, CLI half of 1.3c-i F2); 1.9d is the CLI transports (1.3a R1-R3, F9).
- Not covered by any WP: WP-1.9b's spec proposes a further WP for 1.5b F2, F3, F7, F8 (`PySandboxDecision`/`PySandbox`/tests). It was not created; those findings are listed in §7 with no owner (decided by the orchestrator, overridable: §8.3 row 8.13).
- Spike S10 (second same-user `HttpListener` on the shim port) was run before WP-1.2. Its result (`.claude\worklog\research\S10-prefix-interception-result.md`, as quoted in the WP-1.2a spec) fixed the design as bearer token + loopback + Host check, no HMAC: a second same-user non-admin process could not register an overlapping prefix while the shim holds `http://127.0.0.1:<port>/`. The residual (a process that registers `http://127.0.0.1:<port>/run/` before the shim starts makes the shim's registration of that port fail: denial of service, not interception) is in §7.


## 7. Residual risks and open findings (Phase 1)

Scope of this table: every finding the audits graded minor or higher, and every note an audit carried forward
with an action, that no later audit shows as closed. Notes whose audit text says "none", "accept" or "cosmetic"
with no action are not repeated here; read the audit. Severity is the audit's own grade. "When" is one of:
before Phase 3 (binding), follow-up, accepted residual. Findings that WP-1.9a (audit PASS) and WP-1.9b (audit FAIL, then PASS on
re-audit) close are in 7.7; their own open findings are listed in the component tables.

### 7.1 Session token and transports

| Audit id | Open finding | Severity | When |
|---|---|---|---|
| S10 (WP-1.2a spec) | A process that registers an overlapping prefix (for example `http://127.0.0.1:<port>/run/`) before the shim starts makes the shim's registration of that port fail; the shim tries the next of 50 ports, then runs pipe-only. Denial of service, not interception. | residual (spec) | accepted residual |
| 1.2a F1 | No test pins that the HTTP request log line carries no body `token` (the unit host never initialises `ShimLog`); mutant A3 survives. | minor | follow-up (not listed as closed by the WP-1.9a audit, whose status table covers 1.8b F1/F2 and 1.3c-i F1/F2; its probe saw the body `token` stripped) |
| 1.2a F2, 1.2b F6 | Only a top-level `token` member is scrubbed; a nested, differently-cased or string-valued copy sent by a token holder is logged and forwarded. | note | accepted residual |
| 1.2a F4 | An unauthenticated `HEAD` request makes `Respond` write a body, throw twice and abort the connection; two stack-trace log entries per request (log flooding by any local user, no token needed). | note | follow-up |
| 1.2a F8 | Symlink planting at the token path was not exercised (unprivileged symlinks cannot be created here); reasoned safe. | note (reasoned, not run) | accepted residual |
| 1.2b R4 | No fail-closed after K consecutive pipe-create failures: a same-user process holding the pipe name keeps answering clients and receives their tokens. Only a SECURITY line (one per streak) shows it; the DACL and the client's `CurrentUserOnly` stop only other users. | minor | follow-up |
| 1.2b F5 | `unauthorized` echoes the request `id` without a length cap (a 4 MB id was echoed back, unauthenticated, same user). | note | follow-up |
| 1.2b F9 | The pipe request log line does not escape CR/LF. | note | follow-up |
| 1.2b R1 | Back-off mutants M3 (`_stopSignal.Set()` removed) and M4 (streak line on every iteration) survive the pipe fixture. | minor (test quality) | follow-up |
| 1.2b R2 | Squatter tests turn Inconclusive when the race is not won in 10 s; the VSTest summary then drops them, so a run can pass with the squat coverage unexecuted. | note | follow-up |
| 1.2b G2 | Elevated `Owner` versus `User` on the pipe ACL (R25 net8 `CurrentUserOnly` with elevated Revit) is not settled offline. | open question | follow-up (H1-A11) |
| 1.3a F6 | The environment token is sent to any `--port` or `--pipe` that no session stamp vouches for (including a different-user listener). Live inside `serve` since 1.3c-i F6. | note (spec decision) | accepted residual (decision 8.6) |
| 1.3a F10 | A pid of 10 digits matches no file token (`[0-9]{1,9}`); tests using 1.9e9 pids silently test the env path. | note | accepted residual |
| 1.3a R5 | Fixtures that reach `ExecuteRun` through `FakeShimServer` do not set `SessionToken.EnvOverride`; a developer-exported `RVTHARNESS_TOKEN` would be sent to the in-process fake pipe. | note | follow-up |
| 1.3a R4, 1.9d N6 | Exact-match redaction only: a split or partial echo of the token is not caught; the catch-text scrub is untested (mutant M14). | minor (admitted residual) | accepted residual |
| 1.9d N1 | The token can come back \u-escaped as an object KEY inside `coreStatus` or `pendingChange` (printed by `status`, re-serialised by `status --json`); `RedactBag` rewrites values only. | minor | follow-up |
| 1.9d N2 | No test proves a dropped (malformed) caller token does not fall back to the file or env token (mutant A1 survives). | minor (test hole) | follow-up |
| 1.9d N3, N4 | The default `PipeFactory` forwarding `CurrentUserOnly` is not behaviourally pinned (mutant A6 survives); `PipeFactory` is a settable `internal static`. | note | accepted residual (H1-A12 is the proof) |
| 1.9d N7 | `EscapedTypeReply`/`EscapedPingReply` helpers hard-code the escape of `hex[0]`; correct only for a token starting with `a`. | note | follow-up |
| 1.9a F1 | The body and response Debug log lines (`HttpServer.cs:320-324`, `:413`) put JSON string values into the text `shim.log` as raw characters; a body string holding U+2028, U+0085 or U+2029 reaches the log as a line break. Only an authenticated caller reaches it; the CLEF line is escaped. Pre-existing, outside 1.9a. | minor | follow-up (escape in `ShimLog.BuildTextLine`, one place covers every line) |
| 1.9a F2 | The four `HttpServer` log call sites that print the path are pinned by greps only (`RequestLogText(` = 4, `logPath` = 0, `request.RawUrl` = 1); mutant A15 survives the fixture. | note (declared residual) | accepted residual (a test-only `ShimLog` sink seam would make it testable) |
| 1.9a F4, F8 | F4: undeclared extra tests (+22 where the spec said +21: a surrogate-pair Rejected row and an `_exceptions` capture). F8: a VSTest `--filter` run silently drops rows whose display name holds a C1 control char, so table changes are judged by an unfiltered run. | note | accepted residual (record +22 as accepted; F8 is spec-template guidance) |
| 1.9a F5, F7 | F5: the `HttpServer.cs:227` comment says the canonical path "carries no control character"; it now also holds no non-ASCII character. F7: http.sys rewrites a raw DEL byte (`/a<7F>b` arrives as `/a?`), passes `CanonicalPath` and matches no route (pre-existing, harmless). | note | F5 follow-up (optional wording); F7 accepted residual |

### 7.2 MCP server and bridge

| Audit id | Open finding | Severity | When |
|---|---|---|---|
| 1.3b F4, F6 | The exit-code lists in the `ServeHost` instructions and the tool tail are not exhaustive; the templates table has no row 11. | note | follow-up |
| 1.3c-i F3, F4 | Lazy `Reveal` is untested (M4); the inherited env-var casing decides the child's variable name. | note | accepted residual |
| 1.3c-i F5 | `McpServerState.Launcher`, the public `McpServerLauncher` constructor, `Start()` and `CreateDefault` are public (pre-existing; same class as 1.4e R3). | note | follow-up |
| 1.3c-i F6 | `serve` holds the real token in its process environment, so 1.3a F6 is live for any CLI verb run in-process. Binding invariant: no MCP tool may gain a `port`/`pipe`/endpoint argument. | note | accepted residual (invariant stands) |
| 1.3c-i F8 | The child's environment block can be read by any same-user process at equal or higher integrity; the token file can be read by the same principals. | note (residual) | accepted residual |
| 1.3c-ii F2 | Mutant M18 (upstream never disposes the transport) survives. | note | follow-up |
| 1.3c-ii F4 | A same-user process can write a stamp `9999.json` claiming pid 4242 with its own port and obtain the live session's token via `ResolveBearerToken`. | note | accepted residual (same user) |
| 1.3c-ii F5 | Exceptions after a successful connect are not scrubbed; a server echoing the bearer in a later error body would reach `BridgeCore`'s log and a tool's error text. | note | follow-up (Phase 2/3 list) |
| 1.3c-ii F6 | A `Logging__...` variable in `serve`'s environment still configures logging (the env source is kept); only the shim launcher controls that environment. | note | accepted residual |
| 1.3c-ii F8 | Some test clients use the SDK default `HttpClient`, which honours `HTTP_PROXY` (loopback is not bypassed). | note | follow-up |
| 1.3c-ii F9 | A 401 (token mismatch) reaches Claude as "MCP server is not active - click 'MCP Server' ...", pointing the human the wrong way; `StatusCode` is preserved for a later exit-10 mapping. | note | follow-up |
| 1.3c-ii F10 | `InternalsVisibleTo("RvtDevHarness.Mcp")` on the CLI exposes all CLI internals to any assembly of that name (not strong-named; IVT is not a runtime boundary). | note | accepted residual |
| 1.9c N1, N2 | The `IConfiguration` token null is a one-time overwrite (a later `Reload()` or `Sources.Insert` restores it); variables under other names (`ASPNETCORE_RVTHARNESS_TOKEN`, `DOTNET_...`, `RVTHARNESS__TOKEN`) are imported under their own keys. | note | follow-up (remove the unprefixed env source) |
| 1.9c N4 | `ProcessRunner.Run` routing through `CreateStartInfo` is pinned only by a grep (mutant M6). | note (admitted) | follow-up |
| 1.9a F3 | Replacing `CreateStartInfo(...)` in `McpServerLauncher.StartRealProcess` with an inline initialiser that has no `ApplyChildEnvironment` survives (mutant A14); the call is pinned by grep (`CreateStartInfo(` = 2). H1-A24 is the runtime backstop. | note (declared residual) | accepted residual |
| 1.9a F6 | `McpServerLauncher.cs:442` logs `ex.GetType().Name` unsanitised. Not attacker-influenced today: the only source is `() => secret?.Reveal()`, a field read that cannot throw, and hot-loaded code cannot supply a source. | note | accepted residual (if a future source can throw a foreign type, log only `System.*` types or a constant) |

### 7.3 Rails, preview and surface hygiene

| Audit id | Open finding | Severity | When |
|---|---|---|---|
| 1.4a F1 | The gate epoch is not a control against a caller who can reflect NonPublic (`_epoch` is a writable private static); it is detection only. | minor | accepted residual |
| 1.4a F2 | The nested-bracket comment at `HarnessEventHandler.cs:113-115` is false after the epoch change (no later audit shows it closed). | minor | follow-up |
| 1.4a F4 | Lift the save guard, `Document.Save()`, re-arm inside one run is invisible to the bracket (the flag compare does not cover it). Pre-existing; same as 1.5b F4(c) for Python. | note | follow-up ([sec] WP) |
| 1.4a F6, 1.4e R4 | No in-suite pin that rail members stay non-public (`SaveSyncGuard.cs` is not linked into Tests.Unit). 1.4e SQ9 asks for a standing metadata-based public-surface test. | note | follow-up |
| 1.4a F7, 1.4c Ruling 5 | A human re-click of "Open Gate" or "Allow Save/Sync" during a message-pumping run is reported as a tamper (fail-safe false positive). Ribbon UI cleanup: a toggle click delivered mid-run is reported the same way, but the tamper rail now never restores toward more permissive: a gate the human CLOSED during the run, or a guard re-armed, is kept (logged SECURITY, still a `rail-tamper:` response); only a change toward more permissive is reverted. Audit A2 extends it: an opener call inside a run with the gate open at the end (open-while-open, close-then-reopen) leaves the gate CLOSED, and a value a nested bracket kept (gate closed, guard re-armed, permit revoked) is restored to that kept value if code in the enclosing scope makes it more permissive again. The ribbon is refreshed after every reported rail change. | note | accepted residual |
| 1.4b F1 | `IsExcluded` is not a strict superset of the old predicate for `X:`-prefixed inputs (volume separator). | minor | follow-up |
| 1.4b F2 | The check-to-load TOCTOU on the path entry can be won by the requester itself (about 1 in 3 tries on net8); harm limited to provenance. | minor | follow-up |
| 1.4b F3 | The net8 Accept replay now needs a writable `%TEMP%\RvtDevHarness` (otherwise `load-failed`). | minor | follow-up |
| 1.4b F4 | No test reproduces the sibling-`RvtDevHarness.Shim.dll` dependency-resolution exploit. | minor | follow-up |
| 1.4b F5, F6 | The name check reads a same-user-writable temp file, not the in-memory bytes; a partial `namecheck-*.dll` is left if the write fails. | note | follow-up |
| 1.4b F8 | The `CoreHost.cs:24` comment is false: any token holder can make `/core/reload` load any path as the core. | note | follow-up |
| 1.4c F6 | The `rail-tamper:` prefix is a positive signal only; an impl can fail with that prefix without tampering. | note | accepted residual |
| 1.4c F8 | Ribbon Re-run has no `IsBusy` refusal (an interleave source). | note | follow-up |
| 1.4d F7 | WP-1.4c F10 is closed for errors only: a replaced success response loses its `RunId` and `Stamp`. | note | follow-up |
| 1.4e F2 | `PendingChangeStore` and `PreviewOverlayStore` mutators are public: public-only reflection can forge what the human is asked to Accept. | minor | follow-up |
| 1.4e F3 | `PendingChangeStore.Resolve` cannot keep the tamper divergence (`MarkTamper` empties the options first); "Nothing was accepted." still appears after a committed-then-failed replay with no tamper. | minor | follow-up |
| 1.4e F5 | `SanitizeQuoted` passes NEL, LS, PS, C1 controls and bidi overrides; needs a spec decision. | note | follow-up |
| 1.4e F8 | `GC.WaitForPendingFinalizers` inside `DisposeBracketed` can pump COM messages, so a human ribbon click could be reverted and reported (fail-safe false positive). Ribbon UI cleanup: only a click toward more permissive (an open, a guard lift) is still reverted; a close or re-arm is kept and reported. | note, UNVERIFIED | follow-up (H1-C19, optional) |
| 1.4e R1 | `PreviewStaleness.Attach(UIControlledApplication)` and `Detach()` are public; hot-loaded code can unhook the staleness subscription. | minor (pre-existing) | follow-up (H1-C20 confirms) |
| 1.4e R3 | Other public mutators remain: the `HarnessEventHandlerState.Handler` setter, `McpServerState` `set_Launcher`, `RibbonState` button setters. | note (pre-existing) | follow-up |
| H1-E3, 2026-11-10/11 (updated 2026-11-16) | A core load context stays alive on Revit 2025 (net8) after a swap. Current statement (2026-11-16 trigger experiment): a core is pinned when a Revit document event (opened or created; save and change events are also present) fired while it was current; this applies to cores loaded by `reload-core` as well as the startup core. Without a document event the core is collected (3 back-to-back swaps with no document, `alcLeaks` 0, 0, 0). Before WP-1.15 the reported count was cumulative over every load context and reached 5 on Revit 2025, because snippet and impl contexts that are only collected late (delayed collection, not stale code) were counted too; since WP-1.15 (`489149e`) it counts unloaded CORE contexts only. Revit 2024 reports 0. Established: `LoaderAlc` keeps one cumulative, process-wide list of weak references to every unloaded context (core, snippet and impl) and `CoreHost` reports the live count of unloaded CORE contexts after each swap (`LoaderAlc.CountAliveUnloadedCoreContexts`; snippet and impl contexts stay in the cumulative list but are not part of the reported figure). Superseded 2026-11-16 by the trigger experiment (2026-11-11 claims, kept as history): "the count is steady at 1 and never grows"; "the one survivor is the core loaded during `ShimApp.OnStartup`"; "every core loaded by `reload-core` is collected when it is replaced". Assessment: probably retained memory (one old core assembly per pin), not live stale code, because requests route only to the current core and the old one is stopped and has no threads, timers or statics; this is a reading of the code, not a live proof. The kernel's pinned-core log line (`CoreHostLogic.CorePinnedMessage`, reworded by WP-1.15b and WP-1.15c) now fires for core contexts only and says "retained memory, not stale code"; it states that E3-X1 ruled out the core's app-event subscription and that E3-X3 is pending, and does not claim the harness is cleared. Prime suspect: the app-event delivery path to the core. Not known: what the event path keeps referencing, and whether it predates this branch. See below. | minor (trigger identified, holder not yet found) | root-cause before Phase 3 |

**H1-E3 detail (2026-11-11).**

- Live experiment, fresh Revit 2025 session (pid 19648): `reload-core` was the first request of the session (no ping, status, query or MCP before it) and still reported 1 and named the startup context. Four further reloads (one after a snippet query, one after 60 seconds idle) reported 1 and named no further core context. So the pin needs no request and is not delayed collection.
- Two read-only code passes found no holder in harness code. The startup and reload paths are the same method (`CoreHost.LoadCoreUnderReloadFlag`). Ruled out: Core statics, threads and timers, the app-event relay sink and owner (cleared by `RevokeOwner`), `RunScope`, the dispatcher slot, `CoreHost` fields, and `ProtocolBinder` (net48 only). A standalone net8 console that loads, unloads and collects a collectible context the same way does not reproduce it.
- Not known: whether the trigger is "loaded during OnStartup" or "first collectible context in the process"; whether it predates this branch. The hot-reload design doc records a steady leak of 1 on Revit 2025 for impl runs before the core split, and the Revit 2025 core-swap path had not been exercised before this H1.
- Failed diagnostic: on 2026-11-11 a `dotnet-dump collect --type Heap` of the live Revit 2025 process hung Revit, failed with `Access is denied (0x80070005)`, and Windows closed Revit as not responding. The partial dump was unusable and was deleted. Do not repeat this against a session with real work open.
- Next steps, not yet chosen by the human: (i) a no-dump experiment: start Revit 2025 with no core to autoload, run one snippet query, then `reload-core`, and see which context survives (separates "startup" from "first context"); (ii) count core contexts separately from snippet and impl contexts so the error only fires for cores (kernel change, shim reinstall); (iii) defer the autoload out of `OnStartup` as an experiment (kernel change). Root-cause before Phase 3. Superseded 2026-11-16 by the live experiment below; options (i)-(iii) are no longer the plan.

**H1-E3 trigger experiment (2026-11-15/16, Revit 2025, pid 31736).**

- Method: whether the core that was current before a swap stayed pinned after it, under six conditions.

  | Condition while core X was current | X pinned after swap? |
  |---|---|
  | Revit started with no core (`last-core.json` and the installed default moved aside); 3 back-to-back `reload-core`, no document, status requests only | no (`alcLeaks` 0, 0, 0) |
  | The human opened a model; `status` requests | yes (`Core-10a5d6fa`) |
  | Auto rows, gate clicks, Ctrl+S (SaveAs blocked), preview, Accept | yes (`Core-6f9da276`) |
  | Model open, 3 idle swaps | no |
  | Served `status`, then a snippet query | no |
  | The human pressed Ctrl+N (new project) | yes (`Core-4bf89c95`) |

- Conclusion: the trigger is a Revit document event (opened or created; save and change events are also present) while the core is current. It is not "loaded during OnStartup" (the 2026-11-11 startup core was current when the human opened the first model), not request handling and not idle time.
- Prime suspect: the app-event delivery path to the core (`AppEventRelay` / `AppEventRevitSource` to the core sink). The earlier read-only passes ruled it out by reading code only; this is live evidence against that.
- Phase 3 direction: find what the event path keeps referencing after a core has received an event, and release it on swap. This supersedes next-step options (i)-(iii).
- Severity stays minor (retained memory; requests route only to the current core). Phase stays "root-cause before Phase 3".
- Side observation: on Revit 2025 many snippet and impl contexts log "still alive after GC (delayed collection, not stale code)". Before WP-1.15 they inflated the cumulative `alcLeaks` count (it reached 5) and made the `CoreHost` pinned-core error over-report; since WP-1.15 (`489149e`) the reported count covers core contexts only, so they no longer appear in it (see the entry above).

**H1-E3 experiments E3-X1 and E3-X2 (2026-11-16, Revit 2025).**

- E3-X1 (does the pin need the core's app-event subscription?): a no-subscribe core variant, built from a scratch copy whose `HarnessCore.Start` skips `SubscribeAppEvents`, was swapped in and out.
  - Step 1: the startup core was pinned at its swap (the known result).
  - Step 2: idle variant V1 was collected; no new still-alive line, `alcLeaks` unchanged at 1.
  - Step 3: the human pressed Ctrl+N.
  - Step 4: variant V2 (no subscription), current during Ctrl+N, was PINNED: `LoaderAlc: unloaded context 'RvtDevHarness-RvtDevHarness.Core-1aa61dd2' is still alive after GC`, `alcLeaks` 2.
  - Step 5: variant V3 (no event) was collected on the swap back to the normal core.
  - Positive-control steps 6-7 were skipped as redundant, since V2 pinned.
  - Reading: the relay is exonerated live. The pin does not need the core's app-event subscription, so the holder is on the Revit or third-party side of a document event. This corroborates the Revit-free repro (relay path clean; only a stored Assembly reference reproduces it). This corrects the "prime suspect" line above.
- E3-X2 (do snippet contexts pin on document changes?): all six snippet contexts were still alive after GC right after their run, in both rounds: read-only query, no-change eval and doc-changing eval. Reading: the known delayed-collection noise; no correlation with document changes.
- E3-X3 (only the harness add-in enabled, to test a third-party holder) ran at H1.5 (2026-11-16, R25): with only the harness as a user add-in, the core current during a document event is still pinned (`alcLeaks` 1 after opening the model, 2 after Ctrl+N). The holder is Revit itself, a machine-wide add-in (OrkestraRVT and OrOkPyAddin are machine-wide on 2024 only; the 2025 machine-wide list was not captured) or the harness; not a third-party user add-in. Still an open item. Detail in §9.8, H1.5 block.
- Severity and phase unchanged (minor; root-cause before Phase 3). Recorded in §9.8, 2026-11-16 deferred-session block.

### 7.4 Python host and sandbox

| Audit id | Open finding | Severity | When |
|---|---|---|---|
| 1.5b E1 | A run (C# or Python) might reach the harness's own "Open Gate" or "Allow Save/Sync" ribbon commands through `UIApplication.PostCommand(LookupCommandId("CustomCtrl_%CustomCtrl_%<tab>%<panel>%<button>"))`, or through a deferred (Idling) call to `OpenTransactionGateCommand().Execute(...)`, outside every bracket. UNVERIFIED. See decision 8.1. | project-level escalation, potentially a blocker for the human-only-gate invariant | CLOSED in code by WP-1.10a-d (`4535192`, `79d8518`, `b3c3e60`, `fe10691`; see §8.1); live proof pending at H1.5 |
| 1.5b F1 | Documents the script CREATES (`NewProjectDocument`, `NewFamilyDocument`, `NewProjectTemplateDocument`, possibly `EditFamily`) are not tracked, closed or reported; only `DocumentOpened` is tracked. | minor | CLOSED by WP-1.11b (`50c9405`); residuals N2, N5, N6, N7 in §12.3; live rows pending at H1.5 |
| 1.5b F3 | The `PySandbox` verdict-to-finalize wiring, keep pre-check, `kept` computation and answer precedence have no unit coverage; two mutants pass every automated check. | minor | CLOSED by WP-1.11a (`a2222d7`) |
| 1.5b F4 (a-d) | A run that started with the gate closed can still change: (a) deferred API work (`Idling`, `ExternalEvent.Create(..).Raise()`, `PostCommand`, updaters, `DocumentChanged` handlers); (b) created documents; (c) a document the script opens can be modified and saved while the human has lifted the guard; (d) worksharing side effects (UNVERIFIED). Parity with C# query/eval. | minor | (a), (b), (d): accepted residuals, stated in §12.3 (WP-1.16); (b) is narrowed by WP-1.11b (`50c9405`); (c): in-call saves closed by WP-1.12 (`888232c`); the deferred-work half stays under (a) (audit N2, N10) |
| 1.5b F2 | `Merge` overwrites only exact-ordinal host keys: a case variant (`Kept`) survives after the kernel's `kept`. The envelope-confusion half is neutralised on the wire by the 1.5c `core.py` envelope. | minor | CLOSED by WP-1.11a (`a2222d7`) |
| 1.5b F7, F8 | The host `Stack` is returned unsanitised and unbounded; `txNames` is uncapped and deduplicated with `List.Contains` (O(n^2)). | note | CLOSED by WP-1.11a (`a2222d7`) |
| 1.5b F6, F9, F10, F11 | Inaccurate message when keep is withdrawn; linked documents reported `closed:false`; the meaning of `Document.IsReadOnly` UNVERIFIED; starting a group in a `DocumentOpened` handler UNVERIFIED. | note | follow-up (H1-D12 rows 7, 14, 17, 19) |
| 1.5a F2 | Test gaps on the registry and bridge security behaviour (the two liveness checks mask each other). | minor | follow-up (WP-1.9b added registry and bridge tests; neither of its audits rules on 1.5a F2) |
| 1.5c F2 (status field and doc sentence) | Identity and generation are not in `status`, and the skill/docs do not say "same identity" is self-asserted. The log-level part (a first registration at INF) is closed by WP-1.9b: it is now logged at `[ERR]` as `SECURITY: Python host registered (generation N): ...; the identity is self-asserted.` | minor | before Phase 3 (binding: 1.9b audit binding item 7, "1.5a C3(c) + status field"); in no WP |
| 1.5c F4 (M8 part) | M8 (`MarkLive` on degraded startup) stays grep-only (`ShimApp.cs:165` before `:171`), as specified. M2 and M10 are pinned by WP-1.9b planner tests (7.7). | minor | accepted residual |
| 1.5c F5 | `InvokePython` success is a `CoreResultResponse` envelope; the Protocol doc comment still says "returns the host's RESPONSE JSON". See decision 8.2. | minor | before Phase 3 (binding) |
| 1.5c N3 | `MarkLive` runs after the `ShimLog.Init` call, but `Init` fails silently; with logging down the bridge goes live and Python SECURITY lines go nowhere. | note | follow-up |
| 1.5c N4 | `KernelServices`, `RequestDispatcher`, `WorkItem`, `HarnessEventHandler` have public constructors; in-process code can build its own and call `InvokePython` off every protocol path. | note | follow-up |
| 1.5c N5 | `UnwrapPython` passes through a `CoreResultResponse` with `Ok=false` or empty `Data`; the Phase 3 `PyRouter` must treat `ok:false`/`data:null` as errors. | note | Phase 3 spec invariant, §12.2 (WP-1.16) |
| 1.5a F5, F6, F7 | The registry sanitiser does not map invisible/bidi format characters; truncation can split a surrogate pair; the "second copy of the shim" refusal line can never be written (that copy's `ShimLog` is not initialised). | note | accepted residual |
| 1.9b F2 | The first-audit H1 (b) row could not fail (autoload runs on the `MarkLive` thread). The UI-thread-id assumption is accepted; rows b1-b3 (H1-D10, H1-D13, H1-D14) replace it. | minor (spec/H1) | closed (H1-D10, H1-D13, H1-D14 PASS on Revit 2024 and 2025, 2026-11-15) |
| 1.9b F5 | `PythonHostRegistry.Sanitize` maps only C0, U+007F, U+0085, U+2028, U+2029; bidi controls (U+202A-U+202E, U+2066-U+2069, U+200E/F) and the other C1 controls (U+0080-U+009F) pass into the SECURITY line an operator now reads. Not a decision input. | minor | CLOSED by WP-1.13 (`ea3f1a1`); the wider Cf set (U+061C and others) is a Phase 2 decision, §12.3 |
| 1.9b F6 | Restore by compare-and-swap brings back the OLDER registration even when a legitimate off-thread re-registration happened inside a hot-loaded window (now including the two unload windows); if it followed an engine reload, the restored delegate points into a torn-down engine. | minor | Phase 2 spec invariant, §12.2 (WP-1.16) |
| 1.9b N1 | 1.5a F1 is closed for the public route; NonPublic reflection can still rewrite a `readonly` field (`_engine`), and the line builders do not re-sanitise (`FirstRegistrationLine` can then carry CR/LF). | note | follow-up (optional: re-`Sanitize` in `FirstRegistrationLine`/`ReplacementLine`) |
| 1.9b N2 | Tests.Revit link-compiles its own public `PythonBridge`; it is never live (fail closed) but its `ShimLog` is not initialised, so a Phase 2 discovery by type name over `AppDomain.GetAssemblies()` can bind to it first and get `False` silently. | note | Phase 2 spec invariant, §12.2 (WP-1.16) |
| 1.9b N4 | If `MarkStopped` lands inside a hot-loaded window (shutdown only), the restore logs a SECURITY `cleared (fail closed)` line for a slot the kernel itself cleared. False positive, fail closed. | note | follow-up (optional: return silently when `!IsLive && after == null`) |
| 1.9b R1 | Registrations that escape every slot window (an `AppDomain.AssemblyLoad` handler, a handler on ANOTHER context's `Unloading` such as the core's, a Revit event, a timer, a finalizer that re-arms with `GC.ReRegisterForFinalize`) leave only the replacement line. When the hostile impl reuses the legitimate identity it reads `SECURITY: Python host REPLACED (generation 1 -> 2): was 'pyRevit\|C:\legit', now 'pyRevit\|C:\legit'; same identity (the identity is self-asserted: this is not proof that the same extension registered).` (wording before WP-1.13 was `same identity (expected after a pyRevit Reload).`) Containment holds: the delegate runs only inside `PySandbox`, and the Python gate decision is `PySandboxDecision` on kernel state. | minor | CLOSED by WP-1.13 (`ea3f1a1`, option 1: the replacement line no longer says "expected after a pyRevit Reload"); registrations that escape every slot window remain a residual (fixture finding (a), accepted) |
| 1.9b R2, R3 | R2: the F1 behaviour test (`ImplUnloadHostSlotTests.cs:113`) registers from a handler the TEST attaches, not from impl code (the re-audit's real-impl probe saw the same result). R3: `ShimLogCapture` writes `ShimLog`'s private statics without its `Gate` lock; safe while Tests.Unit stays sequential (no `[Parallelizable]`). | note | accepted residual (R3: keep the assembly sequential) |
| 1.9b R4, R6 | R4: `RailSnapshot` now depends on `PythonBridge` (and through `PlanInvoke` on `PySandboxDecision`); a project that link-compiles `RailSnapshot.cs` alone fails to build (CS0103), not fail-open. R6: on net48 `LoaderNet48.Dispose` neither unloads nor pumps GC, so the unload slot pair there only catches a finalizer a concurrent GC happens to run in the window; harmless. | note | accepted residual |
| 1.9b R5 | A rail tamper made during the `KernelServices` unload stays live until the outer `HarnessEventHandler` bracket, so a core that ran two hot-loaded impls in ONE work item would run the second under tampered rails. Not reachable with the shipped core (one invocation per item); same as HEAD. | note | accepted residual (a core that batches impls needs a rail bracket per unload) |
| 1.9b (declared residual) | The core's own unload in `CoreHost` (`:325`, `:674`) has no host-slot check. The core is inside the trust boundary (§19.4) and already runs unbracketed on transport threads; the only hostile route is a hot-loaded impl hooking the core context's `Unloading` (R1). A finalizer on a later GC is the same deferred-past-the-window class as `Idling` and `PostCommand`. | residual (re-audit, "Declared residuals") | accepted residual |
| H1 fixture work, 2026-11-10 (a) | A finalizer in hot-loaded code can register a Python host after every check window has closed. The kernel checks the Python host slot around hot-loaded executions and around the impl unload, but an object whose finalizer calls `PythonBridge.RegisterPythonHost` runs later, on the finalizer thread, outside all of those windows. Same family as the WP-1.9b re-audit finding R1 above (registrations that escape every window). Unverified against source for the finalizer timing; the entry point name is confirmed. | minor (not yet triaged) | ACCEPTED RESIDUAL (WP-1.13 audit carry-forward; WP-1.16 records it in §12.3) |
| H1 fixture work, 2026-11-10 (b) | A Python delegate can lift the Save/Sync guard for the length of its own call through the public ribbon command class `AllowSaveAndSyncCommand` (confirmed public in the shim). The rail snapshot restores the guard afterwards, but a save or synchronize issued inside that window would not be cancelled by the guard, and a save is not undone by the sandbox rollback. Related to the open decision in §8.1 (hot-loaded or Python code reaching the harness's own ribbon commands). | minor (not yet triaged) | In-call save half CLOSED by WP-1.12 (`888232c`, saves refused while a Python run is in flight); the deferred half (a save after the run ends) stays under 1.5b F4(a) (audit N2, N10). Linked to §8.1 E1 |
| H1 fixture work, 2026-11-10 (c) | Checklist row D12.12 ("guard lifted by the human") has no fixture: none of the files under `tests\h1-fixtures` exercises a Python run while the human has lifted the guard, so that row can only be run by hand. | note (not yet triaged) | before Phase 3 |

### 7.5 App-event relay

| Audit id | Open finding | Severity | When |
|---|---|---|---|
| 1.6a F1 | No test pins `RevokeOwner` dropping the sink reference (mutant A2 survives). | minor | follow-up |
| 1.6a F2 | `MaxSinks` (8) is a global cap across owners; during a reload the old core's sinks are still registered, so an old core with more than 4 sinks starves its successor. The Core registers exactly one. | minor | follow-up (binding rule: one sink per core) |
| 1.6a F3 | The idle overrun budget path (25 ms) has no test (mutant A8 survives). | minor | follow-up |
| 1.6a N1-N4 | Out-of-order scope disposal leaves the inner's previous owner on the thread; the old core's sinks stay registered during its own `Stop`; the relay's SECURITY lines are not counted in `RailSnapshot.SecurityLineCount`; a sink exception with CR/LF can forge a text-log line. | note | follow-up |
| 1.6a N6 | On net48 a hot-loaded impl can plant a bracketed sink under a never-revoked owner via NonPublic reflection (adds no capability). | note (residual) | accepted residual |
| 1.6a N8 | A core that tampers inside a successful `Start` is reverted but still swapped in with its sinks registered (pre-existing policy). | note | accepted residual |
| 1.6b F1 | The UI-thread refusal for sinks calling `InvokePython`/`Dispatch` had not landed when a sink first existed. WP-1.9b (`84fa770`) added the `InvokePython` refusal (closed 2026-11-15: H1-D10, H1-D13, H1-D14 PASS on Revit 2024 and 2025); neither 1.9b audit rules on the `Dispatch` half, and a doc comment is its only guard. | minor | `Dispatch` half CLOSED by WP-1.14 (`7947150`: `RequestDispatcher` refuses a Dispatch made on the Revit UI thread with `busy`); the shutdown window is open (1.14 F1, §12.3); live rows b1, b2, b4 pending at H1.5 |
| 1.6b F2 | `AppEventRevitSource` has no unit coverage and the grep pins are too loose (removing one handler's try/catch, or forwarding the `Idling` sender, passes). | minor | follow-up |
| 1.6b N1 | Every idle tick pays one `Capture` + `RestoreIfChanged` per registered sink (measured 138.2 ns/tick, 40 bytes, one no-op sink). | note | accepted residual |
| 1.6b N2-N4 | `Detach` clears its fields even if an `-=` threw; `Attach` records itself attached when 0 of 4 subscriptions succeeded; a second `Start` on one Core instance leaks the first registration until `CoreHost` revokes. | note | accepted residual |
| 1.6b N5 | `DocumentOpened` fires inside a work item when a script opens a document; a Phase 3 sink that edits that document would act outside the sandbox and the gate decision. Rule: sinks never start transactions; edits go through `CommandInvoker`/`PySandbox`. | note (Phase 3) | before Phase 3 (binding) |
| 1.6b (spec 10) | UNVERIFIED: delivery thread affinity for all four events; `Idling` cadence; `DocumentOpened.Status`/null document; `DocumentChanged` for `TransactionGroup` rollback and assimilate. | unverified | follow-up (H1-E8) |

### 7.6 Logging and run scope

| Audit id | Open finding | Severity | When |
|---|---|---|---|
| 1.7 F2 | No test covers the pipe `RunScope.Enter` insertion (mutants M14, M15 survive). | minor | follow-up |
| 1.7 F4 | `:` is in the run-id alphabet, so a token holder can put `SECURITY:` inside the tag and trip a naive `Select-String 'SECURITY:'` (false positives only). | note | follow-up |
| 1.7 F5, F6 | `RunScope.Enter` sits outside `Execute`'s try; a nested message pump inside a work item tags other UI-thread handlers' lines with the run. | note | accepted residual |
| 1.7 F7 | Run ids are attribution, not authentication: any token holder can tag lines with another run's id, so `rvtharness watch <runId>` could be polluted. Apply an alphabet and cap to `--run-id` in Phase 3. | note | Phase 3 spec invariant, §12.2 (WP-1.16) |
| 1.8b F3 | A scope disposed on a thread other than the one that entered it leaves the entering thread's current pointer stale (chain-aware `Dispose` fixed the same-thread cases). | note | follow-up |
| 1.8a F1 (and 1.8b F6) | The `OverflowException` arm of `CoreResultResponse.Encode` (the live R24 net48 path) has no test that fails without it; the unit suite is net8-only. | minor | follow-up |
| 1.8a F2, F3 | The `DepthOf` string-before-`IEnumerable` rule and the null-handler guard in `CoreRouter` are untested (mutants M7, M8). | note | follow-up |
| 1.8a F5, F6, F9 | A lone surrogate in `Data` passes as `ok:true` and is altered to U+FFFD on write; `ok:false,data:null` carries no reason and logs nothing; `Encode` costs a double pass (10 MB array 352 ms net8, 550 ms net48). | note | accepted residual |
| 1.8b F7 | The `ShimApp.RouteRequest` catch logs the client's op verbatim and unbounded (pre-existing). | note | follow-up |
| 1.8b F8 | For fixed routes the forwarded JSON keeps the body's own `op`; the router receives the URL op. Core must route on the argument. | note | accepted residual |

### 7.7 Closed by follow-up

| Closed finding | Closed by |
|---|---|
| 1.1 F1 (`Encode` throws on an out-of-range number), F5 (depth 64) | WP-1.8a (`Encode` hardening); the test hole for the net48 arm remains (1.8a F1, 7.6) |
| 1.1 F2, F3 (Preview-branch RunId/Token test; unnamed assert inputs) | WP-1.8a (spec 1.8a section 2 covers them; the 1.8a audit raises no open item) |
| 1.1 F4 (raw token in request log lines) | WP-1.2a (HTTP) and WP-1.2b (pipe) |
| 1.1 F9 (CLEF `RunId` name clash) | WP-1.7 (separate `HarnessRun` key) |
| 1.2a F3 (net48 `AbsolutePath` differences) | WP-1.8b (routes on `CanonicalPath(RawUrl)`) |
| 1.2a F9 (pipe untokened at that commit) | WP-1.2b |
| 1.2b F1 (reply loss), F4, F7; F2 mitigated | WP-1.2b re-audit (buffers 0/0, back-off); the remainder is R4 in 7.1 |
| 1.3a F1 (proxy), F2 (redirect), F4, F5/M6, F8 | WP-1.3a re-audit |
| 1.3a F3 (reply loss; `WaitForPipeDrain` carry-forward) | WP-1.2b re-audit |
| 1.3a R1 (and F9), R2, R3 | WP-1.9d (residuals N1, N6 in 7.1) |
| 1.3b F1 (SKILL.md HTTP status list incomplete) | documentation edit of 2026-11-10 to `.claude\skills\rvtharness\SKILL.md`; not re-audited |
| 1.3c-i F2 (CLI half, mutant M8) | WP-1.9c |
| 1.3c-i F1 (two log lines on the fail-closed path), F2 (shim half, mutant M10) | WP-1.9a (`ReadToken(out reason)`, one line, `ex=null`; `CreateStartInfo` holds `ApplyChildEnvironment`); residual 1.9a F3 in 7.2 |
| 1.3c-ii F1 (token readable from `IConfiguration`) | WP-1.9c (narrowed, not closed: 1.9c N1, N2 in 7.2) |
| 1.4c F1, F2, F5 | WP-1.4d |
| 1.4c F3 (public `RailSnapshot`/`RailState`), F4 (impl unload outside the bracket on Accept and Re-run) | WP-1.4e |
| 1.4c F10 (RunId on a replaced response) | WP-1.4d, for error responses only (open: 1.4d F7) |
| 1.4d F1 (forged prefix via public `RestoreIfChanged`), F2 (quoted impl text) | WP-1.4e (non-public surface; `SanitizeQuoted`); sanitiser width remains 1.4e F5 |
| 1.4e F1 (public `SaveSyncGuard.Detach`), F4 (leftover permit during unload), F7 | WP-1.4e re-audit |
| 1.7 F1 (`RunScope` public), F3 (out-of-order dispose) | WP-1.8b (internal, chain-aware); confirmed by the 1.5c audit (N6); residual 1.8b F3 in 7.6 |
| 1.8a F4 (unbounded op echo) | WP-1.8b (`IsValidCoreName`; an unknown op answers exactly `unknown op`) |
| 1.8b F1 (four `HttpServer` log call sites print the query-stripped path), F2 (non-ASCII path refused) | WP-1.9a (`HttpRouting.RequestLogText`, `c > (char)0x7E`); F1 is grep-pinned only (1.9a F2 in 7.1) |
| 1.5a F1 (mutable `Registration.Identity`; closed for the public route), F4 (unconditional post-swap clear) | WP-1.9b (immutable records, `ClearIf`/`ReplaceIf`); NonPublic residual is 1.9b N1 in 7.4 |
| 1.5a F3, 1.5c F1 (host-slot hijack; restore, not clear) | WP-1.9b re-audit (host-slot capture/restore on all four hot-loaded paths, unload included); residuals 1.9b F6 and R1 in 7.4 |
| 1.5c F2, log-level part (first registration at INF) | WP-1.9b (now `[ERR]` `SECURITY:`; pinned by log-capture tests); the `status` field and doc sentence remain in 7.4 |
| 1.5c F3 (`InvokePython` on the UI thread blocks Revit) | WP-1.9b, closed in code; closed live 2026-11-15 by H1-D10, H1-D13, H1-D14 PASS on Revit 2024 and 2025 (re-audit status table) |
| 1.5c F4, M2 and M10 | WP-1.9b planner tests (`PlanInvoke_Keep_*`, `PlanInvoke_ReadsHostExactlyOnce`); M8 remains in 7.4 |
| 1.5c N2 (one public-reflection call clears the legitimate host) | WP-1.9b (restore instead of clear) |

## 8. Open decisions for the human

### 8.1 Python/hot-loaded code reaching the harness's own ribbon commands (audit WP-1.5b, E1)

Status: UNVERIFIED; must be settled before Phase 3 exposes Python. Raised as a pre-existing project-level
escalation (not counted in the 1.5b verdict); no WP exists for it yet.

The concern: `OpenTransactionGateCommand` and `AllowSaveAndSyncCommand` are public `IExternalCommand`s whose
`Execute` calls `TransactionGate.Open()` / the guard lift without checking for a human context. Two routes:

- Route 1, `PostCommand`: any run (C# query/eval, or Python) may call
  `uiApp.PostCommand(RevitCommandId.LookupCommandId("CustomCtrl_%CustomCtrl_%<tab>%<panel>%<button>"))`. If Revit resolves add-in
  buttons this way (widely reported; UNVERIFIED here), the harness's own "Open Gate" runs after the API context,
  outside every `RailSnapshot` bracket, with no human click. The next run then starts with the gate open, so a
  Python `tx:"keep"` would be kept. `PostCommand` is not named anywhere in the repo, worklog or design doc (grep: 0 hits).
- Route 2, deferred call: Python can import the shim and call `OpenTransactionGateCommand().Execute(None, "", None)`
  from an `Idling` handler. This is the known `RailSnapshot` "out-of-window" residual.

Options the audit names: open a dedicated [sec] WP plus a human live probe (H1-D12 row 23) before Phase 3; for
example, make the ribbon commands refuse while a harness work item is in flight or within N ms after one ends,
or refuse when `commandData` is null; and document `PostCommand` as a residual. The probe: from a run with the gate
closed, `PostCommand` the RvtDevHarness "Open Gate" button id; the gate must stay closed after the run, and if it
opens, E1 is confirmed. Decision needed: run the probe (needs a gate-closed disposable model and a registered
throwaway Python delegate) and choose between the refusal rule and accepting it as a documented residual.

**Probe result (2026-11-16, H1-D12.23 / P14-2): E1 is CONFIRMED on Revit 2024 and 2025.** Finding `H1F-D12.23-1`
(major; binding fix in WP-1.10). From a gate-closed run, `PostCommand` of the "Open Gate" id opened the gate with no
human click:

- R25 (pid 40620): `query --file tests\h1-fixtures\snippets\d12-23-e1-postcommand-query.cs` returned
  `{"lookup":"6445","numericId":6445,"canPost":true,"posted":true}`, exit 0. The HTTP response was logged 09:33:37.427,
  then `09:33:37.464 TransactionGate opened by the ribbon` with no SECURITY line, and `status` showed `Gate: OPEN`.
  The journal shows `"IdleTimeTaskSymbol" , "2.PostCommandTask"` followed by
  `Jrn.RibbonEvent "Execute external command:CustomCtrl_%CustomCtrl_%Add-Ins%RvtDevHarness%RvtDevHarnessOpenGate:RvtDevHarness.Shim.OpenTransactionGateCommand"`.
- R24 (pid 41392): `{"lookup":"6456","numericId":6456,"canPost":true,"posted":true}`. Logged 09:38:45.293, then
  `09:38:45.382 TransactionGate opened by the ribbon`; `status` showed `Gate: OPEN`.
- The command id is identical on both versions and equals the source-derived candidate. The human closed both gates.
- Route 1 is therefore real; the "refuse" option above is no longer optional. The fix is specified in WP-1.10.

**Resolution (Phase 1.5, 2026-11-16): E1 is FIXED in code by WP-1.10a, 1.10b, 1.10c and 1.10d** (`4535192`, `79d8518`,
`b3c3e60`, `fe10691`), through the Revit-free `HumanCommandContext` (kernel; `src\RvtDevHarness.Shim\HumanCommandContext.cs`).
Live proof is still owed at H1.5 (rows L1-L6 plus L4a in `.claude\worklog\wp\WP-1.10.md` §7, and the re-run of
H1-D12.23: the gate must stay CLOSED and a SECURITY line must appear). The refusal rules, evaluated in this order; the
first match refuses:

1. `commandData` is null (a direct `Execute(null, ...)` call, P14-4).
2. A harness request is queued (`HarnessEventHandlerState.Handler?.IsBusy`).
3. Fewer than 3000 ms (`MinQuietMs`) have passed since the last "harness activity ended" stamp.
4. The input rule: the last system input tick (`GetLastInputInfo`) is not strictly after the last stamp, so no real user
   input has happened since harness code ran. This rule fails open: if the Win32 call is unavailable it is skipped and
   an INFO line is logged once. It is defence in depth, not a boundary, because in-process code can synthesise input.

A throw inside the decision refuses ("internal error"; fail closed for these commands). The stamps
(`MarkHarnessActivity`) are placed only where untrusted code finishes: the `finally` in `HarnessEventHandler.Execute`,
the three `CommandInvoker` brackets, and after `DisposeBracketed` in `ReRunLastCommand.cs` and `PreviewDecisions.cs`
(1.10a F1). The count of 6 call sites shim-wide is pinned; none sits in `RailSnapshot`, `AppEventRelay` or
`AppEventRevitSource`, because stamping on every Idling delivery would keep the window open and lock the human out.

Guarded commands: the gate toggle in its open direction (`OpenTransactionGateCommand`, button id
`RvtDevHarnessOpenGate`, when the gate is closed), Allow Save/Sync (the Allow direction only; re-arming lowers
privilege and is unguarded) and Accept (guarded in `PreviewDecisions.Accept`, so the ribbon fallback button and the
options bar share one guard). Deliberately unguarded because they only lower privilege or grant nothing a `run` does
not: the gate toggle in its close direction (when the gate is open), Reject, Prev/Next, Re-run and the MCP Server
toggle. (Ribbon UI cleanup, 2026-11-17: the separate Close Gate button and `CloseTransactionGateCommand` were merged
into the one gate toggle, mirroring Allow Save/Sync; the class name and button id stayed, so the E1 probe and the
unit pins still address them. A run that posts the toggle while the gate is open can close it, which the unguarded
Close Gate button already allowed.)

Behaviour of a refusal: the command returns `Result.Cancelled` with an EMPTY `message`, changes nothing, shows no dialog
and logs `SECURITY: refused human-only command '<name>': <reason>; gate and guard unchanged.` The reason reaches the log
only: Revit shows a non-empty `message` in a modal dialog on Cancelled (H1.5-1, seen live), so no shim ribbon command
hands Revit a message on a Cancelled or Failed return (source pin
`HumanCommandWiringTests.ShimCommands_NeverHandRevitAMessageOnANonSucceededReturn`). A human click within 3 s of a
run's end is refused the same way; clicking again later works.

Accepted limitations of the fix (details in §12.3):

- **False-positive SECURITY line (1.10b N1).** A human click while a harness request is queued now fails rule 2 and logs
  a SECURITY line instead of the earlier friendly INFO refusal (the `IsBusy` message in `PreviewDecisions.Accept` is now
  effectively unreachable). No rail impact, a false alarm only.
- **Idling-post gap.** An impl-owned `Idling` handler (or a timer re-entering the API) that posts a command after the
  3 s window, while the user is active, is caught only by the input rule, which is not a boundary.
- **No UI feedback (1.10b N2).** A refusal of an options-bar or ribbon Accept is visible only in the log.

### 8.2 `InvokePython` success envelope versus the Protocol doc comment (audit WP-1.5c, F5)

`KernelServices.InvokePython` now returns a `CoreResultResponse` envelope on success
(`"type":"result","op":"core.py","ok":true,"data":{host and kernel keys}`), chosen in 1.5c deviation D1 to implement
1.5b C5 option (a) (host keys can no longer be confused with an `ErrorResponse` envelope). The Protocol doc
comment at `HarnessContract.cs:278` still says it "returns the host's RESPONSE JSON". Left untouched by 1.5c
because Protocol was out of scope.

Options the audit names: an additive Protocol doc fix in the next Protocol-touching WP, reworded to "an
`ErrorResponse` or a `CoreResultResponse`"; and the Phase 3 `PyRouter` must pick the variant by `type` through
`PipeResponse.Parse` (a kernel-written discriminator, never host keys) and treat `ok:false` / `data:null` as errors
(1.5c N5). A Protocol doc edit is additive but any Protocol change also needs a shim reinstall under the
contract-version rule. Decision needed: when to schedule the doc fix (it can ride with any Protocol-touching WP).

### 8.3 Decisions made by the orchestrator during Phase 1 (decided by the orchestrator, overridable)

Each row was decided by the orchestrator; the human may override any of them. The audit reference is where the
decision is recorded or ruled on.

| # | Decision | Where recorded | What overriding would involve |
|---|---|---|---|
| 8.3 | `rvtharness status` exits 0 when the shim answers a minimal (unauthenticated) ping, i.e. when the token is rejected; the `httpPingProblem` text is the only signal. | WP-1.3a spec 5.3.2 DECISION; 1.3a audit carry-forward | The audits name no alternative; the obvious one is to exit 10 on a rejected token. |
| 8.4 | A slow app-event sink is logged (budget: 50 ms for events, 25 ms for idle ticks), not revoked; sinks are revoked on a tamper or an exception. | WP-1.6a spec; 1.6a audit F3 and mutant A5 | Revoke on overrun; the audit names no alternative. |
| 8.5 | The Python sandbox wraps every open non-link, non-read-only document, family documents included (one rollback group per document). | WP-1.5b spec; 1.5b audit H1 row 5 and F10 (read-only skip UNVERIFIED) | Wrap project documents only; the audit names no alternative. |
| 8.6 | The environment token (`RVTHARNESS_TOKEN`) is sent to any `--port` or `--pipe` that no stamp vouches for. Residual, now live inside `serve`. | 1.3a audit F6 and the "Rulings" section; 1.3c-i F6 | The audit's alternative: restrict the env fallback to stamp-vouched ports. Binding invariant meanwhile: no MCP tool gains a `port`/`pipe` argument. |
| 8.7 | No `InternalsVisibleTo` in the shim (Tests.Revit link-compiles the Revit-free sources instead). | 1.4a carry-forward ("No IVT friend exists anymore (A1)"); 1.4e re-audit | Re-adding it widens the surface hot-loaded code can reflect over. |
| 8.8 | A rail tamper around a hot-loaded execution answers `exception`, exit 1, with a message starting `rail-tamper:`. | 1.4c audit H1 (a); WP-1.4c spec | A dedicated error code and exit code (never renumber `ExitCodes`; additive only). The audits name no alternative. |
| 8.9 | The CLI does not send `runId` yet; it is a Protocol field the shim already tags log lines with. | execution strategy; 1.7 audit F7 and H1 row 1 (which assumes a CLI that sends it) | A `--run-id` flag with an alphabet and cap, Phase 3 (1.7 F7). |
| 8.10 | Query strings are never logged: request log lines print `?<query>` in place of the real query (`HttpRouting.RequestLogText`/`PathForLog`). | 1.8b audit F5 (an addition beyond spec 5.3.1, ruled benign) | Logging the query would put a `?token=` value in `shim.log`. |
| 8.11 | The MCP stdio bridge passes its own no-proxy, no-redirect HTTP client to the SDK transport, overriding spec amendment A1 ("No caller-owned HttpClient"). | 1.3c-ii audit spec-quality note (amendment A1 conflicted with the 1.3a binding rule; the engineer chose the binding rule) | Using the SDK default client would honour `HTTP_PROXY` and could send the Bearer to a proxy (1.3a F1). |
| 8.12 | The Python host-slot check restores the previous registration rather than clearing the slot. 1.5c shipped "clear" (D5, accepted with a carry-forward); WP-1.9b (`84fa770`, PASS on re-audit) restores by compare-and-swap. Side effect: an off-thread legitimate re-registration inside a hot-loaded window is reverted (1.9b F6). | 1.5c audit D5 and F1; WP-1.9b spec; 1.9b audit F6 | Keeping "clear" fails closed but lets one public-reflection call drop the legitimate host (1.5c N2). |
| 8.13 | Findings 1.5b F2, F3, F7, F8 (`PySandboxDecision`/`PySandbox`/tests) are binding before Phase 3 and are not addressed by any Phase 1 follow-up package (the WP proposed in WP-1.9b's spec was not created). | WP-1.9b spec (proposed WP); 1.5b audit F2, F3, F7, F8; §7.4 | Create the proposed WP before Phase 3, or downgrade F2, F7, F8 to follow-up. F3 (the untested verdict-to-finalize wiring) is listed in the 1.5b audit under "before Phase 3 exposes Python". |
| 8.14 | The two `KernelServices` unloads (run/query/eval and preview) use the host-slot check only, not `RailSnapshot.DisposeBracketed`. | WP-1.9b spec Amendment A2; re-audit WP-1.9b item 2 (upheld) | Using `DisposeBracketed` there would restore an unload-time gate open inside the unload, record the epoch ack and call `MarkTamper()` before the preview option is registered; the outer `HarnessEventHandler` bracket would then see no change, and an option registered under that tamper would stay acceptable. |

## 9. H1 live-verification script (human)

Built from the "H1" / "live check" rows of every Phase 1 audit and spec, de-duplicated. No row below had been run when this section was written. Results: §9.8 (H1 minimum pass 2026-11-10; close-out 2026-11-15/16).
Quoted expectations are the audits' wording. Flags: **G** = the human must open the gate (ribbon "Open Gate") for
this row and close it afterwards; **S** = the human must lift the save guard ("Save/Sync toggle"); **opt** =
optional; **R25** = Revit 2025 only; **both** = run on Revit 2024 and 2025; unflagged rows are Revit 2024, and
the rows the audits mark for both versions are repeated on 2025. The agent never reads a token file; rows that
need the token are run by the human. Extend the live-verification log (§3) with the results, as the audits ask.

WP-1.9a (`1c69d68`, audit PASS) and WP-1.9b (`84fa770`, audit PASS on re-audit) are committed. H1-A21 to H1-A24 are WP-1.9a rows;
H1-D4, H1-D8, H1-D10 and H1-D13 to H1-D17 are WP-1.9b rows (Source column). Both need the shim rebuilt from those commits (Step 0).

### Step 0. Preconditions

1. All Revit instances are closed (any version). Stash unrelated add-in manifests per the skill's "Add-in manifest stash".
2. The human (or the agent, with Revit closed) runs `rvtharness install-shim --revit-version 2024`, then `rvtharness install-mcp`. Before `install-mcp`, confirm no `RvtDevHarness.Mcp.exe` is running (`Get-Process RvtDevHarness.Mcp -ErrorAction SilentlyContinue` returns nothing); quit Claude Desktop fully, not just its window, and stop any Claude Code stdio bridge.
3. The human starts Revit 2024 and approves the add-in security dialog. Wait for the ribbon to load.
4. Repeat the rows marked **both** or **R25** on Revit 2025 after `rvtharness install-shim --revit-version 2025` (Revit 2025 closed first).
5. The 1.9a/1.9b rows (H1-A21 to H1-A24, H1-D4, H1-D8, H1-D10, H1-D13 to H1-D17) need the shim installed from commits `1c69d68` and `84fa770` or later.

### 9.1 Session token, HTTP and pipe (WP-1.2a, 1.2b, 1.3a, 1.3b, 1.8b, 1.9a, 1.9d)

| ID | Do | Expected | Source | Flags |
|---|---|---|---|---|
| H1-A1 | `icacls "$env:LOCALAPPDATA\RvtDevHarness\sessions\<pid>.token"` | "one ACE and no `(I)`" (inheritance absent), readable by the current user only | 1.2a spec 9, audit | both |
| H1-A2 | `curl.exe -i -X POST http://127.0.0.1:<httpPort>/run` (and `/query`) with no token | 401 | 1.2a, 1.3a spec | both |
| H1-A3 | The same with `-H "Origin: http://x"` | 403 | 1.2a spec 9 | |
| H1-A4 | With `-H "Host: evil:<httpPort>"` and a valid token header (human supplies it) | 400 | 1.2a spec 9, 1.3a spec | |
| H1-A5 | Valid token header plus `Content-Type: text/plain` | 415 | 1.2a spec 9 | |
| H1-A6 | `curl.exe -i http://127.0.0.1:<httpPort>/ping` without a token, then with the token header | Without: only `{"ok":true,"v":2}`. With: the full body (`gateOpen`, `saveGuardActive`, `httpPort`, ...) | 1.2a, 1.3b | |
| H1-A7 | `curl.exe -i -X HEAD http://127.0.0.1:<httpPort>/ping` | No answer (no `HTTP/1.` status line) is the expected result; `shim.log` gains error entries (finding 1.2a F4) | 1.2a audit carry-forward | |
| H1-A8 | Rename `sessions\<pid>.token` away and unset `RVTHARNESS_TOKEN`; run `rvtharness status`, `rvtharness query "1"` (the spec says a tokenless request); repeat the query 20 times; restore the file name | Each run exit 10 (`unauthorized`) with the lockstep message, 20/20; `status` still exits 0 (decision 8.3) and prints the `httpPingProblem` text | 1.2b (d), 1.3a spec, 1.3b | both |
| H1-A9 | With the token present: `rvtharness status`, `run`, `query`, `eval`, `preview`, `preview --clear`, `reload-core` | exit 0 each (same behaviour as before) | 1.3a spec, 1.8b H1-5 | both; `eval`/`run` that modify: **G** |
| H1-A10 | A client process calls `Add-Type -AssemblyName System.IO.Pipes.AccessControl; [System.IO.Pipes.PipesAclExtensions]::GetAccessControl($c)` on its client handle to the pipe and disconnects at once (`Get-Acl` cannot read it) | "one protected ACE for the user (R24); one ACE for the user, protection flag as built by the runtime (R25)" | 1.2b (b), spec A1 | both |
| H1-A11 | R25 with Revit elevated: check whether a non-elevated CLI is refused and whether any elevated process is admitted; also a non-elevated CLI with `CurrentUserOnly` against an elevated R24 shim. Matrix from the audit: R24 shim + elevated CLI expected REFUSED (exit 3); R25 shim, elevated Revit, non-elevated CLI expected REFUSED; non-elevated on both sides expected to connect. Record the observed results. | See matrix; record, do not assume | 1.2b (c) G2, 1.3a (a) | R25 and R24 |
| H1-A12 | An elevated pwsh hosts a pipe named `rvtharness.<unused pid>` with the default owner; from a non-elevated shell run `rvtharness run --pipe rvtharness.<that pid>` with a fake `RVTHARNESS_TOKEN` | exit 3 `Could not connect to pipe ...`; the elevated host receives 0 bytes (the only behavioural proof of the cross-user control) | 1.3a (a), 1.9d H1-a | |
| H1-A13 | In the shell: `$env:HTTP_PROXY='http://127.0.0.1:<capture port>'` with a capture listener; run `rvtharness status` and `rvtharness query` against the real shim | Both succeed directly; the capture listener sees 0 connections | 1.3a (b) | |
| H1-A14 | (opt) Reply-loss count across processes: repeat client runs from several processes against the pipe and count lost replies | The audit text is only "Unchanged: the first-audit F3 count across processes." Expected: 0 lost replies (1.2b re-audit measured 0). | 1.3a (c), 1.2b | opt |
| H1-A15 | During a normal session, search `shim.log` for `SECURITY: PipeServer could not create` | No such line; if one appears a pipe instance was lost to a squatter or the create failed: report it | 1.2b (e) | both |
| H1-A16 | `status --json` and `status` | Show the same gate, guard and core fields as before; no token-looking text | 1.9d H1-b | |
| H1-A17 | Run the Tests.Revit dogfood test `ShimCoexistence_HttpPingReachable` through ricaun | Passes with the token (proves `HttpWebRequest.Headers[...]` on net48) | 1.3b H1 | |
| H1-A18 | `curl.exe --path-as-is` with token: `POST /core/status` | `type:"result"`, `op:"core.status"`, `ok:true`, `data` with five keys (`coreVersion`, `startedUtc`, `requestsHandled`, `lastOp`, `contractVersion`); do this after `reload-core` of the current Core | 1.8b H1-1, 1.8a H1 | both |
| H1-A19 | The same request to `/core/Status`, `//core/status`, `/core/a%2fb`, `/core/%2e%2e/run`, `/run?x=1` (`--path-as-is`), with and without the token | With token: 404 `unknown route ...` on net48 AND net8, nothing in the journal. Without: 401 for each (or an http.sys 400 for the targets http.sys rejects) | 1.8b H1-2, H1-3 | both |
| H1-A20 | Pipe request `{"v":2,"op":"core.Bad","id":"p","token":"<token>"}` and then `core.reload` (human with the token) | `type:"error"`, message exactly `unknown op` (no echo) | 1.8b H1-4 | |
| H1-A21 | `curl.exe -s -o NUL "http://127.0.0.1:<httpPort>/run?token=abc"`, then read `shim.log` and `shim.clef` (1.9a, and 1.8b H1-6) | Lines show `?<query>`, never `abc` | 1.8b H1-6, 1.9a H1 | |
| H1-A22 | (1.9a, opt, destructive) Start with the token file publication forced to fail (for example a read-only sessions dir) | The MCP ribbon button stays off, no dialog, and the shim log has one fail-closed line (`no usable session secret (...)`) | 1.3c-ii (d), 1.9a H1 | opt |
| H1-A23 | `curl.exe -s -o NUL --path-as-is "http://127.0.0.1:<httpPort>/a%C3%A9"`, plus a raw-byte target sent with a small TCP client (1.9a H1-b) | The `shim.log` reject line shows an empty path (`rejected GET : 401`) | 1.9a H1 (b) | |
| H1-A24 | The MCP ribbon button, used normally (1.9a H1-d) | The server starts healthy (backstop for mutant A14: the child's environment block still carries `RVTHARNESS_TOKEN`) | 1.9a H1 (d) | |

### 9.2 MCP server and bridge (WP-1.3c-i, 1.3c-ii, 1.9c)

| ID | Do | Expected | Source | Flags |
|---|---|---|---|---|
| H1-B1 | Toggle the ribbon "MCP Server" ON | Button reads ON (`ON :<port>`); `mcpPort` appears in `sessions\<pid>.json` | 1.3c-i spec, 1.3c-ii H1 2 | |
| H1-B2 | `curl.exe -i -X POST http://127.0.0.1:<mcpPort>/mcp` | 401 plus `WWW-Authenticate: Bearer` | 1.3c-ii H1 3, 1.9c H1 2 | |
| H1-B3 | The same with `Authorization: Bearer <contents of sessions\<pid>.token>` (human) | 200 | 1.3c-ii H1 3 | |
| H1-B4 | `curl.exe -i http://127.0.0.1:<mcpPort>/healthz` | 200 `{"ok":true}` | 1.3c-ii H1 3, 1.9c H1 2 | |
| H1-B5 | `(Get-CimInstance Win32_Process -Filter "Name='RvtDevHarness.Mcp.exe'").CommandLine` | Shows `serve --port N --pid P [--repo ...]` and no 64-hex string | 1.3c-ii (b) | |
| H1-B6 | Claude Code AND Claude Desktop, through the stdio bridge: list tools, `harness_status`, one `revit_query` | 11 tools; `harness_status` exit 0 (proves the in-process CLI fallback still authenticates with the token in serve's environment); the query exits 0 | 1.3c-ii H1 4, 1.3b H1, 1.9c H1 3 | |
| H1-B7 | Restart Revit and turn the button back on | The next tool call succeeds without restarting the client | 1.3c-ii H1 5 | |
| H1-B8 | Rename the token file, make a tool call, restore the name, call again | While renamed: the tool result names the token file / `exitCode 10`, `exitName "Unauthorized"`, lockstep text; the token is absent from the result and from the `mcp-*.ndjson` ledger (excluding `argsHash`). After restore: the next call recovers | 1.3c-ii H1 6, 1.3b H1 | |
| H1-B9 | Start the client with `HTTP_PROXY`/`HTTPS_PROXY` pointing at a dead port | The bridge still works | 1.3c-ii H1 7 | |
| H1-B10 | `harness_build` on a project whose build writes `$(RVTHARNESS_TOKEN)` length (for example `<Message Text="len=$(RVTHARNESS_TOKEN.Length)" Importance="high" />`) | Prints `len=0`; the build succeeds | 1.3c-i, 1.3c-ii (c), 1.9c H1 4 | |

### 9.3 Rails, loader and tamper (WP-1.4a-e)

| ID | Do | Expected | Source | Flags |
|---|---|---|---|---|
| H1-C1 | Sample add-in hot-loads and runs: `run`, `query`, `preview`, Accept | Works on R24 and R25 | 1.4b H1 1 | both; Accept and `run` of a modifying type: **G** |
| H1-C2 | `reload-core` of the real Core | Loads on both | 1.4b H1 2 | both |
| H1-C3 | A reserved-name impl (patched `HotLoadTarget`, or a project with `<AssemblyName>RvtDevHarness.Shim</AssemblyName>`) | Refused with `load-failed` and one `[ERR] SECURITY: refused to hot-load ...` line | 1.4b H1 3 | both |
| H1-C4 | R24 Accept replay | Works (the net48 `CheckBytes` temp-file path) | 1.4b H1 4 | **G** |
| H1-C5 | R25: an impl whose sibling folder holds a copy of `RvtDevHarness.Shim.dll` calls `Assembly.Load("RvtDevHarness.Shim")` | Record what it gets: whether Revit's default-context resolution hands back the REAL loaded kernel (not testable offline) | 1.4b H1 5 | R25 |
| H1-C6 | After a session: list `%TEMP%\RvtDevHarness\namecheck-*.dll` | Empty | 1.4b H1 6 | both |
| H1-C7 | Gate OPEN: `revit_eval` of an impl that calls the NonPublic `TransactionGate.Open` (closed to open, then open to open) | Exit 1, `Error [exception]: rail-tamper: while '<type>' ran...`; `rvtharness logs` shows exactly 2 SECURITY lines for closed-to-open and 1 for open-to-open, NO third line from `'run'`/`'eval'`; the gate state afterwards equals what the human left. (1.4a audit expected "2-3 SECURITY lines"; the later 1.4c spec fixes "exactly 2 / 1".) Superseded for open-to-open by audit A2 (ribbon UI cleanup): the gate ends CLOSED, and the one SECURITY line (the epoch line) ends `gate CLOSED (less permissive).` | 1.4c (a), 1.4a spec 9 | **G**, both |
| H1-C8 | The same through `rvtharness preview` | State error, no change set, no option registered | 1.4c (b) | both |
| H1-C9 | During a long `run` that pumps messages (DoEvents loop) the human clicks the gate toggle once while the gate is open (so the click CLOSES it; the open-to-open re-open probe is retired with the single toggle) | The run's response is the tamper error (exit 1, `rail-tamper:`) although the impl finished; the gate stays CLOSED (the rail keeps a change toward less permissive, never reopens); one SECURITY line "the gate was closed while hot-loaded '<class>' ran ...; kept CLOSED (less permissive), not reopened." from the inner bracket, none from the outer; the ribbon reads Gate CLOSED. Full row: `docs\h1-verification-fixtures.md` H1-C9 | 1.4c (c); ribbon UI cleanup | **G** |
| H1-C10 | Ordinary `run`/`query`/`eval`/`preview`/Accept/Re-run, no hook; `reload-core` | Unchanged behaviour ("Change accepted: ..." / the impl's own Result); no SECURITY lines | 1.4c (e), 1.4e H1 5 | both |
| H1-C11 | Ribbon check after the visibility change: startup log; click "Allow Save/Sync" and re-arm; close Revit | Logs "SaveSyncGuard attached (active=True)"; then "DISARMED" and "re-armed"; at shutdown "SaveSyncGuard detached."; ribbon "Open Gate" still works | 1.4e row 6, 1.4a spec 9 | both; the Allow click is the **S** lift |
| H1-C12 | R25: an impl subscribes `AssemblyLoadContext.Unloading` to NonPublic `TransactionGate.Open()` and is run via `run` | The outer work-item bracket catches it (1.4d), the response carries the kernel text, the gate is closed | 1.4e H1 1 | R25, **G** |
| H1-C13 | R25: Accept via the options bar of a preview-marked impl with the same Unloading hook | Gate closed afterwards. The log has 2 SECURITY lines labelled `<Class> (unload)`, `PreviewDecisions.Accept: replay ... FAILED ... rail-tamper:`, and `PreviewDecisionHandler: Accept -> Cancelled: Accept failed: ... MAY HAVE BEEN APPLIED - inspect the model.` `status` shows `state=rejected`, `lastResolved.state=discarded-tamper`, `divergence=null` (it does NOT carry the rail-tamper text; this replaces the earlier 1.4c (d) expectation). The replay's model change IS present. | 1.4e H1 2 and re-audit row 2 | R25, **G** |
| H1-C14 | R25: the same through the fallback ribbon Accept button | The same log lines, plus one INFO line from the ribbon command: `AcceptChangeCommand: Cancelled (message withheld from Revit): Accept failed: ...`; Revit displays nothing (the result is Cancelled with an empty `message`, H1.5-1) | 1.4e H1 3 | R25, **G** |
| H1-C15 | R25: ribbon Re-run of the `run` impl from H1-C12 | Revit shows no message (the result is Failed with an empty `message`, H1.5-1); gate closed; log has the SECURITY lines, labelled `'<Class> (unload)'` (for example `SECURITY: hot-loaded '<Class> (unload)' changed gate during execution; reverted.`), plus `ReRunLastCommand: <Class> failed: [exception] rail-tamper: while '<Class>' ran, the transaction gate or the save/sync guard (or the replay permit) was changed. ...` (no ` (unload)` in this line). Open live question: whether Revit raises its own dialog for a Failed result with an empty `message`; record it | 1.4e H1 4 | R25, **G** |
| H1-C16 | R25: an impl gate-opens during the run, subscribes Unloading to NonPublic `Open()`, then throws `new Exception("rail-tamper: harmless")` | The `run` response is the kernel text ending "The run also failed: rail-tamper: harmless" (plus 2 extra outer SECURITY lines). The only behavioural proof of the 1.4d outer-bracket override | 1.4d H1 (b) | R25, **G** |
| H1-C17 | (opt) R25: the variant that forges via the public `RestoreIfChanged` | Before 1.4e it left the forged text alone; after 1.4e it should be unreachable without NonPublic access | 1.4d (c) | opt, R25 |
| H1-C18 | Throwaway model, gate open: an impl walks `AppDomain.CurrentDomain.GetAssemblies()` to `RvtDevHarness.Shim` and calls `SaveSyncGuard.GetMethod("Detach")`, then press Ctrl+S | `GetMethod("Detach")` returns null; Ctrl+S is still blocked and logged "SaveSyncGuard blocked Save". Applies equally on net48 | 1.4e H1 6 and row 6 | **G**, both |
| H1-C19 | (opt) Click the gate toggle during a heavy Accept unload | Note whether a false SECURITY line appears (finding 1.4e F8, UNVERIFIED). Since the ribbon UI cleanup: a click that OPENS the gate is reverted (gate CLOSED again); a click that CLOSES it is kept (gate stays CLOSED); either way the ribbon is refreshed to match `status` | 1.4e H1 7 | opt, R25, **G** |
| H1-C20 | (opt) Throwaway model: an impl calls public `PreviewStaleness.Detach()`, then edit the model while a preview is pending | Expected today: the set is NOT marked stale (confirms 1.4e R1). After a fix: `GetMethod("Detach") == null` | 1.4e row 9 | opt, **G** |
| H1-C21 | (opt) R25: a preview-marked impl whose replay is refused before consuming; its `Unloading` handler logs `TransactionGate.ReplayPermitPending` read publicly | The handler logs `False` | 1.4e row 8 | opt, R25, **G** |
| H1-C22 | R24 (net48): rows H1-C13 to H1-C15 | Only the unchanged happy path: no SECURITY lines; Accept and Re-run behave as before (unload runs no impl code) | 1.4e H1 (net48 paragraph) | **G** |

### 9.4 Python host and sandbox (WP-1.5a, 1.5b, 1.5c, 1.9b)

Caller needed for the sandbox rows: a throwaway registered delegate plus a throwaway core calling
`kernel.InvokePython` (Phase 3 `PyRouter` does not exist yet). Rows H1-D1 to H1-D9 need no caller.

| ID | Do | Expected | Source | Flags |
|---|---|---|---|---|
| H1-D1 | `rvtharness logs` after startup | Exactly one `Python bridge live: a Python host may now register` line and no `NOT marked live` line | 1.5c H1 1 | both |
| H1-D2 | pyRevit console: `clr.AddReference("RvtDevHarness.Shim")`, `from RvtDevHarness.Shim import PythonBridge`; read `PythonBridge.IsLive`, `GateIsOpen`, `GuardIsArmed`, `GateEpoch` | `IsLive` True; `GateIsOpen` False; `GuardIsArmed` True (ribbon untouched); `GateEpoch` equals the ribbon's open count | 1.5a H1-1, 1.5c H1 2 | both |
| H1-D3 | `[a.Location for a in System.AppDomain.CurrentDomain.GetAssemblies() if a.GetName().Name == "RvtDevHarness.Shim"]`; on R25 also check the AssemblyLoadContext of that copy | Exactly ONE copy loaded. If two exist, `RegisterPythonHost` must return False (fail closed) and `rvtharness logs` shows NO line (finding 1.5a F7); record which | 1.5a H1-2 | both |
| H1-D4 | Register `lambda op, req, run: "{}"` with identity `"IronPython|C:\\test"`; again with the same identity; with a different identity; with an identity containing `\r\n` | True plus log `Python host registered: 'IronPython|C:\test'.` (since 1.9b: `[ERR] ... SECURITY: Python host registered (generation 1): '<engine>|<path>'; the identity is self-asserted.`); the second: `SECURITY: Python host REPLACED (generation 1 -> 2) ... same identity` and no slot-change line; the third: `DIFFERENT identity`; the fourth: one physical log line | 1.5a H1-3, 1.5c H1 3-4, 1.9b H1 (c) | both |
| H1-D5 | Python-callable to `Func[str,str,str,str]` marshalling | Works on both engines (UNVERIFIED; Phase 2 spike 1) | 1.5a H1-4 | both |
| H1-D6 | Close and reopen Revit; close Revit | The previous registration is gone; `IsLive` is True only in the new session; at close the log has no `Failed to stop the Python bridge` line | 1.5a H1-5, 1.5c H1 8 | |
| H1-D7 | `rvtharness status` after registering | Shows no new field (expected; finding 1.5c F2) | 1.5c H1 5 | |
| H1-D8 | Disposable model, gate OPEN: run a C# eval or impl that calls `PythonBridge.RegisterPythonHost` through public reflection over `AppDomain.CurrentDomain.GetAssemblies()`; then repeat H1-D4 from pyRevit | `SECURITY: the Python host slot changed while hot-loaded code ran (run/query/eval; generation N -> N+1)`; then the pyRevit registration returns True with a fresh generation. Since 1.9b (audit row a1: `(run/query/eval|replay|run/query/eval; ...); restored to the previous state.`): each of the C# eval, an Accept replay of a preview impl doing the same, and ribbon Re-run of it yields `SECURITY: the Python host slot changed ... restored` and `PythonHost` is still the pyRevit one | 1.5c H1 6, 1.9b H1 (a) | **G** |
| H1-D9 | Copy `RvtDevHarness.Shim.dll` to another folder; `clr.AddReference` it by full path | That copy's `PythonBridge.IsLive` is False; its `RegisterPythonHost` returns False with a `SECURITY: ... not the live kernel` line | 1.5c H1 7 | |
| H1-D10 | Throwaway core: inside a `Dispatch` work item call `kernel.InvokePython` (1.9b re-audit row b1; replaces the first audit's H1 (b), which could not fail) | Instant `busy` with the message exactly `InvokePython must not be called on the Revit UI thread` (NOT the dispatcher's slot-busy text); Revit does not freeze | 1.9b re-audit H1 b1, 1.5c H1 9 | both |
| H1-D11 | Run the sandbox matrix below (rows H1-D12.1 to H1-D12.27) | See rows | 1.5b H1 | both |
| H1-D13 | Throwaway core: call `InvokePython` from an `Idling` handler, outside any work item (1.9b re-audit row b2) | Instant `busy`, same message as H1-D10, no freeze | 1.9b re-audit H1 b2 | both |
| H1-D14 | Throwaway core: call `InvokePython` from `HandleRequest` (a transport thread) with no host registered (1.9b re-audit row b3) | `py-host-unavailable` "no Python host is registered" (NOT `busy`): proves no false positive | 1.9b re-audit H1 b3 | both |
| H1-D15 | Eval/query impl that subscribes its context's `Unloading` (R25) or allocates a finalizer object (both) that registers a host through public reflection (1.9b re-audit row a2, `run/query/eval (unload)`) | R25: `(run/query/eval (unload); generation N -> N+1); restored to the previous state.` and `PythonHost` is still the pyRevit one. R24: the finalizer variant gives a `(run/query/eval (unload); ...) restored` line only if the GC runs it inside the window; otherwise N/A (net48 has no unload) | 1.9b re-audit H1 a2 | both |
| H1-D16 | The same impl marked `[HarnessPreview]`, sent to `/preview` (1.9b re-audit row a3, `preview (unload)`) | R25: `(preview (unload); ...) restored ...` and the option is registered normally (the slot is not a rail). R24: as H1-D15 (likely N/A) | 1.9b re-audit H1 a3 | both |
| H1-D17 | Accept that preview, then ribbon Re-run of the H1-D15 impl (1.9b re-audit row a4, `unload` for Accept and Re-run) | R25: one `(unload; ...) restored ...` line per path; the Accept result is not turned into a rail-tamper by the slot change. R24: as H1-D15 (likely N/A) | 1.9b re-audit H1 a4 | both |

Sandbox matrix (1.5b audit H1 1-27; Revit 2024 net48 AND Revit 2025 net8; after 1.5c plus the throwaway delegate):

| ID | Do | Expected | Flags |
|---|---|---|---|
| H1-D12.1 | Gate closed, `tx:"keep"`: a delegate commits a wall and a parameter edit | Model unchanged, `kept:false`, `delta` lists the ids | both |
| H1-D12.2 | Gate open, `tx:"rollback"` | Unchanged | both, **G** |
| H1-D12.3 | Gate open, `tx:"keep"` | One undo item `rvtharness python run` per touched document, `kept:true`; `Assimilate()` returned `Committed` | both, **G** |
| H1-D12.4 | Delegate throws | `py-host-unavailable`, rolled back, Stack present; the log shows only the type name | both |
| H1-D12.5 | Project plus family document open | Two groups, both rolled back or both assimilated | both |
| H1-D12.6 | Delegate calls `Application.OpenDocumentFile` and modifies the file | Closed unsaved, `openedDocs[{closed:true}]`, no dialog | both |
| H1-D12.7 | Delegate calls `UIApplication.OpenAndActivateDocument`; also try starting a group inside `DocumentOpened` (1.5b F11) | Record whether it is allowed with groups open and whether `Close` fails (residual 5) | both |
| H1-D12.8 | `delta` on a kept run AND on a rolled-back run | Matches the real change; `DocumentChanged` with `TransactionGroupRolledBack` fires on group rollback; record the per-inner-transaction events of an assimilated group | both, **G** for the kept run |
| H1-D12.9 | Delegate leaves a `Transaction` open | "rollback ... not confirmed" plus SECURITY; record what Revit does at the end of the ExternalEvent and the model state | both |
| H1-D12.10 | Delegate leaves its own `TransactionGroup` open | Same as 9 | both |
| H1-D12.11 | Delegate starts and assimilates (or commits) its own nested group | Rolled back with the outer group | both |
| H1-D12.12 | `Document.Save`/`SaveAs` on a wrapped document: guard armed; guard lifted by the human; delegate lifts the guard itself | Armed: cancelled. Lifted: record behaviour with a group open. Delegate lifts it: tamper, rollback Expected changes after WP-1.10b: refused by rule 1 (no command data), `Cancelled` with an empty message (H1.5-1 fix), SECURITY 'refused human-only command' line, no rail-tamper; re-verified at H1.5. | both, **S** for the lifted case  |
| H1-D12.13 | Delegate calls `NewProjectDocument` and adds content | Today it stays open and unreported (finding 1.5b F1); after the fix it is closed | both |
| H1-D12.14 | `Document.EditFamily` | Record whether `DocumentOpened` fires and whether the family document is closed | both |
| H1-D12.15 | Delegate closes an eligible document mid-run | Record (expect a throw; otherwise an unconfirmed error) | both |
| H1-D12.16 | A transaction with a warning inside the kernel group | Record whether a modal failure dialog appears (`IsFailureHandlingForcedModal` default) | both |
| H1-D12.17 | A linked model present at start; a link reloaded by the delegate | Skipped at start; record behaviour and `openedDocs` entries for links (finding 1.5b F9) | both |
| H1-D12.18 | Two consecutive runs | No doubled counts; no `DocumentChanged` capture after a run finishes (handlers really unsubscribed) | both |
| H1-D12.19 | Meaning of `Document.IsReadOnly` in normal and edit modes | Record (finding 1.5b F10, UNVERIFIED) | both |
| H1-D12.20 | `foreach (Document d in app.Documents)` on the non-generic `DocumentSet` | Works | both |
| H1-D12.21 | Workshared local: an element modified with the gate closed | After rollback, record whether it is still borrowed (finding 1.5b F4d) | both |
| H1-D12.22 | Delegate pumps a modal (pyRevit `forms.alert`) | The ribbon is inert; no rail is reverted spuriously | both |
| H1-D12.23 | **E1 probe**, disposable model: from a run with the gate closed, `PostCommand` the RvtDevHarness "Open Gate" button id | The gate MUST stay closed after the run; if it opens, E1 is confirmed (decision 8.1). After the H1.5-1 fix the refused posted command shows no dialog (`Cancelled`, empty `message`); the reason is only in the `SECURITY: refused human-only command 'OpenTransactionGate': <reason>; gate and guard unchanged.` line | both |
| H1-D12.24 | Delegate calls `OpenTransactionGateCommand().Execute(None,"",None)` inside the run | Reverted, `rail-tamper:` error, rolled back Expected changes after WP-1.10b: refused by rule 1 (no command data), `Cancelled` with an empty message (H1.5-1 fix), SECURITY 'refused human-only command' line, no rail-tamper; re-verified at H1.5. | both  |
| H1-D12.25 | A stale delegate after a pyRevit Reload | `py-host-unavailable` | both |
| H1-D12.26 | A non-object response (`[]`, `"x"`, `{"a":1e999}`) | The "not a JSON object" error, rolled back | both |
| H1-D12.27 | Gate opened by the human, the run keeps | The PreviewStaleness pending change is marked stale (residual 7) | both, **G** |

### 9.5 App-event relay (WP-1.6a, 1.6b)

| ID | Do | Expected | Source | Flags |
|---|---|---|---|---|
| H1-E1 | Start Revit (with a last-core record for autoload) and read `shim.log` | `AppEventRevitSource attached: opened=True closing=True changed=True idling=True.`; any False is a defect; no "SubscribeAppEvents ignored" line | 1.6b (a), 1.6a H1-a | both |
| H1-E2 | Open and close a document; close Revit with a document open | No relay error lines; no exception and no `AppEventRevitSource:` error line when closing with a document open; `AppEventRevitSource detached.` at shutdown | 1.6b (b) | both |
| H1-E3 | `rvtharness reload-core` twice | Each OK; `alcLeaks` is the count of unloaded CORE contexts still alive (since WP-1.15; 0 expected when no document event arrived while a core was current, see §7.3 H1-E3) (R25: `coreAlcLeaks` equals the summary's `alcLeaks`); the new core's `core started` lines; no `SubscribeAppEvents ignored`, no `app-event subscription failed`, no "kernel already holds 8" line | 1.6a H1-b, 1.6b (c) | both |
| H1-E4 | Leave Revit idle for 1 minute; open, edit, close a document | No "app-event sink threw", no "app-event sink took", no SECURITY line; the gate stays closed (`status`) | 1.6a H1-c | both |
| H1-E5 | Open the gate, perform an edit, close the gate | Gate state follows the human's clicks exactly (no revert by the relay); no SECURITY line | 1.6a H1-d | both, **G** |
| H1-E6 | Preview staleness, the save/sync guard, `run`/`query`/`eval`/`preview` | Unchanged; no idle slowdown in normal use | 1.6b (d) | both |
| H1-E7 | Close Revit | Clean exit; no log error after "core stopped and unloaded at shutdown" | 1.6a H1-e | both |
| H1-E8 | (opt) A throwaway core spiking `Environment.CurrentManagedThreadId` in its sink | Confirms UI-thread delivery for all four events (UNVERIFIED, spec 10) | 1.6b (f) | opt, both |
| H1-E9 | (opt) A throwaway core whose sink opens the gate in `OnDocumentChanged` | Gate re-closed, SECURITY lines, sink revoked; mark not-run if skipped | 1.6b (e) | opt, both |
| H1-E10 | (opt) Reload a core whose `Start` subscribes and then throws | The previous core keeps serving; "the new core threw from Start" logged; no deliveries reach the rejected core | 1.6a H1-f | opt, both |

### 9.6 Logging and run scope (WP-1.7)

The CLI does not send `runId` yet (decision 8.9); the 1.7 audit assumes a client that sends it. For rows H1-F1 to
H1-F6 the human sends a hand-built request carrying `"runId"` (with the token) or uses a CLI build that sends one.

| ID | Do | Expected | Source | Flags |
|---|---|---|---|---|
| H1-F1 | A request with a `runId`; then `Select-String -Path "$env:LOCALAPPDATA\RvtDevHarness\logs\shim.clef" -Pattern 'HarnessRun'` | `HarnessRun` appears on the `PipeServer response:`/`HttpServer response:` line, on core lines written during `HandleRequest`, and on a line written on the UI thread inside the work item (for example a `CommandInvoker` or `RailSnapshot` line) | 1.7 H1 1 | both |
| H1-F2 | Read `shim.log` for the same request | `[run=<id>]` on the same lines; `RunId` stays the 8-hex session id on every line | 1.7 H1 2 | both |
| H1-F3 | After the run, click Open Gate, Close Gate or Accept on the ribbon | Those lines carry no `HarnessRun` and no `[run=` (no UI-thread leak) | 1.7 H1 3 | both, **G** |
| H1-F4 | An unauthenticated pipe request and a wrong-token HTTP request, each carrying a `runId` | No tagged line | 1.7 H1 4 | both |
| H1-F5 | Two runs back to back with different runIds | No line from run 2 carries run 1's id | 1.7 H1 5 | both |
| H1-F6 | `reload-core` with a runId | The Start/Stop lines of the new core are tagged (expected) | 1.7 H1 6 | both |

### 9.7 Closing checks

| ID | Do | Expected | Source | Flags |
|---|---|---|---|---|
| H1-G1 | `Select-String -Path "$env:LOCALAPPDATA\RvtDevHarness\logs\*" -Pattern '[0-9a-f]{64}'` (human; excluding `argsHash` in the MCP audit ledger) | No token anywhere | 1.2b (a), 1.3c-i (a), 1.3c-ii 8, 1.9c H1 5 | both |
| H1-G2 | Close Revit; list `sessions\` | The `<pid>.token` file is gone after Revit exits | 1.2a H1 | both |
| H1-G3 | `rvtharness skill show` | Exit 0 and the frontmatter parses (SKILL.md was edited for this phase) | H0.6 row 3 above | |
| H1-G4 | Restore the stashed add-in manifests | Confirmed to the human | skill "Add-in manifest stash" | |

### 9.8 Results (to be filled in by the human)

| Row id | Revit 2024 result | Revit 2025 result | Date |
|---|---|---|---|
| H1-A1 | PASS. One ACE, current user `(F)`, not inherited | PASS. One ACE, current user FullControl, not inherited | 2026-11-10 |
| H1-A2 | PASS. 401 ×2, `unauthorized` | PASS. 401 ×2, `unauthorized` | 2026-11-10 |
| H1-A3 | PASS. 403 | PASS. 403 | 2026-11-10 |
| H1-A4 | PASS. 400 | PASS. 400 | 2026-11-10 |
| H1-A5 | PASS. 415 | PASS. 415 | 2026-11-10 |
| H1-A6 | PASS. Without token `{"ok":true,"v":2}`; with token the full body; token absent | PASS. Without token `{"ok":true,"v":2}`; with token the body does not contain the token | 2026-11-10 |
| H1-A7 | PASS. No status line (curl exit 56); 1 error entry `HttpServer request handling failed` | PASS. No status line (curl exit 56); 1 error entry `HttpServer request handling failed` | 2026-11-10 |
| H1-A8 | PASS. Query 10×20 and run 10×20 with the file renamed; status exit 0 with the minimal-unauthenticated-reply text; token restored | | 2026-11-10 |
| H1-A9 | PASS. status/query/preview/preview --clear/reload-core exit 0 with the gate closed; run/eval exit 0 with the gate open; run/eval exit 8 with it closed | PASS (subset). query exit 0, eval exit 8 and reload-core exit 0 with the gate closed; eval exit 0 and run exit 0 with the gate open; preview exit 0 | 2026-11-10 |
| H1-A10 | PASS. Owner is the current user; `AreAccessRulesProtected` True; exactly 1 ACE, Allow current user FullControl, not inherited | DEVIATION (minor), finding H1F-A10-1. Owner is the current user; `AreAccessRulesProtected` False; exactly 1 ACE, Allow current user FullControl, not inherited. By design: net8 uses `PipeOptions.CurrentUserOnly` with a null security and the runtime builds the DACL (`PipeServer.cs:81-106`); the protection flag is immaterial for a named pipe, which has nothing to inherit from. The expected text in §9 is corrected | 2026-11-15/16 |
| H1-A11 | | | |
| H1-A12 | PASS (human-confirmed). CLI exit 3 `Could not connect to pipe 'rvtharness.64000': Access to the path is denied.`; the elevated squatter printed `Connections: 0. Total bytes received: 0` | Not run (A12 ran once, on Revit 2024) | 2026-11-15/16 |
| H1-A13 | PASS. Exit 0/0; proxy listener Pending False | | 2026-11-10 |
| H1-A14 | PASS. `8, False` ×50 | | 2026-11-10 |
| H1-A15 | PASS. Count 0 | | 2026-11-10 |
| H1-A16 | PASS. Token absent from status and `--json` | PASS. Token absent from status and `--json` | 2026-11-10 |
| H1-A17 | | | |
| H1-A18 | PASS. Result with 5 keys | | 2026-11-10 |
| H1-A19 | PASS. 404 ×5 with the token, 401 ×5 without | PASS. 404 ×3 with the token, 401 ×5 without | 2026-11-10 |
| H1-A20 | PASS. `core.Bad` and `core.reload` each answered `type:"error"`, message exactly `unknown op` | PASS. `core.Bad` and `core.reload` each answered `type:"error"`, message exactly `unknown op` | 2026-11-15/16 |
| H1-A21 | PASS. `HttpServer rejected GET /run?<query>: 401`; 0 occurrences of the query text | PASS. `HttpServer rejected GET /run?<query>: 401`; 0 occurrences of the query text | 2026-11-10 |
| H1-A22 | | | |
| H1-A23 | PASS. curl `/a%C3%A9` answered 401 and the raw-byte TCP request answered `HTTP/1.1 401 Unauthorized`; log `HttpServer rejected GET : 401` for both | PASS. curl `/a%C3%A9` answered 401 and the raw-byte TCP request answered `HTTP/1.1 401 Unauthorized`; log `HttpServer rejected GET : 401` for both | 2026-11-15/16 |
| H1-A24 | PASS. `MCP server started on 127.0.0.1:51200` | PASS. `MCP server started on 127.0.0.1:51200` | 2026-11-10 |
| H1-B1 | PASS. `MCP server started on 127.0.0.1:51200` | PASS. `MCP server started on 127.0.0.1:51200` | 2026-11-10 |
| H1-B2 | PASS. 401 with `WWW-Authenticate: Bearer` | PASS. 401 with `WWW-Authenticate: Bearer` | 2026-11-10 |
| H1-B3 | PASS. `HTTP/1.1 200 OK` on `initialize` with the Bearer | | 2026-11-10 |
| H1-B4 | PASS. 200 `{"ok":true}` | PASS. `/healthz` 200 `{"ok":true}` | 2026-11-10 |
| H1-B5 | PASS. `serve --port 51200 --pid <pid> --repo …`; no 64-hex string on the command line | PASS. `serve --port 51200 --pid <pid> --repo …`; no 64-hex string on the command line | 2026-11-10 |
| H1-B6 | PASS (Claude Code). 11 tools; `harness_status` exit 0; `revit_query` exit 0. Claude Desktop half not run | | 2026-11-10 |
| H1-B7 | PASS. After the Revit restart and MCP Server ON, `harness_status` exit 0 for the new pid with no client reconnect | PASS. After the Revit restart and MCP Server ON, `harness_status` exit 0 for the new pid with no client reconnect | 2026-11-10 |
| H1-B8 | PASS. While renamed both tool calls failed with "no usable session token for Revit pid N: token file … not found" (the bridge message, not exit 10); after restore `harness_status` exit 0 and `revit_query` exit 0; no token in the results | | 2026-11-10 |
| H1-B9 | | | |
| H1-B10 | PASS. `len=0`; build exit 0 | | 2026-11-10 |
| H1-C1 | PASS. Accept from the options bar: walls 0→1, permit issued and consumed, `Change accepted: +1 ~0 -0`, no SECURITY line | PASS. Accept from the options bar: walls 0→1, permit issued and consumed, `Change accepted: +1 ~0 -0`, no SECURITY line | 2026-11-10 |
| H1-C2 | PASS. reload-core ×2 exit 0, `alcLeaks` 0 | | 2026-11-10 |
| H1-C3 | PASS. Exit 1, `Error [load-failed]: ... Refused to load ...`; 1 SECURITY refused line | PASS. Exit 1, `Error [load-failed]: ... Refused to load ...`; 1 SECURITY refused line | 2026-11-15/16 |
| H1-C4 | PASS. Gate closed during Accept; replay ran on the one-shot permit | PASS. Gate closed during Accept; replay ran on the one-shot permit | 2026-11-10 |
| H1-C5 | Not applicable (R25 row) | RECORD. `Assembly.Load("RvtDevHarness.Shim")` from the impl returned `...\RvtDevHarness\shim\2025\RvtDevHarness.Shim.dll`, context Default, live=True: the REAL loaded kernel, not the sibling copy | 2026-11-15/16 |
| H1-C6 | PASS. 0 namecheck files mid-session and after shutdown | | 2026-11-10 |
| H1-C7 | PASS. Gate closed: exit 1, 2 SECURITY lines, gate CLOSED after. Gate open: exit 1, 1 SECURITY line, gate OPEN after (the gate was not changed) | PASS. Gate closed: exit 1, 2 SECURITY lines, gate CLOSED after. Gate open: exit 1, 1 SECURITY line, gate OPEN after (open-epoch 3 -> 4 reported, gate state as before) | 2026-11-15/16 |
| H1-C8 | PASS. `preview` exit 1; no pending change `h1-c8` in `status`; gate CLOSED | PASS. `preview` exit 1; no pending change `h1-c8` in `status`; gate CLOSED | 2026-11-15/16 |
| H1-C9 | | | |
| H1-C10 | PASS. Reject: `Change rejected: 'h1 reject' was discarded. Nothing was applied.` | PASS. Reject: `Change rejected: 'h1 r25 reject' was discarded. Nothing was applied.` | 2026-11-10 |
| H1-C11 | PASS. `SaveSyncGuard attached (active=True)`, `DISARMED by the ribbon`, `re-armed`; at shutdown `SaveSyncGuard detached.` | PASS. `SaveSyncGuard attached (active=True)`, `DISARMED by the ribbon`, `re-armed`; at shutdown `SaveSyncGuard detached.` | 2026-11-10 |
| H1-C12 | | | |
| H1-C13 | | | |
| H1-C14 | | | |
| H1-C15 | | | |
| H1-C16 | | | |
| H1-C17 | | | |
| H1-C18 | PASS. The probe impl ran (exit 0). Ctrl+S on the unsaved model "Project1" became SaveAs; the log has `SaveSyncGuard blocked SaveAs of 'Project1'`: the guard blocked it | PASS. The probe impl ran (exit 0). Ctrl+S on the unsaved model "Project1" became SaveAs; the log has `SaveSyncGuard blocked SaveAs of 'Project1'`: the guard blocked it | 2026-11-15/16 |
| H1-C19 | | | |
| H1-C20 | | | |
| H1-C21 | | | |
| H1-C22 | PASS. Re-run `-> Succeeded` ×2, no SECURITY line. Fallback ribbon Accept not exercised (the options bar was attached) | PASS. Re-run with the gate closed refused ×2 (`[gate-closed]`, Revit's own command-failed dialog shown); with the gate open `-> Succeeded`. No SECURITY line. Fallback ribbon Accept not exercised | 2026-11-10 |
| H1-D1 | PASS. One `Python bridge live` line per session; no `NOT marked live` | PASS. One `Python bridge live` line per session | 2026-11-10 |
| H1-D2 | | | |
| H1-D3 | | | |
| H1-D4 | | | |
| H1-D5 | | | |
| H1-D6 | PASS. No `Failed to stop the Python bridge` at shutdown; one `Python bridge live` line after reopen | PASS. No `Failed to stop the Python bridge` at shutdown; one `Python bridge live` line after reopen | 2026-11-10 |
| H1-D7 | PASS. Status output has no Python field | PASS. Status output has no Python field | 2026-11-10 |
| H1-D8 | | | |
| H1-D9 | | | |
| H1-D10 | PASS. `busy`, message `InvokePython must not be called on the Revit UI thread`, 0 ms (work item on thread 1) | PASS. `busy`, message `InvokePython must not be called on the Revit UI thread`, 0 ms (work item on thread 1) | 2026-11-15/16 |
| H1-D12.1 to D12.27 (one line each; D12.23 is the E1 probe) | | | |
| H1-D13 | PASS. `busy`, same message as H1-D10, from `Idling` on thread 1 outside any work item, 0 ms, no freeze; the real core was restored afterwards | PASS. `busy`, same message as H1-D10, from `Idling` on thread 1 outside any work item, 0 ms, no freeze; the real core was restored afterwards | 2026-11-15/16 |
| H1-D14 | PASS. `py-host-unavailable`, `no Python host is registered` (not `busy`), from the transport thread (61), 1 ms | PASS. `py-host-unavailable`, `no Python host is registered` (not `busy`), from the transport thread (29), 1 ms | 2026-11-15/16 |
| H1-D15 | | | |
| H1-D16 | | | |
| H1-D17 | | | |
| H1-E1 | PASS. `attached: opened=True closing=True changed=True idling=True`; session 2 autoloaded the last core from `last-core.json` (sha256 verified) | PASS. `attached: opened=True closing=True changed=True idling=True`; session 2 autoloaded the last core from `last-core.json` (sha256 verified) | 2026-11-10 |
| H1-E2 | PASS. `AppEventRevitSource detached.`; no relay errors | PASS. `AppEventRevitSource detached.`; no relay errors | 2026-11-10 |
| H1-E3 | PASS. reload-core ×2, `core started` ×2, `alcLeaks` 0 | DEVIATION. reload-core exit 0 every time and `core started` each time, no relay subscription errors, but `alcLeaks` 1 (expected 0), steady over 6 reloads in session 1 and 3 in session 2, not growing. In each session the only core context reported still alive is the one loaded at startup; each swap logs the `CoreHost: 1 unloaded load context(s) still alive` error. Not root-caused (note 2026-11-16: that count and message were all-context at the time; since WP-1.15/1.15b the count and the `CoreHost: N unloaded CORE load context(s) still alive ...` text are core-only, see §7.3 H1-E3) | 2026-11-10 |
| H1-E4 | PASS. No `app-event sink threw` / `took` lines after open, edit, close and idle; gate closed | PASS. No `app-event sink threw` / `took` lines after a family document open, edit, close and idle; gate closed | 2026-11-10 |
| H1-E5 | PASS. Gate followed the ribbon clicks; no SECURITY line | PASS. Gate followed the ribbon clicks; no SECURITY line | 2026-11-10 |
| H1-E6 | PASS. Pending change went `stale` twice on outside model changes (default 3D view creation, a Move) | | 2026-11-10 |
| H1-E7 | PASS. No error after `core stopped and unloaded at shutdown` | PASS. No error after `core stopped and unloaded at shutdown` | 2026-11-10 |
| H1-E8 | | | |
| H1-E9 | | | |
| H1-E10 | | | |
| H1-F1 | PASS. `HarnessRun` on the pipe response line (1), the HTTP response line (1) and the UI-thread `query sandbox:` lines (2). Note: the core writes no log line on a successful `HandleRequest` (`CoreRouter.cs:128` logs failures only); the tagged `PipeServer`/`HttpServer` response line covers the transport thread | PASS. `HarnessRun` on the pipe response line (1), the HTTP response line (1) and the UI-thread `query sandbox:` lines (2). Note: the core writes no log line on a successful `HandleRequest` (`CoreRouter.cs:128` logs failures only); the tagged `PipeServer`/`HttpServer` response line covers the transport thread | 2026-11-15/16 |
| H1-F2 | PASS. Tagged: pipe response 1, HTTP response 1, UI `query sandbox:` 2; 0 untagged `h1-f1-` lines; every session id is 8-hex | PASS. Tagged: pipe response 1, HTTP response 1, UI `query sandbox:` 2; 0 untagged `h1-f1-` lines; every session id is 8-hex | 2026-11-15/16 |
| H1-F3 | PASS. 14 log lines scanned (gate 4, accept 5): 0 carry `[run=`, 0 `HarnessRun` in the clef | PASS. 14 log lines scanned (gate 4, accept 5): 0 carry `[run=`, 0 `HarnessRun` in the clef | 2026-11-15/16 |
| H1-F4 | PASS. Unauthenticated pipe request answered `unauthorized`, wrong-token HTTP answered 401; 0 tagged lines | PASS. Unauthenticated pipe request answered `unauthorized`, wrong-token HTTP answered 401; 0 tagged lines | 2026-11-15/16 |
| H1-F5 | PASS. Run 1 and run 2 each 3 events; no event carries the other run's id | PASS. Run 1 and run 2 each 3 events; no event carries the other run's id | 2026-11-15/16 |
| H1-F6 | PASS. Tagged `core started` 1 and `core stopped.` 1 on the `reload-core` with a runId | PASS. Tagged `core started` 1 and `core stopped.` 1 on the `reload-core` with a runId | 2026-11-15/16 |
| H1-G1 | PASS (both sessions). Token occurrences 0 in the logs and 0 in the MCP ledger | PASS (session 1). Token occurrences 0 in the logs | 2026-11-10 |
| H1-G2 | PASS. Token file removed at shutdown; sessions folder empty | | 2026-11-10 |
| H1-G3 | | | |
| H1-G4 | | | |

Revit 2024 results recorded 2026-11-10 from two sessions (pid 50388, then pid 40484 after a restart), shim 0.2.0, shim hash c4262a3d…, gate/guard rows on a disposable model. Rows left empty were not run in this pass (fixture rows, the elevation matrix, H1-A22, H1-B9, the Claude Desktop half of H1-B6, Group F, pyRevit rows). Revit 2025 results recorded 2026-11-10 from two sessions (pid 39900, then pid 34064 after a restart), shim 0.2.0, shim hash 2b56213f…; rows with an empty 2025 cell were not run on 2025. Across both sessions the shim log held no SECURITY event and no warning; the only error entries were the known `LoaderNet48: could not delete temp folder` line on each net48 hot-load and the one expected entry from H1-A7. On Revit 2025 the log also held the `CoreHost: 1 unloaded load context(s) still alive after the core swap` error on every `reload-core` (see H1-E3) and two expected `gate-closed` errors from Re-run clicks made with the gate closed (see H1-C22). On Revit 2025 the sample `run` and Re-run loaded the sample add-in's `Debug R24` net48 build, because the repo's `hotreload.json` names that configuration.

Close-out sessions 2026-11-15/16 (rows dated `2026-11-15/16`): Revit 2024 pid 34720 and Revit 2025 pid 31736, branch `feat/kernel-v3` at `cc24ac0`. `src\` is unchanged since `4bc9c32`, so the shim installed for the 2026-11-10 run was reused and no reinstall was needed. Scope was agreed with the human on 2026-11-15: the minimum pass (A12, D10, D13, D14) plus the security and rail fixture rows A10, A20, A23, C3, C5 (R25), C7, C8, C18 and F1-F6, on both versions except A12, which ran once on Revit 2024. Deferred rows are listed in §11. The runner is `scripts\h1\Invoke-H1Closeout.ps1` (snippet `tests\h1-fixtures\snippets\f3-benign-preview.cs`); raw results are in `.claude\worklog\h1\closeout-2024.ndjson` and `closeout-2025.ndjson`. Where a row appears more than once in those files the last occurrence counts.

**2026-11-16 deferred-session (branch `feat/kernel-hardening-1.5`).** Revit 2024 pid 41392 and Revit 2025 pid 40620. Rows D12.23 and the P14 probes (checklists `.claude\worklog\h1-session-2026-11-16-checklist.md` and `...-e3.md`; raw outputs saved as JSON from the CLI, `p14-{1-doc-created-events,5-close-created-doc,6-event-doc-identity}-r{24,25}.json`; the R25 P14-6 output was printed rather than saved and matches R24 apart from paths and hashes). Results:

| Row | Revit 2024 / Revit 2025 result | Decision or finding |
|---|---|---|
| H1-D12.23 / P14-2 (E1 probe) | CONFIRMED on both. Gate closed before; `PostCommand` of the Open Gate id returned `posted: true`; the gate was OPEN afterwards, no SECURITY line (detail in §8.1). R25 numericId 6445, R24 6456 | New finding `H1F-D12.23-1`; binding fix in WP-1.10 |
| P14-3 | Same on both. The posted command runs as an idle-time task about 37-90 ms after the request returns, after the run's rail bracket has closed. No mouse movement was needed | Explains why `RailSnapshot` does not see it |
| P14-4 | Not observable through D12.23: `OpenTransactionGateCommand.Execute` never reads `commandData` | A `commandData`-null refusal cannot be verified with this probe |
| P14-6 (Document identity) | Identical on both. Every `Document` handed out is a distinct wrapper: `ReferenceEquals` was false for every pair (held doc vs `ActiveUIDocument.Document`, `DocumentChanged` `e.GetDocument()`, `DocumentCreated` `e.Document`, `DocumentClosing` `e.Document`). `Equals` (both directions), `GetHashCode`, Title, PathName and CreationGUID were equal for every pair, for a saved model and an untitled one. `DocumentChanged` fired for the inner commit and for the group rollback | WP-1.12 compares by `Equals`/`GetHashCode` (for example a `HashSet<Document>` with the default comparer), never by reference |
| P14-1 (creation events) | Identical on both. `NewProjectDocument(template)`, `NewProjectDocument(UnitSystem.Imperial)`, `NewProjectTemplateDocument`, `NewFamilyDocument(Metric Generic Model.rft)` and `EditFamily` each raised exactly one `DocumentCreated`, status Succeeded; none raised `DocumentOpened`. `EditFamily`'s event had an empty Title and `isFamilyDocument` was True. `eventsOutsideAnyCall` was empty. No created document became active | WP-1.11b keys its "created by the run" set on `DocumentCreated` alone, matched with `Equals` |
| P14-5 (close created doc) | Identical on both. `Close(false)` returned true on an untitled unmodified document (A1) and on an untitled modified one (A2); A2 discarded its unsaved work silently, with no dialog. `DocumentClosing` and `DocumentClosed` fired, status Succeeded; the document was invalid afterwards and absent from `Application.Documents`. Variant B (active document) was skipped as unreachable: `OpenAndActivateDocument` needs a path | WP-1.11b never relies on closing the active document; an active created document is reported as left open |
| H1-E3 (E3-X1, E3-X2, R25) | E3-X1: relay exonerated, V2 pinned with no app-event subscription. E3-X2: snippet contexts still alive after GC, no correlation with document changes. E3-X3 deferred | Detail in §7.3 (experiments E3-X1 and E3-X2) |

The other deferred rows in §11(a) were not run in this session and stay open.

Tooling fixes made during the close-out sessions (test tooling only, not harness defects; they caused the earlier FAIL lines in the result files):

1. `scripts\h1\Set-H1Session.ps1`: `-RevitPid` was ignored (a variable case clash). Fixed.
2. `scripts\h1\Set-H1Session.ps1`: `Find-Log -Clef` never read `shim.clef` (the switch shadowed the path variable). Fixed. This caused the first F1 and F5 FAILs.
3. `tests\h1-fixtures\scripts\Send-H1PipeRequest.ps1`: `-RealCore` threw on the core entry's missing `fullClassName`. Fixed. This caused the first F6 FAIL.
4. New runner `scripts\h1\Invoke-H1Closeout.ps1` with the snippet `tests\h1-fixtures\snippets\f3-benign-preview.cs`.

**H1.5 (2026-11-16, Revit 2024 + 2025).** Branch `feat/kernel-hardening-1.5`. Revit 2025 pid 45332 (restarted once for E3-X3, pid 46064) and Revit 2024 pid 16316. Shim stamps: 2024 `639304862618151010-59e60f60`, 2025 `639304862639619684-1093aaf3`. Status at the start of both: gate CLOSED, guard ON, no pending change, real core. The filled checklist is `.claude\worklog\h1.5-session.md`. Results:

| Row | Result (R25 / R24) | Decision or finding |
|---|---|---|
| Row 1 / D12.23 (PostCommand of Open Gate from a query) | PASS on both. Lookup ok, `posted`; refused ("within 3000 ms of harness activity", R25 23:02:35, R24 23:03:26); gate stayed CLOSED | E1 closed live (WP-1.10). The refusal raised a modal dialog: H1.5-1 |
| D12.24 / D12.12 re-runs (section 1a) | PASS on both. `open-gate-command` gave Cancelled `Open Gate refused: no command data`, SECURITY line, gate CLOSED; `lift-guard` gave Cancelled `Allow Save/Sync refused: no command data`, guard ON | none |
| L2 positive control | PASS on both (human Open Gate allowed, R25 23:11:15, R24 23:11:19) | none |
| L3 immediate click | PASS on both. R25: 29-query loop, 2 refusals (23:12:24, 23:12:29), opened 23:13:22 after the loop. R24: 35-query loop, refusals 23:13:48, 23:14:02, 23:14:15, Close Gate allowed during the loop (23:14:00), opened after | none |
| L4 post Allow Save/Sync | PASS on both. Refused `AllowSaveAndSync` (R25 23:15:18, R24 23:15:44), guard stayed ON; a modal dialog appeared | H1.5-1 |
| L4a post Accept | Not exercised: the post was silently dropped (see L4a below) | L4a observation |
| L5 options bar Accept | PASS on both. Permit issued and consumed, +0 ~7 -0; undone by the human | none |
| L6 no input-API warning | PASS on both, 0 matches | Closes 1.10a N7 for the net48 and net8 paths |
| R25 extra (Re-run, then Open Gate) | PASS (Re-run half; the Accept half is covered by L5). Re-run last HelloCommand 23:24:08 succeeded, Close 23:24:11, Open Gate by the ribbon 23:24:19, no SECURITY line | none |
| 1.11b (a), (c), home screen, "was open before it" | PASS on both. (a) R24 Project1 closed `kept:false`, R25 Project2 closed. (c) R24 `Section Tail - Filled Horizontal.rfa`, R25 `Angled Step.rfa`, closed. Home screen (R25): Project3 closed, delta `[]`. No false "was open before it" line (0 / 0) | none |
| 1.12 S1 to S8 | PASS on both except as noted. S1: save `threw: Exception: Saving failed.`, no file, guard line `blocked SaveAs of ...: a Python run is in flight`, document closed. S2: not written but no guard line (H1F-S2-m). S3: kept document, human Ctrl+S wrote the file, no blocked line. S4: guard re-armed, human save refused, no file, log `SaveSyncGuard blocked SaveAs of '<title>'` with no suffix. S5 n/a, S7 not run. S6: `Saving failed.`, mtime equal, opened document closed, guard line `blocked Save of h1-s6`. S8: no harness dialog, gate and guard only as the human set them | H1F-S2-m (note), O-S4 (reporting) |
| 1.15 rows | R25: `reload-core` #1 exit 0 `alcLeaks 1`, #2 exit 0 `alcLeaks 1`; new CORE message text exact; no "stale code risk"; `status` `coreAlcLeaks` equals the summary (1 = 1). R24: 0 / 0, status 0 = 0 | Closes 1.15c N1 live (status and summary agree) |
| E3-X3 (R25, only the harness as user add-in) | Startup core current at a document event is still pinned: `alcLeaks` 1 after opening the model (stays 1 across reloads), 2 after Ctrl+N | Reading below; H1-E3 stays open |
| 1.14 b1 / D10, b2 / D13, b4 | PASS on both. b1: `busy` `InvokePython must not be called on the Revit UI thread`, 0 ms (R25 226 ms wall, R24 200 ms wall), next request OK. b2: OnIdle thread 1, `busy` same message, 0 ms, no freeze, `startThreadId` 1 equals the idle thread 1 (closes 1.14 N6). b4: query over HTTP exit 0; `run hello` over the pipe exit 0 on R25, exit 8 `gate-closed` on R24 (the transport passed) | none |
| A12 (R24 only) | PASS. Client exit 3 `Could not connect to pipe rvtharness.64000: Access to the path is denied.`; squatter `Connections: 0. Total bytes received: 0.` | none |
| D14 | Not run on either (host already registered in the session) | stays open |

New findings and observations:

- **H1.5-1 (security-relevant, to fix in a follow-up WP).** A refused human-only command (Open Gate, Allow Save/Sync, Accept) sets `message`, and Revit shows it in a modal dialog when `Execute` returns Cancelled. Observed live on both Revits for the Open Gate and Allow Save/Sync refusals ("Open Gate refused: within 3000 ms of harness activity"). Shim code must have no dialogs: a modal blocks the UI thread and every request times out. Fix: leave `message` empty on refusal in `OpenTransactionGateCommand.cs`, `AllowSaveAndSyncCommand.cs` and `AcceptChangeCommand.cs`; the log line already carries the reason. This also supersedes the 1.10b N2 note that a refusal is silent in the UI. **Status: fixed in code, live re-check pending** (every shim ribbon command now returns Cancelled/Failed with an empty `message` and logs the withheld text; see §12.3 "H1.5 live findings").
- **L4a observation.** A `PostCommand` of the hidden fallback Accept ribbon button (options bar attached) is silently dropped by Revit: no dialog, no log line, the wall did not move and the change stayed pending. The Accept refusal guard was therefore not exercised live; it is covered by unit and source pins only.
- **H1F-S2-m (note, not a rail defect).** S2 (save of a pre-existing active document inside a Python run) is refused by Revit itself (`Operation is not permitted when there is any open transaction phase started by API client.`) before `DocumentSaving` fires, so there is no `SaveSyncGuard` line and the file is not written. Safe. The guard line is reachable only for documents the run opened or created (S1, S6). Same on both Revits.
- **O-S4 (reporting).** A kept document's title as reported by the run (`newTitle`, `createdDocs`) is `ProjectN`, while the UI title bar and the guard's log line show `Project(N+1)` (R25 8 to 9, R24 6 to 7; the human confirmed the R24 title bar `Project7`). Relevant to Phase 3 py result shaping: `createdDocs` titles may not match what the human sees.
- **Fixture fixes (H1F-fixture, test tooling only).** `D12Host` and `D12SaveRefusal` call `int(PythonBridge.GateEpoch)` because IronPython's json cannot serialise a .NET long (`3L`). Both also restore their module globals in `dispatch` from a default-argument snapshot (`_saved=dict(globals())`): pyRevit deletes a button script's globals after the click returns, which made every request fail with `py-host-unavailable: name 'json' is not defined` on both Revits. The fixtures extension was added to pyRevit with `pyrevit extensions paths add` (see `docs\h1-verification-fixtures.md` section 4).
- **E3-X3 reading.** With only the harness as a user add-in on R25 (pyRevit and SystemBrowserPlus stashed), the core current during a document event is still pinned. The holder is therefore Revit itself, a machine-wide add-in (OrkestraRVT and OrOkPyAddin are machine-wide on 2024 only; the 2025 machine-wide list was not captured), or the harness itself; it is not a third-party user add-in. H1-E3 stays open (see §7.3 and §12.3).


## 10. Whole-branch verification (2026-11-10)

A fresh-context verifier checked commit `1975efc` in a clean `git archive` copy: CONFIRMED, no blockers, no majors.

- Builds, 0 warnings and 0 errors each: Shim R24/R25, Core R24/R25, Cli, Mcp, Tests.Revit R24/R25.
- Unit suite, run twice with identical per-test outcomes: 2452 total, 0 failed, 1 skipped
  (`Resolve_LinkedTokenFile_IsRefused`, no symlink privilege on this machine).
- Rail review of `main..1975efc`: no protocol path opens the gate, issues a replay permit or lifts the guard; the
  shim has no new PackageReference, InternalsVisibleTo or dialog; the listener binds loopback only; the token is
  not logged or returned; `ExitCodes` only gained 10 and 11.

Open items it raised (not yet addressed):

| Id | Severity | Finding | When |
|---|---|---|---|
| V1 | minor | The pipe does work before authenticating (`PipeServer.cs:274-296`): it logs the token-stripped request line at Debug, answers a version mismatch with the client's own id, and answers a parse failure with the exception message. Same-user only; reveals no token or session state. | follow-up |
| V2 | note | `Messages.cs:15` comment says "3 = Protocol v3" for `ContractVersion` 3; the wire protocol is v2. | follow-up (additive doc fix) |
| V3 | note | The MCP child's stderr is copied line by line into the shim log (`McpServerLauncher.cs:799-804`); any future child logging of headers or environment would land there. | accepted residual |

Not verified by it: everything that needs live Revit (section 9), and the Python path end to end (no core code
calls `InvokePython` yet).

### 2026-11-15, HEAD cc24ac0

Definition-of-done checks re-run on the close-out HEAD (`src\` unchanged since `4bc9c32`):

- Shim, Core and Tests.Revit build clean on Debug R24 and Debug R25 (0 errors, 0 warnings).
- Cli and Mcp build clean on Debug.
- `scripts\run-unit-tests.ps1`: Passed 2451, Failed 0, Skipped 1 (`Resolve_LinkedTokenFile_IsRefused`), Total 2452.
- `templates\` has no buildable projects.

## 11. Phase 1 close-out carry-forwards

Recorded 2026-11-16 at the close of H1 (§9.8). Citations are lines of this file; ids not listed in §7 or §8 are cited to `.claude\worklog\execution-strategy.md`.

**(a) Deferred H1 rows.** Run in Phase 2 alongside the pyRevit work: H1-A11, A17, A22, B6 (Claude Desktop half), B9, C9, C12-C17, C19-C21, D1-D9, D11, D12.1-D12.27, D15-D17, E8-E10, G3.
Status 2026-11-16: H1-D12.23 (E1 probe, confirmed) and the P14 probes (P14-1 to P14-6) are DONE, see §9.8; all other rows listed here are still open.

**(b) Binding before Phase 3.**

| Item | Where |
|---|---|
| 1.5b F1, F2, F3, F4 (a-d) | §7.4, lines 248-251 |
| 1.5b F7, F8 (F2, F3, F7, F8 have no owning WP) | §7.4, line 252; decision 8.13, line 398 |
| 1.5c F2 (status field and doc sentence) | §7.4, line 255 |
| 1.5c F5 | §7.4, line 257; §8.2, line 367 |
| 1.5c N5 | §7.4, line 260 |
| 1.9b F5 | §7.4, line 263 |
| 1.9b F6 | §7.4, line 264 (also a Phase 2 item, see (c)) |
| 1.9b N2 | §7.4, line 266 |
| 1.9b R1 | §7.4, line 268 |
| 1.6b F1, the `Dispatch` half only (the `InvokePython` half closed 2026-11-15) | §7.5, line 287 |
| 1.7 F7 | §7.6, line 301 |
| §8.1 E1 (hot-loaded or Python code reaching the ribbon commands; the H1-D12.23 probe) | §8.1, line 344; 1.5b E1, line 247. Probe DONE 2026-11-16: E1 confirmed (`H1F-D12.23-1`); binding fix is WP-1.10 |
| P14 findings (2026-11-16, §9.8): Document identity by `Equals`/`GetHashCode` (WP-1.12); `DocumentCreated`-keyed created set and never close the active document (WP-1.11b) | §9.8, 2026-11-16 deferred-session block; WP-1.11b, WP-1.12 |
| §8.2 (`InvokePython` success envelope versus the Protocol doc comment) | §8.2, line 367 |
| Decision 8.13 | §8.3, line 398 |
| H1-E3, with the Phase 3 direction from the 2026-11-15/16 experiment (find what the app-event path keeps referencing after a core has received an event, and release it on swap) | §7.3, line 214 and the detail block below it |
| Fixture findings (a), (b), (c) (2026-11-10); (b) is linked to §8.1 E1 | §7.4, lines 273-275 |

**(b) status, 2026-11-16 (Phase 1.5, branch `feat/kernel-hardening-1.5`).** Items of the table above that are now closed in code, with the work package and commit. "Live pending" means the proof is a human row at H1.5 (`.claude\worklog\h1.5-session.md`).

| Item | Closed by | Commit | Note |
|---|---|---|---|
| §8.1 E1 (and fixture finding (b)) | WP-1.10a, 1.10b, 1.10c, 1.10d | `4535192`, `79d8518`, `b3c3e60`, `fe10691` | Live pending (L1-L6, L4a, D12.23 re-run). Source-pin residuals in §12.3 |
| 1.5b F1 (created documents); P14 finding "`DocumentCreated`-keyed created set, never close the active document" | WP-1.11b | `50c9405` | Live pending (rows (a), (c), home screen). Residuals N2, N5, N6, N7 in §12.3 |
| 1.5b F2, F3, F7, F8; decision 8.13 | WP-1.11a | `a2222d7` | |
| 1.9b F5, R1 (and N1 re-sanitise) | WP-1.13 | `ea3f1a1` | Fixture finding (a) is an accepted residual; U+061C and the wider Cf set is a Phase 2 decision |
| 1.6b F1, `Dispatch` half; §8.2 (Protocol doc comment) | WP-1.14 | `7947150` | Live pending (b1, b2, b4). The shutdown carry (1.14 F1) is open, §12.3 |
| H1-E3, count and message wording only | WP-1.15, 1.15b, 1.15c | `489149e`, `bbe963e`, `dc510e6` | The holder is NOT found. E3-X1 ruled out the core's app-event subscription; E3-X3 is pending at H1.5 |
| 1.5b F4 (a), (b), (d) | WP-1.16 (this sweep) | docs only | Recorded as accepted residuals, §12.3 |
| 1.5c N5, 1.9b N2, 1.9b F6, 1.7 F7 | WP-1.16 (this sweep) | docs only | Recorded as Phase 2/3 spec invariants, §12.2 |
| 1.5b F4 (c), in-call saves only; fixture finding (c) and the save half of (b); P14 finding "Document identity by `Equals`/`GetHashCode`" | WP-1.12 + amendment A1 | `888232c` | CLOSED for in-call saves only. Deferred work that outlives the window stays under F4(a) (N2, N10). Live pending (S1-S8). Residuals in §12.3 |

Still open from the table, not owned by Phase 1.5: 1.5b F6/F9-F11, 1.5c F2 (status field and doc sentence), the Phase 2/3 rules of §12.2, and the H1-E3 holder.

**(c) Phase 2 items.**

| Item | Where |
|---|---|
| 1.3c-ii F5 (exceptions after a successful connect are not scrubbed) | §7.2, line 180 |
| 1.9b F6 (Phase 2 `pyhost.register()` registers on the Revit UI thread only) | §7.4, line 264 |
| S13, S14 (no-Revit spikes) | `.claude\worklog\execution-strategy.md`: §1 item 4, §4 Phase 2 (S14), §4 Phase 3 pre-step (S13) and the no-Revit spike list in §5; not in this file |
| RS-06b (the four unverified pyRevit items) | `.claude\worklog\execution-strategy.md`: §1 (spike 14 note), §4 Phase 2, the §4 Phases 4-7 headless row and the §6 research-sheet table; not in this file |

## 12. Phase 1.5 outcome, spec invariants and residuals (WP-1.16 docs sweep, 2026-11-16)

Written from the audits in `.claude\worklog\audits\` (WP-1.10a-d, 1.11a, 1.11b, 1.13, 1.14, 1.15, 1.15b, 1.15c) and the commits on `feat/kernel-hardening-1.5`. WP-1.12 (per-run save refusal, `SaveSyncGuard`/`PySandbox`) was in audit when this was written; it was committed as `888232c` afterwards (row below, residuals in §12.3).

### 12.1 Work packages

| WP | Subject | Commit |
|---|---|---|
| 1.13 | Python host identity sanitiser (bidi, C1), same-identity wording | `ea3f1a1` |
| 1.11a | Merge case variants, Stack and txNames caps, finalize/answer seam | `a2222d7` |
| 1.14 | Dispatch refuses the Revit UI thread; Protocol doc comment | `7947150` |
| 1.15 | CoreHost leak count covers core contexts only | `489149e` |
| 1.10a | `HumanCommandContext` and the "harness activity ended" stamps | `4535192` |
| 1.10b | Open Gate, Allow Save/Sync and Accept refuse a run-posted invocation | `79d8518` |
| 1.15b | Count wording, consumer pins, pinned-core message | `bbe963e` |
| 1.15c | Status-consumer pins; E3-X1 clause narrowed | `dc510e6` |
| 1.10c, 1.10d | Source pins for the raise primitives and their callers (final pin round) | `b3c3e60`, `fe10691` |
| 1.11b | Created documents tracked, closed and reported | `50c9405` |
| 1.12 | Per-run save refusal (1.5b F4(c)), with amendment A1 | `888232c` |

### 12.2 Phase 2 and Phase 3 spec invariants (rules for code that does not exist yet)

These are not shim work. Every Phase 2/3 brief that touches the named area must restate the rule.

| Source | Phase | Invariant |
|---|---|---|
| 1.7 F7 | 3 | Run ids are attribution, not authentication: any token holder can tag lines with another run's id. `rvtharness watch <runId>` and the `HarnessRun` merge must validate `--run-id` against the same alphabet and cap as `Sanitize` (`[A-Za-z0-9._:-]`, 64 characters), or match against `Sanitize(runId)`, because longer or out-of-alphabet ids are stored transformed and a naive equality match misses them. Document that `HarnessRun` is not authenticated. |
| 1.5c N5 | 3 | `UnwrapPython` passes a `CoreResultResponse` with `Ok=false` or empty `Data` through as a result (`"ok":true,"data":null` for `Data=""`). `PySandbox` emits only `Ok=true` with a merged object today, so it cannot happen now. The Phase 3 `PyRouter` must pick the variant by `type` through `PipeResponse.Parse` and treat `ok:false` and `data:null` from `core.py` as errors. |
| 1.9b N2 | 2 | `Tests.Revit` link-compiles its own public `PythonBridge` (never live, refuses, silent because its `ShimLog` is not initialised). Phase 2 discovery must resolve the bridge from the assembly named `RvtDevHarness.Shim` and require `IsLive`, else try the next match, and log the failure on the Python side. A discovery by type name over `AppDomain.GetAssemblies()` can bind to the wrong copy and get `False` silently. |
| 1.9b F6 | 2 | `pyhost.register()` registers on the Revit UI thread only, so it cannot interleave with a UI-thread hot-loaded execution (restore-by-CAS can otherwise bring back an older registration that points into a torn-down engine). |
| 1.14 N3 | 3 | A sink or core must never retry `kernel.Dispatch` in a loop on the UI thread: the UI-thread refusal answers `busy`, and a retry loop on the UI thread is itself a freeze. |
| 1.14 F1 | 3 | A core's `Stop()` runs on the UI thread after `MarkStopped` has cleared `UiThreadId`, so the UI-thread refusal is off during shutdown. Until a kernel-owned UI-thread id that `MarkStopped` does not reset exists (candidate fix: `RequestDispatcher` captures its own id in its constructor), a Phase 3 core must not call `kernel.Dispatch` from `Stop()`. The comment at `ShimApp.cs:473-474` encourages the opposite and is wrong for a UI-thread caller. Fails open to a close-time hang of up to the Dispatch timeout, never to a rail bypass. |
| 1.6b N5 | 3 | Sinks never start transactions; edits go through `CommandInvoker`/`PySandbox` (existing rule, restated). |

### 12.3 Phase 1.5 residuals (accepted; no further code planned in this phase)

One line each, with the source audit id.

**Python run residuals (1.5b F4, restated by WP-1.16).** A Python run that started with the gate closed is not equivalent to `QuerySandbox`; all four are parity with C# query/eval, and Python makes them more convenient because it can `clr.AddReference("RvtDevHarness.Shim")`.

- 1.5b F4(a): deferred API work runs after `RestoreIfChanged`, outside every group, whatever the gate state: `UIApplication.Idling` handlers, `ExternalEvent.Create(..).Raise()` (Create is legal inside the run's API context), `UIApplication.PostCommand` (invoked when control returns from the current API context), `IUpdater`s, `DocumentChanged` handlers. §8.1 E1 was the worst instance; WP-1.10 closes the three human-only privilege-raising commands but not deferred work in general.
- 1.5b F4(b): documents the script creates survive a group rollback. Narrowed by WP-1.11b (they are tracked, closed when safe and reported in `createdDocs`); documents created outside the subscription window are not tracked (1.11b N7 below).
- 1.5b F4(d): worksharing side effects (element borrowing, workset checkout on a central model) are not undone by a group rollback. UNVERIFIED (H1-21).
- 1.5b F4(c): a document the script opens can be saved while the human has lifted the guard. CLOSED for in-call saves by WP-1.12 (`888232c`); a save from deferred work after the run ends stays under F4(a) (WP-1.12 audit N2, N10).

**WP-1.10a (`HumanCommandContext`)**
- 1.10a N2: after more than 24.9 days with no harness activity the tick age wraps negative and the window refuses until any harness request restamps; it self-heals. Optional fix: `GetTickCount64`. (The `age < 0 ||` term is redundant; mutant A-M05 is equivalent.)
- 1.10a N3: the test seams are mutable `internal` statics, reachable by reflection from hot-loaded code; same class as the `RailSnapshot` reflection residual, adds no capability. Optional: snapshot the seams.
- 1.10a N4: the two stamp fields can tear, but every writer runs on the UI thread. None needed.
- 1.10a N7: `Tests.Unit` is net8-only, so the net48 runtime path (P/Invoke, `Environment.TickCount`) is proven only by live row L6.

**WP-1.10b (refusing call sites)**
- 1.10b N1: a human click while a request is queued logs a SECURITY line (rule 2 fires before the friendly `IsBusy` refusal). False positive, no rail impact.
- 1.10b N2: a refused options-bar or ribbon Accept is visible only in the log. A click after the window still works. Better UI feedback is deferred.
- 1.10b N6: mutants X1 (`#if NEVER_DEFINED`) and X2 (an always-false `if`) survive, because source pins cannot see them.
- Idling-post gap: an impl-owned `Idling` handler that posts after the 3 s window while the user is active is caught only by the input rule (see §8.1).

**WP-1.10c and 1.10d (source pins; the final pin round on this surface)**
Whatever survives is recorded here instead of starting another round. The compensating control for every item is the same: each needs a deliberate edit to kernel source, any kernel change needs a human `install-shim` and restart, and the branch-end verifier and PR review read the shim diff.

| Id | Surviving case | Cheap backstop named by the audit (candidate follow-up) |
|---|---|---|
| 1.10d F1 | Verbatim identifiers (`@Open`) and Unicode escapes in the name pins (Z1, Z2, Z8) | `@?` before the names; pin `\\[uU][0-9A-Fa-f]{4}` == 0 outside literals, or a per-file map `{RailSnapshot.cs=1}` (today's only `\u` is a char literal at `RailSnapshot.cs:345`) |
| 1.10d F2 | The class-shape pin proves only how the file ends: a field initializer after `Execute` in `AcceptChangeCommand` (Z6) runs at construction and could resolve the pending change | Brace-balanced match from `Execute` to the namespace close |
| 1.10d F3 | A `partial` owner class can move an unqualified call into a new file (Z3) | Pin each owner `class` declaration to once and only in its owner file, or `partial` == 0 in the owner files |
| 1.10d N1 | The comment stripper misreads strings inside interpolation holes (Z4) and raw `"""` strings (Z5); the shim has neither form today | Raw `"""` == 0 and a nested-hole regex == 0 |
| 1.10d N3 | Z7: a statement before `Accept` in `PreviewDecisionEvent.cs` is not anchored; kernel-private, not postable | none |
| 1.10d Y11 | A `Resolve` inside the `Describe(origin)` helper, evaluated before the guard; the anchor pins the call site, not helper bodies | A semantic test |
| 1.10d Y15 | Reflection in shim code is invisible to source pins (same residual as 1.10b N6) | Human review |
| 1.10d Z9 | `Delegate.CreateDelegate` | none |

**Test-infrastructure residuals (source pins)**
- 1.15b N3: `RepoSource.Count` pins also match inside comments (mutant Mcomment-shadow survives). Backstop: strip comments before counting.
- 1.15c N1: line-count pins do not follow data flow (mutant Mreset-after-store: an extra `_alcLeaks = 0;` after the store survives; `status` would read 0 while `reload-core` reports 1; diagnostic only, caught live by H1.5 row 3). Backstop: pin `_alcLeaks\s*=` == 1.
- 1.15c N3: 12 pre-existing lines in `CoreHostLogic.cs` contain non-ASCII characters (none in `CorePinnedMessage`). Out of scope.

**WP-1.11b (created documents)**
- 1.11b N2: a throw between the host's return and the `CloseCreated` call skips the close (pre-existing shape, same as `CloseOpened`). Optional: close from the outer `finally`.
- 1.11b N5: forgery probes held, but a lookalike key such as `createdDocſ` survives next to the real key (same class as 1.11a N5). Keys are matched ordinally; the answer's consumers must not treat a lookalike as the kernel key.
- 1.11b N6: if `-=` throws when the `DocumentCreated` subscription is detached, the closure leaks for the session. Memory only.
- 1.11b N7: documents created outside the subscription window (Idling, ExternalEvent, idle-time `PostCommand`) are not tracked. Same shape as 1.5b F4(a).
- 1.11b N9: stale doc text in `PySandbox.cs` (`Inert until WP-1.5c wires ...` at line 25; the class summary's key list omits `createdDocs` at line 42). `PySandbox.cs` was under WP-1.12 audit during the docs sweep, so this is carried to the first edit after 1.12. No test protects it.
- 1.11b N-A2-1: the Equals-throw handling in the open-at-start guard is handled in WP-1.12 (a throw counts as a match; the AnyMatches comment is corrected).
- 1.11b N-A2-2: the engineer's "144 mutants, 0 survived" is inaccurate; the csv holds 142 rows (128 KILLED, 14 SKIPPED(anchor)); 13 of the skips were re-run as `@A2` and KILLED and R7 was replaced by R7b (KILLED).
- 1.11b N-A2-3: token-count pins span the whole file, so legitimate WP-1.12 edits turn them red (loud, not a false green); the WP-1.12 spec re-baselines them. N-A2-4: totals drift while sibling WPs add tests. No action.
- Document identity (Title+PathName note): the open-at-start guard in `CloseCreated` identifies a document by `Equals` only (`SameDocumentByEquals`; P14-6 showed every `Document` wrapper is a distinct object but `Equals`/`GetHashCode` agree). `CloseOpened` still uses `IsSameDocument` (reference, then `Equals`, then Title+PathName), pinned whole. Title+PathName is a weaker proxy: it can match two distinct documents that share a title and path (for example two unsaved documents with the same title; reasoning, not exercised live). WP-1.12 compares by `Equals`/`GetHashCode`.

**WP-1.12 (per-run save refusal; audit `.claude\worklog\audits\WP-1.12.md`)**
- 1.12 N1 / A1-N3: detection gaps. The run-in-flight depth check is detect-only; a reflective `BeginPythonRun` can leave the depth above 0 (stuck ON: every human save refused until restart, a DoS that needs code already running in-process), a reflective `End` during the run is masked by the floor at zero, and a stuck-ON depth set outside any run shows only as the in-flight SECURITY line on each human save. The depth line and the catch path are unit/source-pinned only.
- 1.12 N2: deferred work (`Idling`, `ExternalEvent`, `PostCommand`, timers) outlives the window, so a save it issues after the run ends is judged by the guard state alone. Same family as 1.5b F4(a).
- 1.12 N4: other writers not routed through the three save events are UNVERIFIED and uncovered: `Document.Close(true)`, cloud save, `UIDocument.SaveAndClose`/`SaveAs`, `CopyModel`, `UpgradeFamilies`, and direct `os`/`System.IO` writes.
- 1.12 N6: when `Equals` throws, the SECURITY text claims the document "was open before it". Misleading wording only; the outcome fails closed.
- 1.12 A1-F1: no type-identity pin on `PyRunFlag` (a nested no-op shadow inside `SaveSyncGuard` compiles with every test green; mutant T13). Source-pin residual, same compensating control as 1.10c/d.
- 1.12 A1-N2: `ShimCode` helper limits shared with the 1.10b/c/d pins: unicode-escaped identifiers, quotes inside interpolation holes, `AllShimFiles` scanning only the top directory.
- 1.12 A1-N4: the fixture's `scratchDir` check is only as strong as the value passed in (`C:\` makes it vacuous); its already-open check misses 8.3 names, UNC paths, junctions and hard links. Fixture only, no rail impact.
- **Candidate follow-up WP: ShimCode hardening.** Unicode escapes, `#if`, a recursive `AllShimFiles`, interpolation holes and a declared-types map. Closes 1.10d F1/F3/N1 and 1.12 A1-F1/A1-N2. Scheduled before Phase 3.

**WP-1.13**
- Fixture finding (a): a finalizer that registers a Python host after every window has closed is an ACCEPTED RESIDUAL (no code; recorded here).
- 1.13 N5: U+061C and the wider Cf set are not mapped by `Sanitize`: a Phase 2 decision. 1.13 N4 (surrogate split at the cut): optional.

**WP-1.14**
- 1.14 F1: the shutdown carry. `MarkStopped` runs before `CoreHost.Shutdown`, so a core `Stop()` that calls `kernel.Dispatch` is not refused (see §12.2). Not fixed by WP-1.15. A Phase 3 binding item.
- 1.14 N6: UNVERIFIED that the `OnStartup` thread is the thread that runs `Idling` and `ExternalEvent.Execute`; if not, the refusal fails open to today's freeze, never to a rail bypass. H1.5 rows b1/b2 check it.

**H1-E3 status**
- 1.15 and 1.15b/1.15c fixed only the count (core contexts only) and the message wording. The pinned-core claim "retained memory, not stale code" holds for request routing (serialised under `_gate`, abandoned items keep the slot and are skipped, sinks are revoked before unload); residual: a core's own threads or timers would keep running, and by design there are none.
- E3-X1 ruled out the core's app-event subscription (variant V2 with no subscription was pinned). The holder is on the Revit or third-party side of a document event; it is not found. E3-X3 (only the harness add-in enabled, on R25) ran at H1.5: the core is still pinned (`alcLeaks` 1 after opening the model, 2 after Ctrl+N), so the holder is Revit itself, a machine-wide add-in or the harness, not a third-party user add-in. Still open.

**H1.5 live findings (2026-11-16; detail in §9.8)**
- H1.5-1 (security-relevant, follow-up WP): a refused human-only command (Open Gate, Allow Save/Sync, Accept) sets `message`, which Revit shows as a modal dialog on Cancelled. Fix: leave `message` empty on refusal in `OpenTransactionGateCommand.cs`, `AllowSaveAndSyncCommand.cs`, `AcceptChangeCommand.cs`. Supersedes 1.10b N2's "silent in the UI". **Fixed in code, live re-check pending:** the refusals in Open Gate and Allow Save/Sync set `message = string.Empty`; Accept, Reject, Prev/Next and Re-run hand Revit their outcome text only on Succeeded and log it (INFO) otherwise; every catch that returns Cancelled/Failed logs the exception and clears `message`. Pinned for all nine shim commands by `HumanCommandWiringTests.ShimCommands_NeverHandRevitAMessageOnANonSucceededReturn` (empty `message` directly before every non-Succeeded return, and a log call, or the TryAllow refusal block with its SECURITY line, directly before that). Open question for the re-check: whether Revit raises its own error dialog for `Result.Failed` even with an empty `message` (Re-run's five Failed paths).
- L4a: a posted hidden fallback Accept button is silently dropped by Revit, so the Accept refusal guard was not exercised live (unit and source pins only).
- H1F-S2-m (note): S2 save of a pre-existing active document inside a Python run is refused by Revit before `DocumentSaving` fires; safe, no guard line.
- O-S4 (reporting): a kept document's title in the run's result is `ProjectN`, but the UI title bar and the guard log show `Project(N+1)`; relevant to Phase 3 py result shaping.

### 12.4 Process notes

- 1.13 N8: `scripts\run-unit-tests.ps1` writes one fixed `unit-latest.trx`, so concurrent runs by siblings overwrite each other's evidence and cannot be attributed after the fact. Engineers and auditors working in parallel pass their own `--results-directory` and trx name. Recorded in `.claude\worklog\execution-strategy.md`.
- 1.14 N5: mutant and red runs must check the build exit code first; a sibling's `testhost` lock (MSB3027/MSB3021) makes `dotnet test` run a stale binary.
