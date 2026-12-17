# Audit WP-KG.5b-fix: DeltaPump follow-ups (F1-F5, N1)

Auditor: fresh context, 2026-12-17. Scratch copy: 40c8f1e plus the 3 in-scope files.

## Verdict: PASS

All items are met. 15 of 19 mutants were killed by the unit tests, 16 counting the property probe, and every round-1 survivor (M13/M14/M15/M20) is now killed.
- **Property probe:** 400/400 runs passed at both failure profiles, with a fake clock, drain stalls and a final drain at budget 1. 678 per-document convergence checks, 0 ids lost, and 166k dropped edges counted exactly.
- **Overrun bound:** a pump overruns its budget by at most one sub-batch plus the write. No read other than the pump's first starts late.
- **Engineer's calls:**
  - Count-on-success is correct.
  - The public ctor on an internal class is fine.
  - The exemption per pump, not per document, is correct.
- **Verification:**
  - filtered: 29/29
  - full suite: 3018 passed, 0 failed
  - Core matrix R23-R27: OK

| id | severity | finding | disposition |
|---|---|---|---|
| m1 | minor | No test covers "count only on success" (mutant F4f survives the suite) | KG.2d-b: add the test (writer obstacle, then retry, count 0 then 2) |
| m2 | minor | No test checks the counter accumulates (F4e, Exchange instead of Add, survives) | KG.2d-b: same test, second pump gives 4 |
| m3 | minor | No test checks the budget is measured from Pump entry (N1h `startMs=0` survives; real throughput loss) | KG.2d-b: test with a clock starting at an offset of 10,000 |
| n1 | note | `>=` vs `>` boundary | Accepted |
| n2 | note | Global progress but not fairness: a starved clock with a hot document starves other documents | KG.6: rotate the starting document per pump, together with the N3 tuning |
| n3 | note | Public ctor on an internal class | Accepted |

Spec notes:
- KG.5c status does not surface DroppedForeignEdges yet; that is a separate follow-up.
- GraphSource.cs was edited by both KG.5b-fix (doc lines) and KG.5c.
