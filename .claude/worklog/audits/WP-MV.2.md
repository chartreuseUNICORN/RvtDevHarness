# Audit WP-MV.2: Shim + Core build for Revit 2023/2026/2027, plus scripts\build-matrix.ps1 [sec-audited, BLOCKING]

VERDICT: PASS (0 blocker, 0 major, 1 minor, 5 note)

- **Auditor:** independent, fresh context, 2026-11-19. Nothing was fixed.
- **Scratch copies** (both deleted afterwards): `C:\Users\mattycakes\.claude\jobs\32ff2915\tmp\mv2audit-red` (`git archive HEAD` plus ONLY the two csproj edits, used for the red builds and the script probes), and `...\tmp\mv2audit-iso` (`git archive HEAD` plus exactly the seven WP-MV.2 files, used to isolate the unit suite from the in-flight sibling WPs).

## Scope

| File | Change |
|---|---|
| `src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj` | Configurations + R23/R27 derivation, two PropertyGroups, two ItemGroups (RevitAPI, RevitAPIUI, AdWindows; all `ExcludeAssets=runtime`), comments |
| `src\RvtDevHarness.Core\RvtDevHarness.Core.csproj` | same shape, 2027 has `EnableDynamicLoading`, no AdWindows, comments; `Private=false` Protocol ref and `HotReload.targets` import untouched |
| `src\RvtDevHarness.Core\ChangeSetCapture.cs` | `Find` `#if R23` range-check branch (:445-455), plus a 5.4 branch in `IsExcluded` (:483-488, `IntegerValue`) |
| `src\RvtDevHarness.Shim\PreviewDecisions.cs` | 5.4 branch in `Collect` (:449) |
| `src\RvtDevHarness.Shim\PreviewSandbox.cs` | 5.4 branch in `Collect` (:356) |
| `src\RvtDevHarness.Shim\PySandbox.cs` | 5.4 branch in `Collect` (:934) |
| `scripts\build-matrix.ps1` | new |

`git diff -- src\RvtDevHarness.Protocol` is empty; `Messages.cs:17` still reads `public const int ContractVersion = 3;`. Other dirty paths in the tree (InstallShimCommand*, Invoke-H1Closeout.ps1, SampleAddin csproj, snippets, Snippet template, DotnetBuildSnippetCompiler*, h1-fixtures csprojs, RevitVersionListDriftTests.cs) belong to siblings WP-MV.4 and WP-MV.3 (the latter appeared mid-audit).

## Conformance

- **5.1/5.2:** Configurations, derivation lines (before the 2024 fallback), PropertyGroups and ItemGroups match the spec verbatim. All PackageReferences carry `ExcludeAssets=runtime` (Shim 15/15, Core 10/10); no non-Nice3point PackageReference was added. Header and pin comments name 2023 and 2027.
- **5.3:** the `#else` line is byte-identical: the diff shows it as an unchanged context line in every hunk (all four `.cs` diffs are pure additions; no `-` lines). The R23 branch matches the spec text.
- **5.4 extra branches (all on `ElementId.Value`, R23 only):** ChangeSetCapture.cs:483, PreviewDecisions.cs:449, PreviewSandbox.cs:356, PySandbox.cs:934. Each uses `IntegerValue`, verified in `C:\Program Files\Autodesk\Revit 2023\RevitAPI.xml`: the 2023 `ElementId` has `#ctor(System.Int32)`, `#ctor(BuiltInCategory)`, `#ctor(BuiltInParameter)` and `P:...IntegerValue`, and no `Value` or `#ctor(Int64)`. No branch was needed for R26 or R27.
- **Necessity of each branch (red, scratch copy with only the csproj edits):** exactly five errors, one per branch.
  - Core R23: `ChangeSetCapture.cs(445,53): error CS1503: Argument 1: cannot convert from 'long' to 'Autodesk.Revit.DB.BuiltInParameter'` and `ChangeSetCapture.cs(473,43): error CS1061: 'ElementId' does not contain a definition for 'Value' ...`
  - Shim R23: `PreviewDecisions.cs(449,33)`, `PreviewSandbox.cs(356,33)`, `PySandbox.cs(934,33)`: `error CS1061: 'ElementId' does not contain a definition for 'Value' ...`
  - Core R27 and Shim R27 without any branch: `0 Warning(s) 0 Error(s)` (consistent with the diff having no R27 branch).
- **R23 symbol isolation** (`dotnet msbuild -getProperty`, both projects identical):

| Configuration | RevitVersion | TFM | DefineConstants |
|---|---|---|---|
| Debug | 2024 | net48 | TRACE;R24;DEBUG |
| Release | 2024 | net48 | TRACE;R24;RELEASE |
| Debug R23 | 2023 | net48 | TRACE;R23;DEBUG_R23 |
| Debug R24 | 2024 | net48 | TRACE;R24;DEBUG_R24 |
| Debug R25 | 2025 | net8.0-windows | TRACE;R25;DEBUG_R25 |
| Debug R26 | 2026 | net8.0-windows | TRACE;R26;DEBUG_R26 |
| Debug R27 | 2027 | net10.0-windows | TRACE;R27;DEBUG_R27 |

  R23 appears only for Debug R23. The per-year PropertyGroups are mutually exclusive on `RevitVersion`, so `$(DefineConstants)` cannot accumulate across years. `Directory.Build.props` sets nothing that affects this.
- **Semantics of the R23 paths:** `int` to `long` is a sign-preserving widening, so `Collect` adds the same numbers that `Value` returns on 2024 for any id that can exist on 2023, and `builtIn` compares equal to the (negative) room-like built-in category ids exactly as before. `Find`: the range check `raw < int.MinValue || raw > int.MaxValue` passes every int-range id, including -1 (`InvalidElementId`, for which `GetElement` returns null as on 2024) and negative built-in ids. Only out-of-range ids take a `Note(...)` and return null, never a truncated cast or an exception.
- **Rail impact of the three shim edits:** the collected `HashSet<long>` sets feed only reporting. PySandbox.cs:449 builds `PyDocDelta` (sorted id lists), and the keep decision at :452 is `PySandboxDecision.IsKept(verdict, keepFailed, unconfirmed)`, which does not read the sets. PreviewDecisions.cs:330 passes only the three `.Count` values to `Resolve` for the message. PreviewSandbox passes them to the captured diff. No gate, guard, rollback or keep decision reads them, and on R24-R26 the compiled code is unchanged.
- **Zero-dependency shim:** no PackageReference without `ExcludeAssets=runtime`; no `TaskDialog`/`MessageBox` added. Resolved packages (NuGet cache): RevitAPI/RevitAPIUI/AdWindows `2023.0.1` and `2027.0.20`, so the floating `.0.*` resolves to the lowest point release as intended.

## Reproduced verification

`pwsh -File scripts\build-matrix.ps1` (live tree): EXIT=0, every build `0 Warning(s) 0 Error(s)`:

```
Project  Config     Result
Shim     Debug R23  OK
Shim     Debug R24  OK
Shim     Debug R25  OK
Shim     Debug R26  OK
Shim     Debug R27  OK
Core     Debug R23  OK
Core     Debug R24  OK
Core     Debug R25  OK
Core     Debug R26  OK
Core     Debug R27  OK
Sample   Debug R23  SKIPPED
Sample   Debug R24  OK
Sample   Debug R25  OK
Sample   Debug R26  OK
Sample   Debug R27  SKIPPED
build-matrix: 13 built, 2 skipped, 0 failed
```

Bin listings after that run (recursive, `-Force`, so hidden files are included):

| Config | Shim bin | Core bin |
|---|---|---|
| Debug R23\net48 | Protocol.dll/.pdb, Shim.addin, Shim.dll/.pdb | Core.dll/.pdb/.stamp.json |
| Debug R24\net48 | same as R23 | same |
| Debug R25\net8.0-windows | the R23 set + Shim.deps.json | the R23 set + Core.deps.json, Core.runtimeconfig.json |
| Debug R26\net8.0-windows | same as R25 | same as R25 |
| Debug R27\net10.0-windows | same as R25 | same as R25 |

No Core bin contains `RvtDevHarness.Protocol.dll` (`Private=false` holds on every year). No shim bin has a subfolder.

Unit suite:
- Live tree run 1: `Failed!  - Failed:     3, Passed:  2834, Skipped:     1, Total:  2838`. The failing tests are `Revit2023_UsesDebugR23AndNet48` and `Revit2027_UsesDebugR27AndNet10` (DotnetBuildSnippetCompilerTests.cs; `Expected: String containing "Debug R23"` against the snippet csproj), and `ConfigurationsAndYearGroupsMatchTheSupportedRevitYears(SnippetProject const)` (RevitVersionListDriftTests.cs:53, `Debug R* configurations drifted. Missing: [Debug R23, Debug R27]`). All three are sibling WP-MV.3's in-flight tests against files WP-MV.2 does not touch (snippet template and compiler). They are unrelated to this WP.
- Live tree run 2 (after the sibling's edits landed): `Passed!  - Failed:     0, Passed:  2839, Skipped:     1, Total:  2840`.
- Isolated copy (HEAD + WP-MV.2 only), runs 1 and 2: `Passed!  - Failed:     0, Passed:  2826, Skipped:     1, Total:  2827` both times (2826 = WP-MV.1's audited count; this WP adds no tests).
- The line `McpAuditLog: failed to write a line.` appears exactly once in all four runs, green ones included. It is a stderr diagnostic from a test that exercises the audit log's failure path, not a failure. The engineer's unexplained run-1 failure was most likely a sibling's in-flight edit (as observed here), not this WP.
- `dotnet build tests\RvtDevHarness.Tests.Revit\RvtDevHarness.Tests.Revit.csproj` (isolated copy): `0 Warning(s) 0 Error(s)`.
- DoD builds Shim/Core R24 and R25: covered by the matrix run above, `0 Warning(s) 0 Error(s)` each.

## Rail probes (build-matrix.ps1, run on the scratch copy)

| Probe | Result |
|---|---|
| Green `-Years 2024 -Projects Shim` | `Shim Debug R24 OK`, `1 built, 0 skipped, 0 failed`, EXIT=0 |
| Dummy `Newtonsoft.Json.dll`, `runtimes\win\lib\RvtDevHarness.Shim.dll` (allowed name in a subfolder), `de\RvtDevHarness.Protocol.dll` (culture dir), `RVTDEVHARNESS.SHIM.ADDIN.bak` (case + suffix) | all four printed as `ALLOW-LIST VIOLATION: <relative path>`, `ALLOWLIST-FAIL`, EXIT=1. Subfolders are caught because the comparison is on the relative path, not the leaf name. |
| Dummy `Serilog.dll` with the Hidden attribute | NOT flagged: `Shim Debug R24 OK`, EXIT=0 (finding m1) |
| Injected compile error in ShimLog.cs, `-Years 2024,2025 -Projects Shim,Core` | `FAILED: Shim Debug R24 (dotnet build exit 1)`, same for R25; the Core rows continue OK; `2 built, 0 skipped, 2 failed`, EXIT=1 (the matrix is not aborted) |
| R3 `-Years 2023,2027 -Projects Sample` | two NOTE lines with the WP-MV.3 text, two SKIPPED rows, EXIT=0 |
| R4 `-Years 2022` | `ERROR: year '2022' is not supported; use 2023..2027.` EXIT=2 |
| `-Years 24` | EXIT=2 |
| `-Projects Mcp` | `ERROR: project 'Mcp' is not supported; use Shim, Core or Sample.` EXIT=2 |
| `-Years ','` | `ERROR: -Years and -Projects must each name at least one value.` EXIT=2 |

Script review: `Set-StrictMode -Version Latest` and `$ErrorActionPreference='Stop'` are present. There is no `Remove-Item` or clean anywhere. Only the three hard-coded csproj paths are built. A missing bin folder or a missing `RvtDevHarness.Shim.dll` yields FAILED. Stale files left by an earlier build are still listed and therefore flagged (the fail-safe direction).

## Findings

| id | sev | where | what | scenario | fix |
|---|---|---|---|---|---|
| m1 | minor | `scripts\build-matrix.ps1:137` | `Get-ChildItem -LiteralPath $binDir -Recurse -File` omits `-Force`, so hidden and system files are not listed. `install-shim` copies with `Directory.EnumerateFiles` (`DeployHelpers.cs:79`), which does include them. | A hidden `Serilog.dll` in `bin\Debug R24\net48` -> the matrix reports `OK`, EXIT=0, and install-shim would deploy it. Reproduced. An ordinary NuGet/MSBuild copy never sets Hidden, so this is not a blocker. | Add `-Force` to that `Get-ChildItem` call. |
| n1 | note | `src\RvtDevHarness.Shim\PySandbox.cs` | The working-tree file now has LF endings (0 CR bytes) while its siblings are CRLF under `core.autocrlf=true` (git warns "LF will be replaced by CRLF"). The index content is unaffected. | none (cosmetic) | Re-save with CRLF, or ignore; git normalizes on add. |
| n2 | note | `scripts\build-matrix.ps1:36` | `-Years` is `[string[]]` instead of the spec's `[int[]]`. This is a reasoned deviation: `pwsh -File ... -Years 2023,2027` delivers one string. The script splits on `[,;\s]+` and validates each part with `int.TryParse` plus the year table, so validation is as strict as specified (see the probes above). | none | Accept; the spec should say `[string[]]`. |
| n3 | note | `scripts\build-matrix.ps1:130` | The allow-list checks the conventional `bin\<config>\<tfm>` path, not the build's actual `OutputPath`. If a future csproj edit redirected the output, an old clean folder would be checked. Today `bin\Debug R2x\<tfm>` is the real output for all five years (listings above). | none today | Optionally read `TargetDir` via `dotnet msbuild -getProperty`. |
| n4 | note | both csproj (pre-existing) | `Debug R2x` configurations define `DEBUG_R2x` but not `DEBUG` (table above); only plain `Debug` defines `DEBUG`. This is pre-existing for R24-R26 and now extends to R23/R27. | `#if DEBUG` code would be compiled out of every `Debug R2x` build. | Out of scope; record it for whoever adds `#if DEBUG`. |
| n5 | note | runtime | R23/R26/R27 are verified to compile only. No Revit 2023/2026/2027 runtime check was possible: loading on net10 (2027), LoaderNet48 on 2023, and the 2023 `AdWindows`/options-bar attach are unverified. | n/a | Human live check in the MV close-out. |

## Spec quality notes

- 5.3 names only `Find`. The second R23 break in the same file (`IsExcluded`, `category.Id?.Value`) was correctly handled as a 5.4 extra. The spec's "known suspects" could have named all four `.Value` call sites that the red build found.
- 5.4 lists "R26/R27 have no `IntegerValue`" as a suspect. Shim and Core use no `IntegerValue` at HEAD, so no R26/R27 branch was needed.
- 5.5 types `-Years` as `[int[]]`, which breaks the spec's own `pwsh -File ... -Years 2023,2027` invocation. The engineer's `[string[]]` deviation is the right call (n2).
- The spec's allow-list rule says "list ... (files, recursive)" but not "including hidden". m1 shows that the listing must match what install-shim copies.
- The auditor did not run `graphify update .` (read-and-run boundary; it regenerates a git-ignored cache).

## Amendment A1 (re-audit of m1), 2026-11-19

VERDICT: PASS. m1 is closed and no new findings were raised.

- **Change:** `scripts\build-matrix.ps1:138` is now `Get-ChildItem -LiteralPath $binDir -Recurse -File -Force`, with a one-line comment at :137. It is the script's only `Get-ChildItem`. The script still contains no `Remove-Item`. The file grew from 172 to 173 lines, and the region around the fix is otherwise unchanged.
- **Fresh copy:** `C:\Users\mattycakes\.claude\jobs\32ff2915\tmp\mv2audit-a1` (`git archive HEAD` plus the seven WP-MV.2 working-tree files, including the amended script). It was deleted afterwards. All probes ran `-Years 2024 -Projects Shim`:

| Probe | Result |
|---|---|
| clean | `Shim Debug R24 OK`, `1 built, 0 skipped, 0 failed`, EXIT=0 |
| hidden `Serilog.dll` (the m1 repro) | `ALLOW-LIST VIOLATION: Serilog.dll`, `ALLOWLIST-FAIL`, `0 built, 0 skipped, 1 failed`, EXIT=1 |
| `runtimes\win\lib\RvtDevHarness.Shim.dll` + `de\RvtDevHarness.Protocol.dll` + hidden directory `.hid\` holding a Hidden+System `System.Text.Json.dll` | three violations: `.hid\System.Text.Json.dll`, `de\RvtDevHarness.Protocol.dll`, `runtimes\win\lib\RvtDevHarness.Shim.dll`; `ALLOWLIST-FAIL`, EXIT=1 (`-Force` also recurses into hidden directories) |
| clean again | `OK`, EXIT=0 |

- **Real tree** `pwsh -File scripts\build-matrix.ps1 -Projects Shim`: Shim Debug R23..R27 all `OK`, `build-matrix: 5 built, 0 skipped, 0 failed`, EXIT=0. No MSB3027/MSB3021 contention.
- **n1:** `git ls-files --eol` reports `i/lf w/lf` for PySandbox.cs. The engineer says the LF endings already existed before this WP, and the auditor accepts that; the note remains cosmetic and needs no change.
