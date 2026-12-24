# Audit KG.2b-fix: R2-1, R2-2, R2-5 follow-ups

Auditor: fresh context, 2026-12-17. Scratch copy: 06eed70 plus the 3 in-scope files.

## Verdict: PASS
- The guard is covered in both directions:
  - the new PrunedMidRead test kills `when (true)`;
  - the existing MissingDataFile test kills `when (false)`;
  - a directory-only variant is also killed.
- The engineer's split (data file deleted on attempt 1, manifest on attempt 2) is correct; the literal brief could not reach the guard.
- M46 is killed. The Write guard removal and the TryRead-check removal are killed.
- Offset 16 is lastDeltaSeq (magic 4 + version 4 + generation 8).
- The only production caller passes a literal 0.
- Verification:
  - filtered: 64/64
  - full suite: 3130 passed, 0 failed
  - Mcp build: 0 errors

| id | severity | finding | disposition |
|---|---|---|---|
| N1 | note | The "NotRemembered" tail of the PrunedMidRead test cannot fail (gen-2 differs from gen-1) | Accepted; the test name overstates it |
| N2 | note | Write refuses before any I/O | none |
