# Agent-loop hardening, pyRevit bridge and knowledge graphs

Status: Phase 0 complete including H0. Branch: `feat/mcp-hardening` (Phase 0). Date: 2026-11-09.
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
| Phase 1 | The restart cycle | not started |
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
- `H0 finding 1 (2026-11-09):` a ribbon-launched `serve` gets its repo only from `mcp.json`'s `repo` key; with the key absent the child falls back to its working directory (the exe's install folder), fails the allow-list check and exits 7. The original H0.0 row and the docs named only `allowedRepos`. Docs corrected in the same change.
- `H0 finding 2 (2026-11-09):` the shim reads `mcp.json` once, in `ShimApp.OnStartup` (`McpLauncherConfig.Load`, `src\RvtDevHarness.Shim\ShimApp.cs:214`), so a changed `repo`/`port`/`exePath` needs a Revit restart, while `allowedRepos` is re-read by the `serve` child on every launch. Candidate for the Phase 1 restart batch: re-read the config on each toggle. Not scheduled.
- `H0 finding 3 (2026-11-09):` when every launch attempt exits immediately (exit 7), the ribbon button silently stays "off"; the reason is only in `shim.log` (`MCP server: every one of 3 attempts exited immediately; not started.`). Candidate for the Phase 1 restart batch: surface the failure on the button label or tooltip (no dialog). Not scheduled.
