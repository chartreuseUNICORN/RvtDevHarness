# Audit WP-KG.2d part 2d-a: prune-children in format and store, plus R3-1 and R3-2

Auditor: fresh context, 2026-12-17. Scratch copy: 3a2719c plus the 4 in-scope files.

## Verdict: PASS
- **Fuzz:** 24,000 deltas (14,315 applied, 9,685 refused, 25,062 prunes) against a naive reference model. Refusal codes matched, every refused delta left the store byte-identical, and every applied delta equals a fresh BulkLoad.
- **Perf, 400k nodes:**
  - 5k prunes, removing 10k nodes: 37 ms
  - 5k prunes with 1024-entry keep lists: 433 ms
  - prune is O(descendants) via the Descendants index
- **R3-1:** 20/20 runs on the real code; the shared stamp mutant fails 10/10.
- **Loader probe:** the GraphLoader applies a BatchWriter prune delta, replays it from the snapshot, and refuses a bad prune line through the decoder.
- **Verification:**
  - filtered: 134/134
  - full suite: 3105 passed, 0 failed
  - matrix 15/15
  - Graph, Mcp and Tests.Revit builds: 0 errors

| id | severity | finding | disposition |
|---|---|---|---|
| F1 | minor | Two pass-1/pass-2 mirror cases are untested: M1 (Sim ignores descendants added in this delta) and M2 (Sim Delete becomes Kill). Both would tear the store; only the audit tests kill them | KG.3c: add both refusal cases to Prune_UnderDelta_SimulationMirrors |
| F2 | note | Pass 2 rebuilds the keep set from the mutable `rec.Keep` instead of reusing pass 1's validated set (TOCTOU under concurrent misuse; `rec.Edges` has the same pattern) | KG.3c: keep pass-1 keep sets per record index |
| F3 | note | Repeated prune of one owner is O(records × descendants) in pass 1, the same as repeated delete | Accepted |
| F4 | note | An absent-owner prune bumps the generation | Accepted, consistent with other no-ops |
| F5 | note | The encoder's ValidatedKeep re-run is untested (only forged records reach it) | Accepted |
| F6 | note | The keep rules are duplicated (format vs store exception types) | Accepted |
| F7 | note | The reflection-forged test depends on the private ctor shape | Accepted |
| F8 | note | A prune key is not checked to be a node key; harmless no-op | Accepted |

Spec notes:
- Mirror cases should name the later-reference scenarios.
- 2d-b should add a loader-level prune test.
- The store's atomic `dangling-edge` refusal confirms that addendum 1's pump-side filter is required.
