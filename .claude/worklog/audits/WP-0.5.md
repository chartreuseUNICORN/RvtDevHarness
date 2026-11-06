# Audit — WP-0.5 [mech] (docs: allow-list / dropped `repo`, agent-loop design doc seed)

Auditor: opus, 2026-11-06. Tree: `feat/mcp-hardening`, uncommitted, on top of `f8c4fcb`.

**Verdict: PASS** — no blockers/majors; 4 minors (3 spec-induced), 6 notes.

## Findings

| id | severity | file:line | what is wrong | consequence | minimal fix |
|---|---|---|---|---|---|
| F1 | minor (spec) | `.claude\skills\rvtharness\SKILL.md:468` | "`harness_build`/`harness_reload_core`/`harness_test` carry neither hint" — tree (`HarnessTools.cs:317,327,341`) sets `Destructive = false` explicitly on all three, and `OpenWorld = false` on all 11 tools (unmentioned). | Reader/agent infers the MCP default `destructiveHint: true` for build/reload/test; the opposite is advertised. | "...carry `Destructive = false` but not `ReadOnly`; every tool is `OpenWorld = false`." |
| F2 | minor (spec) | `SKILL.md:463-464` | "Output over 16 KB is capped ... `stdoutTail` holding the last lines." Code (`CliToolRunner.ToCallToolResult`, `HarnessToolResult.Tail(...,4096)`): only the text content and `stdout` are capped at 16384 UTF-8 bytes; `stderr` is not; `stdoutTail` = last 4096 **characters**, null unless truncated. | Misleads anyone expecting line-based tailing or a capped `stderr`. | "`stdout` and the text content are capped at 16 KB (UTF-8); `stderr` is not; when truncated, `stdoutTail` holds the last 4096 characters of the full stdout." |
| F3 | minor (spec) | `docs\agent-loop-design.md:33` | H0.6 expects "`rvtharness skill install` (self-test) succeeds" — `install` backs up and overwrites the live skill; WP-0.5's own §7.3 says not to use it as the check; strategy §4 says `rvtharness skill`. | Human runs a mutating command to "verify" at H0. | Expected: "`rvtharness skill show` prints it; §7.3 frontmatter snippet passes". |
| F4 | minor | `docs\agent-loop-design.md:40-50` | Register vs audits: row 2 says `;charset` "may 500 — not exercised", WP-0.1 N3 records it **does** 500 (understates). Row 5 (BatBadBut) lists "the test verb, its .cmd/.bat forms, and an embedded `"`" as if each were injectable; WP-0.2b re-audit residual is the conjunction (direct CLI + `.cmd`/`.bat` runner + embedded `"`), MCP-unreachable because the validators reject `"`, `%`, `^`. Row 4's sentence is garbled. | Register misleads later threat reasoning. | Row 2: "returns 500 (WP-0.1 N3), pre-existing". Row 5: state the conjunction + validator reason. Row 4: split into two sentences. |
| N1 | note | `SKILL.md:383` | "stderr names the file" holds for missing/invalid/not-listed denials (`RepoPolicy.cs:51,66,85-86,133`); the reparse/"could not be inspected"/"does not exist" denials (`:102,149,159,164`) name the offending path, not `mcp.json`. Both quoted phrases are grep-findable verbatim (`:164`; `:149,159`). | — | optional: "stderr says why". |
| N2 | note | `SKILL.md:460` | Heading "(lands with WP-0.3)" now ships in the user-level skill; stale once 0.3 commits. | — | drop the suffix when 0.3 lands. |
| N3 | note | `templates\README.md:323-328` | Inserted after "...not meant to be committed." instead of after "...writes this repo's `.mcp.json`."; the next existing sentence was rewrapped (text unchanged). Reads better than the prescribed spot. | — | none. |
| N4 | note | `BridgeOptions.cs:19-22` | "exists only so `stdio` accepts ... `--repo`" — `BridgeCore.WithDefaultRepo` (`:357-377`) still forwards it upstream as `repo`; serve's tools ignore it. "Unused by every tool" is true. | — | optional: "still forwarded, ignored by every tool". |
| N5 | note | `SKILL.md:385` | "else the process's current directory": ribbon launch with no `repo` key (or one containing `"`, `McpServerLauncher.cs:428-431`) runs with cwd = exe dir (`:660-663`), `%LOCALAPPDATA%\RvtDevHarness\mcp` — fails closed. Accurate, not obvious. | — | optional parenthetical. |
| N6 | note | `docs\agent-loop-design.md:44-46` | "preflight does not refuse `System.IO.File`" — matches CLAUDE.md's preflight list; not separately probed. | — | none. |

## Reproduced verification

1. `dotnet build src\RvtDevHarness.Mcp\RvtDevHarness.Mcp.csproj -c Debug` → `0 Warning(s)` / `0 Error(s)`.
2. `pwsh -File scripts\run-unit-tests.ps1` → `Passed!  - Failed:     0, Passed:  1016, Skipped:     0, Total:  1016, Duration: 56 s - RvtDevHarness.Tests.Unit.dll (net8.0)`, EXIT 0 (1010 baseline + 6 WP-0.3 tests).
3. §7.3 frontmatter snippet → `frontmatter OK`; `git diff -U0` hunks at 379/381/407/445 — nothing in lines 1-5.
4. Greps: `allowedRepos` 5; `injected as the` 0; `No tool takes a .repo. argument` 1; `| pending |` 7 (any "pending" 7); `## 21. Agent-loop hardening pointer` 1.
5. `dotnet run --project src\RvtDevHarness.Cli -- skill show` → EXIT 0, 499 lines, frontmatter first, all 3 new blocks present.
6. Repo and user-level `SKILL.md`: SHA256 both `51F3580E8262620FF4FD4CE5FBAB16351037DB5F8FC2BCDCC3F5573450C390E2`; `fc /b` → "no differences encountered".
7. User-level design doc: 22 `^## ` headings (§1-§21 + References); §21 at :1310 is the last block; §20.7 table rows 1-7 intact (last :1308). Not under VCS, so append-only is inferred from the heading list, not proven.

## Conformance

§5.1a/b/c, §5.3, §5.4, §5.5 verbatim at prescribed positions; §5.2 verbatim (position N3). Phases table has no "pending". `.mcp.json` no diff. Other diffs in the tree are WP-0.3's. Verified true: exit 7 (`ExitCodes.UsageOrConfig = 7`, `Program.cs:38-43`); `AllowedReposKey` (`RepoPolicy.cs:30`); no `allowedRepos` in `src\RvtDevHarness.Cli` and the install-mcp merge preserves other keys (`InstallMcpCommand.cs:367-383`); stdio unchecked (`Program.cs:58-60`) and still parses `--repo`; non-fully-qualified entries skipped (`RepoPolicy.cs:108`); `HarnessToolArgs.cs:192-195`, `HotReloadConfig.cs:150-163` citations exact.

## Rail probes

Docs-only; no rail code touched. Docs do not attribute any human-only action to a tool (`install-mcp` explicitly does not edit `allowedRepos` — true). Shim untouched.

## Spec quality notes

1. §5.1c written from the strategy invariant list rather than WP-0.3's spec table produced F1/F2; WP-0.3 §5.1 already held the exact attributes and the 4096-char tail.
2. "(lands with WP-0.3)" in a shipped heading needs an owner to strip it (N2).
3. H0 table: H0.6 contradicts §7.3 (F3). Missing precondition: since WP-0.2a the ribbon toggle's `serve` exits 7 unless the human first adds the repo to `allowedRepos`; add a setup row before H0.1 ("hand-edit `allowedRepos`; rebuild Mcp, `install-mcp`, toggle OFF/ON"). Otherwise the 7 rows cover strategy §4's H0 list.
4. Register rows should have been checked against WP-0.1 N3 and WP-0.2b's re-audit residual (F4).
5. §5.2 anchor "line ~319" was ambiguous: the `.mcp.json.` sentence ends mid-line.

## Re-audit after Amendment A1 (same auditor, 2026-11-06)

**Verdict: PASS.** F1–F4, N1, N2 closed; spec note 3 (H0.0 setup row) closed. Nothing new above note level.

- Items 1–6 present verbatim. Item 6 was adapted to avoid nested parentheses inside "(exit **7**, …)": `SKILL.md:383` reads "stderr names the file, or, for the reparse-point and could-not-be-inspected refusals, the offending path)". The meaning is unchanged (note only).
- Envelope text vs the current tree (WP-0.3 amended):
  - `stdoutTail` is set only when `stdoutTruncated` (`CliToolRunner.cs`) — matches "when `stdout` itself was cut".
  - `truncated = textTruncated || stdoutTruncated` — matches.
  - `CapUtf8` backs off a trailing high surrogate and `Tail` skips a leading low surrogate — matches "never splitting a character". Note: the tail can be 4095 characters when it starts on a surrogate pair, which is immaterial.
  - `stderr` and per-tool extras are uncapped — matches.
  - Annotations: all 11 `HarnessTools.cs` attributes and the WP-0.3 audit wire table agree with the text (4 readOnly, eval/run destructive, other 5 `destructiveHint: false`, preview_clear idempotent, all `openWorldHint: false`).
  - No divergence remains.
- Register: 3 rows restated per item 4, 2 appended per item 5; the `^- ` count in §4 is 11.
- Reproduced:
  - Frontmatter snippet: `frontmatter OK`. `git diff -U0` hunks at 379/381/407/445; nothing in lines 1–5.
  - `skill show`: EXIT 0, 504 lines, one `## Tool result envelope` heading.
  - Mcp build: `0 Warning(s)` / `0 Error(s)`.
  - Greps: `lands with WP-0.3` 0; `last 4096 characters` 1; `allowedRepos` 5; `No tool takes a .repo. argument` 1; `injected as the` 0; `| pending |` 8; register `^- ` 11.
  - Both `SKILL.md` copies: SHA256 `773A9452377580B330442355B826462DF8D6811684CDF52CE1007D64F8A27FEC`.
  - User-level design doc: still 22 `^## ` headings.
- Scope: §4 paths are `SKILL.md` +33/-2, `BridgeOptions.cs` and `README.md` unchanged since the first audit (6 and 7 lines), `.mcp.json` has no diff. `docs\agent-loop-design.md` is still untracked. The remaining tree diffs belong to WP-0.3.
- Unit suite not re-run (docs-only amendment, not in the coordinator's list).
