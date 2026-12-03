# WP-MV.1 - map Revit 2027+ to net10.0-windows in RevitVersionMap

## 1. Objective
Make `RevitVersionMap.TfmFor` return `net10.0-windows` for Revit years >= 2027 (net48 for <= 2024, net8.0-windows for 2025-2026 unchanged), with tests.

## 2. Plan items covered
Phase MV, WP-MV.1 (execution-strategy.md "### Phase MV"; plan cozy-splashing-mccarthy.md). Fact: RS-16 (Revit 2027 = .NET 10; Nice3point 2027.0.0 targets net10.0-windows7.0; TFM string used here is "net10.0-windows").

## 3. Analog
`tests\RvtDevHarness.Tests.Unit\RevitVersionMapTests.cs` (the existing `[TestCase]` table style) and the existing `TfmFor` in `RevitVersionMap.cs` itself: a one-expression year switch with a doc comment. No new pattern.

## 4. Files
| path | new/modify | what changes |
|---|---|---|
| src\RvtDevHarness.Protocol\RevitVersionMap.cs | modify | `TfmFor` three-way mapping; `TfmFor` doc comment; `ParseYear` message example list |
| tests\RvtDevHarness.Tests.Unit\RevitVersionMapTests.cs | modify | adjust/add `TfmFor_MapsYearToFramework` cases |

Nothing else may be touched. No constructors/defaults involved (static class, no user-location defaults).

## 5. Prescribed changes

### RevitVersionMap.cs
1. Line 19-22 doc comment of `TfmFor`: replace the sentence with: `"2019".."2024" -> net48, "2025".."2026" -> net8.0-windows, "2027" and later -> net10.0-windows.` Keep the ArgumentException sentence.
2. Line 26 `return year <= 2024 ? "net48" : "net8.0-windows";` becomes:
   ```
   if (year <= 2024) return "net48";
   if (year <= 2026) return "net8.0-windows";
   return "net10.0-windows";
   ```
   (Use plain statements; netstandard2.0 / C# language level already in use. No new `using`.)
3. Line 105 message: change `e.g. 2024, 2025` to `e.g. 2023, 2024, 2025, 2026, 2027`. Message prefix `Revit version '{revitVersion}' is not a supported Revit year (` must stay unchanged (other tests/callers may match it).
4. Do NOT change `MinSupportedYear`/`MaxSupportedYear`, `ShortFor`, `DefaultConfigurationFor`, `ExpandTokens`.

### Callers of TfmFor in src (grep-confirmed); all pass the value through, NO change in any:
- src\RvtDevHarness.Protocol\RevitVersionMap.cs:65 (`{tfm}` token expansion) - automatically yields net10.0-windows for 2027+; no change.
- src\RvtDevHarness.Cli\Commands\ConfigResolver.cs:151 - no change, because it only forwards the mapped TFM into token expansion/defaults.
- src\RvtDevHarness.Cli\Commands\InstallShimCommand.cs:314 (`SelectVersionedSourceDir`, `expectedTfm`) - no change; it matches bin subpath by `expectedTfm`, so 2027 will look for `...\Debug R27\net10.0-windows`. The `allowLegacyLayout` (<= 2024) at :322 is unaffected. Manifest/path logic is WP-MV.4.
- src\RvtDevHarness.Cli\Snippets\SnippetPlumbing.cs:141 - no change; forwards.
- src\RvtDevHarness.Cli\Snippets\DotnetBuildSnippetCompiler.cs:61 - no change to the call; the bin path becomes `...\bin\Debug R27\net10.0-windows\RvtSnippet.dll` for 2027.

### Other hard-coded net8 Revit-impl assumptions in the CLI
- DotnetBuildSnippetCompiler.cs:100-170 embedded `SnippetProject` constant (and its documented twin `templates\Snippet.csproj.template`): has `Configurations` Debug R24;R25;R26 and TFM/package groups only for 2024/2025/2026 (lines 117-146, 152+). A 2027 `eval`/`query` would produce no TargetFramework. NOT changed here (it is a csproj/template change outside this WP's scope and the two copies must stay identical); flagged to the orchestrator as a gap to assign to the csproj/template WP (see section 10).
- InstallMcpCommand.cs:218,249,258 `net8.0`: the MCP exe's own TFM; no change.
- All other `net8` hits in src\RvtDevHarness.Cli are comments about the loaders; no change.

## 6. Tests
File: tests\RvtDevHarness.Tests.Unit\RevitVersionMapTests.cs, test `TfmFor_MapsYearToFramework(string version, string expected)` (lines 10-19).
- Existing cases 2019/2023/2024 net48 and 2025/2026 net8.0-windows stay.
- Remove the `[TestCase("2030", "net8.0-windows")]` line (line 15); it asserts the old mapping and would now be wrong.
- Add `[TestCase("2027", "net10.0-windows")]`, `[TestCase("2028", "net10.0-windows")]`, `[TestCase("2030", "net10.0-windows")]`. (2023, 2024, 2026 already present; do not duplicate.)
- Add one `[Test]` `ExpandTokens_Tfm_ForRevit2027_IsNet10`: `Assert.That(RevitVersionMap.ExpandTokens("bin/{tfm}", "2027"), Is.EqualTo("bin/net10.0-windows"));`
- Existing throw tests (non-year, out of range) stay unchanged and must still pass.
- Other tests asserting a bin path/TFM for years > 2026: engineer greps `tests\RvtDevHarness.Tests.Unit` for `2027|2030|2028` and `net8.0-windows`; any assertion that expects net8.0-windows for a year >= 2027 is updated to net10.0-windows and listed in the report (add the file to the Files table first only if one exists; the pre-read grep for `TfmFor` found only RevitVersionMapTests.cs, so none is expected). If one is found outside the table, report it rather than edit.

Red proof (BEFORE editing RevitVersionMap.cs, no git stash/restore): edit the test file only, run `dotnet test` filtered (or the unit script) and show the 2027/2028/2030 cases and the ExpandTokens test FAIL with `Expected: "net10.0-windows" But was: "net8.0-windows"`. Then make the source change and show them pass.

## 7. Verification
Run from `C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness`:
1. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Cli\RvtDevHarness.Cli.csproj -c Debug` - 0 errors.
2. `pwsh -File C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\run-unit-tests.ps1` - baseline 2823 passed, 1 skipped; expect the same skip count, 0 failed, passed = 2823 - 1 (removed 2030/net8 case) + 3 new cases + 1 new test = 2826 (state actual numbers in the report).
3. `C:\Users\mattycakes\.local\bin\graphify.exe update .` - completes.
Shim/Core TFM builds are not touched by this WP (Protocol is netstandard2.0, compiled into both); the full both-TFM build matrix is run by the orchestrator after WP-MV.2.

## 8. Boundaries
- No csproj, install-shim manifest/path (WP-MV.4), docs (WP-MV.5), snippet template changes. `ProtocolConstants.ContractVersion` must not change (no wire change); no new ops/fields.
- Safety rails in scope: none weakened. "Protocol: additive changes only; never renumber ExitCodes"; Protocol stays netstandard2.0, zero dependencies.
- Threat-model: TfmFor is not a security entry point; its input is the Revit version string from hotreload.json `{tfm}` tokens, `--revit-version`, and install-shim. Every path validates via `ParseYear` (4 digits, 2019-2099), unchanged: non-year, 3/5-digit, non-digit, 1999, 2100 still throw (existing tests). No path/case variants are introduced; TFM strings are fixed literals, never built from input.
- Shared working tree rules (verbatim): FORBIDDEN `git stash`, `git reset`, `git checkout -- <path>`, `git restore`, `git clean`, `git switch`, `git checkout <branch>`, `git commit`, `git add`. On MSB3027/MSB3021 (file in use) retry once, then report it as contention. Do the work yourself; do not spawn agents.
- Sibling WP-MV.2 may concurrently edit src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj, src\RvtDevHarness.Core\RvtDevHarness.Core.csproj, src\RvtDevHarness.Core\ChangeSetCapture.cs and scripts\build-matrix.ps1. Do not touch them; attribute any diff or build failure there to the sibling.

## 9. Done
1. `TfmFor("2027")`, `("2028")`, `("2030")` return `net10.0-windows`; `("2025")`, `("2026")` return `net8.0-windows`; `("2019")`, `("2023")`, `("2024")` return `net48` (the test table proves this).
2. `git diff --stat` scoped to the two files in the Files table shows only those two changed.
3. RevitVersionMap.cs no longer contains the literal `year <= 2024 ? "net48" : "net8.0-windows"`; it contains `net10.0-windows` once in code (the doc comment also names it).
4. Red evidence (failing output before the source edit) is included in the engineer's report.
5. Verification steps 1-3 pass with the stated numbers.
6. `ContractVersion` unchanged (`git diff` of the Files table shows no Protocol constant edits).

## 10. Research gaps
none for this WP. Orchestrator note (not UNVERIFIED): the embedded Snippet csproj in DotnetBuildSnippetCompiler.cs:100+ and templates\Snippet.csproj.template lack 2027 (net10.0-windows, Nice3point 2027.0.*) groups; assign to a WP (likely the csproj/template WP) that owns both copies together with whichever test checks they match.
