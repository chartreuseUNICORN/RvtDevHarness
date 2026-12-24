# Model knowledge graph: stage 1 research and selection

Date: 2026-12-03
Status: Stage 1 report, revision 2. Selection approved by the owner on 2026-12-17 (in-memory graph + Hot Chocolate); stage 2 design: docs\model-graph-design.md

## 1. Summary

The model knowledge graph will be an in-memory labelled property graph held inside the harness's .NET 8 MCP server process, queried only through a read-only GraphQL schema that Hot Chocolate executes in the same process. A labelled property graph is a graph whose nodes and edges each carry a type label and a set of key/value properties. GraphQL is a typed query language in which a client selects fields from a published schema; a schema with no Mutation type cannot change data. The graph is loaded from the node/edge batch files Core writes inside Revit, updated in place by deltas, and saved as a binary snapshot so the server process can restart quickly. In a second benchmark the same GraphQL schema returned byte-identical JSON over three stores wherever they completed, so the schema is the contract and the store behind it is replaceable. The in-memory store was fastest on every GraphQL read measure (G3-G7) and on deltas, kept 456 reads/s beside a writer, had the smallest footprint, and needs nothing installed; its costs are that it is bespoke code (the owner asked for existing, proven technology, and the store is the one component that is not), must fit in RAM, has no query language, full-text or vector search of its own, and is slowest to cold-start. Neo4j Community behind the same schema is the documented fallback, and the scored matrix totals the in-memory graph 4.40, Neo4j Community 3.60 and LadybugDB 3.00 (§5.5). The schema borrows Autodesk AEC Data Model conventions, uses RevitMCPGraphQL only as a checklist of types to cover, and keeps round 1's vocabulary.

| Question | Decision |
|---|---|
| Q1 Query surface | Read-only GraphQL, Hot Chocolate in-process in the net8 MCP server; Query type only; depth, cost, page-size and timeout limits on |
| Q2 Store | In-memory labelled property graph in that process, loaded from Core's batch files, delta-updated, binary snapshot; behind a store interface. Fallback: Neo4j Community behind the same schema |
| Q3 Schema basis | AEC Data Model conventions where they exist; RevitMCPGraphQL's type inventory as a checklist (not adopted as code); round 1 vocabulary; adds object-valued edges, links with transforms, MEP connectors and systems, cross-model overlap |
| Q4 Lifetime | Session-scoped truth held in memory; snapshot only for server restarts; cross-session reuse deferred to stage 2 measurement, behind a document-version check |
| Q5 Retrieval for stage 3 | Does not constrain stage 2; external knowledge is a separate component chosen in the stage 3 spec, joined by deterministic keys and exposed as extra GraphQL types |
| Q6 MCP exposure | Two tools (sliceable schema SDL; execute a GraphQL document with variables) plus a graph-summary resource; no SQL or Cypher tool; `pagination` input (`cursor`, `limit`) capped at 500, results plus `pagination { cursor pageSize }` |

This revision supersedes revision 1's SQLite selection, because on 2026-12-03 the owner required the knowledge graph to be graph-based and to support GraphQL, and SQLite is relational and was never measured through GraphQL.

## 2. What was done

Round 1 (2026-12-03, all under `.claude/worklog/research/`):

- `RS-18-building-graph-schemas.md` (RS-18): candidate schemas and ontologies, IFC/Revit-to-graph tools, LLM-over-BIM-graph research.
- `RS-19-graph-stores.md` (RS-19): eleven graph stores, desk research only.
- `RS-20-graph-retrieval-and-mcp-grounding.md` (RS-20): graph-RAG frameworks, graph and Revit MCP servers, text-to-query reliability, MCP guidance and security.
- `RS-21-store-bakeoff/` (RS-21): .NET 8 benchmark of LadybugDB, DuckDB and SQLite through their native query languages on a synthetic Revit-shaped graph of 463,379 nodes and 1,206,659 edges, measures M1-M9 (§11).

Round 2 (2026-12-03, after the owner's new requirements):

- `RS-22-revitmcpgraphql-and-aec-graphql.md` (RS-22): static review of GraphBIM/RevitMCPGraphQL at commit `d9fcbdc4` (Part A) and the Autodesk AEC Data Model GraphQL schema shape (Part B).
- `RS-23-graphql-engines-and-graph-stores.md` (RS-23): .NET GraphQL server libraries (Part A), graph engines with first-party GraphQL (Part B), GraphQL over a self-hosted graph (Part C), GraphQL as an LLM-facing surface (Part D).
- `RS-24-graphql-graph-bakeoff/` (RS-24): .NET 8 benchmark running the same GraphQL operations in-process through Hot Chocolate 16.8.0 against an in-memory graph, LadybugDB and Neo4j Community, on round 1's data, measures G1-G11. Sources, `schema.graphql`, `ops/*.graphql`, `results.csv` and `README.md`.

What was NOT done: no extraction ran inside Revit, so extraction time and real model sizes and memory are unknown. Nothing in RevitMCPGraphQL was built or run (RS-22, "Not verified"). No LLM wrote GraphQL against this schema, and RS-23 found no benchmark of text-to-GraphQL accuracy (RS-23 §D1). SQLite and DuckDB were not measured through GraphQL. Neo4j's Cypher was not tuned and APOC was not installed (RS-24 README, "Not run / not completed"). No licence was reviewed by counsel.

## 3. Requirements and how they were read

**Original brief** (as recorded in RS-18 and RS-19): a knowledge graph of the live Revit model, outside Revit, covering linked models, MEP connectivity, hosting, spatial containment, type/instance and properties (RS-18, "Questions Addressed"); assumed workload of a .NET 8 process on Windows 11, 100k-1M nodes, 0.5M-5M edges, about 12 properties per node, deltas of hundreds to thousands of elements, LLM-written read-only queries, loopback only (RS-19, "Questions Addressed"). The owner's original brief for this work also asked for existing, proven technology and said that stage 3 will add external knowledge (documents, standards).

**New requirements (owner, 2026-12-03).** The grounding knowledge graph must be graph-based, and it must support GraphQL. The owner suggested https://github.com/GraphBIM/RevitMCPGraphQL as a basis of design.

**How "graph-based" was read.** The orchestrator read it as: the store itself holds nodes and edges as first-class things (a graph engine or a graph structure), not relational tables. That reading was stated to the owner and is awaiting confirmation. If the owner meant only the data model and the query surface, SQLite underneath a GraphQL schema returns to consideration; it was fast in round 1 (§11) but was not measured through GraphQL.

**Fixed harness constraints** (repo `CLAUDE.md` unless noted):

- Code inside Revit (the shim kernel and the hot-loadable Core) references only the Revit API and the harness's zero-dependency Protocol assembly; no third-party package is loaded into Revit.
- No modal dialogs in harness code inside Revit; writes to the model are behind the human-opened transaction gate.
- Transports are loopback only and require the per-session token.
- MCP tool results are capped at 16,384 UTF-8 bytes for text and stdout (`src/RvtDevHarness.Mcp/CliToolRunner.cs:173-174`).
- The graph lives outside Revit in net8 processes (the CLI and the MCP server).

## 4. GraphQL surface

**Decision.** A read-only GraphQL schema served in-process by Hot Chocolate inside the net8 MCP server process. The schema has a Query type only: no Mutation and no Subscription type. Execution depth, query cost, page size and execution timeout limits are all on.

**Evidence.**

- **In-process, no HTTP.** Hot Chocolate registers with `AddGraphQL()` on a service collection, resolves an executor with `GetRequestExecutorAsync`, and runs a document with `ExecuteAsync` on `IRequestExecutor`, including an overload taking a query string; these are the v16 (`main`) signatures (RS-23 §A1, https://raw.githubusercontent.com/ChilliCream/graphql-platform/main/src/HotChocolate/Core/src/Execution.Abstractions/Execution/IRequestExecutor.cs). The `HotChocolate` package's net8.0 dependencies are first-party `HotChocolate.*` packages; `Microsoft.Extensions.DependencyInjection` arrives transitively through `HotChocolate.Types`, not as a direct dependency; there is no ASP.NET dependency (RS-23 §A1).
- **Version, licence, health.** `HotChocolate` 16.8.0 (2026-12-03), MIT; the net8.0 to net11.0 target frameworks are read from the `HotChocolate.AspNetCore` package specification (RS-23 §A1), and the `HotChocolate` package lists the same targets (https://api.nuget.org/v3-flatcontainer/hotchocolate/16.8.0/hotchocolate.nuspec); repo very active (RS-23 §A1, https://api.nuget.org/v3-flatcontainer/hotchocolate.aspnetcore/16.8.0/hotchocolate.aspnetcore.nuspec). RS-24 used 16.8.0 on net8.
- **Built-in limits.** Execution depth (`AddMaxExecutionDepthRule`), a field-cycle depth rule for self-referential fields, a 30 s default execution timeout, and cost analysis after the IBM draft specification with default `MaxFieldCost` 1,000 and rejection code `HC0047` (RS-23 §A1, https://chillicream.com/docs/hotchocolate/security/request-limits , https://chillicream.com/docs/hotchocolate/security/cost-analysis). Cursor pagination follows the GraphQL Cursor Connections Specification, and `[UseFiltering]` works over `IEnumerable<T>`, so over an in-memory collection (RS-23 §A1).
- **No Mutation type means no mutations.** The GraphQL specification: "The `mutation` root operation type is optional; if it is not provided, the service does not support mutations." (https://spec.graphql.org/October2021/#sec-Schema, RS-23 §A1, §D3). OWASP's GraphQL cheat sheet recommends depth limits, pagination, timeouts and cost analysis (https://raw.githubusercontent.com/OWASP/CheatSheetSeries/master/cheatsheets/GraphQL_Cheat_Sheet.md, RS-23 §D3).
- **Measured refusals (RS-24 G11).** Options in force: `AddGraphQL()` with a Query type only; `AddMaxExecutionDepthRule(12)`; `AddCostAnalyzer()` with `MaxFieldCost` and `MaxTypeCost` of 1,000,000 and `EnforceCostLimits = true`; `ExecutionTimeout` 30 s (100 ms for the timeout probe); `IncludeExceptionDetails = false`; introspection on (the default); every list field carries `@listSize(slicingArguments: ["first"], sizedFields: ["results"])` and the trace field `@cost(weight: "100")` (RS-24 README, "G11 safety probes"). Results were identical on all three backends (§5.3).

**Costs found.**

- **The cost analyzer must be registered explicitly.** With plain `AddGraphQL()` and no ASP.NET Core server package, the cost analyzer is not registered; `ModifyCostOptions` alone has no effect, and `@cost`/`@listSize` fail schema build with "Unable to infer or resolve a schema type from the type reference `@CostDirective`" until `AddCostAnalyzer()` is added (RS-24 README, item 1 under G11).
- **Limits need calibrating in stage 2.** The cost limit had to be raised to 1,000,000 for the nested-traversal operation to run: the benchmark source records "G4 costs 103,700 in the HC cost model" (`RS-24-graphql-graph-bakeoff/Schema.cs`, line 22), against a default `MaxFieldCost` of 1,000 (RS-23 §A1). At 1,000,000 the cost analyzer still refused nested `first: 500` four levels deep and `first: 100000` (§5.3).
- **The timeout does not cancel work already running.** `ExecutionTimeout` does not interrupt a backend call that ignores the request's abort token: the probe answered after the full 1 s delay, not at 100 ms, and in the first full run a Neo4j trace kept a request open for more than 30 minutes (RS-24 README, item 2 under G11). Resolvers must honour cancellation themselves.
- **No variable-depth traversal in GraphQL.** A selection set is finite and fragment spreads must not form cycles (https://spec.graphql.org/October2021/#sec-Fragment-spreads-must-not-form-cycles); proposals for recursion are open, not accepted (RS-23 §C3). System tracing is therefore a dedicated field with a depth argument, the pattern used by TerminusDB, Dgraph custom DQL fields and Neo4j `@cypher` fields (RS-23 §C3). RS-24 implemented it as `Element.connectedElements(maxDepth, first)`.
- **LLM accuracy writing GraphQL is unmeasured.** RS-23 found no benchmark comparing text-to-GraphQL with Cypher, SQL or SPARQL on realistic schemas; the only number found, text2ql, used 50-query samples of SQL benchmarks rendered to GraphQL (https://arxiv.org/abs/2609.02115, RS-23 §D1).

**Alternative library.** GraphQL.NET 8.8.5 (MIT) also executes in-process and accepts a schema without a Mutation type, with a smaller footprint, but has no built-in filtering and its timeout defaults to infinite (RS-23 §A2, https://raw.githubusercontent.com/graphql-dotnet/graphql-dotnet/master/src/GraphQL/Execution/ExecutionOptions.cs). It was not benchmarked.

## 5. Graph store

**Decision.** An in-memory labelled property graph held in the MCP server process: node tables keyed by internal id and by document key plus UniqueId, per-edge-kind adjacency lists in both directions, and a simple spatial grid over bounding boxes. It is loaded from the node/edge batch files Core writes, updated in place by deltas, and written to a binary snapshot for fast restart. It sits behind the benchmark's store interface (`RS-24-graphql-graph-bakeoff/Model.cs`, `IGraphBackend`) extended with a cancellation token on every call, which it lacks today. RS-24's adapter (`MemStore.cs`, 308 lines) is the measured prototype: a key-to-index dictionary, per-node outgoing and incoming adjacency lists tagged with the edge kind, a 5 m XY grid per (document, category), and one reader-writer lock for deltas.

### 5.1 Why the in-memory graph

- **Fastest on every read measure through GraphQL (G3-G7).** Point lookup 0.3 ms, nested traversal 3.41 ms, full system trace 6.27 ms, aggregate 16.3 ms, cross-model overlap 23.15 ms, against 1.88 / 1324.07 / 476.27 / 59.6 / 749.82 ms for LadybugDB and 7.14 / 90.25 / not completed / 69.76 / not completed for Neo4j (§5.2; the two not-completed measures are with untuned queries).
- **Fastest delta.** 1,000 elements with 4,629 edges re-inserted in 37.7 ms median, against 661.2 ms (LadybugDB) and 326.68 ms (Neo4j).
- **Highest read throughput beside a writer (G10).** 456.1 reads/s with 8 readers while a writer looped the delta, reader G4 median 9.81 ms, 0 errors and 0 inconsistent reads; LadybugDB 1.6 reads/s, Neo4j 155.8 reads/s. Qualification: the benchmark's delta is idempotent (RS-24 README) and the in-memory store takes its read lock per backend call while G4 makes 10 backend calls (`MemStore.cs`), so G10 can only detect a torn read inside one backend call, not a request mixing pre-delta and post-delta state. G10 has no no-writer baseline, and reader throughput mostly reflects each backend's G4 latency, which the performance row already counts.
- **Smallest footprint (G9).** Working set 380.7 MiB after load (managed heap 302.4 MiB) and no database on disk (the restart snapshot is 91.1 MiB, 95,518,076 bytes), against 538.6 MiB in-process plus 107.9 MiB on disk (LadybugDB) and a 3,070.7 MiB server JVM working set plus 619.0 MiB on disk (Neo4j).
- **Nothing to deploy.** Plain managed .NET structures: no runtime, service or native dependency on a Revit workstation, unlike LadybugDB's OpenSSL 3 DLLs and Neo4j's JDK and server process (RS-24 README, "Packages and native dependencies").
- **The schema is the contract.** All three backends served the same schema with byte-identical JSON wherever they completed, behind 174-308 lines of adapter code each (in-memory 308, LadybugDB 174, Neo4j 231; RS-24 README, finding 1 and line-count table), so a later store change behind the same interface does not change the LLM-facing surface.

**Costs, stated plainly.**

- **Bespoke code, not an existing database.** The owner asked for existing, proven technology. The proven components here are Hot Chocolate and the published schema conventions (§6), not the store. The store is hand-written for these exact operations (RS-24 README, "Fairness").
- **The whole graph must fit in RAM.** Measured: 380.7 MiB working set after loading 463,379 nodes and 1,206,659 edges, 414.9 MiB after the read measures. Larger or real models are unmeasured.
- **No query language of its own.** Every new query shape is resolver code.
- **No full-text or vector search.** Stage 3 will have to add them separately (§8).
- **Slowest cold start.** A new process reached its first answer in 3,169.02 ms from the batch files and 2,151.58 ms from the 95,518,076-byte snapshot, against 823.25 ms (LadybugDB) and 791.02 ms (Neo4j with its server already running) (G8).
- **Only the holding process can query it.** The standalone CLI must either go through the server process or load a snapshot itself; that is a stage 2 design item (§10).
- **Grid lead is partly purpose-built.** The 5 m grid is a spatial index the databases lacked, and it explains most of the G7 lead (RS-24 README, "Fairness").

### 5.2 Benchmark results (RS-24)

From `RS-24-graphql-graph-bakeoff/results.csv`. Milliseconds, median / max of 5 timed runs after 1 warm-up, timing GraphQL execution plus JSON serialisation; G1 is 3 runs with no warm-up; G2 is 1 warm-up plus 5 runs of the internal write path (not GraphQL); G8 is 1 warm-up plus 5 new processes. Rows are the fingerprint: uid fields in the response, the sum of counts, and a hash of the sorted uid list.

| Measure | In-memory (.NET 8.0.34) | LadybugDB 0.22.3 | Neo4j Community 2026.10.2 (Neo4j.Driver 6.5.1) | Rows |
|---|---:|---:|---:|---|
| G1 bulk load | 2226.28 / 2521.16 | 5222.36 / 5253.7 | 50313.85 / 50538.68 | 463379/1206659 |
| G1 size on disk | none | 107.9 MiB | 619.0 MiB | |
| G2 delta (backend calls) | 37.7 / 73.86 (1) | 661.2 / 668.82 (8) | 326.68 / 398.6 (8) | 4629 |
| G3 point lookup | 0.3 / 1.87 | 1.88 / 3.82 | 7.14 / 8.93 | 1 uids/0 #c4b32271c518 |
| G4 nested traversal | 3.41 / 3.9 | 1324.07 / 1367.55 | 90.25 / 90.89 | 59 uids/572 #c7cd1de825f5 |
| G5 trace maxDepth 3000 | 6.27 / 14.46 | 476.27 / 515.08 | not completed (30 s timeout) | 497 uids/496 #ba0f7a4a2302 |
| G5 trace maxDepth 5 | 0.46 / 0.48 | 27.05 / 28.92 | 16.29 / 16.8 | 25 uids/24 #37ec8a2bd4cb |
| G6 roomCategoryCounts | 16.3 / 19.94 | 59.6 / 69.9 | 69.76 / 88.86 | 442 uids/17206 #8f8532e765c0 |
| G7 overlaps (backend calls) | 23.15 / 25.98 (1) | 749.82 / 750.83 (2) | not completed (30 s timeout) | 100 uids/15225 #bad00f9431ee |
| G8 cold start | batch files 3169.02 / 3233.42; snapshot 2151.58 / 2207.91 | 823.25 / 832.89 | 791.02 / 811.7 (server already up) | 1 uids/0 #c4b32271c518 |
| G8 server start-up | n/a | n/a | 6454.61 / 6597.18 | |
| G9 memory after load | working set 380.7 MiB, managed heap 302.4 MiB | working set 538.6 MiB, managed heap 0.6 MiB | client 53.2 MiB; server JVM 3070.7 MiB | |
| G9 memory after G3-G7 | 414.9 MiB, heap 305.0 MiB | 706.4 MiB, heap 3.2 MiB | client 89.5 MiB; server JVM 1133.6 MiB | |
| G10 8 readers x G4 for 10 s + 1 writer looping G2 | 4561 reads, 456.1 ops/s; reader 9.81 / 118.64; writer 261 deltas, median 37.2 ms | 16 reads, 1.6 ops/s; reader 8683.3 / 9271.64; writer 2 deltas, median 8445.6 ms | 1558 reads, 155.8 ops/s; reader 45.41 / 204.69; writer 30 deltas, median 323.7 ms | 0 errors, 0 inconsistent reads on all (within-call tearing only; see §12) |

Backend calls per read were equal everywhere except G7: G3 1, G4 10, G5 2, G6 1 on every backend, so DataLoader batching held (RS-24 README, finding 2). A DataLoader groups the keys requested for one edge field in one execution step into one backend call, so it issues one call per edge field per step. The two Neo4j G5/G7 cells failed with `ClientException: The transaction has been terminated. ... The transaction has not completed within the timeout specified at its start by the client.` and HC0045; the same queries took 6.2 s and 3.3 s on the 48k-node smoke set (RS-24 README, "Not run / not completed"). Cross-backend assertions all passed: G1, G2, G3, G4, G5 maxDepth 5, G6 and G11 matched on all three; G5 maxDepth 3000 and G7 matched on in-memory and LadybugDB; the full-JSON hash matched wherever both sides completed.

### 5.3 GraphQL safety probes (RS-24 G11, verbatim, identical on all three backends)

| Probe (`ops/` file) | Outcome | Text |
|---|---|---|
| mutation document (`G11-mutation.graphql`) | refused | `This GraphQL schema does not support `Mutation` operations.` |
| introspect mutationType (`G11-introspect-mutation.graphql`) | accepted | `{"data":{"__schema":{"queryType":{"name":"Query"},"mutationType":null,"subscriptionType":null}}}` |
| depth 15 > 12 (`G11-depth.graphql`) | refused | `The GraphQL document has an execution depth of 15 which exceeds the max allowed execution depth of 12.` |
| cost over limit (`G11-cost.graphql`, nested `first: 500` x 4) | refused | `The maximum allowed field cost was exceeded. [HC0047]` |
| `first: 100000` (`G11-first.graphql`) | refused | `The maximum allowed field cost was exceeded. [HC0047]` (before the resolver's own `Argument 'first' must be between 1 and 500` check) |
| execution timeout (1 s backend delay, 100 ms limit) | refused after about 1,010 ms | `The request exceeded the configured timeout of `00:00:00.1000000`. [HC0045]` |

### 5.4 Fairness caveats (RS-24 README, "Fairness", plus additions from verification, each cited to its source file)

- **Same data, same files.** Every backend bulk-loads the same per-kind/per-edge batch files. The one-off split from round 1's CSVs (3.1 s) is excluded from G1.
- **Same query shapes.** LadybugDB and Neo4j run the same Cypher text for neighbours (`UNWIND $keys`), aggregate and overlaps; the two databases' queries differ only in the shortest-path syntax (`* SHORTEST 1..N` vs `ANY SHORTEST ... {1,N}`). The trace was also a harder problem on the two databases: both ran an undirected shortest-path search to every candidate endpoint with an upper bound of 9,000 hops (`Neo4jStore.cs`, `LadybugStore.cs`), while the in-memory store ran a directed, depth-bounded breadth-first search (`MemStore.cs`). Neo4j's failure to finish the trace within 30 s therefore reflects this query formulation as well as the engine. Both return flat rows, which .NET groups and slices to `first`, so `totalCount` is computed the same way. None of this Cypher was tuned per engine. A tuned query, or an APOC call for Neo4j, might change G4/G5/G7 by orders of magnitude.
- **Indexes are not equal.** LadybugDB has only the per-table primary key. Neo4j has a uniqueness constraint on `key` per label plus one composite range index on `:Element(doc, cat)`, which LadybugDB cannot express the same way. In-memory has hand-built adjacency lists and a 5 m grid over XY for overlaps; that grid is a purpose-built spatial index the databases lack, and it explains most of in-memory's G7 lead. The grid is also sized to the synthetic data: 41 cells of 5 m cover 0-205 m and anything outside is clamped to the edge cells (`MemStore.cs`), so its overlap timing would not carry over to a real site extent without a different index.
- **In-memory is hand-written for these exact operations.** Its BFS, aggregate and overlap code are bespoke; the databases run general query engines.
- **Process topology differs.** In-memory and LadybugDB run in-process. Neo4j is a separate JVM over loopback Bolt, so every query pays a round trip and serialisation, and its memory is reported separately (client and JVM). Neo4j's heap and page cache are at defaults; its JVM working set fell from 3.1 GB to 1.1 GB between the two G9 samples without a restart (OS trimming or GC; not investigated).
- **G1 for Neo4j** excludes the server restart and database wipe done before each run; G8 reports them separately. Each LadybugDB G1 run starts from a deleted directory.
- **Timing includes a file read.** Each timed run also re-reads its operation file from disk inside the stopwatch (`Program.cs`); the effect is negligible.
- **G2 is the internal write path**, not GraphQL, since the schema has no mutations. In-memory counts the whole delta as 1 backend call; the databases count statements (8).
- **Neo4j reads have a 30 s server-side timeout.** The other backends have none, because none of their queries came near it.
- **G8 in-memory** loads the post-delta snapshot, or pre-delta CSV. The comparison checks only G3's uid and count, not the post-delta name.
- **One machine, one run.** Medians of 5, no repeat across reboots; background load not controlled. Machine: Threadripper 3960X, 63.9 GB RAM, Windows 11 build 26300, .NET SDK 8.0.428.

### 5.5 Scored matrix

Scores 1-5; weights sum to 100; total = sum of score x weight / 100.

| Criterion (weight) | In-memory graph + Hot Chocolate | Neo4j Community + Hot Chocolate | LadybugDB + Hot Chocolate |
|---|---|---|---|
| Graph-native store and GraphQL fit (15) | 5 | 5 | 5 |
| Measured performance through GraphQL (25) | 5 | 2 | 3 |
| Deployment on a Revit workstation (15) | 5 | 2 | 2 |
| Proven and healthy (15) | 3 | 5 | 2 |
| Reads beside a writer (10) | 5 | 4 | 1 |
| Read-only safety of the surface (10) | 5 | 4 | 4 |
| Stage 3 extras: full text, vectors (10) | 2 | 5 | 4 |
| Weighted total | 4.40 | 3.60 | 3.00 |

Basis for each row:

- **Graph-native and GraphQL fit:** all three hold nodes and edges as first-class structures and served the same schema with identical JSON where they completed (RS-24 finding 1).
- **Measured performance:** §5.2. In-memory fastest on G3-G7 and G2. Neo4j's 2 reflects untuned Cypher: it did not finish G5 maxDepth 3000 or G7 in 30 s, and its bulk load took 50 s. LadybugDB completed everything but G4 took 1.3 s and G7 750 ms.
- **Deployment:** in-memory is managed code only; LadybugDB needs OpenSSL 3 DLLs its packages do not ship (RS-24 README; RS-21 README); Neo4j needs a JDK and a separate server process (RS-24 README; RS-19 §A1).
- **Proven and healthy:** in-memory's 3 blends a proven, very active MIT library (Hot Chocolate, RS-23 §A1) with a bespoke store that has no track record. Neo4j: active, large vendor (RS-19 §A1). LadybugDB: fork created 2025-10-07 of the archived Kuzu, .NET binding created 2026-05-30 with 5 stars (RS-19 §A4).
- **Reads beside a writer:** G10, 456.1 / 155.8 / 1.6 reads/s. LadybugDB's readers and writer appear to serialise, an inference from the throughput figures (RS-24 finding 5; G10 has no no-writer baseline). The 0 inconsistent reads detect only within-call tearing, and throughput mostly reflects G4 latency, already counted in the performance row (§12).
- **Read-only safety:** G11 was identical on all three. The in-memory store has no query language underneath, so no backend path can write files. Beneath GraphQL, LadybugDB's read-only mode let `COPY TO` write a file (RS-21 README), and Neo4j CE has no role-based access control, with its read-only database setting UNVERIFIED (RS-19 §A1).
- **Stage 3 extras:** in-memory has neither and needs a separate component (§8). Neo4j lists full-text and vector indexes, but whether both are in Community Edition is UNVERIFIED (RS-19 §A1). LadybugDB documents native FTS and an HNSW vector index (RS-19 §A4); it scores 4, matching its round 1 score for the same evidence.

### 5.6 Runner-up: Neo4j Community behind the same schema

Neo4j is the most proven graph database of the three (RS-19 §A1). Through the same schema it answered lookups (7.14 ms), nested traversal (90.25 ms) and aggregates (69.76 ms), and it held 155.8 reads/s beside a writer with no errors (§5.2). In this untuned benchmark it did not finish the system trace or the cross-model overlap within 30 s at full scale, took about 50 s to load (50,313.85 ms median, plus 6.5 s server start-up), needs a JDK and a server process (server JVM working set 3,070.7 MiB after load, 1,133.6 MiB later), and is GPLv3 ("Open source under GPLv3", https://neo4j.com/docs/operations-manual/current/introduction/, RS-19 §A1). The Cypher was untuned; a tuned query, a range or point index on the box columns, or APOC's path procedures could change those two results substantially, and none of that was measured (RS-24 README, "Not run / not completed"). Neo4j remains the fallback if a persistent, independently proven graph database becomes a requirement.

### 5.7 Not selected

| Option | Why not | Source |
|---|---|---|
| LadybugDB + Hot Chocolate | G4 nested traversal 1,324.07 ms because of the batched `UNWIND $keys ... MATCH` query; readers and writer appear to serialise, an inference from the throughput figures (1.6 reads/s, 8.4 s per delta under G10); OpenSSL 3 DLLs not shipped by its packages; young fork of archived Kuzu; read-only mode let `COPY TO` write a file | RS-24 README; RS-21 README; RS-19 §A4 |
| Dgraph (native GraphQL) | "we dropped official support for Mac and Windows in 2021", so no official Windows support since 2021 (it can still be built and used on other platforms without support); Docker or WSL is the practical route; ownership changed in 2023 (Hypermode purchase, UNVERIFIED: search-result summary only, RS-23 §B1) and again in 2025 (Istari Digital acquisition, sourced); enterprise features proprietary; no read-only server flag found | RS-23 §B1, https://raw.githubusercontent.com/dgraph-io/dgraph/main/README.md |
| Neo4j GraphQL Library | JavaScript only (Node >= 20), so a Node sidecar in front of a Neo4j JVM server; no .NET host | RS-23 §B2, https://raw.githubusercontent.com/neo4j/graphql/dev/packages/graphql/package.json |
| Grafeo | GraphQL is a query dialect, not a schema server; its docs list GraphQL "Variable-length paths: No"; v0.6.3, repo created 2026-01-26, pre-1.0 | RS-23 §B3; RS-19 §A10 |
| TerminusDB | Docker or source install on Windows; no .NET client found; RDF/document model; read-only mode not found | RS-23 §B4 |
| ArangoDB | BSL 1.1 grant does not clearly cover redistribution; GraphQL only through an old Foxx module | RS-23 §B5 |
| SQLite, DuckDB (+ GraphQL) | Relational, so not graph-native under the orchestrator's reading (§3); fast in round 1 (§11) but not measured through GraphQL | RS-21; RS-23 comparison table |
| LiteGraph, Traverse.Embedded | LiteGraph is a property graph persisted in SQLite/PostgreSQL with no GraphQL; Traverse.Embedded targets net10 only and was created 2026-11-01 | RS-23 §C2 |
| Round 1 rejections | Memgraph, FalkorDB, DuckPGQ, dotNetRDF, Oxigraph, Jena/GraphDB, Relate, QuikGraph: reasons unchanged | RS-19; RS-21; §11 |

## 6. Schema design basis

**Decision.** The GraphQL schema mirrors Autodesk's AEC Data Model conventions where they exist, so queries read alike against the local live graph and Autodesk's cloud API: list fields that return `results` plus cursor pagination, named references from an element to related elements with reverse lookups, and a `filter` argument. It takes RevitMCPGraphQL's type inventory as a checklist of what to cover. It adds what neither has: edges as fields that resolve to objects (not ids), linked models with their transforms, MEP connectors and systems, and cross-model spatial overlap. Round 1's vocabulary decision stands for naming those fields and types: Speckle relation names (connects-to, hosted-on, in-room, on-level, in-system, bounds, in-model), the ASHRAE 223P shape for MEP connectivity (equipment, connection point, connection, system membership, with the Revit connector as the connection point), BOT's spatial core (site, building, storey, space; contains; adjacent), and the IFC 4.3 class as a property; identity is a document key plus the Revit UniqueId (RS-18 §A1, §A3, §A5, §A8; https://docs.speckle.systems/developers/object-model/relations.md ; https://w3c-lbd-cg.github.io/bot/).

**AEC Data Model conventions (RS-22 Part B).** Every list is `{ results: [T], pagination { cursor pageSize } }`, some with `totalCount`; collection fields take `filter: <X>FilterInput` and `pagination: PaginationInput { cursor, limit }`; relationships are named references (`references`, whose value is itself an `Element`) with reverse lookup `referencedBy(name:)`; page limits for Elements are 50 by default and 500 maximum (RS-22 §B1-§B3, §B6, https://aps.autodesk.com/llms-graphql.txt , https://aps.autodesk.com/en/docs/aecdatamodel/v1/). Only "Type" and "Level" were seen as reference names; a complete list is UNVERIFIED (RS-22 §B2). The AEC Data Model is a convention source, not the store: its Known Limitations page says "Linked Revit Models are currently not supported." (RS-22 §B4), and it is a cloud API over models hosted on Autodesk Construction Cloud (RS-18 §A7; RS-22 §B1).

**RevitMCPGraphQL is not adopted as code or architecture.** Summary of RS-22 Part A, each finding against the constraint it conflicts with (§3):

| Finding (RS-22) | Conflicts with |
|---|---|
| GraphQL.NET, Newtonsoft, ASP.NET Core packages, NPOI, CommunityToolkit.Mvvm and RevitLookup loaded inside Revit by an assembly-resolve handler (§A2) | Revit API only inside Revit; zero-dependency kernel |
| `HttpListener` on localhost/127.0.0.1 with no authentication, Origin or Host check, or token (§A3) | The harness's token-checked loopback transports |
| Modal dialogs on start, stop and error (§A3) | No dialogs in code inside Revit |
| 11 mutations, including element deletion, parameter writes and Excel file I/O with a caller-supplied path, with no gate (§A4, §A7) | Read-only LLM surface; the human-opened transaction gate |
| Every resolver makes its own blocking round trip to Revit's UI thread, with no timeout on the wait (§A3) | GraphQL engine outside Revit over extracted data |
| Relationships returned as ids only, so the client must issue a second request (§A5) | Edges as object-valued fields |
| No MEP connector or system coverage; no link transform, so link geometry stays in link coordinates (§A5) | Coverage of MEP connectivity and linked models |
| Parameters as strings only (§A5) | Typed properties |
| `limit` applied after materialising every element; no offset, cursor or byte cap (§A6) | The 16 KB tool-result cap |
| An invalid or unloaded link id in `documentId` silently falls back to the host document (§A5) | Correct cross-model identity |
| Licence stated only as a README line ("MIT"); no LICENSE file, GitHub reports `"license": null`; description "Just is the project hackathon on weekend" (§A1) | Existing, proven technology |

What it does contribute is a list of types worth covering (documents, categories, elements, element types, families, levels, rooms, views, materials, links, worksets, phases, sheets, schedules, grids, warnings, project information) and a model-health summary query (RS-22 §A4, §A8).

**Illustrative SDL.** The excerpt below is copied from `RS-24-graphql-graph-bakeoff/schema.graphql`. It is the benchmark's schema, not the final design: it uses a `first` argument with `{ totalCount results }` and no cursor, where the design uses the AEC Data Model `pagination` input (`cursor`, `limit`, capped at 500) and `results` plus `pagination { cursor pageSize }`; its link type also has no transform.

```graphql
type Connector {
  uid: String! @cost(weight: "10")
  document: String! @cost(weight: "10")
  name: String! @cost(weight: "10")
  owner: Element @cost(weight: "10")
  connectedTo(first: Int! = 50): ConnectorPage!
    @listSize(
      assumedSize: 500
      slicingArguments: ["first"]
      sizedFields: ["results"]
      requireOneSlicingArgument: false
    )
    @cost(weight: "10")
}

type ConnectorPage {
  totalCount: Int! @cost(weight: "10")
  results: [Connector!]! @cost(weight: "10")
}

type LinkInstance {
  uid: String! @cost(weight: "10")
  document: String! @cost(weight: "10")
  name: String! @cost(weight: "10")
  category: String! @cost(weight: "10")
  linkedDocument: Document @cost(weight: "10")
}

type OverlapPair {
  element: Element! @cost(weight: "10")
  other: Element! @cost(weight: "10")
}
```

The same file defines the trace as `connectedElements(maxDepth: Int!, first: Int! = 50): ElementPage!` on `Element`, and cross-model overlap as a root field `overlaps(levelDocument, levelUid, category, otherDocument, otherCategory, first)`, the dedicated-field pattern RS-23 §C4 describes for joins GraphQL nesting cannot express.

## 7. Graph lifetime

**Decision.** Unchanged in substance from revision 1. The live Revit session is the truth, and the graph is a session-scoped copy of it, now held in memory: rebuilt from Core's batch files when a document opens and kept current from document-change deltas. The binary snapshot exists so that restarting the MCP server process does not require a fresh extraction; it is not for reuse across Revit sessions. Cross-session reuse stays deferred to stage 2's measurement of in-Revit extraction time, and if adopted it sits behind a document-version check whose Revit API is UNVERIFIED and will be researched in stage 2.

**Evidence.** The store side is not the bottleneck: the in-memory load took 2,226.28 ms median, a delta 37.7 ms, and a restart from the snapshot reached its first answer in 2,151.58 ms (§5.2). Extraction time inside Revit was not measured in either round, so whether a rebuild on every open is fast enough remains the main open question for stage 2.

## 8. Retrieval for external knowledge

**Decision.** Stage 3's retrieval approach still does not constrain stage 2. The model graph is deterministic: extracted from the Revit database, not from text, with no LLM extraction. One consequence changed from revision 1: the in-memory graph has no full-text or vector search, so external-knowledge storage and search is a separate component chosen in the stage 3 spec. It is joined to the model graph by deterministic keys (category, classification code, IFC class, parameter name) and exposed through the same GraphQL schema as additional types. A Python framework is adopted only if stage 3 needs LLM entity extraction from documents.

**Evidence (round 1, unchanged).**

- No surveyed framework has a .NET path; GraphRAG, LightRAG, Graphiti, LlamaIndex, neo4j-graphrag and Cognee are all Python (RS-20 Part A table and "Not verified"). The one .NET-native candidate, Microsoft Kernel Memory, is "an archived research project" and is vector memory, not a graph (RS-20 §A7).
- Microsoft GraphRAG: "This project is largely in maintenance mode, and won't be accepting new PRs or implementing new features" (https://raw.githubusercontent.com/microsoft/graphrag/main/README.md), and "We estimate graph extraction to constitute roughly 75% of indexing cost" (https://raw.githubusercontent.com/microsoft/graphrag/main/docs/index/methods.md) (RS-20 §A1). Third-party work reports that "GraphRAG frequently underperforms vanilla RAG on many real-world tasks" (https://arxiv.org/abs/2506.05690, RS-20 §A1).
- Frameworks that can ingest an existing structured graph (RS-20 §A1-§A6): GraphRAG "Bring Your Own Graph" (the community-report step still calls an LLM); LightRAG `insert_custom_kg` ("does not extract"; an embedder is still needed); LlamaIndex PropertyGraphIndex `upsert_nodes`/`upsert_relations` with chunks linked by id; neo4j-graphrag retrievers, which require a populated Neo4j; Graphiti `add_triplet` and Cognee `add_data_points` are partial or UNVERIFIED.
- Hot Chocolate can expose such a component as further Query fields beside the model graph's types (§4); whether a stage 3 component needs its own process is for the stage 3 spec.

## 9. Exposing the graph over MCP

**Decision.** Two tools form the baseline: one returns the schema as SDL, sliceable by type so each answer fits the 16 KB cap, and one executes a GraphQL document with variables. A small graph-summary resource is offered for session start. Frequently used operations may later be added as named, parameterised tools. There is no free-form SQL or Cypher tool at all. List fields follow the AEC Data Model convention: a `pagination` input with `cursor` and `limit`, capped at 500, and results returning `results` plus `pagination { cursor pageSize }` (with a total count), rather than truncating silently. The benchmark's schema used a `first` argument instead; that is one of the places the benchmark schema is not the final design.

**Evidence.**

- **The two-tool shape is established.** `mcp-graphql` exposes `introspect-schema` and `query-graphql`, with mutations disabled by default; Apollo MCP Server offers `introspect`, `search`, `validate` and `execute`, with `mutation_mode` defaulting to `"none"` and an `introspect.minify` option "to reduce context window usage" (RS-23 §D2, https://raw.githubusercontent.com/blurrah/mcp-graphql/main/README.md , https://raw.githubusercontent.com/apollographql/apollo-mcp-server/main/docs/source/config-file.mdx). Apollo's `execute` does not validate documents itself, so depth and cost limits must live on the GraphQL server (RS-23 §D2), which §4 provides.
- **Named tools later.** Apollo exposes persisted operations as MCP tools, and Hot Chocolate supports trusted documents, a mode that executes only pre-registered operations (RS-23 §A1, §D2, https://chillicream.com/docs/hotchocolate/performance/trusted-documents). Hot Chocolate also ships an MCP adapter whose tools are predefined operations; "The adapter does not ship tools or prompts of its own" (https://chillicream.com/docs/hotchocolate/adapters/mcp, RS-23 §A1).
- **Why no SQL or Cypher tool (history).** Revision 1 planned a read-only SQL escape hatch over SQLite. Round 1 found that a `Mode=ReadOnly` connection on `Microsoft.Data.Sqlite` 10.0.15 / SQLite 3.53.3 refused data writes, `ATTACH`, writing pragmas and `load_extension`, but accepted `VACUUM INTO` and wrote a full copy of the database to a new file (RS-21 README, "Addendum 2026-12-03"; https://sqlite.org/lang_vacuum.html). With no free-form query language reachable from the LLM-facing surface, that problem is removed rather than mitigated; the only LLM-reachable language is a Query-only GraphQL schema whose refusals were measured (§5.3).
- **Free-form query accuracy is limited, and budgets matter.** Zero-shot text-to-Cypher execution accuracy across 10 LLMs ranged from 26.21% to 76.75% (https://aclanthology.org/2025.emnlp-industry.133.pdf, RS-20 §B2); schema pruning cut p95 prompt length to about one-sixth (https://neo4j.com/blog/developer/schema-representation-in-text2cypher/, RS-20 §B2), which supports slicing the SDL by type. "Truncated tool outputs" lowered accuracy on larger IFC models (RS-18 §B2), and Anthropic advises "If you choose to truncate responses, be sure to steer agents with helpful instructions" (https://www.anthropic.com/engineering/writing-tools-for-agents, RS-20 §B4), hence the total count and cursor. Autodesk's own Elements page limit is also 500 (RS-22 §B3).
- **Annotations are advisory.** "clients **MUST** consider tool annotations to be untrusted unless they come from trusted servers" (https://raw.githubusercontent.com/modelcontextprotocol/modelcontextprotocol/main/docs/specification/2026-07-28/server/tools.mdx, RS-20 §B3), so read-only safety rests on the schema having no Mutation type, not on hints.
- **Tools versus resources.** Tools are "model-controlled" and resources "application-driven" (RS-20 §B3), so anything the model calls itself is a tool and the session-start summary is a resource.
- **Introspection.** OWASP advises disabling introspection in production; an MCP layer can serve the schema itself instead (RS-23 §D3). RS-24 left introspection on.

## 10. Consequences for stage 2

1. **Hot Chocolate in the MCP project only.** `HotChocolate` (not `HotChocolate.AspNetCore`, whose Nitro dependency has unread licence terms, RS-23 §A1) is referenced by `src/RvtDevHarness.Mcp` only, never by the shim, Core or any code loaded into Revit. Register `AddCostAnalyzer()` explicitly (§4).
2. **Store interface and batch-file contract.** Keep the benchmark's store interface (`Model.cs`, `IGraphBackend`) extended with a cancellation token on every call, which it lacks today: bulk load from batch files, apply a delta, and the read operations the resolvers need, with writes reachable from no GraphQL field. Core writes neutral per-kind node files and per-(edge kind, from kind, to kind) edge files, as RS-24's `Batch.cs` derived; the store is always rebuildable from them.
3. **A new net8 library for the graph.** The in-memory graph plus its binary snapshot become a net8 library referenced by the MCP project: node tables by id and by (document key, UniqueId), per-edge-kind adjacency in both directions, a spatial grid, a reader-writer lock for deltas. RS-24's `MemStore.cs` is the prototype, not production code.
4. **Which process owns the graph.** The MCP server process holds the graph. Stage 2 must decide how the standalone CLI reaches it: through the server process, or by loading a snapshot of its own.
5. **Vocabulary.** Define node kinds (at least document, link instance, level, room/space, system, element type, element, connector) and edge kinds named per §6. RS-21/RS-24 edge names (`CONNECTED_TO`, `HOSTED_BY`, `MEMBER_OF`, `LINKS`) were benchmark placeholders. Node properties include document key, UniqueId, category, IFC 4.3 class and a bounding box in shared coordinates; link instances carry their transform.
6. **Limits to calibrate.** Depth, cost (`MaxFieldCost`/`MaxTypeCost`, `@cost`, `@listSize`), pagination `limit` maximum 500 and execution timeout must be set from the real schema's operations: RS-24's G4 alone cost 103,700 (§4). Decide whether introspection stays on behind the schema tool.
7. **Per-request read consistency.** Each GraphQL request must read one consistent version of the graph (for example by holding one read lock for the whole request or by versioned snapshots); the benchmark prototype locks per backend call and does not provide this.
8. **Cancellation in resolvers.** Every resolver and store call takes the request's cancellation token and checks it inside long loops (trace, overlap), because the executor's timeout does not stop running work (§4).
9. **Things stage 2 must measure:** in-Revit extraction time on real models; real model sizes (node, edge and link counts) and the graph's memory at those sizes; snapshot load time at those sizes; and LLM accuracy writing GraphQL against this schema, which no source has measured (§4).
10. **Research before code:** the Revit API for document-change deltas, link transforms and a document-version check, through the `revit-api` skill.

## 11. Round 1 record

Round 1 measured storage engines through their own query languages, not through GraphQL. Its results stand as measured; the SQLite selection they supported is superseded by this revision (§1).

From `RS-21-store-bakeoff/results.csv`; milliseconds, median / max of 5 timed runs after 1 warm-up (M1: 3 runs, no warm-up). Every store returned the same row counts.

| Measure | LadybugDB 0.22.3 | DuckDB 1.5.6 (DuckDB.NET 1.5.6.1) | SQLite 3.53.3 (Microsoft.Data.Sqlite 10.0.15) | Rows |
|---|---:|---:|---:|---|
| M1 load + index | 3535.8 / 3563.96 | 4503.69 / 4561.53 | 10076.24 / 10239.92 | 463379/1206659 |
| M1 size on disk | 68.2 MiB | 102.0 MiB | 201.7 MiB (with R*Tree) | |
| M2 delta, 1,000 elements | 546.13 / 3437.84 | 137.03 / 142.81 | 369.19 / 392.53 | 4629 |
| M3 point lookup by (doc, uid) | 176.96 / 187.61 | 6.72 / 7.41 | 0.07 / 0.08 | 1 |
| M4 1-3 hop outgoing walk | 10.84 / 13.15 | 4.47 / 5.02 | 0.1 / 0.12 | 7 |
| M5 system trace, any depth | 209.9 / 226.05 | 323.35 / 345.83 | 55.01 / 55.23 | 496 |
| M6 aggregate by room and category | 110.25 / 117.06 | 20.65 / 22.07 | 22.67 / 24.58 | 442/17206 |
| M7 host ducts x linked framing bbox join | 111.11 / 123.64 | 27.45 / 30.46 | 156.54 / 157.14 | 15225 |
| M8 new process, open read-only, M3, exit | 400.1 / 421.22 | 123.59 / 127.78 | 93.39 / 95.57 | 1 |
| M9 write refused when read-only? | refused; `COPY TO` file write ACCEPTED | refused; `COPY TO` refused | refused; `ATTACH` refused (`VACUUM INTO` ACCEPTED in the addendum) | |

DuckPGQ's full-size trace timed out at 600 s and crashed after upserts; Neo4j was not run in round 1 (no Java or Docker). Round 1's queries and indexes were not like-for-like (SQLite had covering edge indexes and a different trace shape; DuckDB was untuned), and row checks compared counts only (RS-21 README).

Round 1 matrix, final corrected totals (scores 1-5, weights in brackets):

| Criterion (weight) | SQLite | DuckDB | LadybugDB | Neo4j Community |
|---|---|---|---|---|
| Proven and healthy (20) | 5 | 4 | 2 | 5 |
| Measured performance (20) | 4 | 4 | 3 | 3 (not measured) |
| .NET 8 / Windows integration and deployment (15) | 5 | 4 | 2 | 2 |
| Read-only enforcement (15) | 4 | 5 | 2 | 2 |
| Query language ease for an LLM (10) | 3 | 3 | 5 | 5 |
| Stage 3 extras: full text, vectors (10) | 4 | 3 | 4 | 5 |
| Access from two processes (10) | 5 | 2 | 2 | 4 |
| Weighted total | 4.35 | 3.75 | 2.70 | 3.60 |

Read-only probe finding: through `Mode=ReadOnly` on `Microsoft.Data.Sqlite` 10.0.15 / SQLite 3.53.3, the INSERT (`SQLite Error 8`), `ATTACH` with and without `?mode=rwc` (`SQLite Error 14`), `PRAGMA journal_mode=DELETE` (`SQLite Error 10`), `PRAGMA user_version=7` (`SQLite Error 8`) and `load_extension` (`SQLite Error 1: 'not authorized'.`) were refused, but `VACUUM INTO` was accepted and wrote a new database file (RS-21 README, "Addendum 2026-12-03"; https://sqlite.org/lang_vacuum.html). DuckDB's locked configuration refused the data write, the `COPY ... TO` file write and the configuration change; LadybugDB's read-only mode let `COPY TO` write a file ("not a filesystem sandbox", RS-19 §A4).

## 12. Risks and limits of this evidence

- **Synthetic data, one shape.** Both rounds used the same generated graph (463,379 nodes, 1,206,659 edges; three documents in one coordinate frame), not an extracted model; real category mixes, system sizes, link counts and memory may differ.
- **One machine, warm cache, one run.** A 24-core Threadripper with 63.9 GB RAM; medians of 5; no repeat across reboots; background load not controlled (RS-21 and RS-24 READMEs).
- **In-memory is bespoke for these operations.** Its lead on G4-G7 partly reflects code written for exactly those queries and a purpose-built grid (§5.4) sized to the synthetic data: 41 cells of 5 m cover 0-205 m and anything outside is clamped to the edge cells (`MemStore.cs`), so its overlap timing would not carry over to a real site extent without a different index; new query shapes will be new code, not free.
- **Neo4j untuned.** Two Neo4j results are timeouts of untuned Cypher with default heap and page cache; tuning was not attempted (§5.6). The two databases' queries differ only in the shortest-path syntax, but the trace was also a harder problem on them: both ran an undirected shortest-path search to every candidate endpoint with an upper bound of 9,000 hops (`Neo4jStore.cs`, `LadybugStore.cs`), while the in-memory store ran a directed, depth-bounded breadth-first search (`MemStore.cs`). Neo4j's failure to finish the trace within 30 s therefore reflects this query formulation as well as the engine.
- **Unequal indexes and topology.** LadybugDB had only primary keys, Neo4j one extra range index, in-memory a grid; Neo4j ran out of process over Bolt (§5.4).
- **G10 is narrow.** G10 detects only within-call tearing. No backend in the benchmark gives a per-request snapshot. Throughput mostly reflects G4 latency.
- **GraphQL accuracy unmeasured.** No LLM wrote GraphQL against this schema, and no published benchmark covers text-to-GraphQL on realistic schemas (RS-23 §D1).
- **Timeout semantics.** The executor timeout did not stop backend work; correctness of cancellation now depends on resolver code (§4).
- **Owner's reading pending.** The selection depends on the orchestrator's reading of "graph-based" (§3); a different reading reopens SQLite under GraphQL, unmeasured.
- **Static review only.** RS-22 read RevitMCPGraphQL's source without building or running it; runtime behaviour of its mismatches is inferred (RS-22, "Not verified").
- **AEC Data Model snapshot age.** RS-22's type shapes come from an introspection snapshot older than the live docs (RS-22 Part B).
- **Small LLM-over-BIM studies** (60, 28 and 30 questions; RS-18 §B2) and no independent 2025-2026 multi-hop benchmark at this scale (RS-19).
- **Licences.** GPL, AGPL, SSPL and BSL effects were not reviewed by counsel (RS-19).

## 13. Unverified register

| # | Item | Source | Decision touched |
|---|---|---|---|
| 1 | ASHRAE 223 publication status; licence of `223p.ttl` and the open223 repos | RS-18 §A5 | Q3 (connectivity shape) |
| 2 | Whether Speckle's `applicationId` equals the Revit UniqueId | RS-18 §A8 | Q3 identity |
| 3 | IFC 5 relationship model, timeline and licence | RS-18 §A1 | Q3 IFC class property |
| 4 | How Revit derives IFC GUIDs from UniqueId | RS-18 "Not verified" | Q3, stage 3 keys |
| 5 | Whether any schema besides Speckle stores link transforms as edge attributes | RS-18 §B3 | Q3 link transform |
| 6 | Primary documents for ASK-BIM and the Avgoren thesis; per-category accuracy in arXiv 2504.16813 | RS-18 §B2 | Q3 (no objectified relations) |
| 7 | CypherBench numbers; any direct text-to-SPARQL vs text-to-Cypher comparison; current text-to-SPARQL accuracy | RS-18 §B2; RS-20 §B2 | Q3 (RDF-first rejection) |
| 8 | AEC Data Model: full reference-name list, MEP/connector/host references, a fixed depth limit, `totalCount` population rules, snapshot age | RS-22 §B2-§B4 | Q3 conventions |
| 9 | How an AEC Data Model link instance relates to its source element group | RS-22 §B4 | Q3 |
| 10 | RevitMCPGraphQL runtime behaviour (nothing built or run), maintainer identity (GraphBIM vs chuongmep), releases | RS-22 §A1, "Not verified" | Q3 (not adopted) |
| 11 | A documented bounding-box-overlap convention in GraphQL libraries | RS-23 §C4 | Q3 `overlaps` field |
| 12 | Text-to-GraphQL accuracy on realistic schemas (only text2ql, 50-query samples) | RS-23 §D1 | Q1, Q6 |
| 13 | Whether resolvers that honour the abort token stop at the execution timeout (only the ignoring case was measured) | RS-24 README, G11 item 2 | Q1 cancellation |
| 14 | `ChilliCream.Nitro.App` licence terms (pulled in by `HotChocolate.AspNetCore` only) | RS-23 §A1 | Q1 package choice |
| 15 | Hot Chocolate persisted-operation and server-batching details; `nodes` batch-limit value; offset paging in v16 | RS-23 §A1, §D3 | Q1 limits, Q6 named tools |
| 16 | OWASP alias-abuse wording (section located, not quoted) | RS-23 §D3 | Q1 limits |
| 17 | In-memory graph memory, load and snapshot time at real model sizes | RS-24 (synthetic only); RS-23 §C1 | Q2 RAM cost |
| 18 | Neo4j G5 trace and G7 overlap with tuned Cypher, range/point indexes or APOC | RS-24 README | Q2 runner-up, matrix performance row |
| 19 | Cause of the Neo4j JVM working-set drop from 3.1 GB to 1.1 GB | RS-24 README, "Fairness" | Q2 runner-up footprint |
| 20 | Neo4j CE read-only database setting and enforcement | RS-19 §A1 | Q2 matrix read-only row |
| 21 | Neo4j full-text and vector edition split (matrix stage 3 score 5) | RS-19 §A1 | Q2 matrix stage-3 row |
| 22 | LadybugDB spatial support, independent benchmark, .NET binding longevity | RS-19 §A4 | Q2 rejection |
| 23 | Dgraph read-only server mode, enterprise feature list and the 2023 Hypermode purchase (search-result summary only); Grafeo `ReadOnly` role against GraphQL mutations; TerminusDB read-only mode and .NET client | RS-23 §B1, §B3, §B4 | Q2 rejections |
| 24 | Completeness of the managed .NET graph-library list | RS-23 §C2 | Q2 (bespoke store) |
| 25 | Legal effect of GPL/AGPL/SSPL/BSL on distribution | RS-19 "Not verified"; RS-23 §B5 | Q2 runner-up and rejections |
| 26 | Independent multi-hop benchmarks at 100k-1M nodes | RS-19 "Independent benchmarks" | Q2 |
| 27 | Revit API for a document-version check | this report | Q4 |
| 28 | In-Revit extraction time and real model sizes | RS-21, RS-24 (not measured) | Q4 baseline, Q2 |
| 29 | A .NET client or port of any surveyed retrieval framework | RS-20 "Not verified" | Q5 |
| 30 | Graphiti `add_triplet` LLM-free; Cognee `add_data_points` API; GraphRAG v3 incremental update | RS-20 §A1, §A3, §A6 | Q5 candidates |
| 31 | Whether community summaries help over a deterministic engineering graph | RS-20 §B4 | Q5 |
| 32 | Templated vs free-form tool accuracy; effect of a repair loop | RS-20 §B2 | Q6 named tools |
| 33 | Result-size limits in Apollo MCP Server and mcp-graphql | RS-23 §D2 | Q6 prior art |
| 34 | MCP security best-practices page; an MCP provenance-tagging convention | RS-20 §B5 | Q6 |
| 35 | Which MCP protocol revision the repo's C# SDK negotiates | RS-20 §B3 | Q6 |
| 36 | Per-request read consistency of the in-memory graph under concurrent deltas (G10 detects only within-call tearing) | RS-24 README; `MemStore.cs` | Q2 matrix reads-beside-a-writer row; stage 2 |

## 14. Sources

Evidence files (repo-relative):

- `.claude/worklog/research/RS-18-building-graph-schemas.md`
- `.claude/worklog/research/RS-19-graph-stores.md`
- `.claude/worklog/research/RS-20-graph-retrieval-and-mcp-grounding.md`
- `.claude/worklog/research/RS-21-store-bakeoff/README.md` (including "Addendum 2026-12-03"), `results.csv`, adapter sources
- `.claude/worklog/research/RS-22-revitmcpgraphql-and-aec-graphql.md`
- `.claude/worklog/research/RS-23-graphql-engines-and-graph-stores.md`
- `.claude/worklog/research/RS-24-graphql-graph-bakeoff/README.md`, `results.csv`, `schema.graphql`, `ops/*.graphql`, `Schema.cs`, `MemStore.cs`, `Model.cs`, `Batch.cs`
- Repo files: `src/RvtDevHarness.Mcp/CliToolRunner.cs` (16 KB cap), `CLAUDE.md` (harness constraints)

Key external sources (copied from the fact sheets):

- Hot Chocolate: https://api.nuget.org/v3-flatcontainer/hotchocolate/16.8.0/hotchocolate.nuspec ; https://raw.githubusercontent.com/ChilliCream/graphql-platform/main/LICENSE ; https://chillicream.com/docs/hotchocolate/security/request-limits ; https://chillicream.com/docs/hotchocolate/security/cost-analysis ; https://chillicream.com/docs/hotchocolate/fetching-data/pagination ; https://chillicream.com/docs/hotchocolate/performance/trusted-documents ; https://chillicream.com/docs/hotchocolate/adapters/mcp
- GraphQL spec: https://spec.graphql.org/October2021/#sec-Schema ; recursion proposals https://github.com/graphql/graphql-spec/issues/237 , https://github.com/graphql/graphql-spec/issues/929
- GraphQL.NET: https://raw.githubusercontent.com/graphql-dotnet/graphql-dotnet/master/src/GraphQL/Types/ISchema.cs
- OWASP GraphQL cheat sheet: https://raw.githubusercontent.com/OWASP/CheatSheetSeries/master/cheatsheets/GraphQL_Cheat_Sheet.md
- GraphQL MCP servers: https://raw.githubusercontent.com/apollographql/apollo-mcp-server/main/README.md ; https://raw.githubusercontent.com/blurrah/mcp-graphql/main/README.md
- text2ql: https://arxiv.org/abs/2609.02115 ; Text2GraphQuery-Bench: https://arxiv.org/abs/2602.11745
- Dgraph: https://raw.githubusercontent.com/dgraph-io/dgraph/main/README.md ; https://www.istaridigital.com/resources/istari-acquires-dgraph ; Neo4j GraphQL Library: https://raw.githubusercontent.com/neo4j/docs-graphql/7.x/modules/ROOT/pages/index.adoc ; Grafeo GraphQL vs GQL: https://raw.githubusercontent.com/GrafeoDB/grafeo/main/docs/model-and-query/comparisons/graphql-vs-gql.md ; TerminusDB: https://raw.githubusercontent.com/terminusdb/terminusdb/main/README.md ; ArangoDB licence: https://raw.githubusercontent.com/arangodb/arangodb/devel/LICENSE
- RevitMCPGraphQL: https://github.com/GraphBIM/RevitMCPGraphQL ; https://api.github.com/repos/GraphBIM/RevitMCPGraphQL
- Autodesk AEC Data Model: https://aps.autodesk.com/en/docs/aecdatamodel/v1/ ; https://aps.autodesk.com/llms-graphql.txt
- Neo4j editions and licence: https://neo4j.com/docs/operations-manual/current/introduction/ ; Neo4j download used by RS-24: https://dist.neo4j.org/neo4j-community-2026.10.2-windows.zip
- LadybugDB: https://raw.githubusercontent.com/LadybugDB/ladybug-docs/main/src/content/docs/concurrency.md ; https://raw.githubusercontent.com/LadybugDB/ladybug-dotnet/main/README.md ; Kuzu archive: https://raw.githubusercontent.com/kuzudb/kuzu/master/README.md
- Vocabulary: IFC 4.3 https://github.com/buildingSMART/IFC4.3.x-development/tree/master/docs/schemas ; BOT https://w3c-lbd-cg.github.io/bot/ ; ASHRAE 223P https://raw.githubusercontent.com/open223/defs.open223.info/main/ontologies/223p.ttl ; Speckle https://docs.speckle.systems/developers/object-model/relations.md
- SQLite (round 1): https://sqlite.org/lang_vacuum.html ; https://sqlite.org/wal.html
- Retrieval frameworks: https://raw.githubusercontent.com/microsoft/graphrag/main/README.md ; https://raw.githubusercontent.com/microsoft/graphrag/main/docs/index/methods.md ; https://arxiv.org/abs/2506.05690
- Text-to-query and tool design: https://aclanthology.org/2025.emnlp-industry.133.pdf ; https://neo4j.com/blog/developer/schema-representation-in-text2cypher/ ; https://www.anthropic.com/engineering/writing-tools-for-agents
- MCP tools spec (2026-07-28): https://raw.githubusercontent.com/modelcontextprotocol/modelcontextprotocol/main/docs/specification/2026-07-28/server/tools.mdx
