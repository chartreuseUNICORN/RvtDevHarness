# RS-21 store bake-off: LadybugDB vs DuckDB vs SQLite on a synthetic Revit-shaped graph

Throwaway benchmark run on 2026-12-03 to give evidence for the graph-store selection (desk research: `../RS-19-graph-stores.md`).
It is not product code. It does not pick a winner.

## Machine

- CPU: AMD Ryzen Threadripper 3960X 24-Core Processor
- RAM: 63.9 GB
- Disk: the work folder is on the system drive, a WD `WDS200T1X0E` NVMe SSD
- OS: Windows 11 Home, build 26300, x64
- .NET: SDK 8.0.428 (pinned by `global.json`), app targets `net8.0`, `win-x64`, framework-dependent, Release build

## Rerun

From the work folder, which holds `bakeoff.csproj`, the `.cs` files, a `global.json` that pins SDK 8.0.428 and a `nuget.config` that restores into `.\packages`:

```
dotnet run -c Release                 # full run: generates data\full on first use, then runs all 3 stores
dotnet run -c Release -- run --smoke  # 50k-node smoke set (data\smoke, results-smoke.csv)
dotnet run -c Release -- run --stores sqlite --load-runs 1   # subset
```

The repo copy (RS-21-store-bakeoff) carries only the csproj, sources, results and this README. Without `global.json` the newest installed SDK builds it, which still targets net8.0; without `nuget.config` packages restore to the user NuGet cache.
The process exits with code 0 only when every cross-store row-count assertion passes. It writes `results.csv` beside the project.
The final full run took about 20 minutes. About 10 of those minutes were the capped DuckPGQ attempt.

## Data actually generated (seed 20261203, scale 1.0)

The generator is `DataGen.cs`. It writes `nodes.csv` and `edges.csv` once, and every store loads those same files.
The model has 3 documents in one shared coordinate frame: `H` is the host (architecture plus ductwork), `L1` is a linked structural model and `L2` is a linked plumbing model. Each document has 10 levels at 4 m spacing, and every level sits on a 200 x 200 m footprint.

Total: **463,379 nodes** and **1,206,659 edges**. The smoke set has 48,368 nodes and 122,465 edges.

| Node kind | Count | | Edge kind | Count |
|---|---:|---|---|---:|
| Element | 239,992 | | ON_LEVEL | 241,272 |
| Connector | 221,052 | | INSTANCE_OF | 239,992 |
| Room | 1,280 | | HAS_CONNECTOR | 221,052 |
| ElementType | 680 | | IN_ROOM | 209,017 |
| System | 340 | | CONNECTED_TO | 185,330 |
| Level | 30 | | MEMBER_OF | 91,992 |
| Document | 3 | | HOSTED_BY | 18,000 |
| LinkInstance | 2 | | LINKS | 4 |

Elements by document and category:

- H: Walls 30,000, Doors 10,000, Windows 8,000, Furniture 25,000, Lighting Fixtures 15,000, Mechanical Equipment 220, Ducts 42,198, Duct Fittings 15,253, Air Terminals 3,113.
- L1: Structural Framing 40,000, Structural Columns 8,000, Floors 2,000, Structural Foundations 2,000.
- L2: Plumbing Fixtures 8,000, Mechanical Equipment 120, Pipes 21,873, Pipe Fittings 9,215.

How the graph is built:

- **MEP systems.** There are 340 systems: 220 duct systems in H and 120 pipe systems in L2. Each system has 50 to 500 elements, and the largest has 497.
  - Every system is a tree that grows out from a Mechanical Equipment element. Each element has 2 to 4 connectors, and each new element pairs one of its own connectors with an open connector already in the tree.
  - `CONNECTED_TO` is stored in both directions, the way Revit's connector references are symmetric.
  - Each system also gets 3 extra connector pairings that close loops, so a trace has to be cycle-safe.
- **Spatial overlap.** Ducts run in the ceiling band, 3.0 to 3.6 m above their level. L1 beams sit 3.4 to 4.0 m above the level. So linked framing genuinely intersects host ducts: M7 finds 15,225 duct/beam pairs on the test level.
- **Edge count is below the ~2M in the brief.** The kinds the brief specifies give each Element about 3 to 4 outgoing edges. Connectors also take about 48% of the node budget while carrying only 1 to 2 edges each. Reaching 2M edges at about 500k nodes would have needed edge kinds the brief does not list, so the count was left as generated.
- **Schema.** All three stores use the same generic schema: one node table carrying every kind (20 columns, including a bounding box and 6 scalar parameters) and one edge table `(src, dst, kind)`.
  - In Ladybug that is `NODE TABLE N` plus `REL TABLE E(FROM N TO N, kind STRING)`.
  - A schema with one table per label might perform differently in Ladybug. That was not tested.
- **Delta (M2).** The delta covers 1,000 host Elements. Each one gets a new type, name, parameters and a bounding box shifted by 0.1 m. All of their outgoing edges (4,629) are deleted, then re-inserted with the new `INSTANCE_OF`. The delta is read from `delta_nodes.csv` and `delta_edges.csv`, and it is idempotent, so all 6 runs apply the same change.

## Measures as implemented

- **Timing.** Every query gets 1 warm-up and then 5 timed runs; the table reports the median and the max, in milliseconds.
- **M1 is the exception.** It runs 3 complete loads into an empty folder (drop, create, load and index), with no warm-up. The reported size is the store's folder after the database is closed.
- **Row checks.** Every store must return the same rows for each measure, otherwise the run fails with exit code 1. The node and edge counts after M1 and after M2 are also checked against the generator's counts.
- **Query text.** Queries use inlined literals rather than prepared statements, so each run includes parse and plan time.
- **Order.** Each store runs M1, then M3 to M7, then M2, then M8 and M9.

| | Definition |
|---|---|
| M3 | Element by `(doc, uid)`, every column materialised |
| M4 | Distinct nodes reachable over 1 to 3 **outgoing** edges of any kind from one duct, start node excluded. The result is 7: an outgoing 3-hop walk from a duct is small by construction. |
| M5 | From the equipment of the largest host system, a walk over HAS_CONNECTOR and CONNECTED_TO in both directions, at any depth and cycle-safe. Counts the distinct Elements reached, start excluded (496). |
| M6 | On the level of that system: Elements with ON_LEVEL to the level and IN_ROOM to a room, grouped by (room, category). Rows are shown as groups/elements (442/17,206). |
| M7 | Host Ducts on that level whose bounding box intersects a linked document's Structural Framing bounding box. Counts the pairs. |
| M8 | Wall clock to start a new process (`bakeoff.exe cold ...`), open the database read-only, run M3 and exit. Includes .NET startup. |
| M9 | Open read-only in the strongest mode the engine documents, then attempt a write. |

## Results (full set; from `results.csv`)

| Measure | LadybugDB median / max | DuckDB median / max | SQLite median / max | Rows (all stores) |
|---|---:|---:|---:|---|
| M1 load + index | 3,536 / 3,564 | 4,504 / 4,562 | 10,076 / 10,240 | 463,379 / 1,206,659 |
| M1 size on disk | 68.2 MiB | 102.0 MiB | 201.7 MiB (with R*Tree) | |
| M2 delta (1 tx) | 546 / 3,438 | 137 / 143 | 369 / 393 | 4,629 |
| M3 point lookup | 177 / 188 | 6.7 / 7.4 | 0.07 / 0.08 | 1 |
| M4 3-hop | 10.8 / 13.2 | 4.5 / 5.0 | 0.10 / 0.12 | 7 |
| M5 system trace | 210 / 226 | 323 / 346 | 55 / 55 | 496 |
| M6 aggregate | 110 / 117 | 20.7 / 22.1 | 22.7 / 24.6 | 442 / 17,206 |
| M7 spatial join | 111 / 124 | 27.5 / 30.5 | 157 / 157 | 15,225 |
| M8 cold open + M3 | 400 / 421 | 124 / 128 | 93 / 96 | 1 |
| M9 write refused? | refused (but file write ACCEPTED) | refused | refused | |
| DuckPGQ M5 | | not run at full size: see below | | |
| Neo4j | not run: neither `docker` nor `java` is present on the machine (`command not found`) | | | |

All values are in milliseconds unless stated otherwise.

## Per-store setup notes and caveats

### LadybugDB: `LadybugDB` 0.22.3 + `LadybugDB.Native.win-x64` 0.22.3 (engine reports 0.22.3)

- **API.** The calls were checked against the binding's source at tag `v0.22.3`: `Database(path, SystemConfig)`, `SystemConfig.ReadOnly`, `Connection.Query(string)` and `QueryResult.Rows()`.
- **OpenSSL 3 is a manual dependency.** The native engine needs `libssl-3-x64.dll` and `libcrypto-3-x64.dll`, and the NuGet packages do not ship them.
  - Run from pwsh without them, the cold child failed with: `System.DllNotFoundException: Unable to load DLL 'lbug_shared' or one of its dependencies: The specified module could not be found. (0x8007007E)`.
  - From Git Bash it worked only because Git Bash puts `C:\Program Files\Git\ucrt64\bin` on PATH.
  - `bakeoff.csproj` now copies those two DLLs from Git for Windows' `ucrt64\bin` into the output folder (override with `-p:OpenSslDir=`). No system install was done.
  - The OpenSSL project itself publishes no Windows binaries, so a product would have to ship or source these DLLs itself.
  - The VC++ runtime was already present (`vcruntime140*.dll` in System32).
- **Bulk load.** `COPY N FROM "nodes.csv" (header=true)`, then the same for `E`. Ladybug has no secondary indexes, only the primary-key hash index on `id`, so M3 by `(doc, uid)` is a full scan (177 ms).
- **Delta in one transaction.** `BEGIN TRANSACTION`, then `LOAD WITH HEADERS (...) FROM ... MERGE ... SET`, then `MATCH ...-[e:E]->() DELETE e`, then `LOAD ... MATCH ... CREATE`, then `COMMIT`. Two gotchas came up:
  - Plain `LOAD FROM` sniffed column types from the first rows. It typed `minz` as INT64, then failed on the value: `Conversion exception: Cast failed. Could not convert "28.9" to INT64.` Declaring the types with `LOAD WITH HEADERS` fixed it.
  - `MATCH (a:N {id: src}), (b:N {id: dst})` (comma form) after `LOAD FROM` failed even on the 48k-node smoke set with `Buffer manager exception: Unable to allocate memory! The buffer pool is full and no memory could be freed!` Two chained `MATCH` clauses return at once. The adapter uses the chained form.
- **M2 spread.** The M2 max (3.4 s) against a 546 ms median is one slow run out of 5. The cause was not investigated; a checkpoint is a plausible guess but is unverified.
- **M5.** Uses `-[:E* SHORTEST 1..3000 (r, n | WHERE r.kind IN [...])]-`, a BFS. It needed `CALL var_length_extend_max_depth=3000`, because the default maximum depth is 30.
- **M7.** Uses a Cypher cross-product `MATCH (d:N), (f:N) WHERE <bbox predicates>`. The docs name no spatial index (RS-19: UNVERIFIED).
- **M9.** Opened with `SystemConfig { ReadOnly = true }`. A `CREATE` was refused, but `COPY (...) TO "<file>"` **was accepted and wrote the file** under the scratch folder. That matches the documented caveat "READ_ONLY mode is not a filesystem sandbox".

### DuckDB: `DuckDB.NET.Data.Full` 1.5.6.1 (engine `v1.5.6`)

- **API.** The read-only keys were checked in `DuckDBConnectionStringBuilder.cs` at tag `1.5.6.1`. Connection-string keys are passed through as DuckDB config: `access_mode`, `enable_external_access`, `lock_configuration`, `autoinstall_known_extensions`.
- **Bulk load.** `COPY nodes FROM 'nodes.csv' (HEADER)` into tables with fixed types (nodes has `PRIMARY KEY(id)`). Then a unique index on `(doc, uid)` and indexes on `edges(src)` and `edges(dst)`, followed by `CHECKPOINT`.
- **M2.** In one transaction: `COPY` into a temp table, `INSERT ... ON CONFLICT (id) DO UPDATE`, `DELETE FROM edges WHERE src IN (...)`, then an `INSERT` from a second temp table.
- **M5.** Recursive CTE with `UNION`, set semantics. That `UNION` removes rows already in the result was **not found stated in the 1.5 docs**. It was verified only empirically: the query terminates on a cyclic graph and matches the other stores.
- **M7.** A plain inequality join; no spatial extension was used.
- **M9.** Opened with `access_mode=READ_ONLY;enable_external_access=false;autoinstall_known_extensions=false;lock_configuration=true`. The INSERT, the `COPY ... TO` file write and `SET access_mode` were all refused.
- **Native.** The NuGet package bundles `duckdb.dll`. No manual step was needed.

#### DuckPGQ (optional)

- **Install worked.** `INSTALL duckpgq FROM community; LOAD duckpgq;` through DuckDB.NET on Windows x64 installed and loaded with no manual step. The extension went into a work-folder `extension_directory`: `v1.5.6/windows_amd64/duckpgq.duckdb_extension`.
- **Smoke set: it ran and agreed.** On a freshly loaded smoke database, `ANY SHORTEST (a)-[t:te]->{1,3000}(b)` returned **488, matching the CTE**, with median 6,616 ms and max 6,886 ms. The DuckDB recursive CTE took 225 to 243 ms on the same set. The query ran over a bidirectional trace-edge table `pgq_te` materialised from `edges`.
- **After the M2 upserts, it failed.** The property graph creation or query failed on a table that had been upserted.
  - Smoke set: `INTERNAL Error: Attempted to access index 54338 within vector of size 48368`. The likely cause is rowids that are no longer dense after `ON CONFLICT DO UPDATE` (an inference, not verified).
  - Full set: the same step **killed the process with an access violation, exit code -1073741819 (0xC0000005)**. That is why DuckPGQ now runs in a child process.
- **Full set, freshly loaded: did not finish.** The first attempt was stopped by hand after about 29 minutes of CPU-bound work without finishing its warm-up. The recorded run then hit its 600 s cap: `timed out: killed after 600 s without finishing`.
- **Not tried:** `{1,}` without an upper bound, undirected `-[ ]-` patterns, and DuckPGQ's graph functions (for example `weakly_connected_component`).

### SQLite: `Microsoft.Data.Sqlite` 10.0.15 (SQLite 3.53.3 via `SQLitePCLRaw.bundle_e_sqlite3` 2.1.13 / `lib.e_sqlite3` 2.1.13)

- **Version choice.** Microsoft.Data.Sqlite 11.x targets net10 only, so 10.0.15 was used (netstandard2.0).
- **Settings.** `Pooling=False`, `journal_mode=WAL`, `synchronous=NORMAL`, `cache_size=-262144` (256 MB).
- **Bulk load.** The CSV is parsed in C# and inserted row by row through prepared statements inside one transaction; SQLite has no CSV import in the library. Indexes come after: `UNIQUE(doc, uid)`, `(doc, cat, level_id)`, `edges(src, kind, dst)` and `edges(dst, kind, src)`. Then the R*Tree, `ANALYZE`, and a WAL checkpoint.
- **SQLite's load is single-threaded; the other two engines load in parallel.**
- **R*Tree is available** in the bundled build: `CREATE VIRTUAL TABLE ... USING rtree` succeeded. M2 updates the R*Tree rows too.
- **M5** uses a recursive CTE with two recursive `UNION` terms (forward and reverse), both served by the edge indexes.
- **M7 planner trap.** With plain `JOIN`, at full scale and after `ANALYZE`, the planner put `nodes f` (automatic index on `kind`) before the R*Tree. That is ducts x all elements, and 6 runs had not finished after 3 minutes; the smoke set was fine. `CROSS JOIN` forces the order d, then R*Tree, then f, which gives 157 ms. Seen with `EXPLAIN QUERY PLAN`:
  - Before: `SEARCH f USING AUTOMATIC PARTIAL COVERING INDEX (kind=?)`, then `SCAN t VIRTUAL TABLE INDEX 1:`.
  - After: `SCAN t VIRTUAL TABLE INDEX 2:B0D1B2D3B4D5`, then `SEARCH f USING INTEGER PRIMARY KEY`.
- **M9.** Opened with `Mode=ReadOnly`. The INSERT was refused, and so was `ATTACH` of a new file.
- **Native.** Bundled `e_sqlite3.dll`. No manual step was needed.

### Neo4j Community (optional reference)

Not run. `docker --version` and `java -version` both returned `command not found`, and the brief allows no system-wide install.

## M9 error texts (verbatim; `<work>` replaces the local work-folder path)

- **LadybugDB, write:** `Connection exception: Cannot execute write operations in a read-only database!`
- **LadybugDB, file write:** `COPY (MATCH (n:N) RETURN n.id LIMIT 1) TO "<work>/scratch/ladybug-ro-copy.csv"` was **accepted**, and the file was present afterwards.
- **DuckDB, write:** `Invalid Input Error: Cannot execute statement of type "INSERT" on database "graph" which is attached in read-only mode!`
- **DuckDB, file write:** `Permission Error: Cannot access file "<work>/scratch/duckdb-ro-copy.csv" - file system operations are disabled by configuration`
- **DuckDB, config change:** `Invalid Input Error: Cannot change configuration option "access_mode" - the configuration has been locked`
- **SQLite, write:** `SQLite Error 8: 'attempt to write a readonly database'.`
- **SQLite, attach a new file:** `SQLite Error 14: 'unable to open database: <work>/scratch/sqlite-ro-attach.sqlite'.`

## Not run, or limited

- **Neo4j:** not run (no docker or Java).
- **DuckPGQ:** no full-size timing (fresh load: over 600 s; after the delta: access violation). There is a smoke-size timing only.
- **Edges:** about 1.21M, not 2M (see Data).
- **M1:** 3 runs with no warm-up, not 1 + 5.
- **Single machine, warm OS file cache.** M8 is "cold process", not "cold disk".
- **Fairness:** each adapter uses idiomatic but unoptimised queries. No engine tuning beyond the settings above. Ladybug uses a single generic node table.

## Findings summary

1. All three stores loaded the same 463k-node / 1.21M-edge files and returned identical row counts for M1 to M9, so every query is implemented consistently across stores.
2. Bulk load plus indexing took 3.5 s (Ladybug), 4.5 s (DuckDB) and 10.1 s (SQLite, single-threaded inserts from C#). On-disk size was 68, 102 and 202 MiB.
3. Point lookup by `(doc, uid)` took 0.07 ms in SQLite, 6.7 ms in DuckDB and 177 ms in Ladybug, which has no secondary index and scans.
4. The variable-depth connector trace (496 elements) took 55 ms in SQLite, 210 ms in Ladybug (Cypher SHORTEST/BFS) and 323 ms in DuckDB (recursive CTE).
5. The aggregate and the plain spatial join ran fastest in DuckDB (21 and 27 ms). SQLite's R*Tree join took 157 ms, and only after forcing join order; the default plan was pathological at full scale.
6. A 1,000-element delta in one transaction took 137 ms (DuckDB), 369 ms (SQLite) and 546 ms median (Ladybug), with one 3.4 s outlier for Ladybug.
7. A new process that opens read-only and does one lookup took 93 ms (SQLite), 124 ms (DuckDB) and 400 ms (Ladybug). All three times include .NET process startup (not separately measured).
8. All three refuse data writes when read-only. DuckDB (external access off plus locked config) and SQLite also refused writing another file; Ladybug's read-only mode let `COPY TO` write a file.
9. LadybugDB needs OpenSSL 3 DLLs that its NuGet does not ship. DuckPGQ installed easily but crashed or errored after upserts, and was much slower than a recursive CTE (6.6 s vs 0.23 s on the smoke set).
10. Limits: synthetic data, one Windows machine, warm file cache, 5 timed runs per query, idiomatic but untuned queries, a single generic schema, and about 1.2M edges rather than 2M. These numbers rank behaviour on this workload only.

## Addendum 2026-12-03: read-only probes beyond M9

M9 as originally run tried only an INSERT and an `ATTACH` of a new file for SQLite, while LadybugDB and DuckDB were also tried with a `COPY ... TO` file write. An independent check then found that `VACUUM INTO` writes a new file through a read-only SQLite connection on `Microsoft.Data.Sqlite` 8.0.10 (SQLite 3.41.2). This addendum repeats that check on the benchmark's own version with more probes. It is a separate scratch program, not part of `bakeoff.csproj`; `results.csv` and the benchmark sources are unchanged.

- **Versions:** `Microsoft.Data.Sqlite` 10.0.15 (assembly version 10.0.15.0), `select sqlite_version()` = `3.53.3`, net8.0.
- **Setup:** a database created read-write with `PRAGMA journal_mode=WAL`, one table and one row, then closed. A second connection opened it with `Mode=ReadOnly;Pooling=False` and ran each probe separately (`ExecuteScalar`), catching the exception.

| Probe | Outcome | Verbatim result (`<work>` replaces the local scratch folder) |
|---|---|---|
| `INSERT INTO t VALUES(2)` | refused | `SQLite Error 8: 'attempt to write a readonly database'.` |
| `ATTACH DATABASE '<work>/att.sqlite' AS x; CREATE TABLE x.t(a);` | refused | `SQLite Error 14: 'unable to open database: <work>/att.sqlite'.` |
| `ATTACH DATABASE 'file:<work>/att2.sqlite?mode=rwc' AS y; ...` | refused | `SQLite Error 14: 'unable to open database: file:<work>/att2.sqlite?mode=rwc'.` |
| `VACUUM INTO '<work>/vac.sqlite'` | **ACCEPTED** | no error, result `(null)`; `vac.sqlite` (8,192 bytes) existed afterwards |
| `PRAGMA journal_mode=DELETE` | refused | `SQLite Error 10: 'disk I/O error'.` (`PRAGMA journal_mode` still read `wal` afterwards) |
| `PRAGMA user_version=7` | refused | `SQLite Error 8: 'attempt to write a readonly database'.` (`user_version` still read `0`) |
| `SELECT load_extension('nonexistent')` | refused | `SQLite Error 1: 'not authorized'.` |

After the probes the table still held 1 row, and the folder held `g.sqlite`, `g.sqlite-shm`, `g.sqlite-wal` and `vac.sqlite`.

So on the benchmark's version too, `Mode=ReadOnly` refuses data writes, schema writes through `ATTACH`, writing pragmas and SQL-level extension loading, but it does **not** stop `VACUUM INTO` from writing a full copy of the database to a new file. SQLite documents that "VACUUM (but not VACUUM INTO) is a write operation" and that with `INTO` "the original database file is unchanged and a new database is created in a file named by the argument to the INTO clause" (https://sqlite.org/lang_vacuum.html). Finding 8 above ("SQLite also refused writing another file") holds only for the `ATTACH` probe M9 actually ran.
