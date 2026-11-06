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

| Phase | Covers | Status |
|---|---|---|
| Phase 0 | MCP/CLI hardening (this phase: loopback auth checks, `allowedRepos`, removing the model-supplied `repo` argument) | code complete and audited (2026-11-06); H0 checkpoint open |
| Phase 1 | The restart cycle | not started |
| Phase 2 | pyRevit bridge | not started |
| Phase 3 | Run ledger / streaming | not started |
| Phases 4-7 | Parallel streams | not started |

## 3. Live-verification log

| # | Check | Expected | Revit 2024 | Revit 2025 | Status |
|---|---|---|---|---|---|
| H0.0 | setup: hand-add this repo's full path to "allowedRepos" in %LOCALAPPDATA%\RvtDevHarness\mcp.json; rebuild Mcp; rvtharness install-mcp; toggle the ribbon "MCP Server" OFF/ON | button shows (ON :port); without the entry the child exits 7 immediately | — | — | pending |
| H0.1 | curl bad `Host` header to `/mcp` | 400 | — | — | pending |
| H0.2 | curl any `Origin` header to `/mcp` | 403 | — | — | pending |
| H0.3 | curl `Content-Type: text/plain` to `/mcp` | 415 | — | — | pending |
| H0.4 | curl body > 1 MiB to `/mcp` | 413 | — | — | pending |
| H0.5 | Claude Code tools still work (`harness_status` etc.) | tools respond | — | — | pending |
| H0.6 | `SKILL.md` frontmatter still parses | `rvtharness skill show` prints the file (exit 0) and the §7.3 frontmatter snippet passes | — | — | pending |
| H0.7 | design-doc location confirmed with the human | this file, not a new path | — | — | pending |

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
- S10 (strategy Phase 1 pre-step): whether a second same-user `HttpListener` can register a longer
  prefix on the shim's HTTP port and intercept requests is still open; affects WP-1.2's bearer-vs-HMAC
  choice.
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
