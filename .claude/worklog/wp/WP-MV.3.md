# WP-MV.3 - consumer-facing build surfaces for Revit 2023 / 2027

## 1. Objective
Make the snippet compiler template, its doc copy, the SampleAddin, the four h1-fixture csprojs and the sample snippets build for Revit 2023 and 2027 (and keep 2024-2026), and add a Revit-free drift guard on the version lists.

## 2. Plan items covered
execution-strategy.md "Phase MV" WP-MV.3; plan C:\Users\mattycakes\.claude\plans\cozy-splashing-mccarthy.md (WP-MV.3).

## 3. Analog
`src\RvtDevHarness.Core\RvtDevHarness.Core.csproj` as WP-MV.2 left it (unstaged; read the file, do not edit it): the `<Configurations>` list, the five `RevitVersion` derivation lines (R23, R25, R26, R27, default 2024, in that order), one PropertyGroup per year with `DefineConstants`, the 2027 group `net10.0-windows` + `R27` + `EnableDynamicLoading`, Nice3point `2023.0.*` / `2027.0.*` with `ExcludeAssets=runtime`. Its `#if R23 ... #else <original> #endif` shape in `src\RvtDevHarness.Core\ChangeSetCapture.cs` is the analog for the snippets.

## 4. Files
| path | new/modify | what changes |
|---|---|---|
| src\RvtDevHarness.Cli\Snippets\DotnetBuildSnippetCompiler.cs | modify | `SnippetProject` constant body: R23/R27 configs, derivation, groups, packages, per-year DefineConstants R23..R27 |
| templates\Snippet.csproj.template | modify | identical csproj body change (existing test `EmbeddedTemplatesMatchTheRepoCopies` enforces identity) |
| samples\RvtDevHarness.SampleAddin\RvtDevHarness.SampleAddin.csproj | modify | R23/R27 as in the analog (it already has DefineConstants R24-R26) |
| tests\h1-fixtures\impl\H1Fixtures.Impl\H1Fixtures.Impl.csproj | modify | same |
| tests\h1-fixtures\impl\H1Fixtures.ReservedName\H1Fixtures.ReservedName.csproj | modify | same |
| tests\h1-fixtures\impl\H1Fixtures.ShimProbe\H1Fixtures.ShimProbe.csproj | modify | same |
| tests\h1-fixtures\core\H1Fixtures.Core\H1Fixtures.Core.csproj | modify | same (it link-compiles Core\ChangeSetCapture.cs which has `#if R23`, so it NEEDS the R23 define) |
| samples\snippets\element-parameters.cs | modify | `#if R23` branches for `new ElementId(123456L)` and the two `id.Value` |
| samples\snippets\selection.cs | modify | `#if R23` branch for `id.Value` |
| samples\snippets\warnings.cs | modify | `#if R23` branch for `id.Value` |
| tests\RvtDevHarness.Tests.Unit\DotnetBuildSnippetCompilerTests.cs | modify | add R23 and R27 test cases |
| tests\RvtDevHarness.Tests.Unit\RevitVersionListDriftTests.cs | new | drift guard (unit test; the repo-root mechanism exists) |

No `new TypeName(` construction-site concerns: no type or constructor changes. Out of scope with reason: `samples\snippets\document-info.cs` (no ElementId use); `tests\h1-fixtures\snippets\*.cs` (their `.Value` hits are `KeyValuePair`/`Nullable`/dictionary `.Value`, not ElementId, and `Invoke-H1Closeout.ps1` Build only builds the csprojs); `samples\RvtDevHarness.SampleAddin\*.cs` and fixture .cs files (grep for `\.Value|ElementId\(|IntegerValue` found no ElementId use). If an fixture csproj fails to compile for 2023/2027 because of its own .cs, STOP and report; do not edit the .cs.

## 5. Prescribed changes

### 5.1 Snippet template (`SnippetProject` const AND `templates\Snippet.csproj.template`)
Make the same edit in both; in the C# verbatim string every `"` is written `""` (existing lines 118-120 show it). Quote hook: `DotnetBuildSnippetCompiler.cs:117-120` (the Configurations + derivation lines) and `:131-175` (groups/packages). The template currently sets NO DefineConstants, so add them.
1. Line 117 becomes `<Configurations>Debug R23;Debug R24;Debug R25;Debug R26;Debug R27</Configurations>` (no plain Debug/Release, as before).
2. Derivation block, in this order: R23->2023, R25->2025, R26->2026, R27->2027 (each `Condition="'$(RevitVersion)' == '' AND $(Configuration.Contains('R2x'))"`), then the existing default `2024` line.
3. Add a `<!-- Revit 2023 / net48. -->` group before the 2024 one: `TargetFramework net48`, `DefineConstants $(DefineConstants);R23`.
4. Add `<DefineConstants>$(DefineConstants);R24</DefineConstants>` to the 2024 group, `R25` to 2025, `R26` to 2026 (before `EnableDynamicLoading`, as in the analog).
5. Add a `<!-- Revit 2027 / net10. -->` group after 2026: `net10.0-windows`, `DefineConstants ...;R27`, `EnableDynamicLoading true`.
6. Add ItemGroups for `'$(RevitVersion)' == '2023'` (versions `2023.0.*`) before 2024 and `'2027'` (`2027.0.*`) after 2026, both RevitAPI and RevitAPIUI with `<ExcludeAssets>runtime</ExcludeAssets>`.
7. Update the 2024-only comment text minimally (e.g. "Revit 2023 / net48", "Revit 2027 / net10"); add one comment line: "Per-year compile symbols R23..R27 let snippet source use `#if R23` (ElementId is 32-bit only on 2023)."
8. The two copies must stay byte-identical modulo `""` vs `"` and CRLF (test normalizes CRLF and trailing whitespace).

### 5.2 Four h1-fixture csprojs and SampleAddin
For each, apply the Core analog edit set (do not touch their other content, comments, ProjectReference, Compile links or Import):
1. `<Configurations>` -> `Debug;Release;Debug R23;Debug R24;Debug R25;Debug R26;Debug R27`.
2. Add the R23 and R27 derivation lines in the analog order.
3. Add 2023 group (net48 + `R23`) and 2027 group (net10.0-windows + `R27` + `EnableDynamicLoading true`).
4. Add 2023 and 2027 Nice3point ItemGroups (`2023.0.*`, `2027.0.*`, ExcludeAssets runtime).
5. SampleAddin only: update its header comment ("R25/R26" wording) and the version list in the pin comment to include 2023 and 2027.

### 5.3 Samples snippets (keep every non-R23 line byte-identical; `#if`/`#else`/`#endif` on their own lines, no indentation change to existing lines)
- `element-parameters.cs:6` -> `#if R23` / `var id = new ElementId(123456);` / `#else` / `var id = new ElementId(123456L);` / `#endif`.
- `:11` (`result = "No element with id " + id.Value + ...`) -> `#if R23` same line with `id.IntegerValue` `#else` original `#endif`.
- `:29` (`["id"] = id.Value,` inside the initializer) -> same three-line `#if R23 ... #else ... #endif` block (directives inside an initializer are legal).
- `selection.cs:15` and `warnings.cs:14` -> same pattern with `id.IntegerValue`.
- Add to `element-parameters.cs` header comment one line: "`#if R23` branches exist because Revit 2023's ElementId is 32-bit only (IntegerValue); the harness defines R23..R27 for snippets."
- `#if` is evaluated by the compiler after the wrapper embeds the body verbatim; if the wrapper does not embed the body verbatim (read `SnippetWrapper.cs:111-170`), report it.

### 5.4 DotnetBuildSnippetCompilerTests.cs (style: copy `Revit2025_UsesDebugR25AndNet8`, lines 78-87)
Add `Revit2023_UsesDebugR23AndNet48` and `Revit2027_UsesDebugR27AndNet10`; see section 6.

### 5.5 RevitVersionListDriftTests.cs (new, namespace `RvtDevHarness.Tests.Unit`, `[TestFixture]`)
Repo-root mechanism EXISTS: `RepoSource.RepoRoot` (`ImplUnloadHostSlotTests.cs:344`, internal static, walks up to `hotreload.json`; same assembly, so reuse it, do not add another walker). Rules:
1. A helper loads each csproj text via `XDocument.Parse`/`Load` (System.Xml.Linq); sources: `DotnetBuildSnippetCompiler.SnippetProject` (internal const; the Cli assembly already exposes it to this test project through the existing `EmbeddedTemplatesMatchTheRepoCopies` test), plus files `templates\Snippet.csproj.template`, `src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj`, `src\RvtDevHarness.Core\RvtDevHarness.Core.csproj`, `samples\RvtDevHarness.SampleAddin\RvtDevHarness.SampleAddin.csproj`.
2. For each: take `<Configurations>`, split on `;`, keep entries starting `Debug R`; assert the set equals exactly `{ "Debug R23","Debug R24","Debug R25","Debug R26","Debug R27" }` (message names the file and the set difference).
3. For each year yy in 23..27: find the `PropertyGroup` whose `Condition` equals `'$(RevitVersion)' == '20yy'`; assert exactly one exists, its `TargetFramework` equals `RevitVersionMap.TfmFor("20yy")`, and its `DefineConstants` contains `R{yy}`.
4. Use `[TestCaseSource]` over the five sources so a failure names the file. Expected years/configs are a literal array in the test, not derived from the files.

## 6. Tests
- `DotnetBuildSnippetCompilerTests.Revit2023_UsesDebugR23AndNet48`: Compile("// wrapper","2023"): exit Ok; `_runner.LastArguments` contains `-c "Debug R23"`; `AssemblyPath` ends with `bin\Debug R23\net48\RvtSnippet.dll`; ScratchDir equals `ScratchDir("2023")`; AND the written `RvtSnippet.csproj` text contains `Debug R23`, `'2023'` and `$(DefineConstants);R23`.
- `...Revit2027_UsesDebugR27AndNet10`: same with `Debug R27`, `bin\Debug R27\net10.0-windows\RvtSnippet.dll`, csproj text contains `Debug R27`, `'2027'`, `$(DefineConstants);R27`.
- Red note: the Configuration/TFM/path assertions already pass today (they come from `RevitVersionMap`, WP-MV.1); the csproj-text assertions are what go red before 5.1. Prove red by running these two tests BEFORE editing the template.
- `RevitVersionListDriftTests` (5 cases, one per source): config set equals R23..R27; each year group's TFM equals `TfmFor`; DefineConstants present. Red before the change for the snippet constant, the template file and the SampleAddin (they list only R24-R26); Shim and Core are already green (WP-MV.2 edits) - that is expected. Run the new test file first (before 5.1/5.2) and record the failures.
- Existing `EmbeddedTemplatesMatchTheRepoCopies` must stay green (proves the two template edits are identical).

## 7. Verification
All from `C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness`.
1. Red first: `pwsh -File C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\run-unit-tests.ps1` after adding only the tests; expect the 2 compiler cases and 3 drift cases (snippet const, template, sample) to FAIL.
2. After edits: same command; expect green, baseline ~2830 passed / 1 skipped plus the new tests (about +7), 0 failed.
3. `pwsh -File C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\build-matrix.ps1` (read-only use; do not edit it): Sample R23 and R27 OK, 15 builds OK, 0 skipped.
4. For each of the four h1 csprojs, with `-p:SkipAddinDeploy=true`: `dotnet build <csproj> -c "Debug R23" -p:SkipAddinDeploy=true` and `-c "Debug R27"` (and a quick `-c "Debug R24"` regression); each exits 0. Core fixture paths: `tests\h1-fixtures\core\H1Fixtures.Core\H1Fixtures.Core.csproj`; impl ones under `tests\h1-fixtures\impl\`.
5. Snippets offline (no CLI build-only flag exists; `query`/`eval` need Revit): in `C:\Users\mattycakes\.claude\jobs\32ff2915\tmp\snip-<name>-<yy>\` copy `templates\Snippet.csproj.template` as `RvtSnippet.csproj`, `templates\HotReload.targets`, and write `Snippet.cs` by hand mirroring `SnippetWrapper.Generate` for Query kind (usings from `SnippetWrapper.cs:29-36`, `[HarnessQuery]` class `RvtDevHarness.Eval.Snippet` with `doc`, `uidoc`, `result` locals and the snippet body inline; read `SnippetWrapper.cs:111-170`). Then `dotnet build RvtSnippet.csproj -c "Debug R23"` and `-c "Debug R27"` (also R24/R25/R26) for each of the four `samples\snippets\*.cs`; all exit 0. Negative control: build the ORIGINAL (pre-edit, taken from `git show HEAD:samples/snippets/element-parameters.cs`) for R23 and observe the `ElementId` ctor/`Value` error, proving the `#if` is what fixes it. Delete nothing outside that tmp dir.
6. `C:\Users\mattycakes\.local\bin\graphify.exe update .` finishes without error.
7. Existence checks in pwsh use `$env:LOCALAPPDATA`, never `%LOCALAPPDATA%`; none are needed here.

## 8. Boundaries
- Do NOT change: any `src\**` file other than `DotnetBuildSnippetCompiler.cs`, the `HotReload.targets` copies, `RevitVersionMap`, the Core/Shim csprojs, scripts.
- Rails in scope (CLAUDE.md "do not weaken"): the shim stays zero-dependency (untouched); impls reference only Revit API + BCL, never a harness assembly (fixture/sample csprojs add no ProjectReference/PackageReference except Nice3point API with `ExcludeAssets=runtime`; the Core fixture keeps `Private=false`). Snippet preflight/transaction gate/Save-Sync guard code is untouched; the `#if R23` edits change nothing the gate decides on (the preflight bans `.Save(`, `Transaction`, etc.; the new lines add none). Never bypass `-p:SkipAddinDeploy=true` (a deploy would copy into a real Revit add-ins folder).
- Threat model (what the change touches and each variant): the scratch template is written to `%LOCALAPPDATA%\RvtDevHarness\eval\<ver>` by `DotnetBuildSnippetCompiler` only through `env.LocalAppDataRoot`; tests use `_tempDir` (existing SetUp) so nothing writes to the real eval dir. New tests are read-only on repo files. Callers of the template: `query`, `eval`, `preview` (all via `ISnippetCompiler`) - one constant, covered by 5.1. Version keys: only the 5 years; unknown years still fall to `RevitVersionMap` handling (unchanged).
- Git: forbidden `git stash`, `git reset`, `git checkout -- <path>`/`git restore`, `git clean`, `git switch`/`git checkout <branch>`, `git commit`, `git add`. Prove red test-first, by inversion, or on a `git archive` copy, never by reverting the tree. On MSB3027/MSB3021 retry once, then report it as contention. Do not touch Revit, `install-shim`, `install-mcp`. Do the work yourself; do not spawn agents.
- Sibling WPs (concurrent; their diffs are not yours, do not touch): WP-MV.2 (under audit) - `src\RvtDevHarness.Shim\**`, `src\RvtDevHarness.Core\**`, `scripts\build-matrix.ps1`; WP-MV.4 (under audit) - `src\RvtDevHarness.Cli\Commands\InstallShimCommand.cs`, `tests\RvtDevHarness.Tests.Unit\InstallShimCommandTests.cs`, `scripts\h1\Invoke-H1Closeout.ps1`. `git status` already shows those modified; expect it.

## 9. Done
1. `git diff --stat -- <the 12 paths in the Files table>` shows only those paths; no other tracked file changed by this WP.
2. `SnippetProject` and `templates\Snippet.csproj.template` both contain `Debug R23`, `Debug R27`, and a DefineConstants line for each of R23..R27; `EmbeddedTemplatesMatchTheRepoCopies` passes.
3. Each of the five csprojs in the drift test lists exactly Debug R23..R27 and `RevitVersionListDriftTests` passes; the engineer's report shows the pre-change run failed for the snippet const, the template and the sample.
4. Run of `run-unit-tests.ps1`: 0 failed, count >= baseline + the new tests.
5. `build-matrix.ps1` reports 15 OK, 0 skipped.
6. The four h1 csprojs build for R23 and R27 (exit 0); the four sample snippets compile for 2023..2027, with the negative control failing on the unedited element-parameters.cs for R23.
7. `grep -c "#if R23" samples\snippets\element-parameters.cs` = 3, `selection.cs` = 1, `warnings.cs` = 1, and every pre-existing non-R23 line is unchanged (`git diff` shows only added lines for these three files).

## 10. Research gaps
none. Assumption to confirm during the red run, not a gap: `Debug R27` builds of the fixtures need the net10 SDK already proven by WP-MV.2's matrix; the snippet wrapper embeds the body verbatim (checked by the engineer in 5.3).
