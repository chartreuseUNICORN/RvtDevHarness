# Re-audit WP-KG.6 (6a + 6b) after KG.6a-fix and KG.6b-fix

Auditor: fresh context, 2026-12-17. Scratch copy: 10d87a4 plus the 10 in-scope files.

## Verdict: PASS (0 blockers, 0 majors, 2 minors, 4 notes)

Closed: 6a B1, M1, M2, m1-m6, n1; 6b F1, F2, F3, F5. Each is cited by line in the auditor's report.

No-dangling holds per document for every edge triple. Delta `links-to` uses `_listedKeys`, which is published at cursor Done; a failed completion disables the journal.

F1 was checked end to end with real GraphOps, journal, pump and BatchWriter (9 probes):
- a rollback re-read never deletes a never-known uid;
- a known uid that is really gone is deleted correctly;
- a pure commit and undo still delete.

Mutants: 14 of 16 killed; M7 survives (N1), and M11 is equivalent.

Verification:
- filtered: 113 passed;
- full suite: 3227 passed, 0 failed;
- matrix 15/15;
- greps clean;
- ContractVersion 3.

| id | sev | finding | disposition |
|---|---|---|---|
| N1 | minor | No test drives Record's catch → NoteFault (mutant M7 survives) | KG.4 carry: a throwing-collection test |
| N2 | minor | `RolledBack_AddedThenMissing_WritesNothing` is a no-regression test, not a red test | none |
| N3 | note | Composite and slot counters are not read anywhere | KG.4 carry: status = relay + composite + slot |
| N4 | note | Idle's Source guard is equivalent defence in depth | none |
| N5 | note | Revit-side mutants are not unit-observable | live rows |
| N6 | note | In-edges of a re-created node are not restored unless its dependents are re-read (same as Undone) | live row L4f |

Deviation rulings:
- split counters: ACCEPT (forced);
- public NoteFault: ACCEPT;
- `_listedKeys` at cursor Done: ACCEPT (equivalent);
- m1 id set from ReadConnectors: ACCEPT;
- `_tracked`: no race (volatile, replaced wholesale).

Live rows added for KG.8:
- L4e: plain rollback;
- L4f: edit-mode cancel with idling;
- L4g: preview that adds, then rollback;
- L1c: space count = rooms + spaces + areas;
- L2b: link removed, then a delta;
- L9: swallowed-fault counters at 0 (needs the KG.4 wiring).

## KG.4 carry list (accumulated)
- Snapshot write under `_serial`.
- 16 KB result refusal.
- Mcp bin: the HC DLLs; no AspNetCore except ModelContextProtocol.AspNetCore.
- Status: `swallowedFaults` (relay + composite + slot). HarnessCore exposes its two sink counters to GraphOps/status.
- Test: Record with a throwing collection gives SwallowedFaults == 1 (N1).
