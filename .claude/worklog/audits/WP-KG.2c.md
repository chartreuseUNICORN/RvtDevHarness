# Audit WP-KG.2c: store/grid fix round for the KG.2a findings

The orchestrator transcribed this record. The full reports are in the session transcript (2026-12-17).

## Round 1 re-audit: FAIL
Base 1a0ca26. F1-F11 were implemented correctly.

| id | severity | finding | disposition |
|---|---|---|---|
| A1 | major | `MaxCoordinate` = 1e7 refuses zone-prefixed shared-coordinate eastings (ETRS89/UTM EPSG:4647 about 3.25e7 m; CGCS2000 GK about 3.95e7 m). The refusal is atomic, so the whole model cannot be graphed. | Raise to 1e9 as an overflow guard, not a plausibility check |
| A2 | minor | The visit cap counts candidates, not the grid cell walk (up to 1024 cells per box); 4,000 multi-cell boxes took more than 60 s | Charge the cell walk to the budget |
| A3 | minor | Mutant K15 survived (stale mark cleared on any delete) | Extend the test |
| A5 | note | The stale rule keys on kind, not the `$document` key | Define a document by uid; refuse both kind/uid mismatches |

## Round 2 re-audit: FAIL
Base 9d34bde. A1, A2 (as specified), A3 and A5 are met; F1-F11 did not regress. Probes: 20k stacked boxes took 0.3 s (was 33.5 s); 4,000 boxes of 1,024 cells each took 0.12 s (was more than 60 s); concurrent readers gave consistent results.

| id | severity | finding | disposition |
|---|---|---|---|
| R2-1 | major | The reused `HashSet.Clear()` is O(capacity) on net8. One site-spanning box makes every later query memset about N buckets: 400k boxes took 13.84 s, untruncated. The cause is the round-1 instruction "reuse one HashSet", given by the orchestrator. | Round 3: per-call stamp array plus epoch |
| R2-2 | minor | Mutant K14 survived: the public Overlaps path is not pinned to MaxOverlapVisits | Round 3: add a test |
| R2-3 | note | Grid exhaustion before any candidate is not tested | Round 3, optional |
| R2-4 | note | `--budget <= 0` completes N-1 units | Accepted |
| R2-5 | note | Inconsistent Key/Document/Uid is reachable through the in-process API, though not through the parser | Round 3: ValidateNode mirrors the parser's Key == Document\|Uid check |

Spec lesson (orchestrator): state budget requirements as properties ("per-query scratch cost O(entries)", "every operation whose cost grows with model size is charged"), not as implementation tactics.

## Round 3 re-audit: PASS
Base 40c8f1e. R2-1, R2-2, R2-3 and R2-5 are fixed. A1-A5 and F1-F11 still hold. 26 of 28 mutants were killed.

Probe P7 (site box in slot 0) at 400k boxes: 0.06 s, against 13.84 s in round 2. The concurrency probes P1 and P2 found 0 mismatches over 440 runs. The slot-reuse probe P3 raised no exception.

| id | severity | finding | disposition |
|---|---|---|---|
| R3-1 | minor | No test covers "stamp is per call". Mutant S3b (stamp and epoch shared per store) survives the suite; only the concurrency probe kills it | KG.2d: add a concurrent-readers test |
| R3-2 | note | ValidateNode accepts an empty document or uid; the parser refuses both | KG.2d: use IsNullOrEmpty |
| R3-3 | note | `int[SlotCount]` is allocated per call, landing on the LOH | Accepted; pooling would reintroduce sharing |
| R3-4 | note | The plain Query allocates per call; only tests use it | Accepted |
| R3-5 | note | Over about 11 site-spanning boxes, an any×any scan truncates by budget | Accepted; KG.8 documents "narrow the A filter" |
| R3-6 | note | K18 off-by-one at exactly the cap | Accepted (F10) |
