# Audit WP-KG.5a-fix2: BatchWriter follow-up fixes (F1, F2, N1, N4 from WP-KG.5a-fix.md)

Auditor: `auditor` (fresh context), 2026-12-17. The orchestrator transcribed this report.
Base: 5d55709.
Requirements: the dispositions table in `WP-KG.5a-fix.md`. No separate spec was written.

**Verdict: PASS.** No blockers, no majors. All 9 mutants were killed by the test written for each:

- M8a and M8b (Prune lock)
- M10 and M10n (poison on edge and node writes)
- MencN and MencE (encode moved back inside the try)
- Mseam and MseamOut (seam dropped, or called outside the lock)
- MF1 (manifest-first delete)

| id | severity | finding | disposition |
|---|---|---|---|
| A1 | note | The I/O-poison tests fail only at file open. Probe P1 showed that failing an append to an already-open file (region lock) also poisons the writer correctly. | Optional test; accepted |
| A2 | note | A failure in the FileStream constructor poisons the writer before any byte is written. That is conservative and matches the rule. | Accepted |
| A3 | note | Pre-existing: if the StreamWriter constructor threw, the stream handle would leak. | Optional, later |
| A4 | note | The F1 comment cites GraphLoader.cs:623. That file is uncommitted (KG.2b). | Holds once KG.2b lands |

Verification (scratch copy):

- Filtered tests: 67/67.
- Full suite: 2989 passed, 0 failed.
- Flake check: 10 runs × 6 tests, all green.
- build-matrix: 15/15.
- `%LOCALAPPDATA%\RvtDevHarness\graph` is absent.

Audit tooling lesson: after `Copy-Item`, set `LastWriteTime` to the current time, or MSBuild silently reuses a stale binary.
