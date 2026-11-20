VERDICT: PASS (0 blockers, 0 majors; 1 minor, 5 notes). The 2023 hazard is closed: a plain `Debug\net48` (2024-API) shim is no longer auto-selected for 2023, on the only CLI path that selects a shim bin. The 2024 legacy behaviour is unchanged. The closeout script parses, and its `[int]$ver` casts run only after the year regex has passed. One test gap: two mutants, `>= 2024` and `!= "2023"`, survive (F1).

# Audit WP-MV.4: install-shim bin selection for 2023/2026/2027, H1 script year checks, manifest decision [mech]

Auditor: Opus, fresh context, 2026-11-19. Spec: `.claude\worklog\wp\WP-MV.4.md`. The change under audit is unstaged in the working tree. Mutants ran on a `git archive HEAD` copy at `C:\Users\mattycakes\.claude\jobs\32ff2915\tmp\mv4\repo`, overlaid with the working-tree versions of `InstallShimCommand.cs`, `InstallShimCommandTests.cs` and the WP-MV.1 sibling files (`RevitVersionMap.cs` and its tests). The only write to the real repo is this file.

## Scope (git diff --stat, WP files only)

```
 scripts/h1/Invoke-H1Closeout.ps1                   | 18 +++----
 .../Commands/InstallShimCommand.cs                 |  8 ++--
 .../InstallShimCommandTests.cs                     | 55 ++++++++++++++++++++++
 3 files changed, 69 insertions(+), 12 deletions(-)
```

`Set-H1Session.ps1` and `RvtDevHarness.Shim.addin` are unmodified (they do not appear in `git status`). The other dirty files in the tree belong to WP-MV.1 (staged) and WP-MV.2 (Shim/Core csproj, ChangeSetCapture, PreviewDecisions, PreviewSandbox, PySandbox, build-matrix.ps1). None of them come from this WP.

## Spec conformance

| Spec item | Status |
|---|---|
| 5.1.1 `allowLegacyLayout = revitVersion == "2024"` | Present at `InstallShimCommand.cs:322`. `CompareOrdinal(revitVersion` has 0 hits. |
| 5.1.2 three doc comments | Updated at L267, L304 and L346. The `≤ 2024` text has 0 hits. Wording: L304 reads "for Revit 2024 only (the csproj's fallback year)", which nests parentheses inside a parenthetical. Cosmetic only. |
| 5.1.3/5.1.4 hint and error path unchanged | Confirmed (L323, L333-L335). |
| 5.1.5 no other member changes | Confirmed: the diff touches only L267, L304, L322 and L346. |
| 5.2.1-5.2.7 script rows | L14, L110, L111, L367, L438-L444 and L524 match the prescription. L524 is the spec's "L522"; it shifted by +2 after the C5 edit. Rows deliberately left alone: L11, L22, L105, L660 (spec "L658") and L677 (spec "L675"). |
| 5.4 manifest unchanged | Confirmed. |
| 6 tests 1, 2, 4, 5 | Present at L407, L420, L431 and L444. Test 3 was skipped as instructed, and L359 is the 2024 regression test. |

Nothing outside the Files table was added.

## Findings

| Id | Sev | Where | What | Scenario | Fix |
|---|---|---|---|---|---|
| F1 | minor | `InstallShimCommandTests.cs:407-459` vs `InstallShimCommand.cs:322` | The new tests pin "plain Debug is refused" only for 2023. Two mutants of the rule survive the whole `InstallShimCommandTests` fixture: M2 `CompareOrdinal(revitVersion,"2024") >= 0` and M5 `revitVersion != "2023"`. | M5: `install-shim --revit-version 2022` (a supported year, since `TfmFor` maps 2019-2024 to net48) auto-selects `bin\Debug\net48`, the 2024-API shim. This is the same hazard as the one the WP closes, with every test green. M2: a `Debug\net8.0-windows` dir is produced by `dotnet build -c Debug -p:RevitVersion=2025`, because the csproj respects an external RevitVersion. That dir is then auto-selected for 2026, a 2025-API shim installed into 2026. | Test-only. (a) Add `SelectSource_2022_OnlyLegacyDebugNet48_Refused`, which kills M5 and any other "<2024 except 2023" variant. (b) Add `SelectSource_2026_PlainDebugNet8_Refused`: only `Debug\net8.0-windows` exists, assert null and that the detail contains `-c "Debug R26"`. That kills M2. |
| N1 | note | `Invoke-H1Closeout.ps1:111` | The regex `'^20(2[3-7])$'` keeps the script's style. PowerShell `$` also matches before a trailing LF: `"2027<LF>" -match` returns True. The `[int]` casts would then still succeed, but `$ver.Substring(2)` gives `"27<LF>"`, so the configuration becomes `Debug R27<LF>`. | Only reachable with a `-RevitVersion` value that contains a newline, or a stamp that does. The original regex had the same behaviour. | Optional: use `\z` instead of `$`, or `$ver = $ver.Trim()` before validation. |
| N2 | note (known gap, owned by WP-MV.3) | `tests\h1-fixtures\{impl\H1Fixtures.Impl,impl\H1Fixtures.ShimProbe,core\H1Fixtures.Core}\*.csproj` | The three fixture csprojs list `Debug;Release;Debug R24;Debug R25;Debug R26` only. There is no R23 and no R27 configuration, and the `RevitVersion` fallback is 2024. | `-Segment Build -RevitVersion 2027` builds `-c "Debug R27"`. The fixtures fall back to RevitVersion 2024 and net48, the build "succeeds" into `bin\Debug R27\net48`, and C5 then reports "not run" because the `net10.0-windows` dir is missing. 2023 fixtures silently get the 2024 API. | WP-MV.3: add R23/R27 configurations to the fixtures. |
| N3 | note (same hazard class, out of this WP's scope) | `src\RvtDevHarness.Cli\Snippets\DotnetBuildSnippetCompiler.cs:117-120` | The inline snippet csproj has `Configurations` set to `Debug R24;Debug R25;Debug R26`, with a 2024 fallback. | `query`/`eval --revit-version 2023` compiles a snippet against the 2024 API. 2027 builds net48 into `Debug R27\net48`, and the compiler then looks for `...\net10.0-windows\RvtSnippet.dll`. | WP-MV.3 (snippet template) should add R23/R27. Confirm the PM has this in scope. |
| N4 | note (pre-existing, reverse direction) | `RvtDevHarness.Shim.csproj:9-13` + `InstallShimCommand.cs:372-377` | The legacy layout for 2024 accepts any `Debug\net48` or `Release\net48`. If the human builds with `-c Debug -p:RevitVersion=2023`, the output is a 2023-API shim in `bin\Debug\net48`, and it is then installed into 2024. | Requires a deliberate external property. Low risk, because the 2023 API is mostly a subset of 2024. | None required. Possibly document it. |
| N5 | note | Engineer claim "L522" | The line numbers drifted after the C5 edit: L522 became L524, L658 became L660 and L675 became L677. The content matches. | none | none |

## Callers and paths that select a shim or core bin (the 2023 hazard on every path)

- `InstallShimCommand.Run` → `ResolveSourceDir` (L270) → `SelectVersionedSourceDir` (L308) → `MatchesVersion` (L348). This is the only place in `src\RvtDevHarness.Cli` with a legacy plain-`Debug` rule (grep for `"Debug`, `"Release`, `"bin"`, `CompareOrdinal`, `allowLegacy`).
- `--source` is used verbatim, as the threat model allows (out of scope).
- Core DLL in `install-shim` (`ResolveCoreDll`, L206): it uses `--core-source`, then the `hotreload.json` core entry, then a DLL beside the shim. The repo's `hotreload.json` core entry is `bin/{configuration}/{tfm}` with `configuration: "Debug R{rv}"`, so 2023 resolves to `Debug R23\net48`. There is no legacy fallback. The beside-shim fallback inherits the shim dir, which is now version-correct.
- `reload-core` / `ConfigResolver.ExpandAndValidate` (L130): the paths are token-expanded from `hotreload.json` with `TfmFor`, with no legacy rule.
- `InstallMcpCommand.ResolveSourceDir`: the MCP project is a version-agnostic net8 build and does not apply.
- `DotnetBuildSnippetCompiler`: a separate fallback, see N3.

## Reproduced verification

- `dotnet build src\RvtDevHarness.Cli\RvtDevHarness.Cli.csproj -c Debug`: `Build succeeded. 0 Warning(s) 0 Error(s)`.
- `pwsh -File scripts\run-unit-tests.ps1 -filter "FullyQualifiedName~InstallShimCommandTests"`: `Passed!  - Failed:     0, Passed:    22, Skipped:     0, Total:    22`.
- `pwsh -File scripts\run-unit-tests.ps1` (full suite): `Passed!  - Failed:     0, Passed:  2830, Skipped:     1, Total:  2831, Duration: 1 m 9 s`. This matches the engineer's 2830/1.
- AST parse of `Invoke-H1Closeout.ps1`: `parse errors: 0`.
- Regex `'^20(2[3-7])$'`:
  - Accepted: 2023 True, 2027 True.
  - Rejected: 2022 False, 2028 False, `02024` False, `"2024 "` False, `20237` False.
  - `"2027<LF>"` returns True (see N1).
- Greps:
  - `Invoke-H1Closeout.ps1`: `20(24|25)` 0, `Debug R25` 0, `-eq '2025'` 0.
  - `InstallShimCommand.cs`: `≤ 2024` 0, `CompareOrdinal(revitVersion` 0.
- Cast-site simulation over the validated domain:
  - 2023 and 2024: probe=False.
  - 2025 and 2026: probe=True, net8.0-windows.
  - 2027: probe=True, net10.0-windows.
  - Configurations: `Debug R23`..`Debug R27`.
- `[int]$ver` safety: the casts are at L367 (`Invoke-Build`), L439 (`Invoke-C5`) and L524 (`Invoke-Auto`). They are reached only through the dispatch at L711-L712 for the `Build`/`Auto` segments. For those segments, L110 has already ensured `$ver` is non-empty and L111 has enforced the regex. `Summary` (the only segment that skips the regex) dispatches only to `Invoke-Summary`, so a non-numeric `$ver` (for example from `closeout-foo.ndjson`) never reaches a cast. The guard leaves no cast that can throw.

## Mutants (archive copy, `InstallShimCommandTests` filter, 22 tests)

| Id | Mutation of L322 | Result |
|---|---|---|
| M0 | baseline `revitVersion == "2024"` | Passed 22/22 |
| M1 | `CompareOrdinal(revitVersion,"2024") <= 0` (the old rule) | KILLED by `SelectSource_2023_OnlyLegacyDebugNet48_RefusedWithR23Hint`. This reproduces the engineer's red. |
| M2 | `CompareOrdinal(...,"2024") >= 0` | **SURVIVED** (F1) |
| M3 | `true` | KILLED (2023 test) |
| M4 | `false` | KILLED by `SelectSource_R24Only_2024_AcceptsLegacyDebugNet48` |
| M5 | `revitVersion != "2023"` | **SURVIVED** (F1) |
| M6 | `int.Parse(revitVersion) < 2025` | KILLED (2023 test) |

Test 5 (`SelectSource_2027_PicksNet10_NotNet8`) depends on WP-MV.1's `TfmFor("2027") = net10.0-windows`, which is present in the staged `RevitVersionMap.cs:27-29`. Under the pre-MV.1 net8 mapping, its first half (only `Debug R27\net8.0-windows` present, so the result must be null) would fail. The red has been reasoned through and is real.

## Rail probes

- The WP touches no rail. It does not modify any shim, core, protocol, `ExitCodes`, gate/guard, token or transport code (diff stat above).
- Shim zero-dependency: this WP did not touch `RvtDevHarness.Shim.csproj`. Its current diff belongs to WP-MV.2 and is audited there. This WP added no dialog.
- `install-shim`'s entry points, per the spec's threat-model rows:
  - (a) `--source`: unchanged.
  - (b) Legacy layout: now exactly "2024", and segment matching stays `OrdinalIgnoreCase`.
  - (c) Versioned segments: tests 2/4/5 show they are accepted for 2023/2026/2027.
  - (d) A wrong TFM is rejected (test 5, first half).
  - (e) Non-year input: the existing `SelectSource_NonYearVersion_ReturnsNullWithHint` test is green.
  - (f) "02024" and "2024.0" are not equal to "2024". `TfmFor` rejects them before L322 anyway.
- Hint actionability: for 2023 and 2027 the hint is `dotnet build src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj -c "Debug R23"` / `"Debug R27"`. The shim csproj in the working tree (WP-MV.2) declares both configurations (`Configurations` L8) and maps them to net48/2023 and net10.0-windows/2027. A real `bin\Debug R23\net48` and `bin\Debug R27\net10.0-windows` already exist in the tree. The hint is actionable once WP-MV.2 lands.
- No live steps were needed or run. I did not run any closeout segment, `install-shim` or Revit.

## Spec quality notes

- Section 6 asks only for 2023 refusal tests. Because of that, the rule's other boundary (pre-2023 net48 years, and plain-Debug net8 for 2025+) has no test. A spec that changes a range comparison into an equality should list a test on each side of every former boundary (see F1).
- The 5.2 line numbers L522/L658/L675 are pre-edit positions. They are now L524/L660/L677 because the C5 edit adds 2 lines. The spec should say "pre-edit line numbers".
- The spec scopes "Debug R23/R27 missing" to the fixtures (N2) but does not mention the same fallback in the CLI's inline snippet csproj (N3). The PM should confirm that WP-MV.3 owns `DotnetBuildSnippetCompiler.cs`.
## Amendment A1 (re-audit, 2026-11-19)

VERDICT: PASS. F1 and N1 are closed. The verdicts for the original findings N2-N5 are unchanged.

Scope: the amendment adds two tests to `InstallShimCommandTests.cs` and changes the regex at `Invoke-H1Closeout.ps1:111` to `'^20(2[3-7])\z'`. Production `InstallShimCommand.cs` is byte-identical to the audited version (`diff -q` against the archive copy). The diff stat now also shows `src\RvtDevHarness.Cli\Snippets\DotnetBuildSnippetCompiler.cs` (+40/-?). That file belongs to sibling WP-MV.3 (see N3) and is not part of this WP.

### Status of F1 and N1

| Finding | Status | Evidence |
|---|---|---|
| F1 | closed | The new tests are `SelectSource_2022_OnlyLegacyDebugNet48_Refused` and `SelectSource_2026_PlainDebugNet8_Refused`. Each asserts a null result and that the hint contains `-c "Debug R22"` / `-c "Debug R26"`. Both former survivors are now killed (table below). |
| N1 | closed | The file's regex is `^20(2[3-7])\z`. `"2027<LF>"` and `"2027<CR><LF>"` now return False. |

### Mutants re-run

Run on the archive copy at `C:\Users\mattycakes\.claude\jobs\32ff2915\tmp\mv4\repo`, with the amended test file copied in, using the `InstallShimCommandTests` filter (24 tests).

| Id | Mutation of L322 | Result |
|---|---|---|
| M0 | baseline | Passed 24/24 |
| M1 | `<= 0` (the old rule) | KILLED, 2 failed: 2022 and 2023 tests |
| M2 | `CompareOrdinal(...,"2024") >= 0` | KILLED, 1 failed: `SelectSource_2026_PlainDebugNet8_Refused` |
| M3 | `true` | KILLED, 3 failed |
| M4 | `false` | KILLED, 1 failed: `SelectSource_R24Only_2024_AcceptsLegacyDebugNet48` |
| M5 | `revitVersion != "2023"` | KILLED, 2 failed: 2022 test and 2026 plain-Debug test |
| M6 | `int.Parse(revitVersion) < 2025` | KILLED, 2 failed |

These counts match the engineer's claims: M5 had 2 failed and M2 had 1 failed.

### Reproduced verification (real tree)

- `run-unit-tests.ps1 -filter "FullyQualifiedName~InstallShimCommandTests"` gave `Passed!  - Failed:     0, Passed:    24, Skipped:     0, Total:    24`.
- AST parse of `Invoke-H1Closeout.ps1` gave `parse errors: 0`.
- I read the regex out of L111 itself: `^20(2[3-7])\z`.
  - True for 2023, 2024, 2025, 2026 and 2027.
  - False for 2022, 2028, `02024`, `"2024 "`, `"2027<LF>"` and `"2027<CR><LF>"`.
- `[int]$ver` safety is unchanged: the casts still run only after this regex has passed (Build/Auto). `\z` is stricter, so no new input can reach a cast.
- Not re-run by me: the full suite. The engineer reports 2839 passed / 1 skipped. That run includes WP-MV.3 tests that are still in flight, and this amendment touches only tests and one regex.