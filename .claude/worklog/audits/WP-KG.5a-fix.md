# Audit WP-KG.5a-fix: fixes for KG.5a findings F1-F4 and F8

Auditor: `auditor` (fresh context), 2026-12-17. The orchestrator transcribed this report.
Base: 1a0ca26.

**Verdict: PASS.** No blockers. Every fix matches its disposition. The lock order (GenerationWriter `_lock`, then `_deltaSync`, then `_sync`) has no reversal.

## Findings

| id | severity | path:line | scenario | disposition |
|---|---|---|---|---|
| F1 | minor | BatchWriterTests.cs:620-637; BatchWriter.cs:441-445 | No test covers poisoning in WriteEdge (mutant M10 survived). | KG.5a-fix2 |
| F2 | minor | BatchWriter.cs:210 | The F4 lock is not test-proven (M8 survived). | KG.5a-fix2: add a red proof through a seam |
| N1 | note | BatchWriter.cs:419-423 | An encode failure poisons the writer, so one bad element ends the whole build. | **Orchestrator decision:** poison only once Append (I/O) has started. Encode/validation failures throw `GraphFormatException` and leave the writer usable. KG.5a-fix2 implements this, with tests on both the node and edge paths. |
| N2 | note | DeltaJournal.cs:297 | The caller's enumerable is enumerated even while the journal is disabled. | Accepted. |
| N3 | note | BatchWriter.cs:77 | Reading `LastDeltaSeq` now takes `_deltaSync`, a bounded wait. | Accepted. Carry into the 5c status wiring. |
| N4 | note | BatchWriterTests.cs:580-588 | The F1 test checks its assertions only inside an if-branch. | KG.5a-fix2: assert unconditionally. |

## Verification (reproduced)

- Filtered tests: 63/63 pass.
- Full suite in a scratch copy: 2985 passed, 0 failed (2979 + 6).
- build-matrix: 15 built, 0 failed.
- Flake checks: 5 runs each, all green.
- `LOCALAPPDATA\RvtDevHarness\graph` is absent.

Mutation testing killed 8 of 12 mutants. M7, M11 and M12 are equivalent. M8 and M10 are the findings above.
