# WP-KG.3 - read-only GraphQL schema (KG.3a) and GraphQueryService (KG.3b) in the Graph library

Two sequential parts in one file. KG.3b starts only after KG.3a is green and audited. The whole WP starts only after KG.2b is audited (KG.2b's Done requires the Graph csproj unchanged and no PackageReference; this WP edits that csproj). KG.3b also needs `CatchUpResult` from KG.2b.

## 1. Objective
Add a Query-only Hot Chocolate 16.8.0 schema over `IGraphReader` and a `GraphQueryService` that runs one request in-process under one store read lease, with depth, cost, timeout, size and pagination limits proven by unit tests.

## 2. Plan items covered
Plan `iterative-dreaming-stardust-of-63629980-...md`: Architecture "GraphQL" and "MCP surface" paragraphs, WP row KG.3. `docs\model-graph-selection.md` s4, s6, s10.1/6/7/8. RS-24 G11. KG.4 (Mcp host, `graph_query` tool, `POST /graph`) is out of scope and calls only `GraphQueryService`.

## 3. Analog
`.claude\worklog\research\RS-24-graphql-graph-bakeoff\Schema.cs` (compiled and run against HC 16.8.0 on net8; code-first `ObjectType` subclasses, `PageGql<T>` base, `ListSize`, `Cost`, builder chain at lines 24-42). Repo conventions come from `src\RvtDevHarness.Graph\GraphStore.cs`: namespace-block style, explicit usings (ImplicitUsings is off), get-only classes, no `record`, `GraphStoreException` as the refusal type. Differences from RS-24 (all deliberate): no DataLoader (reads are in-memory), no backend interface (resolvers use `IGraphReader`), pagination input instead of `first`, AEC page shape, kinds are the KG.1 kinds (`space` not room).

## 4. Files
| path | part | new/modify | what changes |
|---|---|---|---|
| src\RvtDevHarness.Graph\RvtDevHarness.Graph.csproj | 3a | modify | add ONE ItemGroup with `<PackageReference Include="HotChocolate" Version="16.8.0" />` |
| src\RvtDevHarness.Graph\GraphSchema.cs | 3a (3b edits it) | new | `GraphQueryOptions`, `GraphQueryHooks`, `GraphSchemaBuilder`, error helper |
| src\RvtDevHarness.Graph\GraphTypes.cs | 3a | new | Query type, 8 kind types, `Node`, page types, helper types, inputs |
| tests\RvtDevHarness.Tests.Unit\GraphSchemaTests.cs | 3a | new | `GraphQueryFixture` + schema, pagination, G11, calibration tests |
| src\RvtDevHarness.Graph\GraphQueryService.cs | 3b | new | `GraphQueryService`, `GraphQueryResult`, `GraphFreshness` |
| tests\RvtDevHarness.Tests.Unit\GraphQueryServiceTests.cs | 3b | new | service, lease, size, SDL, golden tests |

Nothing else may be touched: not `GraphStore.cs`, `SpatialGrid.cs`, `AsyncReadWriteLease.cs`, KG.2b files (`GraphLoader.cs`, `BoundedLineReader.cs`, `GraphSnapshot.cs`), `src\RvtDevHarness.Core\**`, the Tests.Unit csproj (it already has the Graph ProjectReference), the sln, Mcp, shim, Protocol. If a store change seems needed, STOP and report. Construction sites: `new GraphQueryService(store)` and `GraphSchemaBuilder.BuildAsync(...)` appear in tests only; nothing takes a path or resolves to a user location (no I/O, no clock, no static state in this WP).

## 5. Prescribed changes
Namespace `RvtDevHarness.Graph`. KG.1 records (`GraphNode`, `GraphBbox`, `GraphNodeKinds`, `GraphEdgeKinds`, `GraphDocumentInfo`) are in `RvtDevHarness.Core.Graph`. HC usings as in RS-24 Schema.cs:1-8 (`HotChocolate`, `HotChocolate.Execution`, `HotChocolate.Execution.Configuration`, `HotChocolate.Resolvers`, `HotChocolate.Types`, `Microsoft.Extensions.DependencyInjection`).

### 5.1 csproj (3a)
After the existing `</ItemGroup>` that ends at line 16, insert before the `InternalsVisibleTo` group (line 18):
```
  <ItemGroup>
    <PackageReference Include="HotChocolate" Version="16.8.0" />
  </ItemGroup>
```
Exactly this one reference; id and version as `bakeoff2.csproj:33`. No other HC package. Never `HotChocolate.AspNetCore`, `HotChocolate.Adapters.*`, anything with Nitro/Banana Cake Pop. Packages for `HotChocolate.Types.*`/`GreenDonut` arrive transitively; do not add them.

### 5.2 GraphSchema.cs (3a)
```
public sealed class GraphQueryOptions {
  public const int DefaultMaxExecutionDepth = 12;
  public const double DefaultMaxFieldCost = 1000000, DefaultMaxTypeCost = 1000000; // PLACEHOLDER, replaced in step 5.5 rule 4
  public int MaxExecutionDepth { get; set; } = DefaultMaxExecutionDepth;
  public double MaxFieldCost { get; set; } = DefaultMaxFieldCost;
  public double MaxTypeCost { get; set; } = DefaultMaxTypeCost;
  public TimeSpan ExecutionTimeout { get; set; } = TimeSpan.FromSeconds(30);
  public int MaxResultBytes { get; set; } = 16384;     // used by 3b
  public int MaxQueryBytes { get; set; } = 65536;      // 3b
  public int MaxVariablesBytes { get; set; } = 65536;  // 3b
}
internal sealed class GraphQueryHooks { public Func<CancellationToken, Task>? BeforeResolve { get; set; } }  // TEST SEAM, production null
internal sealed class GraphFreshnessHolder { public volatile GraphFreshness? Current; }       // 3b fills it
internal static class GraphSchemaBuilder {
  internal static async Task<IRequestExecutor> BuildAsync(IGraphReader reader, GraphQueryOptions options, GraphQueryHooks hooks, GraphFreshnessHolder freshness);
  internal static GraphQLException StoreError(GraphStoreException e);           // code in extensions
  internal static GraphQLException Error(string code, string message);
}
```
`BuildAsync` follows RS-24 `Schema.cs:24-42` exactly: `new ServiceCollection()`; `AddSingleton` of `reader` (as `IGraphReader`, so the schema layer never sees a write member), `options`, `hooks`, `freshness`; `AddGraphQL().AddQueryType<QueryGql>()` + `.AddType<...>()` for every type in 5.3; `.AddMaxExecutionDepthRule(options.MaxExecutionDepth)`; `.AddCostAnalyzer()` (REQUIRED: without it `@cost/@listSize` fail the build, README G11 item 1); `.ModifyCostOptions(o => { o.MaxFieldCost = ...; o.MaxTypeCost = ...; o.EnforceCostLimits = true; })`; `.ModifyRequestOptions(o => { o.ExecutionTimeout = options.ExecutionTimeout; o.IncludeExceptionDetails = false; })`; `BuildServiceProvider()` then `GetRequestExecutorAsync()`. NO `AddMutationType`, NO `AddSubscriptionType`, NO `AddDataLoader`, NO `AddAuthorization`. Introspection stays at the HC default (on); the G11 probe shows `mutationType: null`.
Error rules: every store call in a resolver is wrapped `try { ... } catch (GraphStoreException e) { throw StoreError(e); }`; `OperationCanceledException` is never caught. `StoreError` builds a GraphQL error whose message is the store's message and whose `extensions.code` is `e.Code` (`stale-cursor`, `bad-cursor`, `bad-limit`, `invalid-edge`, `no-lease`, ...). UNVERIFIED (see s10 gap 4): the HC API to attach `extensions.code`. Fallback if the gap is not closed: throw `GraphQLException("[" + code + "] " + message)` and let `GraphQueryService` rewrite such messages into `extensions.code` (3b rule 9).

### 5.3 GraphTypes.cs (3a)
All types are `ObjectType` subclasses with `Configure(IObjectTypeDescriptor d)` and `d.Name("...")`, as RS-24 `Schema.cs:121-352` (class names carry a `Gql` suffix so `System` does not clash with the namespace). Every object type's parent value is a `GraphNode` (or a small wrapper below); resolvers read `ctx.Parent<GraphNode>()` and the reader through `ctx.RequestServices.GetRequiredService<IGraphReader>()` (`Schema.cs:44` pattern). EVERY root resolver first runs `var h = ctx.RequestServices.GetRequiredService<GraphQueryHooks>(); if (h.BeforeResolve != null) await h.BeforeResolve(ctx.RequestAborted);` and EVERY store call passes `ctx.RequestAborted`.

Types (PascalCase, from `GraphNodeKinds`): `Document`, `LinkInstance`, `Level`, `Space`, `System`, `ElementType`, `Element`, `Connector`; plus generic `Node` (concrete object type, NOT an interface: interfaces are unverified); helpers `BoundingBox`, `Prop`, `Pagination`, `TraceHit`, `KindCount`, `DocumentSummary`, `Freshness`, `Summary`, `OverlapPair`.
Common fields on the 8 kind types and `Node`: `key: String!`, `uid: String!`, `document: String!`, `name: String!`, `category: String`, `ifcClass: String`, `boundingBox: BoundingBox` (null when `Bbox` null; field set as RS-24 `BoundingBox`), `props: [Prop!]!` (`Prop { name: String!, value: String, valueType: String! }`, `valueType` in string|long|double|bool|null, values rendered invariant culture, ordered by name ordinal). `Node` adds `kind: String!` and `neighbours(edgeKind: String, outgoing: Boolean! = true, pagination: PaginationInput): NodePage!`. `LinkInstance` adds `transform: [Float!]` (the 16 doubles or null). `Document` adds `title: String!`, `isLink: Boolean!`, `stale: Boolean!` (`reader.IsDocumentStale(node.Document)`; title and isLink from `reader.Documents()` matching `Key == node.Document`).
Edge fields (store `Neighbours(key, edgeKind, direction, cursor, limit, ct)`; single-object edges take the first neighbour, limit 1; null when none):
- `Element`: `type: ElementType` (instance-of out), `level: Level` (on-level out), `space: Space` (in-space out), `host: Element` (hosted-on out), `model: Document` (in-model out), `hostedElements(pagination): ElementPage` (hosted-on in), `connectors(pagination): ConnectorPage` (has-connector out), `systems(pagination): SystemPage` (in-system out), `connectedElements(maxDepth: Int!, edgeKinds: [String!], pagination: PaginationInput): TracePage!`.
- `ElementType.instances(pagination): ElementPage` (instance-of in). `Level.members(pagination): NodePage` (on-level in). `Space`: `level: Level` (on-level out), `elements(pagination): ElementPage` (in-space in). `System.members(pagination): ElementPage` (in-system in). `Connector`: `owner: Element` (has-connector in), `connectedTo(pagination): ConnectorPage` (connects-to out). `LinkInstance.linkedDocument: Document` (links-to out). `Document.links(pagination): LinkInstancePage` (links-to in).
Pages: generic base `PageGql<TItem>` as RS-24 `Schema.cs:307-316`, wrapper `NodePagePayload { IReadOnlyList<GraphNode> Items; int TotalCount; string? NextCursor; }`. Page types `ElementPage, ElementTypePage, LevelPage, SpacePage, SystemPage, ConnectorPage, LinkInstancePage, DocumentPage, NodePage`, each `{ results: [T!]!, pagination: Pagination!, totalCount: Int! }`; `Pagination { cursor: String, pageSize: Int! }` where `cursor` = store `NextCursor` (null on the last page) and `pageSize` = number of results returned. Every page field carries `.ListSize(...)` (see s10 gap 3) and `requireOneSlicingArgument: false`, `sizedFields: ["results"]`, `assumedSize: 500`.
Inputs (UNVERIFIED declaration API, s10 gap 2): `PaginationInput { cursor: String, limit: Int }` and `NodeFilterInput { kind: String, document: String, category: String, nameContains: String }` (maps 1:1 to `GraphNodeFilter`). Pagination rule: argument absent, or `limit` null, means limit `GraphStore.DefaultLimit` (50), cursor null; the limit is passed UNCHANGED to the store, which refuses outside 1..500 with `bad-limit` (that is the enforcement point; no clamping anywhere). A missing `NodeFilterInput` means an empty `GraphNodeFilter`.
Query root (`d.Name("Query")`):
- `node(key: String!): Node` (`GetByKey`). Typed lookups `element|level|space|system|elementType|connector|linkInstance(document: String!, uid: String!)` and `document(key: String!)` (`GetByDocumentAndUid`; `document(key)` uses uid `GraphKeys.DocumentUid`); a node whose `Kind` differs from the field's kind resolves to null.
- `nodes(kind: String, filter: NodeFilterInput, pagination: PaginationInput): NodePage!` (store `Nodes`). If `kind` and `filter.kind` are both set and differ -> `Error("bad-filter", ...)`; else `kind` becomes `filter.Kind`.
- `overlaps(a: NodeFilterInput!, b: NodeFilterInput!, pagination: PaginationInput): OverlapPage!` (store `Overlaps`); `OverlapPage { results: [OverlapPair!]!, pagination, totalCount, truncated: Boolean! }`, `OverlapPair { a: Node!, b: Node! }`; `.Cost(100)` as RS-24 `Schema.cs:224`; `truncated` = `GraphPage.Truncated`.
- `summary: Summary!`: `generation: Int!` (from `CountsByKind().Generation`, checked cast, clamp `int.MaxValue`), `nodeCounts: [KindCount!]!` and `edgeCounts: [KindCount!]!` (`KindCount { kind, count: Int! }`, in the order of `GraphNodeKinds.All`/`GraphEdgeKinds.All`), `documents: [DocumentSummary!]!` (`{ key, title, isLink, stale }` from `Documents()` + `IsDocumentStale`), `staleDocuments: [String!]!` (`StaleDocuments()`), `freshness: Freshness` (null until set; `Freshness { batchGeneration: Int!, appliedDeltas: Int!, loadedFromSnapshot: Boolean!, error: String, observedUtc: String! }` from `GraphFreshnessHolder.Current`).
- `Element.connectedElements`: rejects a non-null `pagination.cursor` with `Error("bad-cursor", "connectedElements has no cursor; raise limit")`; `maxDepth` outside `1..GraphStore.MaxTraceDepth` -> `Error("bad-depth", ...)` (the store would throw `ArgumentOutOfRangeException`, which is not a `GraphStoreException`); then `Trace(key, maxDepth, edgeKinds, limit, ct)`. `TracePage { results: [TraceHit!]!, pagination { cursor: null, pageSize }, totalCount: Int! (= hit count), truncated: Boolean! }`, `TraceHit { element: Element!, depth: Int!, viaEdgeKind: String!, parentKey: String! }`; `.Cost(100)`. Unknown edge kind -> store `invalid-edge`.
Nothing writes: no resolver, hook or type touches `IGraphWriter`; `GraphSchemaBuilder` takes `IGraphReader` only.

### 5.4 GraphQueryService.cs (3b)
```
public sealed class GraphFreshness { ctor(long batchGeneration, int appliedDeltas, bool loadedFromSnapshot, string? error, string observedUtc); get-only same names }
public sealed class GraphQueryResult { ctor(string json, bool hasErrors, string? errorCode, int bytes); get-only Json, HasErrors, ErrorCode, Bytes }
public sealed class GraphQueryService {
  public GraphQueryService(GraphStore store);                                   // ArgumentNullException on null
  internal GraphQueryService(GraphStore store, GraphQueryOptions options, GraphQueryHooks hooks);  // tests
  public void UpdateFreshness(CatchUpResult result, string observedUtc);       // caller supplies the time text; no clock in this class
  public Task<GraphQueryResult> ExecuteAsync(string query, string? variablesJson, CancellationToken ct);
  public string GetSchemaSdl(IReadOnlyCollection<string>? types);
}
```
`UpdateFreshness` stores `new GraphFreshness(result.Generation, result.AppliedDeltas, result.LoadedFromSnapshot, result.Error, observedUtc)` in the holder (null result or null/empty `observedUtc` -> `ArgumentException`). The executor is built once, lazily (`Lazy<Task<IRequestExecutor>>`, built inside `Task.Run`), with `store` passed as `IGraphReader`.
`ExecuteAsync` rules, in order; each refusal returns a `GraphQueryResult` with `HasErrors = true` and `Json = {"errors":[{"message":...,"extensions":{"code":...}}]}` written with `Utf8JsonWriter`, never an exception:
1. `query` null -> `ArgumentNullException`. Empty/whitespace -> code `empty-query`.
2. `Encoding.UTF8.GetByteCount(query) > MaxQueryBytes` -> `query-too-large`; same for `variablesJson` -> `variables-too-large` (checked BEFORE any parse).
3. `variablesJson` null/blank -> no variables; else `JsonDocument.Parse` with `MaxDepth = 32`; not an object or `JsonException` -> `bad-variables`. Convert to `Dictionary<string, object?>` (string, `long` when it fits else `double`, bool, null, `List<object?>`, nested `Dictionary<string, object?>`).
4. `ct.ThrowIfCancellationRequested()`, then `using (await store.Lease.AcquireReadAsync(ct).ConfigureAwait(false)) { ... }`: the lease covers steps 5-7 (execute, serialise, dispose the result) and is released only when the underlying execution task is complete, even if `ct` fires first. Every resolver path therefore runs under it (the store's lease check is an existence check, so this is the only guarantee).
5. Execute through `IRequestExecutor.ExecuteAsync(IOperationRequest, ct)` with `OperationRequestBuilder.New().SetDocument(query)` plus the variables (s10 gap 1). Fallback if gap 1 stays open: the repo-proven `executor.ExecuteAsync(query, vars)` (RS-24 `Program.cs:120`), which takes no token, with the 30 s `ExecutionTimeout` as the bound.
6. `json = HotChocolate.ExecutionResultExtensions.ToJson(result, false)` (RS-24 `Program.cs:121`), then dispose the result as `Program.cs:122` does.
7. `Encoding.UTF8.GetByteCount(json) > MaxResultBytes` -> replace the whole result by error `result-too-large` with `extensions { bytes, maxBytes, guidance }` where guidance names three remedies: lower `pagination.limit`, narrow the selection (fewer fields / sub-lists), continue with `pagination.cursor` from the previous page. `data` is dropped; nothing is cut.
8. An `OperationCanceledException` from execution while `ct` is NOT cancelled -> `request-timeout`; while `ct` is cancelled it propagates.
9. `GraphQueryResult.ErrorCode` = first `errors[].extensions.code` (HC codes such as `HC0047` cost, `HC0045` timeout pass through unchanged). If the s10 gap-4 fallback is in force, any error whose message starts `[<code>] ` is rewritten here to carry `extensions.code = <code>` and the prefix is stripped.
`GetSchemaSdl(types)`: full SDL = `executor.Schema.ToString()` (RS-24 `Program.cs:221`); `types` null or empty -> the full text. Otherwise slice the printed text: a definition block starts at a column-0 line beginning `type `/`input `/`enum `/`scalar ` (including its immediately preceding column-0 `"` description lines) and ends at the first line equal to `}`. Output = blocks whose name is in `types` (ordinal) plus, for each such block, the blocks named by identifier tokens in its field and argument lines (after removing quoted strings and `@...` directive text), direct types only, no recursion, no `directive`/`schema` blocks, in original order. Unknown requested names are listed in a last line `# unknown types: A, B`. Blocks keep their `@cost/@listSize` text (accepted noise). Unit-tested on the real printed schema.

### 5.5 Rules for cost calibration (3a, binding)
1. Express the real operations in the new schema as string constants in `GraphSchemaTests.cs`: G3 point lookup (`element` with scalars, `boundingBox`, `props`); G4 nested traversal (type, level, space with `elements(pagination:{limit:50})`, host, `connectors` with `connectedTo` with `owner`; RS-24 `ops\G4.graphql` shape); G5 trace (`connectedElements(maxDepth: 32, pagination:{limit:500}) { totalCount truncated results { depth viaEdgeKind element { uid category } } }`); G6 becomes `nodes(kind:"element", filter:{document:"d1"}, pagination:{limit:500}) { totalCount results { uid category } }` plus `summary { ... }`; G7 `overlaps(a:{kind:"element",document:"d1",category:"Ducts"}, b:{kind:"element",document:"l1",category:"Structural Framing"}, pagination:{limit:50}) { totalCount truncated results { a { uid } b { uid } } }`.
2. `CostCalibration_MeasuresRealOps` (no assertion beyond "found"): for each op, bisect (integers, 1..2^40) the smallest `MaxFieldCost` and, separately, the smallest `MaxTypeCost` at which `BuildAsync` + execute returns no `HC0047`, holding the other limit at 2^40. Print `calibration <op> field=<n> type=<n>` through `TestContext.Out`. This uses only the verified refusal (RS-24 G11 cost row), not a cost-report API. RS-24 reference point: its G4 cost 103,700 (`Schema.cs:22`).
3. Pick `maxField = max over ops`, `maxType = max over ops`. Set `DefaultMaxFieldCost = ceil(2 * maxField)` and `DefaultMaxTypeCost = ceil(2 * maxType)`, rounded UP to 2 significant digits. Record the measured table and the chosen numbers in the XML doc comment on those two constants and in the engineer's report.
4. `CostLimits_AreCalibrated` re-runs the bisection and asserts: every real op passes under default options; `DefaultMaxFieldCost` is between 1.5x and 3x the measured max (limit neither tight nor loose); G11-cost (nested `pagination.limit: 500` four levels: `level.members > ... > connectors > connectedTo`) is refused with `HC0047` under the defaults. If the G11 probe is NOT refused under the calibrated limit, STOP and report to the orchestrator (do not raise per-field weights on your own).

## 6. Tests
Namespace `RvtDevHarness.Tests.Unit`, NUnit `[TestFixture]`, `Assert.That`. `internal static class GraphQueryFixture` (in `GraphSchemaTests.cs`, reused by 3b): `static async Task<GraphStore> BuildAsync(int extraElements = 0)` fills a store under `AcquireWriteAsync`: documents `d1` (host) and `l1` (`isLink` prop true), one link-instance (transform) linking to `l1`, 1 level, 2 spaces, 1 element type, 1 system, `Ducts` elements e1..e5 in `d1` with bboxes (all within +-1e7, finite, e1 and e2 overlapping a `Structural Framing` element in `l1`), a connector chain e1-e2-e3-e4 (has-connector, connects-to), hosted-on, on-level, in-space, in-system, instance-of, in-model edges, plus `extraElements` generic elements. `static async Task<string> RunAsync(IRequestExecutor ex, GraphStore store, string query, Dictionary<string, object?>? vars)` takes a read lease, executes, returns compact JSON. Every test builds its own store and executor (no shared state, no files). RED PROOF: write both test files first; the Tests.Unit build must fail with CS0246 on `GraphSchemaBuilder` / `GraphQueryService` / `GraphQueryOptions`; paste it in the report.

### GraphSchemaTests.cs (3a)
1. `Schema_HasQueryOnly`: introspection `{ __schema { queryType { name } mutationType { name } subscriptionType { name } } }` -> query `Query`, other two null. Red: any `AddMutationType`.
2. `Mutation_Refused`: `mutation { x }` -> error containing ``This GraphQL schema does not support `Mutation` operations.`` (RS-24 README G11).
3. `Depth15_Refused` (G11-depth shape rewritten for the new schema, 15 levels): error contains `execution depth of 15 which exceeds the max allowed execution depth of 12`. Red: `AddMaxExecutionDepthRule` omitted.
4. `CostOverLimit_Refused`: G11-cost shape, default options -> `HC0047`. `Limit100000_Refused`: `connectors(pagination:{limit:100000})` -> either `HC0047` or store `bad-limit` (assert errors non-empty, `data` null or field null, no rows returned). `Limit0_And_Negative_BadLimit`: code `bad-limit`.
5. `Timeout_HonouredByResolver`: options `ExecutionTimeout = 300 ms`, hook `ct => Task.Delay(Timeout.Infinite, ct)`, query `{ node(key:"d1|e1"){ key } }` -> returns in under 5 s with an error whose code is `HC0045` or whose message contains `timeout`. Red: a resolver passing `CancellationToken.None` to the hook (hook `Task.Delay(8000, ct)` then takes 8 s).
6. `PaginationRoundTrip`: `nodes(kind:"element", pagination:{limit:2})` followed by cursors until `cursor` null: union equals a single `limit:500` call, `totalCount` constant, last page `pageSize <= 2`. `StaleCursor_AfterDelta`: take page 1 cursor, apply a delta (`ApplyDelta` upsert under write lease), request page 2 -> `errors[0].extensions.code == "stale-cursor"`, `data` null. `BadCursor`: `"zzz"` -> `bad-cursor`.
7. `ConnectedElements_Depth`: depth 1 returns only direct neighbours (e2), depth 3 returns e2,e3,e4 with `depth` 1,2,3 and `viaEdgeKind`; `maxDepth: 0` and `33` -> `bad-depth`; `pagination.cursor` set -> `bad-cursor`; limit 1 on a longer chain -> `truncated: true`; `edgeKinds:["nope"]` -> `invalid-edge`.
8. `Overlaps_TruncatedFlag`: the fixture pairs return `totalCount 2`, `truncated false`; the store's overlap cap is internal (`OverlapsCore`), so assert the field maps `GraphPage.Truncated` by an `InternalsVisibleTo` call through a thin test reader decorator (a test class implementing `IGraphReader`, delegating, returning a page with `Truncated = true`) -> `truncated: true`. Red: field hardcoded false.
9. `Summary_WithStaleDocuments`: after a `replace-document` delta for `l1`: `documents` shows `l1` `stale: true`, `d1` false, `staleDocuments == ["l1"]`, node counts equal `CountsByKind`, `generation` equals `store.Generation`, `freshness` null before any update.
10. `TypedLookup_KindMismatch_Null`: `level(document:"d1", uid:<an element uid>)` -> null. `Node_Props_And_Transform`: prop types and the 16-value transform round trip.
11. `NoWriteSurface`: reflection on the 3a assembly types: no type in the schema classes has a field/param of type `IGraphWriter` or `GraphStore`; `GraphSchemaBuilder.BuildAsync` first parameter type is `IGraphReader`.
12. `CostCalibration_MeasuresRealOps`, `CostLimits_AreCalibrated` per 5.5.

### GraphQueryServiceTests.cs (3b)
1. `Golden_Lookup`, `Golden_Trace`, `Golden_Overlap`, `Golden_Summary`: four fixed queries on the fixture (selection of strings and ints only; no Float fields, to avoid number-format variance) compared with `Is.EqualTo` against inline expected compact JSON written BY HAND from the fixture's definition (not pasted from output). Red: the first run before the expected text is written fails.
2. `ResultOver16KB_Refused`: fixture with 600 extra elements, `nodes(pagination:{limit:500}){results{key name category}}` -> `HasErrors`, `ErrorCode == "result-too-large"`, JSON has `maxBytes 16384`, no `data`, guidance names `limit`, `cursor` and narrowing; the same query with `limit: 5` succeeds with `Bytes <= 16384`. Boundary: `Bytes == 16384` passes, 16385 refused (custom `MaxResultBytes` option).
3. `QueryTooLarge_Refused` (65537 bytes, then exactly 65536 accepted), `VariablesTooLarge_Refused`, `BadVariables` (`[1]`, `{`, depth 40), `EmptyQuery`, null query throws. Variables work: `{"k":"d1|e1"}` into `query($k:String!){node(key:$k){key}}`; ints, nested input object `pagination`.
4. `Lease_HeldForWholeRequest`: hook blocks on a `TaskCompletionSource`; start `ExecuteAsync`; start `store.Lease.AcquireWriteAsync()`; after 300 ms the write task is NOT complete and `store.Lease.ReadersHeld == 1`; release the hook; the query completes first and the write is then granted. A second query started while the writer waits also waits (writer-preferring). Red: a service that releases the lease before execution lets the writer through at once.
5. `Cancel_Propagates_AndReleasesLease`: pre-cancelled token -> `OperationCanceledException`, then `ReadersHeld == 0` and a normal call works.
6. `StaleCursor_ThroughService_HasCodeInExtensions`: `ErrorCode == "stale-cursor"` (also proves gap-4 mapping or its fallback rewrite). `NoLease` is unreachable through the service (assert `ReadersHeld == 0` after every test).
7. `Timeout_ThroughService`: internal ctor, 200 ms timeout, token-honouring hook -> `HasErrors` and code `HC0045` or `request-timeout`.
8. `SchemaSdl_Full_And_Slice`: full SDL contains `type Query`, no `type Mutation`; `GetSchemaSdl(["Element"])` contains `type Element` and the direct field types (`ElementType`, `Level`, `Space`, `ConnectorPage`, `TracePage`, `Document`, `BoundingBox`) and does NOT contain `type Query`, `type KindCount`, `type OverlapPage`; `["Nope"]` -> `# unknown types: Nope`; null and empty both return the full text. Red: a slicer that returns everything.
9. `UpdateFreshness_Surfaces_InSummary`: `new CatchUpResult(7, 3, false, true, null, new[]{"l1"})` + `"2026-12-17T10:00:00Z"` -> `summary.freshness` shows 7, 3, true, null error, the text; `UpdateFreshness(null,...)` throws.
10. `Introspection_And_Mutation_ThroughService`: mutation refused; `__schema` mutationType null.
11. `ErrorMessages_NoStackTrace`: force a resolver failure (hook throws `InvalidOperationException("boom-secret")`) -> JSON contains neither `boom-secret` nor `at RvtDevHarness` (IncludeExceptionDetails false).

## 7. Verification
Run in pwsh; all paths absolute. Repo root `C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness`.
1. Red: `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\tests\RvtDevHarness.Tests.Unit\RvtDevHarness.Tests.Unit.csproj` before the sources exist -> CS0246 (per part).
2. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Graph\RvtDevHarness.Graph.csproj -c Debug` -> 0 errors.
3. `dotnet list C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Graph\RvtDevHarness.Graph.csproj package` -> top-level `HotChocolate 16.8.0` only. `dotnet list C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Graph\RvtDevHarness.Graph.csproj package --include-transitive | Select-String 'AspNetCore|Nitro|BananaCake'` -> NO output.
4. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Mcp\RvtDevHarness.Mcp.csproj -c Debug` -> 0 errors. Mcp does not reference Graph until KG.4 (`Grep` `RvtDevHarness.Graph` in the Mcp csproj: expect none); if it does by then: `Get-ChildItem C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Mcp\bin -Recurse -Filter 'HotChocolate*.dll'` non-empty and `... -Recurse -Include '*AspNetCore*.dll','*Nitro*.dll'` empty.
5. Bin proof (Graph and the unit test bin): `Get-ChildItem C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\tests\RvtDevHarness.Tests.Unit\bin -Recurse -Filter 'HotChocolate*.dll' | Select-Object -ExpandProperty Name -Unique` lists HotChocolate dlls; the same with `-Include '*AspNetCore*.dll','*Nitro*.dll'` returns nothing.
6. `pwsh -File C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\build-matrix.ps1` -> green (Shim allow-list unaffected: Graph is not referenced by the shim).
7. `pwsh -File C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\run-unit-tests.ps1` -> `Failed: 0`; report previous passed count + new tests (3a: 12 listed, 3b: 11 listed; state real numbers).
8. Grep checks: no `AddMutationType|AddSubscriptionType|AddAuthorization|AddDataLoader|HotChocolate.AspNetCore` under `src\RvtDevHarness.Graph`; `GetFolderPath|File\.|Directory\.|DateTime\.(Utc)?Now` absent from `GraphSchema.cs`, `GraphTypes.cs`, `GraphQueryService.cs`; no `static` mutable field in the three source files; `PackageReference` appears once in the Graph csproj.
9. `C:\Users\mattycakes\.local\bin\graphify.exe update .`. Live Revit: nothing to verify.

## 8. Boundaries
- Invariants (orchestrator): `HotChocolate` 16.8.0 only; in-process `IRequestExecutor` only; Query type only; depth 12; explicit `AddCostAnalyzer()` with calibrated limits; timeout 30 s; `IncludeExceptionDetails = false`; pagination default 50, max 500 (store-enforced); results over 16,384 UTF-8 bytes refused, never truncated; query and variables each capped 64 KiB; no I/O, no static state, one service per `GraphStore`.
- CLAUDE.md rails in scope, not weakened: shim stays zero-dependency (untouched; Graph is host-side only, never hot-loaded into Revit, "Put new request handling and features in Core" is not applicable to a host library); loopback, session token and gate/guard/preview/Python rails untouched (no transport here; KG.4 owns `/graph` behind the bearer); the GraphQL surface can reach no write member (`IGraphWriter` is never visible to the schema layer) and no protocol path opens the gate.
- Threat model (entry point = the `query` and `variablesJson` strings reaching `ExecuteAsync`; callers = KG.4 only; tests pass fixtures): mutation/subscription documents -> no such root types (test 3a-1/2); deep nesting -> depth rule 12 (3a-3), including via fragments (HC rule counts them; add one fragment-cycle/depth probe in 3a-3: error, not hang); fan-out and giant pages -> cost analyzer plus `bad-limit` (3a-4); slow or hung resolvers -> 30 s timeout plus every store call takes `RequestAborted` (3a-5); cursor forgery or replay after a write -> `bad-cursor`/`stale-cursor` from the store (3a-6); huge results -> 16,384-byte refusal (3b-2); huge request text or variables -> 64 KiB caps before any parse (3b-3); JSON bomb variables -> `MaxDepth 32` plus the size cap; introspection stays on by decision (the SDL is the agent's schema reference; it exposes no data); exception text and stack traces -> `IncludeExceptionDetails=false` (3b-11); torn reads -> one read lease for the whole request (3b-4); trace/overlap CPU -> store caps (`MaxTraceDepth` 32, `MaxOverlapVisits`) plus `Cost(100)`; unknown edge kind/kind filter -> store `invalid-edge`/empty page; case: kinds, documents, categories match ordinally (store rule), `nameContains` ignores case.
- Siblings on one tree: KG.2b (loader files and tests; must be audited first), KG.5b/KG.5c (`src\RvtDevHarness.Core\Graph\*`), KG.6 (Core Revit side). Any diff outside the Files table is a sibling's: report, do not revert. FORBIDDEN: `git stash`, `git reset`, `git checkout --`, `git restore`, `git clean`, `git commit`, `git add`. On MSB3027/MSB3021 retry once, then report. Do the work yourself; spawn no agents. Untracked `tests\RvtDevHarness.Tests.Unit\TestResults\` is not yours.

## 9. Done
1. All six Files-table paths exist/are modified with the signatures of s5; the csproj diff is exactly the one ItemGroup of 5.1; no other csproj, the sln and every path outside the table are unchanged by this WP.
2. 3a and 3b tests of s6 exist and pass; CS0246 red output is in the report; calibration table (per op: field and type cost) and the chosen defaults are in the report and in the constants' doc comment; `CostLimits_AreCalibrated` passes.
3. Verification 2-8 hold: build 0 errors, `Failed: 0`, no AspNetCore/Nitro in the transitive list or any bin, HotChocolate dlls present, build-matrix green.
4. Every HC call outside RS-24's compiled code is either closed by a researcher result or implemented through the stated fallback, and the report names which.
5. `git status` scoped to the Files-table paths shows only those six.

## 10. Research gaps
Verified (RS-24 compiled code): `AddGraphQL`, `AddQueryType<T>`, `AddType<T>`, `AddMaxExecutionDepthRule`, `AddCostAnalyzer`, `ModifyCostOptions` (`MaxFieldCost`, `MaxTypeCost`, `EnforceCostLimits`), `ModifyRequestOptions` (`ExecutionTimeout`, `IncludeExceptionDetails`), `GetRequestExecutorAsync`, `executor.ExecuteAsync(string, Dictionary<string, object?>)`, `ExecutionResultExtensions.ToJson(r, false)`, `executor.Schema.ToString()`, `ListSize(assumedSize, slicingArguments, sizedFields, requireOneSlicingArgument)`, `Cost(n)`, `ObjectType.Configure`, `Field/Argument/Type<NonNullType<..>>/DefaultValue/Resolve`, `ctx.ArgumentValue<T>`, `ctx.Parent<T>`, `ctx.RequestServices`, `ctx.RequestAborted`, `GraphQLException(string)`. RS-23 (URL-cited): `ExecuteAsync(IOperationRequest, CancellationToken)`, `OperationRequestBuilder.New().SetDocument(query).Build()`.
UNVERIFIED (send a researcher before the engineer; items 1-2 block 3a):
1. Variables on a request: `OperationRequestBuilder` member to set `Dictionary<string, object?>` variables (name and signature), so `ExecuteAsync(IOperationRequest, ct)` carries both variables and a token. Fallback: the token-less string overload (5.4 rule 5).
2. Input objects: declaring `PaginationInput`/`NodeFilterInput` code-first (`InputObjectType<T>` or `InputObjectType` with `Configure(IInputObjectTypeDescriptor)`), field defaults, and reading them in a resolver (`ctx.ArgumentValue<TClr>("pagination")` or literal access). RS-24 has no input objects.
3. `ListSize` slicing through an input-object field (`slicingArguments: ["pagination.limit"]` or similar). Fallback (verified usage, `Schema.cs:141`): `assumedSize: 500` only, no slicing; calibration (5.5) then measures with worst-case page size, and `limit` bounds stay enforced by the store.
4. Attaching `extensions.code` to a resolver error: `ErrorBuilder.New().SetMessage(..).SetCode(..)` / `SetExtension` and `new GraphQLException(IError)`. Fallback in 5.2 and 5.4 rule 9.
5. That an `OperationCanceledException` from a token-honouring resolver at `ExecutionTimeout` surfaces as an `HC0045` error result (RS-24 verified HC0045 only for a delaying backend wrapper), and that `ctx.RequestAborted` fires at the timeout. Tests 3a-5 and 3b-7 accept `HC0045` or `request-timeout`.
6. BCL only, settled by the compile: `Utf8JsonWriter`, `JsonDocument.Parse` with `JsonDocumentOptions.MaxDepth`, `Task.Run`, `Lazy<Task<T>>`.

## 11. Orchestrator addendum (2026-12-17): research gaps settled by RS-26

Source: `.claude\worklog\research\RS-26-hotchocolate-16.8-api-gaps.md`. Each answer was compiled and run against HotChocolate 16.8.0. The transitive package check found no AspNetCore, Nitro or BananaCake package. These rulings override the fallbacks in §10.

1. **Variables.** Build the request with `OperationRequestBuilder.New().SetDocument(query).SetVariableValues(IReadOnlyDictionary<string, object?>).Build()` and pass it to `ExecuteAsync(IOperationRequest, ct)`. This path carries the caller's token. Parse the variables JSON into a Dictionary/List/long/double/string/bool/null tree. The `SetVariableValues(JsonDocument)` overload is an acceptable alternative.
2. **Input objects.** Use `InputObjectType<T>`, giving `PaginationInput { cursor: String, limit: Int = 50 }`. Read the argument with `ctx.ArgumentValue<PaginationInput?>("pagination")`. An explicit `limit: null` arrives as null, so the resolver applies `?? 50` itself. Test: `limit: null` → page size 50.
3. **Cost.** `ListSize` slicing through `pagination.limit` is **rejected at schema build**.
   - **Decision:** keep the AEC `pagination` input shape. Use `ListSize(assumedSize: 50)` with no slicing; 50 is the default page.
   - The real bounds on work are the store's hard 500 limit, depth 12, the 30 s timeout and the 16 KB result refusal. The cost analyzer is one more guard.
   - Calibrate `MaxFieldCost`/`MaxTypeCost` (`CostOptions`) from G3-G7 under this setting.
   - The G11 cost probe must still be refused, via deep nesting and breadth. If calibration cannot both admit G3-G7 and refuse G11-cost, stop and report.
   - The field-cost refusal code is HC0047. The type-cost code is unverified: tests assert "an error whose code starts with HC00", plus the specific code once observed. Record the observed code in the report.
4. **Error codes.** Use `throw new GraphQLException(ErrorBuilder.New().SetMessage(m).SetCode(code).Build())`. This gives `errors[0].extensions.code` even with `IncludeExceptionDetails = false`. Set `IncludeExceptionDetails = false` **explicitly**, because the default is `Debugger.IsAttached`. Drop the message-prefix fallback.
5. **Timeout.** `ExecuteAsync` returns HC0045 and does not throw. `RequestAborted` fires. A resolver that ignores the token holds the call open, so every store loop must pass `ctx.RequestAborted`; the store already checks its token. A caller-token cancel returns HC0049, not a throw. The service maps HC0045 to `request-timeout` and HC0049 to `cancelled` in its own envelope. Timeouts are skipped while a debugger is attached; note this as a doc remark only.

## 12. Orchestrator addendum 2 (2026-12-17): element-level trace (KG.3a finding)
The store's `Trace` follows out-edges only. From an element, it reaches connector nodes (`E1#1`) and never their owners, so `connectedElements` cannot answer "which elements are connected to this duct". Decision: `connectedElements` means **elements**, with depth counted in element hops. The work is in a new part **KG.3c**: the store plus the schema, after KG.2d-a and KG.3b commit (GraphStore.cs and GraphTypes.cs overlap).
- Store: add `GraphTraceResult TraceElements(string startKey, int maxDepth, int limit = 50, CancellationToken ct = default)` to `IGraphReader`/`GraphStore`.
  - BFS over elements. From element X: out `has-connector` → connector c → out `connects-to` → connector d → **in** `has-connector` (the in-adjacency index) → owner Y.
  - One element hop = depth+1. `viaEdgeKind` = "connects-to". `parentKey` = X's key.
  - Visited set by node slot. It is bounded by `MaxTraceDepth` and limit, charged to the same work budget as Trace, and `Truncated` follows Trace's rules. Start node not returned. Each owner returned once, at its minimum depth.
  - Mixed-document (link) connections are followed as stored.
- Schema: `Element.connectedElements(maxDepth, pagination)` resolves through `TraceElements`. `TraceHit.element` is the owner element. `TraceHit.node` stays (it is the element itself).
- The raw connector-level BFS stays reachable through `neighbours` (no change).
- Tests:
  - fixture chain e1-e2-e3-e4, depth 3 → e2, e3, e4 at depths 1, 2, 3;
  - depth 1 → e2 only;
  - a branching tee returns both branches once;
  - a cycle terminates;
  - the budget gives `truncated`;
  - start absent → store error code;
  - cancellation honoured.
- KG.3c also closes the KG.2d-a audit leftovers in GraphStore.cs/GraphStoreTests.cs:
  - F1: add two refusal cases to `Prune_UnderDelta_SimulationMirrors`: `[UpsertNode(E1#3), PruneChildren(E1, []), ReplaceOutEdges(E1#3, [])]`, and a stored `E1#2#9` with `[PruneChildren(E1, [E1#2#9]), ReplaceOutEdges(E1#2#9, [])]`. Each gives `unknown-key` with the Snapshot unchanged.
  - F2: pass 2 reuses pass 1's validated keep set per record index.

## 13. Orchestrator addendum 3 (2026-12-17): KG.3a audit FAIL, decisions for KG.3a-fix
This addendum amends §5.3, §5.5 rule 4 and §11.3.
1. **F1:** `overlaps` gets `.Cost(20000)`. At the 210,000 field limit that admits at most about 10 overlap calls per request. Re-run `CostCalibration_MeasuresRealOps`. The defaults stay unless G3-G7's max changes; if it does, re-derive with the §5.5 rule (2× max, rounded up) and report.
2. **F2: per-request row budget** (the binding work bound; the 16 KB refusal is only an output bound).
   - Add `GraphQueryOptions.MaxRowsPerRequest = 5000`.
   - Mechanism:
     - A request-scoped counter, created per request: an HC request-scoped service or `IRequestContext.ContextData` key, whichever RS-26/HC 16.8 supports. Verify it and prove it with a test; no static state.
     - Every resolver that returns a page or a list charges `items.Count` before returning: nodes, neighbours, level members, connectedElements, overlaps, documents, links, and any other list field.
     - Past the budget, it throws `Error("too-many-rows", "request would return more than 5000 rows; lower limit or narrow the selection")`.
   - Test: the auditor's two-level 500×500 shape (2 aliases) is refused with `too-many-rows`, allocates under 100 MB, and finishes under 1 s on the hub fixture. Use a smaller hub sized to exceed 5,000 rows.
   - A second test: one page of 500 passes.
3. **F3:** `nodes` gets `.Cost(1000)`.
4. **F4:** add a test using an `IGraphReader` decorator whose `Nodes` waits on its own `ct`, with a 300 ms timeout; the request must return in under 5 s. It must kill the mutant where store calls get `CancellationToken.None`.
5. **F5:** pin both HC defaults with tests: 2,049 fields gives HC0014, and a deep `__schema{types{fields{type{fields…` gives HC0086.
6. The calibration table and constants doc comments are updated with the new weights.

## 14. Orchestrator addendum 4 (2026-12-17): from the KG.6a audit (n3), for KG.3b
`Element.host` is typed `Element`, but the extractor emits `hosted-on` to `level`, `link-instance` and possibly `space`. KG.3b changes `host` to resolve to the `Node` interface, or to whatever common supertype the schema uses for any node kind, so non-element hosts are not dropped or errored. Add a test with an element hosted on a level.

## 15. Orchestrator addendum 5 (2026-12-17): KG.3a re-audit FAIL (N-F1), KG.3a-fix2 scope and KG.3b rules
This addendum amends §13.2: the budget refuses once, then short-circuits with no further error.

KG.3a-fix2 (files: GraphSchema.cs, GraphTypes.cs, GraphSchemaTests.cs):
1. **N-F1:** exactly ONE `too-many-rows` error per request, from the charge that trips the budget.
   - After the trip, every list or page resolver returns an empty payload (empty results, totalCount 0, cursor null, or an empty list) with NO store call and NO exception.
   - `EnsureRows` becomes a bool check (`IsTripped`) used for that short-circuit.
   - Test: the auditor's shape on a 20k-element store, `{nodes(kind:"element",pagination:{limit:500}){results{ z0…z207: neighbours{totalCount} }}}`, using 200-char aliases if they fit within the 64 KiB query, gives exactly 1 error with code too-many-rows, allocates under 250 MB, and finishes in under 3 s.
   - Reuse the auditor's probe at `C:\Users\MATTYC~1\AppData\Local\Temp\claude\s\060497419063\scratchpad\kg3a-reaudit-r1\probe\tests\RvtDevHarness.Tests.Unit\ReauditProbes.cs`.
   - Update the existing too-many-rows tests that asserted many errors.
2. **N-F3:** after the trip, `FirstNeighbour` and any other single-object resolver that makes a store call return null with no store call. The `MaxRowsPerRequest` doc comment states: "rows bound output; GraphQueryOptions.MaxTypeCost is the co-bound on resolver executions".
3. **N-F4:** test a tripped request followed by a sibling root `nodes`: it makes no store call.

KG.3b rules (binding, amending the 3b section):
4. If the request result has ANY error whose code is `too-many-rows`, drop `data` entirely.
5. Cap the error array at 20 entries plus `extensions.truncatedErrors: <n>`, applied before serialisation.
6. In the 16 KB rule, errors come first. When the result is over 16 KB and contains errors, return the (capped) errors, not `result-too-large`, with ErrorCode = the first error's code. `result-too-large` applies only to data-only results.
7. Check the error count before serialising, so a huge result is never serialised only to be refused.
8. Map HC0045 (timeout) and HC0049 to stable codes. Do not re-declare GraphFreshness (it lives in GraphSchema.cs). §14 (`host` as Node) applies.
