# RS-24: GraphQL over three graph backends (bake-off round 2)

A throwaway .NET 8 benchmark. It runs the same GraphQL operations, in-process through Hot Chocolate (no HTTP), against
three backends that each hold the same synthetic Revit-shaped graph:

1. `inmemory`: a managed property graph (arrays and dictionaries, per-edge-kind adjacency lists, a 5 m grid index for
   bounding boxes, one `ReaderWriterLockSlim` for deltas).
2. `ladybug`: LadybugDB through its .NET binding, with one node table per kind (primary key `key` = `doc:uid`) and one
   rel table per edge kind. All reads are Cypher, including `SHORTEST` for the trace.
3. `neo4j`: Neo4j Community from the portable zip, run as a console JVM out of the work folder and reached over Bolt
   with the official .NET driver.

Round 1 (`RS-21-store-bakeoff`) measured storage engines directly. This round puts the GraphQL layer in front of them
and adds Neo4j.

## Machine

- CPU: AMD Ryzen Threadripper 3960X 24-Core Processor; RAM: 63.9 GB; disks: NVMe/SATA SSDs.
- OS: Windows 11 Home, build 26300.
- .NET: SDK 8.0.428 (pinned by `global.json`). The app targets `net8.0`, `win-x64`, framework-dependent, Release build.
- Java (Neo4j only): Eclipse Temurin JDK 21.0.13.1+2, portable zip, `JAVA_HOME` set per process only.
- Nothing was installed system-wide: no service, no PATH change, no admin rights.

## Packages and native dependencies

| Package | Version | Notes |
|---|---|---|
| HotChocolate | 16.8.0 | meta-package (core execution, types, DataLoader, cost analysis). No ASP.NET Core server. |
| LadybugDB / LadybugDB.Native.win-x64 | 0.22.3 | The native `lbug_shared.dll` needs `libcrypto-3-x64.dll` and `libssl-3-x64.dll`. The csproj copies them from Git for Windows (`%ProgramFiles%\Git\ucrt64\bin`), as in round 1. |
| Neo4j.Driver | 6.5.1 | Pure managed. |
| Neo4j Community | 2026.10.2 | Windows zip, plus the JDK above. |

Lines of code (non-blank, non-comment-only):

| File | Lines | Contents |
|---|---|---|
| `MemStore.cs` | 308 | in-memory adapter: graph, grid index, BFS, delta, binary snapshot |
| `LadybugStore.cs` | 174 | Ladybug adapter |
| `Neo4jStore.cs` | 231 | Neo4j adapter (147) plus server lifecycle (80: launch, readiness, kill, wipe) |
| `Schema.cs` | 308 | the GraphQL schema, shared by all backends |
| `Model.cs`, `Batch.cs` | 69 + 116 | backend interface, records, batch-file split |
| `Program.cs` | 470 | orchestrator, bench child, cold child, fingerprints, assertions, CSV |
| `DataGen.cs` | 397 | round 1's generator, copied unchanged |

## Rerun

All commands run from the work folder (`bakeoff2\`). The files in `RS-24-graphql-graph-bakeoff\` are the sources and
results only. To rerun, copy them into an empty folder and restore the pieces below.

1. **.NET:** copy `global.json` (SDK 8.0.428) and a `nuget.config` from round 1 if you want the same pinning.
   `dotnet build -c Release` restores the 4 packages from nuget.org.
2. **Data:** put round 1's `data\full` and `data\smoke` folders (seed 20261203) under `data\`. If `meta.json` is missing,
   the program regenerates them with round 1's generator. The per-kind batch files are derived into `data\<set>\batch\`
   on first use.
3. **Neo4j (only for the `neo4j` backend):**
   - Download https://dist.neo4j.org/neo4j-community-2026.10.2-windows.zip
     (sha256 `f12f4b32e3db816faae8e833e2d53a7f23393b286e3170c8ee5cfab6893d1d9c`) and extract it to
     `neo4j\neo4j-community-2026.10.2\`.
   - Download https://github.com/adoptium/temurin21-binaries/releases/download/jdk-21.0.13.1%2B2/OpenJDK21U-jdk_x64_windows_hotspot_21.0.13.1_2.zip
     (sha256 `bbebea1469996b276683c9299c227b294f85c847039c82633218186a4ad4fbf2`) and extract it to
     `jdk\jdk-21.0.13.1+2\`.
   - Edit `conf\neo4j.conf` (diff against the shipped file):
     ```
     server.directories.import=<absolute path of bakeoff2\data, forward slashes>
     dbms.usage_report.enabled=false
     server.default_listen_address=127.0.0.1
     server.http.enabled=false
     server.fleet_discovery.enabled=false      # appended; otherwise it broadcasts discovery on 2 LAN interfaces
     dbms.fleet_manager.enabled=false          # appended
     ```
   - Set the throwaway password once, in a shell where only that process sees `JAVA_HOME`:
     `$env:JAVA_HOME="<work>\jdk\jdk-21.0.13.1+2"; neo4j\neo4j-community-2026.10.2\bin\neo4j-admin.bat dbms set-initial-password bakeoff-local-pw`
   - **Start/stop:** the benchmark starts and stops the server itself. It launches `java.exe` directly with the command
     line `bin\neo4j.bat console --verbose` prints: `-cp plugins\*;conf\*;lib\*`, every `server.jvm.additional` line of
     the conf, `-Dfile.encoding=UTF-8`, `org.neo4j.server.Neo4jCommunity --home-dir=... --config-dir=... --console-mode`.
     This gives it the PID to measure and kill. It stops the server with `Process.Kill(entireProcessTree: true)`; the
     orchestrator also kills any leftover PID recorded in `db\<set>\neo4j.pid`. To start it by hand instead:
     `$env:JAVA_HOME=...; neo4j\neo4j-community-2026.10.2\bin\neo4j.bat console` and stop it with Ctrl+C.
     Bolt listens on `127.0.0.1:7687` only. HTTP is disabled.
4. **Run:**
   ```
   dotnet build -c Release
   bin\Release\net8.0\win-x64\bakeoff2.exe run --smoke           # 48k nodes, about 4 min with Neo4j
   bin\Release\net8.0\win-x64\bakeoff2.exe run                   # full set, writes results.csv
   bin\Release\net8.0\win-x64\bakeoff2.exe run --backends inmemory,ladybug   # skip Neo4j
   ```
   The orchestrator spawns one `bench <backend>` child process per backend, so each backend's memory numbers are its
   own. Each child writes JSON lines; the orchestrator writes `results.csv` and checks the cross-backend assertions. It
   exits 0 only if every assertion passes.

## Data shape

Round 1's data, unchanged: seed 20261203, **463,379 nodes / 1,206,659 edges** (smoke set: 48,368 / 122,465). The
generator's CSVs are split once into per-kind node files and per-(rel, from-kind, to-kind) edge files (8 node files, 10
edge files). Every backend bulk-loads exactly those files. Node kinds: Element, ElementType, Level, Room, System,
Connector, LinkInstance, Document. Edge kinds: INSTANCE_OF, ON_LEVEL, IN_ROOM, HOSTED_BY, HAS_CONNECTOR, CONNECTED_TO,
IN_SYSTEM, LINKS_TO. There are 3 documents (`H` host, `L1` linked structure, `L2` linked plumbing) in one coordinate
frame; round 1's README describes the generator.

Delta (G2): 1,000 host Elements are upserted with a new type, name, parameters and box. All of their outgoing edges
(4,629) are deleted and re-inserted, in one transaction. The delta is idempotent, so every run applies the same change.

## Schema decisions

`schema.graphql` holds the printed SDL. In summary:

- **Query type only.** There is no Mutation or Subscription type. Writes (load, delta) use an internal C# interface
  that no GraphQL field reaches.
- **Identity:** a node is addressed by `(document, uid)`. Internally the key is `doc:uid` in every backend: Ladybug's
  primary key, a unique constraint per label in Neo4j, a dictionary key in memory.
- **Edges resolve to objects.**
  - Single-object edges (`type`, `level`, `room`, `host`, `owner`, `linkedDocument`) return the lowest-id neighbour.
  - List edges take `first` (default 50, maximum 500) and return `{ totalCount results }`, ordered by the generator's
    numeric id. That order is what makes results comparable across backends.
- **DataLoader batching.** Every edge field goes through one `BatchDataLoader` (`NeighborLoader`). It groups the keys
  requested in one execution step by edge field, so each edge field at one depth costs one backend call (an
  `UNWIND $keys` query in Ladybug/Neo4j, a loop over adjacency lists in memory). Hot Chocolate 16 removed the ad-hoc
  DataLoader extension methods, so the loader is a class. The `backend_queries` column counts backend calls per
  operation.
- **Dedicated fields:**
  - `Element.connectedElements(maxDepth, first)`: elements reachable over HAS_CONNECTOR/CONNECTED_TO, start excluded,
    cycle-safe. `maxDepth` counts element hops; the databases traverse `3 x maxDepth` edges.
  - `roomCategoryCounts(levelDocument, levelUid)`: elements per (room, category) on one level.
  - `overlaps(levelDocument, levelUid, category, otherDocument, otherCategory, first)`: bounding-box pairs, returns the
    pair count and the first page.
- **Limits:**
  - execution depth 12 (`AddMaxExecutionDepthRule`);
  - cost analysis (`AddCostAnalyzer`) with max field cost and max type cost of 1,000,000, enforced. Every list field
    declares `@listSize(slicingArguments: ["first"], sizedFields: ["results"])`, and `connectedElements` declares
    `@cost(weight: "100")`;
  - execution timeout 30 s (100 ms for the timeout probe);
  - `IncludeExceptionDetails = false`;
  - introspection left on (the Hot Chocolate default).

## Results (full set, `results.csv`)

Method: 1 warm-up, then 5 timed runs. Timing covers GraphQL execution plus JSON serialisation (`ToJson`). Columns:
- **rows** is the fingerprint: number of `uid` fields in the response, the sum of `totalCount`/`count` fields, and a hash
  of the sorted uid list.
- **backend queries** counts backend calls per operation.
- G1 is 3 runs with no warm-up. G2 is 1 warm-up plus 5 runs of the internal write path. G8 is 1 warm-up plus 5 new
  processes.

| backend | measure | median ms | max ms | rows | backend queries |
|---|---|---|---|---|---|
| inmemory | G1 bulk load | 2226.28 | 2521.16 | 463379/1206659 |  |
| inmemory | G3 point lookup | 0.3 | 1.87 | 1 uids/0 #c4b32271c518 | 1 |
| inmemory | G4 nested traversal | 3.41 | 3.9 | 59 uids/572 #c7cd1de825f5 | 10 |
| inmemory | G5 trace maxDepth 3000 | 6.27 | 14.46 | 497 uids/496 #ba0f7a4a2302 | 2 |
| inmemory | G5 trace maxDepth 5 | 0.46 | 0.48 | 25 uids/24 #37ec8a2bd4cb | 2 |
| inmemory | G6 roomCategoryCounts | 16.3 | 19.94 | 442 uids/17206 #8f8532e765c0 | 1 |
| inmemory | G7 overlaps | 23.15 | 25.98 | 100 uids/15225 #bad00f9431ee | 1 |
| inmemory | G2 delta | 37.7 | 73.86 | 4629 | 1 |
| inmemory | G8 cold start (batch files) | 3169.02 | 3233.42 | 1 uids/0 #c4b32271c518 |  |
| inmemory | G8 cold start (snapshot) | 2151.58 | 2207.91 | 1 uids/0 #c4b32271c518 |  |
| ladybug | G1 bulk load | 5222.36 | 5253.7 | 463379/1206659 |  |
| ladybug | G3 point lookup | 1.88 | 3.82 | 1 uids/0 #c4b32271c518 | 1 |
| ladybug | G4 nested traversal | 1324.07 | 1367.55 | 59 uids/572 #c7cd1de825f5 | 10 |
| ladybug | G5 trace maxDepth 3000 | 476.27 | 515.08 | 497 uids/496 #ba0f7a4a2302 | 2 |
| ladybug | G5 trace maxDepth 5 | 27.05 | 28.92 | 25 uids/24 #37ec8a2bd4cb | 2 |
| ladybug | G6 roomCategoryCounts | 59.6 | 69.9 | 442 uids/17206 #8f8532e765c0 | 1 |
| ladybug | G7 overlaps | 749.82 | 750.83 | 100 uids/15225 #bad00f9431ee | 2 |
| ladybug | G2 delta | 661.2 | 668.82 | 4629 | 8 |
| ladybug | G8 cold start | 823.25 | 832.89 | 1 uids/0 #c4b32271c518 |  |
| neo4j | G1 bulk load | 50313.85 | 50538.68 | 463379/1206659 |  |
| neo4j | G3 point lookup | 7.14 | 8.93 | 1 uids/0 #c4b32271c518 | 1 |
| neo4j | G4 nested traversal | 90.25 | 90.89 | 59 uids/572 #c7cd1de825f5 | 10 |
| neo4j | G5 trace maxDepth 3000 |  |  | not completed (30 s timeout) |  |
| neo4j | G5 trace maxDepth 5 | 16.29 | 16.8 | 25 uids/24 #37ec8a2bd4cb | 2 |
| neo4j | G6 roomCategoryCounts | 69.76 | 88.86 | 442 uids/17206 #8f8532e765c0 | 1 |
| neo4j | G7 overlaps |  |  | not completed (30 s timeout) |  |
| neo4j | G2 delta | 326.68 | 398.6 | 4629 | 8 |
| neo4j | G8 cold start | 791.02 | 811.7 | 1 uids/0 #c4b32271c518 |  |
| neo4j | G8 server start-up | 6454.61 | 6597.18 |  |  |

Memory (G9) and concurrency (G10):

| backend | G9 after load | G9 after G3-G7 | G10: 8 readers x G4 for 10 s plus 1 writer looping G2 |
|---|---|---|---|
| inmemory | working set 380.7 MiB (managed heap 302.4 MiB) | 414.9 MiB (heap 305.0 MiB) | 4,561 reads (456 ops/s), reader G4 median 9.8 ms / max 118.6 ms; writer 261 deltas, median 37.2 ms; 0 errors, 0 inconsistent reads |
| ladybug | working set 538.6 MiB (native; managed heap 0.6 MiB); 107.9 MiB on disk | 706.4 MiB | 16 reads (1.6 ops/s), reader G4 median 8,683 ms / max 9,272 ms; writer 2 deltas, median 8,446 ms; 0 errors, 0 inconsistent reads |
| neo4j | client 53.2 MiB; server JVM working set 3,070.7 MiB; 619.0 MiB on disk | client 89.5 MiB; server JVM 1,133.6 MiB | 1,558 reads (156 ops/s), reader G4 median 45.4 ms / max 204.7 ms; writer 30 deltas, median 323.7 ms; 0 errors, 0 inconsistent reads |

"Inconsistent" means a G4 read whose fingerprint differs from the steady-state G4 result. Because the delta is
idempotent, a torn read would show as a difference.

Cross-backend assertions in the full run all passed:
- G1/G2/G3/G4/G5 maxDepth 5/G6/G11 match on all 3 backends.
- G5 maxDepth 3000 (496 others, as expected) and G7 (15,225 pairs, as expected) match on in-memory and Ladybug.
- The full-JSON hash also matches wherever both sides completed.

## G11 safety probes (verbatim; identical on all 3 backends)

Hot Chocolate options in force:
- `AddGraphQL()` with Query type only;
- `AddMaxExecutionDepthRule(12)`;
- `AddCostAnalyzer()` plus `ModifyCostOptions(MaxFieldCost = 1,000,000, MaxTypeCost = 1,000,000, EnforceCostLimits = true)`;
- `ModifyRequestOptions(ExecutionTimeout = 30 s, IncludeExceptionDetails = false)`;
- introspection on (default);
- every list field has `@listSize(slicingArguments: ["first"], sizedFields: ["results"])`, and `connectedElements`
  has `@cost(weight: "100")`.

| Probe (ops file) | Outcome | Text |
|---|---|---|
| mutation document (`G11-mutation.graphql`) | refused | `This GraphQL schema does not support `Mutation` operations.` |
| introspect mutationType (`G11-introspect-mutation.graphql`) | accepted | `{"data":{"__schema":{"queryType":{"name":"Query"},"mutationType":null,"subscriptionType":null}}}` |
| depth 15 > 12 (`G11-depth.graphql`) | refused | `The GraphQL document has an execution depth of 15 which exceeds the max allowed execution depth of 12.` |
| cost over limit (`G11-cost.graphql`, nested `first: 500` x 4) | refused | `The maximum allowed field cost was exceeded. [HC0047]` |
| `first: 100000` (`G11-first.graphql`) | refused | `The maximum allowed field cost was exceeded. [HC0047]`. The cost analyzer refuses it before the resolver's own range check (`Argument 'first' must be between 1 and 500`) runs. |
| execution timeout (G3 through a backend wrapper that delays 1 s, executor timeout 100 ms) | refused after about 1,010 ms | `The request exceeded the configured timeout of `00:00:00.1000000`. [HC0045]` |

Two Hot Chocolate behaviours matter for a real server:
1. With plain `AddGraphQL()` (no ASP.NET Core server package), the cost analyzer is **not registered**.
   `ModifyCostOptions` alone has no effect, and `@cost`/`@listSize` fail schema build with "Unable to infer or resolve
   a schema type from the type reference `@CostDirective`" until `AddCostAnalyzer()` is added.
2. `ExecutionTimeout` does **not** interrupt a backend call that ignores `RequestAborted`. The probe answered after the
   full 1 s delay, not at 100 ms. In the first full run, a Neo4j trace query kept the request open for more than 30
   minutes (see below). The Neo4j adapter now sets a server-side transaction timeout of 30 s on reads.

## Not run / not completed

- **Neo4j G5 maxDepth 3000: not completed.** The query was `MATCH ANY SHORTEST (a)-[:HAS_CONNECTOR|CONNECTED_TO]-{1,9000}(b:Element)`.
  - Full run 1 (no server timeout): it ran on one core for more than 30 minutes, then I killed the run; its log is not
    kept in RS-24.
  - Full run 2: terminated by the 30 s transaction timeout (`ClientException: The transaction has been terminated. ...
    The transaction has not completed within the timeout specified at its start by the client.`).
  - On the smoke set (48k nodes) the same query takes 6.2 s.
  - Not tried, all unmeasured: APOC `apoc.path.subgraphNodes` (plugin not installed), a client-side breadth-first
    expansion over several round trips, a plain variable-length pattern.
- **Neo4j G7 overlaps: not completed** in 30 s, with the same termination message. The query is the natural cross
  MATCH with six bounding-box predicates, the same Cypher text Ladybug runs. It takes 3.3 s on the smoke set. Not tried
  (unmeasured): range or point indexes on the box columns, or a grid-cell property.
- Everything else ran on all 3 backends. The Neo4j timebox (about 60 minutes) was spent mainly on the hung run above.

## Findings (no winner)

1. All three backends serve the same schema with byte-identical JSON wherever they completed, behind about 175-230
   lines of adapter code each.
2. DataLoader batching holds everywhere: G4's nested traversal is 10 backend calls on every backend, whatever the
   fan-out.
3. In-memory answers every read in 0.3-23 ms; deltas take about 38 ms; G10 runs 456 reads/s next to a writer.
4. Ladybug: point lookup 1.9 ms, trace 476 ms, overlaps 750 ms. But the batched `UNWIND $keys ... MATCH` neighbour
   query makes G4 cost 1.3 s.
5. Ladybug under G10 drops to 1.6 reads/s and 8.4 s per delta: readers and the writer effectively serialise.
6. Neo4j: G3 7 ms, G4 90 ms, G6 70 ms, delta 327 ms; under G10 it keeps 156 reads/s next to a writer.
7. Neo4j did not finish the unbounded-endpoint `ANY SHORTEST` trace or the bounding-box cross join within 30 s at full
   scale. Both work on the smoke set.
8. Bulk load: in-memory 2.2 s, Ladybug 5.2 s, Neo4j 50 s (LOAD CSV IN TRANSACTIONS; plus 6.5 s server start).
9. Footprint after load: in-memory 381 MiB in-process; Ladybug 539 MiB in-process plus 108 MiB on disk; Neo4j JVM
   3.1 GB working set (default heap) plus 619 MiB on disk.
10. Cold start to the first answer: Ladybug 0.8 s; Neo4j 0.8 s with the server already up (6.5 s server start); in-memory
    2.2 s from the snapshot, 3.2 s from CSV.
11. Hot Chocolate guards: depth, cost and `first` limits refused all probes before any backend call. The timeout does
    not cancel backend work.
12. A Query-only schema refuses mutation documents. Introspection shows `mutationType: null`.

## Fairness

- **Same data, same files.** Every backend bulk-loads the same per-kind/per-edge batch files. The one-off split from
  round 1's CSVs (3.1 s) is excluded from G1.
- **Same query shapes.**
  - Ladybug and Neo4j run the same Cypher text for neighbours (`UNWIND $keys`), aggregate and overlaps; the trace
    differs only in the shortest-path syntax (`* SHORTEST 1..N` vs `ANY SHORTEST ... {1,N}`).
  - Both return flat rows, which .NET groups and slices to `first`, so `totalCount` is computed the same way.
  - None of this Cypher was tuned per engine. A tuned query, or an APOC call for Neo4j, might change G4/G5/G7 by orders
    of magnitude.
- **Indexes are not equal.**
  - Ladybug has only the per-table primary key.
  - Neo4j has a uniqueness constraint on `key` per label **plus** one composite range index on `:Element(doc, cat)`,
    which Ladybug cannot express the same way.
  - In-memory has hand-built adjacency lists and a 5 m grid over XY for overlaps. That grid is a purpose-built spatial
    index the databases lack, and it explains most of in-memory's G7 lead.
- **In-memory is hand-written for these exact operations.** Its BFS, aggregate and overlap code are bespoke. The
  databases run general query engines.
- **Process topology differs.**
  - In-memory and Ladybug run in-process.
  - Neo4j is a separate JVM over loopback Bolt, so every query pays a round trip and serialisation, and its memory is
    reported separately (client and JVM).
  - Neo4j's heap and page cache are at defaults. Its JVM working set fell from 3.1 GB to 1.1 GB between the two G9
    samples without a restart (OS trimming or GC; not investigated).
- **G1 for Neo4j** excludes the server restart and database wipe done before each run; G8 reports them separately. Each
  Ladybug G1 run starts from a deleted directory.
- **G2 is the internal write path**, not GraphQL, since the schema has no mutations. In-memory counts the whole delta
  as 1 backend call; the databases count statements (8).
- **Neo4j reads have a 30 s server-side timeout.** The other backends have none, because none of their queries came
  near it.
- **G8 in-memory** loads the post-delta snapshot, or pre-delta CSV. The comparison checks only G3's uid and count, not
  the post-delta name.
- **One machine, one run.** Medians of 5, no repeat across reboots. The background load on the machine was not
  controlled.

## Files

`bakeoff2.csproj`, `*.cs`, `ops\*.graphql` (G3-G7 and the G11 probes), `schema.graphql` (printed SDL),
`results.csv`, this README. Data, databases, the JDK and the Neo4j distribution stay in the work folder.
