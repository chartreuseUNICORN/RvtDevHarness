# Audit KG.5c-fix2: GraphOps A1-A3 plus droppedPrunedTargetEdges

Auditor: fresh context, 2026-12-17. Scratch copy: 21a17f8 plus GraphOps/GraphOpsTests plus the 3 KG.2d-b files.

## Verdict: PASS (3 minors, 4 notes). Committed after 9a7f8c6.

What holds:
- **Lock states:** every state named in A1 is classified correctly.
- **Build-level tests:** they go through the real Build call.
- **A3:** the Abandoned isStale half is now tested.
- **Status key order:** correct.
- **Seams:** internal, null-safe, and unreachable by protocol.
- **Sleep under _sync:** at most about 50 ms, with no deadlock.
- **Mutants:** 12 of 15 killed.
- **Verification:** GraphOpsTests passed 10 of 10 runs; full suite 3186 passed, 0 failed; matrix 15/15.

| id | sev | finding | disposition |
|---|---|---|---|
| B1 | minor | An ACL-denied existing lock file answers busy forever (the A1 disposition prescribed "busy if it persists"). The harness's own lock is FileShare.None, so a refusal outlasting the retry window is never another core | KG.5c-fix3: busy only for Win32 32/33; access-denied that outlasts the retries is "graph store unavailable". Test with an icacls deny ACE |
| B2 | minor | The comment is wrong: GetAttributes on a delete-pending entry returns Archive; the catch covers only an entry that vanished | KG.5c-fix3: reword the comment |
| B3 | minor | Access-denied with no entry is untested (M8 survives) | KG.5c-fix3: test with the root denying creation; expect unavailable, 0 retries |
| N1-N4 | note | Sleep under _sync; seams; DeleteOnClose on a user file at build.lock (pre-existing); delay not pinned | none |
