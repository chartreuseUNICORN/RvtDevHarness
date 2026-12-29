VERDICT: FAIL (0 blockers, 1 major, 1 minor, 5 notes). Everything the spec prescribed is present and reproduces. N2 and N3 from the WP-MV.4 audit are closed: R23 builds resolve `Nice3point.Revit.Api.RevitAPI/2023.0.1`, and R27 builds land in `net10.0-windows`. The drift test kills all 6 mutants. The sample snippets compile for 2023-2027. The FAIL is F1. Now that a `Debug R23` snippet really compiles against the 2023 API, every `rvtharness preview` against Revit 2023 fails to compile. The cause is that `SnippetWrapper` emits `id.Value` into the preview failure preprocessor, and 2023 has no `ElementId.Value`. The spec placed `SnippetWrapper.cs` out of scope, and the plan said `ChangeSetCapture.cs` was the only `ElementId` use in `src\`. The engineer followed the spec, so the root cause is a gap in the spec. The WP still does not meet its objective ("the snippet compiler template ... build for Revit 2023").

# Audit WP-MV.3: consumer-facing build surfaces for Revit 2023 / 2027 [mech]

Auditor: Opus, fresh context, 2026-11-19. Spec: `.claude\worklog\wp\WP-MV.3.md`. The change is unstaged in the working tree. Scratch builds ran in `C:\Users\mattycakes\.claude\jobs\32ff2915\tmp\audit3\`. Mutants ran on a `git archive HEAD` copy at `...\audit3\mut`, overlaid with every modified/untracked working-tree file outside `.claude\`. The only write to the real repo is this file. The audit also built into the in-tree `bin`/`obj` folders: the fixtures, the unit tests and build-matrix.

## Scope (git diff --stat, WP files only)

```
 .../RvtDevHarness.SampleAddin.csproj               | 46 +++++++++++++++++++---
 samples/snippets/element-parameters.cs             | 13 ++++++
 samples/snippets/selection.cs                      |  4 ++
 samples/snippets/warnings.cs                       |  4 ++
 .../Snippets/DotnetBuildSnippetCompiler.cs         | 40 ++++++++++++++++++-
 templates/Snippet.csproj.template                  | 40 ++++++++++++++++++-
 .../DotnetBuildSnippetCompilerTests.cs             | 33 ++++++++++++++++
 .../core/H1Fixtures.Core/H1Fixtures.Core.csproj    | 33 +++++++++++++++-
 .../impl/H1Fixtures.Impl/H1Fixtures.Impl.csproj    | 35 +++++++++++++++-
 .../H1Fixtures.ReservedName.csproj                 | 35 +++++++++++++++-
 .../H1Fixtures.ShimProbe.csproj                    | 35 +++++++++++++++-
 11 files changed, 306 insertions(+), 12 deletions(-)
```

There is also one new untracked file, `tests\RvtDevHarness.Tests.Unit\RevitVersionListDriftTests.cs`. Together these are the 12 paths in the Files table and nothing else. The other dirty files (Shim/Core csproj, `ChangeSetCapture.cs`, `PreviewDecisions.cs`, `PreviewSandbox.cs`, `PySandbox.cs`, `build-matrix.ps1`) belong to WP-MV.2. The `DotnetBuildSnippetCompiler.cs` diff touches only the `SnippetProject` const (L111-L214). The snippet diffs have 0 deleted lines (`git diff --numstat`: 13/0, 4/0, 4/0), so every pre-existing line is byte-identical to HEAD. `git diff --check` is clean.

## Spec conformance

| Spec item | Status |
|---|---|
| 5.1.1-5.1.6 template const + file | Present in both copies, in the prescribed order: configs R23..R27; derivation R23, R25, R26, R27, then the 2024 default; a 2023 group (net48 + R23); R24/R25/R26 DefineConstants placed before `EnableDynamicLoading`; a 2027 group (net10.0-windows + R27 + EDL); 2023/2027 Nice3point ItemGroups with `ExcludeAssets=runtime`. |
| 5.1.7 comment | The comment line is present. The 2027 group comment reads "Revit 2027 / net10 (the net10 TFM is the Nice3point choice for 2027)", wording the engineer already disclosed. Cosmetic. |
| 5.1.8 identity | `EmbeddedTemplatesMatchTheRepoCopies` is green. |
| 5.2 four fixtures + SampleAddin | All five have the analog edit set. ProjectReference, `Private=false` (Core fixture), Compile links, Import and the other comments are untouched. The SampleAddin header and pin comment were updated. |
| 5.3 snippets | Matches the prescription. The `#if` blocks sit on their own lines and existing lines keep their indentation. The header comment line was added. |
| 5.4 compiler tests | `Revit2023_UsesDebugR23AndNet48` and `Revit2027_UsesDebugR27AndNet10` assert everything section 6 lists. |
| 5.5 drift test | Reuses `RepoSource.RepoRoot` and `XDocument.Parse`. Expected values are literals. `TestCaseSource` covers the five sources, and failure messages name the file and the set difference. |
| Done 7 grep = 3 | `element-parameters.cs` count is 4. The extra hit is the header comment line that 5.3 itself prescribes (spec contradiction, see the spec notes). |

Nothing was added outside the spec.

## Findings

| Id | Sev | Where | What | Scenario | Fix |
|---|---|---|---|---|---|
| F1 | major | `src\RvtDevHarness.Cli\Snippets\SnippetWrapper.cs:242` (emitted by `AppendFailuresPreprocessor`, used only for `SnippetKind.Preview`) | The generated preview wrapper contains `ids.Add(id.Value.ToString());`. Revit 2023 has no `ElementId.Value`: the 2023 `RevitAPI.xml` has 0 matches for `P:Autodesk.Revit.DB.ElementId.Value"`, and 1 match each for `IntegerValue` and `#ctor(System.Int32)`. Before this WP, `Debug R23` fell back to the 2024 API (the N3 bug), so the preview wrapper compiled. Now it compiles against 2023.0.1, and it fails. Nothing in the CLI refuses `preview` for 2023, since `PreviewCommand` goes to `SnippetPlumbing.Run(SnippetKind.Preview, ...)` with no year check. | `rvtharness preview --transaction x` against a live Revit 2023 fails for every snippet body. Reproduced with the wrapper's exact preprocessor text (lines 229-260 extracted) plus `result = 1;`, using the new template: `-c "Debug R23"` gives rc=1, `Snippet.cs(31,79): error CS1061: 'ElementId' does not contain a definition for 'Value'`. R24/R26/R27 give rc=0. With the HEAD template, `-c "Debug R23"` gives rc=0 against `Nice3point.Revit.Api.RevitAPI/2024.0.0`, which means this WP is what turns it red. Plan live check 4 ("`preview` of a wall ... on 2023") will fail. | Amend the WP (or add one) so that `SnippetWrapper.cs` and `SnippetWrapperTests.cs` are in Files. In `AppendFailuresPreprocessor`, replace the single L242 emission with five `AppendLine`s: `#if R23`, `foreach (var id in m.GetFailingElementIds()) { ids.Add(id.IntegerValue.ToString()); }`, `#else`, the existing L242 text, and `#endif`. The new per-year `R23` define makes this work. Add a unit assertion that the preview output contains `#if R23` and `id.IntegerValue`. Add a verification step that scratch-compiles a real `SnippetWrapper.Generate(..., Preview, ..., "t")` output for `Debug R23` and `Debug R26`, since 2026 has no `IntegerValue`, so the `#else` must stay. |
| F2 | minor | `tests\RvtDevHarness.Tests.Unit\RevitVersionListDriftTests.cs:26-33` | The drift guard covers 5 sources but not the 4 h1-fixture csprojs this same WP edits. The spec chose the 5 sources, so the engineer followed it. | A future Revit 2028 lands in the Shim, Core, template and sample, and the test goes green. The fixtures silently fall back to 2024. That is exactly how the N2 hazard arose. | Add the 4 fixture paths as `TestCaseData` rows. All 4 already pass: the same edit set is present and verified by the R23/R27 builds below. |
| N1 | note | `samples\snippets\element-parameters.cs` | `["id"] = id.IntegerValue` yields an `int` on 2023 and a `long` elsewhere. | The JSON shape is the same, so there is no visible difference. | none |
| N2 | note | `templates\agent-pack\skills\revit-csharp-addin\references\project-setup.md` | It still lists `Debug R24;Debug R25;Debug R26`. It is consumer-facing guidance outside this WP's Files. | none for the harness | The PM can decide whether a doc WP should update it. |
| N3 | note | rails | The new `R23..R27` symbols give snippets no new capability. See the rail probes. | none | none |
| N4 | note | spec 7.6 | I did not run `graphify update .` (it writes state, and it is the engineer's step). I did not rebuild `tests\RvtDevHarness.Tests.Revit`: no file it compiles changed in this WP. | none | none |
| N5 | note | line endings | git prints "LF will be replaced by CRLF" for `SampleAddin.csproj`. The working file is 111/111 CRLF, the HEAD blob is LF and `core.autocrlf=true`, so this is normal autocrlf noise. The content diff is minimal. | none | none |

## Reproduced verification

- Focused: `run-unit-tests.ps1 -filter "FullyQualifiedName~RevitVersionListDriftTests|FullyQualifiedName~DotnetBuildSnippetCompilerTests|FullyQualifiedName~EmbeddedTemplatesMatchTheRepoCopies"` gave `Passed!  - Failed:     0, Passed:    12, Skipped:     0, Total:    12, Duration: 74 ms`.
- Full suite: `run-unit-tests.ps1` gave `Passed!  - Failed:     0, Passed:  2839, Skipped:     1, Total:  2840, Duration: 1 m 8 s`. This matches the engineer's 2839/1.
- `pwsh -File scripts\build-matrix.ps1` reported Shim/Core/Sample x R23..R27 all `OK`, then `build-matrix: 15 built, 0 skipped, 0 failed`.
- Fixtures, all with `-p:SkipAddinDeploy=true`:
  - `H1Fixtures.Core` `Debug R23`: rc=0, 0 errors, 0 warnings, assets `"Nice3point.Revit.Api.RevitAPI/2023.0.1"`, output `bin\Debug R23\net48\` containing only the dll, pdb and stamp.json (no Protocol.dll, no RevitAPI.dll). This build also proves that the linked `ChangeSetCapture.cs` `#if R23` branch is active.
  - `H1Fixtures.Core` `Debug R27`: rc=0, 0/0, assets `"Nice3point.Revit.Api.RevitAPI/2027.0.20"`, output `bin\Debug R27\net10.0-windows\` (deps.json, runtimeconfig, dll, pdb, stamp).
  - `H1Fixtures.ShimProbe` `Debug R23`: rc=0, output `net48\`.
  - Result: N2 is closed.
- Snippets: hand-mirrored Query wrapper. The usings come from `SnippetWrapper.cs:29-36` and the attribute and class from L92-L131. The body is indented 12 spaces exactly as `AppendVerbatim` does, so the indented `#if` lines are what got tested. Template and HotReload.targets come from the working tree. Results for `element-parameters`, `selection`, `warnings` and `document-info` x `Debug R23`..`Debug R27`: all 20 gave rc=0 with 0 errors.
  - The `element-parameters` R23 build resolves `"Nice3point.Revit.Api.RevitAPI/2023.0.1"`.
  - Its bin holds `Debug R23\net48` and `Debug R27\net10.0-windows`.
  - Result: N3 is closed.
- Negative control: HEAD `element-parameters.cs` with `Debug R23` gave rc=1 with `error CS1503: Argument 1: cannot convert from 'long' to 'Autodesk.Revit.DB.BuiltInParameter'` (L28) and `error CS1061: 'ElementId' does not contain a definition for 'Value'` (L33, L51). With `Debug R24` it gave rc=0.
- Preview wrapper (F1): new template R23 gave rc=1 (CS1061 at L31). R24/R26/R27 gave rc=0. HEAD template R23 gave rc=0 (it resolved 2024.0.0).
- 2023 API facts were checked against `C:\Program Files\Autodesk\Revit 2023\RevitAPI.xml`:
  - `ElementId.#ctor(System.Int32)` 1, `#ctor(System.Int64)` 0, `IntegerValue` 1, `Value` 0.
  - `FailureMessageAccessor.GetFailingElementIds` (L145409), `FailureMessage.GetFailingElements` (L145685) and `Document.GetWarnings` (L252695) are present.
  - The literal `new ElementId(123456)` binds to `ctor(Int32)`, the exact match over the `BuiltInParameter`/`BuiltInCategory` overloads. The R23 build compiled.

## Drift-test mutants (archive copy, filter `RevitVersionListDriftTests`, 5 cases)

| Id | Mutation | Result |
|---|---|---|
| M0 | baseline | Passed 5/5 |
| M1 | SampleAddin: drop `;Debug R27` from Configurations | KILLED: `SampleAddin.csproj: Debug R* configurations drifted. Missing: [Debug R27]; unexpected: [].` |
| M2 | template: 2027 TFM changed to `net8.0-windows` | KILLED: `templates\Snippet.csproj.template: TargetFramework for 2027. Expected: "net10.0-windows" But was: "net8.0-windows"` |
| M3 | Core csproj: delete the 2026 group's DefineConstants | KILLED: `RvtDevHarness.Core.csproj: DefineConstants for 2026. Expected: String containing "R26" But was: <string.Empty>` |
| M4 | Shim csproj: add `Debug R28` | KILLED: `Missing: []; unexpected: [Debug R28].` |
| M5 | `SnippetProject` const: drop `Debug R27` (rebuild) | KILLED: `SnippetProject const: ... Missing: [Debug R27]` |
| M6 | `SnippetProject` const: delete the 2023 DefineConstants (rebuild) | KILLED: `SnippetProject const: DefineConstants for 2023. But was: <string.Empty>`. My first sed pattern for M6 did not match and only normalized CRLF, so that run "passed" vacuously. I re-ran M6 with a correct pattern, and it is killed. |
| M7 | restored | Passed 5/5 |

The new compiler tests are red without 5.1: the pre-change template contains neither `Debug R23` nor `Debug R27`, so the `csproj` text assertions fail. The drift test was red pre-change for the const, the template and the sample (each listed only R24-R26), and M1/M5 reproduce that class of failure.

## Rail probes

- Shim: this WP does not touch it. No PackageReference was added anywhere except the Nice3point API with `ExcludeAssets=runtime`. The fixture and Sample bins carry no `RevitAPI.dll`. The Core fixture keeps `Private=false` (no Protocol.dll in bin). No ProjectReference was added, and impls still reference only the Revit API + BCL. No dialog was added.
- Preflight vs the new snippet text: none of the `SnippetPreflight` patterns match the edited sample snippets (grep for `Transaction|.Delete(|Invoke(|dynamic|GetMethod|.Save|SynchronizeWithCentral` over `samples\snippets\*.cs` gave 0 hits). `#if`, `IntegerValue` and `new ElementId(123456)` are not refused.
- Could a snippet use `#if` to hide a token from preflight? No. Preflight runs a regex over the raw source, inactive branches included, so a directive cannot hide a forbidden token. It can only make a refusal stricter.
- Could a snippet use `#define`/`#undef`? No. These are compile errors after the wrapper's first tokens (CS1032).
- Could an unbalanced `#if false` disable the wrapper's trailing code? No. It needs an `#endif` before EOF (CS1027).
- Snippets could always use preprocessor directives (DEBUG/TRACE were defined). The new R2x symbols add no capability.
- Gate decision: it is still made on the loaded TYPE's `HarnessQuery` attribute, which the wrapper emits. Nothing in this WP touches it.
- `SkipAddinDeploy` was respected in every fixture build. No Revit, `install-shim` or `install-mcp` was used.

## Spec quality notes

- The plan (`cozy-splashing-mccarthy.md` L27) says `ChangeSetCapture.cs:445` "is the only `ElementId` code use in `src\`". That missed CODE GENERATED by `src\`: `SnippetWrapper.cs:242` emits `id.Value` into every preview wrapper (F1). The spec's verification 5 only mirrored the Query kind, so the preview-only emission never compiled for R23. A future version-surface sweep should grep string literals in generators, and should compile one wrapper of EACH `SnippetKind` per year.
- Done 7 (`grep -c "#if R23" element-parameters.cs` = 3) contradicts 5.3, which prescribes a header comment containing `` `#if R23` ``. The correct count is 4. Write the criterion as `^\s*#if R23` instead.
- The drift-test source list omits the 4 fixture csprojs that the same WP edits (F2). Since N2 came from fixture drift, they belong in the guard.
- Verification 5 tells the engineer to hand-mirror the wrapper. A small test-side helper that writes `SnippetWrapper.Generate(...)` output to disk would remove the risk of a mirror that does not match the real wrapper.
## Amendment A1 (re-audit, 2026-11-19)

VERDICT: PASS. F1 (major) and F2 (minor) are closed, and the amendment introduced nothing new. Notes N1-N5 still stand as written.

Scope: the amendment changes `src\RvtDevHarness.Cli\Snippets\SnippetWrapper.cs` (+5: one C# comment and four emitted lines) and `tests\RvtDevHarness.Tests.Unit\SnippetWrapperTests.cs` (+12, one test). `RevitVersionListDriftTests.cs` gained 4 fixture rows. WP-MV.2 is no longer dirty in the tree. These files are now dirty and belong to the concurrent WP-MV.5 docs engineer, not to this WP: `CLAUDE.md`, `README.md`, `.claude\skills\rvtharness\SKILL.md`, `templates\README.md`, and `templates\agent-pack\**`. One of those agent-pack files is `project-setup.md`, which was N2.

### Status of F1 and F2

| Finding | Status | Evidence |
|---|---|---|
| F1 | closed | The REAL `SnippetWrapper.Generate` output compiles for every year (details below). Preview built from HEAD wrapper text still fails on R23, so the amendment is what fixes it. |
| F2 | closed | The 4 h1-fixture csprojs are now `TestCaseData` rows (L32-L35). Both new fixture mutants are killed. |

### Real generated wrapper text (my own harness, not the engineer's `wrapgen`)

- **Harness:** a net8 console under `...\tmp\audit3\gen`, run in two copies in separate project dirs: `p-new` referenced the freshly built working-tree `rvtharness.dll` (md5 `bbcaa856...`), and `p-head` referenced the archive copy's `rvtharness.dll`, built from HEAD `SnippetWrapper.cs` (md5 `d29ca978...`). Each copy wrote `Generate(body, kind, null, tx)` output for Query, Eval (no transaction), Eval with `"t"`, and Preview with `"t"`.
  - My first attempt shared one `obj`, so both copies got the same dll and the comparison was vacuous. I discarded it and re-ran in separate dirs.
- **Eval/Query output unchanged:** Query, Eval and EvalTx are byte-identical between new and HEAD. Preview differs only by the four inserted lines `#if R23`, the IntegerValue line, `#else` and `#endif`. The `id.Value` line is unchanged.
- **Build matrix:** I built each real file with `templates\Snippet.csproj.template` + `HotReload.targets`, `-c "Debug R23"`..`"Debug R27"`.
  - New wrapper: Query 5/5, Eval 5/5, EvalTx 5/5, Preview 5/5, all rc=0.
  - HEAD Preview wrapper: R23 fails with rc=1, `error CS1061: 'ElementId' does not contain a definition for 'Value'`. R24-R27 give rc=0.
- **R26 uses the `#else` branch:** I took the new Preview text and changed `#if R23` to `#if true`.
  - R26 then fails with rc=1, `error CS1061: 'ElementId' does not contain a definition for 'IntegerValue'`, against assets `"Nice3point.Revit.Api.RevitAPI/2026.0.4"`.
  - R24 gives rc=0 against `2024.0.0`.
  - So the unmodified file compiles on R26 only because the preprocessor picks the `#else`/`.Value` line.
- **Column-0 directives:** the emitted `#if` lines are not indented. This is legal C# and compiled as shown. Preflight scans the user's snippet source, not the generated wrapper, so the new lines cannot cause a preflight refusal.

### Sweep claim (re-checked)

- I grepped `src\**\*.cs` (excluding bin/obj) for string literals containing `.Value`, `ElementId(`, `IntegerValue`, `GetElementIds` or `ElementId`. The only hits are `SnippetWrapper.cs:244` (the IntegerValue line) and `:246` (the Value line).
- The other StringBuilder users in Cli/Mcp are `McpConfigSnippets`, `TestCommand`, `CliToolRunner`, `HarnessTools` and `PreviewToolShaping`. None of them generates C#: their only `Autodesk` hits are a usings description string and prose.
- Shim and Core are compiled code, not generated code, and the WP-MV.2 matrix builds both for R23. The claim holds: `SnippetWrapper` is the only generator of Revit C#.

### Mutants (archive copy, amended files copied in; filter: drift + new wrapper test, 11 cases)

| Id | Mutation | Result |
|---|---|---|
| M0 | baseline | Passed 11/11 |
| MF1 | `H1Fixtures.ShimProbe.csproj`: delete the 2023 group's DefineConstants | KILLED: `H1Fixtures.ShimProbe.csproj: DefineConstants for 2023.` |
| MF2 | `H1Fixtures.Core.csproj`: drop `Debug R23` | KILLED: `Debug R* configurations drifted. Missing: [Debug R23]` |
| MW1 | `SnippetWrapper.cs`: delete the 4 new emissions (back to HEAD text) | KILLED: `Preview_FailurePreprocessor_UsesIntegerValueOnR23AndValueElsewhere` failed (the red reproduced) |
| M-restore | the original files restored | My first restore run still showed MW1's failure. `mv` of the `.bak` had kept an older mtime, so MSBuild skipped the recompile. After `touch` and a rebuild, `RevitVersionListDriftTests` + `SnippetWrapperTests`: `Passed!  - Failed:     0, Passed:    30, Skipped:     0, Total:    30`. |

The new test asserts the exact text: `#if R23` + IntegerValue line + `#else` + the byte-identical original + `#endif`. That pins both the R23 branch and the unchanged non-R23 line, which are the behaviour the finding named.

### Reproduced verification (real tree)

- Full suite (`run-unit-tests.ps1`): `Passed!  - Failed:     0, Passed:  2844, Skipped:     1, Total:  2845, Duration: 1 m 18 s`. This matches the engineer's 2844/1. The increase over the earlier 2839 is +1 wrapper test and +4 drift rows.
- I hit no MSB3027/MSB3021 file-lock errors.
- I did not re-run `build-matrix.ps1`. The amendment touches no Shim/Core/Sample file, and the earlier run gave 15 OK.