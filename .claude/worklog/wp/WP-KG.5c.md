# WP-KG.5c - GraphOps (core.graph.build|status|cancel) and Core wiring

Refines section 5C of `WP-KG.5.md`; where this file differs, THIS file wins (see "Refinements" at the start of section 5). Needs KG.5a (committed) and KG.5b (`GraphSource.cs`, `DeltaPump.cs`, `FakeGraphSource` in `DeltaPumpTests.cs`; audited). KG.6 follows and consumes `GraphOps.Source`, `GraphOps.Journal`, `GraphOps.Pump`, `GraphOps.IsTrackedDocument`.

## 1. Objective
Add the Revit-free build loop and the three `core.graph.*` ops, wired into `CoreRouter` and `HarnessCore`, with no shim, Protocol or PackageReference change.

## 2. Plan items covered
Plan `iterative-dreaming-stardust-of-63629980-...md`: Architecture "Data flow" items 1-3, WP row KG.5 (`GraphOps` part). Orchestrator decisions 1, 2 and 4 of the KG.5c/KG.6 brief (ContractVersion stays 3; ops, retry, join, status; <=6 files).

## 3. Analog
`src\RvtDevHarness.Core\RunHandler.cs` / `PreviewHandler.cs` (Core handler on a transport thread that goes through `kernel.Dispatch` and shapes a `PipeResponse`), and `tests\RvtDevHarness.Tests.Unit\CoreRouterTests.cs` for the test style. Reason: same layer, same Revit-free link-compile pattern, same `CoreResultResponse` shaping as `StatusOp` (`CoreRouter.cs:55-58`).

## 4. Files
| path | new/modify | change |
|---|---|---|
| src\RvtDevHarness.Core\Graph\GraphOps.cs | new | `IGraphDispatcher`, `KernelGraphDispatcher`, `GraphBuildOptions`, `GraphOps` (build loop, status, cancel, shutdown, build lock) |
| src\RvtDevHarness.Core\CoreRouter.cs | modify | required 3rd ctor param `GraphOps graph`; 3 registrations; comment `:33-37` |
| src\RvtDevHarness.Core\HarnessCore.cs | modify | `_graph` field, `GraphOps.ForKernel` in `Start`, `Shutdown(1000)` in `Stop` |
| tests\RvtDevHarness.Tests.Unit\RvtDevHarness.Tests.Unit.csproj | modify | ONE `<Compile>` link for `Graph\GraphOps.cs` (insert after the `Graph\DeltaPump.cs` entry, line ~117; re-read the file right before editing) |
| tests\RvtDevHarness.Tests.Unit\GraphOpsTests.cs | new | all new tests + `ScriptedDispatcher` |
| tests\RvtDevHarness.Tests.Unit\CoreRouterTests.cs | modify | `:244` ctor call, `:246` expected names (only those lines and the test's name/comment) |

Construction sites (grep `new CoreRouter(` in src and tests, done 2026-12-17): `HarnessCore.cs:64` and `CoreRouterTests.cs:244`, both updated here. `new GraphOps(`: `GraphOps.ForKernel` plus tests only. `new BatchWriter(`: unchanged (`ForProcess` and tests). `new KernelGraphDispatcher(`: `ForKernel` and `CoreRouterTests.cs:244`. NOT touched: `TestFakes.cs` (the dispatch script lives in `ScriptedDispatcher` inside `GraphOpsTests.cs`, which is why this part stays at 6 files), `MessagesTests.cs`, `GraphSource.cs`, `DeltaPump.cs`, `BatchWriter.cs`, `DeltaJournal.cs`, `GraphBatchFormat.cs`.

## 5. Prescribed changes
Namespace `RvtDevHarness.Core.Graph`; types `internal sealed`; no `record`, no `init`, no `Autodesk` text; net48-safe BCL only (no `File.Move(a,b,true)`, no `Math.Clamp`, no `string.Contains(char)`, no `ThrowIfNull`); never `Thread.Sleep` in the loop (wait on the cancel event).

**Refinements of WP-KG.5 section 5C (orchestrator decisions; each deviates from the old text):**
- R1. States are `idle|building|failed|cancelled` (old: `idle|running|failed|cancelled|ready`). A finished build leaves `idle` with `generation >= 0`; there is no `ready`.
- R2. A second build while one runs is a structured ERROR, not data: `ErrorResponse{Code=ErrorCodes.Busy, Message="already-building: generation <n> is still being built"}` (old: `CoreResultResponse` "already-running"). No new `ErrorCodes` member (Protocol untouched).
- R3. The ctor takes a dispatch abstraction and a writer FACTORY, not `IHarnessKernel`/`BatchWriter`: `FakeHarnessKernel` needs no change, and `BatchWriter.ForProcess` (which throws `ArgumentException` when `%LOCALAPPDATA%` resolves empty, because the root is then not rooted) runs lazily inside `Build`, never in `HarnessCore.Start`.
- R4. Fail and cancel also do `Journal.Enabled=false; Journal.Clear()` (a half-built session must not feed deltas into the previous generation with an emptied uid map).
- R5. Status adds `stale` and `elapsedMs`; `Shutdown` additionally detaches the source (`Source?.Detach()`) and nulls it.
- R6. A cross-instance BUILD LOCK file closes the reload race (rule 9). New member `IsTrackedDocument` (rule 10).

```
internal interface IGraphDispatcher {
  PipeResponse Dispatch(string opLabel, string requestId, long timeoutMs, Func<object, PipeResponse> uiWork); }
internal sealed class KernelGraphDispatcher : IGraphDispatcher {
  public KernelGraphDispatcher(IHarnessKernel kernel);      // null -> ArgumentNullException; Dispatch => kernel.Dispatch(opLabel, requestId, timeoutMs, uiWork, null)
}
internal sealed class GraphBuildOptions {
  public int ChunkBudgetMs = 150, ChunkTimeoutMs = 30000, BusyBackoffMs = 250, MaxBusyAttempts = 40;
  public static GraphBuildOptions Default => new GraphBuildOptions(); }
internal sealed class GraphOps {
  public GraphOps(IGraphDispatcher dispatcher, Func<BatchWriter> writerFactory, DeltaJournal journal, GraphBuildOptions options); // all REQUIRED (null -> ArgumentNullException), no I/O, factory NOT called
  public static GraphOps ForKernel(IHarnessKernel kernel);  // new GraphOps(new KernelGraphDispatcher(kernel), () => BatchWriter.ForProcess(kernel.ProcessId), new DeltaJournal(), GraphBuildOptions.Default)
  public IGraphSource? Source { get; set; }                 // volatile; null until KG.6 wires it
  public DeltaJournal Journal { get; }
  public DeltaPump? Pump { get; }                           // volatile; null until the first successful EnsureWriter
  public bool IsBuilding { get; }                           // state == building
  public bool IsTrackedDocument(string documentKey);        // rule 10
  internal PipeResponse Build(string op); internal PipeResponse Status(string op); internal PipeResponse Cancel(string op);
  public void Shutdown(int joinMs);
}
```
The Dispatch contract (quoted from KG.5 section 5C and re-read for this WP): `RequestDispatcher.Dispatch` returns `busy` at once on the UI thread or when the single slot is taken, `denied` on Denied/TimedOut acceptance, BLOCKS until the work completes, and on timeout answers `timeout` while the abandoned item may still run later (`ticket.Abandoned`). `KernelServices.Dispatch` converts exceptions into `ErrorResponse{exception}`. So: retry only on `busy`; never on `timeout` or `denied`.

**GraphOps rules**
1. `Build(op)` ignores the request body (no path/root/generation parameter exists). Under `_sync`, in this order, the first failure returns and changes NO state: (a) `_stopped` -> `ErrorResponse{Exception,"graph ops are stopped"}`; (b) state==building -> R2 error; (c) `Source == null` -> `ErrorResponse{Exception,"graph extraction is not available in this core"}` (before ANY factory call or I/O); (d) `EnsureWriter()` = `_writer ??= _writerFactory()` plus `Pump = new DeltaPump(Journal, writer, () => Source, () => IsBuilding)`; any exception -> `ErrorResponse{Exception,"graph store unavailable: "+ex.Message}` and `_writerError=ex.Message`; (e) build lock (rule 9) refused -> R2 error with message "already-building: another core instance holds the build lock"; (f) `Journal.Clear(); Journal.Enabled=true; gen=writer.BeginGeneration()`; exception -> release lock, `Journal.Enabled=false`, `ErrorResponse{Exception,...}`; (g) record `_startedAt=Stopwatch.StartNew()`, `_buildGeneration=gen.Generation`, state=building, start `new Thread(Loop){IsBackground=true,Name="rvtharness-graph-build"}`; return `CoreResultResponse` data `{"state":"started","generation":g}`.
2. Loop step 0: one dispatch (rule 3) whose work runs `source.Attach(app); var docs = source.Documents(); cursor = new ExtractionCursor(docs); _tracked = key set of docs`. Then per chunk: stop if cancel/`_stopped`; if `cursor.Done` -> rule 6; else dispatch (rule 3) with `work = app => { if (ticket.Abandoned || _stopped) return noop CoreResultResponse; source.Attach(app); var n = source.ExtractChunk(cursor, new UidTrackingSink(gen, Journal), options.ChunkBudgetMs); return CoreResultResponse{Data=n}; }`, label `"core.graph.build"`, request id `"graph-build-<gen>-<n>"`, timeout `options.ChunkTimeoutMs`. The work lambda is wrapped in try/catch -> `ErrorResponse{Exception, ex.Message}` (never throws into the kernel). `UidTrackingSink : IGraphBatchSink` forwards to the `GenerationWriter` and calls `Journal.SetUid(node.Document, rawId, node.Uid)` when `rawId >= 0`.
3. Response handling (one helper used by step 0 and every chunk): `CoreResultResponse` -> ok, reset busy counter; `ErrorResponse.Code == ErrorCodes.Busy` -> `_cancel.Wait(BusyBackoffMs)` (a `ManualResetEventSlim`, not `Thread.Sleep`), retry the SAME dispatch, up to `MaxBusyAttempts` consecutive, then fail "kernel busy after <n> attempts"; `Code == ErrorCodes.Timeout` -> `ticket.Abandoned=true`, fail at once with the message; `Code == ErrorCodes.Denied` -> fail at once; any other error -> fail with its message. Each dispatch gets a NEW ticket.
4. Stall guard: 3 consecutive ok chunks with `n == 0` and unchanged `(DocumentIndex, Phase, Position)` -> fail "extraction stalled at <cursor.Describe()>".
5. Source-order guarantee: `ExtractChunk` is only ever called from inside a dispatched work item, so on the UI thread, one at a time.
6. `cursor.Done` -> on the loop thread `gen.Complete(docs, DateTime.UtcNow)`; success -> `_completedGeneration=gen.Generation`, `_documents=docs`, `_nodes/_edges=gen.NodesWritten/EdgesWritten`, `_lastError=null`, state=idle. `Complete` throws -> fail.
7. Fail -> `gen.Abort()`, R4, `_lastError=message`, state=failed. Cancel (flag seen) -> `gen.Abort()`, R4, state=cancelled. Common `finally` order: Abort/Complete, release the build lock (dispose the `FileStream`), THEN set the final state under `_sync` (so a `Build` that sees `idle` never meets the old lock). An unexpected loop exception is a fail (message + type). The previous generation is never touched.
8. `Status(op)` never dispatches and never waits on the loop (reads under `_sync` only; `writer.LastDeltaSeq` and `Journal.*` take their own short locks). Data (insertion-ordered `Dictionary<string,object?>`, serialized with `JsonCodec.Serialize`; lists are `List<object?>`; numbers `long`):
`{"state":str,"generation":long,"documents":[{"key","title","isLink"}],"counts":{"nodes":long,"edges":long},"lastDeltaSeq":long,"lastError":str|null,"pendingDeltaIds":long,"needsRebuild":[str],"stale":{"needsRebuild":bool,"deltaFailing":bool,"journalOff":bool},"elapsedMs":long}`.
`generation` = in-progress generation while building, else the last completed one, else -1. `counts` live from the open `GenerationWriter` while building. `lastError` = build error, else `Pump?.LastError`, else `_writerError`. `stale.needsRebuild` = `NeedsRebuild.Count>0`; `deltaFailing` = `Pump?.LastError != null`; `journalOff` = `!Journal.Enabled`. `elapsedMs` = running stopwatch while building, frozen value after, 0 if never built. `lastDeltaSeq` = `_writer?.LastDeltaSeq ?? 0`. A `Status` exception -> `ErrorResponse{Exception}`.
`Cancel(op)`: building -> `_cancel.Set()`, data `{"state":"cancelling"}`; else `{"state":<current>}`. Never throws.
9. Build lock (R6): `<writer.Root>\build.lock`, created with `Directory.CreateDirectory(writer.Root)` then `new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose)`; `IOException` -> refused (rule 1e); `UnauthorizedAccessException` -> `ErrorResponse{Exception}`. The lock lives for the whole loop. This is how "a new core's writer must not start while the old core's build is alive" is enforced: `HarnessCore.Stop` -> `Shutdown` cancels and joins <=1 s; if the old loop is still inside a blocked `Dispatch` it keeps the OS-level lock (a core reload loads a fresh `GraphOps` in a fresh load context, so no managed state is shared), the new core's `Build` gets "already-building", and the old loop exits on its next flag check, aborts its generation and frees the lock. `BatchWriter` allows one open writer only per instance, so the lock is the cross-instance owner. `BatchWriter` never touches other files under its root (KG.5a rule 5).
10. `IsTrackedDocument(key)`: true when `key` is in the document set of the last completed build, or of the build in progress once step 0 finished. Lock-free read of a volatile `HashSet<string>` (replaced, never mutated). Used by KG.6's event relay so edits in unrelated open documents never reach the pump.
11. `Shutdown(joinMs)`: set `_stopped`, `_cancel.Set()`, `thread?.Join(joinMs)` (bounded; a background thread still blocked in `Dispatch` ends on its next flag check), `Journal.Enabled=false`, then `var s = Interlocked.Exchange(ref _source, null); try { s?.Detach(); } catch (Exception) {}`. Idempotent; never calls `Dispatch`; never throws.

**CoreRouter.cs**: ctor `internal CoreRouter(IHarnessKernel kernel, CoreStatus status, GraphOps graph)` (`graph ?? throw new ArgumentNullException`, as `:43-44`); extend the dictionary at `:45-48` with `["graph.build"] = (op, json) => _graph.Build(op)`, `["graph.status"] = ... Status(op)`, `["graph.cancel"] = ... Cancel(op)`; update the comment `:33-37` ("graph.* handlers never dispatch themselves; graph.build starts a transport-side loop that calls Dispatch from its own thread"). No other line changes.
**HarnessCore.cs**: add `private GraphOps? _graph;`; in `Start` replace `:64` by `_graph = GraphOps.ForKernel(kernel); _router = new CoreRouter(kernel, _status, _graph);`; in `Stop` after `events?.Dispose()` (`:84`) add `var graph = Interlocked.Exchange(ref _graph, null); try { graph?.Shutdown(1000); } catch (Exception) { }`. `NoOpAppEventSink`, `AppEventSink` (`:44`, `:68`) untouched (KG.6b). `Stop` still never calls `Dispatch`.

## 6. Tests
Red first: write `GraphOpsTests.cs` and the `CoreRouterTests.cs` edit BEFORE the sources; `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\tests\RvtDevHarness.Tests.Unit\RvtDevHarness.Tests.Unit.csproj` must FAIL with CS0246 (`GraphOps`, `IGraphDispatcher`, `GraphBuildOptions`) and CS1729 (`CoreRouter` ctor); paste it. All file tests use a fresh root `Path.Combine(Path.GetTempPath(), Guid)` removed in `[TearDown]`; no test calls `BatchWriter.ForProcess`. `ScriptedDispatcher : IGraphDispatcher` (in `GraphOpsTests.cs`): counts calls, optional `Func<int,PipeResponse?> Script` (k is 1-based; non-null result returned WITHOUT running the work), else runs the work inline with `new object()`; records every `uiWork` delegate. Source = `FakeGraphSource` (`DeltaPumpTests.cs:18`) with `OnExtractChunk` writing nodes. Options `{BusyBackoffMs=1}`; a `WaitFor(Func<bool>, 5 s)` poll helper (no fixed sleeps as assertions).
- `Build_NoSource_ErrorAndNoIo`: Code `exception`; writer factory call count 0; root dir absent.
- `Build_FactoryThrows_StructuredError`: factory throws `ArgumentException("root must be an absolute path")` -> Code `exception`, message starts "graph store unavailable"; `Status` state `idle`, `lastError` contains the message; no thread (`IsBuilding` false).
- `Build_Started_ThenIdleWithGeneration`: reply data `state=started`, `generation=1`; poll to `idle`; `manifest.json` in `gen-00000001`; `counts.nodes` equals the nodes the fake wrote; `Journal.Enabled`; `Pump` non-null (it was null before the first build).
- `Build_Second_AlreadyBuilding` (RED for R2): source blocks on a `ManualResetEventSlim`; 2nd `Build` is `ErrorResponse` Code `busy`, message starts `already-building`; `GenerationWriter` count unchanged (no second `gen-` dir); after release the first completes.
- `Build_OtherInstanceSameRoot_AlreadyBuilding` (RED for rule 9): two `GraphOps` over one root; first blocked; second `Build` -> `already-building`, no new `gen-` dir; after the first ends a third `Build` succeeds.
- `Dispatch_BusyTwice_ThenOk`: script `busy` for calls 2 and 3 (call 1 is step 0); build ends `idle`; the chunk that got `busy` is dispatched again (`ExtractCalls` equals the number of chunks, dispatcher calls = chunks + 1 + 2).
- `Dispatch_BusyForever_Fails`: `MaxBusyAttempts=3` -> `failed`, `lastError` contains "busy", no manifest, a pre-created complete `gen-1` still on disk, `Journal.Enabled` false.
- `Dispatch_Timeout_FailsWithoutRetry`: script `timeout` at call 2 -> `failed`; wait 200 ms: dispatcher calls still 2; invoking the captured `uiWork` afterwards does not call the source (ticket abandoned).
- `Dispatch_Denied_FailsWithoutRetry`: same with `denied`.
- `Cancel_MidBuild`: fake blocks in chunk 2 until `Cancel` was sent, then returns; state `cancelled`, `gen-` dir gone, source not called again, `Journal.Enabled` false; `Cancel` when idle returns `{"state":"idle"}`.
- `Stalled_Fails`: `OnExtractChunk` returns 0 without advancing -> `failed`, message contains "stalled".
- `Shutdown_Joins_Detaches_NeverDispatches`: build blocked inside the fake; `Shutdown(300)` returns within ~1 s; `DetachCount==1`, `ops.Source` null, dispatcher call count unchanged by `Shutdown`, second `Shutdown` is a no-op; while still blocked a fresh `GraphOps` on the same root gets `already-building`; after unblocking, poll: state `cancelled`/`failed` and a fresh `Build` on the same root succeeds (lock released).
- `Status_Shape_Golden`: parse the data with `JsonCodec.Parse`; exact key set and value types for `idle` (never built: generation -1, `documents` empty, `lastDeltaSeq` 0, `lastError` null, `stale.journalOff` true, `elapsedMs` 0) and after a build (generation 1, documents `[{key,title,isLink}]`, counts > 0, `elapsedMs` >= 0).
- `Status_NeverDispatches_NeverBlocks`: while the source is blocked `Status` and `Cancel`-on-idle return within 200 ms and add no dispatcher call.
- `IsTrackedDocument_AfterBuild`: true for the fake's `"host"`, false for `"other"`; unchanged after a failed 2nd build is NOT required, only that it is true while building after step 0.
- `Registered_Names` (CoreRouterTests.cs:246 edit): `CoreOpNames` equivalent to `status, graph.build, graph.status, graph.cancel`, each matching `^[a-z0-9.-]{1,64}$`; unregistered shapes `core.Graph.build`, `core.graph.`, `core.graph.build ` answer `unknown op`. Red: before 5c the old assertion `{ "status" }` fails.
- `NoPathParameter`: `core.graph.build` with body `{"path":"C:\\evil","root":"C:\\evil","generation":99}`: `generation` in the reply is 1, nothing outside the test root exists.
- `HarnessCore_Stop_ShutsDownGraph`: `core.Start(new FakeHarnessKernel())`; `core.graph.build` -> `ErrorResponse` exception "not available"; `core.graph.status` is a `CoreResultResponse` with `state=idle`; `Stop()` twice does not throw; `kernel.DispatchCalls == 0`.

## 7. Verification
Run from `C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness`:
1. Red proof as in section 6 (CS0246/CS1729 listed).
2. `pwsh -File C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\build-matrix.ps1` -> green (Core R23-R27 incl. net48).
3. `pwsh -File C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\run-unit-tests.ps1` -> `Failed: 0`; passed = previous baseline + the new `[Test]`/`[TestCase]` count (report both numbers).
4. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Mcp\RvtDevHarness.Mcp.csproj -c Debug` -> 0 errors.
5. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\tests\RvtDevHarness.Tests.Revit\RvtDevHarness.Tests.Revit.csproj` -> builds.
6. `pwsh -Command "Test-Path (Join-Path $env:LOCALAPPDATA 'RvtDevHarness\graph\4242')"` -> `False` (FakeHarnessKernel pid 4242: no test used the real root). Paste the output.
7. `pwsh -Command "Select-String -Path C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Core\Graph\GraphOps.cs -Pattern 'Autodesk|Thread\.Sleep|GetFolderPath|record |init;'"` -> no output.
8. `C:\Users\mattycakes\.local\bin\graphify.exe update .`
Live Revit: none in this WP (no `IGraphSource` exists yet); live rows are KG.6/KG.8.

## 8. Boundaries
- Unchanged: Protocol (`ContractVersion` 3, no new `Ops`/`ErrorCodes`), shim, `RvtDevHarness.Core.csproj`, `.sln`, `GraphBatchFormat.cs`, `BatchWriter.cs`, `DeltaJournal.cs`, `GraphSource.cs`, `DeltaPump.cs`, `src\RvtDevHarness.Graph\*`, `TestFakes.cs`, `MessagesTests.cs`. CLAUDE.md rails in scope (do not weaken): "Put new request handling and features in Core, not the shim"; "No dialogs"; "no protocol path opens the gate or lifts the guard"; Trust boundary: core runs unbracketed on transport threads; "Loopback only" and the session token are enforced before `CoreRouter` and are not touched. `Dispatch` is never called from `Stop`, `OnIdle`, the pump or a `GraphOps` handler (only from the build thread). Extraction never starts a transaction.
- Threat model (entry points and variants): (1) `POST /core/{name}` from pipe, HTTP, CLI, MCP: all arrive in `CoreRouter.Route`; the body is never read; no op takes a path, root, generation or filename, so no path form (relative, UNC, `..`, drive, case) reaches the writer; the root exists only inside `BatchWriter.ForProcess` (user profile + pid), `new BatchWriter(root)` is test-only. (2) Name variants `core.Graph.build`, `core.graph.`, `core.graph.build `, `core.graph..build`, `core-graph.build`: exact ordinal registry lookup (`CoreRouter.cs:93-110`) -> `unknown op`. (3) Callers racing: concurrent builds -> R2 error; build/cancel/status interleaved -> all under `_sync`. (4) Repeated `core-reload` mid-build -> `Stop` -> `Shutdown` + build lock (rule 9). (5) Late abandoned UI work item -> `ticket.Abandoned`/`_stopped`/closed writer make it a no-op or a caught exception. (6) IO error or full disk -> `failed`, `Abort`, previous generation untouched. (7) Another local process reading the files: only under the profile; manifest last. (8) Hot-loaded impls cannot reach `GraphOps` (it is Core-internal; `Shim` stays unresolvable).
- Residual: connector nodes are not individually deleted by the pump; KG.2b's `delete-node` must cascade `key#*` (already stated in KG.5). Shared tree: FORBIDDEN `git stash`, `reset`, `checkout --`, `restore`, `clean`, `switch`, `commit`, `add`; on MSB3027/MSB3021 retry once; spawn no agents. Siblings possibly concurrent: KG.3 (`src\RvtDevHarness.Graph\*`, `GraphSchemaTests.cs`, `GraphQueryServiceTests.cs`) and its edits to the Tests.Unit csproj: edit the csproj by inserting your one line only.

## 9. Done
1. Every signature in section 5 exists as spelled; section 7 step 7 prints nothing.
2. `new CoreRouter(` has exactly two sites, both passing a `GraphOps`; `Environment.GetFolderPath` in `Core\Graph\` appears only in `BatchWriter.ForProcess`; `HarnessCore.Stop` contains no `Dispatch`.
3. Every test named in section 6 exists and passes; red output pasted; step 6 prints `False`.
4. Steps 2-5 green; unit suite `Failed: 0`.
5. `git status` limited to the Files table (the csproj diff adds only the one `<Compile>` block); `ProtocolConstants.ContractVersion` still 3.
6. `CoreRouter.CoreOpNames` contains the three `graph.*` names.

## 10. Research gaps
none (only BCL already common in the repo: `FileStream`, `Thread.Join`, `ManualResetEventSlim`, `Stopwatch`; `FileOptions.DeleteOnClose` is standard BCL on net48 and net8, confirmed by the compile on R23-R27). DECISIONS FOR THE ORCHESTRATOR: (a) R1/R2 change the KG.5 status vocabulary the CLI (KG.7) will print: it must read `idle` plus `generation`. (b) `Stop` joins up to 1000 ms (inherited from KG.5).
