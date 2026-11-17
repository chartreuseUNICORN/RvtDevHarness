# Audit WP-1.10c: pins for the 1.10b F1/F2/F3 findings [sec, test-only]

VERDICT: PASS (0 blocker, 0 major, 3 minor, 4 note)

- **Auditor:** independent, fresh context, 2026-11-16. Nothing was fixed. The orchestrator saved this text, which the auditor returned.
- **Scratch copies:** `...\scratchpad\audit-1.10c\repo` (CRLF) and `repo-lf` (LF).
- **Mutants:** the runner `mut.ps1` ran the engineer's X3, X4, X5, X10 and N1-N8, plus Y1-Y15 and Y7b. Every mutant was restored.

## Scope

`HumanCommandWiringTests.cs` gained 84 lines and lost none: 4 tests plus one test with 5 cases (:248-330). No shim source or csproj changed.

## Conformance

- **F1:** the caller map is at `:305-309`. It matches the fix text and the real shim exactly. The raw grep found nothing besides the declarations, the shim has no `using static`, method groups or self-calls, and the shim directory is flat.
- **F2:** the anchors are at `:260` (Open), `:270` (Allow) and `:282` (Accept).
- **F3:** the pin is at `:294`.
- **Mutants:** X3, X4, X5 and X10 are killed on both CRLF and LF.

## Findings

| Id | Sev | Where | What | Scenario | Fix |
|---|---|---|---|---|---|
| F1 | minor | `:305-306` | The `Open` and `Allow` patterns match only the qualified, invoked, no-whitespace forms. | These mutants survive the FULL suite: Y1 (an unqualified `Open();` inside `TransactionGate.IssueReplayPermit`, so every human Accept would also open the gate), Y3 (`Allow();` in `SaveSyncGuard.Restore`), Y4 (method group in `CloseTransactionGateCommand`), Y6 (`using static`) and Y7 (`Open ();`). Y7b (line break), Y10 (method group of Allow) and Y14 (a static ctor that runs Open before Execute) survive the filter. | Widen to `\bTransactionGate\s*\.\s*Open\b` and `\bSaveSyncGuard\s*\.\s*Allow\b` (no `\(`). Add owner-file pins: in `TransactionGate.cs`, `\bOpen\b` == 1; in `SaveSyncGuard.cs`, `\bAllow\b` == 1. Add a shim-wide pin of 0 for `using static` on TransactionGate, SaveSyncGuard and SaveSyncGuardState. |
| F2 | minor | `:294-301` | X3 still survives one frame up, in `AcceptChangeCommand.Execute`, or in its constructor. | Y8 resolves the pending change as Rejected before the Accept call; it survives the full suite. Y9 does the same in a constructor; it survives the filter. A run-posted Accept destroys the human's pending change. | Anchor `ExecuteEntry + try { var result = PreviewDecisions.Accept(commandData?.Application,`. Pin that the three guarded command classes have no constructors and no static initializers that call anything. |
| F3 | minor | `:351-356` `ShimCode.Tokens` | The comment stripper does not know `@$"` or `$@"`. A crafted literal blanks a real call. | Y12 survives the filter. The mutant is deliberately obfuscated, so the risk is low. | Use `(?:\$@\|@\$\|@)"(?:""\|[^"])*"` for the verbatim branch, or pin `@\$"` and `\$@"` == 0 in the shim. |

## Notes

| Id | Note |
|---|---|
| N1 | Y11 puts a `Resolve` inside `Describe(origin)`, a helper evaluated before the guard. The anchor pins the call site, not the helper bodies. This is a residual: catching it needs a semantic test. |
| N2 | Reflection in shim code (Y15) is invisible to source pins. This is the same residual as 1.10b N6, and human review covers it. |
| N3 | The pins are safe on both LF and CRLF. A few fixed single spaces give a false red only (the safe direction), except `Open (`, which F1 covers. |
| N4 | The declarations do not match the pins, and the `(?<!void\s+)` lookbehind is correct (Y2 is killed). |

## Reproduced verification

- Real tree, `run-unit-tests.ps1`: Failed 0, Passed 2653, Skipped 1, Total 2654.
- Scratch, `~HumanCommand` filter: 50/50 on CRLF and 50/50 on LF.
- On the LF copy, X3+X4 together fail 3 tests as expected.
- On the full scratch suite, 3 tests fail for environmental reasons only, as in 1.10b.

## Mutants

| Result | Mutants |
|---|---|
| Killed | X3, X4, X5, X10, N1-N8, Y2, Y5, Y13 |
| Survived the full suite | Y1, Y3, Y4, Y6, Y7, Y8 |
| Survived the filter (no full-suite run) | Y7b, Y9, Y10, Y11, Y12, Y14, Y15 |

## Rail probes

- The live shim has none of the bypass forms (no `using static`, method group, self-call or `@$"` literal). All three findings are about how well the pins catch future regressions, not about holes that exist today.
- The shim csproj is untouched.

## Spec quality notes

1. The 1.10b F1 fix text should have prescribed member-name patterns with no `\(`, plus owner-file pins.
2. For a posted Accept, the real entry point is `AcceptChangeCommand.Execute` and its constructor, not `PreviewDecisions.Accept`.

## Orchestrator decisions (2026-11-16)

- WP-1.10c is ACCEPTED and committed.
- F1, F2 and F3 go into **WP-1.10d**: test-only, the same file, with a short audit.
  - Y1, Y3, Y4, Y6, Y7, Y7b, Y8, Y9, Y10, Y12 and Y14 must die.
  - This is the last pin round on this surface. Whatever survives 1.10d is recorded as a residual, together with N1 and N2, instead of starting another round.
