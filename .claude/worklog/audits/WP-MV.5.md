# Audit WP-MV.5 - Docs + HV checklist for Revit 2023/2026/2027

Auditor: fresh-context auditor, 2026-11-19. Branch `feat/multi-version-support` (HEAD 5c65494 + unstaged work).
Spec: `.claude\worklog\wp\WP-MV.5.md` + amendments A1 (agent-pack lists, repo SKILL.md L20) and A2
(revit-csharp-addin frontmatter + versions.md 2023/2027 sections from RS-16/RS-17 only).

## Verdict: PASS

No blocker or major findings. Every prescribed replacement is present and matches the code that landed. The
safety-rails section is byte-identical, the frontmatter of all three SKILL.md files parses, and the checklist is
complete. Six minors and four notes follow. Most are leftover stale wording outside the Files table, plus a
"supported years" wording conflict that the spec itself prescribed.

## Findings

| id | sev | file:line | what is wrong | failure scenario | minimal fix |
|---|---|---|---|---|---|
| F1 | minor | `.claude\skills\rvtharness\SKILL.md:388`, `templates\README.md:168` vs `CLAUDE.md:104` | SKILL.md and templates\README.md say "Supported years 2019–2099" while CLAUDE.md now says "2019-2022 are not supported". 2019-2099 is the token-expansion range of `RevitVersionMap` (`MinSupportedYear=2019`), not harness support: there is no R19-R22 shim config, and the legacy layout is 2024-only (`InstallShimCommand.cs:322`). Prescribed by spec 5.2.2/5.4.2. | An agent reads SKILL.md, believes 2022 is supported and runs `install-shim --revit-version 2022`. It gets "No RvtDevHarness.Shim.dll ... Build it first: -c "Debug R22"", a configuration that does not exist. | Reword both to "Accepted year range (token expansion): 2019–2099; supported and tested: 2023-2027". |
| F2 | minor | `.claude\agents\software-engineer.md:16` | A live agent instruction still says "Per CLAUDE.md the usual set is: both shim TFMs (`-c "Debug R24"` / `"Debug R25"`), both Core TFMs ...". CLAUDE.md no longer says that. The file is not in the Files table, so this is a spec gap, not an engineer error. | An SE follows its profile on a WP whose Verification section is thin and builds R24/R25 only. It misses an R23 `#if` break or a net10 break that build-matrix would catch. | Replace with "Per CLAUDE.md: `pwsh -File scripts\build-matrix.ps1` (Shim, Core, Sample R23-R27 + allow-list), Mcp and CLI builds, ...". |
| F3 | minor | `templates\agent-pack\README.md:4`, `:52`; `templates\agent-pack\agents\revit-addin-developer.md:3` | The consumer pack's index and agent description still say "net48 for Revit 2024, net8 for Revit 2025+" and "Revit 2024 (net48) and 2025+ (net8)", and the index still describes versions.md as "Revit 2024 versus 2025+ differences". A1/A2 updated versions.md to 2023-2027 with net10 for 2027, so the pack is now half-updated. | A consumer repo installs the pack. The agent-routing description tells the model that 2027 is net8, which contradicts `revit-csharp-addin`. | Update the three strings to "net48 for 2023/2024, net8 for 2025/2026, net10 for 2027" and the versions.md row to "Revit 2023-2027 differences". |
| F4 | minor | `templates\agent-pack\skills\revit-csharp-addin\references\versions.md:42` | The evidence label reads "`[code]` (reflection of the installed `RevitAPI.xml` files)". RS-16 L52-L54 grepped the XML doc files for member-name counts and did no reflection. Per `revit-api` SKILL.md:95, `[code]` means DLL reflection or the generated reference, and `[doc]` means an Autodesk XML remark. | A reader over-trusts the evidence level and thinks the DLL was reflected. | Change to "`[code]` (member names grepped from the installed `RevitAPI.xml` doc files, RS-16 Q3)". |
| F5 | minor | `.claude\worklog\hv-session.md:22`, `:24`, `:26`, `:27` | Rows 4, 6, 8 and 9 give no runnable command (`eval --transaction ...`, "`preview` of a wall", "preview whose change set touches ChangeSetCapture"), so the human must invent snippets. Row 8 does not say what kind of preview exercises the R23 branch at `ChangeSetCapture.cs:445/483`. Nothing tells the human that the SnippetWrapper R23 branch (`#if R23` in `__Failures`) only executes when the preview posts a failure or warning. | The human runs a preview that posts no failure, and the row "passes" without ever executing the `IntegerValue` line. The branch is still compile-proven on 2023, which is the main risk. | Add concrete commands. For example, row 6: `rvtharness preview "<create one wall>" --transaction "hv wall"`. Add a row 8a: create two overlapping walls (posts a warning) and expect the warning's element ids in the result. |
| F6 | minor | `C:\Users\mattycakes\.claude\docs\revit-hot-reload-design.md` §22 row 1 | "`install-shim <V>`" is not real syntax: `--revit-version` is required (`InstallShimCommand.cs:42`). hv-session.md row 1 has it right. | Copying the command from the design doc gives exit 7. | Change it to "`install-shim --revit-version <V>`". |
| N1 | note | `templates\README.md:196`, `.claude\skills\rvtharness\SKILL.md:416`, `templates\agent-pack\skills\rvtharness\SKILL.md:220-223`, `templates\agent-pack\skills\verify-before-done\SKILL.md:17` | "net8 (2025+)" labels remain (EnableDynamicLoading, payload semantics, and "for example net48 / net8 2025+"). Behaviour is the same on net10 (the Sample sets EnableDynamicLoading on 2027 too), so these are imprecise, not wrong. Spec 5.2.4/§8 deliberately left SKILL.md L403-416 and templates L192. | none in practice | Optional: change to "net8+ (2025+)". |
| N2 | note | `versions.md` 2023/2027 bullets | "`2023.0.*` resolves to `2023.0.1`" and "`2027.0.*` currently resolves to `2027.0.20`" are stated without qualification. The version index is verified (RS-16 L42), but RS-16 L44/L110 mark the NuGet floating rule UNVERIFIED. | none in practice | Optional: add "(per the NuGet index on 2026-11-19)". |
| N3 | note | `.claude\skills\rvtharness\SKILL.md:21`, `:377` | The replacement lines run to about 150 characters, breaking the file's ~105-character wrap. Cosmetic. | none | Rewrap the lines. |
| N4 | note | spec §7.1 | The spec's command `... -- skill` exits 7 (`Usage: rvtharness skill show|install <sourceFile> [--path P]`). The correct verb is `skill show`, which exits 0 and prints the repo file: 591 lines, the same count as the repo SKILL.md, resolved via `<repo>\.claude\skills\rvtharness\SKILL.md`. It is not a deployed copy. | n/a | Spec correction (see the spec quality notes below). |

## Check-by-check evidence

### 1. Factual claims vs code
- TFM map: `RevitVersionMap.TfmFor` (`RevitVersionMap.cs:24-30`) returns net48 for years up to 2024, net8.0-windows up to 2026 and net10.0-windows after that, with min/max 2019/2099. This matches CLAUDE.md, README L36, templates\README L166-168, the token lines in both rvtharness SKILL.md files, and design doc L38/L500/L514/§22.
- Configurations: the Shim, Core and Sample csproj files all declare `Debug;Release;Debug R23;Debug R24;Debug R25;Debug R26;Debug R27`. The Shim's `RevitVersion` falls back to 2024 for plain Debug/Release (`Shim.csproj:13`), so "plain Debug/Release means Revit 2024" is correct. The `.sln` has 0 `Debug R2` hits, so "The .sln has no Debug R2x configuration" is correct.
- Install layout: `InstallShimCommand.cs:322` reads `var allowLegacyLayout = revitVersion == "2024";`, so the docs' "plain Debug (legacy) layout for 2024 only" is correct.
- build-matrix.ps1 builds Shim/Core/Sample for 2023..2027 with `-p:SkipAddinDeploy=true`, checks the shim bin allow-list, records SKIPPED when a csproj lacks the configuration, and exits 0/1/2. This matches the CLAUDE.md DoD wording. The Sample now declares R23/R27 (sibling WP-MV.3), so the SKIPPED clause is conditional and accurate.
- `#if R23` rule: matches `ChangeSetCapture.cs:445,483`, `PreviewDecisions.cs:449`, `PreviewSandbox.cs:356`, `PySandbox.cs:934` and the SnippetWrapper preview `__Failures` branch.
- The project-setup.md skeleton matches `samples\...SampleAddin.csproj` (R23/R27 RevitVersion lines; 2027 is net10 + R27 + EnableDynamicLoading).
- Reproduced:
  - `pwsh -File scripts\build-matrix.ps1 -Years 2023,2027 -Projects Shim` -> `Shim Debug R23 OK`, `Shim Debug R27 OK`, `build-matrix: 2 built, 0 skipped, 0 failed`, exit 0 (0 Warning(s) 0 Error(s) each).
  - `dotnet run --project src\RvtDevHarness.Cli\RvtDevHarness.Cli.csproj -c Debug -- skill` -> exit 7, `Usage: rvtharness skill show|install <sourceFile> [--path P]`.
  - `... -- skill show` -> exit 0, 591 lines (the same as the repo `.claude\skills\rvtharness\SKILL.md`), and the output contains "Supported years 2019–2099 (tested: 2023-2027)".

### 2. Frontmatter
PyYAML `safe_load` of each frontmatter block:
- `.claude\skills\rvtharness\SKILL.md` -> keys `['description','name']`, name=rvtharness, description 331 chars. Frontmatter unchanged (the first hunk is @@ -20).
- `templates\agent-pack\skills\rvtharness\SKILL.md` -> keys ok, name=rvtharness, description 722 chars. Unchanged (the only hunk is @@ -178).
- `templates\agent-pack\skills\revit-csharp-addin\SKILL.md` -> keys ok, name=revit-csharp-addin, description 712 chars (< 1024) after the A2 edit, with no stray `: ` problem.
- Repo vs agent-pack rvtharness SKILL.md: both state `{tfm}` -> net48 (2023/2024), net8.0-windows (2025/2026), net10.0-windows (2027), so they do not contradict each other. The agent-pack copy makes no year-range or verified-matrix claim.

### 3. versions.md traceability
| claim | source |
|---|---|
| 2023 ElementId: IntegerValue + ctor(int), no Value, no ctor(long) | RS-16 L52 |
| 2026 has Value + ctor(long), no IntegerValue | RS-16 L53-L54 |
| `2023.0.*` -> 2023.0.1 (net48) | RS-16 L31, L42, L44 (rule UNVERIFIED, N2) |
| 2023 has no ManifestSettings | RS-16 L70, RS-17 L55 |
| DC3D, ForgeTypeId, GetDataType, App doc events, Idling in 2023 | RS-16 L55, L57, L58, L59, L60 |
| 2023/2024 net48; 2025/2026 net8; 2027 .NET 10; Autodesk TFM not found | RS-16 L29-L31, L34-L36, L111 |
| `2027.0.*` -> 2027.0.20, `net10.0-windows7.0` | RS-16 L33, L44 |
| BinaryFormatter throws on .NET 9+; 2026 runtimeconfig switch; 2027 UNVERIFIED | RS-16 L82-L83, RS-17 L92 |
| all-users folder moved to Program Files | RS-16 L73, RS-17 L28 |
| per-user locations still work; exact path string live-unverified | RS-17 L27, L30 |
| 2027 sample uses ClientId, omits VendorId; AddInId acceptance UNVERIFIED | RS-17 L61-L62 |
Every fact traces to RS-16 or RS-17, and no 2027 claim is overstated as live: every 2027 runtime item is marked UNVERIFIED. The only labelling issue is F4.

### 4. hv-session.md
- The file is 49 lines (within the 90-line limit) and its status reads "PENDING - human-run". It states that the agent never launches Revit, never opens the gate (human only) and never runs install-shim with Revit open. It says to close Revit before every install-shim and to use a disposable model that is never saved. The manifest-stash step names `$env:APPDATA\Autodesk\Revit\Addins\<V>\_inactive\`, moves FILES only, keeps `RvtDevHarness.Shim.addin` and restores at the end. It says the plain Debug build is for 2024 only.
- Table A rows 1-10 match spec 5.6 and the plan's manual list for R23 and R26. Row 8 (ChangeSetCapture, R23) and row 6 (a preview on 2023, which compiles the SnippetWrapper R23 branch) are present.
- Table B: all 6 WP-MV.4 "Deferred to live 2027" items are present as faithful copies (B1-B6; B5 is correctly flagged as a 2023 check), plus "run rows 1-7 for 2027". The results table is present and empty.
- CLI verbs and flags verified: `install-shim --revit-version` (`InstallShimCommand.cs:33,42`), `status`, `query`, `eval --transaction` (`SnippetPlumbing.cs:57-58`), `reload-core` (`ReloadCoreCommand.cs`) and `preview` (`PreviewCommand.cs`, needs `--transaction`). The expected strings exist: "GetElement failed" (`ChangeSetCapture.cs:459`) and "Preview options bar attached under the ribbon." (`PreviewOptionsBar.cs:347`). alcLeaks is 0 on net48 (`CoreHost.cs:648-661` returns 0 outside `#if NET`). The gate-closed eval exit 8 matches SKILL.md L174-178. Runnability gaps: F5.

### 5. Historical records / rails
- The CLAUDE.md safety-rails section ("## Safety rails the harness enforces" up to "## Session ownership", 49 lines) has the same sha256 at HEAD and in the working tree (`a590b710...3f20`), so it is byte-identical.
- `git status` shows no tracked `.claude\worklog` file modified; the only new file from this WP is `hv-session.md`. The dated 2024/2025 README rows are unchanged; the heading retitle and the 2026 row reword were prescribed. CLAUDE.md L83/L156 are unchanged.
- The design doc diff against `design-before.md` changes only L38, L500 and L514 and appends §22 (36 insertions, 3 deletions). No dated log was touched.
- Touched-file set, excluding sibling WP-MV.3 paths and other worklog files: exactly the 8 repo docs listed in the brief. This WP changed no `.cs`, `.csproj` or `.ps1` file.

### 6. Stale-wording grep
`git grep -nI -E "both shim TFMs|both Core TFMs|R24/R25|net8 for 2025\+|2025\+|2019–2024|Revit 2019|R2019"`, excluding `.claude\worklog`, graphify-out and bin/obj:
- Live claims left over (reported as findings): `.claude\agents\software-engineer.md:16` (F2); `templates\agent-pack\README.md:4,52` and `templates\agent-pack\agents\revit-addin-developer.md:3` (F3); `templates\README.md:196`, SKILL.md:416, agent-pack rvtharness SKILL.md:223 and verify-before-done SKILL.md:17 (N1).
- Historical or correct in context (left as is):
  - `docs\agent-loop-design.md:816`: a dated build log.
  - `docs\change-preview-design.md:562`: a dated phase DoD, which the spec excludes.
  - `revit-hot-reload-plan.md:9-10`: the original plan.
  - `scripts\h1\Invoke-H1Closeout.ps1:14`: "C5 on 2025+" is a net8/ALC-only segment, which is still true.
  - `InstallShimCommand.cs:268`, `LoaderAlc.cs:11`, `ProtocolBinder.cs:15`: code comments, and the ALC path is indeed 2025+.
  - SKILL.md:20, "Revit 2025+: collectible ALC": correct.
  - pyrevit engines.md, "2025+ (.NET 8 / .NET 10)": correct.
  - revit-csharp-addin SKILL.md:67,106 and loading-and-dependencies.md:48: the Default ALC rule does apply from 2025 on.
- Spec 7.2 DONE greps:
  - `both shim TFMs` / `both Core TFMs` in the 4 named files: 0 hits.
  - `build-matrix.ps1` in CLAUDE.md: match (L95).
  - `Debug R27` in CLAUDE.md, README.md and templates\README.md: a match in each (README via the 2027 row).
  - `R2019|2019–2024|Revit 2019` in README.md: 0 hits.

### 7. Unit tests
`pwsh -File scripts\run-unit-tests.ps1` -> exit 0,
`Passed!  - Failed:     0, Passed:  2844, Skipped:     1, Total:  2845, Duration: 1 m 7 s - RvtDevHarness.Tests.Unit.dll (net8.0)`.
No MSB3027/MSB3021 contention was seen.

## Rail probes (doc-induced misuse, spec §8 threat model)
- (a) Plain Debug shim installed into 2023/2025+: every doc that names the plain configuration says it means 2024 (CLAUDE.md L104, project-setup.md, revit-csharp-addin SKILL.md:43-44, hv-session L13), and the code enforces it (`InstallShimCommand.cs:322`). No doc points a non-2024 year at `bin\Debug\net48` (grep: 0 hits).
- (b) 2027 treated as live-proven: the README 2027 row, SKILL.md L589-591, CLAUDE.md L103, design §22 and versions.md all say build and unit tests only, or UNVERIFIED. No overclaim found.
- (c) An agent runs the hv rows: the header reads "PENDING - human-run. No agent runs these rows". OK.
- (d) A bare `*.addin` glob: the text says "FILES (not a bare `*.addin` glob ...)". OK.
- install-shim with Revit open: no doc suggests it, and hv-session says to close Revit before every install. Gate: the checklist says "only the human clicks the gate toggle", and no doc implies a protocol path that opens the gate.

## Spec quality notes (for the PM)
1. The §7.1 command `-- skill` is a usage error (exit 7); the verb is `skill show`.
2. §5.1.5 ("2019-2022 are not supported") and §5.2.2/§5.4.2 ("Supported years 2019–2099") prescribe contradictory wording (F1). Distinguish "accepted by token expansion" from "supported".
3. The Files table and the §7.2 grep scope (4 files) missed `.claude\agents\software-engineer.md:16`, which still quotes the old CLAUDE.md DoD wording (F2). A change to the DoD wording should also grep `.claude\agents`.
4. §8 decided "templates\agent-pack\** unchanged". Amendments A1/A2 reversed that for five files and left the pack README and `revit-addin-developer.md` stale (F3). When reversing a scope decision, re-grep the whole subtree.
5. The §5.6 rows are terse summaries rather than runnable commands (F5). A human checklist should carry exact command lines and the condition that exercises each code branch, for example a preview that posts a warning to reach the SnippetWrapper R23 branch.

## Amendment A3 re-audit (F1-F6 fixes): PASS

Re-audited 2026-11-19 after commit 6d58500 (WP-MV.3). No Revit process was running (`Get-Process Revit` count=0), so the hv-session snippets could be compiled through the real CLI; each run stops at "No running Revit process found" (exit 2) after the build.

### (a) Findings closed
| id | status | evidence |
|---|---|---|
| F1 | closed | `.claude\skills\rvtharness\SKILL.md:390-391` and `templates\README.md:168-169` now read "Accepted years 2019–2099; supported and tested: 2023–2027 (2027 build + unit tests only)". This agrees with CLAUDE.md ("2019-2022 are not supported") and with `RevitVersionMap` Min/Max 2019/2099. SKILL.md L21/L378/L390-394 are rewrapped. |
| F2 | closed | `.claude\agents\software-engineer.md:16` now points at `pwsh -File scripts\build-matrix.ps1` (R23-R27 + allow-list). |
| F3 | closed | `templates\agent-pack\README.md:4,52`, `agents\revit-addin-developer.md` (description: "2023/2024 (net48), 2025/2026 (net8) and 2027 (net10)"; step 4 and the DoD list every configured TFM), `skills\verify-before-done\SKILL.md:17` and `project-setup.md:57` (`R23`-`R27` constants). |
| F4 | closed | `versions.md` label now reads "member names grepped from the installed `RevitAPI.xml` doc files, RS-16 Q3". |
| F5 | closed | hv-session.md was rewritten (61 lines) with concrete commands; verified in (b)/(c) below. |
| F6 | closed | Design doc §22 row 1 now reads `install-shim --revit-version <V>`, and a new row 8a was added. The design doc diff against `design-before.md` is still only L38/L500/L514 plus §22 (37 insertions, 3 deletions). |

### (b) hv-session.md command validity
- Verbs and flags checked against `SnippetPlumbing.Run` (`SnippetPlumbing.cs:44-60`):
  - The positional snippet must be `args[0]`; every row puts it first.
  - Value options for preview are `--file --using --transaction --label --pid --revit-version --timeout --port`; for query/eval they are the same minus `--label`. Flags are `--json` (all three verbs) and `--append` (preview only).
  - `query` refuses `--transaction`; no row passes it.
  - `preview` requires `--transaction`; rows 6 and 8a pass it.
  - `preview --clear` is handled by `PreviewCommand.Run` before snippet parsing.
  - Positional and `--file` are mutually exclusive; row 9 uses only `--file`.
- Wrapper semantics (`SnippetWrapper.AppendBody`):
  - A query with no `;` is treated as an expression, so `query "doc.Title"` becomes `result = (doc.Title);`.
  - The row 9 file contains `;`, so it is inserted verbatim. Indented `#if`/`#else`/`#endif` are legal C#.
  - `eval "result = doc.Title;" --transaction` wraps the body in a committed Transaction.
  - `DefaultUsings` includes `System.Linq` and `Autodesk.Revit.DB`, so `.Cast<Level>().First()` resolves.
- 2023 API (`C:\Program Files\Autodesk\Revit 2023\RevitAPI.xml`):
  - `M:Autodesk.Revit.DB.Wall.Create(Document,Curve,ElementId,System.Boolean)` is at L220706.
  - `Line.CreateBound(XYZ,XYZ)` has 1 hit and `FilteredElementCollector.OfClass(System.Type)` has 1 hit.
- The snippets match `docs\h1-verification-guide.md:292`, as the checklist claims.
- Compiled through the CLI exactly as the checklist pastes them (pwsh variables `$lvl`/`$w1`/`$w2`, `hv-r23.cs`):
  - 2023: row 9 query --file `Build OK`; row 8a preview `Build OK`; row 4 eval `Build OK`; row 3 query `Build OK`; row 6 preview with --label `Build OK`.
  - 2026: rows 9, 8a and 4 `Build OK`.
  - `preview --clear` passes argument parsing (it reaches discovery, exit 2).
  - The 2023 preview build compiling at all proves the wrapper's `#if R23` `IntegerValue` branch is active: `id.Value` does not exist in the 2023 API.
- `query --revit-version 2023` really defines R23. `DotnetBuildSnippetCompiler.Compile` uses `ExpandTokens("Debug R{rv}")` and therefore builds `Debug R23`, whose PropertyGroup adds `R23` (embedded project L136-138). A probe file `#if R23 / #error PROBE-R23-DEFINED / #endif / result = 1;` gave `Snippet.cs(24,20): error CS1029: #error: 'PROBE-R23-DEFINED'` for 2023 and `Build OK` for 2026. Row 9 is therefore meaningful.
- Row 8: `ChangeSetCapture.Find` (L445-455) uses the `int` ctor under R23 and emits "id outside the 32-bit range Revit 2023 supports" or "GetElement failed: ..."; `IsExcluded` (L483-487) uses `IntegerValue`. Both strings the row names exist.

### (c) Row 8a expected message
- The wrapper's `__Failures` adds `severity.ToString() + ": " + description + " [" + ids joined by "," + "]"`, using `id.IntegerValue` under R23. The preview body then sets `result = "ok (warnings: " + join(" | ") + ")"` when the commit succeeded with failures, or plain `ok` when there were none (`SnippetWrapper.cs:217`).
- `CommandInvoker` builds `Message` through `ResultSerializer.ToMessage`, which returns a string result unchanged (L38-40). `PreviewHandler` copies `invocation.Message` into `PreviewResultResponse.Message`, serialized as `"message"` (`Messages.cs`). The CLI prints it under "Message:", and `--json` prints the response.
- The expected text `ok (warnings: Warning: ... overlap ... [<id>,<id>])` therefore matches the format exactly (`FailureSeverity.Warning` prints as "Warning").
- The "plain ok = NOT EXERCISED" rule is correct. One caveat remains UNVERIFIED: that Revit 2023 posts the overlap warning for a collinear, fully contained second wall. The row already handles that outcome.

### (d) Stale or contradictory claims; frontmatter
- `git grep` for `both shim TFMs|both Core TFMs|net8 for (Revit )?2025\+|2025\+ \(net8\)|Supported years 2019|Supported year range|2019–2024|R2019` over `.claude\agents`, `.claude\skills`, `templates`, CLAUDE.md and README.md returned no hits.
- PyYAML (`uv run --no-project --with pyyaml python -I`) parsed all 6 touched frontmatters:
  - `.claude\skills\rvtharness\SKILL.md`: name/description (331).
  - agent-pack `rvtharness`: 722.
  - `revit-csharp-addin`: 712.
  - `revit-addin-developer`: description/disallowedTools/model/name/skills/tools (383).
  - `verify-before-done`: 449.
  - `.claude\agents\software-engineer.md`: description/disallowedTools/effort/model/name (269).
- `skill show` exited 0 and printed 594 lines, the same as the repo SKILL.md (594).
- The CLAUDE.md safety-rails section still hashes to `a590b710...3f20` (byte-identical).
- `pwsh -File scripts\run-unit-tests.ps1` exited 0: `Passed!  - Failed:     0, Passed:  2844, Skipped:     1, Total:  2845`.

### A3 notes (non-blocking)
- N5: hv-session row 9 says "prints "r23" ("other" on 2026)", but the command pins `--revit-version 2023` and the R2026 cell is `n.a.`. The parenthetical cannot be run as written. Either drop it, or add "(on 2026: same command with `--revit-version 2026` -> "other")" and make the R2026 cell PENDING.
- N6: `verify-before-done\SKILL.md:19` still says "the net48/net8 split". This is imprecise for net10, but the line is a pointer to `revit-csharp-addin`, which is correct.
- N1-N3 from the first pass are unchanged and remain notes.
