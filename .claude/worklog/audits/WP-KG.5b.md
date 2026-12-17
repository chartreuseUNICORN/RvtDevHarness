# Audit WP-KG.5b: IGraphSource, ExtractionCursor, DeltaPump

Auditor: `auditor` (fresh context), 2026-12-17. The orchestrator transcribed this report. Base 9d34bde, run in a scratch copy containing only the 5b files.

**Verdict: PASS.** No blockers or majors. 18 of 22 mutants were killed.

A property probe ran 600 random sequences of add, modify, delete, undo-delete and bursts, with random budgets and injected read, writer and mid-read failures. It checked that the pump never throws, that record order holds, and that every unflagged document ends up with exactly the model's key set. No ids were lost.

Verification:
- filtered tests: 22/22;
- full suite: 3007 passed, 0 failed;
- build-matrix: 15/15;
- `%LOCALAPPDATA%\RvtDevHarness\graph` is absent.

| id | severity | finding | disposition |
|---|---|---|---|
| F1 | minor | Last-write-wins on a duplicate key is untested (M13) | KG.5b-fix |
| F2 | minor | The ForgetIds-after-write order is untested (M15); the wrong order would lose the uid map on a writer failure | KG.5b-fix |
| F3 | minor | MarkNeedsRebuild-after-write (M14) and the counter reset after the 3rd failure (M20) are untested | KG.5b-fix |
| F4 | minor | Edges with a foreign From are dropped silently, so the delta graph and the build graph can diverge invisibly | KG.5b-fix: count `DroppedForeignEdges`; 5c status reports it |
| F5 | minor | The ReadElements contract doesn't say that every written node's out-edges are replaced with exactly what was written | KG.5b-fix: add to the doc comment |
| N1 | note | No progress guarantee if Drain alone uses up the budget | KG.5b-fix: at least one sub-batch per pump |
| N2 | note | One un-encodable record flags every document in the batch | Accepted |
| N3 | note | 100 ids per sub-batch may overrun 25 ms in KG.6 | KG.6: measure and tune |
| N4 | note | The budget test depends on timing | Accepted |
| N5 | note | LastError persists after the documents are flagged | Accepted; 5c status shows it |

Orchestrator decisions on the auditor's spec notes:
- **Note 2 (Attach before Pump).** The pump's source delegate must return null once the source is detached. KG.6b's relay owns this.
- **Note 4 (stale connector nodes).** When an element ends up with fewer connectors, the old `key#n` nodes stay downstream. This is a correctness gap. A new WP, KG.2d, adds a `prune-children` delta record (key plus the connector keys to keep):
  - GraphBatchFormat gets the new record;
  - the store applies it with the same cascade semantics as a delete;
  - the pump emits one per upserted element.
  KG.2d is scheduled after KG.2c lands.
