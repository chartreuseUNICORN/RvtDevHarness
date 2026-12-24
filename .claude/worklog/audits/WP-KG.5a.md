# Audit WP-KG.5a: DeltaJournal and BatchWriter

Auditor: `auditor` (fresh context), 2026-12-17. The orchestrator transcribed this because the auditor has no write tool.
Base 86b6f82. The 5a files were uncommitted at audit time.

**Verdict: PASS.** No blockers. Findings F1–F4 and F8 go to WP-KG.5a-fix. The other notes are accepted as written.

## Findings

| id | severity | path:line | failure scenario | disposition |
|---|---|---|---|---|
| F1 | minor | BatchWriter.cs:206 | Prune can leave an old generation torn: the manifest stays while the data files are deleted (a reader held the manifest open). | 5a-fix: delete manifest.json first; if that fails, skip the directory. |
| F2 | minor | DeltaJournal.cs:302, :221 | A lazy `IEnumerable` from the caller is enumerated while `_sync` is held, so it can deadlock with a status read. | 5a-fix: copy to a list before taking the lock. |
| F3 | minor | BatchWriter.cs:67-71 | `LastDeltaSeq` reads 0 on a new instance (after reload-core) even though deltas exist. | 5a-fix: initialise it lazily from the highest delta in the current generation. |
| F4 | note | BatchWriter.cs:170-178 | Prune releases `_sync` before it enumerates. Protection of the open writer does not cover separate writer instances. | 5a-fix: hold `_sync` for the whole of Prune. The cross-instance case goes to 5c (stop the old core's build before a new writer starts). |
| F5 | note | BatchWriter.cs:89 | A planted `gen-<long.MaxValue>` makes BeginGeneration throw. | Accepted (needs same-user write access). |
| F6 | note | BatchWriter.cs:47 | Drive-relative roots are accepted. | Accepted (only tests and ForProcess construct a writer). |
| F7 | note | BatchWriter.cs:355/368/147 | Replacing a lone surrogate can merge two uids. | Accepted (Revit UniqueIds are ASCII). |
| F8 | note | BatchWriter.cs:458-469 | The writer does not poison itself after an I/O error. | 5a-fix: set `_closed` on any exception inside Write*. |

## Deviation rulings

All eight engineer deviations are accepted. The Requeue "newer event wins" rule is better than the spec.

## Verification (reproduced)

- build-matrix: 15 built, 0 failed.
- Unit tests: Passed 2979, Skipped 1, Failed 0 (57 new: DeltaJournal 33 including TestCases, BatchWriter 24).
- Mcp and Tests.Revit builds are clean.
- Six flake runs were all green.
- `%LOCALAPPDATA%\RvtDevHarness\graph` does not exist after all runs.
- Mutation testing killed 34 of 37 mutants, including the lock-removal and manifest-first red proofs. The survivors M32/M33 (tmp+rename atomicity) and M37 (a defensive check) cannot be observed through the API.

## Spec-quality notes

- Require a "fully qualified" root.
- Specify that Prune deletes the manifest first.
- Define `LastDeltaSeq` so it survives reload-core.
- Requeue: the newer event wins.
- 5c: ForProcess throws when the profile path is empty, so handle that in ForKernel and HarnessCore.Start.
- 5c: stop the old core's build before a new writer starts (open-writer protection does not span instances).
- Make the lock red proof mandatory for concurrency WPs.
