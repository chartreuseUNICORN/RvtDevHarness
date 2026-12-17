# WP-KG.2b - graph loader (NDJSON generations + deltas) and binary snapshot, in the Graph library

## 1. Objective
Add `GraphLoader` (catch-up from the Core batch directory into a `GraphStore`, full load + ordered deltas), `GraphSnapshot` (binary fast-start cache) and a bounded NDJSON line reader to `RvtDevHarness.Graph`, proven by unit tests over real `BatchWriter` fixtures.

## 2. Plan items covered
Plan `iterative-dreaming-stardust-of-63629980-...md`: binding Architecture, Data flow item 4, WP row KG.2b. Depends on KG.1 (`GraphBatchFormat.cs`, committed), KG.2a (`GraphStore`, `AsyncReadWriteLease`, committed) and on the KG.5a writer layout (`BatchWriter.cs`, uncommitted but stable). KG.1 audit: line length was uncapped, so this WP caps it (1 MiB). KG.4 (GraphHost) will call `CatchUpAsync` per request; not in scope.

## 3. Analog
`src\RvtDevHarness.Graph\GraphStore.cs` (same assembly: net8, explicit usings, `GraphStoreException`-style single refusal type, get-only result classes, no `record`). Async gate idiom: `src\RvtDevHarness.Mcp\BridgeCore.cs:36,200` (`SemaphoreSlim`, `await _gate.WaitAsync(ct).ConfigureAwait(false)`). On-disk layout is dictated by `src\RvtDevHarness.Core\Graph\BatchWriter.cs` (gen-N dirs, manifest.json last via `manifest.json.tmp` + rename, `delta-%08d.ndjson` via `.tmp` + rename, `KeepGenerations = 2` pruning, lone surrogates replaced by U+FFFD, UTF-8 without BOM, strict).

## 4. Files
| path | new/modify | what changes |
|---|---|---|
| src\RvtDevHarness.Graph\GraphLoader.cs | new | `GraphLoader`, `CatchUpResult` |
| src\RvtDevHarness.Graph\BoundedLineReader.cs | new | `BoundedLineReader : TextReader` (1 MiB line cap, strict UTF-8) |
| src\RvtDevHarness.Graph\GraphSnapshot.cs | new | `GraphSnapshot` static read/write, `SnapshotData` |
| tests\RvtDevHarness.Tests.Unit\GraphLoaderTests.cs | new | loader + reader tests |
| tests\RvtDevHarness.Tests.Unit\GraphSnapshotTests.cs | new | snapshot tests |

Nothing else may be touched. NO csproj edit: Graph csproj already links `GraphBatchFormat.cs` and references Protocol; Tests.Unit already has the Graph ProjectReference (line 27) and link-compiles `BatchWriter.cs` (line 110, `internal`, so tests see it). Do NOT touch `GraphStore.cs`, `SpatialGrid.cs`, `GraphStoreTests.cs`, `SpatialGridTests.cs` (KG.2c) or anything under `src\RvtDevHarness.Core\`. Construction sites of new types: tests only (`new GraphLoader(root, store, snap)`, `new BoundedLineReader(stream, ...)`). The loader root and snapshot path are REQUIRED constructor arguments; every test passes a per-test temp dir.

## 5. Prescribed changes
All types namespace `RvtDevHarness.Graph`; usings explicit; record types and `GraphFormatException`/`GraphBatchFormat`/`GraphBatchReader`/`GraphManifest` come from `RvtDevHarness.Core.Graph`.

### 5.1 BoundedLineReader.cs
`public sealed class BoundedLineReader : TextReader`
- `public const int DefaultMaxLineBytes = 1048576;`
- `public BoundedLineReader(Stream stream, int maxLineBytes = DefaultMaxLineBytes, bool leaveOpen = false)` (null stream -> `ArgumentNullException`; `maxLineBytes < 1` -> `ArgumentOutOfRangeException`).
- `public override string? ReadLine()`; also override `Peek()` => -1 is NOT acceptable semantics, so override `Read()`/`Peek()` to `throw new NotSupportedException()` (only `ReadLine` is used by `GraphBatchReader`). Override `Dispose(bool)` to dispose the stream unless `leaveOpen`.
Rules for `ReadLine`:
1. Read the stream in 64 KiB chunks into an internal buffer; accumulate a line's bytes in a growable `byte[]` that is NEVER larger than `maxLineBytes`. A line is the bytes before `\n`; a trailing `\r` is stripped. The terminator is not counted against the cap.
2. When the accumulated bytes reach `maxLineBytes` without a `\n` having been seen, throw `new GraphFormatException("line exceeds " + maxLineBytes + " bytes", lineNumber)` IMMEDIATELY, without reading more and without allocating the line. (Total bytes pulled from the stream before the throw is therefore at most `maxLineBytes` + one 64 KiB chunk.) The reader is unusable afterwards.
3. Decode with `new UTF8Encoding(false, true)` (strict, same as `BatchWriter.Utf8`, which is `internal` to Core: construct your own). A `DecoderFallbackException` becomes `GraphFormatException("invalid UTF-8", lineNumber)`. No BOM handling (the writer emits none; a BOM char fails JSON parse downstream).
4. `lineNumber` = 1-based physical line (blank lines count), as `GraphBatchReader` does. EOF with a non-empty unterminated tail returns that tail as a line; EOF with nothing returns `null`.
Usage: every batch data/manifest/delta file is read as `new BoundedLineReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))` passed to `GraphBatchReader.ReadNodes/ReadEdges/ReadDeltas`. No `File.ReadAll*` / `ReadToEnd` on batch files anywhere in this WP.

### 5.2 GraphSnapshot.cs
```
public sealed class SnapshotData { ctor(long generation, long lastDeltaSeq, string createdUtc,
    IReadOnlyList<GraphNode> nodes, IReadOnlyList<GraphEdge> edges); get-only same names }
public static class GraphSnapshot {
  public const int FormatVersion = 1;
  public const long MaxNodes = 50_000_000;  public const long MaxEdges = 200_000_000;
  public const int MaxStringBytes = 1048576;
  public static void Write(string path, long generation, long lastDeltaSeq, string createdUtc,
        IReadOnlyList<GraphNode> nodes, IReadOnlyList<GraphEdge> edges);          // throws on IO / bad data
  public static SnapshotData? TryRead(string path, long expectedGeneration, string expectedCreatedUtc,
        out string? reason, CancellationToken ct = default);                       // NEVER throws for bad data
}
```
Layout (BinaryWriter/BinaryReader, little-endian, no compression): magic 4 ASCII bytes `RVGS`; `int32` FormatVersion; `int64` generation; `int64` lastDeltaSeq; string createdUtc; `int64` nodeCount; `int64` edgeCount; then nodes; then edges; then end marker string `"END"`. Strings are NOT `BinaryWriter.Write(string)`: use own helpers = `int32` byte length + strict-UTF-8 bytes (`UTF8Encoding(false, true)`); `Write` refuses a string over `MaxStringBytes` with `GraphFormatException`. Node = key, kind, document, uid, name (strings); category and ifcClass as `bool present` + string; bbox as `bool present` + 6 doubles; transform as `bool present` + 16 doubles; props as `int32 n` (0..`GraphLimits.MaxProps`) then per entry: name string, `byte tag` (0 string, 1 long, 2 double, 3 bool) + value; null-valued props are skipped on write, `int`->long and `float`->double (as the NDJSON encoder does); any other prop type -> `GraphFormatException`. Edge = kind, from, to.
Write: write to `path + ".tmp"` (`FileMode.Create`), flush, close, then `File.Move(tmp, path, true)` (overwrite overload; net8 only); on any exception delete the tmp (swallow IO errors) and rethrow.
`TryRead` rules (every failure returns `null` with `reason` set; the function catches every exception except `OperationCanceledException`, including `EndOfStreamException`, `IOException`, `UnauthorizedAccessException`, `GraphFormatException`, `DecoderFallbackException`, `ArgumentException`, `OverflowException`, `OutOfMemoryException` is avoided by the guards below, not caught):
1. Missing file -> null ("missing"). Magic or version mismatch -> null.
2. `generation != expectedGeneration` or `createdUtc != expectedCreatedUtc` (ordinal) -> null.
3. COUNT GUARDS before any allocation: `nodeCount` in `0..MaxNodes`, `edgeCount` in `0..MaxEdges`, and `nodeCount * 24 + edgeCount * 12 <= bytes remaining in the file` (24 / 12 are the minimum encoded sizes: five 4-byte string lengths + flags / three 4-byte string lengths; recompute the true minimum from the layout and use it). Never `new List<T>(count)` with an unvalidated count; grow normally. A string length < 0, > `MaxStringBytes`, or > bytes remaining -> null BEFORE allocating the buffer. Props count outside `0..MaxProps` -> null.
4. Each node is validated like the NDJSON decoder: kind `GraphNodeKinds.IsValid`, `Key == Document + "|" + Uid`, document has no `|`, bbox built through `new GraphBbox(...)` (finite check), transform only on `link-instance` and finite, edge kind `GraphEdgeKinds.IsValid`. Duplicate keys / dangling edges are NOT checked here (the store's `BulkLoad` refuses them).
5. After the edges the end marker must be present and the stream must be exhausted; otherwise null. `ct.ThrowIfCancellationRequested()` every 1024 records.

### 5.3 GraphLoader.cs
```
public sealed class CatchUpResult { ctor(long generation, int appliedDeltas, bool loadedFullGeneration,
    bool loadedFromSnapshot, string? error, IReadOnlyList<string> staleDocuments); get-only same names }
public sealed class GraphLoader {
  public GraphLoader(string batchRoot, GraphStore store, string? snapshotPath);
  public static string RootForPid(int pid);
  public string BatchRoot { get; }  public string? SnapshotPath { get; }
  public long LoadedGeneration { get; }      // -1 until a full load succeeded
  public long LastAppliedSeq { get; }        // 0 right after a full load
  public string? LastSnapshotError { get; }  // last swallowed snapshot write failure
  public Action<long>? BeforeDataRead { get; set; }   // TEST SEAM, see rule 6
  public Task<CatchUpResult> CatchUpAsync(CancellationToken ct = default);
}
```
Constructor: `batchRoot` empty or not `Path.IsPathRooted` -> `ArgumentException`; `store` null -> `ArgumentNullException`; `snapshotPath` non-null must be rooted. No I/O in the ctor. `RootForPid(pid)`: `pid <= 0` -> `ArgumentOutOfRangeException`; else `Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RvtDevHarness", "graph", pid.ToString(CultureInfo.InvariantCulture))` (mirror of `BatchWriter.ForProcess`, `BatchWriter.cs:52-57`). It creates nothing. `GetFolderPath` appears NOWHERE else in the Graph project. Production snapshot path = `Path.Combine(root, "snapshot.bin")` (the caller, KG.4, builds it; no default here).

State (touched only inside `_serial`): `_loadedGen = -1`, `_loadedCreated`, `_lastSeq`, `_refusedGen = -1`, `_refusedCreated`, `_refusedError`, `_lastStale` (empty list).

`CatchUpAsync` rules:
1. `await _serial.WaitAsync(ct).ConfigureAwait(false)` (`SemaphoreSlim(1,1)`), `try { ... } finally { _serial.Release(); }`. A second concurrent caller awaits, then runs the whole routine again and normally finds nothing to do (no second full load).
2. PROBE (no lease). Inside `Task.Run` (keeps blocking file IO off the caller's thread and lets a test hook block): if `BatchRoot` does not exist -> result "nothing" (Error null, Generation = `_loadedGen`). Else enumerate `Directory.GetDirectories(root)`; accept a name only when `GraphBatchFormat.TryParseGenerationDirName` succeeds (canonical digits, case-sensitive `gen-`) and the directory is not a reparse point (`(File.GetAttributes(dir) & FileAttributes.ReparsePoint) == 0`). Candidates = those that CONTAIN `manifest.json` (a dir with no manifest, and any `*.tmp`, is ignored silently). Newest = highest number. None -> "nothing". Read the manifest through `BoundedLineReader(stream, 16 MiB)` (first non-blank line) and `GraphBatchFormat.DecodeManifest`; a `GraphFormatException` (torn / invalid / wrong version) or `manifest.Generation != dirNumber` -> result with `Error = "manifest invalid: ..."`, store untouched, NO fallback to an older generation.
3. DECIDE. Identity = (generation, createdUtc). If newest identity equals `(_refusedGen, _refusedCreated)` return `Error = _refusedError` with no reads. If it equals `(_loadedGen, _loadedCreated)`: work exists only when `File.Exists(<dir>\delta-<_lastSeq+1>.ndjson)` (seq <= 99999999); if not, return "nothing" WITHOUT taking any lease. Otherwise (identity differs, including older/other number) a full load is needed.
4. PHASE A, no lease: build everything in memory. Full load: (a) if `SnapshotPath != null`, `GraphSnapshot.TryRead(SnapshotPath, gen, manifest.CreatedUtc, out _, ct)` and accept it only when `Nodes.Count == sum(manifest.NodeCounts)` and `Edges.Count == sum(manifest.EdgeCounts)`; then `lastSeq = snap.LastDeltaSeq`, `fromSnapshot = true`. (b) else read NDJSON: for every `NodeCounts` entry with count > 0 read `nodes.<kind>.ndjson` via `GraphBatchFormat.NodeFileName(kind)` with `GraphBatchReader.ReadNodes`; every node's `Kind` must equal the file's kind; for every `EdgeCounts` entry (key is already a validated edge file name) read it with `ReadEdges(reader, expectedEdgeKind)` using `TryParseEdgeFileName`. Stop and refuse as soon as a file yields MORE records than its manifest count, and after reading refuse when it yields fewer: `Error = "count mismatch: <file> manifest N, found M"`. Refuse when summed counts exceed `MaxNodes`/`MaxEdges`. Counts of 0 need no file. Only files named by the manifest are opened (never directory listings of data files). Any `GraphFormatException` -> `Error = "<file>: <message>"`. Then read deltas: seq = (`lastSeq`+1, +2, ...) while `delta-<seq>.ndjson` exists (seq <= 99999999) via `ReadDeltas` into `List<(long seq, List<GraphDeltaRecord>)>`; the first missing seq ends the list (gap or end, never skipped); a delta file that fails to decode ends the list and sets `pendingError` (earlier deltas are still applied).
5. REFUSALS from A (count mismatch, format error, over-cap line, over-cap counts, invalid UTF-8) leave the store untouched, set `Error`, and remember `(_refusedGen, _refusedCreated, _refusedError)` so the next call returns the same error without rereading, until a newer identity appears. A snapshot-based attempt that is refused for any reason silently falls back to NDJSON in the same call (rule 7).
6. PRUNE RACE. `BeforeDataRead?.Invoke(generation)` is called once per full-load attempt, after the manifest decoded and before any data file is opened (it is the test seam; production leaves it null). If Phase A throws `DirectoryNotFoundException` or `FileNotFoundException` (the writer pruned the generation, `BatchWriter.Prune`), redo PROBE + A ONCE ("retry with the newest generation"); if it throws again, or the second probe finds no generation, `Error = "generation pruned while loading"`, store untouched, NOT remembered as refused. Any other `IOException` -> `Error = "io: ..."`, not remembered, retried next call. `OperationCanceledException` propagates.
7. PHASE B, under the lease: `using (await _store.Lease.AcquireWriteAsync(ct).ConfigureAwait(false))` ONLY when Phase A produced work. Full load: `_store.BulkLoad(nodes, edges, ct)`; a `GraphStoreException` (duplicate-key, dangling-edge, invalid-node, ...) -> if the data came from the snapshot, release the lease and redo Phase A with the snapshot disabled (once); else `Error = "load refused: <code>: <message>"` and remember as refused (store unchanged per KG.2a). On success set `_loadedGen`, `_loadedCreated`, `_lastSeq`, clear refusal. Then for each delta in order: `_store.ApplyDelta(records, ct)`; success -> `_lastSeq = seq`, `applied++`; `GraphStoreException` -> `Error = "delta <seq> refused: <code>: <message>"`, STOP (no advance, nothing later applied, not remembered: it is retried and reported on every call until a new generation arrives). After the loop, if no store error and `pendingError != null`, `Error = pendingError`. Before releasing the lease set `_lastStale = _store.StaleDocuments()` (the write lease satisfies the store's read check).
8. SNAPSHOT WRITE: after a successful full load that came from NDJSON, and `SnapshotPath != null`, call `GraphSnapshot.Write(SnapshotPath, gen, 0, manifest.CreatedUtc, nodes, edges)` from the Phase A lists (outside the lease; deltas are applied again from files at next start). Any exception is swallowed into `LastSnapshotError`; a snapshot failure never changes the result's `Error`. Not written when the load came from the snapshot.
9. Result: `Generation` = `_loadedGen` (batch generation, -1 if none), `AppliedDeltas` = applied this call, `LoadedFullGeneration`, `LoadedFromSnapshot`, `Error`, `StaleDocuments` = `_lastStale` (refreshed only when the call changed the store; an idle call returns the cached list so no lease is needed).
10. LEASE DISCIPLINE: the write lease is taken ONLY in rule 7, for BulkLoad/ApplyDelta/StaleDocuments, never around file IO of Phase A, never when there is nothing to do. `AcquireWriteAsync` waits for held read leases; that is by design (work exists).

## 6. Tests
Namespace `RvtDevHarness.Tests.Unit`, `[TestFixture]`, `Assert.That`. Fixture: per-test temp dir `Path.Combine(Path.GetTempPath(), "rvtgraph-" + Guid.NewGuid())` created in `[SetUp]`, deleted in `[TearDown]` (swallow IO). Helper builds generations with the real `BatchWriter`: `new BatchWriter(root)`, `BeginGeneration()`, `WriteNode(node, -1)`, `WriteEdge(edge, fromKind, toKind)`, `Complete(docs, new DateTime(2026,1,1,0,0,s,DateTimeKind.Utc))`, `WriteDelta(list)`. Graph: document `d1|$document` (kind `document`, uid `$document`), level, 3 elements, connectors, edges `in-model`/`on-level`/`has-connector`. `WithRead(store, ...)` takes a read lease around reads. Snapshot path = `<temp>\snapshot.bin`.
RED PROOF: write both test files FIRST (before the three source files exist) and run the Tests.Unit build; it must fail with CS0246 on `GraphLoader`/`BoundedLineReader`/`GraphSnapshot`. Paste it in the report.

### GraphLoaderTests.cs
1. `FullLoad_CountsMatchManifest`: `CatchUpAsync` -> `LoadedFullGeneration`, `Error == null`, `Generation == 1`; `CountsByKind` per kind equals the fixture; `GetByKey` returns a known node.
2. `NoRoot_NothingToDo`: root dir absent -> `Error == null`, `Generation == -1`, store `Generation == 0`.
3. `TornManifest_Ignored_StoreUntouched`: good gen-1 loaded; add gen-2 then overwrite its `manifest.json` with the first half of its text -> `Error` starts `manifest invalid`; store `Generation` unchanged, still gen-1 data; no fallback.
4. `GenWithoutManifest_SkippedForOlder`: gen-1 complete, `BeginGeneration()` on a second `BatchWriter` left open (no manifest) -> loads gen-1, `Error == null`. A stray `manifest.json.tmp` and `delta-00000001.ndjson.tmp` and `gen-007`, `GEN-9`, `gen-x` dirs are ignored.
5. `CountMismatch_Refused_Remembered`: edit the manifest (decode, +1 an element count, `EncodeManifest`, rewrite) -> `Error` contains `count mismatch`, store untouched; also drop a line from a node file variant. Second call returns the same error and `BeforeDataRead` ran once (not reread). A newer valid generation then loads (red: loader trusting the manifest or retrying forever).
6. `Deltas_ApplyInOrder`: 3 deltas (upsert, replace-out-edges, delete) -> `AppliedDeltas == 3`, `LastAppliedSeq == 3`, effects visible; an idle second call -> `AppliedDeltas == 0`.
7. `Delta_Gap_StopsThenContinues`: deltas 1-3, move delta 2 out of the dir -> first call applies only 1 (`LastAppliedSeq == 1`, node of delta 3 absent), `Error == null`; move it back -> next call applies 2 and 3 (red: a loader that skips the gap).
8. `Delta_Refused_DoesNotAdvance`: delta 1 valid, delta 2 `replace-out-edges` from `"d1|nope"`, delta 3 valid -> `AppliedDeltas == 1`, `Error` contains `delta 2 refused` and `unknown-key`, `LastAppliedSeq == 1`, delta 3's node absent; a repeat call reports the same error.
9. `Delta_Undecodable_StopsAtIt`: delta 2 is a garbage line -> delta 1 applied, `Error` set, delta 3 not applied.
10. `NewGeneration_ResetsSeq`: gen-1 + 2 deltas applied; write gen-2 (different nodes) + one delta -> `LoadedFullGeneration`, `Generation == 2`, old-only node absent, `LastAppliedSeq == 1` after the delta, gen-1's deltas not replayed.
11. `ReplaceDocument_ExposesStale`: delta `ReplaceDocument("d1")` -> `StaleDocuments` contains `d1` and `store.IsDocumentStale("d1")` is true under a read lease; an idle call still returns it.
12. `PrunedMidRead_RetriesOnce`: gens 1 and 2 complete; hook deletes gen-2's dir the first time (after completing a gen-3 so gen-3 exists) -> final result `Error == null`, `Generation == 3`, gen-3 content. Variant: hook always deletes the chosen dir and no other gen remains -> `Error` contains `pruned`, store untouched.
13. `OverLongLine_Refused_NoOom`: replace a node file with one 2 MiB line -> `Error` mentions the line cap, store untouched. PLUS reader-level: a custom infinite `Stream` of `'x'` (no newline, counts bytes served) -> `BoundedLineReader.ReadLine()` throws `GraphFormatException` with `bytesServed <= 1 MiB + 64 KiB + 4096` (red: an unbounded `ReadLine` never returns / allocates without limit).
14. `BoundedLineReader_Behaviour`: `\n` and `\r\n` endings, blank lines counted in `LineNumber`, a line of exactly the cap accepted, cap+1 refused, invalid UTF-8 byte (`0xFF`) -> `GraphFormatException`, unterminated last line returned.
15. `Snapshot_WrittenAfterFullLoad_AndUsed`: after load, `snapshot.bin` exists and no `snapshot.bin.tmp`; delete every `nodes.*.ndjson` and `edges.*.ndjson`; a second loader on a fresh `GraphStore` loads with `LoadedFromSnapshot == true`, same counts (proves the snapshot, not NDJSON, was read).
16. `Snapshot_GenerationMismatch_Ignored`: snapshot from gen-1, then gen-2 completed -> new loader loads gen-2 from NDJSON (`LoadedFromSnapshot == false`), snapshot rewritten for gen 2.
17. `Snapshot_CreatedUtcMismatch_Ignored`: same generation number, `CreatedUtc` differs (rewrite the manifest with another time) -> NDJSON used.
18. `Snapshot_Corrupt_FallsBack`: snapshot file = random bytes / truncated / empty -> load succeeds from NDJSON, `Error == null`, `LoadedFromSnapshot == false`.
19. `Snapshot_LastSeqHonoured`: hand-write a snapshot (`GraphSnapshot.Write`) with `lastDeltaSeq = 1` whose node X is named `"snap"`, delta 1 upserts X named `"delta"`, delta 2 upserts Y -> after catch-up X is `"snap"` and Y exists (seq 1 skipped, 2 applied).
20. `SnapshotWriteFailure_NotFatal`: `snapshotPath` is an existing directory -> load succeeds, `Error == null`, `LastSnapshotError != null`.
21. `ConcurrentCatchUp_LoadsOnce`: `BeforeDataRead` blocks on a `ManualResetEventSlim` (wait <= 5 s); start two `CatchUpAsync` calls, `await Task.Delay(100)`, release -> exactly one result has `LoadedFullGeneration`, `store.Generation == 1` (red: no serialisation gives 2 BulkLoads).
22. `NothingToDo_TakesNoLease`: after a full load hold `await store.Lease.AcquireReadAsync()`; `CatchUpAsync().WaitAsync(TimeSpan.FromSeconds(2))` completes with `AppliedDeltas == 0` (also with the root absent) (red: an always-write-lease loader blocks). Counter-case: write a new delta while the read lease is held -> the call is NOT complete after 200 ms and completes after the read lease is disposed.
23. `Cancelled_Throws`: a pre-cancelled token -> `OperationCanceledException`; a following normal call still works (semaphore released).
24. `Ctor_Guards_And_RootForPid`: empty/relative root and null store throw; `RootForPid(0)` throws `ArgumentOutOfRangeException`; `RootForPid(4242)` ends with `RvtDevHarness\graph\4242` and the directory it names is NOT created by the call.

### GraphSnapshotTests.cs
1. `RoundTrip_AllFields`: nodes covering bbox, link-instance transform (16 doubles), category/ifcClass null and set, props of string/long/double/bool, edges; `Write` then `TryRead` -> deep-equal on every field, `LastDeltaSeq` and counts preserved, no `.tmp` left.
2. `Write_Twice_Overwrites`: second `Write` replaces the file (overwrite rename).
3. `GenerationMismatch_Null` and `CreatedUtcMismatch_Null` (reason set).
4. `WrongVersion_Null`: patch the version int; `WrongMagic_Null`.
5. `Truncated_Null`: lengths 0, 1, 7, half, `size-1`, and a file with extra trailing bytes -> null, never throws.
6. `RandomBytes_Null`: 20 buffers from `new Random(1234)`, sizes 0..4096 -> null.
7. `HugeCounts_Null_NoAllocation`: valid header then nodeCount `long.MaxValue`, nodeCount 40_000_000 with a 100-byte file, edgeCount negative -> null, and `GC.GetAllocatedBytesForCurrentThread()` delta < 10 MB (red: `new List<T>(count)`).
8. `HugeStringLength_Null`: a string length of `int.MaxValue` and of -1 in a key -> null, no allocation of that size.
9. `InvalidNode_Null`: bad kind, key != document|uid, NaN bbox patched in -> null.
10. `MissingFile_Null` (reason `missing`).

## 7. Verification
Run from `C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness` in pwsh.
1. Red proof: `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\tests\RvtDevHarness.Tests.Unit\RvtDevHarness.Tests.Unit.csproj` before the sources exist -> CS0246.
2. Record the real-ledger state BEFORE any test run: `$p = Join-Path $env:LOCALAPPDATA 'RvtDevHarness\graph'; $before = if (Test-Path $p) { @(Get-ChildItem $p -Recurse -Force).Count } else { -1 }; "before=$before"`.
3. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Graph\RvtDevHarness.Graph.csproj -c Debug` -> 0 errors, 0 warnings from the new files.
4. `pwsh -File C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\build-matrix.ps1` -> green.
5. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Mcp\RvtDevHarness.Mcp.csproj -c Debug` -> 0 errors.
6. `pwsh -File C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\run-unit-tests.ps1` -> `Failed: 0`; state passed = previous count + 24 loader + 10 snapshot tests (TestCase expansions add more; state the real numbers).
7. After the run: `$after = if (Test-Path $p) { @(Get-ChildItem $p -Recurse -Force).Count } else { -1 }; "after=$after"` -> `after` equals `before` (the suite created nothing under `$env:LOCALAPPDATA\RvtDevHarness\graph`).
8. `Grep` checks: `GetFolderPath` occurs only in `src\RvtDevHarness.Graph\GraphLoader.cs`; no `ReadAllText|ReadAllLines|ReadToEnd` in the three new sources; no `PackageReference` in the Graph csproj; no `Autodesk`.
9. `C:\Users\mattycakes\.local\bin\graphify.exe update .`. Live Revit: nothing to verify.

## 8. Boundaries
- Do not change: any `src\RvtDevHarness.Core\**` file, `GraphStore.cs`, `SpatialGrid.cs`, `AsyncReadWriteLease.cs`, `GraphStoreTests.cs`, `SpatialGridTests.cs`, any csproj, the sln, Mcp, shim, Protocol. `ProtocolConstants.ContractVersion` unchanged. No `PackageReference`, no Revit reference, no dialogs. Do not add `InternalsVisibleTo`; the test seam is the public `BeforeDataRead`.
- CLAUDE.md rails in scope (do not weaken): the shim stays zero-dependency (untouched); "Put new request handling and features in Core, not the shim" (this is a host-side library, never hot-loaded into Revit); "Loopback only", session token, gate, guard, preview and Python rails are untouched (no protocol path, no transport here). `GraphLoader` is the only holder of the write lease path; KG.3/KG.4 pass only `IGraphReader` to the schema layer.
- Threat model. Entry points are the files under the batch root, the snapshot file, the root/snapshot constructor arguments, and concurrent callers. Variants and rules: generation directory names -> only canonical `gen-<digits>` accepted by `TryParseGenerationDirName` (ordinal: `GEN-1`, `gen-007`, `gen-x` ignored); reparse-point dirs skipped (rule 2); data file names are derived only from validated manifest keys via `NodeFileName`/`TryParseEdgeFileName`, never from directory listings, so `..`, separators and absolute paths in a manifest are impossible (a bad key fails `DecodeManifest`); delta files only via `TryParseDeltaFileName`; `.tmp` files never read; torn/invalid/wrong-version manifest -> untouched + Error (rule 2); manifest counts that lie -> count mismatch (rule 4); oversized line or manifest -> `GraphFormatException`, bounded memory (5.1); invalid UTF-8 -> refused; huge or negative counts / lengths in a snapshot -> null before allocation (5.2 rule 3); snapshot for another generation/createdUtc or corrupt -> ignored (never fatal); duplicate keys / dangling edges in data -> the store refuses, loader reports; prune race -> one retry (rule 6); gap, refused delta, undecodable delta -> stop without skipping (rules 4, 7); two concurrent callers -> `_serial`; cancellation -> propagates and releases `_serial`; root absent -> not an error; read leases held by queries -> idle catch-up never waits (rule 10). Callers: KG.4 `GraphHost` only; tests pass per-test temp roots and never `RootForPid` for I/O.
- Siblings running concurrently on one tree: KG.2c edits `GraphStore.cs`, `SpatialGrid.cs`, `GraphStoreTests.cs`, `SpatialGridTests.cs` (adds `GraphStore.MaxCoordinate = 1e7` and `invalid-node` refusals; a loader test fixture must keep bbox coordinates well inside +-1e7 and finite). KG.5b (later) edits `src\RvtDevHarness.Core\Graph\*`. Any diff outside the Files table is a sibling's: report, do not revert. FORBIDDEN: `git stash`, `git reset`, `git checkout --`, `git restore`, `git clean`, `git commit`, `git add`. On MSB3027/MSB3021 retry once then report. Do the work yourself; spawn no agents. Untracked `tests\RvtDevHarness.Tests.Unit\TestResults\` is not yours.

## 9. Done
1. The five files exist with every signature of section 5; the csproj files and sln are byte-unchanged.
2. All section 6 tests exist and pass; the report includes the CS0246 red output.
3. Verification commands 3-6 green; unit `Failed: 0` with before/after counts stated; `before == after` for the real-ledger directory.
4. Grep checks of 7.8 hold: `GetFolderPath` once (GraphLoader.cs), no whole-file readers, no PackageReference.
5. `git status` scoped to the Files-table paths shows exactly those five as new; no other path in `src\RvtDevHarness.Graph`, `src\RvtDevHarness.Core` or the csprojs is changed by this WP.

## 10. Research gaps
UNVERIFIED (BCL, standard net8, none used in the repo; the compile settles them, no researcher needed unless the build disagrees): `File.Move(string, string, bool overwrite)`; `BinaryWriter`/`BinaryReader` primitive members (`Write(int/long/double/bool/byte)`, `ReadInt32` etc., `EndOfStreamException` on truncation); `File.GetAttributes` + `FileAttributes.ReparsePoint`; `GC.GetAllocatedBytesForCurrentThread()`; `TextReader.ReadLine()` override semantics. Everything else is used in the repo or in the KG.1/KG.2a sources read above.
