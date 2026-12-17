# WP-KG.2a - net8 graph library: in-memory GraphStore, async lease, spatial grid

## 1. Objective
Create the Revit-free net8 library `RvtDevHarness.Graph` holding `GraphStore` (typed reads + writes over the KG.1 records), `AsyncReadWriteLease` and `SpatialGrid`, wire it into the sln and Tests.Unit, and prove it with unit tests.

## 2. Plan items covered
Plan `iterative-dreaming-stardust-of-63629980-...md`, WP row KG.2a (+ binding Architecture); `docs\model-graph-selection.md` section 5 and section 10 items 2, 3, 7, 8. Depends on KG.1 (pinned API: `.claude\worklog\wp\WP-KG.1.md` section 5.1). graphify could not be run (no shell in the PM); spec built from Read/Grep.

## 3. Analog
Project shape: `src\RvtDevHarness.Mcp\RvtDevHarness.Mcp.csproj` (net8, `Directory.Build.props` gives Nullable enable, ImplicitUsings disable, LangVersion latest, so every file needs explicit `using`). Async semaphore idiom: `src\RvtDevHarness.Mcp\BridgeCore.cs:36,200` (`SemaphoreSlim`, `await _gate.WaitAsync(ct).ConfigureAwait(false)`). Store layout: RS-24 `MemStore.cs` (dense index, key to index dictionary, per-node out/in `List<Adj>` with a `byte` rel tag, replace-never-mutate on upsert).

## 4. Files
| path | new/modify | what changes |
|---|---|---|
| src\RvtDevHarness.Graph\RvtDevHarness.Graph.csproj | new | net8 library, links `GraphBatchFormat.cs`, ProjectReference Protocol |
| src\RvtDevHarness.Graph\AsyncReadWriteLease.cs | new | writer-preferring async RW lease |
| src\RvtDevHarness.Graph\SpatialGrid.cs | new | `Aabb` + XY uniform grid with overflow list |
| src\RvtDevHarness.Graph\GraphStore.cs | new | interfaces, result types, `GraphStore` |
| RvtDevHarness.sln | modify | one project entry + config rows for it (Mcp-style, copy the Protocol block, new GUID) |
| tests\RvtDevHarness.Tests.Unit\RvtDevHarness.Tests.Unit.csproj | modify | add ProjectReference to Graph; REMOVE the KG.1 `GraphBatchFormat.cs` `<Compile>` link block (section 5.5) |
| tests\RvtDevHarness.Tests.Unit\AsyncReadWriteLeaseTests.cs | new | lease tests |
| tests\RvtDevHarness.Tests.Unit\SpatialGridTests.cs | new | grid tests |
| tests\RvtDevHarness.Tests.Unit\GraphStoreTests.cs | new | store tests |

Nothing else may be touched (not `RvtDevHarness.Core.csproj`, not any `src\RvtDevHarness.Core\**`, not Mcp, not the shim). Construction sites of the new types: tests only (`new GraphStore()`, `new AsyncReadWriteLease()`, `new SpatialGrid()`); none takes a path, none resolves to a user location (no I/O in this WP).

## 5. Prescribed changes

### 5.1 RvtDevHarness.Graph.csproj
Copy the Mcp csproj skeleton: `Sdk="Microsoft.NET.Sdk"`, `<TargetFramework>net8.0</TargetFramework>`, `<AssemblyName>RvtDevHarness.Graph</AssemblyName>`, `<RootNamespace>RvtDevHarness.Graph</RootNamespace>`, `<IsPackable>false</IsPackable>`, no OutputType (library). ItemGroup: `<ProjectReference Include="..\RvtDevHarness.Protocol\RvtDevHarness.Protocol.csproj" />` and `<Compile Include="..\RvtDevHarness.Core\Graph\GraphBatchFormat.cs" Link="Linked\GraphBatchFormat.cs" />`. NO PackageReference, NO Revit/Nice3point reference, NO Hot Chocolate (KG.3). Types `GraphNode/GraphEdge/GraphBbox/GraphKeys/GraphNodeKinds/GraphEdgeKinds/GraphDeltaRecord/GraphDeltaOps/GraphDocumentInfo` come from namespace `RvtDevHarness.Core.Graph` (KG.1); this library's own types live in `RvtDevHarness.Graph`.

### 5.2 AsyncReadWriteLease.cs (namespace `RvtDevHarness.Graph`)
`public sealed class AsyncReadWriteLease` with: `public Task<IDisposable> AcquireReadAsync(CancellationToken ct = default)`; `public Task<IDisposable> AcquireWriteAsync(CancellationToken ct = default)`; `public int ReadersHeld { get; }` (read under the internal lock); `public bool WriterHeld { get; }` (volatile). Implementation: the turnstile pattern with two `SemaphoreSlim(1,1)` (`_turnstile`, `_resource`) and a `lock`-guarded `int _readers`. NOT `ReaderWriterLockSlim`.
1. Read: `await _turnstile.WaitAsync(ct)`; then in try/finally `_turnstile.Release()`: `bool first; lock { first = _readers == 0; if (!first) _readers++; }` if `first` then `await _resource.WaitAsync(ct)` and, after it succeeds, `lock { _readers++; }`. (A cancelled first reader must leave `_readers` untouched and the turnstile released.) Returns a disposer.
2. Read disposer (idempotent via `Interlocked.Exchange` flag): `lock { if (--_readers == 0) _resource.Release(); }`.
3. Write: `await _turnstile.WaitAsync(ct)` (this blocks every reader that arrives after the writer: writer preference); then `try { await _resource.WaitAsync(ct); } catch { _turnstile.Release(); throw; }`; set `WriterHeld = true`. Disposer (idempotent): `WriterHeld = false; _resource.Release(); _turnstile.Release();`.
4. All awaits use `.ConfigureAwait(false)`. A cancelled/pre-cancelled token throws `OperationCanceledException` (from `WaitAsync`) and leaves no semaphore held. Guarantee: a reader requested after a queued writer is granted only after that writer's lease is disposed. Writer-to-writer order rests on `SemaphoreSlim` and is NOT asserted. Not reentrant: acquiring write while holding read on the same flow deadlocks (documented in a class comment).

### 5.3 SpatialGrid.cs
`public readonly struct Aabb`: public readonly doubles `MinX, MinY, MinZ, MaxX, MaxY, MaxZ`, `public readonly bool IsSet`; ctor `(double minX, double minY, double minZ, double maxX, double maxY, double maxZ)` sets `IsSet = true` (default struct = no box); `public bool Intersects(in Aabb o)` = inclusive AABB test in X, Y and Z (`MinX <= o.MaxX && MaxX >= o.MinX && ...`), false if either is unset; `public static Aabb From(GraphBbox b)`.

`public sealed class SpatialGrid`:
- `public void Rebuild(IReadOnlyList<Aabb> boxesBySlot)`: extent = union of all `IsSet` boxes (none => empty grid). Per axis (X and Y only): `cell = Math.Max(1.0, (max - min) / 256.0)`; origin = extent min; cell counts `nx = (int)Math.Floor((maxX - minX) / cellX) + 1`, `ny` likewise (<= 257 each). Cells: `List<int>?[nx * ny]`, row-major `iy * nx + ix`. Every set box is then `Add`ed. Units are the box's own (metres): real site coordinates (x about 350000) are handled because cells are relative to the extent origin; nothing is clamped.
- `public void Add(int slot, in Aabb box)`: if not `IsSet` return. If the box lies wholly inside `[origin, origin + n*cell)` in XY AND would cover <= `MaxCellsPerBox` (1024) cells, add `slot` to each covered cell; otherwise add to `_overflow` (`List<int>`). NEVER clamp a coordinate to the grid.
- `public void Remove(int slot, in Aabb oldBox)`: mirror of `Add` (same placement decision from `oldBox`); `List<int>.Remove(slot)`.
- `public void Query(in Aabb q, List<int> slots)`: appends distinct candidate slots from covered cells (cells clamped for the READ range only: the query range is clipped to the grid, which is safe because anything outside is in `_overflow`) plus ALL `_overflow` slots; dedupe with a `HashSet<int>`; caller does the exact `Intersects`. Order of `slots` is unspecified; the store sorts.
- `public int OverflowCount { get; }`, `public int Count { get; }` (slots held), `public double CellSizeX { get; }`, `public double CellSizeY { get; }`, `public bool NeedsRebuild => OverflowCount > 1024 && OverflowCount > Count / 10`.
PINNED CHOICE (orchestrator decision 4): out-of-extent or very large boxes go to the overflow list; the store calls `Rebuild` at the end of `ApplyDelta` when `NeedsRebuild`. No silent clamp anywhere.

### 5.4 GraphStore.cs
Constants/types (all `public`, namespace `RvtDevHarness.Graph`; classes with get-only/ctor style, no `record`):
- `public enum EdgeDirection { Out, In }`.
- `public sealed class GraphStoreException : Exception` with `public string Code { get; }`; ctor `(string code, string message)`. Codes: `bad-cursor`, `stale-cursor`, `bad-limit`, `no-lease`, `duplicate-key`, `dangling-edge`, `unknown-key`, `invalid-node`, `invalid-edge`.
- `public sealed class GraphPage<T>` { `IReadOnlyList<T> Items`, `int TotalCount`, `string? NextCursor`, `bool Truncated` } (ctor sets all).
- `public sealed class GraphNodeFilter` { `string? Kind, Document, Category, NameContains` } (all settable, all optional; Kind/Document/Category exact ordinal; NameContains `IndexOf(..., StringComparison.OrdinalIgnoreCase) >= 0`).
- `public sealed class GraphTraceHit` { `GraphNode Node; int Depth; string ViaEdgeKind; string ParentKey` }; `public sealed class GraphTraceResult` { `IReadOnlyList<GraphTraceHit> Hits; bool Truncated` }.
- `public sealed class GraphOverlapPair` { `GraphNode A; GraphNode B` }.
- `public sealed class GraphCounts` { `IReadOnlyDictionary<string,long> NodesByKind` (all 8 kinds, zeros included), `IReadOnlyDictionary<string,long> EdgesByKind` (all 9), `long Generation` }.
- `public interface IGraphReader` (the ONLY type GraphQL will see; no write member): `long Generation { get; }`, `GraphNode? GetByKey(string key, CancellationToken ct = default)`, `GraphNode? GetByDocumentAndUid(string document, string uid, CancellationToken ct = default)`, `GraphPage<GraphNode> Neighbours(string key, string? edgeKind, EdgeDirection direction, string? cursor = null, int limit = 50, CancellationToken ct = default)`, `GraphPage<GraphNode> Nodes(GraphNodeFilter filter, string? cursor = null, int limit = 50, CancellationToken ct = default)`, `GraphTraceResult Trace(string startKey, int maxDepth, IReadOnlyList<string>? edgeKinds, int limit = 50, CancellationToken ct = default)`, `GraphPage<GraphOverlapPair> Overlaps(GraphNodeFilter a, GraphNodeFilter b, string? cursor = null, int limit = 50, CancellationToken ct = default)`, `GraphCounts CountsByKind(CancellationToken ct = default)`, `IReadOnlyList<GraphDocumentInfo> Documents(CancellationToken ct = default)`.
- `public interface IGraphWriter`: `void BulkLoad(IEnumerable<GraphNode> nodes, IEnumerable<GraphEdge> edges, CancellationToken ct = default)`, `void ApplyDelta(IEnumerable<GraphDeltaRecord> records, CancellationToken ct = default)`, `void Clear()`.
- `public sealed class GraphStore : IGraphReader, IGraphWriter`: `public const int DefaultLimit = 50, MaxLimit = 500, MaxTraceDepth = 32, MaxOverlapScan = 100000;` `public AsyncReadWriteLease Lease { get; } = new AsyncReadWriteLease();` `public long Generation => Volatile.Read(ref _generation);`. Parameterless ctor (in-memory only; no path).

Rules:
1. LEASE (decision 5; PINNED: throw, not Debug.Assert, because a failed Debug.Assert kills the test host): the store does no per-call locking. Every read method first calls `RequireRead()` = throw `GraphStoreException("no-lease", ...)` unless `Lease.ReadersHeld > 0 || Lease.WriterHeld`; every writer method calls `RequireWrite()` = throw unless `Lease.WriterHeld`. Callers hold one lease for a whole request (this is how KG.3 gets per-request consistency); class comment says so. The checks are existence checks, not ownership proofs.
2. `Generation` is incremented once at the end of each SUCCESSFUL `BulkLoad`, `ApplyDelta` (even an empty one) and `Clear`. A failing call leaves state and generation unchanged.
3. Storage (struct-of-arrays in one private `State` object; `BulkLoad` builds a fresh `State` then swaps it, `ApplyDelta`/`Clear` mutate/replace under the write lease): `GraphNode?[] nodes` (slot index), `Aabb[] boxes`, `bool[] alive`, `Dictionary<string,int> index` (ordinal), `List<Adj>?[] out, in` where `struct Adj { public byte Rel; public int Nbr; }` and `Rel` = index in `GraphEdgeKinds.All`, `long[] nodeKindCount`, `long[] edgeKindCount`, `Stack<int> free`, one `SpatialGrid`. Stored `GraphNode` objects are treated as immutable: upsert REPLACES the object. Slot order = BulkLoad input order, then appended/reused slots.
4. `BulkLoad`: refuse (before swap, `GraphStoreException`) a node with empty Key, invalid Kind, or a bbox with any Min greater than Max (`invalid-node`); duplicate Key (`duplicate-key`); an edge with invalid kind (`invalid-edge`) or an endpoint key not among the nodes (`dangling-edge`). A duplicate edge (same rel, from, to) is ignored (dedupe by scanning the FROM node's out list). After loading, sort every adjacency list by `(Nbr, Rel)`, `grid.Rebuild(boxes)`. Checks `ct` every 1024 items.
5. `ApplyDelta` is two-pass. Pass 1 validates every record against a simulated key set (existing keys plus keys upserted earlier in this call, minus keys deleted earlier, minus keys whose `Document` equals a replaced document) and throws `GraphStoreException` naming the record index before any mutation: `upsert-node` node invalid (as rule 4); `replace-out-edges` with unknown `From` (`unknown-key`), an invalid edge kind, or a `To` not in the simulated set (`dangling-edge`). Pass 2 applies in order: (a) upsert-node: new key adds a slot (reuse `free` first); existing key replaces the object in place, KEEPS its edges, updates kind counts, `grid.Remove(old)` then `grid.Add(new)`. (b) replace-out-edges: remove all out edges of `From` (and the mirrored in-entries), add the new ones (deduped), re-sort the touched lists. (c) delete-node: absent key is a no-op; otherwise remove the node and ALL its in and out edges, mark slot free, `grid.Remove`. (d) replace-document: delete every node whose `Document == rec.Document` (including the `$document` node) as in (c); a later upsert re-adds. Finally `if (grid.NeedsRebuild) grid.Rebuild(boxes)`; bump generation.
6. Cursor (decision 3): opaque string `tag + generation + "." + offset` (decimal digits only, `tag` one of `n` Neighbours, `l` Nodes, `o` Overlaps); produced by `GraphStore` only. Decode is strict: any other shape, wrong tag, negative or overflowing numbers => `GraphStoreException("bad-cursor")`; `generation != Generation` => `GraphStoreException("stale-cursor")`. `NextCursor` is null on the last page.
7. Limit: `1..MaxLimit` (500) enforced in the store; `limit < 1 || > 500` => `GraphStoreException("bad-limit")`. Default 50 comes from the parameter default.
8. `GetByKey`: ordinal lookup, null when absent. `GetByDocumentAndUid` = `GetByKey(GraphKeys.NodeKey(document, uid))`, returning null (not throwing) for an empty document, a document containing `|`, or an empty uid.
9. `Neighbours(key, edgeKind, direction, cursor, limit)`: unknown `key` => empty page (TotalCount 0); `edgeKind` null = all kinds, non-null must satisfy `GraphEdgeKinds.IsValid` else `GraphStoreException("invalid-edge")`. Walk `out` (Out) or `in` (In) list in stored order (sorted by neighbour slot); `TotalCount` = matching count over the full list; page = `[offset, offset+limit)`.
10. `Nodes(filter, ...)`: scan alive slots in ascending slot order applying the filter; `TotalCount` = full match count. Order is stable within a generation (not sorted by key; documented).
11. `Trace(startKey, maxDepth, edgeKinds, limit, ct)`: directed BFS along OUT edges only. `edgeKinds` null/empty defaults to `{has-connector, connects-to}` (callers may add `in-system`); invalid kind => `invalid-edge`; `maxDepth` outside `0..MaxTraceDepth` => `ArgumentOutOfRangeException`; unknown start => empty result. Start node excluded; visited set makes loops terminate; a hit records `Depth` (1-based), `ViaEdgeKind`, `ParentKey`. Stops when `limit` hits collected (`Truncated = true` if more existed). `limit` rules as rule 7. `ct.ThrowIfCancellationRequested()` at entry AND every 1024 inner-loop iterations (`(++iter & 1023) == 0`).
12. `Overlaps(a, b, cursor, limit, ct)`: candidates A = alive slots with a box matching filter `a` (slot order); for each A, `grid.Query` with A's box, sort candidate slots ascending, keep slots != A's with a box matching filter `b` and `Aabb.Intersects` true. Pair order = (A slot, B slot). Offset skips the first N pairs. Enumeration stops after `MaxOverlapScan` pairs (`Truncated = true`, `TotalCount` then a lower bound). A pair appears in both orders if both filters match both nodes (documented). Same `ct` cadence as Trace (entry + every 1024 iterations, counting candidate visits). Nodes without a bbox never overlap.
13. `CountsByKind`: O(1) from the incremental counters. `Documents()`: nodes with `Kind == "document"` as `new GraphDocumentInfo(node.Key, node.Name, isLink)`, `isLink = node.Props` contains key `"isLink"` with value `true` (bool); sorted by Key ordinal. (The `isLink` prop name is a contract KG.5/KG.6 must honour; KG.1 does not validate prop names.)

### 5.5 Project wiring
1. `RvtDevHarness.sln`: add `Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "RvtDevHarness.Graph", "src\RvtDevHarness.Graph\RvtDevHarness.Graph.csproj", "{<new GUID>}"` / `EndProject` after the Mcp entry (sln line 28-29), plus the 12 `ProjectConfigurationPlatforms` rows (Debug/Release x Any CPU/x64/x86, `.ActiveCfg` and `.Build.0`, copied from the Protocol rows at sln lines 40-51), and a `NestedProjects` row to the `src` folder `{827E0CD3-B72D-47B6-A68D-7590B98EB39B}` mirroring how the Mcp GUID is nested.
2. Tests.Unit csproj: after line 26 (`...RvtDevHarness.Mcp.csproj" />`) add exactly `<ProjectReference Include="..\..\src\RvtDevHarness.Graph\RvtDevHarness.Graph.csproj" />`. REMOVE the KG.1 block `<Compile Include="..\..\src\RvtDevHarness.Core\Graph\GraphBatchFormat.cs"> <Link>Linked\GraphBatchFormat.cs</Link> </Compile>` (about 3 lines near the `PreviewGeometryPolicy.cs` entry, csproj ~line 100-102) and any comment that belongs only to it. Reason: the Graph assembly now compiles that file; keeping the link would define the same types in two assemblies (CS0436 warning, and `GraphStore` would reject the test assembly's local `GraphNode` with CS1503). Types now come via the ProjectReference. If the KG.1 block is absent (KG.1 not landed) STOP and report. Touch no other line (sibling KG.5 adds `<Compile>` links for `DeltaJournal.cs`, `BatchWriter.cs`, `ExtractionCursor.cs`, `GraphOps.cs` elsewhere in the same ItemGroup; those files reference `RvtDevHarness.Core.Graph` types, which now resolve through the ProjectReference).

## 6. Tests
Namespace `RvtDevHarness.Tests.Unit`, `[TestFixture]`, `Assert.That` (style of `CoreRouterTests.cs`). Fixture helper builds a small graph in code (document `d1`; level; 3 elements with bboxes; 2 connectors per element; edges `in-model`, `on-level`, `has-connector`, `connects-to`, `instance-of`) and an `async Task<T> WithRead(...)`/`WithWrite(...)` helper that acquires the lease around the call. RED PROOF: write the three test files FIRST (before the lib exists and before the wiring) and run the Tests.Unit build; it must fail with `CS0246`/`CS0234` for `RvtDevHarness.Graph`/`GraphStore`; paste it in the report.

### AsyncReadWriteLeaseTests.cs
1. `Readers_AreConcurrent`: two read leases held at once; `ReadersHeld == 2`; disposing both returns it to 0 (red: a mutex-style lease would block the second).
2. `Writer_ExcludesReaders`: while write held, a read task is not complete after 100 ms; completes after write disposal.
3. `Writer_Preference`: R1 held; W requested (not complete); R2 requested after W (not complete); dispose R1 => W completes BEFORE R2; dispose W => R2 completes (red: a reader-preferring lock would grant R2 first).
4. `NoDeadlock_ManyMixed`: 50 mixed read/write tasks with short `Task.Delay(1)` bodies all complete within 10 s (`Task.WhenAll` with `WaitAsync(TimeSpan)`).
5. `CancelledWaitingWriter_ReleasesTurnstile`: R1 held, W waits with a CTS, cancel W (`OperationCanceledException`), a new reader R2 completes immediately (red: a leaked turnstile hangs R2).
6. `CancelledFirstReader_LeavesCountZero`: write held, a reader waits with a CTS, cancel it; `ReadersHeld == 0` and after write disposal a fresh reader succeeds.
7. `Dispose_IsIdempotent`: disposing a read lease twice leaves `ReadersHeld == 0` and a writer can still acquire.
8. `PreCancelledToken_Throws`: both Acquire methods throw `OperationCanceledException`.

### SpatialGridTests.cs
1. `Finds_Overlap_AtSiteCoordinates`: boxes around x = 350000, y = 4500000 (metres) intersect/miss as expected; query returns the true intersecting slot.
2. `Finds_Overlap_NegativeCoordinates`: boxes at x,y in -2000..-1900; same.
3. `Touching_CountsAsOverlap_Z_Separates`: faces touching in XY intersect (inclusive); equal XY but disjoint Z does NOT intersect `Aabb.Intersects`.
4. `CellSize_IsMax1m_ExtentOver256`: extent 100 m => cell 1.0; extent 51200 m => cell 200 (`CellSizeX`).
5. `OutOfExtent_Add_GoesToOverflow_StillFound`: after `Rebuild`, `Add` a box 10 km outside; `OverflowCount == 1`; `Query` still returns it (red: a clamping grid loses or mis-buckets it).
6. `Remove_Then_Query_Absent` and `NeedsRebuild_TriggersAfterManyOverflow` (add 1100 outside boxes, `NeedsRebuild` true; `Rebuild` clears `OverflowCount` to 0 when they fit the new extent).
7. `HugeBox_UsesOverflow`: a box spanning the whole extent is found by queries anywhere.
8. `Empty_Grid_Query_ReturnsNothing`.

### GraphStoreTests.cs
1. `ReadWithoutLease_Throws_NoLease` and `WriteWithReadLeaseOnly_Throws` (code `no-lease`).
2. `BulkLoad_CountsAndGeneration`: `CountsByKind` matches fixture, `Generation == 1`; a second `BulkLoad` makes 2; a refused `BulkLoad` leaves generation and data unchanged.
3. `BulkLoad_Refuses`: duplicate key (`duplicate-key`), dangling edge (`dangling-edge`), inverted bbox (`invalid-node`).
4. `GetByKey_And_ByDocumentAndUid`: hit, miss (null), empty uid/`|` document => null.
5. `Adjacency_BothWays`: `Neighbours(el, has-connector, Out)` lists its connectors; `Neighbours(conn, has-connector, In)` lists the element; `edgeKind` null lists all; invalid kind refused.
6. `Neighbours_Paginated_CompleteAndStable`: level with 1200 `on-level` In-neighbours, `limit` 500 walk via `NextCursor` yields 1200 distinct nodes in the same order as a single `limit` 500 pass twice; `TotalCount == 1200` on every page; last page `NextCursor == null`.
7. `Limit_Enforced`: 0, 501, -1 => `bad-limit`; 500 accepted.
8. `Cursor_Stale_Refused`: take a cursor, `ApplyDelta` (any upsert), reuse => `stale-cursor`; garbage `"x"`, `"n1."`, a cursor with the wrong tag (Nodes cursor into Neighbours) => `bad-cursor`.
9. `Trace_DepthLimit`: chain element-connector-connector-element...; `maxDepth` 1 returns only first hop, larger depth more; `Depth` values correct; start excluded.
10. `Trace_Loop_Terminates`: A to B to A connects-to cycle; finishes, each node once. `Trace_LimitTruncates`: `limit` 2 on a star of 10 => 2 hits, `Truncated`.
11. `Trace_Cancelled_Throws`: pre-cancelled token throws `OperationCanceledException` (also on a 3000-node chain). `Overlaps_Cancelled_Throws` likewise. (The 1024-iteration cadence is audited by grep of `& 1023`; it cannot be tested deterministically.)
12. `Trace_DepthOutOfRange_Throws`: 33 and -1 => `ArgumentOutOfRangeException`.
13. `Overlaps_FindsPairs_RealCoordinates`: elements at x about 350000 m in docs `d1` and `d2` (categories "Ducts"/"Pipes"), plus a negative-coordinate pair; asserts exact pairs, `TotalCount`, document filter narrows, a box overlapping in XY but not Z is not reported, pair order = (A slot, B slot), paging via cursor complete.
14. `Nodes_Filter`: by kind, document, category, name substring (case-insensitive); paginated total correct.
15. `Delta_Upsert_NewAndReplace`: new node appears (count+1); replace keeps its edges, updates name and moves its grid box (old position no longer overlaps, new does).
16. `Delta_ReplaceOutEdges`: old out edges gone (and the mirrored In lists), new present, deduped; unknown `From` => `unknown-key`; missing `To` => `dangling-edge`; store unchanged and generation unchanged after the refusal (red: single-pass apply leaves partial state).
17. `Delta_DeleteNode`: node and all in/out edges gone, counts drop, absent key no-op, slot reused by a later upsert, `GetByKey` null.
18. `Delta_ReplaceDocument`: all nodes of the document removed incl. `$document`, edges from other documents into them removed, other document intact; re-upsert works.
19. `Documents_ListsDocumentNodes`: sorted by key, `isLink` from the bool prop.

## 7. Verification
Run from `C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness` (pwsh):
1. Red proof (section 6) before the library exists: `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\tests\RvtDevHarness.Tests.Unit\RvtDevHarness.Tests.Unit.csproj` fails with CS0246/CS0234.
2. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Graph\RvtDevHarness.Graph.csproj -c Debug` - 0 errors, and no CS0436 in the output.
3. `pwsh -File C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\build-matrix.ps1` - green (Core/shim R23-R27 unchanged; Graph is not part of the matrix, so step 2 stands alone).
4. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Mcp\RvtDevHarness.Mcp.csproj -c Debug` - 0 errors.
5. `pwsh -File C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\run-unit-tests.ps1` - `Failed: 0`; passed = count after KG.1 (state it; take it from the KG.1 report) + the `[Test]` count of the three new files (8 + 8 + 19 test methods as written; TestCase expansions add more, state the real number).
6. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\tests\RvtDevHarness.Tests.Revit\RvtDevHarness.Tests.Revit.csproj` per repo DoD (if issue #11 NUnit 4.6.1 break appears, report it verbatim as pre-existing, do not fix).
7. `C:\Users\mattycakes\.local\bin\graphify.exe update .` - completes. Live-Revit: nothing to verify (no Revit reference, no protocol path).

## 8. Boundaries
- Do not touch `src\RvtDevHarness.Core\**` (KG.1 owns `GraphBatchFormat.cs`; KG.5 owns `DeltaJournal.cs`, `BatchWriter.cs`, `ExtractionCursor.cs`, `GraphOps.cs`, `CoreRouter.cs` and their tests), Mcp, shim, Protocol. No `PackageReference` anywhere in the Graph csproj; no Hot Chocolate; no Revit reference. `ProtocolConstants.ContractVersion` unchanged. No I/O, no `Environment.GetFolderPath`, no default path.
- CLAUDE.md rails in scope (do not weaken): shim stays zero-dependency (untouched); "Put new request handling and features in Core, not the shim" (this library is a host-side component, never loaded into Revit); loopback/session-token/gate/guard/preview/Python rails are not touched. The read-only surface: `IGraphReader` exposes no write member; `IGraphWriter` and `GraphStore.Lease` are for the host loader only (KG.2b/KG.3 must pass only `IGraphReader` to the schema layer).
- Threat model (entry points are the `IGraphReader` methods, later reachable from a GraphQL request): every method takes a `CancellationToken`; limit capped at 500 (`bad-limit`) on Neighbours/Nodes/Overlaps/Trace; Trace depth capped at 32; overlap scan capped at 100000 pairs; cursor variants (garbage, wrong tag, negative/overflowing numbers, other generation, null) covered by rule 6; key variants (unknown, empty, case-different keys: lookups are ordinal, so `D1|U` does not match `d1|u`) return null/empty, never throw except through the pinned exception codes; boxes at huge/negative/NaN coordinates: NaN is already refused by KG.1 `GraphBbox` finite check, huge boxes go to the overflow list; reads without a lease are refused (`no-lease`); writes need the write lease.
- Concurrent siblings: KG.5 (Core files above, `CoreRouter.cs`, its own Tests.Unit test files) runs beside KG.2a and also edits `Tests.Unit.csproj` (adds `<Compile>` links only). KG.2a edits only the ProjectReference line after line 26 and removes the KG.1 `GraphBatchFormat` block. Re-read the csproj immediately before editing; edit with minimal-span replacements. Any diff outside the Files table is a sibling's: report, do not revert. FORBIDDEN: `git stash`, `git reset`, `git checkout --`, `git restore`, `git clean`, `git commit`, `git add`; on MSB3027/MSB3021 retry once then report. Do the work yourself; spawn no agents.

## 9. Done
1. The three Graph source files and csproj exist; csproj has exactly one Protocol ProjectReference, one `GraphBatchFormat.cs` Compile link, zero PackageReference; sln lists the project and builds it.
2. Tests.Unit csproj: has the Graph ProjectReference; contains NO `GraphBatchFormat.cs` text; `dotnet build` of Tests.Unit prints no CS0436 and no CS1503.
3. Every member of section 5 exists with the exact signature; grep checks: `ReaderWriterLockSlim` absent, `Debug.Assert` absent, `& 1023` present in Trace and Overlaps, `Math.Clamp` absent from `SpatialGrid.Add/Remove`, no `Autodesk`.
4. All section 6 tests exist and pass; report includes the red-case output.
5. Commands 2-6 of section 7 green; unit `Failed: 0` with passed = previous + new (both numbers stated).
6. `git status` scoped to the Files-table paths shows only those nine (6 new/2 project-file modifies counted as in the table); nothing under `src\RvtDevHarness.Core\`.

## 10. Research gaps
none. (All APIs used are BCL-standard and used in the repo: `SemaphoreSlim.WaitAsync(CancellationToken)` at `BridgeCore.cs:200`; `Dictionary`, `Stack`, `HashSet`, `Interlocked`, `Volatile`. Reviewer notes: `SemaphoreSlim` wake order is not documented as FIFO, so tests do not assert writer-vs-writer order. Cross-WP contracts for the orchestrator: KG.5/KG.6 must emit no dangling edges and must set document-node prop `isLink`; the Tests.Unit link of `GraphBatchFormat.cs` moves to the ProjectReference, and KG.5's linked Core files must keep compiling against it.)
