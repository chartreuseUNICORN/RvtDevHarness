# WP-1.7 - ShimLog RunScope: per-request run/request ids in every log line [mech]

PREREQUISITES: WP-1.2b committed (it owns `PipeServer.cs`, `ShimApp.cs`, the unit csproj until then) and WP-1.4c committed (it owns `HarnessEventHandler.cs` edits). Anchors below are quoted TEXT, never line numbers; line numbers are for orientation only. Lands BEFORE WP-1.8a/1.8b (they edit `HttpServer.cs`/`HttpRoutingTests.cs` too).

## 1. Objective
Tag every shim/core log line written while a request is being served with the request's client-supplied `runId` and `id`, via a `[ThreadStatic]` `RunScope` entered on the transport thread and again on the UI work item, without touching the per-session CLEF `RunId`.

## 2. Plan items covered
Phase 1 item 9 (plan lines 221-224: "A `[ThreadStatic] RunScope` is entered per request, on both the transport thread and the UI work item. CLEF records gain `HarnessRun` and `ReqId` properties. Text lines get `[run=<id>]`. The per-session `RunId` key is unchanged."); WP-1.1 audit F9 (the protocol runId must not reuse the CLEF key `RunId`).

## 3. Analog
`src\RvtDevHarness.Shim\ShimLog.cs` itself: a pure internal builder (`BuildClefLine`, `ShimLog.cs:137`) tested without disk or `Init` (`ShimLogTests.cs`). New logic follows that shape (pure `internal static` builders, no I/O in the tested path).

## 4. Files
| Path | New/modify | What changes |
|---|---|---|
| `src\RvtDevHarness.Shim\ShimLog.cs` | modify | new `public sealed class RunScope`; `BuildClefLine` gains 2 optional params; new `internal static BuildTextLine`; `Write` uses scope |
| `src\RvtDevHarness.Shim\HarnessEventHandler.cs` | modify | `WorkItem.RunId` captured in ctor; scope entered in `Execute` |
| `src\RvtDevHarness.Shim\PipeServer.cs` | modify | one `using var` after authentication |
| `src\RvtDevHarness.Shim\HttpServer.cs` | modify | one `using var` after `parsed.Op = op;` |
| `tests\RvtDevHarness.Tests.Unit\ShimLogTests.cs` | modify | RunScope / line-builder tests |
| `tests\RvtDevHarness.Tests.Unit\HttpRoutingTests.cs` | modify | `HttpServerAuthTests`: router runs inside the scope |

No new csproj link: `ShimLog.cs`, `HttpServer.cs`, `PipeServer.cs` are already link-compiled (`RvtDevHarness.Tests.Unit.csproj` Compile items for each). `new WorkItem(` has ONE construction site: `RequestDispatcher.cs:87` (no tests construct it; `HarnessEventHandler.cs` is not linked into the unit project) - its signature is NOT changed, so that file is not touched. `BuildClefLine` callers: `ShimLog.Write` and `ShimLogTests.cs:21,39` (5-arg calls stay valid).

## 5. Prescribed changes

### 5.1 `ShimLog.cs`
1. Add, in namespace `RvtDevHarness.Shim` (same file, after `ShimLog`):
```
public sealed class RunScope : IDisposable
{
    internal const int MaxLength = 64;
    [ThreadStatic] private static RunScope? _current;
    private readonly RunScope? _previous;
    private bool _disposed;
    private RunScope(string? runId, string? reqId, RunScope? previous) { RunId = runId; ReqId = reqId; _previous = previous; }
    public string? RunId { get; }     // already sanitised, or null
    public string? ReqId { get; }     // already sanitised, or null
    public static RunScope? Current => _current;
    public static string? CurrentRunId => _current?.RunId;
    public static string? CurrentReqId => _current?.ReqId;
    public static RunScope Enter(string? runId, string? reqId);   // never throws
    internal static string? Sanitize(string? value);
    public void Dispose();
}
```
2. `Enter`: `var s = new RunScope(Sanitize(runId), Sanitize(reqId), _current); _current = s; return s;`. Nesting restores the previous scope (inner `Dispose` sets `_current = _previous`).
3. `Dispose`: `if (_disposed) return; _disposed = true; _current = _previous;` (idempotent; out-of-order disposal still restores this scope's `_previous`).
4. `Sanitize(string? v)` (client-controlled input; this is the ONLY place ids are filtered): null or empty -> null. Take at most the first `MaxLength` (64) chars; map every char that is not `A-Z a-z 0-9 - _ . :` to `_` (compare by ordinal char ranges, not `char.IsLetter`, so non-ASCII, CR, LF, NUL, U+0085, U+2028/2029, `[` and `]` all become `_`); result is never empty (input was non-empty), so return it. Idempotent: `Sanitize(Sanitize(x)) == Sanitize(x)`.
5. `BuildClefLine` (`ShimLog.cs:137`): new signature `internal static string BuildClefLine(string message, string levelName, Exception? ex, int pid, string runId, string? harnessRun = null, string? reqId = null)`. After the existing `clef["RunId"] = runId;` (`:156`, UNCHANGED, still the per-session id) add: `if (harnessRun != null) clef["HarnessRun"] = harnessRun; if (reqId != null) clef["ReqId"] = reqId;` Both omitted when null. The line still goes through `JsonCodec.Serialize` -> `WriteString` (`JsonCodec.cs:124`: escapes `"`, `\`, `\b \f \n \r \t` and any char < 0x20 as `\u00XX`), so a value can never break out of the JSON line even if a future caller passes unsanitised text.
6. Add `internal static string BuildTextLine(string timestamp, string levelAbbrev, int pid, string sessionRunId, string? harnessRun, string message, Exception? ex)`: returns `$"{timestamp} [{levelAbbrev}] (S{pid}/{sessionRunId})" + (harnessRun != null ? " [run=" + harnessRun + "]" : "") + " " + message` and, when `ex != null`, `+ Environment.NewLine + ex` (today's `ShimLog.cs:108-112` behaviour, moved). Text tag is `[run=<id>]` ONLY when a run id is present; `ReqId` appears in the CLEF only (plan: text lines get `[run=<id>]`).
7. `Write` (`ShimLog.cs:96`): inside the existing `lock (Gate)` and after the `_initialized` check, `var scope = RunScope.Current;` (the scope belongs to the CALLING thread; `Write` runs on it); replace the `textLine` construction (`:108-112`) with `BuildTextLine(timestamp, levelAbbrev, _pid, _runId, scope?.RunId, message, ex)` and the `:115` call with `BuildClefLine(message, levelName, ex, _pid, _runId, scope?.RunId, scope?.ReqId)`. Nothing else in `Write`/`Init`/`AppendLine` changes; logging still never throws.
8. Update the class summary: add that lines written while a request scope is active carry `HarnessRun`/`ReqId` (CLEF) and `[run=...]` (text), and that `RunId` stays the per-session id.

### 5.2 `HarnessEventHandler.cs`
1. In `WorkItem` add `public string? RunId { get; }` with doc "run id of the request that produced this item, captured on the TRANSPORT thread when the item is built; log-only, never a permission input". In the ctor (`public WorkItem(string id, long timeoutMs, string opLabel, Func<UIApplication, PipeResponse> work)`) add one line `RunId = RunScope.CurrentRunId;`. `RequestDispatcher.Dispatch` builds the item (`RequestDispatcher.cs:87`) on the transport thread whose scope is active (every `Dispatch` call - `ShimApp.RouteCoreReload` and `KernelServices.Dispatch` (`KernelServices.cs:87`) - is a synchronous call from the transport thread inside `HandleRequest`), so the capture is correct without changing the ctor or `Dispatch` signature. `Id` (already the request id) is the `ReqId`.
2. In `Execute`, insert between the block ending `SafeLog("HarnessEventHandler.Execute fired with no work item; ignoring.", null); return; }` and the line `try` that follows it (i.e. BEFORE the `try` whose first statement is `if (item.Abandoned)`): `using var runScope = RunScope.Enter(item.RunId, item.Id);`. A method-level using covers the try, the catch's `SafeLog("HarnessEventHandler.Execute failed.", ex)`, the outer `RailSnapshot.RestoreIfChanged`/tamper SECURITY lines and the `finally`. Do NOT move, reorder or edit any line inside the `try`/`catch`/`finally` (WP-1.4c's rail bracket and tamper override live there).

### 5.3 `PipeServer.cs` (text anchors from the WP-1.2b result)
In `HandleConnection`, immediately BEFORE the comment `// What the router (and so the core) receives never carries the envelope token.` / `var forward = SessionSecret.WithoutToken(requestLine);` insert: `using var runScope = RunScope.Enter(request.RunId, request.Id);`. Placement: after the version check, the ping branch and the `if (!authed) {... return; }` block, so (a) an unauthenticated client never gets a tagged line and never gets its ids into the log, (b) the router call, the ack write callback and `WriteResponseLine`'s `PipeServer response:` Debug line are all inside the scope. The earlier `PipeServer request:` Debug line (`ShimLog.Debug(RequestLogLine(requestLine))`) is logged before parsing and stays untagged.

### 5.4 `HttpServer.cs`
In `Handle`, immediately AFTER `parsed.Op = op;` (comment above it: `// The URL path is authoritative: a body cannot relabel itself as a different verb.`) insert `using var runScope = RunScope.Enter(parsed.RunId, parsed.Id);`. It follows `Evaluate` (Host/Origin/token already passed) and the shape check, so only authenticated, parsed requests are tagged. The scope is disposed when the enclosing `try` block exits, so the router call, `HttpServer response:` Debug line and the `Respond` happen inside it; the `catch (Exception ex)` failure line `HttpServer request handling failed.` and the earlier `HttpServer request:` line are untagged (accepted; stated in Done).

### 5.5 Threads and writers: what has a scope
- HTTP pool thread: scope from 5.4 (ids from the body: `PipeRequest.Parse` gives `RunId`/`Id`, `Messages.cs:108-109`, `:145-147`).
- Pipe loop thread: scope from 5.3.
- UI thread work item: scope from 5.2 (carries the ids across the thread hop; a `[ThreadStatic]` set on the transport thread is invisible there, which is why the item carries `RunId`).
- Core log lines: `KernelServices.Log` (`KernelServices.cs:505`) calls `ShimLog.Error/Debug/Info` on the CALLING thread, so core lines written during `HandleRequest` (transport thread) or inside a dispatched closure (UI thread) are tagged; `Start`/`Stop` logs are not.
- No scope (by design, untagged): `PreviewDecisionEvent`/`PreviewDecisionHandler` UI work, `ReRunLastCommand`, all ribbon commands, `ShimApp.OnStartup/OnShutdown`, `CoreHost.AutoLoad`, `HttpServer`/`PipeServer` accept loops. They never call `Enter`, and a pooled/UI thread always returns to `null` because every `Enter` is a `using`.

## 6. Tests
`ShimLogTests.cs` (existing two tests untouched and must stay green - they pin `RunId` and the 5-arg signature):
1. `BuildClefLine_WithoutScopeIds_OmitsHarnessRunAndReqId`: 5-arg call -> keys `HarnessRun` and `ReqId` absent.
2. `BuildClefLine_WithScopeIds_AddsHarnessRunAndReqId_AndKeepsSessionRunId`: `("m","Information",null,1,"abcd1234","r-1","q-9")` -> `HarnessRun=="r-1"`, `ReqId=="q-9"`, `RunId=="abcd1234"`. Red: fails before the change (compile error on the 7-arg call).
3. `BuildClefLine_HostileIds_StayOneJsonLine`: `harnessRun = "a\r\n{\"@mt\":\"forged\"}"` -> output contains no `\r`/`\n`, `JsonCodec.Parse` yields `@mt == "m"` and `HarnessRun` equal to the input.
4. `RunScope_EnterDispose_SetsAndRestores`: `Current` null; `Enter("r","q")` -> `CurrentRunId=="r"`, `CurrentReqId=="q"`; `Dispose` -> `Current` null; second `Dispose` does not throw or change state.
5. `RunScope_Nested_RestoresPrevious`: outer(`o`,`1`), inner(`i`,`2`); after inner dispose `CurrentRunId=="o"`; after outer dispose null.
6. `RunScope_IsPerThread`: with a scope open, `Task.Run(() => RunScope.Current).Result` is null.
7. `RunScope_Sanitize` `[TestCase]`s: `"abc-1_2.3:4"` unchanged; `"a b"`->`"a_b"`; `"a\r\nb"`->`"a__b"`; `"x]y[z"`->`"x_y_z"`; `"é"`->`"_"`; `"\u2028"`->`"_"`; `new string('a',100)` -> length 64; `""`/`null` -> null. Plus `Enter("", "")` -> both null, and `Sanitize(Sanitize(x))==Sanitize(x)`.
8. `BuildTextLine_WithRunId_AppendsRunTag_WithoutOmitsIt`: `BuildTextLine("T","INF",42,"abcd1234","r-1","hello",null)` equals `"T [INF] (S42/abcd1234) [run=r-1] hello"`; with `null` run id equals `"T [INF] (S42/abcd1234) hello"`; with an exception the text ends `Environment.NewLine + ex`; a message-free check that `[run=` is absent when the id is null.
`HttpRoutingTests.cs` (`HttpServerAuthTests`): 9. `Router_RunsInsideTheRequestScope_AndTheScopeIsGoneAfterwards`: extend the stub router lambda in `SetUp` to record `RunScope.CurrentRunId`/`CurrentReqId` into two fields; POST `/run` with a valid token and body `new RunRequest{ Id="abcd1234", Op=Ops.Run, AssemblyPath="x.dll", FullClassName="A.B", TimeoutMs=1000, RunId="r-7" }.Encode()` -> fields `"r-7"` / `"abcd1234"`; after `Send` returns, `RunScope.Current` is null on the test thread. Red: before the change both fields are null. The pipe insertion (5.3) and the UI-thread capture (5.2) are not unit-reachable (no Revit); they are H1 checks.
Net new tests: >= 17 cases (item 7 expands to ~10).

## 7. Verification (repo root `C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness`; no `git stash/reset/checkout --/clean`; retry once on MSB3027/MSB3021)
1. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj -c "Debug R24" -p:SkipAddinDeploy=true` and `-c "Debug R25" -p:SkipAddinDeploy=true` -> 0 errors, 0 warnings added.
2. `dotnet build ...\src\RvtDevHarness.Core\RvtDevHarness.Core.csproj -c "Debug R24"` and `-c "Debug R25"`; `dotnet build ...\src\RvtDevHarness.Mcp\RvtDevHarness.Mcp.csproj -c Debug`; `dotnet build ...\src\RvtDevHarness.Cli\RvtDevHarness.Cli.csproj` -> clean.
3. `pwsh -File C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\run-unit-tests.ps1` -> `Failed: 0`; total = (engineer's pre-edit run, reported) + N, N >= 17 (report `after - before` verbatim).
4. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\tests\RvtDevHarness.Tests.Revit\RvtDevHarness.Tests.Revit.csproj -c "Debug R24"` -> builds.
5. Red proof without git: in a scratch copy of `ShimLogTests.cs`, invert the `HarnessRun` assertion in test 2 and the `[run=r-1]` expectation in test 8; both fail; discard the copy.
6. `Select-String -Path C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Shim\ShimLog.cs -Pattern 'clef\["RunId"\] = runId'` -> exactly one hit (unchanged key). `Select-String -Path ...\src\RvtDevHarness.Shim\*.cs -Pattern 'RunScope\.Enter'` -> exactly 3 hits (`HarnessEventHandler.cs`, `PipeServer.cs`, `HttpServer.cs`).

## 8. Boundaries
Do not touch anything outside section 4. Forbidden: any change to `RunId` (per-session) semantics, `Init`, file paths, `AppendLine`; any PackageReference (shim stays zero-dependency: `[ThreadStatic]` is BCL); any dialog; `RequestDispatcher.cs`, `WorkItem` ctor signature, `CoreHost`/`KernelServices`; any edit inside the `try`/`catch`/`finally` of `Execute`. Rails (CLAUDE.md, verbatim, unweakened): "It must stay **zero-dependency** (Revit API + `RvtDevHarness.Protocol` only)"; "No dialogs (`TaskDialog`/`MessageBox`) anywhere in shim code"; "the kernel brackets every core `Start`/`Stop` and every UI-thread work item with `RailSnapshot`" - the scope is log metadata and is never read by any gate, guard, permit or bracket decision. Tests never call `ShimLog.Init`, so nothing is written under `$env:LOCALAPPDATA\RvtDevHarness`.

Threat model (client-controlled `runId` and `id` strings -> log files):
| Entry / writer | Variant | Rule |
|---|---|---|
| Text log (`shim.log`) | CR/LF/NUL/U+0085/U+2028 in an id forging a second line | `Sanitize` maps to `_` (5.1.4); test 7 |
| Text log | `]`/`[` closing the `[run=...]` tag early | mapped to `_` |
| Text log | very long id | capped at 64 chars |
| CLEF (`shim.clef`) | quote/backslash/control chars breaking the JSON | ids sanitised AND `JsonCodec.WriteString` escapes (`JsonCodec.cs:124-156`); test 3 |
| CLEF | colliding with the session `RunId` | different keys `HarnessRun`/`ReqId`; `RunId` unchanged (6.1/6.2) |
| HTTP pool thread | unauthenticated / malformed / wrong-Host request | `Enter` is after `Evaluate` and `Parse` (5.4): no scope, no ids logged |
| Pipe thread | unauthenticated request | `Enter` is after the `!authed` return (5.3) |
| UI thread work item | id lost across thread hop / leaks to next item | `WorkItem.RunId` captured at build; `using` per `Execute`; test 6 |
| Pooled thread reuse | stale scope | every `Enter` is a `using` |
| Ribbon / `PreviewDecisionEvent` / `ReRunLastCommand` | no request | no scope (5.5) |
Residual (unchanged, not in scope): the free-text `message` of `HttpServer request:` (`HttpServer.cs` raw body when `WithoutToken` returns the body unchanged) can still carry CR/LF from a client; sanitising whole messages belongs to a later logging WP. A pipe-side scope test needs `PipeServerAuthTests.cs` (WP-1.2b's file); deferred to H1.

Concurrent siblings: none during this WP by design (1.2b and 1.4c must be committed first). If a diff appears in files outside section 4 it is a sibling's, not yours.

## 9. Done
- `git diff --stat -- <the six section 4 paths>` is the whole change; no other file differs from the pre-WP state.
- Verification 1-4 green, `Failed: 0`, count rises by N >= 17; verification 6 greps as stated.
- `clef["RunId"] = runId;` is byte-identical; existing two ShimLogTests unchanged and green.
- A CLEF line built with ids has `HarnessRun`/`ReqId`; one without has neither; text line has `[run=<id>]` only with a run id.
- `Execute`'s `try`/`catch`/`finally` body is byte-identical to its pre-WP text (auditor diffs it).
- Accepted limits (not defects): pre-parse `request:` lines and the transport's outer failure line are untagged; free-text message CR/LF residual above.
- H1 (human + agent, live Revit): `rvtharness run` with a `runId` -> `Select-String -Path "$env:LOCALAPPDATA\RvtDevHarness\logs\shim.clef" -Pattern 'HarnessRun'` shows it on the `RequestDispatcher`/core lines and a line written from the UI thread; `shim.log` shows `[run=...]`. Needs WP-1.3 (CLI sends runId) or a hand-built pipe/HTTP request.

## 10. Research gaps
none (`[ThreadStatic]`, `IDisposable`, `Task.Run` are BCL already used in the repo; `ShimLog.cs:163` already uses `using var`).
