# Model knowledge graph: stage 2 design

Date: 2026-12-17

Status: Approved plan, implementation in progress (branch feat/model-graph)

Stage 1 (selection) is in `docs\model-graph-selection.md`; the Revit API extraction facts are in `.claude\worklog\research\RS-25-revit-api-model-graph-extraction.md`.

## Architecture (orchestrator decisions; copied verbatim into every brief)

**No shim change, no Protocol change, ContractVersion stays 3.**
- Core picks up the Protocol already loaded in Revit, so new Protocol types would force a shim reinstall. The batch-file format therefore lives in a Revit-free Core source file, `src\RvtDevHarness.Core\Graph\GraphBatchFormat.cs`.
- That file is link-compiled into the new graph library and into the unit tests, using the same pattern the tests use for Core sources.
- It may use only Protocol members that already exist (e.g. `JsonCodec`).
- Core changes ship by `reload-core`. MCP changes ship by `install-mcp` plus the ribbon MCP toggle. `install-mcp` copies `*.dll` by pattern (`DeployHelpers.cs:58`), so the Hot Chocolate DLLs deploy without changes.

**Data flow.**
1. `rvtharness graph build` (or the MCP tool `graph_build`, which runs the same CLI command through `CliToolRunner`) sends core op `core.graph.build` via the existing `POST /core/{name}` route (`HttpRouting.cs:216-223`).
   - Core walks the host document and every loaded link document.
   - The walk runs in chunks: a transport-thread loop calls `IHarnessKernel.Dispatch(...)` (`HarnessContract.cs:228`) once per chunk, with a ~150 ms budget each, so Revit stays responsive.
   - It does not use `OnIdle`. Without `SetRaiseWithoutDelay`, which the relay never calls, `OnIdle` only gets 25 ms once per idle session.
   - Building is explicit; nothing auto-builds on document open.
2. Core writes NDJSON batch files under `%LOCALAPPDATA%\RvtDevHarness\graph\<revitPid>\gen-<n>\`:
   - one file per node kind;
   - one file per (edge kind, from kind, to kind);
   - `manifest.json` written **last**, atomically (temp file + rename). It holds generation, document keys, counts and timestamps.
   - The path is fixed and never caller-supplied.
3. **Deltas.** Core's `IHarnessAppEventSink.OnDocumentChanged` keeps only `Operation == TransactionCommitted` (repo pattern `PreviewSandbox.cs:301-336`).
   - It copies the added, modified and deleted ElementIds into a pending set. It never retains the event args.
   - `OnIdle` (25 ms budget) re-reads the pending elements and appends `delta-<seq>.ndjson` to the current generation. Each delta carries upserts with the full node record plus replaced outgoing edges, and deletes by key.
   - Core keeps a per-document ElementId→UniqueId map, because deleted ids cannot be resolved after deletion.
   - Undo and redo of committed transactions are treated as re-reads.
4. **Loading.** `GraphHost` in the MCP serve process gets the batch directory from its existing `--pid` (`Program.cs:82`).
   - At the start of each request it catches up: a new `manifest.json` generation triggers a full load, and new delta files are applied in sequence.
   - It writes a binary snapshot after a full load and loads it on server restart when the generation matches.
5. **Identity.** A node's key is (document key, UniqueId); never key on ElementId.
   - Document key = `CreationGUID` on 2024+ (absent on 2023: use `#if R23`) or a normalized PathName/Title hash on 2023 and for unsaved documents.
   - A connector's key is the owner key plus `#` plus `Connector.Id`.

**Vocabulary** (selection §6 / §10.5). Kebab-case kinds in the files; PascalCase types in GraphQL.

Node kinds:

| Kind | Properties |
|---|---|
| `document` | key, title, path, isLink, version (`GetDocumentVersion` VersionGUID/NumberOfSaves) |
| `link-instance` | 4x4 transform from `GetTotalTransform`, linked document key, load status |
| `level` | name, elevation |
| `space` | Room/Space/Area, number, name, level, phase |
| `system` | MEPSystem, system type, domain |
| `element-type` | family, type name, category |
| `element` | category via `Category.BuiltInCategory`, which exists on 2023+; name; IFC export class from `IFC_EXPORT_ELEMENT_AS`, empty → null; bounding box in host/shared frame (link boxes transformed); a bounded typed-parameter bag |
| `connector` | domain, connector type, owner |

Edge kinds:
- `in-model` (element→document)
- `instance-of` (element→element-type)
- `on-level`
- `hosted-on` (`FamilyInstance.Host`)
- `in-space` (`get_Room(phase)`/`get_Space(phase)`; doors and windows use `FromRoom`/`ToRoom`)
- `in-system`
- `has-connector`
- `connects-to` (physical `AllRefs` only; skip `ConnectorType.Logical` before calling `IsConnected`)
- `links-to` (link-instance→document)

Parameter bag cap: 64 parameters, string values capped at 256 chars, units converted with `UnitUtils.ConvertFromInternalUnits`.

**Store.** The new project `src\RvtDevHarness.Graph` (net8, referenced by Mcp and Tests.Unit, added to `RvtDevHarness.sln`) holds the store and the GraphQL schema.
- It productionizes RS-24 `MemStore.cs` behind `IGraphStore`, the RS-24 `IGraphBackend` plus a `CancellationToken` on every call.
- Indexes: key→index, per-edge-kind adjacency in both directions, and a spatial grid whose extent and cell size come from the data bounds (fixes RS-24's fixed 0–205 m grid).
- Per-request consistency: an async reader/writer lease (SemaphoreSlim-based, writer-preferring; not `ReaderWriterLockSlim`, which has thread affinity). A Hot Chocolate request middleware acquires it, so one request sees one graph version. Loads and deltas take the write lease.
- Long loops (trace, overlap) check the token.

**GraphQL.** Hot Chocolate `HotChocolate` 16.8.0 only; never `HotChocolate.AspNetCore`, whose Nitro licence is unread.
- In-process `IRequestExecutor.ExecuteAsync`. Query type only.
- Request limits: `AddMaxExecutionDepthRule(12)`; explicit `AddCostAnalyzer()` with limits calibrated from the real operations; `ExecutionTimeout` 30 s; `IncludeExceptionDetails=false`.
- List fields follow AEC Data Model conventions: a `pagination: { cursor, limit }` input (default 50, max 500) and results shaped `{ results, pagination { cursor pageSize }, totalCount }`, plus `filter` inputs.
- Dedicated fields: `Element.connectedElements(maxDepth, pagination)` (directed BFS) and root `overlaps(...)`.
- Root `summary` returns counts per kind, documents, generation and the freshness of the last delta.

**MCP surface** (`src\RvtDevHarness.Mcp`):
- tools `graph_schema` (SDL, optional `types` slice), `graph_query` (document plus variables JSON), `graph_build` (runs CLI `GraphBuildCommand` through `CliToolRunner`) and `graph_status`;
- resource `rvtharness://graph/summary`;
- graph tools answer from `GraphHost` directly, not through the CLI façade (deliberate deviation, recorded in the design doc);
- a result over 16,384 UTF-8 bytes is refused with guidance (lower `limit`, narrow the selection, use the cursor), never silently cut;
- `StaticCatalog` registration so the stdio bridge relays the new tools;
- new route `POST /graph` on the serve host, behind the existing bearer middleware (`ServeHost.cs:214-232`), loopback only, JSON body `{query, variables}`, 1 MiB body cap.

**CLI** `rvtharness graph build|status|query|schema`:
- `build` and `status` send `core.graph.build` / `core.graph.status` through the existing HTTP transport analog (`Cli\HttpTransport.cs:33-62`).
- `query` and `schema` locate the MCP port with `SessionLocator` (`Mcp\SessionLocator.cs:36-59`) and the stamp's `mcpPort`, read the token through `SessionToken`, and POST `/graph` with a bearer. If the ribbon MCP server is off, they exit 2 with a hint to click "MCP Server".

**Supersedes** the hardening plan's Phase 6 "Liminal KG" items 6.2/6.3 (`execution-strategy.md` §4); KG.0 records this.

## Work packages

| WP | Role | Scope / files | Proof (agent-runnable) | After |
|---|---|---|---|---|
| KG.0 | mech-executor | Rename branch to `feat/model-graph`; baseline the DoD commands (records whether issue #11, the NUnit 4.6.1 compile break, bites); new `docs\model-graph-design.md` (this Architecture section plus a live-verification log skeleton); selection doc status → "Approved 2026-12-17"; `execution-strategy.md` "Phase KG" section | Baseline output recorded verbatim; files exist | — |
| KG.1 | software-engineer | `Core\Graph\GraphBatchFormat.cs` (kinds, edge kinds, file names, NDJSON line encode/decode, manifest model, delta record); link it into Tests.Unit; `GraphBatchFormatTests.cs` (round-trip, escaping, unknown kind refused) | matrix green (Core compiles R23–R27); tests red-first then green | KG.0 |
| KG.2a | executor | New `src\RvtDevHarness.Graph` csproj (net8; links GraphBatchFormat); `GraphStore.cs`, `AsyncReadWriteLease.cs`, `SpatialGrid.cs`; sln entry; Tests.Unit ProjectReference; tests (load, adjacency both ways, BFS depth, grid on a real-extent box, lease writer-preference, cancellation) | Mcp build, unit green | KG.1 |
| KG.5 | software-engineer (beside KG.2a) | Core Revit-free: `Graph\DeltaJournal.cs` (pending set, ElementId→UniqueId map, coalescing), `Graph\BatchWriter.cs` (atomic temp+rename, manifest last, fixed root under `%LOCALAPPDATA%`), `Graph\ExtractionCursor.cs` (chunk state machine), `Graph\GraphOps.cs` (`core.graph.build`/`status`/`cancel`) registered in `CoreRouter.cs:45-48`; link-compiled tests | matrix + unit green | KG.1 |
| KG.2b | software-engineer | `GraphHost`-side loader in the Graph lib: generation and delta catch-up, binary snapshot write/load, `GraphLoader.cs`, `GraphSnapshot.cs`; tests on fixture dirs (out-of-order delta refused, torn manifest ignored) | unit green | KG.2a |
| KG.3 | executor | Graph lib: `Schema\*.cs` (types, AEC pagination, filters, `connectedElements`, `overlaps`, `summary`), `GraphQueryService.cs` (ExecuteAsync, SDL slicing, 16 KB refusal, lease middleware), cost calibration from the real ops; tests: RS-24 G11 probes (mutation refused, depth 15 refused, cost refused, `limit` 100000 refused, timeout honoured by a token-checking resolver), pagination round-trip | unit green; recorded G11 text | KG.2b |
| KG.6 | executor + revit-api skill (beside KG.3) | Core Revit side: `Graph\GraphExtractor.cs` (walks per RS-25, `#if R23` for `CreationGUID`/ElementId), `Graph\GraphAppEventSink.cs` (DocumentChanged → journal; OnIdle → delta), wiring in `HarnessCore.cs:44,68` (compose with the existing sink, don't replace it) | matrix green R23–R27; no Revit run possible → live rows in KG.8 | KG.5 |
| KG.4 `[sec]` | software-engineer → blocking auditor | Mcp: `GraphTools.cs`, `GraphHost.cs` (singleton, pid→dir), `HarnessResources.cs` (summary), `ServeHost.cs` (register, `POST /graph` behind bearer, body cap), `StaticCatalog.cs`; tests: StaticCatalog lists the new tools, `/graph` 401 without bearer / 403 with Origin / 413 over cap, 16 KB refusal | Mcp build, unit green, audit PASS | KG.3 |
| KG.7 | software-engineer | CLI `Commands\GraphCommand.cs` (4 verbs), `Program.cs` registration; tests with fake transports (MCP off → exit 2 with hint; token header present) | unit green | KG.4, KG.5 |
| KG.8 | mech-executor | `.claude\skills\rvtharness\SKILL.md` (graph section; frontmatter checked via `rvtharness skill`), `CONNECTIONS.md`, `README.md`, new `.claude\worklog\kg-session.md` live checklist, design-doc live-verification table | `rvtharness skill` parses; checklist covers every live row below | KG.7, KG.6 |
| KG.9 | verifier (opus) | Fresh-context pass across the branch against this plan | CONFIRMED or a findings list fed back | all |

## Deviations and decisions log

| Date | WP | Decision | Reason |
|---|---|---|---|
| 2026-12-25 | KG.3, KG.4, KG.7 | Agents get purpose-built tools plus read-only SQL over one SQLite file per session, instead of GraphQL over an in-memory store. The data stays a graph of generic nodes and edges behind `IGraphView`. | User's choice after a pilot: agents answered faster with it, and equally well. |
| 2026-12-25 | KG.4, KG.7 | No `GraphHost`, no `POST /graph`, no summary resource. `rvtharness graph` reads the file itself, and the MCP tools `revit_graph` and `revit_graph_scan` are a façade over it like every other tool. | The file opens in milliseconds, so nothing has to stay in memory; no new network surface; works with the MCP server off. |
| 2026-12-25 | KG.2b | The loader's position is kept in the file and checked in the transaction that writes. No snapshot for this store. | CLI and MCP server can catch up at the same time. |
| 2026-12-25 | KG.3 | GraphQL moved to `RvtDevHarness.Graph.GraphQL`, referenced by the unit tests only. | The CLI and MCP server do not ship an engine they do not use. |
| 2026-12-25 | KG.6 | While somebody works in Revit (its window is in front and there was input in the last 3 s) a scan takes 40 ms steps with 120 ms pauses; otherwise 150 ms steps back to back. | A scan must not get in the way; at the full pace Revit is busy nearly all the time. |
| 2026-12-25 | KG.6 | Spaces, levels, systems and types carry their Revit parameters too; `MaxProps` 64 → 256. Quantities are written in SI with the unit in the name. | "Total area per level" needs the area; a space can have more than 64 parameters and the rest was cut without a note. |

The Architecture section above is the original plan; where it differs from this table, the table holds.

## Live-verification log

| Row | Who | Action | Expected | Revit version | Result | Notes |
|---|---|---|---|---|---|---|
| 1 | Human (agent for row 1 part) | Agent: `reload-core`, `install-mcp`. Human: toggle MCP Server. | See plan | 2024 first, then 2025/2023/2026 | PENDING | |
| 2 | Human (agent for row 1 part) | Run the RS-25 probes (registers rows 2–5): link DocumentChanged, unload/reload, `GetLinkDocument` null, `GetTransform` vs `GetTotalTransform`. | See plan | 2024 first, then 2025/2023/2026 | PENDING | |
| 3 | Human (agent for row 1 part) | `rvtharness graph build` on a real model with links and MEP systems. Record extraction time, node/edge/link counts, MCP working set, load and snapshot times (selection §10.9). | See plan | 2024 first, then 2025/2023/2026 | PASS on 2025 | 2025.4, Snowdon Towers Sample HVAC, core `bdf33ff`, 2026-12-25. 7 documents, 97,498 nodes, 184,866 edges in about 82 s; `model.db` 108 MB. Counts, ducts per level, system members and 2,627 boxes agree with the Revit API. MCP not measured. |
| 4 | Human (agent for row 1 part) | While a build runs, check that Revit stays responsive. | See plan | 2024 first, then 2025/2023/2026 | PARTIAL on 2025 | 2025.4, Snowdon Towers Sample HVAC, core `bdf33ff`, 2026-12-25. `status` answered in 223-275 ms throughout; nobody worked in the model during the scan. |
| 5 | Human (agent for row 1 part) | `graph_query`: a point lookup, a system trace, an overlap with linked framing, the summary resource. | See plan | 2024 first, then 2025/2023/2026 | PASS on 2025 (CLI) | 2025.4, Snowdon Towers Sample HVAC, core `bdf33ff`, 2026-12-25. With `rvtharness graph` in place of `graph_query`: 0.27-0.44 s per call including CLI start, overview 1.0 s. Not run through the MCP server. Found: categories were stored as `OST_` names; fixed in `889fd43`, and the rescan (78 s in Revit) answers "Ducts" = 1,053 and 318 spaces without lighting; 18 duct quantities equal Revit's. Found then: spaces, levels, systems and types had no Revit parameters; fixed in `d88dffe` and rescanned 2026-12-26 (77.5 s in Revit, `model.db` 104.6 MB): 67 host spaces (4,556 values), 2 systems, 11 levels and 5 types show no real difference from the Revit API, and area per level matches on all 10 host levels. At most 90 properties on a node. Per call incl. CLI start: overview 1.7 s, the rest about 0.3 s. Open: 6 of 41 area-per-level groups in the linked Electrical model differ, probably because 50 "Electrical Load Areas" are stored as elements. The slower scan pace while a user works has not been seen live. |
| 6 | Human (agent for row 1 part) | Move a duct (commit) → a delta appears and the next query reflects it. Undo → reverted. | See plan | 2024 first, then 2025/2023/2026 | PARTIAL on 2025 | 2025.4, Snowdon Towers Sample HVAC, core `bdf33ff`, 2026-12-25. Duct moved 0.1 m and back: visible after 2.6 s and 1.1 s. Timeline with `889fd43`: pending within 12 ms of the edit command returning, in the graph within about 0.6 s; no status after that return missed the edit (polled every 100 ms). An earlier answer that missed an edit without a note was not reproduced. Undo not run. |
| 7 | Human (agent for row 1 part) | `rvtharness graph query` from a terminal with MCP on (works) and off (exit 2 plus hint). | See plan | 2024 first, then 2025/2023/2026 | PENDING | |
| 8 | Human (agent for row 1 part) | Ask an LLM 10 representative questions through `graph_query` and record its GraphQL accuracy (selection §10.9, unmeasured to date). | See plan | 2024 first, then 2025/2023/2026 | PENDING | |
