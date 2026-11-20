# WP-MV.2 - Shim + Core build for Revit 2023/2026/2027, plus scripts\build-matrix.ps1  [sec-audited]

Tag: touches the shim csproj, so the auditor pass is BLOCKING. Branch: feat/multi-version-support. Fact sheet: `.claude\worklog\research\RS-16-revit-versions-23-26-27.md`.

## 1. Objective
Make `RvtDevHarness.Shim` and `RvtDevHarness.Core` compile for `Debug R23`, `Debug R26` and `Debug R27` with no behaviour change on 2024/2025, and add `scripts\build-matrix.ps1` that builds the matrix and enforces the shim zero-dependency bin allow-list.

## 2. Plan items covered
Phase MV, WP-MV.2 (execution-strategy.md "### Phase MV"; `C:\Users\mattycakes\.claude\plans\cozy-splashing-mccarthy.md` WP-MV.2).

## 3. Analog
- csproj edits: extend the existing per-year blocks in the same files (no shared props file; decided).
- Script: `scripts\run-unit-tests.ps1` (`$repoRoot = Resolve-Path (Join-Path $PSScriptRoot '..')`, `$ErrorActionPreference='Stop'`, `exit $exitCode`). Add `Set-StrictMode -Version Latest`.

## 4. Files
| Path | new/modify | What changes |
|---|---|---|
| src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj | modify | Configurations + R23/R27 RevitVersion lines, two PropertyGroups, two Nice3point ItemGroups (RevitAPI, RevitAPIUI, AdWindows), comment text |
| src\RvtDevHarness.Core\RvtDevHarness.Core.csproj | modify | same shape; EnableDynamicLoading on 2027; no AdWindows; header comment |
| src\RvtDevHarness.Core\ChangeSetCapture.cs | modify | `Find` (lines 441-452): `#if R23` branch |
| scripts\build-matrix.ps1 | new | matrix build + allow-list check |
| (conditional) other Shim/Core .cs files | modify | ONLY if a compile break is found on R23/R26/R27 (rule 3.3 below); each listed in the engineer's report |

No construction sites change (no new type is introduced). Nothing else may be touched. SampleAddin csproj is NOT modified (WP-MV.3).

## 5. Prescribed changes

### 5.1 RvtDevHarness.Shim.csproj
Line 8: `<Configurations>Debug;Release;Debug R23;Debug R24;Debug R25;Debug R26;Debug R27</Configurations>`.
After line 8's sibling derivation lines (currently L9-L11 `R25`, `R26`, fallback 2024) add, BEFORE the fallback line:
```
<RevitVersion Condition="'$(RevitVersion)' == '' AND $(Configuration.Contains('R23'))">2023</RevitVersion>
<RevitVersion Condition="'$(RevitVersion)' == '' AND $(Configuration.Contains('R27'))">2027</RevitVersion>
```
Fallback `<RevitVersion Condition="'$(RevitVersion)' == ''">2024</RevitVersion>` unchanged.
New PropertyGroups (next to L26-L42):
```
<PropertyGroup Condition="'$(RevitVersion)' == '2023'">
  <TargetFramework>net48</TargetFramework>
  <DefineConstants>$(DefineConstants);R23</DefineConstants>
</PropertyGroup>
<PropertyGroup Condition="'$(RevitVersion)' == '2027'">
  <TargetFramework>net10.0-windows</TargetFramework>
  <DefineConstants>$(DefineConstants);R27</DefineConstants>
</PropertyGroup>
```
New ItemGroups (same shape as the 2026 one at L88-L104, including the reference-only AdWindows comment): `Condition="'$(RevitVersion)' == '2023'"` with `Version="2023.0.*"` and `'2027'` with `Version="2027.0.*"` for `Nice3point.Revit.Api.RevitAPI`, `.RevitAPIUI`, `.AdWindows`, each with `<ExcludeAssets>runtime</ExcludeAssets>`. Never a PackageReference that copies to bin.
Comments: L4-L7 header text names R23..R27 (2023 net48, 2025/2026 .NET 8, 2027 .NET 10); L44-L53 pin comment becomes "2023.0.* / 2024.0.* / 2025.0.* / 2026.0.* / 2027.0.*". Comment-only edits otherwise.

### 5.2 RvtDevHarness.Core.csproj
Same Configurations, same two derivation lines, same two PropertyGroups; the 2027 group additionally has `<EnableDynamicLoading>true</EnableDynamicLoading>` (2023: none, like 2024). ItemGroups 2023/2027: RevitAPI + RevitAPIUI only (no AdWindows). Update header comment L6-L8 ("net48 for 2023-2024 / net8.0-windows ... for 2025-2026 / net10.0-windows + EnableDynamicLoading for 2027") and the pin comment L50-L55. The `Private=false` Protocol reference and `HotReload.targets` import stay untouched.

### 5.3 ChangeSetCapture.Find (ChangeSetCapture.cs:441-452)
Hook: `private Element? Find(Document doc, long raw)`; today `return doc.GetElement(new ElementId(raw));` inside `try`. Change to:
```
try
{
#if R23
    // Revit 2023's ElementId is 32-bit only (ctor(int)); ids outside the int range cannot exist there.
    if (raw < int.MinValue || raw > int.MaxValue)
    {
        Note("element " + Id(raw) + ": id outside the 32-bit range Revit 2023 supports");
        return null;
    }
    return doc.GetElement(new ElementId((int)raw));
#else
    return doc.GetElement(new ElementId(raw));
#endif
}
catch (Exception ex) { ...unchanged... }
```
The `#else` line must be byte-identical to the current line 445. `Note`/`Id` are the existing helpers used at line 449.

### 5.4 Other compile breaks (decision 3)
1. Build Shim and Core at R23, R26, R27 after 5.1-5.3. For each remaining error, add ONE `#if R2x` (or `#if NET`/TFM-symbol if apter) branch; the non-matching branch stays identical to current code, so 2024/2025 are byte-identical in behaviour. Known suspects: `.IntegerValue`/`.Value` on ElementId (R23 has no `.Value`; R26/R27 have no `IntegerValue`; see `PreviewSandbox.cs:355` comment), 2027 net10 WPF/BCL source breaks (RS-16 Q5).
2. Do not guess Revit APIs: any replacement API call must be quoted in RS-16 or already used in the repo; otherwise stop and report `UNVERIFIED`.
3. If a fix changes behaviour or needs a design choice, STOP and report; do not fix. List every extra branch (file:line, symbol, reason) in the report.
4. Never add a PackageReference that copies anything to bin; the shim stays Revit API + Protocol only (AdWindows stays reference-only).

### 5.5 scripts\build-matrix.ps1 (new)
Header: `#requires -Version 5.1`, comment-based help, `param([int[]]$Years = 2023..2027, [string[]]$Projects = @('Shim','Core','Sample'))`, `Set-StrictMode -Version Latest`, `$ErrorActionPreference='Stop'`, `$repoRoot` as the analog. Validate: year not in 2023..2027 or project not in {Shim,Core,Sample} -> print error, exit 2.
Tables (hashtables): project -> csproj (`src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj`, `src\RvtDevHarness.Core\RvtDevHarness.Core.csproj`, `samples\RvtDevHarness.SampleAddin\RvtDevHarness.SampleAddin.csproj`); year -> TFM (2023,2024 `net48`; 2025,2026 `net8.0-windows`; 2027 `net10.0-windows`).
Behaviour, per project then per year:
1. Config = `Debug R<yy>`. Read the csproj text, extract `<Configurations>...</Configurations>` with a regex, split on `;`. If Config is not in the list: record `SKIPPED` and print `NOTE: <project> does not declare "<config>" (SampleAddin R23/R27 arrive with WP-MV.3)`; continue. SKIPPED does not fail the run.
2. Else run `dotnet build <csproj> -c "<config>" -p:SkipAddinDeploy=true` (output shown, `$LASTEXITCODE` captured). Non-zero -> `FAILED`, continue to the next pair (do not abort the matrix).
3. After a successful Shim build, list `src\RvtDevHarness.Shim\bin\<config>\<tfm>\` (files, recursive). Allow-list (names, case-insensitive): `RvtDevHarness.Shim.dll`, `.pdb`, `.addin`, `.deps.json`, `RvtDevHarness.Protocol.dll`, `.pdb`, `RvtDevHarness.Protocol.deps.json` (optional presence). Any other file -> result `ALLOWLIST-FAIL` and print `ALLOW-LIST VIOLATION: <relative path>` for each. Missing optional files are fine; missing `RvtDevHarness.Shim.dll` -> `FAILED`. The check is read-only; the script never deletes, never cleans, never writes outside what `dotnet build` writes.
4. Summary table at the end via `Format-Table`-equivalent plain text: columns `Project | Config | Result` where Result in `OK | FAILED | ALLOWLIST-FAIL | SKIPPED`; last line `build-matrix: <n> built, <s> skipped, <f> failed` .
5. Exit 0 only if no FAILED and no ALLOWLIST-FAIL; else exit 1. With default args against this WP's tree: Shim x5 + Core x5 = 10 builds OK, Sample R24/R25/R26 OK, Sample R23/R27 SKIPPED.

## 6. Tests
No unit tests (build/csproj/script change; ChangeSetCapture is link-compiled into the unit suite on R24 only, so the existing suite is the regression proof). Red/green proofs, done on a COPY, never by reverting the tree:
- R1 (red: compile break). `git archive HEAD` into `C:\Users\mattycakes\.claude\jobs\32ff2915\tmp\mv2-red` (new empty dir; HEAD has none of this WP). Apply ONLY the two csproj edits (5.1, 5.2) to the copy, then `dotnet build <copy>\src\RvtDevHarness.Core\RvtDevHarness.Core.csproj -c "Debug R23" -p:SkipAddinDeploy=true` -> expect failure in `ChangeSetCapture.cs` on `new ElementId(raw)` (no `ElementId(long)` ctor). Record the verbatim error. Then the real tree (with 5.3) builds the same config green.
- R2 (red: allow-list). In the copy (from R1, with the full WP applied so the script exists there: copy `scripts\build-matrix.ps1`), build once, `Set-Content` a dummy `...\bin\Debug R24\net48\Newtonsoft.Json.dll` into the COPY's shim bin, run the copy's `scripts\build-matrix.ps1 -Years 2024 -Projects Shim` -> expect `ALLOW-LIST VIOLATION: Newtonsoft.Json.dll`, `ALLOWLIST-FAIL`, exit 1. Delete the copy afterwards (the tmp dir only). Green: same run without the dummy exits 0.
- R3 (skip logic): `-Years 2023,2027 -Projects Sample` -> two SKIPPED rows with the WP-MV.3 note, exit 0.
- R4 (bad arg): `-Years 2022` -> exit 2.

## 7. Verification (pwsh; paths via literal absolute paths)
Run from `C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness`:
1. `pwsh -File C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\build-matrix.ps1` -> exit 0, summary shows Shim and Core OK for 2023..2027 (10 builds), Sample R23/R27 SKIPPED, no ALLOW-LIST VIOLATION.
2. DoD builds: `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj -c "Debug R24" -p:SkipAddinDeploy=true` and `-c "Debug R25"`; same two for `...\src\RvtDevHarness.Core\RvtDevHarness.Core.csproj` -> each "0 Error(s)", warning count not above baseline (0).
3. `pwsh -File C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\run-unit-tests.ps1` -> `Failed: 0, Passed: 2823, Skipped: 1` (if WP-MV.1 has added tests, Passed is higher; Failed must be 0).
4. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\tests\RvtDevHarness.Tests.Revit\RvtDevHarness.Tests.Revit.csproj` -> 0 Error(s).
5. R1-R4 above, with their observed output pasted in the report.
6. `Get-FileHash`-free diff check: `git diff --stat` shows only Files-table paths (plus any listed 5.4 files) and `git diff -- src\RvtDevHarness.Protocol` is empty of this WP's changes (sibling edits to RevitVersionMap.cs are not yours).
7. `C:\Users\mattycakes\.local\bin\graphify.exe update .` -> completes.

## 8. Boundaries
Verbatim rules:
- FORBIDDEN git: `git stash`, `git reset`, `git checkout -- <path>` / `git restore`, `git clean`, `git switch` / `git checkout <branch>`, `git commit`, `git add`.
- Prove red cases by building a `git archive HEAD` copy under `C:\Users\mattycakes\.claude\jobs\32ff2915\tmp`, or by inverting; never by reverting the tree.
- On MSB3027/MSB3021 (file in use) retry once, then report it as contention.
- Sibling WP-MV.1 concurrently edits `src\RvtDevHarness.Protocol\RevitVersionMap.cs` and tests under `tests\RvtDevHarness.Tests.Unit`: do not touch those; attribute their diffs and any test changes/failures there to the sibling.
- Do not run `install-shim`, do not touch Revit, do the work yourself, spawn no agents.

Must not change: `ProtocolConstants.ContractVersion` (`src\RvtDevHarness.Protocol\Messages.cs:17`, = 3); no Protocol edits in this WP; 2024/2025 behaviour and the `#else` text of `Find`; `Private=false` on Core's Protocol reference.
Safety rails in scope (CLAUDE.md, do not weaken): the shim "must stay zero-dependency (Revit API + RvtDevHarness.Protocol only)"; "Never add a PackageReference to it ... still never a PackageReference that copies anything into bin" (AdWindows stays `ExcludeAssets=runtime`); "No dialogs (TaskDialog/MessageBox) anywhere in shim code"; transaction gate, save/sync guard, session token and Python/preview rails are not touched (any `#if` branch in gate/guard code, e.g. `TransactionGate`, `SaveSyncGuard`, `HttpServer`, `CommandInvoker`, must be reported to the auditor).
Threat model (entry points this change guards): the build outputs that become the installed shim.
- Shim bin folder per config (`Debug R23`..`Debug R27`; TFM folders net48, net8.0-windows, net10.0-windows): rule = allow-list check in 5.5.3 runs for EVERY year, so a new year cannot smuggle a runtime copy of Revit API/AdWindows/Serilog/System.* into bin.
- Reference-only packages: all three Nice3point packages carry `ExcludeAssets=runtime` in every new ItemGroup (auditor greps each).
- Core bin: Protocol stays `Private=false`; build-matrix does not allow-list Core (its extra files are hot-load payload), but Core must not gain a Protocol.dll copy (auditor checks the Core bin listing for RvtDevHarness.Protocol.dll absence).
- Script: never deletes; path comparisons case-insensitive; only the three known csproj paths are built; no user-location writes beyond dotnet's normal bin/obj/NuGet cache.
- Callers of `Find`: all ChangeSetCapture paths (identity-only capture at ~L431); R23 oversize id yields a noted skip, never an exception or a wrapped/truncated id.

## 9. Done
1. build-matrix.ps1 exits 0 with 10 OK builds (Shim+Core x 2023..2027) and Sample R23/R27 SKIPPED; summary format as 5.5.4.
2. Shim and Core R24/R25 build with 0 errors; unit suite Failed 0; Tests.Revit builds.
3. `git diff` scoped to the Files table (+ listed 5.4 files) shows: no Protocol change by this WP, `Messages.cs` untouched, `#else` branch of `Find` equals the original line.
4. Each new Nice3point ItemGroup has `ExcludeAssets=runtime`; no new non-Nice3point PackageReference; csproj header comments name 2023/2027.
5. Report contains the R1 error text, the R2 violation output, R3, R4 output, and the list of extra `#if` branches (or "none").
6. Auditor (blocking) confirms the above independently, including a Shim bin listing for R23 and R27 matching the allow-list.

## 10. Research gaps
- UNVERIFIED: whether Shim/Core compile unchanged on net10.0-windows (WPF/BCL source breaks, RS-16 Q5) and on R26 (`IntegerValue` use); discovered by the build in 5.4, and any fix needing an unquoted API stops the engineer.
- UNVERIFIED: `net10.0-windows` as the 2027 TFM is the Nice3point choice, not an Autodesk statement (RS-16 Q1). `RevitVersionMap.TfmFor` returning net8 for 2027 is WP-MV.1's concern, not this WP's.
- UNVERIFIED: floating `2023.0.*`/`2027.0.*` resolution follows NuGet rules from memory (RS-16 Q2); the build log shows the resolved version, the engineer reports it.
