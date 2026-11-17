# Audit WP-1.10d: final pins for the 1.10c F1/F2/F3 findings [sec, test-only]

VERDICT: PASS (0 blocker, 0 major, 3 minor, 5 note)

- **Auditor:** independent, fresh context, 2026-11-16. Nothing was fixed. The orchestrator saved this text, which the auditor returned.
- **Scratch copies:** `...\scratchpad\audit-1.10d\repo` (CRLF) and `repo-lf` (LF).
- **Mutants:** run with the multi-file `mut.ps1`, which adds probes Z1-Z11. Every mutant was restored.

## Scope

`HumanCommandWiringTests.cs` (+133/-8). The changes:
- caller map widened (`:308-312`);
- 7 tests added (`:339-454`);
- stripper verbatim branch widened (`:477`).

No shim code changed. Sibling WP-1.12 edits appeared after the real-tree run, so this WP's commit stages only this file.

## Conformance

| Finding | Status |
|---|---|
| F1 | Fixed: member-name patterns, owner-file pins, `using static` pin and alias pin. Y1, Y3, Y4, Y6, Y7, Y7b, Y10 and Y16 are killed. |
| F2 | Fixed for the named mutants: Accept-command entry anchor and class-shape test. Y8, Y9 and Y14 are killed. The class-shape check is not airtight (see minor F2 below). |
| F3 | Fixed: the stripper reads `@$"`, and the raw backstop `{PipeServer.cs=1}` plus `@$"` == 0 is in place. Y12 is killed twice. |

## Findings

| Id | Sev | Where | What | Scenario | Fix |
|---|---|---|---|---|---|
| F1 | minor | `:308-312`, `:389`, `:407` | The name pins miss verbatim identifiers (`@Open`) and Unicode escapes (`Open`). | Z1, Z2 and Z8 survive the FULL suite. A Close Gate edit opens the gate. Today's shim has neither form; its one `\u` is inside the char literal at `RailSnapshot.cs:345`. | Add `@?` before the names. Add a pin of 0 for `\\[uU][0-9A-Fa-f]{4}` outside literals, or a per-file map `{RailSnapshot.cs=1}`. |
| F2 | minor | `:441-454` | The class-shape tail pin checks only how the file ends. It does not prove that Execute is the only member. | Z6, a field initializer placed after Execute in `AcceptChangeCommand`, runs at construction and resolves the pending change. It survives the FULL suite. Open Gate and Allow cannot raise privilege this way, because the shim-wide map still catches the call. | Use a brace-balanced match from Execute to the namespace close. |
| F3 | minor | `:381-383` | The owner pins cover only the owner's file. A `partial` owner can move an unqualified call into a new file. | Z3 survives the FULL suite. | Add a pin that each owner `class` declaration occurs once and only in its owner file, or that `partial` == 0 in the owner files. |

## Notes

| Id | Note |
|---|---|
| N1 | The stripper still misreads strings inside interpolation holes (Z4) and raw `"""` strings (Z5). Both survive the full suite, and the shim has neither form today. A possible backstop: raw `"""` == 0, and a nested-hole regex == 0. |
| N2 | The `$@"` stripper case already passed on the old stripper. Only the `@$"` case proves the fix. |
| N3 | Z7: a statement before Accept in `PreviewDecisionEvent.cs` is not anchored. This path is kernel-private and not postable. |
| N4 | Y11, Y15 and Z9 (`Delegate.CreateDelegate`) survive. These are accepted residuals. Z10 (nameof) and Z11 (global using static) are killed. |
| N5 | The pins are brittle in the safe direction: they produce false reds only, with clear messages. |

## Reproduced verification

- Real tree, before the sibling edits: `Passed! - Failed: 0, Passed: 2665, Skipped: 1, Total: 2666`.
- Scratch, `~HumanCommand` filter: 61/61 on CRLF and on LF.
- Scratch, full suite: only the 3 known environmental failures.

## Mutants

| Result | Mutants |
|---|---|
| Killed (all required) | X3, X4, X5, X10, N1-N8, Y1, Y2, Y3, Y4, Y5, Y6, Y7, Y7b, Y8, Y9, Y10, Y12, Y13, Y14, Y16, Z10, Z11 |
| Survived, accepted residuals | Y11, Y15, Z9 |
| Survived, new findings | Z1, Z2, Z8 (F1); Z6 (F2); Z3 (F3); Z4, Z5 (N1); Z7 (N3) |

## Rail probes

None of the surviving bypass forms exists in today's shim. All the findings concern how well the pins catch future regressions. This WP is test-only.

## Spec quality notes

1. A fix text should name the exact spelling that fails. Here it should have named `@$"`, not `$@"`.
2. The requirement "only one member" needs a brace-balanced check.
3. A fix text for this class of pin should list the identifier-level forms up front: `@name`, `\uXXXX`, `partial` and aliases.

## Orchestrator decisions (2026-11-16)

- WP-1.10d is ACCEPTED and committed.
- Per the 1.10c decision, this was the **final pin round** on the human-command surface. F1, F2, F3, N1 and N3 are recorded as **residuals of source-text pinning**, together with Y11, Y15 and Z9. WP-1.16 adds them to the design doc's residual list, with the cheap backstops named above as candidate follow-ups.
- The compensating control for all of them is the same:
  - each one needs a deliberate edit to kernel source;
  - any kernel change needs a human `install-shim` and a restart;
  - the branch-end verifier and PR review read the shim diff.
