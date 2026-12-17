# Audit WP-KG.2a: net8 graph library (GraphStore, AsyncReadWriteLease, SpatialGrid)

Auditor: `auditor` (fresh context), 2026-12-17. The orchestrator transcribed the report, because the auditor has no write tool.
Base 86b6f82. The auditor ran everything in an isolated scratch copy, because the sibling KG.5a's red-phase test file was present in the tree.

**Verdict: PASS.** No blockers. The minor findings and the notes the orchestrator acted on go to WP-KG.2c.

## Findings

| id | severity | path:line | failure scenario | fix / disposition |
|---|---|---|---|---|
| F1 | minor | SpatialGrid.cs:125-131; GraphStore.cs:695 | Finite but extreme boxes (about ±1e308) give an infinite extent. Rebuild then throws OverflowException after ApplyDelta pass 2 has already mutated state: the data changes, the generation does not, and the grid is broken. | KG.2c: guard Rebuild against a non-finite extent (send everything to overflow), and refuse \|coord\| > 1e7 m in ValidateNode (`invalid-node`). Test both. |
| F2 | minor | GraphStoreTests.cs:759-765 | M26 survived: an upsert that does not move the grid box goes undetected. | KG.2c: add a B-side overlap query. |
| F3 | minor | SpatialGridTests.cs:31-63 | M12 survived: a grid origin fixed at 0 passes, because overflow masks it. | KG.2c: assert `OverflowCount == 0` and `Count == 3` after Rebuild. |
| F4 | note | GraphStore.cs:695 | M14 survived: the end-of-delta rebuild cannot be observed. | KG.2c: rename the test, or add an internal stat. |
| F5 | note | GraphStore.cs:942-945 | M20 survived: the case "upsert K#1, delete K, edge to K#1" is untested. Fuzzing shows the code is correct. | KG.2c: add the test (expect `dangling-edge`). |
| F6 | note | GraphStore.cs:454-500 | 20k elements stacked in XY with a filter that never matches take 33.5 s. The scan caps pairs, not work. | KG.2c: cap candidate visits at 10M (sets `Truncated`) and reuse one HashSet. |
| F7 | note | GraphStore.cs:690 | The stale mark survives deletion of the `$document` node. | KG.2c: drop the stale mark when the `$document` node is removed. |
| F8 | note | GraphStore.cs:830-843 | Deleting an absent K still cascades orphan K#… nodes. | Accepted. Recorded in the design-doc deviations. |
| F9 | note | GraphStore.cs:276-290 | Cursors with leading zeros are accepted. | KG.2c: refuse leading zeros. |
| F10 | note | GraphStore.cs:490-494 | `Truncated` is true at exactly the cap. | Accepted: the count is a lower bound. Document it. |
| F11 | note | GraphStore.cs:648-649 | The replace-out-edges From-mismatch refusal is an addition, and untested (M28). | KG.2c: add the test. Keep the rule. |
| F12 | note | tests\...\TestResults\ | Untracked trx output. | Not committed. |

## Judgement of the declared deviations

All accepted:
- `Documents()` returns the document key. Spec rule 13 is stale.
- The cascade uses an owner-key index.
- Cancellation is honoured only in pass 1.
- A null filter means an empty filter.
- The stale mark persists. See F7 for the one change.

## Verification (reproduced)

- Graph build: 0 warnings, 0 errors.
- build-matrix: 15 built, 0 failed.
- Mcp build: clean.
- Unit tests: Passed 2922, Skipped 1, Failed 0. That is 43 new tests: Lease 8, Grid 9, Store 26.
- Tests.Revit: builds.
- No CS0436 or CS1503.
- Flakiness: the 43 new tests passed 20 times in a row.
- Lease stress: 400 random acquires with cancellation leaked nothing.
- Mutation: 35 mutants (M01-M35). All were killed except M12 (F3), M14 (F4), M20 (F5), M26 (F2), M27 (scan cap, not required by the spec), M28 (F11) and M29 (cadence, which is grep-audited).

## Spec-quality notes

1. Rule 5(d)/§6.18 and rule 13 are stale against the overrides.
2. Rule 5c ("absent key is a no-op") conflicts with the cascade.
3. The threat model does not bound the extent.
4. MaxOverlapScan bounds pairs, not visits.
5. Grid tests should assert placement, not only hits.
6. "Decision 7" is undefined in the spec.
