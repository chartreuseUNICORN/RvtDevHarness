# Audit KG.5c-fix: F1-F7 plus droppedForeignEdges in status

Auditor: fresh context, 2026-12-17. Scratch copy: ab5a172 plus the 3 in-scope files.

## Verdict: PASS
- Each finding is closed:
  - M6, M8 and M10 are killed;
  - F4 classifier mutants a/b/c/f are killed;
  - F6 a/b, F7a and the status mutants are killed.
- No InternalsVisibleTo in Core, so `BeforeComplete` and `Graph` are not reachable from non-test code.
- F6 allocates per chunk. The F7 cancel path cleans up the generation, journal and lock.
- Probes P1-P11 pass. A real delete-pending lock (P10) gives busy, which is correct.
- The F1 join test passed 20/20 under load.
- Verification:
  - filtered: 76/76
  - full suite: 3141 passed, 0 failed
  - matrix 15/15
  - Tests.Revit: 0 errors

| id | severity | finding | disposition |
|---|---|---|---|
| A1 | minor | "Lock entry present" is wider than delete-pending: a read-only stale lock file or a directory named build.lock gives permanent busy with a false message | KG.5c-fix2: on access-denied, check attributes (Directory or ReadOnly means unavailable); otherwise retry the open 2-3× about 25 ms apart and answer busy only if it persists |
| A2 | minor | Only the classifier is tested, not its call site (F4d/e/g survive) | KG.5c-fix2: Build-level tests (lock path is a directory; real delete-pending gives busy) |
| A3 | minor | The Abandoned half of isStale is untested (F6c survives) | KG.5c-fix2: Timeout while parked in extract, then WriteNode, then TryGetUid false |
| A4 | minor | Shutdown during Complete itself is uncovered | Accepted (N1) |
| N1 | note | The F6/F7 races are narrowed, not closed | Accepted (harmless: stable uid) |
| N2 | note | The 900 ms budget is unpinned | Accepted |
| N3 | note | The internal seam delegate | Accepted |
