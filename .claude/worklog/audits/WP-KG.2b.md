# Audit WP-KG.2b: GraphLoader, BoundedLineReader, GraphSnapshot

Auditor: `auditor` (fresh context), 2026-12-17. The orchestrator transcribed this report. Base 9d34bde. The scratch copy needed KG.2c's Graph csproj (InternalsVisibleTo).

## Round 1: FAIL
Conformance is otherwise good:
- every spec test is present;
- 30 of 35 mutants were killed;
- interop with the real BatchWriter checks out (P01: replace-document keeps the data and marks the document stale);
- the prune-race retry was verified (P02b, 24 iterations, never torn);
- invalid UTF-8 is refused (P05);
- hostile manifest and path probes are refused (P07);
- 8 concurrent callers ran the full load once (P10);
- the junction was skipped (P11);
- an int.MaxValue string length was refused without allocating (P13).

| id | severity | finding | disposition |
|---|---|---|---|
| F1 | major | `GraphSnapshot.Remaining` calls `fs.Length` once per string. At 300k nodes TryRead takes 5926 ms against 2607 ms for NDJSON. With the length cached once it takes 1351 ms. | Round 2: cache the length; add a perf test |
| F2 | minor | A manifest listing a missing file is reported as "pruned" and is never remembered | Round 2: report `missing file` and remember it when the gen and manifest still exist |
| F3 | minor | Deltas are materialised with no budget (2M records: 228 MiB heap) | Round 2: 64 MiB / 1M-record budget, `MoreDeltasPending` |
| F4 | minor | Mutants M13 and M27-M31 survive (tests missing) | Round 2: add the tests |
| F5 | note | A trailing CR on the unterminated last line is kept | Round 2: strip it |
| F6 | note | The snapshot's LastDeltaSeq is trusted (a forged seq skips deltas) | Round 2: accept only 0 |
| F7 | note | A manifest that vanishes mid-probe falls back to an older generation | Accepted; recorded |
| F8 | note | The snapshot write runs while `_serial` is held | Carried to KG.4 |
| F9 | note | A JSON-escaped lone surrogate blocks the snapshot write, failing cleanly | Accepted |
| F10 | note | The tests need KG.2c's InternalsVisibleTo | Commit KG.2c first |

Spec lessons:
- Rule 5.1.2 says "reach" where it means "exceeds".
- The minimum node record is 28 bytes, not 24.
- A cache needs a performance criterion in its Done section.

## Round 2 re-audit: PASS
Base 40c8f1e plus KG.2c. F1-F6 are met, and 50 of 52 mutants were killed, including every round-1 survivor.
- **Snapshot speed:** at 300k elements plus 600k edges, TryRead took 1.35 s against 3.6 s from NDJSON (round 1 was 5.9 s against 2.6 s).
- **Concurrent writer:** 72 loads produced 0 "missing file" errors.
- **Hostile manifests:** every case was refused with the store untouched.
- **Full suite:** 3072 passed, 0 failed.

| id | severity | finding | disposition |
|---|---|---|---|
| R2-1 | minor | No test reaches the F2 manifest/dir guard; mutant M39 (`when (true)`) survives | Follow-up KG.2b-fix: a test where manifest.json and one data file are deleted but the directory is kept |
| R2-2 | note | No test asserts `MoreDeltasPending=false` alongside an error (M46) | KG.2b-fix: add the assert |
| R2-3 | note | One huge delta file is not bounded per call (a 2M-record file peaked at 1.6 GiB) | Added to the KG.2d-b addendum: DeltaPump caps records per delta file |
| R2-4 | note | A remembered missing-file error never expires | Accepted: BatchWriter publishes the manifest last and prunes it first |
| R2-5 | note | `GraphSnapshot.Write` accepts a non-zero seq that TryRead refuses | KG.2b-fix: Write refuses a non-zero seq |
| R2-6 | note | Perf test margin is 1.8-2.4x | Accepted |

Spec amendments, recorded here: test 19 is replaced per F6; `CatchUpResult` gains a trailing `moreDeltasPending`; `BeforeDataRead` is internal.
