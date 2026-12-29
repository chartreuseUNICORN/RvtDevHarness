# WP-MV.4 - install-shim bin selection for 2023/2026/2027, H1 script year checks, manifest decision

## 1. Objective
Make `install-shim` select the right shim bin for Revit 2023/2026/2027 (closing the silent 2024-shim-into-2023 hazard), widen the H1 closeout script's year checks to 2023..2027, and record that the shim manifest is unchanged.

## 2. Plan items covered
Phase MV (`.claude\worklog\execution-strategy.md` "### Phase MV", ~L439): install-shim bin selection, H1 script year checks, manifest decision. Facts: RS-17 (Q2, Q4), RS-16.

## 3. Analog
`tests\RvtDevHarness.Tests.Unit\InstallShimCommandTests.cs` `SelectSource_*` tests (L358-L416, helper `MakeShimDir` L348) for tests; the existing `SelectVersionedSourceDir`/`MatchesVersion` for the code. Same pattern, fake dirs under `_tempDir`, no real `bin`.

## 4. Files
| path | new/modify | what changes |
|---|---|---|
| src\RvtDevHarness.Cli\Commands\InstallShimCommand.cs | modify | `allowLegacyLayout` only for "2024"; three doc comments updated |
| tests\RvtDevHarness.Tests.Unit\InstallShimCommandTests.cs | modify | add 5 `SelectSource_*` tests |
| scripts\h1\Invoke-H1Closeout.ps1 | modify | year regex 2023..2027; net8-only rows key on year >= 2025 |

Not modified (decisions): `scripts\h1\Set-H1Session.ps1` (it has NO year validation; L120 only defaults `$v` to '2024' for the journal path, which already works for any year - verified by reading the whole param block and helpers; leave untouched); `src\RvtDevHarness.Shim\RvtDevHarness.Shim.addin` (see 5.4). Construction sites: no new type, no default resolving to a user location; `new InstallShimCommand()` call sites unchanged.

## 5. Prescribed changes

### 5.1 InstallShimCommand.cs
1. L322, currently `var allowLegacyLayout = string.CompareOrdinal(revitVersion, "2024") <= 0;` becomes
   `var allowLegacyLayout = revitVersion == "2024";`
   Rationale: plain `Debug`/`Release` builds the shim against the 2024 API (csproj RevitVersion fallback = 2024, RS-17 Q4), so it is a valid source only for 2024.
2. Doc comments (replace the phrase "Revit <= 2024"/"Revit ≤ 2024" with "Revit 2024 only (the csproj's fallback year)"): the `ResolveSourceDir` summary (L266-L267, "for Revit ≤ 2024 only, the legacy plain ..."), the `SelectVersionedSourceDir` summary (L304, "for Revit ≤ 2024, the legacy ..."), and `MatchesVersion` summary (L346, "(Revit ≤ 2024)"). After the edit, no `≤ 2024` text remains in the file.
3. Hint (L323) is unchanged in code: `-c "Debug R{shortRv}"` already yields `Debug R23` / `Debug R27` through `ShortFor`. Do not change it. (RS-17 notes the 2027 hint was wrong only because csproj lacked a R27 configuration; WP-MV.2 adds it and WP-MV.1 makes `TfmFor("2027")` = `net10.0-windows`, so the printed hint plus expected path are now consistent.)
4. Error path unchanged: no survivor returns null with `detail` = "No RvtDevHarness.Shim.dll for Revit {V} ({tfm}) found under ... Build it first: {buildHint}  (or pass --source <dir>)." (L334-L335).
5. No other member changes. `TfmFor`/`ShortFor` are not edited (WP-MV.1).

### 5.2 Invoke-H1Closeout.ps1
Read each row first; generalize only where the row's purpose is "the net8 path". Style: keep the script's regex style.
1. L111: `'^20(24|25)$'` becomes `'^20(2[3-7])$'`; message `"unsupported Revit version '$ver' (2023 to 2027)."`. Keep `-and $Segment -ne 'Summary'`.
2. L110 message: `pass -RevitVersion 2024 or 2025.` becomes `pass -RevitVersion 2023..2027.`
3. L367 (Build, ShimProbe target, `$ver -eq '2025'`, `c = 'Debug R25'`): becomes `if ([int]$ver -ge 2025) { ... c = $cfg }` (`$cfg` is already `Debug R$yy`, L362). Purpose = the net8 shim-probe path.
4. L438-L439 (Invoke-C5 paths): replace literal `Debug R25` with `"Debug R$($ver.Substring(2))"` and the literal `net8.0-windows` with `$tfm`, where `$tfm = if ([int]$ver -ge 2027) { 'net10.0-windows' } else { 'net8.0-windows' }` (2027 = net10 per WP-MV.1; mirrors `RevitVersionMap.TfmFor`). Build the path with `Join-Path` as now.
5. L442 message: `shim R25 build or ShimProbe R25 build ... Debug R25` becomes the same text with `$cfg`-derived name (`Debug R$yy`).
6. L522: `if ($ver -eq '2025') { Invoke-C5 }` becomes `if ([int]$ver -ge 2025) { Invoke-C5 }`.
7. L14 comment `(+C5 on 2025)` becomes `(+C5 on 2025+)`. L675 text "expects Revit 2025" is E3, a 2025-specific finding (R25 ALC pin): leave as is. Defaults stay '2024' (L105, L658, `--revit-version '2024'` at L658 untouched).
8. In the final report list each changed row (L110, L111, L367, L438, L439, L442, L522, L14). Rows deliberately left: L11/L22 (usage examples), L658, L675.
9. Known gap (do not fix; WP-MV.3 owns fixtures): the fixture csprojs under `tests\h1-fixtures` may lack `Debug R23/R26/R27` configurations. Report whether they do; do not edit them.

### 5.3 Tests: see section 6.

### 5.4 Manifest decision (record only, no shim change)
`src\RvtDevHarness.Shim\RvtDevHarness.Shim.addin` is NOT changed. Basis (RS-17):
- Per-user add-in locations still supported in 2027 (Autodesk 2027 blog, Q1; only the all-user location moved).
- `AddInId` accepted in 2023 and 2026 (Autodesk's own shipped manifests use both `AddInId` and `ClientId`, Q2); required elements Name/Assembly/FullClassName/VendorId are present (Q2).
- Absent `UseRevitContext` = "loaded to the default Revit context" in 2026 (RevitAddInUtility.xml L645-L666); adding ManifestSettings could break the ImplAlc unification (LoaderAlc.cs L317-L339) so it is deliberately not added.
- 2023 has no ManifestSettings type.

**Deferred to live 2027 (WP-MV.5 copies these into the HV checklist; need an installed Revit 2027):**
1. Per-user path string `%APPDATA%\Autodesk\Revit\Addins\2027\` actually loads the manifest (RS-17 Q1, unverified string).
2. Revit 2027 accepts `<AddInId>` (the 2027 blog sample uses `ClientId`).
3. Revit 2027 accepts the manifest without `<VendorId>`/with it (blog sample omits it; 2023/2026 warn when missing).
4. Default load context when `userevitcontext` is absent in 2027, and that `IHarnessCore` still unifies and `RevitAPI` resolves from the default context (ImplAlc).
5. A 2024-built shim vs 2023: the install now refuses it; a real `Debug R23` shim loading in Revit 2023 is a live check (RS-17 Q4).
6. `WindowsIdentity` (PipeServer.cs L95, SessionSecret.cs L151) and `WebRequest` (obsolete warning, McpServerLauncher.cs L755) behaviour on net10 inside Revit 2027.

## 6. Tests (InstallShimCommandTests.cs, after L404, using `MakeShimDir` and `_tempDir\bin`)
1. `SelectSource_2023_OnlyLegacyDebugNet48_RefusedWithR23Hint` - only `Debug\net48`; assert result null and `detail` contains `-c "Debug R23"`. RED first: before 5.1 it returns the legacy dir (the bug). Write this test, run it, observe the failure message, then apply 5.1.
2. `SelectSource_2023_AcceptsVersionedDebugR23` - `Debug R23\net48` present; selected.
3. `SelectSource_2024_StillAcceptsLegacyDebugNet48` - regression; already covered by `SelectSource_R24Only_2024_AcceptsLegacyDebugNet48` (L359), so add only if a distinct mixed case is wanted; do NOT duplicate. Skip, and name L359 as the regression test in the report.
4. `SelectSource_2026_PicksDebugR26Net8` - `Debug R26\net8.0-windows` selected; a newer `Debug R25\net8.0-windows` is not chosen.
5. `SelectSource_2027_PicksNet10_NotNet8` - `Debug R27\net10.0-windows` selected; with only `Debug R27\net8.0-windows` present, result null and `detail` contains `-c "Debug R27"`. Depends on WP-MV.1 (`TfmFor("2027")`). If `RevitVersionMapTests`/`RevitVersionMap.cs` does not yet show net10 for 2027 when the engineer runs, report this test as blocked-on-sibling; do NOT edit RevitVersionMap. Red for this test is the pre-WP-MV.1 net8 result.
Red-proof method for test 1: test-first, or invert the assertion; never revert the tree.

## 7. Verification (absolute paths; run from the repo root `C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness`)
1. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Cli\RvtDevHarness.Cli.csproj -c Debug` - 0 errors.
2. `pwsh -File C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\run-unit-tests.ps1` - green; baseline 2823 passed / 1 skipped, plus this WP's new tests and siblings' additions; 0 failed (test 5 may be blocked-on-sibling, reported).
3. Script syntax and year validation, non-destructive (never run a segment; the script talks to Revit):
   `pwsh -NoProfile -Command "$t=$null;$e=$null;$null=[System.Management.Automation.Language.Parser]::ParseFile('C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\h1\Invoke-H1Closeout.ps1',[ref]$t,[ref]$e);$e.Count"` - prints 0.
   Regex check: `pwsh -NoProfile -Command "'2023','2027' | % { $_ -match '^20(2[3-7])$' }; '2022','2028' | % { $_ -match '^20(2[3-7])$' }"` - True True False False (use the exact regex now in the file; also grep L111 to confirm it is the same string).
4. `Grep` for `20(24|25)` in Invoke-H1Closeout.ps1 - no match; `Grep` for `Debug R25` and `-eq '2025'` in the same file - no match (E3 prose at L675 says "Revit 2025" without those tokens and stays).
5. `Grep` `≤ 2024` in InstallShimCommand.cs - no match.
6. `C:\Users\mattycakes\.local\bin\graphify.exe update .`
Live behaviour (a 2023/2026/2027 install and H1 run) is for the human; not runnable here.

## 8. Boundaries
- Forbidden git: `git stash`, `git reset`, `git checkout -- <path>`/`git restore`, `git clean`, `git switch`/`git checkout <branch>`, `git commit`, `git add`. Prove red by test-first or inversion, never by reverting the tree. On MSB3027/MSB3021 retry once, then report as contention.
- Do not touch Revit, do not run `install-shim` for real, do not run `install-mcp`, do not run any `Invoke-H1Closeout.ps1` segment or `Set-H1Session.ps1`. Do the work yourself; spawn no agents.
- Siblings running concurrently (attribute their diffs to them): WP-MV.1: `src\RvtDevHarness.Protocol\RevitVersionMap.cs`, `tests\RvtDevHarness.Tests.Unit\RevitVersionMapTests.cs`. WP-MV.2: `src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj`, `src\RvtDevHarness.Core\RvtDevHarness.Core.csproj`, `src\RvtDevHarness.Core\ChangeSetCapture.cs`, `scripts\build-matrix.ps1`. WP-MV.3 (later): snippet template, sample, fixtures; touch none of these.
- Safety rails in scope: loopback-only, session token, gate/guard unchanged. Shim stays zero-dependency and un-edited ("any change here needs a shim reinstall with Revit closed"); `ExitCodes` unchanged; no default resolving to a real user location introduced.
- Threat model (entry points this change guards: shim-source selection in `install-shim`): (a) `--source` supplied: used verbatim, unchanged, out of scope; (b) auto-resolve, plain `Debug`/`Release` + net48 layout: accepted only when revitVersion is exactly "2024", any case of the segment (comparison stays OrdinalIgnoreCase); (c) `Debug R{rv}`/`Release R{rv}` segment: still accepted for every year with the matching TFM; (d) wrong-TFM dirs (e.g. `Debug R27\net8.0-windows`) rejected by `hasTfm`; (e) non-year input ("nope", "2023 ") still handled by the `ArgumentException` path in `TfmFor`/`ShortFor`; (f) "2024" lookalikes ("02024", "2024.0"): not equal to "2024" so no legacy layout (stricter than before, intended).
- Do not edit `RevitVersionMap`, csproj files, the `.addin`, `Set-H1Session.ps1`, fixtures.

## 9. Done
1. `allowLegacyLayout` in InstallShimCommand.cs is `revitVersion == "2024"`; `Grep` `CompareOrdinal(revitVersion` returns nothing; no `≤ 2024` remains.
2. Tests 1, 2, 4, 5 exist in InstallShimCommandTests.cs; test 1 was observed failing before 5.1 (engineer quotes the failure), all pass after; test 5 passes or is reported blocked-on-sibling.
3. `SelectSource_R24Only_2024_AcceptsLegacyDebugNet48` still passes.
4. Invoke-H1Closeout.ps1 parses with 0 errors; regex accepts 2023/2027, rejects 2022/2028; the Verification-4 greps are empty; changed rows listed.
5. Unit suite green, Cli builds, `graphify update .` ran.
6. `git status` within the Files table shows only the three listed files from this WP (other diffs belong to siblings); `.addin` and `Set-H1Session.ps1` unmodified.
7. The report reproduces the "Deferred to live 2027" list for WP-MV.5.

## 10. Research gaps
none (the 2027 items in 5.4 are already marked unverified in RS-17 and are deferred to live verification, not blocking this WP).
