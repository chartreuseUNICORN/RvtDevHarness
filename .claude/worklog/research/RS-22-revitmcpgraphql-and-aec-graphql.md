# RS-22: GraphBIM/RevitMCPGraphQL source review and the Autodesk AEC Data Model GraphQL schema shape

**Fact Sheet** | **Date:** 2026-12-03

## Questions Addressed

- PART A (repo review, static reading only): A1 project facts; A2 packages; A3 server/threading; A4 schema as implemented (SDL); A5 relationships, parameters, links, MEP; A6 pagination/limits; A7 extension pattern; A8 reusable vs conflicting elements.
- PART B (Autodesk AEC Data Model API): B1 core types; B2 relationships and depth; B3 filtering, pagination, limits; B4 links / multiple models; B5 LLM/MCP guidance; B6 conventions a local schema could mirror.

## Sources consulted

- Repo `GraphBIM/RevitMCPGraphQL`, branch `master`, HEAD commit **`d9fcbdc42873a847dcccc8fd678a58aa1c9707ec`** (committed 2026-07-02T15:47:46Z, message "re"). Nothing was cloned, built or run. Raw prefix used below: `RAW` = `https://raw.githubusercontent.com/GraphBIM/RevitMCPGraphQL/master/` (the file contents were read from `master` at that SHA; line numbers are file-relative).
- Repo metadata: https://api.github.com/repos/GraphBIM/RevitMCPGraphQL (created 2025-08-17T14:51:18Z, pushed 2026-07-02T15:47:49Z, `"license": null`, 21 stars, `"fork": false`, 0 open issues, description "Revit MCP GraphQL , Just is the project hackathon on weekend."). Tree: https://api.github.com/repos/GraphBIM/RevitMCPGraphQL/git/trees/master?recursive=1
- Autodesk docs, official host. `LLMS` = https://aps.autodesk.com/llms-graphql.txt (Autodesk-published condensed docs, 2973 lines, includes a schema introspection snapshot at line 2971; fetched with a browser-like User-Agent because default curl got HTTP 406). `DOCS` = https://aps.autodesk.com/en/docs/aecdatamodel/v1/ (server-rendered pages, tags stripped locally; line numbers for DOCS pages are not stable, so I cite page + quoted text).
- Samples: `autodesk-platform-services/aps-aecdm-mcp-dotnet` README (api.github.com contents raw), repo metadata for `aps-aecdm-plant3D-mcp-python`.
- Not used: RS-23 (sibling), our repo's code.

---

## PART A: GraphBIM/RevitMCPGraphQL

### A1. Project facts

- Licence: README states "## License / MIT — © chuongmep.com" - `RAW`README.md#L201-L202. No `LICENSE` file: `RAW`LICENSE returns HTTP 404, and the root tree lists only `.cline, .gitignore, README.md, RevitMCPGraphQL.sln, RevitMCPGraphQL, TestRevitMCPGraphQL, docs, example, python-mcp` - https://api.github.com/repos/GraphBIM/RevitMCPGraphQL/git/trees/master. GitHub reports `"license": null`. So the licence rests on a README line only.
- README clone URL names a different owner: "git clone https://github.com/chuongmep/RevitMCPGraphQL.git" - `RAW`README.md#L27. Relationship between `chuongmep/` and `GraphBIM/` not verified (the API says `fork: false`).
- Activity: repo created 2025-08-17; last commit 2026-07-02 (SHA above); the first page of 100 commits spans 2025-08-17 to 2026-07-02 - https://api.github.com/repos/GraphBIM/RevitMCPGraphQL/commits?per_page=100. Description is "Just is the project hackathon on weekend" (metadata URL above). No tags/releases checked (UNVERIFIED).
- Maturity statement: "Most features validated on 2024/2025." - `RAW`README.md#L20. Test project `TestRevitMCPGraphQL/` exists (tree) but needs live Revit; its contents were not read.
- Revit versions: "Autodesk Revit 2021–2027 (multi-targeted)"; ".NET Framework 4.8 for Revit 2021–2024; .NET 8 for Revit 2025–2026; .NET 10 for Revit 2027" - `RAW`README.md#L20-L21. csproj: R21-R24 `net48` (L16-31), R25/R26 `net8.0-windows` (L32-39), R27 `net10.0-windows` (L40-43) - `RAW`RevitMCPGraphQL/RevitMCPGraphQL.csproj.

### A2. GraphQL library and every third-party package loaded in Revit

All from `RAW`RevitMCPGraphQL/RevitMCPGraphQL.csproj#L58-L74:
- `GraphQL.NewtonsoftJson` 8.5.0 (L59); `GraphQL.Server.All` 8.3.0 (L60). The runtime code uses only `GraphQL.DocumentExecuter`, `GraphQL.Types`, `GraphQL.NewtonsoftJson` (the `GraphQL.Server` hosting part is not used - see `HttpGraphQLServer.cs#L1-L10` below). Library is **GraphQL.NET** (graphql-dotnet), code-first (`ObjectGraphType`).
- `Microsoft.AspNetCore.Http.Abstractions` 2.3.0 (L61); `Microsoft.Extensions.Hosting.Abstractions` 9.0.8 (L65); on net8 only: `Microsoft.AspNetCore` 8.0.0, `Microsoft.AspNetCore.Hosting` 2.2.7, `Microsoft.Extensions.Hosting` 9.0.8 (L62-L64).
- `NPOI` 2.6.1 (L66, Excel import/export mutations). `CommunityToolkit.Mvvm` 8.4.0 (L73).
- Build/Revit-API packages: `Nice3point.Revit.Build.Tasks` 3.0.1, `Nice3point.Revit.Toolkit`, `.Extensions`, `.Api.RevitAPI`, `.Api.RevitAPIUI` at `$(RevitVersion).*` (L67-L71). A hard `Reference Include="RevitLookup"` with a user-profile HintPath (L82-L84).
- `CopyLocalLockFileAssemblies=true` (L11): all of the above are copied beside the add-in DLL. `UseWPF` true (L4).
- Dependency loading: `AppDomain.CurrentDomain.AssemblyResolve += AssemblyResolve` (`RAW`RevitMCPGraphQL/Application.cs#L17); the handler does `Assembly.LoadFrom(assemblyFilename)` from the add-in folder (#L161-L172).
- Conflict with our constraint "Revit API only inside Revit": see A8.

### A3. Server and threading

- Hosting: plain `System.Net.HttpListener` in-process. README: "Server/: lightweight HttpListener server and lifecycle manager" - `RAW`README.md#L193. `Application.cs#L12` declares `public static IWebHost? Host;` but `HttpGraphQLServer` is what runs (below); `Host` use not verified.
- Bind: prefixes `$"http://localhost:{port}/"` and `$"http://127.0.0.1:{port}/"` - `RAW`RevitMCPGraphQL/Server/HttpGraphQLServer.cs#L57-L58. Port: first free in 5000-6000 found by probing `TcpListener(IPAddress.Loopback, p)` - `RAW`RevitMCPGraphQL/Server/GraphQlServerManager.cs#L24, #L54-L74. README: "A free port between 5000–6000 is chosen automatically; a dialog shows the exact URL" - `RAW`README.md#L41.
- Authentication: none found. `grep -E "Authorization|Origin|Access-Control"` over `Server/*.cs` and `RevitUtils/*.cs` returned nothing. No CORS or Origin/Host check, no token.
- Request loop: single background `Task.Run`; `_listener.GetContext()` (#L81) then `HandleRequest` synchronously, so requests are strictly serial. Routes: `GET /` and `/health` (#L125), `/graphql` GET message/POST, else 404/405 (#L135-L157). Errors return 500 with `{errors:[{message:"Internal Server Error", detail: ex.Message}]}` (#L100-L107 approx). Schema built once at server start (#L69-L73).
- Execution: `executer.ExecuteAsync(...).GetAwaiter().GetResult()` - `HttpGraphQLServer.cs#L162-L171`. No `MaxDepth`, `ComplexityConfiguration`, timeout or CancellationToken is passed (grep for `Timeout|MaxDepth|ComplexityConfiguration` empty).
- Revit thread: `RevitDispatcher.Init` creates one `ExternalEvent` with a `ConcurrentQueue<Action>` handler (`RAW`RevitMCPGraphQL/RevitUtils/RevitDispatcher.cs#L20-L26, #L52-L70). `Invoke<T>` enqueues, calls `_extEvent.Raise()` (#L31), then blocks the HTTP thread with `tcs.Task.GetAwaiter().GetResult()` (#L32). `Execute` dequeues **one** action per raise (`if (_queue.TryDequeue(out var action)) action();`, #L66-L70). No timeout on the wait: if Revit never fires the event (modal dialog open, no idle), the HTTP thread blocks forever. Every resolver calls `RevitDispatcher.Invoke` separately, so one GraphQL request makes N UI-thread round trips.
- Dialogs: yes. `TaskDialog.Show("Error", "No active document found.")` (`GraphQlServerManager.cs#L21`), start dialog with the URL (#L28-L29), error dialog (#L35), stop dialogs (#L46, #L50). Document is captured once at Start: `Doc = commandData.Application.ActiveUIDocument?.Document` (#L18) and every resolver uses that stale host document via `getDoc()`.
- Start/Stop via ribbon buttons in an `IExternalApplication` panel "MCP GraphQl" - `RAW`RevitMCPGraphQL/Application.cs#L10-L47 approx.

### A4. Schema as implemented (reconstructed SDL)

Sources: `RAW`RevitMCPGraphQL/GraphQL/RevitQueryProvider.cs#L24-L55 (29 contributors), `RevitMutationProvider.cs#L23-L36` (11), each `*QueryContributor.cs` (`query.Field<...>("name")` and `QueryArgument`), `GraphQL/Types/*.cs`. GraphQL.NET maps `Field(x => x.Id)` on a `long` property by inference; the scalar name (`Long`) is **UNVERIFIED**, shown as `Long` below. Guessed parts marked `# UNVERIFIED`. Argument lists were read for elements, elementsById, elementsInBoundingBox, rooms, elementRelationship, links, families, familyInstances, familyTypes, views, levels, categories, materials; others only via grep of field names.

```graphql
scalar StringMap                      # StringMapScalarType.cs#L12-L16: "A key-value map of strings to strings."

type Query {
  health: String                                                # HealthQueryContributor.cs#L9 -> "ok"
  modelHealth(documentId: ID): ModelHealth
  document(documentId: ID): Document                            # args UNVERIFIED
  categories(limit: Int, documentId: ID): [Category]
  elements(categoryName: String, familyName: String, typeName: String, limit: Int, documentId: ID,
           isUnit: Boolean = true, isIncludeTypeParams: Boolean = false, parameterNames: [String]): [Element]
  elementsById(ids: [ID], documentId: ID, isUnit: Boolean = true, isIncludeTypeParams: Boolean = false,
               parameterNames: [String]): [Element]
  elementsInBoundingBox(minX: Float!, minY: Float!, minZ: Float!, maxX: Float!, maxY: Float!, maxZ: Float!,
                        limit: Int, documentId: ID, isUnit: Boolean = true, isIncludeTypeParams: Boolean = false,
                        parameterNames: [String]): [Element]
  elementRelationship(elementId: ID!, documentId: ID): ElementRelationship
  familyTypes(categoryName: String, familyName: String, limit: Int, documentId: ID): [FamilySymbol]
  families(categoryName: String, limit: Int, documentId: ID): [Family]
  familyInstances(categoryName: String, familyName: String, typeName: String, limit: Int, documentId: ID): [FamilyInstance]
  elementTypes(documentId: ID, limit: Int): [ElementTypeGraphType]   # args UNVERIFIED (documentId present in file per grep)
  rooms(limit: Int, documentId: ID): [Room]
  levels(limit: Int, documentId: ID): [Level]
  views(viewType: String, includeTemplates: Boolean, limit: Int, documentId: ID): [View]
  materials(limit: Int, documentId: ID): [Material]
  worksets / phases / designOptions / sheets / schedules / grids / warnings   # list fields; args UNVERIFIED
  links: [Link]                                                  # LinksQueryContributor.cs#L11 - no arguments
  projectInfo / projectLocation / units / coordinates / projectBasePoint / sharedBasePoint / basePoints
  activeView: View
  selection: [Int]
}

type Element { id: Long!  name: String  typeId: Long  bbox: BoundingBox  parameters: StringMap }   # ElementType.cs#L10-L33
type BoundingBox { minX: Float! minY: Float! minZ: Float! maxX: Float! maxY: Float! maxZ: Float! }   # ElementType.cs#L37-L47
type ElementRelationship { elementId: Long!  superComponentId: Long  hostId: Long
                           dependentIds: [ID]  joinedIds: [ID] }                                   # ElementRelationshipType.cs#L10-L14
type Link { id: Long!  name: String  path: String  isLoaded: Boolean }                              # LinkType.cs#L10-L13
type Room { id: Long!  name: String  number: String  parameters: StringMap  bbox: BoundingBox
            boundaries: [[[Float]]]  elementsInside: [ID] }                                         # RoomType.cs#L11-L40
type FamilyInstance { id name familyName typeName categoryName levelId parameters: [Parameter] }    # FamilyInstanceType.cs#L10-L16
type Level { id  name  elevation: Float!  parameters: [Parameter] }                                 # LevelType.cs#L10-L13
type ElementTypeGraphType { id name categoryName parameters: [Parameter] }                          # ElementTypeGraphType.cs#L10-L13
type Parameter { name: String  value: String }                                                      # ParameterType.cs#L10-L13
type Document { title: String!  pathName: String  isFamilyDocument: Boolean! }                      # DocumentType.cs#L10-L12
type ModelHealth { documentTitle warnings elementsTotal roomsTotal roomsUnplaced roomsPlaced areasTotal
  areasUnplaced levels phases viewsNotOnSheet viewsOnSheet viewsTotal viewTemplatesUsed importInstances
  linkedImports revitLinksTotal revitLinksLoaded revitLinksUnloaded inPlaceFamilies groups designOptions
  designOptionSets worksets workshared }                                                            # ModelHealthType.cs#L11-L35

type Mutation {   # RevitMutationProvider.cs#L23-L36; signatures per README L86-L96 (code for moveElements read: MoveElementsContributor.cs#L11-L14)
  setElementParameter(elementId: ID!, parameterName: String!, value: String!): Boolean
  setElementParametersBatch(inputs: [ElementParametersInput!]!): Boolean
  setElementType(elementId: ID!, typeId: ID!): Boolean
  moveElements(elementIds: [ID!]!, translation: VectorInput!): Boolean
  rotateElements(elementIds: [ID!]!, point: PointInput!, axis: VectorInput!, angle: Float!): Boolean
  deleteElements(elementIds: [ID!]!): Boolean
  createFamilyInstance(symbolId: ID!, location: PointInput!, levelId: ID, structuralType: String): ID
  duplicateView(viewId: ID!, withDetailing: Boolean): ID
  createSheet(titleBlockTypeId: ID, sheetNumber: String, sheetName: String): ID
  exportSchedulesToExcel(filePath: String!, scheduleIds: [ID]): String
  importScheduleFromExcel(filePath: String!, scheduleId: ID!): Int
}
```

README-versus-code mismatches (static reading):
- README lists `elementsByCategory(category: BuiltInCategoryEnum!, limit)` (`RAW`README.md#L76) and `activeViewAndSelection` (#L78). `grep -rn "elementsByCategory\|BuiltInCategoryEnum"` over `RevitMCPGraphQL/GraphQL` returned nothing; code registers `activeView` and `selection` instead (`ActiveViewAndSelectionQueryContributor.cs#L11, #L25`).
- The Python MCP server sends an `offset` argument (e.g. `RAW`python-mcp/revit_mcp_server.py#L97-L98) and selects `area` on rooms (#L127) and `linkType` on links (#L464). No `offset` argument exists in the C# (`grep -rn '"offset"'` empty), `RoomType` has no `area` (fields at RoomType.cs#L11-L40) and `LinkType` has no `linkType` (LinkType.cs#L10-L13). By static reading those Python calls would fail GraphQL validation; not run, so UNVERIFIED at runtime.

### A5. Relationships, parameters, links, MEP

- Traversal: **IDs only, no nested object fields.** `Element` has `typeId` but no `type`/`level`/`host` field resolving to an object (`ElementType.cs#L10-L33`). `ElementRelationship` returns `superComponentId`, `hostId`, `dependentIds`, `joinedIds` (`ElementRelationshipType.cs#L10-L14`). `FamilyInstance` has `levelId`, `Room` has `elementsInside: [ID]`. A client must follow IDs with `elementsById` in a second request.
- What `elementRelationship` computes (`ElementRelationshipQueryContributor.cs#L32-L51`): `(el as FamilyInstance)?.SuperComponent?.Id?.Value`, `(el as FamilyInstance)?.Host?.Id?.Value`, `el.GetDependentElements(null)`, `JoinGeometryUtils.GetJoinedElements(doc, el)`; the last two inside `try { } catch { }` (errors swallowed). Description string: "Get relationships for an element: super component, host, dependents, joined elements." (#L15). Host/super only for `FamilyInstance`; walls/floors/etc. return null host.
- Room containment is computed by a point-in-polygon test (`RoomsQueryContributor.cs#L86-L166`): candidates via `BoundingBoxIntersectsFilter`, test points from `LocationPoint` / `LocationCurve` / bbox corners, XY only, `PointInPolygon.IsPointInLoops2D`. Boundaries use `SpatialElementBoundaryLocation.Finish` (#L52-L56). It does not use `Room`/`Space` APIs for containment (`FamilyInstance.Room`, `Phase`).
- Parameters: **strings only**. `ParameterType` is `{name, value}` with `Value` a string (`ParameterType.cs#L10-L13`); `ParameterValueFormatter.GetValue(p, doc, isUnit)` produces the string (`CombinedParametersBuilder.cs#L22`). `Element.parameters` is a `StringMap` scalar that serializes a `Dictionary<string,string>` and keeps the first occurrence on name collision (`ElementType.cs#L17-L33`). Parameter writes also take strings: "Parameter setting currently uses string values; typed storage handling can be extended" - `RAW`README.md#L106. Optional `parameterNames` filter is case-insensitive and `isIncludeTypeParams` merges type params (`CombinedParametersBuilder.cs#L16-L47`).
- Links: `links` lists `RevitLinkInstance` as `{id, name, path, isLoaded}` (`LinksQueryContributor.cs#L17-L26`). Most queries accept `documentId: ID` = "Optional: RevitLinkInstance element id. If omitted or invalid, uses the active document." (e.g. `ElementsQueryContributor.cs#L20`). `DocumentResolver.ResolveDocument(hostDoc, long? documentId)` does `hostDoc.GetElement(new ElementId(documentId.Value)) as RevitLinkInstance` then `GetLinkDocument()` and **returns the host document if the id is invalid or the link is unloaded** (`RAW`RevitMCPGraphQL/RevitUtils/DocumentResolver.cs#L29-L44) - a silent fallback that can return host data for a bad link id. A name-based overload exists (#L15-L22) but the contributors read `long?`. `links`, `activeView`, `selection`, `health` take no `documentId` (grep -L documentId).
- Link geometry: no `Transform`/`GetTotalTransform` anywhere (`grep -i "Transform"` over all `.cs` hit only `ElementTransformUtils.MoveElements` in `MoveElementsContributor.cs#L33`). Bounding boxes/room boundaries from a link are in the link's own coordinates, with no host-space conversion. Cross-model relations are not modelled.
- MEP: **none.** `grep -i "connector|MEPSystem|PipingSystem|Duct|GetMEPModel"` over all `.cs` returned no match. No connector, system, or flow data.

### A6. Pagination, limits, filtering, result size

- Pagination: `limit: Int` only; **no offset, no cursor** in C# (see A4 mismatch). `limit` is applied *after* materialising everything: `elems.Select(... BuildCombinedParameters ... BuildBBoxDto).ToList(); if (limit.HasValue) list = list.Take(limit.Value).ToList();` - `ElementsQueryContributor.cs#L93-L104`; same pattern in bounding-box (#L235-L249) and rooms (#L180, after computing all boundaries and containment). With no `limit` the whole model is returned.
- Python wrapper sets "Default limit: 100 items per request; Maximum limit: 1000 items per request" client-side (`RAW`python-mcp/revit_mcp_server.py#L27-L28, `min(limit, 1000)` at #L96) and a request timeout of 10 s (`REVIT_GRAPHQL_TIMEOUT` default "10", #L56, #L64). No byte-size cap.
- Filtering: equality args only: `categoryName` (exact `Category.Name`, silently ignored if no match: `ElementsQueryContributor.cs#L43-L55`), `familyName`/`typeName` case-insensitive (#L60-L91), `parameterNames`, bounding box (`BoundingBoxIntersectsFilter(outline, true)`, `ElementsInBoundingBoxQueryContributor.cs#L233`). No operators, no parameter-value filters. `elements` uses `WhereElementIsNotElementType()` (#L42).
- `elementsById(ids: [ID])` reads `ctx.GetArgument<List<int>>("ids")` and builds `new ElementId((long)id)` (`ElementsByIdQueryContributor.cs#L276, #L289-L295`): ids are narrowed to 32-bit. Revit 2024+ ElementIds are 64-bit (`Id.Value` is `long`, used elsewhere), so ids above `int.MaxValue` cannot be requested (by static reading).

### A7. Extension pattern

- `IQueryContributor { void Register(ObjectGraphType query, Func<Document?> getDoc); }` - `RAW`RevitMCPGraphQL/GraphQL/Queries/IQueryContributor.cs#L5-L8. `IMutationContributor { void Register(ObjectGraphType mutation, Func<Autodesk.Revit.DB.Document?> getDoc); }` - `RAW`RevitMCPGraphQL/GraphQL/Executes/IMutationContributor.cs#L5-L8.
- Registration is a hard-coded array: `var contributors = new IQueryContributor[] { new Queries.HealthQueryContributor(), ... }; foreach (var c in contributors) c.Register(query, _getDoc);` - `RevitQueryProvider.cs#L24-L58`. No reflection/discovery. Root types are named explicitly "to avoid duplicate 'Object' types" (#L19-L21).
- Example (`LinksQueryContributor.cs#L11-L31`): `query.Field<ListGraphType<LinkType>>("links").Resolve(_ => RevitDispatcher.Invoke(() => { var doc = getDoc(); ... new FilteredElementCollector(doc).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>().Select(i => new LinkDto {...}) ... }));`
- DTO + graph-type pairs: `public sealed class LinkType : ObjectGraphType<LinkDto>` with `Field(x => x.Id); Field(x => x.Name, nullable: true);` - `LinkType.cs#L6-L14`.
- Mutations have no gate/approval and some resolve `getDoc()` outside the dispatcher: `MoveElementsContributor.cs#L18` reads `getDoc()` before `RevitDispatcher.Invoke`; the `Transaction` is inside the dispatcher (#L27-L41).

### A8. Reusable under our constraints vs conflicting

Reusable (design ideas, not code that depends on packages):
- Contributor-per-root-field registration (A7) mapping cleanly to a code-first schema, one file per query family.
- DTO + graph type pairs; a `documentId` argument naming a link instance (A5) as the cross-model selector; `parameterNames` allow-list to bound payload (`ElementsQueryContributor.cs#L23, #L35-L37`); `isIncludeTypeParams` flag; element `bbox`.
- Revit calls worth reusing as *API names*: `RevitLinkInstance.GetLinkDocument()`, `FamilyInstance.SuperComponent/Host`, `Element.GetDependentElements(null)`, `JoinGeometryUtils.GetJoinedElements`, `SpatialElement.GetBoundarySegments(SpatialElementBoundaryOptions)` (all shown in the files cited above).
- Health-style summary query (`modelHealth`, `ModelHealthType.cs#L11-L35`).

Conflicts:
- "Code inside Revit references only the Revit API": the add-in ships GraphQL.NET, Newtonsoft, ASP.NET Core, NPOI, CommunityToolkit.Mvvm, `RevitLookup` (A2) and loads them via `AssemblyResolve`/`LoadFrom` (`Application.cs#L17, #L161-L172`). Conflicts with zero-dependency in-Revit code.
- "No in-Revit web server": `HttpListener` hosted in Revit (A3). Conflicts.
- "No dialogs": `TaskDialog.Show` on start/stop/error (A3). Conflicts.
- "Read-only LLM surface": 11 mutations including `deleteElements`, `setElementParameter`, Excel file I/O with a caller-supplied `filePath`; no gate (A7). Conflicts; they would have to be dropped.
- "GraphQL engine outside Revit": engine and per-resolver UI-thread calls run in the Revit process; one request = many ExternalEvent round trips (A3). Conflicts with the extract-then-query split.
- "16 KB cap per tool call": limit applied after full materialisation, no byte cap, no default limit (A6). Conflicts.
- "Linked models, connectivity, containment": IDs only, no link transform, silent host fallback, no MEP (A5). Does not meet the coverage requirement.
- No authentication/Origin check/session token on the listener (A3). Weaker than our existing rails.
- Licence is a README line, no LICENSE file (A1).

---

## PART B: Autodesk AEC Data Model GraphQL

Evidence for type/field shapes is the introspection snapshot embedded in `LLMS`#L2971 (JSON; I parsed it locally and list types below). The snapshot reports `"mutationType":null` and a `Subscription` type, whereas the current `DOCS` Element page also lists extension-property payloads and a `components` field not present in the snapshot, so the snapshot is older than the live docs. Treat the SDL as shape, not as an exact current schema.

### B1. Core types and nesting

- Endpoint: `https://developer.api.autodesk.com/aec/graphql`, POST, 3-legged token, scopes "data:read data:create data:write" - `LLMS`#L108-L145 approx (the curl example at L133).
- Hierarchy diagram: `Hub "1" --> "many" Project`, `Project --> Folder`, `Folder --> ElementGroup`, `ElementGroup "1" --> "many" Element`, `Element --> Property`, `PropertyDefinition --> Property` - `LLMS`#L2960-L2966.
- Reconstructed SDL (from the introspection snapshot, `LLMS`#L2971; `!` marks non-null):

```graphql
type Query {
  hubs(filter: HubFilterInput, pagination: PaginationInput): Hubs
  projects(hubId: ID!, filter: ProjectFilterInput, pagination: PaginationInput): Projects
  elementGroupsByProject(projectId: ID!, filter: ElementGroupFilterInput, pagination: PaginationInput): ElementGroups!
  elementGroupAtTip(elementGroupId: ID!): ElementGroup
  elementsByElementGroup(elementGroupId: ID!, filter: ElementFilterInput, pagination: PaginationInput): Elements
  elementsByElementGroups(elementGroupIds: [ID!]!, filter: ElementFilterInput, pagination: PaginationInput): Elements
  elementsByProject(projectId: ID!, filter: ElementFilterInput, pagination: PaginationInput): Elements
  elementAtTip(elementId: ID!): Element
  propertyDefinitionsByElementGroup(elementGroupId: ID!, filter: PropertyDefinitionFilterInput, pagination: PaginationInput): PropertyDefinitions!
  distinctPropertyValuesInElementGroupByName(elementGroupId: ID!, name: String!, filter: ElementFilterInput, pagination: PaginationInput): DistinctPropertyValuesCollection
  # also: elementsByHub, elementsByFolder, elementsByElementGroupAtVersion, elementGroupByVersionNumber, elementGroupExtractionStatus, hub, project, folder ...
}
type Element {
  id: ID!  name: String!
  properties(filter: PropertyFilterInput, pagination: PaginationInput, includeReferencesProperties: String): Properties!
  references(filter: ReferencePropertyFilterInput, pagination: PaginationInput): ReferenceProperties
  referencedBy(name: String!, filter: ElementFilterInput, pagination: PaginationInput): Elements
  alternativeIdentifiers: ElementAlternativeIdentifiers
  elementGroup: ElementGroup
  createdBy: User  createdOn: DateTime  lastModifiedBy: User  lastModifiedOn: DateTime
}
type ElementAlternativeIdentifiers { externalElementId: ID!  revitElementId: ID }
type Elements { totalCount: Int  pagination: Pagination  results: [Element]! }
type Property { name: String!  displayValue: String  value: PropertyValue  definition: PropertyDefinition! }
type ReferenceProperty { name: String!  displayValue: String  definition: PropertyDefinition  value: Element }
type PropertyDefinition { id: ID!  name: String!  specification: String  units: Units  description: String
                          isHidden: Boolean  isArchived: Boolean  isReadOnly: Boolean  shouldCopy: Boolean
                          collection: PropertyDefinitionCollection }
type Pagination { cursor: String  pageSize: Int }
```
- Doc page for Element (current): "id ID! Globally unique identifier for an Element ... properties Properties! ... references ReferenceProperties Represents information that further defines the Element (e.g. Type data) ... referencedBy Elements Elements which have references to the current element ... name String! The name of relationship to find references for ... components ECSComponents!" - `DOCS`reference/objects/element (fetched with a User-Agent header).
- ElementGroup (one Revit model/file version): fields `id, name, elements(filter, pagination), propertyDefinitions, version, versionHistory, createdBy..., alternativeIdentifiers, parentFolder` - `DOCS`reference/objects/elementgroup and `LLMS`#L2971.
- Element ids are opaque base64 strings; the Revit id is exposed separately as `alternativeIdentifiers.revitElementId` (snapshot, `LLMS`#L2971). `ElementFilterInput` also takes `revitElementId: [String!]` (same snapshot).

### B2. Relationships and traversal depth

- Relationships are **named references** stored as properties: `Element.references` returns `ReferenceProperty{ name, displayValue, definition, value: Element }`, so a reference value is itself an `Element` (nestable). Reverse direction: `referencedBy(name: String!)` returns `Elements` that reference the current element under that name (snapshot, `LLMS`#L2971).
- Example, forward (`LLMS`#L849): `elementsByElementGroup(... pagination:{limit:20}) { results { id name properties{...} references{ results{ name displayValue value{ properties{ results{ name value displayValue } } } } } } }`.
- Example, reverse (`LLMS`#L861): `referencedBy(name: "Type") { results { id name properties { results { name value } } } }`. Another: `referencedBy (name: "Level", filter: { query: $referencefilter}) { results { name properties (filter: {names: ["Family Name","Element Name"]}) {...} } }` (`LLMS`#L1215). Reference names appearing in Autodesk's examples are `"Type"` and `"Level"` only; **a complete list of reference names was not found** (UNVERIFIED).
- Shortcut: `properties(includeReferencesProperties: "Type", filter: {names: [...]})` returns the referenced element's properties inline (`LLMS`#L796).
- Per the page text: the snippet "includeReferencesProperties String Must be set to the reference name" (`DOCS`reference/objects/element).
- Depth: nesting is limited by the query point cost, not a documented depth number: error text "Query point value 1231 exceeds maximum allowed query point value 1000. To reduce point value, consider setting a lower pagination limit or reducing the number of fields requested." - `LLMS`#L404; per-minute quota error "Query point value per minute quota exceeded with point value 231 and remaining quota 69" (#L400); the response carries `extensions.pointValue.requestedQueryPointValue` (#L408). A fixed depth limit was not found (UNVERIFIED).
- Whether MEP connector or host/join relationships exist as reference names: not found in the pages read (UNVERIFIED).

### B3. Filtering, pagination, limits

- Two filter forms, combinable: standard filter fields on `ElementFilterInput` (`query, name, nameWithComparator, properties, references, createdBy, lastModifiedBy, elementId, revitElementId`; `ElementReferenceFilterInput{ name: String!, referenceId: [String!]! }`) and an RSQL string in `filter.query` - snapshot `LLMS`#L2971; "You can combine both approaches - use Standard Filtering fields alongside the RSQL query field" - `DOCS`developers_guide/filtering/advanced-filtering. (A web-search summary says one doc example shows a combined request rejected; not confirmed.)
- RSQL syntax (`DOCS`developers_guide/filtering/advanced-filtering): `property.name.<Name>==value` (case-insensitive), `=caseSensitive=`, `!=`, `=contains=`, `=startsWith=`, `=endsWith=`, numeric/date `< > <= >=` ("Float comparison values need to be specified using decimal digits"), `property.id.<id>==value`, `and` / `or` with parentheses. Examples quoted: `(property.name.category==Walls or property.name.category==Windows) and property.name.Length>5.0`; `'property.name.Element Name'==NameOfElement` (single quotes required when names contain spaces); `property.name!=Perimeter` ("Returns elements without the property Perimeter").
- Pagination: cursor based. `PaginationInput{ cursor: String, limit: Int }`; the page returns `pagination{ cursor pageSize }`; "If you do not set a page limit, the query will return responses based on the default page limit" - `DOCS`developers_guide/pagination; `LLMS`#L314-L380.
- Page limits (table on `DOCS`developers_guide/pagination): Hubs 100 default/200 max; Projects 100/200; Folders 100/200; Elementgroups 50/100; Versions 50/100; **Elements 50/500**; **Properties 100/500**.
- `totalCount` exists on `Elements` but a web-search summary says it is populated only for some queries (`elements`, `elementsByElementGroup`, `ElementGroup.elements`, `Element.referencedBy`); I did not verify that from the reference page (UNVERIFIED).
- Rate limit: see B2 point-value errors (`LLMS`#L381-L408); maximum per-query value 1000 per the quoted error.

### B4. Revit links / multiple models

- "Linked Revit Models are currently not supported." - `DOCS`developers_guide/knownlimitations (Known Limitations page, first bullet).
- Multiple models: each Revit file version is one `ElementGroup`; `elementsByElementGroups(elementGroupIds: [ID!]!)`, `elementsByProject`, `elementsByHub` query across groups (`LLMS`#L2971 snapshot). `ElementGroup.alternativeIdentifiers` and `fileUrn` filter identify the source file (`LLMS`#L189 `"fileUrn": ...` example). How a link instance relates to its source group: not documented in pages read (UNVERIFIED).

### B5. LLM / MCP guidance from Autodesk

- Official docs and samples that exist: `autodesk-platform-services/aps-aecdm-mcp-dotnet` ".NET MCP Server to connect with Claude Desktop, AEC Data Model API and the Viewer", tools `GetToken, GetHubs, GetProjects, GetElementGroupsByProject, GetElementsByElementGroupWithCategoryFilter, RenderModel, HighLightElements`; "With these tools, you can use natural language to query the data from your elementgroups using the AEC Data Model API." - https://api.github.com/repos/autodesk-platform-services/aps-aecdm-mcp-dotnet/contents/README.md (lines 29-41; MIT licence, last push 2026-03-19). Sample status, not a supported product.
- Autodesk blog: "Talk to Your BIM: Exploring the AEC Data Model with MCP Server + Claude" - https://aps.autodesk.com/blog/talk-your-bim-exploring-aec-data-model-mcp-server-claude (three stages; final stage is the .NET AEC Data Model server).
- `aps-aecdm-plant3D-mcp-python`: "A Python MCP server that lets an AI agent read Plant 3D design data through the Autodesk AEC Data Model (AECDM) GraphQL API" (MIT, pushed 2026-10-15) - https://api.github.com/repos/autodesk-platform-services/aps-aecdm-plant3D-mcp-python.
- Autodesk publishes an LLM-oriented condensed schema/docs file: https://aps.autodesk.com/llms-graphql.txt (this is `LLMS`).
- A general web search (not verified against the pages) reported an "Autodesk MCP Servers" page (https://www.autodesk.com/solutions/autodesk-ai/autodesk-mcp-servers, returned HTTP 403 to curl) listing Revit, Fusion and "Model Data Explorer" servers, and a 2026-06-17 AEC blog "Revit Public MCP Server" (https://www.autodesk.com/blogs/aec/2026/06/17/revit-public-mcp-server/). Whether any official server runs AEC Data Model queries: UNVERIFIED.

### B6. Conventions a local schema could mirror

Observed in the Autodesk schema (B1-B3), listed as facts, not recommendations:
- Collection wrapper: every list is `{ results: [T], pagination { cursor pageSize } }`; some add `totalCount` (`Elements`).
- Arguments `filter: <X>FilterInput` and `pagination: PaginationInput { cursor, limit }` on every collection field.
- `Element { id, name, properties(...), references(...), referencedBy(name:...), alternativeIdentifiers { externalElementId revitElementId }, elementGroup }`; property as `{ name, displayValue, value, definition { id name specification units } }`.
- Relationships by *name* (`"Type"`, `"Level"`) rather than separate typed fields; reverse via `referencedBy(name:)`.
- Entry points by scope: `elementsByElementGroup`, `elementsByProject`, `elementAtTip`, `propertyDefinitionsByElementGroup`, `distinctPropertyValuesInElementGroupByName`.
- Property-name filter strings `property.name.<Name>` and `property.id.<id>`, with `filter.query` for RSQL and `filter.properties:[{name,value}]`, `filter.references:{name, referenceId}` for the standard form.
- Per-query cost cap and `extensions.pointValue` in responses.

---

## Not verified

- Whether `GraphBIM/` and `chuongmep/` are the same maintainer (README clone URL differs); presence of tags/releases; test project contents.
- GraphQL scalar name emitted for `long` Revit ids (`Long` assumed); argument lists for `document`, `elementTypes`, `worksets`, `phases`, `designOptions`, `sheets`, `schedules`, `grids`, `warnings`, `coordinates`, `projectInfo` (only field names grepped).
- Runtime behaviour: nothing was built or run, so the Python-vs-C# schema mismatches (offset/area/linkType/elementsByCategory) and the int-narrowing of `elementsById` are static-reading conclusions. Whether `Application.Host` (`IWebHost`) is ever used.
- AEC Data Model: complete list of reference names (only "Type" and "Level" seen); presence of MEP/connector/host/join references; a documented traversal depth limit; `totalCount` population rules; whether any official Autodesk MCP server queries the AEC Data Model (Autodesk MCP page returned 403); the rate-limit page's quota figures (only error-message text seen); the introspection snapshot's age.
- URLs tried that failed: `https://aps.autodesk.com/en/docs/aecdatamodel/v1/developers_guide/overview/` and `.../aecdm-graphql/` with plain curl (HTTP 406; fixed with a User-Agent header); `.../developers_guide/known-limitations` (404; the working slug is `knownlimitations`); `.../developers_guide/aec-ratelimit`, `rate-limits` (404); https://www.autodesk.com/solutions/autodesk-ai/autodesk-mcp-servers (403).
