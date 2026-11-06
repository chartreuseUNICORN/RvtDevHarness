# WP-0.5 — Update docs for the removed `repo` tool argument + allow-list, and seed the agent-loop design doc

## 1. Objective

Bring `SKILL.md`, `templates\README.md` and `BridgeOptions.cs`'s doc comment up to date with WP-0.1/0.2's
landed behaviour (host-filtering rails, `allowedRepos` gate, no model-supplied `repo`), and create
`docs\agent-loop-design.md` with the H0 live-verification table plus a one-paragraph §21 pointer in the
user-level design doc.

## 2. Plan items covered

Strategy §1 decision 6 ("Removing the model-supplied `repo` … WP-0.5 updates them") and decision 2 (design
doc location: `docs\agent-loop-design.md`, user-level file gets a §21 pointer). No numbered plan item (`P0-x`)
— this is a review item, not a plan line.

## 3. Analog

`docs\change-preview-design.md` — the one existing in-repo design doc for a harness subsystem. Its structure
(status/branch/date header, numbered sections, a problem-and-goals section, an explicit non-goals list) is
the template for `docs\agent-loop-design.md`. Its parent, `C:\Users\mattycakes\.claude\docs\revit-hot-reload-
design.md`, is the file whose own §19/§20 pattern (one numbered section per subsystem, dated) the new §21
pointer must match.

## 4. Files

| Path | New/modify | What changes |
|---|---|---|
| `.claude\skills\rvtharness\SKILL.md` | modify | MCP section (Machine locations bullet, a new `allowedRepos` paragraph, tool table note) updated for the allow-list and the dropped `repo` arg; new subsection for the typed envelope, marked "lands with WP-0.3" |
| `templates\README.md` | modify | MCP section's `install-mcp --repo` paragraph updated: `--repo` seeds `mcp.json`'s `repo` key for `serve`'s own allow-list check, but no longer reaches any tool call |
| `src\RvtDevHarness.Mcp\BridgeOptions.cs` | modify | XML doc comment on `Repo` property (line ~19) only — remove the false "injected as the `repo` argument of every tool call" claim |
| `docs\agent-loop-design.md` | new | skeleton: purpose/pointer, phase list, live-verification log (H0 rows pre-filled "pending"), unverified/residual register (seeded rows below) |
| `C:\Users\mattycakes\.claude\docs\revit-hot-reload-design.md` | modify (user-level file, same engineer) | append new `## 21. Agent-loop hardening pointer (2026-11)` one paragraph, after the existing last section |
| `.mcp.json` | no change | `--repo` is unused by tools now, but the file does not claim otherwise; leave as is |

Nothing outside this table may be touched. `src\RvtDevHarness.Mcp\RepoPolicy.cs`, `HarnessTools.cs`, `Program.cs`,
and the Phase-0 test files are sibling-WP territory (see Boundaries) — read-only for this WP.

## 5. Prescribed changes

### 5.1 `.claude\skills\rvtharness\SKILL.md`

Read the whole file first (ENGINEER rule, not just the ranges below — it is the exact text the Done grep in
§7 runs against).

**(a) Machine locations bullet, `SKILL.md:378-381`:**
```
- **Machine locations:** exe deployed to `%LOCALAPPDATA%\RvtDevHarness\mcp\RvtDevHarness.Mcp.exe`;
  optional overlay config `%LOCALAPPDATA%\RvtDevHarness\mcp.json` (`exePath`, `port`, `repo`); the
  server's loopback port is published as `mcpPort` in the session stamp
  (`%LOCALAPPDATA%\RvtDevHarness\sessions\<pid>.json`), `0` when not running.
```
Replace with (rule 1): add a 4th config key `allowedRepos` and state its purpose and the refusal exit code.
Quote `RepoPolicy.cs:30` (`AllowedReposKey = "allowedRepos"`) and `Program.cs:38-43` (`RepoPolicy.Check`,
`ExitCodes.UsageOrConfig` on denial — that is exit **7**, per `ExitCodes.cs`'s existing table already in
this file). New text:
```
- **Machine locations:** exe deployed to `%LOCALAPPDATA%\RvtDevHarness\mcp\RvtDevHarness.Mcp.exe`;
  optional overlay config `%LOCALAPPDATA%\RvtDevHarness\mcp.json` (`exePath`, `port`, `repo`,
  `allowedRepos`); the server's loopback port is published as `mcpPort` in the session stamp
  (`%LOCALAPPDATA%\RvtDevHarness\sessions\<pid>.json`), `0` when not running.
- **`allowedRepos` (human-maintained allow-list):** `RvtDevHarness.Mcp.exe serve` refuses to start (exit **7**,
  stderr names the file) unless `mcp.json` has a top-level `"allowedRepos": ["<full path>", …]` array and
  the repo it would serve (`--repo`, or `mcp.json`'s `repo` key when the ribbon launches it, else the
  process's current directory) canonicalizes to an entry in that array. Rules: every entry must be a
  fully-qualified path to an existing directory; no segment of the candidate's full path may be a reparse
  point (symlink/junction) — refused with "behind a junction or symlink"; an ancestor directory whose
  attributes cannot be read is refused with "could not be inspected" (fix the folder's ACL or move the
  repo, then retry). `rvtharness install-mcp` does **not** add anything to `allowedRepos` — edit this file
  by hand once per repo you want the MCP server to serve. The `stdio` bridge is never checked against this
  list: its own working directory/`--repo` no longer reaches any tool call (see "Tools" below).
```

**(b) Tools section note, after the tools table (`SKILL.md:406-409`, right before "Resources:"):** add one
paragraph (rule 2):
```
  No tool takes a `repo` argument. Which repo's `hotreload.json` a tool call runs against is fixed for the
  whole MCP server process by the `allowedRepos` check above, at `serve` startup — the model cannot steer it
  per call.
```

**(c) New subsection after "Updating this skill" (`SKILL.md:437-444`), before "Troubleshooting" (rule 3,
marked as landing with a sibling WP so the engineer writes it even though WP-0.3 may not be merged yet):**
```
## Tool result envelope (lands with WP-0.3)

Every MCP tool result's `structuredContent` carries a typed envelope: `exitCode`, `exitName`, `runId`
(null until Phase 3), `ok`, `summary`, `data`, `truncated`, `stdoutTail`, plus the legacy `stdout`/`stderr`
(kept, not removed). Output over 16 KB is capped with `truncated: true` and `stdoutTail` holding the last
lines. Tool annotations: `harness_status`/`revit_query`/`harness_logs`/`harness_config` are ReadOnly;
`revit_eval`/`revit_run` are Destructive; `revit_preview`/`revit_preview_clear` are not destructive (a
preview always rolls back; clear only removes a pending set) — `preview_clear` is also Idempotent;
`harness_build`/`harness_reload_core`/`harness_test` carry neither hint.
```

**(d) Grep-safety note:** do not touch any other `repo` occurrence in the file (lines 410-425 describe
`--repo`/`claude mcp add`/Claude Desktop wiring, which stays accurate — `--repo` still exists as a CLI flag
for `stdio` parsing and for `serve`'s own allow-list candidate; only the "reaches every tool call" claim is
false and lives in `BridgeOptions.cs`, not here).

### 5.2 `templates\README.md`

Read the whole file (already done for this spec; the file is short). One change, in the "MCP (optional)"
section (`templates\README.md:309-327`), rule 4: after the sentence ending `"...and writes this repo's
`.mcp.json`."` (line ~319), insert:
```
Before `serve` will actually run against this repo, add its full path to `"allowedRepos"` in
`%LOCALAPPDATA%\RvtDevHarness\mcp.json` by hand (`install-mcp` does not do this for you) — see the
harness repo's `.claude\skills\rvtharness\SKILL.md` ("MCP" section) for the exact rules (no reparse
points, fully-qualified paths only). No MCP tool takes a `repo` argument any more; `--repo` here only
seeds `mcp.json`'s `repo` key, which `serve` checks against `allowedRepos` once at startup.
```

### 5.3 `src\RvtDevHarness.Mcp\BridgeOptions.cs`

Hooks into `BridgeOptions.cs:19-20`:
```
        /// <summary>Default working directory injected as the <c>repo</c> argument of every tool call.
        /// Null means "the bridge's own current directory".</summary>
```
Rule 5: replace with (do not touch the property declaration on line 21 or anything else in the file):
```
        /// <summary>The bridge's own working-directory override. No tool call takes a <c>repo</c>
        /// argument any more (see <see cref="RepoPolicy"/>) — this value is unused by every tool; it
        /// exists only so <c>stdio</c> accepts the same <c>--repo</c> flag the human may already have
        /// scripted. Null means "the bridge's own current directory".</summary>
```

### 5.4 `docs\agent-loop-design.md` (new)

Follow `docs\change-preview-design.md`'s header pattern (`change-preview-design.md:1-7`: title, Status/
Branch/Date line, a "Depends on" line pointing at the parent doc with its section numbers). Skeleton,
rule 6:
```markdown
# Agent-loop hardening, pyRevit bridge and knowledge graphs

Status: in progress. Branch: `feat/mcp-hardening` (Phase 0). Date: 2026-11-06.
Depends on: `C:\Users\mattycakes\.claude\docs\revit-hot-reload-design.md` §18-§20 (query/eval, HTTP
transport, the two human-controlled rails, the kernel/core split, the MCP server). Plan:
`.claude\worklog\we-need-to-harden-adaptive-mist.md`. Strategy: `.claude\worklog\execution-strategy.md`.

## 1. Purpose

[one paragraph: this doc carries the design decisions and the live-verification log for the 7-phase
hardening plan, the way `docs\change-preview-design.md` did for change-preview — fill in once Phase 1
lands; for now it exists to hold the phase list and the H0 log]

## 2. Phases

[table: Phase 0 MCP/CLI hardening (this), Phase 1 the restart cycle, Phase 2 pyRevit bridge, Phase 3 run
ledger/streaming, Phases 4-7 parallel streams — one line each, from strategy §4]

## 3. Live-verification log

| # | Check | Expected | Revit 2024 | Revit 2025 | Status |
|---|---|---|---|---|---|
| H0.1 | curl bad `Host` header to `/mcp` | 400 | — | — | pending |
| H0.2 | curl any `Origin` header to `/mcp` | 403 | — | — | pending |
| H0.3 | curl `Content-Type: text/plain` to `/mcp` | 415 | — | — | pending |
| H0.4 | curl body > 1 MiB to `/mcp` | 413 | — | — | pending |
| H0.5 | Claude Code tools still work (`harness_status` etc.) | tools respond | — | — | pending |
| H0.6 | `SKILL.md` frontmatter still parses | `rvtharness skill install` (self-test) succeeds | — | — | pending |
| H0.7 | design-doc location confirmed with the human | this file, not a new path | — | — | pending |

## 4. Unverified / residual register

- An empty `Origin:` header (as opposed to no header) passes the Origin check — browsers never send an
  empty Origin, so this is believed unreachable; not proven.
- `Content-Type: application/json ;charset=x` (extra whitespace/parameter) may 500 instead of being
  accepted or cleanly 415'd — not exercised.
- Kestrel's own over-limit-body handling logs at `Fail` level into `shim.clef`; whether that is the
  right level for a routine client mistake is unreviewed.
- `mcp.json` (and therefore `allowedRepos`) is writable by any process running as the same Windows user,
  including a gate-closed `revit_query` snippet (preflight does not refuse `System.IO.File`) writing arbitrary files — this does
  not stop the agent process itself from editing its own allow-list (plan's residual-risk row).
- The CLI's `rvtharness test` verb, its `.cmd`/`.bat` runner forms, and an embedded `"` in a filter/project
  argument are still injectable at the OS process-creation layer (the BatBadBut class) when invoked
  directly from a shell — unreachable via MCP today because no tool takes those forms unsanitized, but
  not hardened at the CLI layer itself.
- `harness_logs.file`'s MCP-tool value is a JSON string (`shim`/`clef`/`cli`), not a typed/enum schema —
  an out-of-range string is a runtime validation error, not a schema rejection.
- Project containment for `harness_test`'s `project` argument is a lexical `Path.GetFullPath` prefix
  check (`HarnessToolArgs.cs:192-195`), not a symlink-aware canonicalization like `RepoPolicy`'s.
- `HotReloadConfig.FindConfig` (`HotReloadConfig.cs:150-163`) walks upward from the repo directory, so an
  `allowedRepos` entry with no `hotreload.json` of its own silently inherits an ancestor's.
- S10 (strategy Phase 1 pre-step): whether a second same-user `HttpListener` can register a longer
  prefix on the shim's HTTP port and intercept requests is still open; affects WP-1.2's bearer-vs-HMAC
  choice.
```

### 5.5 `C:\Users\mattycakes\.claude\docs\revit-hot-reload-design.md`

Read §20 (`revit-hot-reload-design.md:1130` onward) and the file's last section heading before editing —
confirm no `## 21` already exists (grep found none: the last heading is `## 20. MCP server and stdio
bridge (2026-09)`). Append after the end of §20's content, rule 7, exactly one new section:
```markdown
## 21. Agent-loop hardening pointer (2026-11)

A seven-phase hardening programme (loopback auth, rail isolation from Python, a typed MCP tool contract,
run ids/streaming, a pyRevit Python bridge, and two knowledge graphs) is tracked in-repo rather than here:
`docs\agent-loop-design.md` in the RvtDevHarness repo carries its design decisions and live-verification
log, following this document's own §18-§20 precedent but kept in-repo per the execution strategy
(`.claude\worklog\execution-strategy.md` §1 decision 2) so it ships and reviews alongside the code it
describes.
```
Do not renumber or edit any existing section.

## 6. Tests

No test files are in this WP's file set (docs + one doc comment; `BridgeOptions.cs`'s existing tests do not
assert on comment text). No red case applies. The engineer's obligation is the grep/build checks in §7, not
a test-suite addition; `scripts\run-unit-tests.ps1`'s count must stay the baseline count (no new/removed
tests) — report it verbatim before and after.

## 7. Verification

Run from `C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness` unless noted.

1. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Mcp\RvtDevHarness.Mcp.csproj -c Debug`
   → `0 Error(s)` (the comment edit must still compile — an XML-doc parse error would break the build).
2. `pwsh -File C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\run-unit-tests.ps1`
   → `Failed: 0`, same total as the pre-change baseline (record both counts).
3. Skill frontmatter sanity check (non-mutating, since `rvtharness skill install` would back up and
   overwrite the live file): run in `pwsh`
   ```
   $lines = Get-Content .claude\skills\rvtharness\SKILL.md
   $first = ($lines | Where-Object { $_.Trim() -ne '' })[0]
   if ($first.Trim() -ne '---') { throw 'frontmatter must open with ---' }
   $close = ($lines | Select-Object -Skip 1 | Where-Object { $_.Trim() -eq '---' } | Select-Object -First 1)
   if (-not $close) { throw 'frontmatter must close with ---' }
   if (-not ($lines -match '^name:\s*\S')) { throw 'missing name:' }
   if (-not ($lines -match '^description:\s*\S')) { throw 'missing description:' }
   ```
   → no exception. This mirrors the real check in `SkillCommand.cs:255-301` (`ParseFrontmatter`) without
   mutating the file; `rvtharness skill show` alone (`SkillCommand.cs:38-72`) does NOT validate — it only
   prints bytes, so do not cite it alone as the check.
4. `grep -c "allowedRepos" .claude\skills\rvtharness\SKILL.md` → ≥ 3 (the §5.1a replacement text alone contains
   it on four lines: the key list, the bullet heading, the JSON shape, the `install-mcp` sentence; §5.1b adds a
   fifth — count against the exact replacement text in §5, not a guess).
5. `grep -c "injected as the" src\RvtDevHarness.Mcp\BridgeOptions.cs` → 0 (the false claim is gone).
6. `grep -c "No tool takes a .repo. argument" .claude\skills\rvtharness\SKILL.md` → ≥ 1.
7. `Test-Path docs\agent-loop-design.md` → `True`; `grep -c "| pending |" docs\agent-loop-design.md` → 7 (one
   per H0 row in §5.4's table, before any row is filled in by the human at the real H0 checkpoint). The §2
   Phases table must not use the word "pending" in any cell (use "not started" / "in progress") so this count
   stays exact.
8. `grep -c "## 21. Agent-loop hardening pointer" "C:\Users\mattycakes\.claude\docs\revit-hot-reload-design.md"`
   → 1; and confirm by `Read` that no other `## 21` or renumbered section exists in that file.
9. Sync step (CLAUDE.md memory rule: repo and user-level skill copies are kept in sync) — this WP's file
   set does NOT include the user-level skill copy, so do not edit
   `C:\Users\mattycakes\.claude\skills\rvtharness\SKILL.md` directly; instead, as the last step, copy the
   repo file over it: `Copy-Item .claude\skills\rvtharness\SKILL.md "$env:USERPROFILE\.claude\skills\rvtharness\SKILL.md" -Force`,
   then `Compare-Object (Get-Content .claude\skills\rvtharness\SKILL.md) (Get-Content "$env:USERPROFILE\.claude\skills\rvtharness\SKILL.md")`
   → no output (identical).

## 8. Boundaries

- No code changes beyond the single XML doc comment in `BridgeOptions.cs`. `RepoPolicy.cs`, `HarnessTools.cs`,
  `Program.cs`, `ServeHost.cs`, and every test file are **read-only** for this WP — they were already landed
  by WP-0.1/0.2 (commits `adbc577`, `c08ea3f`) and are quoted here, not edited.
- Sibling WP-0.3 runs concurrently in the same group (B) on a disjoint file set: `src\RvtDevHarness.Mcp\
  HarnessTools.cs` (attributes), new `HarnessToolResult.cs`, `CliToolRunner.cs`, `StaticCatalog.cs`, tests
  `StaticCatalogTests.cs`, `CliToolRunnerTests.cs`. Do not touch any of them; an unexpected diff there is
  WP-0.3's, not this WP's. The §5.1c envelope-doc text is written from the strategy's literal invariant
  list (§4 of the strategy: the key names, 16 KB cap, annotation set), not from reading WP-0.3's code,
  precisely so this WP does not need to touch or wait on that file set.
- CLAUDE.md "Session ownership" (verbatim, since this WP's docs describe human-only steps): "The human
  starts/stops Revit, approves the security dialog, opens the gate, and lifts the save guard. The agent
  never launches or kills Revit and never runs `install-shim` while any Revit is open." The doc edits in
  §5.1/§5.2 must not imply any tool or script now performs a human-only action (e.g. must not say
  `install-mcp` adds to `allowedRepos` — it explicitly does not, per `Program.cs` and `RepoPolicy.cs`).
- Threat-model row (entry points this WP's docs describe, and the rule that covers each — no code changes
  here, so this table documents existing controls, it does not add any):
  | Entry point / variant | Rule that covers it |
  |---|---|
  | `serve` with no `--repo` (defaults to cwd) | `RepoPolicy.Check` against `allowedRepos`, `Program.cs:37-43` |
  | `serve --repo <path>` | same check, same code path |
  | ribbon launcher (`mcp.json`'s `repo` key via `McpServerLauncher`) | same check — the launcher only changes how `--repo` is populated, not whether it's checked |
  | `stdio` bridge (`--repo`, any client: Claude Code, Claude Desktop) | explicitly NOT checked (`Program.cs:58-60`) because the value never reaches a tool call — documented, not changed, in §5.1a/§5.3 |
  | `.mcp.json` committed config | unchanged; still `${CLAUDE_PROJECT_DIR:-.}`, no `allowedRepos` entry written by any tool |
- Diff/Done criteria are scoped to the six rows of the §4 file table, never the whole tree.

## 9. Done

- `git diff` touches only the six paths in §4 (the `.mcp.json` row shows no diff).
- All nine verification commands in §7 run and produce exactly the stated observation (verbatim build/test
  output, not paraphrased).
- `docs\agent-loop-design.md` exists with the three sections in §5.4 (Purpose stub acceptable, Phases table,
  Live-verification table with all 7 H0 rows "pending", Unverified register with ≥ 9 rows).
- `C:\Users\mattycakes\.claude\docs\revit-hot-reload-design.md` has exactly one new `## 21.` section, after
  the existing `## 20.`, nothing else in that file changed.
- The user-level `SKILL.md` copy is byte-identical to the repo copy (§7 step 9's `Compare-Object` empty).

## 10. Research gaps

None. Every fact this spec relies on is quoted from the repo (`RepoPolicy.cs`, `Program.cs`, `ServeHost.cs`,
`HarnessToolArgs.cs`, `HotReloadConfig.cs`, `SkillCommand.cs`, `ExitCodes.cs`'s existing table already in
`SKILL.md`) or from the strategy/plan documents. No external API call is introduced.

## 11. Amendment A1 (orchestrator, 2026-11-06, after audit PASS with minors — see `audits\WP-0.5.md`)

Same file table (the user-level skill copy is re-synced as the last step, §7 step 9). Verification unchanged
except the greps below.

1. **F1/F2/N2 — rewrite the envelope subsection** (§5.1c) to match the code WP-0.3 built (`CliToolRunner.cs`
   `ToCallToolResult`, `HarnessTools.cs` attributes). Heading becomes `## Tool result envelope` (strip the
   "(lands with WP-0.3)" suffix — both WPs commit together). Body:
   ```
   Every MCP tool result's `structuredContent` carries a typed envelope: `exitCode`, `exitName` (the
   `ExitCodes` constant name, e.g. `GateClosed`), `runId` (null until Phase 3), `ok` (`exitCode == 0`),
   `summary` and `data` (reserved, null for now), `truncated`, `stdoutTail`, plus the legacy `stdout`/`stderr`
   (kept). The text content and the `stdout` key are capped at 16 KB (16384 UTF-8 bytes, never splitting a
   character); when `stdout` itself was cut, `stdoutTail` holds its last 4096 characters, otherwise it is null;
   `truncated` is true when either the text or `stdout` was cut. `stderr` and any per-tool extra fields
   (`previewed`, `gateOpen`, `changeSetId`, …) are not capped. Tool annotations on the wire: `harness_status`,
   `revit_query`, `harness_logs`, `harness_config` are `readOnlyHint: true`; `revit_eval`/`revit_run` are
   `destructiveHint: true`; every other tool is `destructiveHint: false` (a preview always rolls back; clear only
   removes a pending set; build/reload/test change files, not the model) and `revit_preview_clear` is also
   `idempotentHint: true`; all eleven are `openWorldHint: false`.
   ```
   Done grep: `grep -c "lands with WP-0.3" SKILL.md` → 0; `grep -c "last 4096 characters" SKILL.md` → 1.
2. **F3 — H0.6 row** in `docs\agent-loop-design.md`: Expected becomes "`rvtharness skill show` prints the file
   (exit 0) and the §7.3 frontmatter snippet passes" (never `skill install`, which overwrites the live skill).
3. **Spec note 3 — H0 setup row.** Insert before H0.1: `| H0.0 | setup: hand-add this repo's full path to
   "allowedRepos" in %LOCALAPPDATA%\RvtDevHarness\mcp.json; rebuild Mcp; rvtharness install-mcp; toggle the
   ribbon "MCP Server" OFF/ON | button shows (ON :port); without the entry the child exits 7 immediately | — | — | pending |`.
   Done grep: `grep -c "| pending |"` → 8.
4. **F4 — restate three register rows** in §4 of `docs\agent-loop-design.md`:
   - charset row: "`Content-Type: application/json ;charset=x` passes the media-type gate and the SDK's body
     reader then throws → 500 (WP-0.1 N3, reproduced; was 500 before the gate too). Not fixed."
   - mcp.json row (replace the garbled sentence): "`mcp.json` (and so `allowedRepos`) is writable by any process
     running as the same Windows user. A gate-closed `revit_query` snippet can write it, because preflight does not
     refuse `System.IO.File`. The allow-list therefore stops a misconfigured launch, not the agent process itself
     (plan's residual-risk row)."
   - BatBadBut row: "Direct `rvtharness test` from a shell, with a `.cmd`/`.bat` test runner AND an embedded `"`
     in a filter/project value, can still break out of the quoted argument (BatBadBut class). Unreachable via MCP:
     the validators reject `"`, `%`, `^` and CR/LF. Follow-up candidate: refuse those characters in the CLI when
     the runner is a batch file (WP-0.2b re-audit)."
5. **Register additions** (append rows): "The result envelope caps text and `stdout` only; `stderr` and per-tool
   extras are uncapped, so `structuredContent` has no overall size bound until the Phase 3 run ledger (WP-0.3
   audit F3/SQ2)." and "No `outputSchema` is advertised: a hand-built `CallToolResult` passes through the SDK
   untouched and `OutputSchemaType` would only advertise a schema nothing validates; wiring one needs a DTO that
   also covers the flattened per-tool extras (RS-01b)." Done: `grep -c "^- " docs\agent-loop-design.md` within §4
   → 11.
6. **N1 (optional, do it):** SKILL.md `allowedRepos` bullet: "stderr names the file" → "stderr names the file (or,
   for the reparse-point and could-not-be-inspected refusals, the offending path)".
