# WP-KG.5 - Revit-free Core side of graph extraction (journal, batch writer, cursor, pump, core.graph.* ops)

Split into THREE sequential parts (same Tests.Unit csproj and TestFakes.cs, so never concurrent): **KG.5a** (journal + writer), **KG.5b** (source contracts + cursor + pump), **KG.5c** (ops + router + Stop). Each part is <=6 files, builds and tests green on its own, and gets its own audit. 5b needs 5a; 5c needs 5a+5b. (The orchestrator's two-part proposal had 9 files in part 2.)

## 1. Objective
Add the Revit-free Core pieces that turn `IGraphSource` output into `gen-<n>` NDJSON batches and `delta-<seq>` files, and expose them as `core.graph.build|status|cancel`, without any Protocol, shim or PackageReference change.

## 2. Plan items covered
Plan `iterative-dreaming-stardust-of-63629980-...md`, WP row KG.5, Architecture "Data flow" items 1, 2, 3, 5. Consumes WP-KG.1 section 5.1 (`GraphBatchFormat`, `GraphManifest`, `GraphDeltaRecord`, `GraphNode`, `GraphEdge`, `GraphDocumentInfo`, `GraphKeys`, `GraphNodeKinds`, namespace `RvtDevHarness.Core.Graph`). KG.6 later implements `IGraphSource` with Revit calls and wires the sink; KG.2b reads what this WP writes.

## 3. Analog
`src\RvtDevHarness.Core\PreviewHandler.cs` + `RunHandler.cs` (Core handler that calls `kernel.Dispatch` with a `Func<object, PipeResponse>` and never casts the app object) and `tests\RvtDevHarness.Tests.Unit\CoreRouterTests.cs` (+ `TestFakes.cs` `FakeHarnessKernel`, :145). Reason: same layer, same Revit-free link-compile pattern (Tests.Unit csproj :73-102), same `CoreResultResponse` shaping as `StatusOp` (`CoreRouter.cs:55-58`).

## 4. Files
| part | path | new/modify | change |
|---|---|---|---|
| 5a | src\RvtDevHarness.Core\Graph\DeltaJournal.cs | new | pending set, coalescing, id->uid map, bound |
| 5a | src\RvtDevHarness.Core\Graph\BatchWriter.cs | new | `IGraphBatchSink`, `BatchWriter`, `GenerationWriter` |
| 5a | tests\RvtDevHarness.Tests.Unit\RvtDevHarness.Tests.Unit.csproj | modify | 2 `<Compile>` links (below) |
| 5a | tests\RvtDevHarness.Tests.Unit\DeltaJournalTests.cs | new | tests |
| 5a | tests\RvtDevHarness.Tests.Unit\BatchWriterTests.cs | new | tests |
| 5b | src\RvtDevHarness.Core\Graph\GraphSource.cs | new | `IGraphSource`, `ExtractionPhase`, `ExtractionCursor` |
| 5b | src\RvtDevHarness.Core\Graph\DeltaPump.cs | new | `DeltaPump` |
| 5b | tests\RvtDevHarness.Tests.Unit\RvtDevHarness.Tests.Unit.csproj | modify | 2 links |
| 5b | tests\RvtDevHarness.Tests.Unit\DeltaPumpTests.cs | new | pump + cursor tests (fake `IGraphSource`) |
| 5c | src\RvtDevHarness.Core\Graph\GraphOps.cs | new | `GraphBuildOptions`, `GraphOps`, build loop |
| 5c | src\RvtDevHarness.Core\CoreRouter.cs | modify | required 3rd ctor param, 3 registrations |
| 5c | src\RvtDevHarness.Core\HarnessCore.cs | modify | create `GraphOps` in Start, `Shutdown` in Stop |
| 5c | tests\RvtDevHarness.Tests.Unit\RvtDevHarness.Tests.Unit.csproj | modify | 1 link |
| 5c | tests\RvtDevHarness.Tests.Unit\TestFakes.cs | modify | scriptable `DispatchScript` on `FakeHarnessKernel` |
| 5c | tests\RvtDevHarness.Tests.Unit\GraphOpsTests.cs | new | build loop / status / registration tests |
| 5c | tests\RvtDevHarness.Tests.Unit\CoreRouterTests.cs | modify | :244 ctor call, :246 expected op names |

Csproj lines (insert after the last `Linked\Graph*` entry KG.1 added, else after the `PreviewGeometryPolicy.cs` entry :100-102; do not touch any other line, the KG.2a sibling edits the same file): `<Compile Include="..\..\src\RvtDevHarness.Core\Graph\X.cs"><Link>Linked\X.cs</Link></Compile>` for X = DeltaJournal, BatchWriter (5a); GraphSource, DeltaPump (5b); GraphOps (5c). `RvtDevHarness.Core.csproj` is unchanged (globbing).
Construction sites (grep `new CoreRouter(`): `HarnessCore.cs:64` (production), `CoreRouterTests.cs:244`. `new BatchWriter(`: tests (temp root) and `BatchWriter.ForProcess` only. `HarnessCore` itself keeps its parameterless ctor.

## 5. Prescribed changes
General: namespace `RvtDevHarness.Core.Graph` (CoreRouter/HarnessCore stay `RvtDevHarness.Core`); new types `internal sealed` (tests link-compile them); NO Revit/`Autodesk` text; LangVersion latest, Nullable enable, no `record`/`init`; net48-safe BCL only (no `File.Move(a,b,true)`, no `Path.GetRelativePath`, no `Math.Clamp`, no `string.Contains(char)`, no `ArgumentNullException.ThrowIfNull`). Never overwrite a file: every destination name is fresh, so plain `File.Move(tmp, final)` (throws `IOException` if it exists) is correct on net48 and net8.

### 5A. KG.5a
**BatchWriter.cs**
```
internal interface IGraphBatchSink {
  void WriteNode(GraphNode node, long rawId);                       // rawId -1 when the node has no ElementId (document, connector, link)
  void WriteEdge(GraphEdge edge, string fromKind, string toKind); } // kinds pick the edges.<e>.<f>.<t>.ndjson file
internal sealed class BatchWriter {
  public BatchWriter(string root);                   // REQUIRED, no default; null/empty/not Path.IsPathRooted -> ArgumentException. Does no I/O.
  public static BatchWriter ForProcess(int pid);     // pid<=0 -> ArgumentOutOfRangeException; root = Path.Combine(Environment.GetFolderPath(SpecialFolder.LocalApplicationData),"RvtDevHarness","graph",pid.ToString(CultureInfo.InvariantCulture)). The ONLY place that names a user location.
  public string Root { get; }
  public const int KeepGenerations = 2;
  public GenerationWriter BeginGeneration();         // creates Root + gen-<n>; n = (max numeric gen-* dir name, complete or not) + 1, or 1; at most one open writer (second -> InvalidOperationException)
  public long CurrentGeneration();                   // highest gen dir containing manifest.json, -1 if none
  public long LastDeltaSeq { get; }                  // volatile-read; 0 when no delta in CurrentGeneration
  public long WriteDelta(IReadOnlyList<GraphDeltaRecord> records); // seq = max existing delta-*.ndjson in CurrentGeneration + 1 (first = 1); InvalidOperationException if CurrentGeneration()<0 or records empty; writes delta-<seq>.ndjson.tmp (UTF-8 no BOM, "\n", GraphBatchFormat.EncodeDelta per line) then File.Move to GraphBatchFormat.DeltaFileName(seq); returns seq
}
internal sealed class GenerationWriter : IGraphBatchSink, IDisposable {
  public long Generation { get; }  public long NodesWritten { get; } public long EdgesWritten { get; }  // Interlocked-read
  internal Action<string>? BeforePublish { get; set; }   // test seam: called with the gen dir just before manifest File.Move
  public void WriteNode(GraphNode n, long rawId);        // GraphBatchFormat.EncodeNode -> nodes.<kind>.ndjson (StreamWriter opened lazily, kept open)
  public void WriteEdge(GraphEdge e, string fk, string tk); // EncodeEdge -> GraphBatchFormat.EdgeFileName(e.Kind, fk, tk)
  public void Complete(IReadOnlyList<GraphDocumentInfo> documents, DateTime utcNow); // see rules
  public void Abort();                                    // closes writers, deletes gen dir (swallow IO errors), idempotent
  public void Dispose();                                  // Abort if not completed
}
```
Rules: 1. Writer state under a private lock: after `Complete`/`Abort` every `Write*` throws `InvalidOperationException` (so a timeout-abandoned UI work item cannot write into a finished or deleted generation). 2. Encode failures (`GraphFormatException`) propagate; no silent skips. 3. `Complete`: close/flush all streams; assert every counted file exists (else `IOException`); invoke `BeforePublish`; build `GraphManifest { Generation, CreatedUtc = GraphManifest.FormatCreatedUtc(utcNow), Documents, NodeCounts[kind], EdgeCounts[edge file name] }`; write `manifest.json.tmp` (`EncodeManifest` + "\n"), then `File.Move` to `manifest.json` LAST; then prune. 4. Prune (after publish, errors swallowed into `LastPruneError`): keep the `KeepGenerations` highest-numbered dirs that contain `manifest.json` (this one is the highest); delete every other `gen-*` dir (only names accepted by `GraphBatchFormat.TryParseGenerationDirName`); never delete the dir of an open writer. 5. Any other directory or file under Root is never touched. 6. `Complete` failure leaves no `manifest.json` (a half-written generation is invisible to readers); caller then calls `Abort`.

**DeltaJournal.cs**
```
internal sealed class DeltaJournal {
  public const int MaxPendingPerDocument = 50000;
  public bool Enabled { get; set; }                                   // false => Record* are no-ops (no build has completed yet)
  public void RecordAdded(string documentKey, IEnumerable<long> ids); public void RecordModified(...); public void RecordDeleted(...);
  public void SetUid(string documentKey, long rawId, string uid);     // extraction/reads fill the map
  public bool TryGetUid(string documentKey, long rawId, out string uid);
  public JournalBatch Drain(int maxIds);                              // destructive; up to maxIds ids, documents in ordinal key order
  public void Requeue(JournalBatch batch);                            // failure path: upserts -> RecordModified, deletes -> RecordDeleted, replace flag restored
  public void ForgetIds(string documentKey, IEnumerable<long> ids);   // drop uid-map entries (after a delete was written)
  public void MarkNeedsRebuild(string documentKey);                   // drop that doc's pending ids and flag it
  public IReadOnlyList<string> NeedsRebuild { get; }                  // snapshot copy
  public void ForgetDocument(string documentKey); public void Clear();   // Clear = pending + needsRebuild + uid map
  public int PendingIdCount { get; }                                  // sum of pending ids; a document in collapse state counts 1
}
internal sealed class JournalBatch { public List<JournalDocBatch> Documents; }
internal sealed class JournalDocBatch { public string DocumentKey; public bool ReplaceDocument; public List<long> Upserts; public List<KeyValuePair<long,string?>> Deletes; /* uid from map or null */ }
```
Rules: 1. ONE private `object _sync`; every public member takes it, holds it only for in-memory work, calls nothing outside while held (no I/O, no callbacks). `core.graph.status` calls `PendingIdCount`/`NeedsRebuild` from a transport thread; `Record*`/`Drain` run on the UI thread. 2. Per (document,id) coalescing, state in {none, A, M, D}:

| current \ event | added | modified | deleted |
|---|---|---|---|
| none | A | M | D |
| A | A | A | none (drop) |
| M | M | M | D |
| D | M (undo) | D | D |

3. Bound: when a document's pending count would exceed `MaxPendingPerDocument` (50,000), discard its pending ids, set the document's `ReplaceDocument` state (further `Record*` for it are ignored until drained), count it as 1. `Drain` emits it as `ReplaceDocument=true` with empty lists and clears the state; the uid map for that document is kept. 4. `Drain(maxIds)`: ids ordered ascending within a document; `Deletes` carry the uid from the map or null; A and M go to `Upserts`. 5. null/empty `documentKey` -> `ArgumentException`.

### 5B. KG.5b
**GraphSource.cs**
```
internal interface IGraphSource {
  void Attach(object uiApplication);                  // ADDED vs orchestrator decision 1 (see Research gaps): called first inside every UI work item
  IReadOnlyList<GraphDocumentInfo> Documents();       // host first, then links; UI thread only
  int ExtractChunk(ExtractionCursor cursor, IGraphBatchSink sink, int budgetMs); // UI thread; returns records written; MUST stop near budgetMs, advance cursor (Position / AdvancePhase) and never start a transaction (1.6b N5)
  void ReadElements(string documentKey, IReadOnlyCollection<long> elementIds, IGraphBatchSink sink); // UI thread; writes upserts for ids that still exist (ids passed as long; KG.6 converts, #if R23 for int); a missing id is simply not written
}
internal enum ExtractionPhase { Document, Levels, Spaces, Systems, Types, Elements, Connectors, Links, Done }
internal sealed class ExtractionCursor {
  public ExtractionCursor(IReadOnlyList<GraphDocumentInfo> documents);   // empty list => Done immediately
  public IReadOnlyList<GraphDocumentInfo> Documents { get; }
  public int DocumentIndex { get; }  public ExtractionPhase Phase { get; }  public long Position { get; set; }  // Position is opaque to the cursor
  public bool Done { get; }          public string? CurrentDocumentKey { get; }
  public void AdvancePhase();        // Phase++ and Position=0; after Links: DocumentIndex++, Phase=Document; after the last document: Done
  public string Describe();          // "<docKey>/<phase>/<position>" or "done"
}
```
In-memory only, no serialization. Not thread-safe (one UI chunk at a time; the build loop hands it over via the blocking Dispatch).

**DeltaPump.cs**
```
internal sealed class DeltaPump {
  public const int MaxIdsPerPump = 500; public const int ReadBatch = 100; public const int MaxConsecutiveFailures = 3;
  public DeltaPump(DeltaJournal journal, BatchWriter writer, Func<IGraphSource?> source, Func<bool> isBuildRunning);
  public int Pump(int budgetMs);          // returns delta records written (0 = nothing / skipped). NEVER throws. UI thread, called by KG.6 OnIdle.
  public string? LastError { get; }       // volatile string
}
```
Rules: 1. Return 0 at once when journal not `Enabled`, `PendingIdCount==0`, `isBuildRunning()`, source null, or `writer.CurrentGeneration()<0`. 2. `Stopwatch` from entry; `batch = journal.Drain(MaxIdsPerPump)`. 3. Per document: `ReplaceDocument` -> `GraphDeltaRecord.ReplaceDocument(key)`; deletes -> `DeleteNode(GraphKeys.NodeKey(doc, uid))` (uid null: skipped, counted in nothing); upserts -> `source.ReadElements` in sub-batches of `ReadBatch`, stop starting new sub-batches once elapsed >= budget and `journal.RecordModified` the unread ids. 4. Collector sink: `WriteNode(n,rawId)` -> `UpsertNode(n)` + `journal.SetUid(n.Document, rawId, n.Uid)` when rawId>=0; `WriteEdge` grouped by `edge.From`; after each read, every upserted node also gets `ReplaceOutEdges(node.Key, edges)` (empty list allowed). A requested id not written back whose uid is in the map -> `DeleteNode`, then `journal.ForgetIds`. 5. Record order in the file: replace-document, deletes, upserts, replace-out-edges. 6. Write ONE file via `writer.WriteDelta(records)` when records non-empty; then `journal.ForgetIds` for written deletes. 7. Any exception: `LastError = message`, `journal.Requeue(batch)`, failure counter++; at `MaxConsecutiveFailures` the failing document(s) go to `journal.MarkNeedsRebuild` and the counter resets. Success clears `LastError` and the counter. 8. No transaction, no dialog, no kernel call (the pump runs inside the UI-thread sink callback: it must never call `Dispatch`, 1.14 N3).

### 5C. KG.5c
**GraphOps.cs**
```
internal sealed class GraphBuildOptions { public int ChunkBudgetMs = 150; public int ChunkTimeoutMs = 30000; public int BusyBackoffMs = 250; public int MaxBusyAttempts = 40; public static GraphBuildOptions Default => new GraphBuildOptions(); }
internal sealed class GraphOps {
  public GraphOps(IHarnessKernel kernel, BatchWriter writer, DeltaJournal journal, GraphBuildOptions options);  // all REQUIRED; no I/O
  public static GraphOps ForKernel(IHarnessKernel kernel);   // new GraphOps(kernel, BatchWriter.ForProcess(kernel.ProcessId), new DeltaJournal(), GraphBuildOptions.Default)
  public IGraphSource? Source { get; set; }                  // volatile; null in KG.5 (KG.6 sets it)
  public DeltaJournal Journal { get; }  public DeltaPump Pump { get; }
  internal PipeResponse Build(string op); internal PipeResponse Status(string op); internal PipeResponse Cancel(string op);
  public void Shutdown(int joinMs);                          // see rule 8
}
```
Dispatch contract the loop relies on (read-only evidence, quoted): `KernelServices.cs:82` forwards to `RequestDispatcher.Dispatch` (`RequestDispatcher.cs:67`) which: (a) called on the Revit UI thread -> returns `busy` at once (`:79-83`, doc `:53-56`); (b) `timeoutMs <= 0` -> 120000, ceiling 600000 (`:95`); (c) slot taken -> `ErrorResponse{Code=busy}` "another run is already in flight" (`:98-106`); `ExternalEventRequest.Pending` -> `busy` (`:168-175`); Denied/TimedOut -> `denied` (`:177-184`); (d) Accepted -> BLOCKS on `item.Completion.Task.Wait(timeout)` (`:134`); completed -> the work's response (`:150-154`); (e) timeout -> `item.Abandoned = true`, slot NOT released, `ErrorResponse{Code=timeout}` (`:157-166`): the work item may still run later and the next Dispatch answers `busy` until it does; (f) `KernelServices.Dispatch` converts every exception into `ErrorResponse{exception}` (`:105-117`) and a null `uiWork` into `exception` (`:86-94`). Hence: retry ONLY on `busy`, never on `timeout`.

Rules for the loop (own thread `new Thread(Loop){ IsBackground = true, Name = "rvtharness-graph-build" }`, never the UI thread, never from `Stop`):
1. `Build(op)`: ignores the request body entirely (no path/root/generation parameter exists). Under `_sync`: `Source == null` -> return `ErrorResponse{Code=ErrorCodes.Exception, Message="graph extraction is not available in this core"}` BEFORE any I/O; state==running -> `CoreResultResponse` data `{"state":"already-running","generation":g}`; else `Journal.Clear(); Journal.Enabled=true;` `gen = writer.BeginGeneration()`; state=running; start the thread; return `{"state":"started","generation":gen.Generation}` immediately. A `BeginGeneration` exception -> `ErrorResponse{exception}` and state stays unchanged.
2. Loop first step: one Dispatch whose work does `source.Attach(app); docs = source.Documents(); cursor = new ExtractionCursor(docs)`. Then per chunk: check cancel/`_stopped` flags; `kernel.Dispatch("core.graph.build", "graph-build-<gen>-<n>", options.ChunkTimeoutMs, work, null)`. `work = app => { if (ticket.Abandoned || _stopped) return noop result; source.Attach(app); n = source.ExtractChunk(cursor, new UidTrackingSink(gen, Journal), options.ChunkBudgetMs); return CoreResultResponse; }` wrapped in try/catch -> `ErrorResponse{exception}` (never throws into the kernel). `UidTrackingSink` (private) forwards to the `GenerationWriter` and calls `Journal.SetUid(node.Document, rawId, node.Uid)` when rawId>=0.
3. Response handling: `CoreResultResponse` -> progress, reset busy counter; `ErrorResponse.Code == ErrorCodes.Busy` -> wait `BusyBackoffMs` on the cancel event (not `Thread.Sleep`), retry the SAME chunk, up to `MaxBusyAttempts` consecutive, then fail ("kernel busy"); `Code == Timeout` -> `ticket.Abandoned = true`, FAIL at once (no retry: the abandoned item may still run); any other error -> fail with its message.
4. No-progress guard: 3 consecutive chunks returning 0 with the cursor's `(DocumentIndex, Phase, Position)` unchanged -> fail "extraction stalled at <Describe()>".
5. `cursor.Done` -> on the loop thread `gen.Complete(docs, DateTime.UtcNow)`; state=ready; remember documents, final counts.
6. Fail / cancel -> `gen.Abort()`, state = failed (lastError = message) / cancelled; state is set last, under `_sync`; the previous generation stays intact on disk.
7. `Status(op)` (never Dispatch, never blocks on the loop): `{"state":"idle|running|failed|cancelled|ready","generation":<in-progress gen while running, else last completed gen, -1 none>,"documents":[{"key","title","isLink"}],"counts":{"nodes":N,"edges":N},"pendingDeltaIds":Journal.PendingIdCount,"lastDeltaSeq":writer.LastDeltaSeq,"lastError":<string|null; build error, else Pump.LastError>,"needsRebuild":[keys]}` serialized with `JsonCodec.Serialize` into `CoreResultResponse{Op=op,Ok=true,Data=...}` (shape of `CoreRouter.cs:57`). `Cancel(op)`: running -> set the cancel flag, return `{"state":"cancelling"}`; otherwise `{"state":<current>}`.
8. `Shutdown(joinMs)`: set `_stopped` and the cancel flag, `thread.Join(joinMs)` (bounded; a thread still blocked in Dispatch is a background thread and exits on its next flag check), `Journal.Enabled=false`. It never calls `kernel.Dispatch`, never throws.

**CoreRouter.cs**: ctor becomes `internal CoreRouter(IHarnessKernel kernel, CoreStatus status, GraphOps graph)` (`graph` null -> `ArgumentNullException`, like `:43-44`); add to the dictionary at `:45-48`: `["graph.build"] = (op, json) => _graph.Build(op)`, `["graph.status"] = (op, json) => _graph.Status(op)`, `["graph.cancel"] = (op, json) => _graph.Cancel(op)`; update the comment at `:33-37` ("graph.build starts a transport-side loop that calls Dispatch from its own thread; the handler itself never does"). Names satisfy `^[a-z0-9.-]{1,64}$`. No other line changes.
**HarnessCore.cs**: add `private GraphOps? _graph;`; in `Start` before `:64` `_graph = GraphOps.ForKernel(kernel);` and pass it to `new CoreRouter(kernel, _status, _graph)`; in `Stop` (`:80-89`) after `events?.Dispose()`: `var graph = Interlocked.Exchange(ref _graph, null); try { graph?.Shutdown(1000); } catch (Exception) { }`. `NoOpAppEventSink` and `AppEventSink` (:44,:68) are NOT touched (KG.6). `Stop` still never calls Dispatch. Note: the 1000 ms join is the only blocking in `Stop` and only when a build is running.

## 6. Tests
Red first: write each part's test files before the sources; `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\tests\RvtDevHarness.Tests.Unit\RvtDevHarness.Tests.Unit.csproj` must FAIL with CS0246 (`DeltaJournal`, `BatchWriter`, `DeltaPump`, `GraphOps`, ...); paste it. All file tests use a fresh temp root under `Path.GetTempPath()` + Guid, deleted in `[TearDown]`; NO test may call `BatchWriter.ForProcess` except `ForProcess_RootUnderLocalAppData` (asserts the string only, never creates).
**DeltaJournalTests (5a)**: `Coalescing_Table` (TestCase x12 = the table: each event pair gives the asserted drain result; A+deleted drains nothing); `Drain_UidFromMap_NullWhenUnknown`; `Bound_CollapsesToReplaceDocument` (50,001 distinct adds: `PendingIdCount==1`, `Drain` gives `ReplaceDocument` with empty lists; exactly 50,000 does NOT collapse); `Bound_PerDocument` (a second document is unaffected); `Disabled_RecordsNothing`; `Requeue_RestoresBatch`; `MarkNeedsRebuild_DropsPendingAndFlags`; `Concurrent_RecordDrainStatus_NoException` (4 threads x 10,000 records + a reader loop on `PendingIdCount`; final drain equals the expected set). Red: remove the lock -> this test flakes/throws (assert by running it once with the lock line commented in a scratch copy only if cheap; otherwise state in report).
**BatchWriterTests (5a)**: `Ctor_RequiresRootedPath` (null, "", "rel" throw); `ForProcess_RootUnderLocalAppData` (ends with `RvtDevHarness\graph\123`, `pid 0` throws); `Generation_IsMaxPlusOne` (existing `gen-3` incl. one without manifest -> next is 4; empty root -> 1); `Files_Utf8NoBom_LfOnly` (first byte is `{`, no `\r`, ends `\n`); `Manifest_Last_AllFilesExistBeforePublish` (`BeforePublish` hook asserts every counted node/edge file exists AND `manifest.json` does not; afterwards it exists and `DecodeManifest` equals counts); `NoManifest_WhenAborted_OrOnFailure` (hook throws -> no `manifest.json`, dir invisible to `CurrentGeneration`); `Prune_KeepsTwo` (complete 4 generations -> only gen-3, gen-4 remain; an unrelated dir/file in Root survives); `Prune_NeverDeletesOpenWriter`; `SecondBeginGeneration_Throws`; `WriteAfterComplete_Throws`; `Delta_SeqIncrements_AtomicName` (1,2,3; no `.tmp` left; file decodes with `ReadDeltas`; empty records throws; no generation throws); `Counts_InManifest`. Red: `Manifest_Last...` fails if the manifest is written before the last data file.
**DeltaPumpTests (5b)**: `Cursor_PhaseOrder_AndDone` (8 phases in the listed order per document, then next document, then Done; empty document list Done at once); `Pump_SkipsWhen_Disabled_Empty_BuildRunning_NoSource_NoGeneration` (source call count 0, no file); `Pump_UpsertsAndEdges_OneFile` (fake source writes 2 nodes + 1 edge; one `delta-00000001.ndjson`; order replace-document/deletes/upserts/replace-out-edges); `Pump_DeleteUsesUidMap` (map filled by a prior read; deleted id -> `DeleteNode("doc|uid")`; unknown uid -> nothing written); `Pump_MissingElement_BecomesDelete`; `Pump_Budget_RequeuesUnread` (fake source sleeps 20 ms per batch, budget 10 -> remaining ids still pending); `Pump_Failure_Requeues_ThenNeedsRebuild` (source throws: `LastError` set, `PendingIdCount` unchanged; 3rd failure -> `NeedsRebuild` contains the doc, no throw escapes); `Pump_Replace_WritesReplaceDocumentRecord`.
**GraphOpsTests (5c)** (fake `IGraphSource` writing N nodes per chunk; `GraphBuildOptions{BusyBackoffMs=1}`; `FakeHarnessKernel.DispatchScript = Func<int, PipeResponse?>` added to TestFakes: when set and non-null for call number k (1-based) it is returned without running the work, else the old behaviour): `Build_NoSource_ErrorAndNoDirectory`; `Build_ReturnsStartedImmediately_ThenReady` (state `started`+generation; poll `Status` until `ready`, manifest exists, counts match, `Journal.Enabled`); `Build_Twice_AlreadyRunning` (source blocks on an event); `Dispatch_BusyTwice_ThenOk` (script returns `busy` for calls 2,3; build still `ready`; exactly 2 retries of the same chunk); `Dispatch_BusyForever_Fails` (`MaxBusyAttempts=3` -> `failed`, `lastError` contains "busy", no manifest, previous generation still on disk); `Dispatch_Timeout_FailsWithoutRetry` (script `timeout` once -> `failed`, `DispatchCalls` unchanged afterwards); `Cancel_MidBuild` (cancel after chunk 2 -> `cancelled`, gen dir deleted, source not called again); `Stalled_Fails`; `Shutdown_Joins_AndNeverDispatches` (build blocked in the fake source; `Shutdown(500)` returns, `DispatchCalls` not incremented by Shutdown itself); `HarnessCore_Stop_ShutsDownGraph` (core.Start with Fake kernel, `core.graph.build` returns the no-source error, `core.Stop()` does not throw, second `Stop` does not throw); `Status_Shape` (exact key set and types in idle and ready; `-1` generation when none); `Registered_Names` (`CoreRouter.CoreOpNames` == status, graph.build, graph.status, graph.cancel; each matches `^[a-z0-9.-]{1,64}$`; edit `CoreRouterTests.cs:246` to expect all four); `NoPathParameter` (body `{"path":"C:\\evil","root":"C:\\evil","generation":99}` ignored: nothing created outside the test root, generation unaffected); `CoreRouter_Graph_NoDispatchFromHandler` (`core.graph.status` and `.cancel` leave `kernel.DispatchCalls == 0`). Red: before 5c the router rejects `core.graph.build` as `unknown op`.

## 7. Verification
Run per part from `C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness`:
1. Red proof (build fails, CS0246) with only the test files present.
2. `pwsh -File C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\build-matrix.ps1` -> green (Core compiles R23-R27 including net48).
3. `pwsh -File C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\run-unit-tests.ps1` -> output shows `Failed: 0`; report passed = previous baseline + the new `[Test]`/`[TestCase]` count.
4. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Mcp\RvtDevHarness.Mcp.csproj -c Debug` -> 0 errors.
5. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\tests\RvtDevHarness.Tests.Revit\RvtDevHarness.Tests.Revit.csproj` builds (definition of done).
6. After the tests: `Test-Path "$env:LOCALAPPDATA\RvtDevHarness\graph\4242"` must be False (FakeHarnessKernel pid 4242 proves no test wrote to the real root); report the output.
7. `C:\Users\mattycakes\.local\bin\graphify.exe update .`
Live Revit: nothing (no `IGraphSource` exists yet); live rows belong to KG.6/KG.8.

## 8. Boundaries
- No Protocol change (`ContractVersion` stays 3, no new `Ops`/`ErrorCodes`), no shim change, no new PackageReference, no change to `RvtDevHarness.Core.csproj`, `.sln`, `GraphBatchFormat.cs`, or `src\RvtDevHarness.Graph\*`. CLAUDE.md: "Put new request handling and features in Core, not the shim"; "keep new shim helpers Revit-free"; "No dialogs"; no protocol path opens the gate or lifts the guard; Core is inside the trust boundary and runs unbracketed on transport threads. Sinks and `IGraphSource` implementations never start transactions (1.6b N5); `Dispatch` is never retried in a loop on the UI thread, never called from `Stop`, never from `OnIdle`/the pump (1.14 F1/N3).
- Threat model. Entry points: (1) `core.graph.build|status|cancel` over `POST /core/{name}` from pipe, HTTP, CLI and MCP callers (all arrive through `CoreRouter.Route`): the request body is never read and no op takes a path, root, generation or filename, so no path form (relative, UNC, `..`, drive-letter, case variant) can reach the writer; the root is built only inside `BatchWriter.ForProcess` from `LocalApplicationData` + pid, and `new BatchWriter(root)` is test-only. (2) Unregistered/upper-case names (`core.Graph.build`, `core.graph.`, `core.graph.build `) fall through to `unknown op` (`CoreRouter.cs:93-110`). (3) Repeated build calls: one loop at most (`already-running`). (4) Files readable by any local process: written under the user profile only, never the Revit install dir, and `Complete` publishes `manifest.json` last so a reader never sees a torn generation. (5) A timed-out dispatched work item running late: `ticket.Abandoned`, `_stopped` and the writer's closed state make it a no-op or an exception caught in the work lambda. (6) Disk full / IO error: exception -> `failed`, `Abort`, previous generation untouched. (7) Core reload mid-build: `Stop` -> `Shutdown`.
- Residual for the orchestrator: connector nodes (`ownerKey#id`) are not individually deleted by the pump; KG.2b's `delete-node` should cascade `key#*`.
- Shared tree: FORBIDDEN `git stash`, `git reset`, `git checkout --`, `git restore`, `git clean`, `git switch`, `git commit`, `git add`; on MSB3027/MSB3021 retry once. Do the work yourself, spawn no agents. Siblings: KG.2a (`src\RvtDevHarness.Graph\*`, `RvtDevHarness.sln`, and the Tests.Unit csproj, possibly replacing the GraphBatchFormat.cs link): do not touch those; edit the csproj only by inserting your own lines and re-read it right before editing. Any diff outside the Files table is not yours.

## 9. Done
1. Every signature in section 5 exists as spelled, in the listed files, with no `Autodesk`, `record `, `init;`, `File.Move(` with three arguments, or `Thread.Sleep` in the build loop (grep).
2. The only `Environment.GetFolderPath` in `Core\Graph\` is inside `BatchWriter.ForProcess`; no constructor or factory default resolves to a user location; `new BatchWriter(` appears only in `ForProcess` and tests; `new CoreRouter(` has exactly the two updated sites.
3. All tests of section 6 for the part exist and pass; the red CS0246 output is in the report; step 6 of section 7 prints False.
4. `build-matrix.ps1` green, `run-unit-tests.ps1` `Failed: 0`, Mcp and Tests.Revit builds green.
5. `git status` scoped to the part's Files rows shows only those paths; the csproj diff adds only the stated `<Compile>` blocks; `ProtocolConstants.ContractVersion` still 3.
6. 5c: `core.graph.build|status|cancel` appear in `CoreRouter.CoreOpNames`; `HarnessCore.Stop` contains no `Dispatch` call.

## 10. Research gaps
- No external-API gap (only BCL calls already common in the repo: `File.Move(a,b)`, `StreamWriter`, `Thread.Join`, `ManualResetEventSlim.Wait`, `Stopwatch`).
- DECISION NEEDED (deviation): `IGraphSource` got a 4th member `void Attach(object uiApplication)`; without it KG.6 cannot reach the UIApplication that `Dispatch`'s work item receives (`HarnessContract.cs:228`). Orchestrator may veto and have KG.6 capture it another way.
- DECISION NEEDED: `replace-document` after the 50,000 bound drops the document in the consumer until the next full build (pump writes the record and flags `needsRebuild`). KG.2b must define what it does with the record.
- DECISION NEEDED: `Stop` joins up to 1000 ms (orchestrator asked for a bounded join; the old doc says Stop never blocks). If Stop runs on the UI thread while the loop waits on `Dispatch`, the join simply times out.
