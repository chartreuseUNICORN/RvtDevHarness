# Audit WP-KG.2d-b: DeltaPump prune-children, pruned-target filter, 50k split

Auditor: fresh context, 2026-12-17. Scratch copy: b5f8ca7 plus the 3 in-scope files.

## Verdict: PASS (0 blockers, 0 majors, 2 minors, 5 notes). Committed as 9a7f8c6.

What holds:
- **Record order:** emitted order holds in every file.
- **Delete and replace-document placement:** they are always in the first file.
- **Later files:** each later file holds whole groups.
- **Pruned-target filter:** applied over the whole pump.
- **Shared prefixes:** keep sets are exact, with no shared-prefix mix-up.
- **Counters:** the counters, ForgetIds and MarkNeedsRebuild run only after every file is written.
- **Retries:** a retry rewrites with a fresh seq and is idempotent (probe P1).
- **Budget:** budget and clock semantics are correct.
- **Performance:** nothing is quadratic; a 300k-record pump takes 1.9 s.
- **Oversize files:** an oversize linked-group file does NOT wedge the loader. There is no per-file cap, the budgets are soft, and a 300k-record file applied cleanly.
- **Mutants:** 9 of 12 killed.
- **Verification:** full suite 3178 passed, 0 failed; matrix 15/15.

Deviation rulings: all 5 ACCEPTED. 60k level nodes giving 3 files was a spec arithmetic slip. The status wiring was done in KG.5c-fix2.

| id | sev | finding | disposition |
|---|---|---|---|
| F1 | minor | A deterministic encode failure in file k+1 happens after files 1..k are on disk, so each of the 3 retries re-writes 1..k (valid and idempotent, but about 100k duplicate records) | KG.2d-c: pre-encode every chunk before the first WriteDelta |
| F2 | minor | No test covers a failure after the first file; the partial-success mutant M5 survives | KG.2d-c: test with a `.tmp` obstacle on delta-2 (probe P1 as template) |
| F3 | note | Per-slice keep lists rest on an unstated source contract (connectors in the same ReadElements call, each element read once per pump) | KG.2d-c: write the contract on IGraphSource |
| F4 | note | Oversize linked group in one file; the loader handles it | none |
| F5 | note | Nested-key and in-file order mutants survive (no effect on real keys) | optional |
| F6 | note | CS8604 at GraphBatchFormat.cs:483 (2d-a code) | KG.2d-c |
| F7 | note | Spec notes | — |

Spec notes:
- A delta refusal does not set `_refusedGen`; the loader re-reads the refused file on every catch-up, with the same outcome.
- Failure atomicity of a multi-file pump was never specified.
