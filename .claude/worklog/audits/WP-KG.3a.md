# Audit WP-KG.3a: read-only Hot Chocolate 16.8 GraphQL schema

Auditor: fresh context, 2026-12-17. Scratch copy: fdce671 plus the 4 in-scope files.

## Verdict: FAIL (2 majors, both in cost calibration; both follow the spec as written)

What holds:
- **Operations:** mutation and subscription refused, and operationName rules enforced.
- **Depth:** depth 12 enforced via nesting, fragments and aliases. Fragment cycles error in 16 ms. Introspection is depth-limited (HC0086).
- **Cost:** the analyzer counts aliases linearly and runs before execution (0 resolver calls on a refusal).
- **Inputs:** bad-limit for 0, -1, 501 and 100000; wrong-typed variables give coercion errors.
- **Directives:** @defer and @stream unsupported.
- **Error hygiene:** no stack traces, paths or type names leak. Store codes map to extensions.code.
- **Read-only surface:** reader only, no statics, no I/O.
- **Packages:** every transitive package is MIT; no AspNetCore, Nitro or BananaCake. The shim allow-list is unaffected.
- **Mutants:** 8 of 9 killed (M6b survives).
- **Calibration:** reproduced exactly.
- **Verification:** full suite 3153 passed, 0 failed; matrix 15/15.

| id | severity | finding | disposition |
|---|---|---|---|
| F1 | major | `overlaps` is costed at 100, but each call may use 10M visits plus a SlotCount stamp. 682 aliases on 400k overlapping boxes ran 22 s and allocated 3.8 GB | KG.3a-fix: `overlaps` `.Cost(20000)` |
| F2 | major | Pages are costed at assumedSize 50 against a store max of 500 (10x per level). A two-level 500×500 query, admitted, allocated 1.5 GB and produced 35 MB of JSON. The 16 KB refusal runs after the work, so it does not bound it | KG.3a-fix: per-request row budget, 5,000 rows, code `too-many-rows` |
| F3 | minor | `nodes` scans the store on every call but is costed at 21. 1,024 aliases took 29.6 s holding the read lease | KG.3a-fix: `nodes` `.Cost(1000)` |
| F4 | minor | Only the hook's token is tested; store calls given None survive (M6b) | KG.3a-fix: decorator test |
| F5 | note | The design relies on HC defaults: the 2048-field parse cap (HC0014) and the introspection depth limit (HC0086) | KG.3a-fix: pin both with tests |
| F6 | note | The store's invalid-edge message echoes unbounded input | KG.3b test (64 KiB variable cap plus 16 KB refusal); store echo truncation in KG.3c |
| F7 | note | `TraceHit.element` resolves connectors | KG.3c |

Spec notes:
- §5.3 Cost(100) ignored the 10M budget.
- §11.3 wrongly treated the 16 KB refusal as a work bound.
- §5.5 rule 4 left root breadth unguarded.
- GraphFreshness placement was wrong.
- The §7 AspNetCore glob should target `HotChocolate.AspNetCore*`.
