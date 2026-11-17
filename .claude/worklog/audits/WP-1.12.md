# Audit WP-1.12: SaveSyncGuard refuses every save while a Python run is in flight (scope A), plus N-A2-1 OpenAtStartMatch [sec]

VERDICT: FAIL (0 blocker, 1 major, 1 minor, 10 note)

The production code is correct as far as reading and the unit tests can show. The verdict is FAIL because a few-token edit to the wiring of `Run` switches the feature off with every test still green (F1). The fix is test-only.

- **Auditor:** independent, fresh context, 2026-11-16. Nothing was fixed. The orchestrator saved this text, which the auditor returned.
- **Scratch copy:** `...\scratchpad\audit-1.12\repo`.
- **Runners:** `runner\amut.py` and `runner\engmut.py`.
- **Real tree:** MD5 checksums were unchanged by the audit.

## Scope

| File | Lines added |
|---|---|
| `PySandbox.cs` | +29 |
| `PySandboxDecision.cs` | +129 |
| `SaveSyncGuard.cs` | +32 |
| `PySandboxDecisionTests.cs` | +483 |
| `docs\h1-verification-fixtures.md` | +54 |
| `D12SaveRefusal.pushbutton\script.py` | new |

There is no change to any csproj, props or targets file.

## Spec conformance

| Section | Status |
|---|---|
| §5.2 | The enum values, `DecideSave` order, `ShouldCancel`, `SaveRefusalText` and the `PyRunFlag` lock, saturation and floor all conform. The file stays net48-safe. |
| §5.3 | The `Block` body matches the prescription. The GuardArmed log line is byte-identical to before. The handlers, `Allow`, `Restore`, `Attach` and `Detach` are unchanged. |
| §5.4 | Begin and End bracket `RunCore`. `OpenAtStartMatch` is used only by the `CloseCreated` guard, and the dedupe is unchanged. |
| §6 | The 26 new test cases are present (195 in the fixture), and exactly 3 tests were re-baselined. |

## Findings

| Id | Sev | Where | What | Scenario | Fix |
|---|---|---|---|---|---|
| F1 | **major** | `PySandboxDecisionTests.cs` `PySandbox_Run_FlagBracketsRunCore_OnEveryPath`; `PySandbox.cs:49` | The Begin pin is not anchored to the method's opening brace, and the control-flow counts on the `Run` slice omit `if`. | X6 (`if (keepRequested) SaveSyncGuard.BeginPythonRun();`), X6b and X6c survive. Under X6, a rolled-back run with the guard lifted executes `SaveAs` and writes the file. That is row S1, with every test green. | Pin the whole `Run` body in the same way as `Block`. Also pin `\b(?:if\|switch\|while\|for\|foreach\|goto)\b` == 0 on the stripped `Run` slice. |
| F2 | minor | no shim-wide caller map for Begin/End | Both are counted per file only. | K1: `EndPythonRun()` added in `AllowSaveAndSyncCommand` survives the full suite, so a human Allow mid-run clears the in-flight window. K2: an extra `BeginPythonRun()` in `KernelServices.InvokePython` survives the full suite, so the flag is stuck ON and every human save is refused for the session. | Add a shim-wide map: `\bBeginPythonRun\b`→{PySandbox.cs:1}, `\bEndPythonRun\b`→{PySandbox.cs:1}, `\bPythonRun\s*\.`→{SaveSyncGuard.cs:3}. Blank comments and exclude declarations. |
| N1 | note (residual) | `SaveSyncGuard.cs:33,65-74` | Through reflection, code can flip the flag OFF during a run; that has the same reach as the existing Allow/Set residual. New: reflective `BeginPythonRun` calls can leave the depth above 0, giving stuck ON, a DoS on the human's saves until restart. `RailSnapshot` does not watch the depth. | Needs code that already runs in-process with full trust. | Optional: `Run` compares the depth before Begin with the depth after End and logs SECURITY on a mismatch. |
| N2 | note (residual) | 1.5b F4(a)/(c) | Deferred work (Idling, ExternalEvent, PostCommand, timers) outlives the window. | A host-registered Idling handler saves after the run. | Record F4(c) as closed for in-call saves only. |
| N3 | note | `SaveSyncGuard.cs:207-210` | The `Block` catch is fail-open (this was already the case). | A `TypeInitializationException` lets a save through even while the guard is armed. | Optional: cancel inside the catch. |
| N4 | note | spec §8 | Other writers that are UNVERIFIED and not routed through these events: `Close(true)`, cloud save, `UIDocument.SaveAndClose`/`SaveAs`, `CopyModel`, `UpgradeFamilies`, and direct `os`/`System.IO` writes. | out of scope | Add them to the residual list. |
| N5 | note (pre-existing) | `SaveSyncGuard.cs:107-109` | The `Attach` subscriptions are unpinned. X17 and X17b survive. | A subscription is silently dropped. | Pin each `controlled.X += OnX;` == 1. |
| N6 | note | `PySandbox.cs:761-764`, `:883-893` | When `Equals` throws, the SECURITY text claims "was open before it". | A misleading log line. The outcome itself fails closed. | Optional: give the throw case its own text. |
| N7 | note | `Invoke-H1Closeout.ps1:548` | The `-Simple` substring match also matches the new SECURITY line. | C18 involves no Python run, so this is unlikely to matter. | None. |
| N8 | note | engineer report | The 96 KILLED needed a re-run of D5b and D5c. | none | Record it. |
| N9 | note | `script.py:136-168` | `save-active` matches the target by Title only. `open-file-save` does not refuse a path that is already open. | Only if WP-1.12 regresses and the human then types the real model's name or path. | Require that `PathName` is under `scratchDir`, and refuse a path that is already open. |
| N10 | note (positive) | design §7.4 "H1 fixture work (b)" | The save half of that row is now closed for in-call saves. | none | Docs update. |

## Reproduced verification

- **Builds**, each with 0 warnings and 0 errors:
  - Shim R24 and R25
  - Core R24 and R25
  - Mcp
  - Cli
  - Tests.Revit R24
- **Unit tests:** `run-unit-tests.ps1` gives `Passed! - Failed: 0, Passed: 2691, Skipped: 1, Total: 2692`.
- **Fixture filter:** 195/195.
- **§7.4 greps:** all as specified.

## Rail probes

- **Stuck ON:**
  - Begin cannot throw.
  - Every path out of `RunCore` passes through the `finally`.
  - A ThreadAbort still runs the `finally`.
  - Nesting is tracked by a counter.
  - The only remaining routes are a second caller (F2) and reflection (N1).
- **Callers:** `PySandbox.Run` has one caller, `KernelServices.cs:632`. Preview, Replay, Re-run and query/eval run no Python.
- **Reach:** no protocol path, ribbon command or Core code reaches Begin or End.
- **Block:**
  - When the guard is armed, behaviour and the log line are unchanged.
  - A non-cancellable event is logged and not cancelled.
  - The three handlers are routed.
  - The Revit API names were verified against `revit-api\references\2024`.
- **Rails:**
  - The 1.10b/c/d pins are green, and X25 is killed.
  - No PackageReference was added and no dialog was introduced.
- **Fixture:**
  - It never calls `Close(True)` and never syncs.
  - It refuses to run while the guard is armed.
  - `h1-s1.rvt` is written only under `scratchDir`.
  - It makes no retries.

## Mutants

- **Engineer sample:** 18/18 KILLED.
- **Fresh sweep (12 mutants):**

| Result | Mutants |
|---|---|
| KILLED | X25, X26, X27, X29 |
| SURVIVED | K1, K2 (F2); X6, X6b, X6c (F1); X17, X17b (N5) |
| Equivalent | X28 |

## Live rows owed (H1.5, R24 and R25)

| Row | Guard | Run | Expected |
|---|---|---|---|
| S1 | lifted | `new-project-saveas` | `fileWritten:false`; no file on disk; the in-flight SECURITY line is logged. |
| S2 | lifted | `save-active` on a throwaway | mtime unchanged; the in-flight reason is logged. |
| S3 | lifted, gate open | `new-project`, then `tx:keep` | Response has `kept`. A human Ctrl+S under `$sd` then writes the file, and no blocked line is logged. |
| S4 | armed | the same kept run | Ctrl+S is refused with the plain blocked line, no suffix. |
| S6 | lifted | `open-file-save` on a disposable copy | mtime unchanged; `closed:true`; the in-flight reason is logged. |
| S7 | n/a | n/a | Record "not run". |
| S8 | n/a | after the runs | Gate and guard are unchanged; no TaskDialog appeared. |

For S1, S2 and S6, also record whether the `save` field says `returned` or `threw:`.

## Spec quality notes

1. Pin the whole `Run` body, in the same way as `Block`. Add "Begin made conditional" to the mutant list.
2. New primitives with security meaning belong in a shim-wide caller map.
3. §8 is missing the stuck-ON DoS and the extra writers.
4. The S rows skip S5.
5. The fixture's identity check is weak.
6. The design rows for F4(c) and "fixture work (b)" need updating.

## Orchestrator decisions (2026-11-16)

This is the first FAIL on a [sec] WP, so it goes to `security-executor` as **amendment A1**.

| Finding | Decision |
|---|---|
| F1 | Pin the whole `Run` body and add the control-flow-keyword pin of 0. X6, X6b and X6c must die. |
| F2 | Add the shim-wide caller map, as prescribed, in `PySandboxDecisionTests.cs`. Do NOT edit `HumanCommandWiringTests.cs`. K1 and K2 must die. |
| N1 | Detect it, but do not restore. `Run` reads the depth before Begin and after End. On a mismatch it logs `SECURITY: python sandbox: run-in-flight depth changed across the run (before=X, after=Y)`. No set-to-value member is added. The stuck-ON DoS stays a residual, because it needs code that already runs in-process with full trust. Pin the detection. |
| N3 | Fail closed. Inside `Block`'s catch, wrap the cancel in its own guard: `try { if (args != null && args.Cancellable) args.Cancel(); } catch { }`. Re-baseline the `.Cancel()` pins to 2 (the decision path plus the catch path), and pin both placements. |
| N5 | Pin each of the three `Attach` subscriptions == 1, and each `Detach` `-=` == 1. X17 and X17b must die. |
| N9 | Harden the fixture. `save-active` requires the active document's `PathName` to be under `scratchDir` (OrdinalIgnoreCase, full-path prefix). `open-file-save` refuses when any open document's `PathName` equals the requested path. |
| N6 | No change. It is a residual: the outcome fails closed. |
| N2, N4, N10, S5 numbering | Docs follow-up after this WP: residual rows in the design doc, the F4(c) and "fixture work (b)" rows, and a note on the S5 gap in the fixtures doc. |
| N7, N8 | Recorded here. No action. |

---

# Re-audit after amendment A1

VERDICT: **PASS** (0 blocker, 0 major, 1 minor, 6 notes)

- **Auditor:** independent, fresh context, 2026-11-16. Nothing was fixed. The real tree's MD5 checksums were the same before and after.
- **Scratch:** `...\scratchpad\audit-1.12a1\`.

## Conformance

| Item | Status |
|---|---|
| F1 | `Run` is pinned whole-body by a literal `Is.EqualTo`, with no regex wildcard. The control-flow keyword count is 0. The pin was verified safe on both CRLF and LF. |
| F2 | A shim-wide map with 10 rows. |
| N1 | Detect-only, as decided. `End` runs first in the `finally`, and the detection cannot throw. |
| N3 | The catch now fails closed, for cancellable events only. The GuardArmed line is byte-identical. |
| N5 | Done, with a backreference that ties each handler to its own event. |
| N9 | Done. The CPython harness ran 21 PASS and 0 FAILED. |

## Findings

| Id | Sev | What |
|---|---|---|
| A1-F1 | minor | No pin on the identity of the `PyRunFlag` type. A nested no-op `PyRunFlag` shadow inside `SaveSyncGuard` (T13) compiles, and every test stays green. Suggested fix: a declared-types map plus a shim-wide `\bPyRunFlag\b` map. |
| A1-N2 | note | `ShimCode` has helper-level limits: unicode-escaped identifiers (T14, T15, T18, T19), quotes inside interpolation holes (T16), and `AllShimFiles` only scanning the top directory (T17). The 1.10b/c/d pins share all of these. Suggested fix: a separate WP to harden the helper. |
| A1-N3 | note | The N1 detection misses two cases: a reflective `End` during the run (masked by the floor at zero), and a stuck-ON depth set outside any run. The second still shows up live, because every human save logs the in-flight SECURITY line. |
| A1-N4 | note | The fixture's `scratchDir` check is only as strong as the value passed in (`C:\` makes it vacuous). The already-open check misses 8.3 names, UNC paths, junctions and hard links. |
| A1-N5 | note | Two of the WP files are LF in the working tree. Harmless; the pins were verified on both line endings. |
| A1-N6 | note | `execution-strategy.md` is modified, from the orchestrator's own worklog. |

## Verification

- Every DoD build: 0 warnings and 0 errors.
- `run-unit-tests.ps1`: `Passed! - Failed: 0, Passed: 2719, Skipped: 1, Total: 2720`.
- Filter `PySandboxDecision|HumanCommandWiring`: 256/256.
- Python harness: 21 PASS.

## Mutants

| Result | Mutants |
|---|---|
| KILLED | X6, X6b, X6c, K1, K2, X17, X17b, X17c, X17d, T1-T12, T9b, T11b |
| SURVIVED, deliberate source sabotage | T13 (A1-F1); T14-T19 (A1-N2) |

## Live rows

S1-S8 are as tabled in the re-audit. Two of them changed:

- **S2** now requires `scratchDir`, written in the same 8.3/long form as the reported `pathName`.
- **S6** now refuses a path that is already open.

N1 and N3 cannot be triggered live. Record them as covered by unit and source pins only.

## Spec notes

- The spec's `.Cancel()` == 1 is now 2, by decision.
- Pins on a security-relevant type should come with type-identity pins.

## Orchestrator decisions (2026-11-16)

- WP-1.12 + A1 is ACCEPTED and committed.
- A1-F1, A1-N2 and A1-N3 are recorded as **source-pin residuals**. That is the same decision as for 1.10d (final pin round, deliberate source sabotage only, with the same compensating control: a kernel edit needs a human `install-shim` and restart, plus review of the branch diff). There will be no A2 round.
- The `ShimCode` hardening (unicode escapes, `#if`, recursive scan, interpolation holes, a declared-types map) is filed as a **candidate follow-up WP**, to be scheduled before Phase 3. It covers 1.10d F1/F3/N1 and A1-F1/A1-N2 together.
- The following go to the post-1.12 docs follow-up:
  - A1-N4;
  - the first audit's N2, N4 and N10;
  - the S5 numbering gap;
  - the spec's `.Cancel()` text.
