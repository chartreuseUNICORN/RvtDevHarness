# Re-audit WP-KG.3a after KG.3a-fix

Auditor: fresh context, 2026-12-17. Scratch copy: 10d87a4 plus the 4 files.

## Verdict: FAIL (1 major, new)

The prior F1-F5 are closed:
- **overlaps:** at most 10 calls admitted (326 ms, 55 MB); 681 or 682 are refused by cost.
- **Two-level shape:** now 213 ms / 18 MB, down from 1.5 GB.
- **nodes:** at most 207 scans admitted (5.0 s, 3 MB).
- **Store tokens:** tested for all 10 store members.
- **Parser defaults:** HC0014 and HC0086 are pinned.

What holds:
- **Row budget:** request-scoped, with all 16 charge points confirmed.
- **Mutants:** 12 of 13 killed.
- **Verification:** filtered 65 passed; full suite 3246 passed, 0 failed.
- **Calibration:** reproduced exactly.
- **Packages:** all MIT; no AspNetCore or Nitro.

| id | sev | finding | disposition |
|---|---|---|---|
| N-F1 | major | After the budget trips, EVERY later list resolver throws its own too-many-rows error, so the refusal amplifies. A 47 KB query produced 102,500 errors: 37.6 MB of JSON, 1,039 MB allocated, 6.6 s. The auditor's scratch fix (empty page after the trip) brought it to 1 error, 389 B, 164 MB, 1.5 s. HC 16.8 has no execution max-errors option (only validation; ErrorHandlingMode is Propagate/Null) | KG.3a-fix2 |
| N-F2 | minor | Zero-row hub scans are neither charged nor bounded. Store Neighbours is O(degree) per call: 1,023 scans of a 400k in-list took 2.4 s; 1,500 nested took 3.6 s. Type cost is the co-bound | KG.3c: store-side O(offset+limit) Neighbours with per-kind counts (O(1) totalCount) |
| N-F3 | note | Single-object fields are uncharged and skip EnsureRows (104,500 uncharged calls: 495 ms, 164 MB, bounded by type cost) | KG.3a-fix2: tripped check in FirstNeighbour; doc comment names type cost as the co-bound |
| N-F4 | note | `nodes` without EnsureRows survives mutation | KG.3a-fix2: test |
| N-F5 | note | The spec's §7.5 AspNetCore glob matches ModelContextProtocol.AspNetCore | spec note |

KG.3b recommendations (recorded in WP-KG.3 §15): errors first in the 16 KB rule; cap the error array; drop data on too-many-rows; check before serialising; map HC0045 and HC0049; §14 host.
