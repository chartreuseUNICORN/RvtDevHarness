# WP-MV.5 - Docs and human live-verification checklist for Revit 2023/2026/2027

## 1. Objective
Bring every current-state document in line with "Revit 2023-2027 supported" and hand the human a live-verification checklist (`hv-session.md`), changing no code.

## 2. Plan items covered
Phase MV (`.claude\worklog\execution-strategy.md` "### Phase MV", ~L439) docs + HV checklist; cozy-splashing-mccarthy.md WP-MV.5 and Verification section. Facts: RS-16, RS-17, audits MV.1/MV.2/MV.4 (n5: R23/R26/R27 compile-verified only), WP-MV.4 "Deferred to live 2027".

## 3. Analog
`docs\h1-verification-guide.md` (row table + results columns + stash step) for the checklist's shape; `docs\agent-loop-design.md` section "Live verification" tables for results columns. Docs-only, so no code analog. If `mattpocock-skills:writing-for-agents` is available, load it before editing CLAUDE.md / SKILL.md; if not, skip.

## 4. Files
| path | new/modify | what changes |
|---|---|---|
| CLAUDE.md | modify | L83 note, L88-L99 build commands + definition of done + two rules |
| .claude\skills\rvtharness\SKILL.md | modify | L377 token line, L388-L389 range/TFM, L589-L590 verified matrix |
| README.md | modify | L36 shim line, L198-L207 verified matrix + ExternalCommandData sentence |
| templates\README.md | modify | L161-L166 token table, L177-L180 worked expansion, L190 configuration list |
| .claude\worklog\hv-session.md | new | human checklist + results table |
| C:\Users\mattycakes\.claude\docs\revit-hot-reload-design.md | modify (OUTSIDE the repo) | L38 goal line, L500 + L514 version text, new section "22. Multi-version (Phase MV)" at the end with a PENDING log |

Nothing else may be touched. Before editing, run `C:\Users\mattycakes\.local\bin\graphify.exe query "where are supported Revit versions and the definition of done stated"` (skip if no shell).

## 5. Prescribed changes

### 5.1 CLAUDE.md
1. L83: `needs a live Revit 2024 and a` stays (Tests.Revit stays 2024-only); append nothing.
2. L88-L89 replace "`-c "Debug R24"` (net48) or `-c "Debug R25"` (net8)" with:
   `-c "Debug R23"`/`"Debug R24"` (net48), `"Debug R25"`/`"Debug R26"` (net8.0-windows) or `"Debug R27"` (net10.0-windows)`. Keep "The `.sln` has no `Debug R24` configuration" but rewrite as "The `.sln` has no `Debug R2x` configuration".
3. L91-L92 Core example: `-c "Debug R24"` / `-c "Debug R27"`.
4. Replace the whole L95-L99 bullet's first clause. New text:
   `- Definition of done for any change: `pwsh -File scripts\build-matrix.ps1` green (Shim, Core and Sample for R23-R27, plus the shim zero-dependency bin allow-list; Sample R23/R27 rows may print SKIPPED only if the Sample csproj lacks them), `scripts\run-unit-tests.ps1` green, `tests\RvtDevHarness.Tests.Revit` builds (it stays 2024-only); behavior that needs live Revit is listed explicitly for the human ...` (keep the remainder of the sentence from "the design doc keeps a live-verification log" to "unit suite." unchanged).
5. Add two bullets right after it:
   - `Supported Revit years: 2023, 2024 (net48), 2025, 2026 (net8.0-windows), 2027 (net10.0-windows). 2027 is build + unit tests only until Revit 2027 is installed (live checks: `.claude\worklog\hv-session.md`); 2019-2022 are not supported. The plain `Debug`/`Release` configuration means Revit 2024.`
   - `Revit 2023 has a 32-bit ElementId: for any `ElementId.Value` or `long` constructor use an `#if R23` branch (`IntegerValue` / `int` ctor) and leave the other years' lines unchanged.`
6. Do not edit L156 ("hung Revit 2025", dated incident) or the safety-rails section.

### 5.2 SKILL.md (frontmatter lines 1-~10 must not be touched; keep `---` fences and keys)
1. L377: `` `{tfm}`→`net48`/`net8.0-windows` `` becomes `` `{tfm}`→`net48` (2023/2024), `net8.0-windows` (2025/2026), `net10.0-windows` (2027) ``.
2. L388-L389: keep "Supported years 2019–2099" only if `src\RvtDevHarness.Protocol\RevitVersionMap.cs` still accepts it (engineer reads it); add "(tested: 2023-2027)". Example flag `--revit-version 2024`/`2025` unchanged.
3. L589-L590 replace with: `- Verified matrix: Revit 2024 (net48) and 2025 (net8) live-proven for the run loop; 2023, 2026 and 2027 build clean and are unit-tested, live verification pending (`.claude\worklog\hv-session.md`); 2027 is net10.0-windows. Query/eval, HTTP, gate and guard: design §18.`
4. L17, L20 ("Revit 2025+" = net8+), L60-61, L165, L185, L316 stay.

### 5.3 README.md
1. L36: `net48 (Revit 2019–2024) / net8 (Revit 2025+)` becomes `net48 (Revit 2023-2024) / net8.0-windows (2025-2026) / net10.0-windows (2027)`.
2. Table L200-L204: add rows 2023 (net48, "Builds clean (`Debug R23`, 32-bit ElementId `#if R23` branch); not live-tested - see `.claude\worklog\hv-session.md`"), keep 2026 row but reword status "Builds clean, live pending (hv-session.md)", add 2027 row (net10.0-windows, "Builds clean, unit-tested; live verification deferred until Revit 2027 is installed"). Retitle the heading `## Verified matrix (live, 2026-07-23)` to `## Verified matrix (2024/2025 live 2026-07-23; others build-only)`.
3. L206: "verified on 2024 and 2025" unchanged.
4. L129 ("net48 + net8") -> "net48 + net8 + net10". L157/L164/L168 (Tests.Revit, 2024-only) unchanged.
5. Add under the matrix one sentence: "Run `pwsh -File scripts\build-matrix.ps1` to build every supported year."

### 5.4 templates\README.md
1. L161-L164 table: header columns stay (2024, 2025 examples); add one line below the table: "`{tfm}` is `net10.0-windows` for 2027."
2. L166: `Supported year range: **2019–2099** (`≤2024` → `net48`, `≥2025` → `net8.0-windows`)` becomes `(`≤2024` → `net48`, `2025`-`2026` → `net8.0-windows`, `≥2027` → `net10.0-windows`)` - first confirm against `RevitVersionMap.cs` TfmFor; use its real boundaries.
3. L177-L180: append a third bullet `**Revit 2027** -> `Debug R27`; `.../bin/Debug R27/net10.0-windows/YourAddin.dll``.
4. L190: `Debug R24` (net48) / `Debug R25`, `Debug R26` (net8.0-windows)` becomes `Debug R23`, `Debug R24` (net48) / `Debug R25`, `Debug R26` (net8.0-windows) / `Debug R27` (net10.0-windows)`. L192 add "(2025+)" stays.
5. L271 "Newtonsoft on Revit 2024" unchanged.

### 5.5 Design doc (outside repo; only these edits)
1. L38 `(net48 / Revit 2019–2024 and .NET 8 / Revit 2025+)` -> `(net48 / Revit 2023-2024, .NET 8 / Revit 2025-2026, .NET 10 / Revit 2027)`. L500 `Debug R24/R25/R26` -> `Debug R23-R27 -> net48 / net8.0-windows / net10.0-windows`. L514 `net48 (R2019–24) / net8 (R2025+)` -> `net48 (R2023-24) / net8 (R2025-26) / net10 (R2027)`.
2. Append at end of file (after §21) `## 22. Multi-version (Phase MV)`: one paragraph (years, TFM map, 2023 ElementId `#if R23`, build-matrix + allow-list, install-shim legacy layout only 2024, shim `.addin` unchanged - RS-17) plus a live-verification table `| # | Check | Revit 2023 | Revit 2026 | Revit 2027 | Notes |` whose rows copy hv-session.md rows and whose cells all read `PENDING`, and the pointer line "Checklist and results: `RvtDevHarness\.claude\worklog\hv-session.md`".
3. Leave §6-§8 historical text, §20.7 and every dated log alone.

### 5.6 hv-session.md (new, <= 90 lines)
Heading, status line "PENDING - human-run", preamble: Revit closed before every `install-shim`; agent never launches Revit; do the add-in manifest stash first (skill section "Add-in manifest stash", `$env:APPDATA\Autodesk\Revit\Addins\<V>\_inactive\`, move `.addin` FILES only, keep `RvtDevHarness.Shim.addin`, restore at the end); use a disposable, never-saved model. Build with `pwsh -File scripts\build-matrix.ps1`, then `rvtharness install-shim --revit-version <V>`.
Table A (run for 2023 and 2026, columns `# | Check | Expected | R2023 | R2026`):
1. install-shim `<V>` (Revit closed), start Revit, approve dialog - ribbon appears.
2. `rvtharness status` - shows Revit `<V>`, shim version, core line.
3. `query "doc.Title"` gate closed - exit 0.
4. `eval --transaction ...` gate closed - exit 8; after human "Open Gate" - OK.
5. `reload-core` - exit 0, `alcLeaks` recorded (2026 net8: record value; 2023: 0).
6. `preview` of a wall - DC3D overlay, options bar attaches, Accept and Reject both work.
7. Save blocked (Ctrl+S "file not saved") until human clicks "Allow Save/Sync".
8. R23 only: preview whose change set touches `ChangeSetCapture` - no "GetElement failed" Notes in the result or shim log.
9. R23 only: snippet containing `#if R23` runs on 2023 (`rvtharness eval` with a snippet that returns "r23" under `#if R23`, "other" otherwise).
10. 2023: options bar attach (AdWindows 2023) - log line "Preview options bar attached", else ribbon fallback noted.
Table B (Revit 2027, deferred; copy the 6 items from WP-MV.4 section "Deferred to live 2027" verbatim, with RS-17 refs) plus rows 1-7 above for 2027.
Results table: `| Date | Revit | Row | Result | Notes (pid, log excerpt) |`, empty.

## 6. Tests
No test files change. Red case: none applicable (docs). Existing guard: `SkillCommandTests` uses a fixture, so it does NOT protect SKILL.md; the frontmatter check in section 7 is manual.

## 7. Verification (absolute paths; repo root `C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness`)
1. Frontmatter: `Read` lines 1-10 of SKILL.md, confirm `---` fences and `name:`/`description:` keys intact, unchanged in `git diff`. Then run the CLI verb that prints it: `dotnet run --project C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Cli\RvtDevHarness.Cli.csproj -c Debug -- skill` (verb `skill`, `SkillCommand.cs:23`); report whether it succeeds (exit 0) and, if it reads a deployed copy rather than the repo file, say so.
2. Grep (the DONE grep, consistent with 5.1): `both shim TFMs` and `both Core TFMs` in CLAUDE.md, .claude\skills\rvtharness\SKILL.md, README.md, templates\README.md -> no match. Grep `build-matrix.ps1` in CLAUDE.md -> 1+ match. Grep `Debug R27` in CLAUDE.md, README.md, templates\README.md -> match each. Grep `R2019|2019–2024|Revit 2019` in README.md -> no match. (`docs\change-preview-design.md:562` "both shim TFMs" is a dated phase text and is deliberately left; do not include docs\ in this grep.)
3. `Test-Path C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\.claude\worklog\hv-session.md` -> True; `Grep` `PENDING` in the design doc -> new section present.
4. `pwsh -File C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\run-unit-tests.ps1` -> green (guards against accidental code edits only).
5. `git status --short` limited to the Files table paths shows only those; no `.cs/.csproj/.ps1` appears from this WP.
6. `C:\Users\mattycakes\.local\bin\graphify.exe update .`
Live behaviour is the human's (hv-session.md); not runnable here.

## 8. Boundaries
- Docs only: no `.cs`, `.csproj`, `.ps1` edits. Do not edit `.claude\worklog` historical files (plan, audits, research, other WP specs, execution-strategy).
- Forbidden git: `git stash`, `git reset`, `git checkout -- <path>`/`git restore`, `git clean`, `git switch`/`git checkout <branch>`, `git commit`, `git add`. Do not touch Revit. Do the work yourself; spawn no agents.
- Sibling under audit, do not touch, attribute diffs to it (WP-MV.3): `src\RvtDevHarness.Cli\Snippets\DotnetBuildSnippetCompiler.cs`, `templates\Snippet.csproj.template`, `samples\**`, `tests\h1-fixtures\**`, `tests\RvtDevHarness.Tests.Unit\DotnetBuildSnippetCompilerTests.cs`, `tests\RvtDevHarness.Tests.Unit\RevitVersionListDriftTests.cs`.
- Safety rails in scope: documentation must not soften them. Keep the CLAUDE.md "Safety rails ... (do not weaken)" section byte-identical; the HV checklist must state the gate is opened only by the human and the agent never launches Revit or runs `install-shim` with Revit open. No doc may suggest `install-shim` with Revit open, or the plain `Debug` build as a source for any year but 2024.
- Threat-model (doc-induced misuse): (a) plain `Debug` shim installed into 2023/2025+ - covered by the "plain Debug means 2024" rule; (b) 2027 treated as live-proven - covered by the "build + unit tests only" wording in every table; (c) agent runs hv rows itself - covered by the "human-run" header; (d) stashing a bare `*.addin` glob - covered by "FILES only" in the preamble.
- Historical text left unchanged (grep hits): worklog/audits/research; README L202-L203 dated rows (kept, only matrix rows added); CLAUDE.md L83, L156; SKILL.md L17-L20, L60-61, L165, L185, L316, L403-L416; templates\README.md L163-L164 example columns, L259, L271, L302; `docs\h1-verification-guide.md` and `docs\h1-verification-fixtures.md` (dated H1 procedure for 2024/2025 runs); `docs\agent-loop-design.md`, `docs\change-preview-design.md` (dated phase records); `revit-hot-reload-plan.md` (original plan); `templates\agent-pack\**` (consumer guidance on net48 vs net8, not harness support claims; decision: unchanged); CONNECTIONS.md (no version claims); design doc §6-§20 historical text.

## 9. Done
1. The 5.1-5.5 replacements are present (Grep checks in section 7.2 pass), CLAUDE.md contains the "plain Debug/Release means Revit 2024" and `#if R23` ElementId rules.
2. SKILL.md frontmatter byte-identical (git diff shows no change in lines 1-10) and `rvtharness skill` result reported.
3. `hv-session.md` exists with Table A, Table B (6 deferred items), results table, stash reminder.
4. Design doc has section 22 with PENDING rows and pointer; no other design-doc lines changed except L38/L500/L514.
5. Unit suite green; `git status` within the Files table shows only these six files; no sibling file touched.
6. The report lists every grep hit changed and every hit left, as in 5 and 8.

## 10. Research gaps
none (the 2027 live items are already `UNVERIFIED` in RS-17 and are carried into hv-session.md, not decided here). Open for the engineer to confirm by reading, not guess: the accepted year range and TFM boundaries in `RevitVersionMap.cs` (5.2.2, 5.4.2).
