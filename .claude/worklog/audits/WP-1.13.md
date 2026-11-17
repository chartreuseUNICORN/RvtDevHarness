VERDICT: PASS (0 blocker, 0 major, 0 minor, 8 note)

# Audit WP-1.13 - Python host registry text hardening: bidi/C1 sanitising, honest same-identity wording, re-sanitised line builders [sec]

Auditor: independent, fresh context, 2026-11-16. I fixed nothing and edited no source in the real tree. Every claim below comes from a command I ran or a file:line I read. Mutants and probes ran only in a scratch snapshot.

## Scope and provenance
- The change is uncommitted on `feat/kernel-hardening-1.5` (HEAD `0a674c8`). `git diff HEAD --stat` over the two Files-table paths: `PythonHostRegistry.cs | 38`, `PythonHostRegistryTests.cs | 121`, 148 insertions, 11 deletions. The other modified paths in the tree belong to siblings: WP-1.11a (`PySandbox.cs`, `PySandboxDecision.cs`, `PySandboxDecisionTests.cs`) and WP-1.14 (`RequestDispatcher.cs`, `PythonBridge.cs`, `HarnessContract.cs`, new `RequestDispatcherUiThreadTests.cs`). The orchestrator owns `execution-strategy.md`. No csproj, props or targets diff, and the shim csproj is unchanged.
- The diff hunks in `PythonHostRegistry.cs` touch only `FirstRegistrationLine`, the `Sanitize` summary and condition, the new `IsUnsafeChar`, and the `ReplacementLine` summary and body. `Register`, `Clear`, `ClearIf`, `ReplaceIf`, `TryParseIdentity`, `Registration` and `RegisterResult` are byte-identical to HEAD. `PythonBridge.cs` is not modified by this WP.
- Snapshot `<scratchpad>\tree`: robocopy of the repo, with the six sibling-modified files taken back to `git show HEAD:` and the sibling's new test file removed. A `git hash-object --path` sweep over all tracked `src`/`tests`/`scripts`/`samples` files shows exactly the two WP files differing from HEAD, and their MD5s equal the real tree's (`7E8533F4...` and `7C266451...`). The snapshot is HEAD + WP-1.13 only.
- Real-tree `PythonHostRegistry.cs` MD5 at the start and end of the audit: `7E8533F41A45A99D28DA4D20BB65C113` (unchanged).

## Findings
| id | severity | file:line | what is wrong | concrete failure scenario | minimal fix (described diff) |
|---|---|---|---|---|---|
| N1 | note | PythonHostRegistry.cs:236-237 (`Sanitize` summary) | The sentence "mapped chars are not whitespace, so a leading or trailing one becomes '_' rather than being trimmed" is overbroad. `Char.IsWhiteSpace` is true for U+0009-U+000D, U+0085, U+2028 and U+2029, all of which are in the mapped set, so `Trim()` drops them at the edges before the map runs. The sentence holds only for the NEW chars (bidi, C1 other than U+0085). Behaviour is safe: my fuzz (P2: 20,000 random strings over CR, LF, TAB, U+0085, U+2028, U+00A0, U+3000, U+202E, U+2066, U+009B plus surrogates, random max) found 0 idempotence or leak failures. | Doc only; a reader may assume that a trailing CR becomes `_`. | Reword to "the bidi and C1 controls other than U+0085 are not whitespace, so a leading or trailing one becomes '_'; whitespace controls are trimmed first". |
| N2 | note | PySandbox.cs:752 (`SafeTitle`, sibling-owned, pre-existing caller) | `Sanitize` has a third caller the spec did not name: `PySandbox.SafeTitle(doc.Title)`. The widened map now also turns LRM/RLM/bidi isolates and C1 controls in DOCUMENT TITLES into `_` in Python-run log lines and answers. This is beneficial (the title is also untrusted) and no test pins a title with those chars (full suite green). | A legitimately RTL-marked title such as U+200F + `Plan` now reads `_Plan` in the log. Cosmetic. | none; spec note below |
| N3 | note | PythonHostRegistry.cs:129-131 (`Register`, unchanged) | The wider map increases sanitised-identity collisions. Probe P6: `pyRevit|C:/ext<U+202E>abc` then `pyRevit|C:/ext<U+2066>abc` gives `SameIdentity=True`. | A different registrant whose raw identity differs only in control chars is logged as "same identity". The new wording no longer gives an all-clear, and the identity is never a decision input, so this is acceptable. | none |
| N4 | note | PythonHostRegistry.cs:250 (cut, pre-existing) | `Substring(0, maxLength)` can split a surrogate pair. Probe P3: 63 x `x` + U+1F600 at max 64 leaves a lone U+D83D at the end. It stays idempotent and is not line-breaking (the UTF-8 log writer replaces it). | Cosmetic `?`/U+FFFD at the end of a 64-char engine. | Optional: when `char.IsHighSurrogate(text[maxLength-1])`, cut at `maxLength-1`. Carry. |
| N5 | note | PythonHostRegistry.cs:267-275 | Invisible format chars outside the orchestrator's list still pass: U+061C (carried by the spec), U+200B, U+2060-U+2064, U+206A-U+206F, U+FEFF, U+180E, plus homoglyphs. My exhaustive BMP sweep (P1) confirms the mapped set is EXACTLY the spec set, with nothing missing and nothing extra. | Evidence-quality spoofing only; none of these break a line or start a terminal escape. | Carry: decide in Phase 2 whether to map all of Unicode category Cf. |
| N6 | note | spec section 3 and threat model ("`PythonBridge.PythonHost`") | The status field is `KernelServices.PythonHost` (KernelServices.cs:651-667), not `PythonBridge.PythonHost`. It already re-sanitises both fields with the same bounds, so the trace holds. | n/a | Spec correction only. |
| N7 | note | tests (ExistingMappings / NeighbouringSafeChars) | Two of the 18 new tests cannot be red against the pre-change code by design. `Sanitize_ExistingMappings_Unchanged` is a regression guard, and `Sanitize_NeighbouringSafeChars_AreNotMapped` guards against an over-wide range. Both are real: my mutants M1-M4 (over-wide C1/bidi/U+202F/U+200D) are each killed only by NeighbouringSafeChars. The engineer's "17 red" is the 16 behavioural new tests plus the renamed wording test. | n/a | Spec wording note below. |
| N8 | note | `scripts\run-unit-tests.ps1:18` (fixed `unit-latest.trx`) | Every run, including siblings' concurrent runs, overwrites one trx. The engineer's 9-skip run therefore left no record. | The skipped-tests anomaly cannot be attributed test by test after the fact (see below). | Orchestrator: have engineers and auditors pass their own `--results-directory` and trx name. |

## Skipped-tests anomaly (engineer: Skipped 1 -> 9, Passed 2510 -> 2503, Total 2512 both)
- **Now:** my full real-tree run (`dotnet test ... --logger trx` into scratch) gives `Passed!  - Failed:     0, Passed:  2511, Skipped:     1, Total:  2512`. The only skip is `Resolve_LinkedTokenFile_IsRefused`, the known baseline skip: "Cannot create a symbolic link without privilege on this machine (IOException)".
- **The 9-skip run is unrecoverable.** `logs\dev\testresults\unit-latest.trx` was overwritten (N8), and there is no other trx from today in `%TEMP%`.
- **Cause: environmental.** I enumerated every skip-capable site in `tests\RvtDevHarness.Tests.Unit` (`Assert.Ignore`/`Inconclusive`). Each depends on the machine state or a concurrent process:
  - `HttpPortProbeTests` (3 tests on fixed ports 52100/52120/52140).
  - `StdioBridgeRoundTripTests` `OneTimeSetUp` (4 tests). It is ignored when `RvtDevHarness.Mcp.dll` is momentarily absent. Tests.Unit has a ProjectReference to Mcp, so a sibling's concurrent build of Tests.Unit or Mcp rewrites it.
  - `PipeServerAuthTests` (2 tests, `Inconclusive` on a squatter race).
  - The `HttpRoutingTests`/`HttpTransportTests` setups (port or URL-ACL).
  - `RepoPolicyTests` (icacls), `SessionTokenTests` (symlink privilege), `SkillCommandTests` (sln), `McpBearerTests` (non-Windows).
  - 8 extra skips fit, for example, StdioBridge 4 + port probe 2-3 + pipe 1-2. I cannot say which combination it was.
- **Reproduced mechanism:** I ran two full suites concurrently (`--no-build`, separate trx). BOTH runs skipped `TryBind_LogsEachFailedAttemptAtTheCallersLevel` ("Ports 52140/52141 are not both free on this machine.") on top of the baseline skip. So concurrent runs from WP-1.11a, WP-1.14 or their auditors produce exactly this kind of skip. The concurrent pair also showed `Total: 2521`: a sibling (WP-1.14, `RequestDispatcherUiThreadTests.cs`) rebuilt the unit bin mid-audit. Bin churn is happening during this audit too.
- **No regression hidden:** `PythonHostRegistryTests` and `PythonBridgeTests` contain no skip-capable call (grep). The targeted run is `Passed: 108, Skipped: 0, Total: 108`. Total was unchanged in the engineer's two runs (no test vanished). The HEAD+WP-only snapshot run has the single baseline skip. Attribution: concurrent sibling activity (WP-1.11a / WP-1.14 builds and test runs), not this WP.

## Reproduced verification (verbatim tails)
- Real tree, full: `dotnet test tests\RvtDevHarness.Tests.Unit -c Debug --logger "trx;..."` -> `Passed!  - Failed:     0, Passed:  2511, Skipped:     1, Total:  2512, Duration: 1 m 3 s - RvtDevHarness.Tests.Unit.dll (net8.0)`
- Real tree, spec 7.1 repeat: `--no-build --filter "FullyQualifiedName~PythonHostRegistryTests|FullyQualifiedName~PythonBridgeTests"` -> `Passed!  - Failed:     0, Passed:   108, Skipped:     0, Total:   108`
- Snapshot (HEAD + WP-1.13 only), full -> `Passed!  - Failed:     0, Passed:  2469, Skipped:     1, Total:  2470, Duration: 1 m 29 s`. This is 2452 (the WP-1.9b re-audit HEAD baseline) + 18 new: 11 bidi TestCases, C1, ExistingMappings, NeighbouringSafeChars, BidiAndC1_Idempotent, TryParseIdentity_Hostile, FirstRegistrationLine reflection, ReplacementLine reflection. The renamed test is not new. Real tree 2512 = 2470 + 42 from WP-1.11a.
- Real tree builds:
  - Shim `-c "Debug R24" -p:SkipAddinDeploy=true` -> exit 0, `0 Warning(s)` `0 Error(s)`.
  - Shim `-c "Debug R25" -p:SkipAddinDeploy=true` -> exit 0, `0 Warning(s)` `0 Error(s)`.
  - Tests.Revit `-c "Debug R24"` -> exit 0, `0 Warning(s)` `0 Error(s)`.
- Snapshot builds (`--no-incremental`), each `0 Warning(s)` `0 Error(s)`, exit 0:
  - Shim R24, Shim R25
  - Core R24, Core R25
  - Mcp Debug, Cli Debug
  - Tests.Revit R24
- Spec 7.4 greps:
  - `expected after a pyRevit Reload` over `src`/`tests` `*.cs`: 1 hit, `PythonHostRegistryTests.cs:291`. That hit is the `Does.Not.Contain` assertion the spec itself requires (accepted deviation; spec note). There are 0 hits in `src`.
  - `docs\agent-loop-design.md:268` (untouched, expected).
  - `Autodesk\.Revit|TaskDialog|MessageBox|InternalsVisibleTo|ShimLog` in `PythonHostRegistry.cs`: 1 hit, :24 "Revit-free and ShimLog-free" (pre-existing doc prose; accepted deviation).
- Done 1-4 hold. Done 5 (carried list in the engineer's report) is not visible to me; the carry-forwards are restated below.

## Spec conformance
- 5.1: `IsUnsafeChar` is exactly C0, U+007F, U+0080-U+009F, U+2028/9, U+200E/F, U+202A-U+202E, U+2066-U+2069. Signature kept; null and `maxLength <= 0` -> `""`; trim / cut / re-trim and ordinal behaviour unchanged; summary updated.
  - Exhaustive probe P1 runs all 65,536 BMP chars through `"a"+c+"b"`. Missing: none. Extra: only U+005F, which is a probe artifact (`_` itself yields `a_b`).
- 5.2: `FirstRegistrationLine` reads `Identity` once, re-sanitises both fields with the right bounds, and the text is unchanged.
- 5.3: `ReplacementLine` reads each `Identity` once, re-sanitises all four fields, and the same-identity tail is exactly as specified. The DIFFERENT tail is unchanged. The `ReplacementLine` summary is reworded verbatim. The class summary's "(a pyRevit Reload legitimately re-registers)" describes the registry never refusing, not the log line, so leaving it is within the spec's "only if" clause.
- 5.4: the untouchables are untouched (diff hunks above). Nothing beyond the spec was added.

## Rail probes (snapshot, scratch test fixture `ZAudit113Probes`, removed before the full snapshot run)
- **Public route, hostile identity** (P4): engine with U+202E, U+2066, U+009B, `[31m`, CR/LF, `[INF] forged`, U+2028, U+0085; path with U+200F, U+2067, 5,000 chars, CR/LF; registered twice through `Register`.
  - First line: 395 chars, 0 unsafe chars. Replacement line: 792 chars, 0 unsafe chars, `same=True`.
  - Tail: `...ppppppp'; same identity (the identity is self-asserted: this is not proof that the same extension registered).`
- **NonPublic rewrite** (P5): `_engine`/`_extensionPath` set to null on one registration and to 5,000-char strings with U+2066, CR/LF, U+009B, U+2029 on the other.
  - First line: `SECURITY: Python host registered (generation 1): '|'; the identity is self-asserted.` (no throw).
  - Replacement line: 494 chars, 0 unsafe chars, within the 848 bound.
- **CSI / C1**: U+009B and every U+0080-U+009F map to `_` (P1, P4). ESC (U+001B) was already mapped.
- **Surrogate at the cut** (P3): lone high surrogate kept, idempotent (N4).
- **No all-clear** (P7): `SECURITY: Python host REPLACED (generation 1 -> 2): was 'pyRevit|C:/legit', now 'pyRevit|C:/legit'; same identity (the identity is self-asserted: this is not proof that the same extension registered).` It contains none of `expected`, `benign`, `Reload`, `routine`, `safe` or `legitimate`. It still starts `SECURITY:`.
- **Every sink traced.** `Identity`/`FirstRegistrationLine`/`ReplacementLine`/`Sanitize(` over `src`:
  - `PythonBridge.cs:81` -> `SafeError(ReplacementLine(...))`
  - `PythonBridge.cs:86` -> `SafeError(FirstRegistrationLine(...))`
  - `KernelServices.cs:663-667` (`PythonHost` status) re-sanitises.
  - `PySandbox.cs:752` (`SafeTitle`; N2).
  - No other builder concatenates an identity. The log level of both call sites is unchanged (ERR via `SafeError`, both pinned by WP-1.9b's log-capture tests, which are green).
- **Slot check / CAS / SECURITY level**: `ClearIf`, `ReplaceIf`, `Register` and `Clear` are byte-identical. `PythonBridge.cs` restore logic is not in this diff. The `PythonBridgeTests`, including the WP-1.9b slot tests, are green (108/108).
- **Kernel hygiene**: the shim csproj is unchanged (only the pre-existing reference-only Nice3point packages). No PackageReference was added. No `TaskDialog`/`MessageBox` was added. The registry stays Revit-free.
- **net48 vs net8**: the shim builds clean on both TFMs (`??=` is already used pre-change). The bidi and C1 chars (Cc/Cf other than U+0085) are not `Char.IsWhiteSpace` on either framework, so trim behaviour is identical.

## Mutants (snapshot; anchor count 1 each; build `0 Error(s)` each; run against `PythonHostRegistryTests`, 60 tests; file restored, `restored=True` by MD5)
| id | mutant | result |
|---|---|---|
| M0 | pre-change condition (C0, 7F, 85, 2028, 2029 only) | KILLED, Failed 16: 11 bidi cases, C1, BidiAndC1_Idempotent, TryParseIdentity_Hostile, both reflection tests |
| M1 | C1 range to U+00A0 | KILLED (NeighbouringSafeChars) |
| M2 | bidi isolates U+2065-U+206A | KILLED (NeighbouringSafeChars) |
| M3 | embeddings to U+202F | KILLED (NeighbouringSafeChars) |
| M4 | U+200D-U+200F | KILLED (NeighbouringSafeChars) |
| M5 | C1 stops at U+009E | KILLED (MapsEveryC1Control) |
| M6 | first line: engine not re-sanitised | KILLED (FirstRegistrationLine reflection) |
| M7 | first line: path not re-sanitised | KILLED (same) |
| M8-M11 | replacement: each of the four fields raw, one at a time | each KILLED (ReplacementLine reflection) |
| M12 | first line: path bound 5000 | KILLED (path-cut assertion) |
| M13 | U+2069 dropped | KILLED (bidi case U+2069) |
| M14 | U+200E dropped | KILLED (bidi case U+200E) |
The renamed exact-text test is red against the old wording by construction (exact `Is.EqualTo` plus `Does.Not.Contain`).

## Carry-forwards
- Fixture finding (a), a finalizer registering after every window closed: ACCEPTED RESIDUAL. No code; WP-1.16 writes the design-doc row.
- 1.9b F6 (restore-by-CAS vs an off-thread re-registration; Phase 2 `pyhost.register()` on the UI thread), 1.9b N2 (Tests.Revit's public `PythonBridge` copy; Phase 2 discovery by assembly name plus `IsLive`).
- U+061C and the wider Cf set (N5): Phase 2 decision.
- Surrogate split at the cut (N4): optional.
- `docs\agent-loop-design.md:268` quotes the old wording: WP-1.16.
- `Sanitize` doc sentence (N1): fold into any later edit of the file.
- Process: per-run trx paths for concurrent agents (N8).

## Spec quality notes (for the PM)
- Section 6's "each new test below fails against the current code" cannot hold for `Sanitize_ExistingMappings_Unchanged` (a regression guard) or `Sanitize_NeighbouringSafeChars_AreNotMapped` (an over-wide guard). Say "red, or killed by a named mutant" (N7).
- Section 7.4 demands 0 hits for `expected after a pyRevit Reload` in `tests`, while section 6 requires a `Does.Not.Contain("expected after a pyRevit Reload")` assertion. The DONE grep contradicts the prescribed text (user rule section 3). Likewise `ShimLog` = 0 contradicts the pre-existing "ShimLog-free" prose at :24.
- The threat model names `PythonBridge.PythonHost`; the member is `KernelServices.PythonHost` (N6). The Files and analog sections missed the third `Sanitize` caller, `PySandbox.SafeTitle`, whose behaviour this WP changes (N2), and that file is a concurrent sibling's.
- The engineer boilerplate should give each runner its own trx path; the shared `unit-latest.trx` destroyed the evidence for the skip anomaly (N8).