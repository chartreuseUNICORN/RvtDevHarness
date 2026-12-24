# WP-KG.2d - prune-children delta op (connector reconciliation) plus two store follow-ups

Two sequential stages: **2d-a** (format + store + their tests, 4 files) then **2d-b** (pump + its tests, 2 files). Total 6 files = the cap, so the split is by dependency, not size. 2d-b MUST NOT start until (1) 2d-a is audited green and (2) KG.5b-fix (uncommitted edits to `DeltaPump.cs` / `DeltaPumpTests.cs`, under audit now) has COMMITTED; re-read both files immediately before editing. 2d-a touches neither, so it may start now.

## 1. Objective
When an element is re-read with fewer connectors, the downstream store drops the stale `owner#m` nodes (and their edges) via a new `prune-children` delta record, and two KG.2c round-3 store follow-ups (R3-1, R3-2) are closed.

## 2. Plan items covered
`.claude\worklog\audits\WP-KG.5b.md` spec note 4 + orchestrator decisions 1-6 of the KG.2d brief; `.claude\worklog\audits\WP-KG.2c.md` findings R3-1 and R3-2.

## 3. Analog
The existing `delete-node` op, end to end: `GraphDeltaOps.DeleteNode` / `GraphDeltaRecord.DeleteNode` / `EncodeDelta` + `DecodeDelta` cases (`GraphBatchFormat.cs:244,283,444,723`), the pass-1 case + pass-2 case + `DeleteWithCascade` + `DeltaSimulation.Delete` in `GraphStore.cs:701,730,892,1005`. Reason: `prune-children` is "delete-node on a filtered set of the same descendants", so it reuses the same cascade index (`State.Descendants`) and the same simulation machinery. Test style: `GraphStoreTests.cs` `Delta_*` tests, `GraphBatchFormatTests.cs` round-trip tests, `DeltaPumpTests.cs` `ReadDelta(n)` helper.

## 4. Files
| path | new/modify | stage | change |
|---|---|---|---|
| src\RvtDevHarness.Core\Graph\GraphBatchFormat.cs | modify | 2d-a | `GraphDeltaOps.PruneChildren`, `GraphLimits.MaxPruneKeep`, `GraphDeltaRecord.Keep` + factory, encode case, decode case |
| src\RvtDevHarness.Graph\GraphStore.cs | modify | 2d-a | pass-1 + pass-2 case, `PruneChildren` helper, `DeltaSimulation.Prune`, `ValidateNode` IsNullOrEmpty (R3-2) |
| tests\RvtDevHarness.Tests.Unit\GraphBatchFormatTests.cs | modify | 2d-a | prune-children format tests |
| tests\RvtDevHarness.Tests.Unit\GraphStoreTests.cs | modify | 2d-a | prune semantics, R3-1 concurrency test, R3-2 tests, BatchWriter interop test |
| src\RvtDevHarness.Core\Graph\DeltaPump.cs | modify | 2d-b | emit `prune-children` per written element; record order |
| tests\RvtDevHarness.Tests.Unit\DeltaPumpTests.cs | modify | 2d-b | new prune tests; update existing op-order assertions |

Construction sites (grep done 2026-12-17): no constructor or factory default changes in this WP. `GraphDeltaRecord` has a private ctor; the only new factory is `PruneChildren` (callers: `DecodeDelta`, `DeltaPump`, tests). `new GraphStore(` and `new BatchWriter(` are unchanged; the interop test uses `new BatchWriter(<temp root>)` with `Path.Combine(Path.GetTempPath(), ...)`, never `ForProcess`.

NOT touched, and why: `GraphLoader.cs` (uncommitted, under audit; read only). It applies deltas through `_store.ApplyDelta(delta.Records, ct)` (`GraphLoader.cs:195`) after reading them with `GraphBatchReader.ReadDeltas(reader)` (`:653`), so the new op arrives through `DecodeDelta` and `ApplyDelta` with no loader change; a `GraphStoreException` from a refused delta already becomes `"delta N refused: <code>: <msg>"` (`:199`). The full-load path (`BulkLoad`, snapshot) never sees deltas. `BatchWriter.cs` (`WriteDelta` calls `GraphBatchFormat.EncodeDelta` per record, `:182`), `GenerationWriter`/full builds, `GraphSnapshot.cs`, `GraphOps.cs`, `CoreRouter.cs`, `HarnessCore.cs`, both csproj files.

## 5. Prescribed changes

### 5.1 `GraphBatchFormat.cs` (2d-a). net48-safe BCL only; plain classes; every refusal is `GraphFormatException`
1. `GraphDeltaOps` (`:239`): add `public const string PruneChildren = "prune-children";`.
2. `GraphLimits` (`:158`): add `public const int MaxPruneKeep = 1024;`.
3. `GraphDeltaRecord` (`:248`): add `public List<string>? Keep { get; private set; }` (set only for prune-children). Update the class summary "four factories" to five.
4. Factory (validation lives here so encode, decode and the pump all share it):
```
public static GraphDeltaRecord PruneChildren(string key, IReadOnlyList<string> keep)
  if string.IsNullOrEmpty(key)        -> GraphFormatException("prune-children: 'key' must not be empty")
  if keep is null                     -> ArgumentNullException(nameof(keep))
  if keep.Count > GraphLimits.MaxPruneKeep -> GraphFormatException("prune-children: 'keep' has more than 1024 entries")
  var prefix = key + GraphKeys.ConnectorSeparator;           // the store's cascade rule: descendants start with key + "#"
  var seen = new HashSet<string>(StringComparer.Ordinal); var list = new List<string>(keep.Count);
  foreach k in keep:
     null/empty                       -> GraphFormatException("prune-children: keep entry must not be empty")
     !k.StartsWith(prefix, Ordinal) || k.Length == prefix.Length -> GraphFormatException("prune-children: keep entry '<k>' is not a descendant of '<key>'")
     !seen.Add(k)                     -> GraphFormatException("prune-children: duplicate keep entry '<k>'")
     list.Add(k)
  return new GraphDeltaRecord(GraphDeltaOps.PruneChildren) { Key = key, Keep = list };
```
   `keep` may be empty (= remove every descendant). Order of `keep` is preserved (encode determinism).
5. `EncodeDelta` (`:415`): new case `GraphDeltaOps.PruneChildren`: `obj["op"]=rec.Op`; refuse empty `rec.Key` and null `rec.Keep` (`GraphFormatException`); re-run the same checks as the factory on `rec.Keep` (extract a private static `ValidatedKeep(string key, IReadOnlyList<string> keep)` used by the factory and the encoder so the rules exist once); `obj["key"]=rec.Key`; `obj["keep"]=new List<object?>(keep strings)`. Wire form: `{"op":"prune-children","key":"d1|E1","keep":["d1|E1#1","d1|E1#2"]}`.
6. `DecodeDelta` (`:697`): new case: `var key = RequireString(obj,"key",false)`; `keep` is REQUIRED: missing/null -> `GraphFormatException("missing 'keep'")`; not `List<object?>` -> `"'keep' must be an array"`; any entry not a `string` -> `"'keep' entries must be strings"`; then `return GraphDeltaRecord.PruneChildren(key, keepList)` (the factory enforces cap, descendant, duplicates). An empty array is valid.
7. The default arm already throws `unknown op`; leave it.

### 5.2 `GraphStore.cs` (2d-a)
1. `ValidateNode` (`:756`) (R3-2): replace `node.Document is null || node.Uid is null` with `string.IsNullOrEmpty(node.Document) || string.IsNullOrEmpty(node.Uid)`, keeping the rest of the condition and the message. This mirrors `ObjectToNode`'s `RequireString(..., false)`. Applies to BulkLoad and delta upserts alike (same method).
2. Pass 1 (`:679` switch), new case after `DeleteNode`:
```
case GraphDeltaOps.PruneChildren:
    if (string.IsNullOrEmpty(rec.Key) || rec.Keep is null)
        throw new GraphStoreException("invalid-node", where + "prune-children needs a key and a keep list");
    var keepSet = ValidatedKeepSet(rec.Key!, rec.Keep, where);   // private static; HashSet<string>(Ordinal)
    sim.Prune(rec.Key!, keepSet);
    break;
```
   `ValidatedKeepSet` re-checks what the factory checks (count <= `GraphLimits.MaxPruneKeep`, each entry non-empty and `StartsWith(key + "#", Ordinal)` with more characters than the prefix, no duplicates) and throws `GraphStoreException("invalid-node", ...)` with `where` prefix. Store codes stay the closed set in the file header (`:17`); no new code. NOT an `unknown-key` refusal when the owner is absent (rule 4 below).
3. Pass 2 (`:722` switch), new case: `PruneChildren(st, rec.Key!, new HashSet<string>(rec.Keep!, StringComparer.Ordinal)); break;`
4. New `private static void PruneChildren(State st, string key, HashSet<string> keep)` next to `DeleteWithCascade`:
   1. If `!st.Descendants.TryGetValue(key, out var set)` return (owner absent or childless: no-op; the owner node itself is never touched, and it need not exist).
   2. Snapshot: `var doomed = new List<string>();` iterate `set`, take `st.Nodes[slot]!.Key`; add when `!keep.Contains(thatKey)`. Sort `doomed` ordinally (deterministic).
   3. For each key in `doomed`: `DeleteWithCascade(st, k)` (existing, `:892`). A key already removed by an earlier cascade (a grandchild of a doomed child) is a no-op there (`Index.TryGetValue` false, `Descendants` entry gone). Snapshot BEFORE mutating: `RemoveSlot` edits `st.Descendants` sets.
   4. Cascade rule consequence (state it in the method comment): a kept key whose EXISTING ancestor under `key` is not kept is removed with that ancestor. A kept key never in the store is ignored. Kept keys keep their slot, edges and box untouched.
5. `DeltaSimulation.Prune(string key, HashSet<string> keep)` (class at `:973`), mirrors step 4 over the simulated key set:
   1. `var doomed = new List<string>();`
   2. Stored descendants: `if (_st.Descendants.TryGetValue(key, out var stored)) foreach slot: var k = _st.Nodes[slot]!.Key; if (!_removed.Contains(k) && !keep.Contains(k)) doomed.Add(k);`
   3. Added-in-this-delta descendants: `if (_addedDescendants.TryGetValue(key, out var added)) foreach k in added: if (!keep.Contains(k)) doomed.Add(k);`
   4. `foreach k in doomed: Delete(k);` (existing `Delete` kills the key, its added descendants and its stored descendants). Collect first, then delete (the sets mutate).
   Effect: after a prune, `Exists` is false for every pruned child, so a LATER record that upserts nothing but references one (`replace-out-edges` from it, or an edge `To` it) is refused `unknown-key` / `dangling-edge` in pass 1 and the store is untouched (atomicity unchanged: pass 2 runs only after pass 1 passes). A later `upsert-node` of the same key re-adds it (`Add`), as with delete-node.
6. `ApplyDelta` header comment: append the record order the producer follows (rule 5.3.1). Also extend the class/`IGraphWriter` doc lines that list delta ops if they enumerate them (grep `delete-node` in the file; update only comments that list ops).

### 5.3 `DeltaPump.cs` (2d-b; start only after KG.5b-fix is committed)
1. File order becomes: **replace-document, deletes, upserts, prune-children, replace-out-edges**. Add `var pruneRecords = new List<GraphDeltaRecord>();` beside the four lists (`:93-96`); update the comment at `:92`; include it in the `new List<GraphDeltaRecord>(capacity)` sum (`:138`) and `records.AddRange` between `upsertRecords` and `edgeRecords` (`:141-142`). Pass `pruneRecords` to `ReadSlice` (private method; add a parameter `List<GraphDeltaRecord> pruneRecords` after `upsertRecords`).
2. In `ReadSlice` (`:166`), in the loop over `collector.Nodes` (`:179`), after the upsert/edge records for a node whose `Kind == GraphNodeKinds.Element` (Ordinal compare):
```
var prefix = node.Key + GraphKeys.ConnectorSeparator;
var keep = new List<string>();
foreach (var c in collector.Nodes)
    if (c.Kind == GraphNodeKinds.Connector && c.Key.StartsWith(prefix, StringComparison.Ordinal)) keep.Add(c.Key);
if (keep.Count <= GraphLimits.MaxPruneKeep) pruneRecords.Add(GraphDeltaRecord.PruneChildren(node.Key, keep));
// else: more than 1024 connectors (not realistic): skip the prune so the pump never throws; stale nodes stay until the next full build
```
   `collector.Nodes` is already de-duplicated by key (last write wins; see `Pump_DuplicateNodeKey_LastWriteWins`), so `keep` has no duplicates. Scope of "this same read": only nodes of THIS `ReadElements` call (this slice) are scanned. A connector written in another slice for the same element cannot occur (connectors belong to the element read). Avoid O(n^2): build a `Dictionary<string, List<string>>` owner-key -> connector keys once per slice if `collector.Nodes.Count` > 64; otherwise the loop above is fine.
3. An element written with zero connectors still gets `prune-children(key, [])` (that is the point: it removes all stale connectors). Nodes of any other kind get no prune.
4. Unchanged by design: `BatchWriter`/`GenerationWriter` (a generation is complete), `DeltaJournal`, `CollectorSink`, `RecordFailure`, the missing-element delete path (the store's delete-node cascade already removes `K#*`).
5. KNOWN RESIDUAL (report in the audit, do not fix here): within one pump file, a `replace-out-edges` of connector X (read from element A) that targets a connector `B#n` which a LATER read of element B prunes is now refused by the store (`dangling-edge`), refusing the whole delta file; before this WP the stale node absorbed it. It requires a connection removed between A's and B's read within one pump, and the next pump heals it. Flag to the orchestrator; no mitigation prescribed.

## 6. Tests

### 6.1 `GraphBatchFormatTests.cs` (2d-a)
- `PruneChildren_RoundTrip`: encode `PruneChildren("d1|E1", ["d1|E1#2","d1|E1#1"])`, assert exact line `{"op":"prune-children","key":"d1|E1","keep":["d1|E1#2","d1|E1#1"]}` (confirm property order from the encoder's dictionary order when writing), decode it, assert `Op`, `Key`, `Keep` equal in order. RED before: `PruneChildren` does not compile / `unknown op`.
- `PruneChildren_EmptyKeep_RoundTrips`: `keep: []` encodes and decodes to an empty `Keep`.
- `PruneChildren_Factory_Refuses`: each throws `GraphFormatException`: empty key; null keep -> `ArgumentNullException`; keep entry equal to the owner key itself; keep entry `"d1|E10#1"` for owner `"d1|E1"` (shared prefix without `#`, the red case for a naive `StartsWith(key)`); entry equal to `"d1|E1#"` (prefix only); empty entry; duplicate entry; 1025 entries. The 1024-entry case passes.
- `PruneChildren_Decode_Refuses`: missing `keep`; `"keep":null`; `"keep":"x"`; `"keep":[1]`; missing `key`; `"key":""`; a non-descendant entry. All `GraphFormatException`.
- `PruneChildren_ReaderLineNumber`: `GraphBatchReader.ReadDeltas` over two lines, second bad, throws with `LineNumber == 2`.
- `Encode_PruneChildren_ForgedRecord_Refused` is not needed (private ctor); skip.

### 6.2 `GraphStoreTests.cs` (2d-a) (use existing `Basic()`, `LoadedAsync`, `WithWrite`, `WithRead`, `Refusal`; connectors are `E1#1`, `E1#2`)
- `Prune_RemovesNonKept_KeepsKept`: keep `[E1#1]` -> `E1#2` gone, its has-connector edge and its `E1#2 -> E2#1` connects-to edge gone, `E1#1` and its edges intact; counts (`Counts()` or the existing counts accessor used by `Delta_*` tests) drop by exactly 1 connector, 2 edges. RED: without the case, `ApplyDelta` throws `invalid-node` unknown op.
- `Prune_EmptyKeep_RemovesAllChildren_NotTheOwner`: owner `E1` still present, both connectors gone.
- `Prune_CascadesToGrandchildren`: upsert `E1#2#9` first (key `d1|E1#2#9`), prune keep `[]`: both gone. Variant: keep `[E1#2#9]` without `E1#2` -> both gone (rule 5.2.4.4).
- `Prune_OtherOwners_Untouched`: pruning `E1` leaves `E2#1`, `E2#2`, and `E10`'s connectors (add owner `E10` with `E10#1`; red case for prefix matching without `#`) untouched.
- `Prune_AbsentOwner_IsNoOp_ButValidated`: owner `d1|NOPE` with `keep: []` succeeds and bumps the generation like any delta; an invalid record is impossible to build via the factory, so cover the store-side validation through `GraphDeltaRecord` obtained from `DecodeDelta` of a valid line only for the no-op, and assert store-side `ValidatedKeepSet` indirectly via the next test.
- `Prune_UnderDelta_SimulationMirrors`: one delta `[prune(E1,[E1#1]), replace-out-edges(E1#2 -> ...)]` throws `unknown-key`; `[prune(E1,[E1#1]), replace-out-edges(E1, [has-connector E1 -> E1#2])]` throws `dangling-edge`; after each refusal the store is byte-identical (nodes/edges counts and generation unchanged). RED: a pass-1 that does not simulate lets these through and the apply pass throws `KeyNotFoundException` / corrupts.
- `Prune_UpsertThenPrune_SameDelta`: `[upsert E1#3, prune(E1,[E1#3])]` leaves `E1#3` and removes `E1#1`/`E1#2`; `[upsert E1#3, prune(E1,[])]` removes `E1#3` too; `[prune(E1,[]), upsert E1#1]` re-adds it.
- `Prune_Interop_BatchWriterDelta_AppliedByStore`: temp root `Path.Combine(Path.GetTempPath(), "rvtharness-kg2d-" + Guid)`; `new BatchWriter(root)`; complete one generation (`BeginGeneration` / `WriteNode` / `Complete(docs, DateTime utc)` as `BatchWriterTests.CompleteSimple` does); `WriteDelta([upsert E1 element, prune(E1,[E1#1]), replace-out-edges(E1, [])])`; read the file with `GraphBatchReader.ReadDeltas(File.OpenText(path))`; `ApplyDelta` on a `LoadedAsync(Basic())` store; assert `E1#2` absent, `E1#1` present. Delete the temp root in `finally`. Never `ForProcess`.
- `Overlaps_ConcurrentReaders_EqualSerialBaseline` (R3-1): build a store: a site box (`Box(0,0,0,1000,1000,10)`, category "Site") plus 3000 element boxes on a grid (category alternating "Ducts"/"Pipes", boxes that overlap neighbours so results are non-trivial), via `BulkLoad`. Serial baseline: with ONE read lease, compute `Overlaps(ducts, pipes, null, 500)` pages for a fixed set of filter pairs (include the site box vs all, ducts vs pipes) into lists of `A.Key + "|" + B.Key`. Then, under ONE held read lease (`using (await s.Lease.AcquireReadAsync())`, as `Delta_ManyBoxes` does per call), start 12 `Task.Run` tasks, each repeating all filter pairs 20 times, and assert every result equals the baseline. Tasks must be released together (`ManualResetEventSlim`/`TaskCompletionSource` barrier). Must be non-trivial (baseline `TotalCount > 0`). RED / mutant: sharing `stamp`/`epoch` per store instead of per call (`GraphStore.cs:490-491`) makes concurrent calls corrupt each other's dedupe stamps, so some result differs; the engineer proves the test kills it by TEMPORARILY hoisting `stamp`/`epoch` to instance fields in a scratch copy of the repo or by inverting nothing in the real tree (NO edit left behind; report the observed failure in the PR note). If the mutant cannot be killed reliably in 10 consecutive runs, raise task count/iterations until it is, and say so.
- `ValidateNode_EmptyDocumentOrUid_Refused` (R3-2): a node with `Document = ""` and `Key = "|u"` -> `Refusal(..., "invalid-node")` via `BulkLoad`; the same via `ApplyDelta` upsert; a node with `Uid = ""`, `Document = "d1"`, `Key = "d1|"` likewise. RED before: the old `is null` check let these pass (key `"|u"` equals `"" + "|" + "u"`). Existing tests that build empty-document nodes on purpose must be adjusted only if they fail; report each.

### 6.3 `DeltaPumpTests.cs` (2d-b) (re-read the file after KG.5b-fix; names below follow the current helpers `ReadDelta(n)`, `FakeGraphSource.OnRead`)
- UPDATE existing order assertions that list ops for element nodes (currently `:286`, `:318`, `:337`, `:451` and any record-count/index asserts nearby): every written `element` node now adds a `PruneChildren` record between the upserts and the replace-out-edges, and `Pump()`'s return value (record count) grows by one per element. Change expected sequences, not production code, and list each changed test in the report.
- `Pump_RecordOrder_ReplaceDocument_Deletes_Upserts_Prune_ReplaceOutEdges`: the full five-op order (extend `Pump_RecordOrder_...` or add alongside).
- `Pump_Element_EmitsPruneWithItsConnectors`: `OnRead` writes element `host|u1` plus connectors `host|u1#1`, `host|u1#2` and a connector of another element `host|u2#1` (both elements written): prune for `u1` has `Keep == [u1#1, u1#2]`, prune for `u2` has `[u2#1]`.
- `Pump_ElementWithNoConnectors_EmitsEmptyKeep` (RED: stale connectors would stay).
- `Pump_NonElementNodes_GetNoPrune`: a written level/connector-only node yields no prune record.
- `Pump_PruneIsOnePerElementPerKey`: duplicate element key (last write wins) -> exactly one prune.
- `Pump_MoreThan1024Connectors_SkipsPrune_DoesNotFail`: 1025 connectors on one element -> no prune record for it, pump returns > 0, `LastError` null.
- `Pump_PrunedDelta_AppliedByStore_RemovesStaleConnector` (end-to-end): load a store with element + connectors 1,2 via `BulkLoad`; pump an element read that writes only connector 1 (needs `GraphStore` reference in the test project, already present); read the pumped delta file and `ApplyDelta`; `E#2` gone, `E#1` present.

## 7. Verification (all from `C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness`; pwsh)
After 2d-a (and again after 2d-b):
1. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Graph\RvtDevHarness.Graph.csproj` -> `Build succeeded`, 0 errors, 0 new warnings in the touched files.
2. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Mcp\RvtDevHarness.Mcp.csproj -c Debug` -> succeeded.
3. `pwsh -File C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\build-matrix.ps1` -> all rows green (Core `GraphBatchFormat.cs`/`DeltaPump.cs` compile for R23 net48 through R27; shim allow-list green).
4. `pwsh -File C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\run-unit-tests.ps1` -> `Failed: 0`; the new tests listed in section 6 appear and pass.
5. Red proof: for each new test group, the engineer invalidates the assertion or runs the mutant on a COPY (`Copy-Item -Recurse` the repo to the scratchpad; no `git stash/reset/checkout/clean` in the shared tree) and records the failure text.
6. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\tests\RvtDevHarness.Tests.Revit\RvtDevHarness.Tests.Revit.csproj` builds (2024-only, per the repo's definition of done).
7. Run the R3-1 test 10 times (`dotnet test <Tests.Unit csproj> --filter "Name~ConcurrentReaders" ` in a loop of 10): 10 passes.

## 8. Boundaries
- Protocol untouched; `ContractVersion` stays; no shim file, no PackageReference, no csproj edit (Tests.Unit already link-compiles `GraphBatchFormat.cs`, `DeltaPump.cs`, `BatchWriter.cs`; verify with `build`, do not edit the csproj).
- Additive wire change only: older delta files (no `prune-children`) decode and apply exactly as before. A store that predates the op refuses a delta containing it as `invalid-node` unknown op, which is the intended fail-closed behaviour; ship both sides together.
- Do not change `delete-node` semantics, `replace-document`, `GraphStoreException` code set, `GraphLimits.MaxProps/MaxPropString`, `BulkLoad`, the snapshot format, or the lease rules (`RequireWrite`/read lease). `ApplyDelta` stays two-pass and atomic: prune never throws in pass 2.
- Safety rails (CLAUDE.md "do not weaken") in scope: none of the gate/guard/token rails are touched. Trust boundary: Core graph code stays inside it, Revit-free, no `Autodesk` text, no shim reference; `GraphBatchFormat.cs` keeps net48-safe constructs (no `Math.Clamp`, no `string.Contains(char)`, no `HashSet` ctor features newer than net48, no `record`/`init`).
- Threat model for the new input (a delta file is an on-disk, possibly hand-edited or corrupt input): entry points are `DecodeDelta` (via `GraphBatchReader.ReadDeltas` from the loader), `ApplyDelta` called with hand-built records (tests), and the pump's factory call. Variants and the covering rule: `key` empty -> factory/decoder refuse; `keep` entry with prefix but no `#` (`E10` vs `E1`) -> descendant rule refuses (the `#` is part of the compared prefix); entry equal to the owner or to the bare prefix -> refused; case differences (`d1|e1#1` vs `d1|E1#1`) are NOT descendants (Ordinal compare, same as the cascade) and are refused; duplicates -> refused; > 1024 entries -> refused (bounds memory/time of the keep set); keys in another document (`d2|E1#1` under `d1|E1`) -> not a descendant, refused; owner absent -> validated, then no-op; keep keys absent from the store -> ignored, never create nodes; a prune must never delete the owner or any non-descendant (tests above). Pruning is bounded by the owner's descendant set, so it cannot reach other documents.
- Concurrent siblings: none known for these 6 files besides KG.5b-fix (edits `DeltaPump.cs`, `DeltaPumpTests.cs`) and the KG.5c/KG.6 work that already shows as uncommitted (`CoreRouter.cs`, `HarnessCore.cs`, `GraphSource.cs`, `GraphOps.cs`, `GraphLoader.cs`, `GraphSnapshot.cs`, `BoundedLineReader.cs`, `GraphLoaderTests.cs`, `GraphOpsTests.cs`, `GraphSnapshotTests.cs`, `Tests.Unit.csproj`). Do not edit or "fix" those; an unexpected diff or failure there is theirs. Forbidden in the shared tree: `git stash`, `git reset`, `git checkout --`, `git clean`. Retry once on MSB3027/MSB3021 (file in use) before reporting. No commits.

## 9. Done
- Diff limited to the Files table (stage 2d-a: 4 files; stage 2d-b: 2 files); nothing else changed by this WP.
- `GraphDeltaOps.PruneChildren`, `GraphLimits.MaxPruneKeep == 1024`, `GraphDeltaRecord.Keep`, `GraphDeltaRecord.PruneChildren(string, IReadOnlyList<string>)` exist with the signatures in 5.1; encode/decode round-trip.
- `ApplyDelta` handles the op in both passes with the simulation mirroring it (the `unknown-key`/`dangling-edge` tests pass; the store is unchanged after a refusal).
- `ValidateNode` uses `string.IsNullOrEmpty` for document and uid; the R3-2 tests pass.
- The R3-1 test passes 10/10 and the engineer reports the mutant (shared stamp/epoch) failing it.
- The pump emits one `prune-children` per written element, in the order replace-document, deletes, upserts, prune-children, replace-out-edges; the existing order tests are updated and every one named in the report.
- All commands in section 7 give the stated observation (`Failed: 0`, build-matrix green).
- Report states: GraphLoader unchanged and why (5 of section 4), and the known residual (5.3.5) for the orchestrator.

## 10. Research gaps
none. (BCL only: `HashSet<string>(StringComparer.Ordinal)`, `string.StartsWith(string, StringComparison.Ordinal)`, `List<T>.Sort(StringComparer.Ordinal)` are already used in these files.)

## Orchestrator addendum (2026-12-17): risk 5.3.5 resolved

When the store refuses a delta, the graph does **not** recover at the next pump. GraphLoader remembers the refusal and stops applying deltas for that generation, so the graph stays stale until a rebuild. A same-file dangling edge therefore has to be prevented inside the pump (2d-b).

1. After building the prune sets for every element written in the file, the pump computes `prunedKeys`. These are the existing connector keys `B#n` that this file's prune records will remove. The pump can't see the store, so it uses the approximation below instead.
   - When B is written in this file, any `B#...` key that B's read did NOT write counts as pruned. The keep list is authoritative.
   - Every `replace-out-edges` edge whose `To` is a `B#...` key of an element B written in this file, and which is not in B's keep set, is dropped before WriteDelta.
2. Count those drops in a new `public long DroppedPrunedTargetEdges { get; }`, backed by Interlocked and counted only on success, the same rule as `DroppedForeignEdges`. KG.5c/KG.4 status reports it.
3. Red test: one file with element A (edge `connects-to` A#1 → B#2) and element B (now writing only B#1). The resulting delta applies cleanly to a store that held B#1 and B#2. B#2 is gone, the edge is absent, and the counter is 1. Without the filter, the delta is refused `dangling-edge`.
4. 2d-a needs no change. The store keeps refusing dangling edges atomically; that is its contract.

## Orchestrator addendum 2 (2026-12-17): delta file record cap (KG.2b audit R2-3)
2d-b also caps each delta file at `GraphLimits.MaxDeltaRecords = 50_000` records (define it in GraphBatchFormat in 2d-b; it is Core-side).
- When a pump's records would exceed the cap, DeltaPump splits them across consecutive `WriteDelta` calls, in order. One element's records (its upsert, its connectors, its prune-children and its replace-out-edges) are never split across files.
- Test: 60k upserts produce 2 files, and catch-up applies both in order.

## Orchestrator addendum 3 (2026-12-17): KG.5b-fix audit m1-m3, in 2d-b's DeltaPumpTests.cs
- m1+m2: a source with 2 foreign-From edges and the `.tmp` writer obstacle. Pump → `DroppedForeignEdges == 0`. Remove the obstacle and pump → 2. Record a second change and pump → 4. It must kill both "count in the read loop" and "Exchange instead of Add".
- m3: clock seam starting at 10,000, +1 per call; 300 upserts; budget 25. All 3 sub-batches are read. It must kill `startMs = 0`.
- Apply the same counting rules to the new `DroppedPrunedTargetEdges`.
