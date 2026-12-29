# Audit WP-MV.1: map Revit 2027+ to net10.0-windows in RevitVersionMap [mech]

VERDICT: PASS (0 blocker, 0 major, 0 minor, 4 note)

- **Auditor:** independent, fresh context, 2026-11-19. Nothing was fixed.
- **Scratch copy:** `C:\Users\mattycakes\.claude\jobs\32ff2915\tmp\mv1audit\base`, built from `git archive HEAD` plus the two staged WP files (`git show :<path>`). Both were confirmed byte-identical to the working tree with `cmp`.

## Scope

| File | Change |
|---|---|
| `src\RvtDevHarness.Protocol\RevitVersionMap.cs` | +6/-3: `TfmFor` three-way mapping (:27-29), its doc comment (:19-22), the `ParseYear` example list (:108) |
| `tests\RvtDevHarness.Tests.Unit\RevitVersionMapTests.cs` | +9/-1: 2030/net8 case removed; 2027/2028/2030 -> net10.0-windows added; `ExpandTokens_Tfm_ForRevit2027_IsNet10` added |

`git diff --cached --stat` shows only these two files, and neither has any unstaged edit. The other dirty paths in the tree (Shim/Core csproj and sources, `InstallShimCommand.cs`, `InstallShimCommandTests.cs`, `scripts\h1\Invoke-H1Closeout.ps1`, `scripts\build-matrix.ps1`) belong to the sibling WPs MV.2 and MV.4. `ContractVersion` is unchanged: the staged diff has no `ProtocolConstants.cs` hunk.

## Conformance

- **Prescribed 1:** the doc comment reads `"2019".."2024" -> net48, "2025".."2026" -> net8.0-windows, "2027" and later -> net10.0-windows`, and the ArgumentException sentence is kept. Only the line wrap differs from the spec.
- **Prescribed 2:** the code is the plain-statement form `if (year <= 2024) return "net48"; if (year <= 2026) return "net8.0-windows"; return "net10.0-windows";`. It adds no new `using`. The old ternary literal is gone, and `net10.0-windows` appears once in code.
- **Prescribed 3:** the message prefix `Revit version '{revitVersion}' is not a supported Revit year (` is unchanged, and the example list now reads `e.g. 2023, 2024, 2025, 2026, 2027`. Nothing in tests, src, scripts, skills, templates or docs matches the old `e.g. 2024, 2025` text.
- **Prescribed 4:** `MinSupportedYear`, `MaxSupportedYear`, `ShortFor`, `DefaultConfigurationFor` and `ExpandTokens` are untouched.
- **Tests:** match the spec section 6 exactly. No other unit test asserts a TFM or bin path for a year of 2027 or later: a grep for 2027+ year literals and `R27`+ configuration names finds hits only in `RevitVersionMapTests.cs`.
- **Boundaries:** inputs are still validated by `ParseYear`, which is unchanged, so the existing throw tests (non-year and out of range) still pass. The returned TFM strings are fixed literals and are never built from input.

## Caller review (src)

| Caller | Effect for 2027 | Verdict |
|---|---|---|
| `RevitVersionMap.cs:68` `{tfm}` | expands to `net10.0-windows` (pinned by the new test) | correct |
| `ConfigResolver.cs:151` | validation-only call (try/catch ArgumentException); return value discarded | unaffected |
| `SnippetPlumbing.cs:141` | validation-only; return discarded | unaffected |
| `InstallShimCommand.cs:314` | `expectedTfm` is matched against bin segments with `Equals(..., OrdinalIgnoreCase)` (`MatchesVersion` :358). For 2027 it now looks for `...\Debug R27\net10.0-windows`, which is what the sibling's Shim csproj now produces (`RvtDevHarness.Shim.csproj:52-54`). `allowLegacyLayout` (:322) is unaffected. | correctly affected |
| `DotnetBuildSnippetCompiler.cs:61` | the bin path becomes `bin\Debug R27\net10.0-windows\RvtSnippet.dll` | consistent, but see N1 |

No code in src compares a `TfmFor` result to `"net48"` or uses `StartsWith("net8")`. The only other year-literal branch is `InstallShimCommand.cs:322`, which is the 2024 legacy-layout check and is unchanged. The remaining `net8` hits in the CLI are the MCP exe's own `net8.0` (`InstallMcpCommand.cs:218,249,258`), comments about loaders, and the snippet project constant (N1).

## Findings

| id | sev | where | what | scenario | fix |
|---|---|---|---|---|---|
| N1 | note | `DotnetBuildSnippetCompiler.cs:100-170` (`SnippetProject`), `templates\Snippet.csproj.template` | The embedded snippet csproj has groups for R24/R25/R26 only. A 2027 `eval`/`query` would build with no TargetFramework for `Debug R27`, and the compiler would expect `bin\Debug R27\net10.0-windows\`. | `eval --revit-version 2027` fails at build. This is not a regression: before this WP it also failed (net8 path, no R27 group). | Out of scope; owned by WP-MV.3 (both copies together). |
| N2 | note | `RevitVersionMap.cs:28` | The mutant `year < 2027` survives. It is semantically equivalent to `year <= 2026` for integers, so this is not a test gap. | none | none |
| N3 | note | `RevitVersionMap.cs:19-22` | The doc comment re-wraps unevenly: "Throws" ends line 20, and line 21 is short. | none | Cosmetic re-wrap (optional). |
| N4 | note | spec section 7 step 3 | The auditor did not run `graphify update .` (read-and-run boundary; it regenerates a git-ignored cache). It is not evidence of correctness either way. | none | The orchestrator runs it after the merge. |

## Reproduced verification

- `pwsh -File scripts\run-unit-tests.ps1 -filter "FullyQualifiedName~RevitVersionMapTests"` (live tree): `Passed!  - Failed:     0, Passed:    35, Skipped:     0, Total:    35`
- `dotnet build src\RvtDevHarness.Cli\RvtDevHarness.Cli.csproj -c Debug`: `Build succeeded. 0 Warning(s) 0 Error(s)`
- `dotnet build src\RvtDevHarness.Protocol\RvtDevHarness.Protocol.csproj -c Debug` (netstandard2.0): `0 Warning(s) 0 Error(s)`
- `pwsh -File scripts\run-unit-tests.ps1` (live tree, which contains sibling edits): `Passed!  - Failed:     0, Passed:  2826, Skipped:     1, Total:  2827`
- Full suite in the isolated scratch copy (HEAD plus the WP only): `Passed!  - Failed:     0, Passed:  2826, Skipped:     1, Total:  2827`. This matches the spec's expected 2823 - 1 + 3 + 1 = 2826.

## Mutants

All runs were filtered to RevitVersionMapTests, in the scratch copy.

| Mutant | Result |
|---|---|
| old behaviour (`year<=2024` net48, else net8) | KILLED, 4 failed: `ExpandTokens_Tfm_ForRevit2027_IsNet10`, `TfmFor("2027")`, `("2028")`, `("2030")`. This matches the engineer's red run. |
| M1 `year <= 2027` for net8 | KILLED, 2 failed |
| M2 `year < 2026` for net8 | KILLED, 1 failed |
| M4 `year <= 2023` for net48 | KILLED, 2 failed |
| M5 `"net10.0"` instead of `"net10.0-windows"` | KILLED, 4 failed |
| M6 `year < 2027` for net8 | survived (equivalent mutant, N2) |

The scratch source was restored afterwards, and its hash was confirmed equal to the tree's.

## Rail probes

- WP-MV.1 touches no rail: gate, guard, token, preflight, sandbox, loader and trust boundary are all unchanged. `TfmFor` is not a security entry point. All three input routes (hotreload.json `{tfm}`, `--revit-version`, install-shim) still go through the unchanged `ParseYear`, which is checked by 10 throw cases that still pass. The new values are fixed literals.
- Protocol is still netstandard2.0 with zero dependencies, and the change is purely additive: no new ops or fields, and `ExitCodes` is untouched.
- No Shim file is part of this WP: no PackageReference and no dialog.

## Spec quality notes

- Section 5 calls the ConfigResolver and SnippetPlumbing calls "forwards" of the TFM. They are validation-only calls whose return value is discarded. The conclusion (no change needed) still holds.
- Section 9 item 3 ("contains `net10.0-windows` once in code (the doc comment also names it)") is satisfied. A grep-based check would count 2 hits, so the wording should say "once outside comments".
- The ParseYear message now lists 2027 as an example before any build path for 2027 exists end to end (snippet template, N1). This is harmless, but the docs WP (MV.5) should keep the message and the docs in step.
