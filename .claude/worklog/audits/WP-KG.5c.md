# Audit WP-KG.5c: GraphOps (core.graph.build|status|cancel) and Core wiring

Auditor: fresh context, 2026-12-17. Copies: dae99c8 and 7936a0d, each plus the 6 in-scope files.

## Verdict: PASS

### Rails
- `POST /core/{name}` checks Host, Origin, token, then route. The pipe answers `unauthorized` before the router.
- The ordinal router refuses name variants.
- The request body is never read.
- No gate, guard, preview or Python reference. Protocol, Shim and the Core csproj are unchanged. ContractVersion is 3.
- All Revit work runs inside `KernelServices.Dispatch` (single slot, ExternalEvent, RailSnapshot bracket). Build does file I/O only on the transport thread.
- Writes go only to `writer.Root`, which is `BatchWriter.ForProcess(pid)` in production.

### Crash semantics
- The lock file is deleted once the process exits (FailFast child).
- A leftover unheld file is reacquired.
- The per-pid root means another process does not contend.

### Deadlock analysis
- No lock cycle.
- A reload makes the loop see busy, so the join returns at once.
- OnShutdown: the join runs its full 1 s and returns (F5).

### Probes and mutants
- Probes P1-P8 all pass: late item after Shutdown, timeout mid-item, 30×8 concurrency, stale and foreign locks, cancel during backoff, step-0 late no-op, Stop detaches, root is a file.
- Mutants: 7 of 10 killed by the engineer tests, and 9 of 10 counting the probes. M6 (join removed) survives both.

### Verification
- filtered: 65/65
- full suite: 3059 passed (dae99c8 copy) and 3127 passed (7936a0d copy, probes excluded), 0 failed
- matrix 15/15, Tests.Revit and Mcp builds: 0 errors
- real root untouched

| id | severity | finding | disposition |
|---|---|---|---|
| F1 | minor | No test shows Shutdown joins (M6 survives) | KG.5c-fix: a dispatcher that blocks outside the item, released 200 ms into `Shutdown(3000)`; state must be `cancelled` when it returns |
| F2 | minor | No test shows HarnessCore.Stop calls Shutdown (M8 survives) | KG.5c-fix: internal `Graph` accessor test seam; Stop leads to DetachCount==1 and a later Build answers "stopped" |
| F3 | minor | The `_stopped` half of the late-item guard is untested (M10) | KG.5c-fix: adopt probe P1 as a test |
| F4 | minor | Any IOException opening the lock is reported as already-building; a delete-pending lock gives `exception` | KG.5c-fix: only HResult&0xFFFF 32/33 (and UnauthorizedAccess on a delete-pending lock) map to busy/already-building; anything else is "graph store unavailable" |
| F5 | minor | The Stop doc comment says "no blocking"; a 1000 ms join equals CoreHost.StopBudgetMs | KG.5c-fix: fix the comment and use `Shutdown(900)` |
| F6 | note | A WriteNode that took the lock just before Abort can SetUid after ResetJournal; harmless because the uid is stable | KG.5c-fix (optional, cheap): re-check `ticket.Abandoned` before SetUid |
| F7 | note | `Complete` can run after a timed-out join | KG.5c-fix: check `_stopped` before `Complete` and treat it as cancel |

Also in KG.5c-fix: status surfaces `droppedForeignEdges` (from KG.5b-fix F4), with the golden updated.

Spec notes:
- Done-2 site count and the section 6 test names were too literal.
- Rule 3 is ambiguous; the implementation is 40 consecutive busy answers, i.e. 39 waits.
- The "never writes after Shutdown" claim should allow the abort of its own generation under the lock.
