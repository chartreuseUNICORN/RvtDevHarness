# Audit WP-KG.6a: GraphExtractionMath + GraphExtractor (Core)

Auditor: fresh context, 2026-12-17. Scratch copy: b8cefaa plus the 4 in-scope files. Audited hashes: GraphExtractor.cs a81cc1d24013a43d, GraphExtractionMath.cs 9d649590b41cb8fc, tests c9ddc5d1d2c4fd20.

## Verdict: FAIL (1 blocker, 2 majors)

What holds:
- **Math:** correct. 10 of 13 mutants are killed; the 3 survivors are equivalent.
- **Verification:** matrix 15/15; full suite 3172 passed, 0 failed.
- **Greps:** the R23 ElementId and CreationGUID branches are confined; the rail grep is empty.
- **Read-only:** no write scopes, no dialogs.
- **Lifetimes:** no Revit object outlives a call.
- **Read contract:** `ReadElements` writes the complete out-edge set and ALL connectors per read. A whole-manager failure is all-or-nothing.
- **Edges:** every edge kind is in the allowed set; GraphBatchFormat checks kinds only, not triples.

| id | sev | finding | disposition |
|---|---|---|---|
| B1 | blocker | `OfClass(Room/Space/Area)` throws (they are on ElementClassFilter's unsupported list, RevitAPI.xml:4309-4325), so every build fails at the Spaces phase. Spec rule 11 defect | 6a-fix: `OfClass(typeof(SpatialElement))` |
| M1 | major | `hosted-on` to a link-instance from a LINK document targets a node that is never written (link instances are written for the host only), so dangling-edge refuses the whole generation | 6a-fix: skip link-instance targets when `!rd.IsHost` |
| M2 | major | The store's 1e9 m coordinate bound is not enforced by the extractor, so one giant box refuses the generation | 6a-fix: `MaxCoordinateMetres = 1e9` in TryTransformBox, plus a test |
| m1 | minor | `connects-to` predicate does not mirror target emission (a failed ConnectorsOf(B) leaves a dangling edge) | 6a-fix: per-owner emitted-id set in TargetCache |
| m2 | minor | A door/window with no From/To room falls back to `fi.Room`, which the API says not to use for doors/windows | 6a-fix: return |
| m3 | minor | FilteredElementCollector IS IDisposable (reflection); none are disposed | 6a-fix: `using` |
| m4 | minor | A link with no frame writes untransformed boxes | 6a-fix: Bbox null |
| m5 | minor | `links-to` uses `_frames` (frame-failed docs get no edge; replaced on every Documents() call) | 6a-fix: listed-documents set published on build completion |
| m6 | perf | Double ConnectorsOf, `fi.Room`/`fi.Space` on every FamilyInstance, Resolve per link chunk | 6a-fix: cache connectors per call; timing in L1b |
| n1 | note | BatchWriter.cs:23 comment says rawId -1 for link instances; the real id is correct | 6a-fix: correct the comment |
| n2 | note | Two links sharing a CreationGUID collapse into one document key | v1 residual (design doc, KG.8) |
| n3 | note | GraphTypes `host` is typed One<ElementGql>, but hosts can be level, link-instance or space | KG.3b: a non-element host field |
| n4 | note | Equivalent mutants | none |

Live rows added for KG.8: L1b (Spaces phase plus timing), L5b (Host on a linked face), L5c (max bbox coordinate), L5d (Connector.MEPSystem on unassigned connectors), L5e (shared CreationGUID).

Spec notes:
- Check the ElementClassFilter restriction list whenever a spec prescribes OfClass.
- The "same predicate" no-dangling claim needs target emission in the predicate.
- The interface has 5 members, not 6.
- Reference file names are written in short form.
