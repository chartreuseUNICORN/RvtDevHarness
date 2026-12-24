# RS-26: Hot Chocolate 16.8.0 API gaps for WP-KG.3

- Date: 2026-12-17
- Package: `HotChocolate` 16.8.0 only (net8.0). No `HotChocolate.AspNetCore`, no Nitro, no BananaCake.
- Questions: the five open items in `.claude\worklog\wp\WP-KG.3.md` s10 (gaps 1-5).
- Source tag: `ChilliCream/graphql-platform` tag `16.8.0`, commit `c07088f29b2e82da5a55d5a8b4279c95b96df993` (from `https://api.github.com/repos/ChilliCream/graphql-platform/git/ref/tags/16.8.0`, HTTP 200). Raw files pulled from `https://raw.githubusercontent.com/ChilliCream/graphql-platform/16.8.0/<path>`.
- Compiled-and-run evidence: scratch console `C:\Users\MATTYC~1\AppData\Local\Temp\claude\s\060497419063\scratchpad\hc168\` (`hc168.csproj`, `Program.cs`, `CostProbe.cs`, `bad.cs`). Built Release, net8.0, `dotnet 8.0.428` SDK. Transcripts: `...\hc168\run-q1.txt`, `run-q4.txt`, `run-q5.txt`, `run-q3b.txt`, `run-sdl.txt`.
- NuGet XML docs read: `C:\Users\mattycakes\.nuget\packages\<pkg>\16.8.0\lib\net8.0\*.xml` (cited below as `XML:<file>#L<n>`).
- Bakeoff reference (RS-24): `.claude\worklog\research\RS-24-graphql-graph-bakeoff\Schema.cs:30-39` uses the same options and the `AddCostAnalyzer` comment. Its `Program.cs:120` uses the string-based `ExecuteAsync(doc, vars)`, which is not the builder path asked about here.
- Earlier sheet RS-23 was not re-verified; no fact here relies on it.

Status key: VERIFIED = ran in the scratch project; SOURCE = read in the tagged source (raw URL + line); XML = read in the NuGet package docs; UNVERIFIED = not settled.

## Transitive check (done)

- `dotnet list hc168.csproj package --include-transitive` in the scratch project (file `...\hc168\transitive-full.txt`).
- Top-level: `HotChocolate 16.8.0`. Transitive: 48 packages, including `GreenDonut*`, `HotChocolate.*` (CostAnalysis, Execution, Types, Language, Validation, ...) at 16.8.0, and `Microsoft.Extensions.DependencyInjection(.Abstractions) 8.0.x`, `Microsoft.Extensions.Options 8.0.0`, `System.IO.Pipelines 8.0.0`.
- `grep -ci "aspnetcore|nitro|banana"` on that file: **0 matches**. VERIFIED.

## Q1. Variables through `IOperationRequest` + cancellation

Status: VERIFIED (builder, overloads, shapes). Cancellation: VERIFIED (see Q5).

- Builder class is `OperationRequestBuilder` in namespace `HotChocolate.Execution`; factory is `public static OperationRequestBuilder New() => new();` and `public IOperationRequest Build()`. Runtime type of `Build()` was `HotChocolate.Execution.OperationRequest`, `is IOperationRequest` true. VERIFIED (`run-q1.txt`, line "Q1 build type"). SOURCE: `https://raw.githubusercontent.com/ChilliCream/graphql-platform/16.8.0/src/HotChocolate/Core/src/Execution.Abstractions/Execution/OperationRequestBuilder.cs#L520` and `#L577`.
- The setter is `SetVariableValues` (not `SetVariableValuesSet`). Overloads, all in `OperationRequestBuilder.cs`:
  - `SetVariableValues([StringSyntax("json")] string variableValues)` (#L142)
  - `SetVariableValues(JsonDocument? variableValues)` (#L158)
  - `SetVariableValues(IEnumerable<KeyValuePair<string, JsonElement>>? variableValues)` (#L188)
  - `SetVariableValues(IReadOnlyDictionary<string, object?>? variableValues)` (#L237; `[RequiresUnreferencedCode]` at #L236)
  - `SetVariableValues(IReadOnlyList<IReadOnlyDictionary<string, object?>>? variableValueSets)` (batch, #L264)
- The dictionary overloads call `JsonSerializer.SerializeToDocument(variableValues, JsonSerializerOptionDefaults.GraphQL)` (#L247), so any System.Text.Json-serializable CLR value works. Passing `null` clears the variables (#L239-#L245). SOURCE as above.
- Execution: `IRequestExecutor.ExecuteAsync(IOperationRequest request, CancellationToken cancellationToken)`, documented as "Returns the execution result" (`XML:HotChocolate.Execution.Abstractions.xml#L1733-L1745`). VERIFIED by call in `RunAsync` (compiles and runs).
- Accepted value shapes, all VERIFIED with `query Q($p: PaginationInput, $f: NodeFilterInput) { probe(pagination: $p, filter: $f) }`:
  - A: `Dictionary<string, object?>` with nested `Dictionary<string, object?>` and `long` (`7L`) -> `pagination[Object]=cursor=abc limit=7 filter=NULL` (`run-q1.txt`, "Q1-A").
  - B: a tree produced from `JsonDocument` by a recursive converter: objects -> `Dictionary<string, object?>`, arrays -> `List<object?>`, integers -> `long` (via `TryGetInt64`), other numbers -> `double`, strings, `true`/`false` -> `bool`, `null` -> `null`. Result: `cursor=abc limit=7 filter=kind=Wall nameContains=<null>` (`run-q1.txt`, "Q1-B"). This confirms that a JSON `null` inside a nested dictionary arrives as null.
  - C: raw JSON string `SetVariableValues("""{"p":{"limit":7}}""")` -> `limit=7` (Q1-C).
  - D: `SetVariableValues(JsonDocument.Parse(...))` -> `limit=9` (Q1-D).
  - E: boxed `int` (not `long`) -> `limit=11` (Q1-E).
  - F: `double` `7.0` into an `Int` variable -> coerced to `limit=7`, no error (Q1-F).
- NOT run: a `List<object?>` value for a list-typed variable (the probe schema has no list-typed argument); a non-integral double such as `7.5` into `Int` (not tested). Both UNVERIFIED for those inputs; the `List<object?>` shape is allowed by the source above but not exercised.

Snippet (ran):
```csharp
var vars = new Dictionary<string, object?>
{
    ["p"] = new Dictionary<string, object?> { ["limit"] = 7L, ["cursor"] = "abc" },
};
var req = OperationRequestBuilder.New()
    .SetDocument("query Q($p: PaginationInput) { probe(pagination: $p) }")
    .SetVariableValues(vars)
    .Build();                                   // IOperationRequest
var result = await executor.ExecuteAsync(req, ct);   // return type named in the XML only as "execution result"; the variable was not typed in the run
```

Gotchas:
- Use `long` for integers from JSON; the tree converter in B is the pattern to copy.
- Do not pass the raw `JsonElement` values in a `Dictionary<string, object?>`: the overload that takes `IEnumerable<KeyValuePair<string, JsonElement>>` exists for that case (#L188) and was not run.

## Q2. Code-first input objects, absent vs null, argument default

Status: VERIFIED.

- Declaration (ran, `Program.cs`):
```csharp
public sealed class PaginationInput { public string? Cursor { get; set; } public int? Limit { get; set; } }

public sealed class PaginationInputType : InputObjectType<PaginationInput>
{
    protected override void Configure(IInputObjectTypeDescriptor<PaginationInput> d)
    {
        d.Name("PaginationInput");
        d.Field(x => x.Cursor).Type<StringType>();
        d.Field(x => x.Limit).Type<IntType>().DefaultValue(50);
    }
}
```
- Printed SDL (ran, `run-sdl.txt` lines 44-47): `input PaginationInput { cursor: String, limit: Int = 50 }` printed as a block: `cursor: String` and `limit: Int = 50`. The filter input `NodeFilterInput { kind: String, nameContains: String }` is declared the same way (`run-sdl.txt` lines 39-42).
- Argument-level default (ran): `.Argument("pagination", a => a.Type<PaginationInputType>().DefaultValue(new PaginationInput { Limit = 50 }))` prints `probeDefault(pagination: PaginationInput = { cursor: null, limit: 50 })` (`run-sdl.txt` line 8).
- Reading in a resolver (ran): `var p = ctx.ArgumentValue<PaginationInput?>("pagination");` Source doc: `XML:HotChocolate.Types.xml#L26565` (`ArgumentValue<T>(string)`).
- Results table (ran, `run-q1.txt` "Q2" lines):

| Query | Resolver sees |
|---|---|
| `probe` (absent) | `p == null`, `ArgumentKind` = `Null` |
| `probe(pagination: null)` | `p == null`, `ArgumentKind` = `Null` |
| `probe(pagination: {cursor:"x"})` | `cursor=x`, `limit=50` (field default applied, field absent) |
| `probe(pagination: {limit: null})` | `cursor=<null>`, `limit=<null>` (explicit null stays null) |
| `probe(pagination: {limit: 3})` | `limit=3` |
| `probe(pagination: {})` | `limit=50` (absent field takes default) |
| `probeDefault` (absent) | `pagination` = `{cursor:null, limit:50}`, `ArgumentKind` = `Object` (default applied) |
| `probeDefault(pagination: null)` | `p == null` (explicit null overrides the argument default) |

- `ArgumentKind(string)` is documented as "Gets the value-kind of a specific field argument" (`XML:HotChocolate.Types.xml#L26607`). It reports `Null` for both absent and explicit null at the argument level (ran), so do not use it to tell the two apart.

Snippet (ran): `var limit = p?.Limit ?? GraphStore.DefaultLimit;` is needed in the resolver because an explicit `limit: null` reaches the resolver as null.

Gotchas:
- The SDL default for `limit` applies only when the field is ABSENT. An explicit `limit: null` (or `"limit": null` in variables) is null. The WP rule "limit null means 50" must be coded in the resolver.
- The argument default applies only when the argument is absent, not when it is explicitly null (verified).
- `int?` gives a nullable `Int` in the SDL; `int` would be `Int!`.

## Q3. Cost analysis

Status: VERIFIED for the nested-slicing answer, option members, and HC0047. Type-cost error code UNVERIFIED.

- Nested slicing on `pagination.limit`: NOT SUPPORTED. Verified by compile-and-run (`bad.cs` probe; output in `run-q3.txt` line 2):
  - `ListSize(assumedSize: 500, slicingArguments: ImmutableArray.Create("pagination.limit"), ...)` throws at schema build: `System.InvalidOperationException: The @listSize argument 'slicingArguments' at 'Query.itemsDotted' has an unexpected value (["pagination.limit"]).`
  - SOURCE: `https://raw.githubusercontent.com/ChilliCream/graphql-platform/16.8.0/src/HotChocolate/CostAnalysis/src/CostAnalysis.Core/Index/CostSchemaIndexBuilder.cs#L596-L631` (`ReadStringList`, calls `ValidateName` at #L608 and #L626) and `#L633-L643` (`ValidateName`: `if (!name.IsValidGraphQLName()) throw ThrowHelper.InvalidListSizeArgument(...)` at #L639). A dot is not a valid GraphQL name.
  - Measured nested behaviour (min passing cost, `run-q3b.txt`): `itemsNested(pagination:{limit:1})` needs `MaxTypeCost` 502, same as `limit:500` (502), and `itemsNested` with no argument (502). So the nested `limit` is ignored and the `assumedSize` of 500 is used.
  - Top-level slicing works (same run): `itemsTop(limit:1)` needs `MaxTypeCost` 3; `itemsTop(limit:500)` needs 502. The `limit` argument drives the list size.
  - Derived recommendation (not run): flatten the slicing value to a top-level argument (for example `connectors(limit: Int = 50, cursor: String)`), or accept `assumedSize` for nested inputs. Flattening is the only option that makes the cost follow the requested page.
- Descriptor syntax (ran, compiles): `.ListSize(assumedSize: 500, slicingArguments: ImmutableArray.Create("limit"), sizedFields: ImmutableArray.Create("results"), requireOneSlicingArgument: false)`. The `IObjectFieldDescriptor` extension is `ListSize(int? assumedSize, ImmutableArray<string>? slicingArguments, ImmutableArray<string>? sizedFields, bool? requireOneSlicingArgument, int? slicingArgumentDefaultValue)` (`XML:HotChocolate.CostAnalysis.xml#L656`). The attribute is `ListSizeAttribute` (`XML:HotChocolate.CostAnalysis.xml#L405`).
- Registration: `AddCostAnalyzer()` is required. Without it, building the schema failed with `Unable to infer or resolve a schema type from the type reference @ListSizeDirective.` (observed in-session on the first build; that transcript was not saved, the fix is the one line `.AddCostAnalyzer()` in `Program.cs`). `AddCostAnalyzer` and `ModifyCostOptions` are extensions on `IRequestExecutorBuilder` (`XML:HotChocolate.CostAnalysis.xml#L832` and `#L844`).
- Options (verified members in source): `public sealed class CostOptions` (namespace `HotChocolate.CostAnalysis`; `SOURCE: https://raw.githubusercontent.com/ChilliCream/graphql-platform/16.8.0/src/HotChocolate/CostAnalysis/src/CostAnalysis/Options/CostOptions.cs`):
  - `double MaxFieldCost` (default `1_000`, #L30)
  - `double MaxTypeCost` (default `10_000`, #L51)
  - `bool EnforceCostLimits` (default `true`, backing field #L9)
  - `bool SkipAnalyzer`, `bool ApplyCostDefaults` (default true, #L89), `bool ApplySlicingArgumentDefaultValue` (true), `double? DefaultResolverCost` (10.0, #L99), `FilterCostOptions Filtering`, `SortCostOptions Sorting`.
  - Snippet (ran): `.AddCostAnalyzer().ModifyCostOptions(c => { c.MaxFieldCost = 1_000_000; c.MaxTypeCost = 1_000_000; c.EnforceCostLimits = true; })`. The WP placeholder 1,000,000 overrides the HC default of 1,000.
- Refusal code: `HC0047` (verified). Payload (ran, `run-q3b.txt` line 1, MaxFieldCost=1):
  `{"errors":[{"message":"The maximum allowed field cost was exceeded.","extensions":{"code":"HC0047","fieldCost":20,"maxFieldCost":1}}]}`
  SOURCE: `ErrorCodes.cs#L88` `public const string CostExceeded = "HC0047";` at `https://raw.githubusercontent.com/ChilliCream/graphql-platform/16.8.0/src/HotChocolate/Primitives/src/Primitives/ErrorCodes.cs#L88`; the check is in `CostAnalyzerMiddleware.cs#L204-L208` (field) and `#L213-L217` (type).
- Type-cost refusal: the code `ErrorHelper.MaxTypeCostReached` (`CostAnalyzerMiddleware.cs#L213-L217`) was NOT run and the helper's code was NOT read. UNVERIFIED which code it carries. Do not assume HC0047 for type cost.
- Calibration (ran, `run-q3b.txt`; bisection of the smallest passing limit, other limit held at 1e9):

| Query | min passing MaxFieldCost | min passing MaxTypeCost |
|---|---|---|
| `itemsTop(limit:1) { results { id } }` | 20 | 3 |
| `itemsTop(limit:500) { results { id } }` | 20 | 502 |
| `itemsNested(pagination:{limit:1}) { results { id } }` | 21 | 502 |
| `itemsNested(pagination:{limit:500}) { results { id } }` | 21 | 502 |
| `itemsNested { results { id } }` (no arg) | 20 | 502 |

- The SDL carries `@cost(weight: "10")` on every field by default (`run-sdl.txt` lines 7-13) and `@listSize(assumedSize: 500, slicingArguments: ["limit"], sizedFields: ["results"])` on `itemsTop` (lines 21-27).

Gotchas:
- Scalar lists are not multiplied: an earlier probe with `results: [String!]!` and `{ results }` did not refuse at `MaxFieldCost=2000` even at 500 items (transcript only, that run's output file was deleted). Child fields of list items are what carry the cost.
- A query must select subfields of object-list fields (`results { id }`), or validation fails.
- `CostOptions` defaults (1,000 / 10,000) are much lower than the WP placeholder. Set both explicitly.

## Q4. Error extensions, IncludeExceptionDetails, ExecutionTimeout

Status: VERIFIED.

- Raising a coded error (ran, `Program.cs`):
```csharp
.Resolve(ctx => throw new GraphQLException(
    ErrorBuilder.New().SetMessage("cursor is stale").SetCode("stale-cursor").Build()));
```
- Output (ran, `run-q4.txt`, `IncludeExceptionDetails = false`): `{"errors":[{"message":"cursor is stale","path":["fail"],"extensions":{"code":"stale-cursor"}}],"data":{"fail":null}}`. So `errors[0].extensions.code` is `stale-cursor`. VERIFIED.
- SOURCE: `ErrorBuilder.SetCode(string? code)` at `https://raw.githubusercontent.com/ChilliCream/graphql-platform/16.8.0/src/HotChocolate/Core/src/Execution.Abstractions/ErrorBuilder.cs#L38`; XML `HotChocolate.Execution.Abstractions.xml#L456`.
- Unexpected exception redaction (ran): `throw new InvalidOperationException("secret internal detail")` with `IncludeExceptionDetails = false` gives `{"message":"Unexpected Execution Error","path":["boom"]}` (no extensions). With `true` it adds `extensions.exception.message = "secret internal detail"` and a stack trace (`run-q4.txt`, line 4). VERIFIED.
- Setting the options (ran, compiles):
```csharp
builder.ModifyRequestOptions(o =>
{
    o.IncludeExceptionDetails = false;
    o.ExecutionTimeout = TimeSpan.FromSeconds(30);
});
```
  `RequestExecutorOptions` (`...\Options\RequestExecutorOptions.cs`): `ExecutionTimeout` default 30 s (#L28-L30; 30 min when a debugger is attached), clamped to a minimum of 100 ms (#L15, #L42-L43). `public bool IncludeExceptionDetails { get; set; } = Debugger.IsAttached;` (#L59). So the default is TRUE under a debugger and FALSE otherwise. Set it explicitly. SOURCE: `https://raw.githubusercontent.com/ChilliCream/graphql-platform/16.8.0/src/HotChocolate/Core/src/Types/Execution/Options/RequestExecutorOptions.cs`.

Gotchas:
- `ErrorBuilder.New()` plus `SetCode` is the code path; `GraphQLException` carries the built `IError`.
- Redaction only changes unexpected exceptions; coded `GraphQLException` errors keep their message and code.

## Q5. Timeout behaviour

Status: VERIFIED (run) and SOURCE (timeout path).

- Resolver (ran):
```csharp
.Resolve(async ctx =>
{
    try { await Task.Delay(Timeout.Infinite, ctx.RequestAborted); return "finished"; }
    catch (OperationCanceledException)
    {
        // observed: IsCancellationRequested == True
        throw;
    }
});
```
- `ExecutionTimeout = 300 ms`, query `{ slow }`: `ExecuteAsync` RETURNED (no throw) after about 320 ms. Payload (ran, `run-q5.txt`):
  `{"errors":[{"message":"The request exceeded the configured timeout of `00:00:00.3000000`.","extensions":{"code":"HC0045"}}]}`
  There is no `data` member. The resolver's catch saw `OperationCanceledException` and `ctx.RequestAborted.IsCancellationRequested == True`. VERIFIED.
- SOURCE, timeout path. `TimeoutMiddleware.cs` at `https://raw.githubusercontent.com/ChilliCream/graphql-platform/16.8.0/src/HotChocolate/Core/src/Types/Execution/Pipeline/TimeoutMiddleware.cs`:
  - #L31-L36: a `CancellationTokenSource(_timeout)` is linked with `context.RequestAborted`.
  - #L43: `context.RequestAborted = combined.Token;`, so the resolver's `RequestAborted` fires at the timeout.
  - #L45-L50: after `_next` returns, `if (timeout.IsCancellationRequested) context.Result = ErrorHelper.RequestTimeout(_timeout);`.
  - #L52-L61: an `OperationCanceledException` caused by the timeout also becomes `RequestTimeout`.
  - #L25-L29: if `Debugger.IsAttached`, the middleware is SKIPPED entirely (no timeout).
- Message and code: `ErrorHelper.RequestTimeout` at `https://raw.githubusercontent.com/ChilliCream/graphql-platform/16.8.0/src/HotChocolate/Core/src/Types/Execution/ErrorHelper.cs#L193-L207`: message `string.Format(ErrorHelper_RequestTimeout, timeout)`, extension `code = ErrorCodes.Execution.Timeout`, and `HttpStatusCode.InternalServerError` in ContextData. `ErrorCodes.cs#L78`: `Timeout = "HC0045"`.
- Red case (ran): a resolver using `Task.Delay(2000, CancellationToken.None)` with `ExecutionTimeout = 300 ms` made `ExecuteAsync` return only after about 2006 ms, with the same `HC0045` payload. The timeout does not pre-empt a resolver that ignores the token; `TimeoutMiddleware` waits for `_next` (#L45) and only then sets the result (#L47-L50).
- Caller token (ran): `ExecuteAsync(req, cts.Token)` with the token cancelled at 300 ms returned normally after about 301 ms with `{"errors":[{"message":"The GraphQL request execution was canceled.","extensions":{"code":"HC0049"}}]}`. The resolver's `RequestAborted` fired. `ErrorCodes.cs#L83`: `Canceled = "HC0049"`; `Core/src/Execution.Pipeline/ErrorHelper.cs#L9-L15` (`OperationCanceled` uses `ErrorCodes.Execution.Canceled`). The call site that produces it was NOT read (observed only).

Gotchas:
- Timeout and cancellation are RETURNED as `errors`, not thrown. Callers must inspect the result.
- Under a debugger (`Debugger.IsAttached`) the timeout is disabled (`TimeoutMiddleware.cs#L25-L29`).
- The resolver must honour `ctx.RequestAborted`. A resolver with a fixed delay holds the request until it completes.

## Version notes

- Hot Chocolate 16.8.0 on net8.0 only. The scratch project does not test net9.0 or net10.0 and does not test a Revit project.
- No differences between versions were checked; the tag `16.8.0` source and the NuGet XML docs agree on the members above.

## Unverified / could not find

- List-typed variable value (`List<object?>` for `[T]` argument): shape allowed by `SetVariableValues` (#L247 serializes any object), NOT run.
- Non-integral double (`7.5`) into an `Int` variable: NOT run (`7.0` was accepted and coerced, Q1-F).
- Type-cost refusal error code (`ErrorHelper.MaxTypeCostReached`, `CostAnalyzerMiddleware.cs#L213-L217`): helper source NOT read; code NOT observed.
- Producer of `HC0049` at the call site (`ErrorHelper.OperationCanceled` caller): NOT read; observed behaviour only.
- Whether `ArgumentLiteral<IValueNode>` distinguishes absent from explicit null at argument level: NOT tested (`ArgumentKind` cannot).
- Behaviour when `IncludeExceptionDetails` is true for the timeout message: NOT tested.
- Behaviour under an attached debugger: source only (`TimeoutMiddleware.cs#L25-L29`), NOT run.
- Tried and not usable: GitHub code search (`api.github.com/search/code`) returned HTTP 401 (auth required), so the error-code search was done through the git tree (`api.github.com/repos/ChilliCream/graphql-platform/git/trees/c07088f29b2e82da5a55d5a8b4279c95b96df993?recursive=1`, HTTP 200, not truncated).
- Downloaded raw sources are in `C:\Users\MATTYC~1\AppData\Local\Temp\claude\s\060497419063\scratchpad\hc168-src-downloads\` (outside the project).
