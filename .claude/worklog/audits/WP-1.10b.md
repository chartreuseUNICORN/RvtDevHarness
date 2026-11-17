# Audit WP-1.10b: human-only commands refuse a run-posted invocation (Open Gate, Allow Save/Sync, Accept) [sec]

VERDICT: PASS (0 blocker, 0 major, 3 minor, 6 note)

- **Auditor:** independent, fresh context, 2026-11-16. Nothing was fixed. The orchestrator saved this text, which the auditor returned.
- **Scratch copy:** `...\scratchpad\audit-1.10b\repo`.
- **Mutant runner:** `mut.ps1`, which runs the engineer's 39 mutants plus 14 of the auditor's (X1-X14). Every mutant was restored, and the real tree was not modified.

## Scope

| File | Change |
|---|---|
| `OpenTransactionGateCommand.cs` | +11/-1 |
| `AllowSaveAndSyncCommand.cs` | +11/-1 |
| `PreviewDecisions.cs` | +12 (Accept guard and F1 stamp) |
| `ReRunLastCommand.cs` | +3 (F1 stamp) |
| `HumanCommandContextTests.cs` | +65/-7 (F2 pins and N5) |
| `HumanCommandWiringTests.cs` | new, 13 tests |

- `PySandbox*` changes belong to the sibling WP-1.11b and are not covered here.
- The shim csproj is unchanged, and the shim has 0 non-comment `TaskDialog`/`MessageBox`.

## Privileged-path inventory

| Primitive | Callers | Guarded? |
|---|---|---|
| `TransactionGate.Open()` | `OpenTransactionGateCommand.cs:30` only | Yes, at `:23`, the first statement in the `try`. |
| `SaveSyncGuard.Allow()` | `AllowSaveAndSyncCommand.cs:32` | Yes, at `:25`, the first statement inside `if (Active)`. Re-arm is unguarded. |
| `IssueReplayPermit()` | `PreviewDecisions.cs:249`, inside `Replay`, whose only caller is `Accept` | Yes, at `:55`. The guard runs before the store read, `TryBeginAccept` and the permit. |
| `PreviewDecisions.Accept` | `AcceptChangeCommand.cs:28` (ribbon) and `PreviewDecisionEvent.cs:72` (options bar) | Both callers go through the one guard. |
| `RestoreGateState`, `SaveSyncGuardState.Set` | `RailSnapshot` only | These only restore a snapshot, so they are not a way to raise privilege. |

The following are not bypasses:
- `ShimApp` buttons are bound by class name.
- Core has no reference to the shim.
- No `PostCommand` or `RevitCommandId` exists in `src`.
- "Repeat last command" and keyboard shortcuts resolve to the same command class.

## Findings

| Id | Sev | Where | What | Scenario | Fix |
|---|---|---|---|---|---|
| F1 | minor | `HumanCommandWiringTests.cs` (pin missing) | Nothing pins which shim-wide callers may use the raise primitives, nor the epoch-free openers `RestoreGateState(` and `SaveSyncGuardState.Set(`. | X4 adds `TransactionGate.RestoreGateState(true);` before the `try` in `OpenTransactionGateCommand.Execute`, so a posted Open Gate opens the gate. It survives the FULL suite. X5 adds `SaveSyncGuardState.Set(false);` before the Active check; it also survives the full suite. | Add a shim-wide, comment-stripped map of callers per primitive: `TransactionGate\.Open\(`→{OpenTransactionGateCommand:1}; `SaveSyncGuard\.Allow\(`→{AllowSaveAndSyncCommand:1}; `IssueReplayPermit\(`→{PreviewDecisions:1}; `RestoreGateState\(`→{RailSnapshot:1}; `SaveSyncGuardState\.Set\(`→{RailSnapshot:1, SaveSyncGuard:2}. Exclude declarations. |
| F2 | minor | `HumanCommandWiringTests.cs:111-134` | The Accept pin proves the guard comes first inside the `try`, but says nothing about code between method entry and the `try`. | X3 resolves the pending change as Rejected before the `try`. A posted Accept then destroys the human's pending decision, even though the guard refuses the Accept. | Anchor the regex at method entry. For Accept: `message = string.Empty; SafeInfo(...); try { <guard>`. For Open: `Execute(...) { try { <guard>`. |
| F3 | minor | `AcceptChangeCommand.cs:28` | Nothing pins the `commandData?.Application` passthrough. | X10 changes it to `?? <cached UIApplication>`. A direct `Execute(null, ...)` then passes rule 1. | Pin `PreviewDecisions\.Accept\(\s*commandData\?\.Application\s*,` == 1. |

## Notes

| Id | Where | Note |
|---|---|---|
| N1 | `PreviewDecisions.cs:66-71` | The friendly IsBusy refusal is now effectively unreachable, because rule 2 fires first. A human click while a request is queued now gives a SECURITY line instead of an INFO line. That is a false-positive alarm with no rail impact. The spec contradicted itself on this point (§5b.3). |
| N2 | `PreviewDecisionEvent.cs:88-90` | A refusal of an options-bar or ribbon Accept is visible only in the log. A click after the window still works, so the human is not locked out. Better UI feedback could come later. |
| N3 | early returns | Skipping `RibbonState.Refresh()` on refusal is correct, and it is pinned. |
| N4 | `ReRunLastCommand.cs:63`, `PreviewDecisions.cs:197-203`, `:234` | The paths that skip the unload stamp are paths where no impl code ran. `DisposeBracketed` never throws, so the stamp is always reached after impl code. F1 placement is correct. |
| N5 | engineer report | The engineer reported 40 mutants; the runner defines 39. All 39 were killed on re-run. |
| N6 | residuals | X1 (`#if NEVER_DEFINED`) and X2 (an always-false `if`) survive, because source pins cannot catch them. Carried over from 1.10a: N2 (24.9-day wrap, self-heals), N3 (reflection on the seams), N7 (net48 only through live row L6). |

## Lock-out analysis

- **Stamp count:** `MarkHarnessActivity(` appears exactly 6 times shim-wide, and that count is pinned. B2, S6 and X8 were killed.
- **Refusals:** a refusal writes no state.
- **IsBusy:** the slot clears on the next `ExternalEvent` pump, and that pump runs whenever Revit is idle enough for a human to click.
- **Long-lived ops:** no op that dispatches work is long-lived.
- **Input rule:** a real click passes it.

## Reproduced verification

- Unit tests: 2630 passed, 1 skipped, 2631 total, 0 failed.
- `~HumanCommand` tests: 41/41.
- Builds, each with 0 warnings and 0 errors:
  - Shim R24 and R25
  - Core R24 and R25
  - Mcp
  - Cli
  - Tests.Revit R24

## Mutants

53 were run:
- 47 were killed: all 39 of the engineer's, plus X6, X7, X8, X9, X11, X12, X13 and X14.
- 6 survived:
  - X3 (F2)
  - X4 (F1)
  - X5 (F1)
  - X10 (F3)
  - X1 and X2 (N6)

Because the scratch copy holds only the shim sources, three tests fail there for environmental reasons: `ContractVersion_StaysThree`, `EmbeddedTemplatesMatchTheRepoCopies` and `HarnessContract_InvokePythonDoc_NamesBothResponseTypes`. X4 and X5 produced exactly that same result.

## Rail probes

- No protocol path reaches the guarded commands.
- A `PostCommand` from any harness path lands in a guarded class inside the window.
- Calling `Execute(null, ...)` directly is refused by rule 1. That holds for Accept only through the passthrough that F3 asks to pin.
- The commands that lower privilege remain unguarded, and that is pinned.

## Spec quality notes

1. §5b.3 contradicts itself on the busy refusal (see N1).
2. §6b says ReRun has 0 `HumanCommandContext` references; after F1 it has 1.
3. §6b should have pinned the shim-wide map of callers to the raise primitives.
4. The §4 Files table is missing `ReRunLastCommand.cs` and `HumanCommandContextTests.cs`.
5. Carried over from the 1.10a audit: the N1 and N6 text corrections.

## Live rows (human, H1.5)

- L1-L6, from spec §7.
- An extra row on R25: after a Re-run and after an Accept, a hand click on Open Gate more than 3 s later still opens the gate.

## Orchestrator decisions (2026-11-16)

- WP-1.10b is ACCEPTED and committed.
- Follow-up **WP-1.10c** (test-only, with its own audit) covers F1, F2 and F3. X3, X4, X5 and X10 must die.
- N1 is accepted as is. A human click during a queued request logging SECURITY is a false positive with no rail impact. WP-1.16 records it, and corrects the spec's §5b.3 text.
- N2 (UI feedback) is deferred.
- N6 is a residual.
