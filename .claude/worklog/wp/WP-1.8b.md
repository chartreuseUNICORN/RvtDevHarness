# WP-1.8b - `POST /core/{name}` and pipe `core.*` forwarded to the Core [sec]

> **Amendment A1 (orchestrator, 2026-11-09, from fact sheet `.claude\worklog\research\RS-13-httplistener-rawurl.md`) - overrides the text below wherever they differ.**
> - Research gap G1 is CLOSED; read RS-13 before writing code or tests. `RawUrl` is identical on net48 and net8 for every measured target, which confirms routing on `CanonicalPath(request.RawUrl)` instead of `Url.AbsolutePath` (AbsolutePath differs between the runtimes for `//` and `%2F`, and collapses `..`).
> - http.sys answers 400 itself, before the listener, for targets containing `#`, `%00`, `%zz`, a literal space, and for very long targets (the threshold was observed between 266 and 306 characters, not isolated). Real-listener tests for those targets assert the http.sys 400 (status only, not the body); the `CanonicalPath` rules for them are proved by the PURE matrix tests only. Do not send a real-listener target longer than 200 characters.
> - Absolute-form targets reach the listener with scheme and host in `RawUrl` (also with a foreign host), and `OPTIONS *` gives `RawUrl` `*`; neither starts with `/`, so `CanonicalPath` returns `""` and the request gets no route. Add both to the pure matrix.
> - Where an expected status in tests 9 and 10 disagrees with RS-13's table, RS-13 wins; report each such correction as a deviation.

PREREQUISITES (landing order): WP-1.2b committed (pipe ACL + token; it owns `ShimApp.cs`/`PipeServer.cs`/unit csproj until then), WP-1.7 committed (it adds one line to `HttpServer.cs`; do not disturb `using var runScope = RunScope.Enter(parsed.RunId, parsed.Id);` after `parsed.Op = op;`), WP-1.8a committed (Core registry + `Encode` hardening: until it lands a `core.*` request reaches a Core that answers `unknown op`). Anchors are quoted TEXT, not line numbers. WP-1.3a (CLI token/runId) is independent of this WP and may land before or after.

## 1. Objective
Route `POST /core/{name}` (HTTP) and `core.<name>` pipe ops through the SAME authenticated path to `CoreHost.HandleRequest`, with a canonical, TFM-independent path match and a URL-derived op, so a Core feature needs no further shim change.

## 2. Plan items covered
Phase 1 item 1 third bullet group (route `POST /core/{name}`, name matches `^[a-z0-9.-]{1,64}$`); WP-1.2a audit carry-forward (route inside `HttpRouting.OpForPost`/`Evaluate`, never a branch in `Handle` before `Evaluate`; pin the net48/net8 `AbsolutePath` difference, F3); WP-1.1 audit carry-forward ("The URL-derived op must be the one that is checked for the `core.` prefix, never the body's"; ordinal, case-sensitive). No CLI verb in this WP (plan item 1 adds none; each future feature adds its own).

## 3. Analog
`src\RvtDevHarness.Shim\HttpRouting.cs` + `HttpServer.cs` as committed by WP-1.2a (route allow-list in `OpForPost`, pure `Evaluate`, URL op overwrites the body op: `HttpServer.cs` `parsed.Op = op;`); tests follow the `HttpRoutingTests.cs` fixtures (`HttpRoutingTests` for pure matrices, `HttpServerAuthTests` for the real listener with `Send`/`Raw`/`RawPost`, free port outside 51000-51300).

## 4. Files
| Path | New/modify | What changes |
|---|---|---|
| `src\RvtDevHarness.Shim\HttpRouting.cs` | modify | `CanonicalPath`, `IsValidCoreName`, `CoreOpForPath`, `WithOp`; `OpForPost` default arm; `RequiresRunPayload`; `UnknownRouteMessage` |
| `src\RvtDevHarness.Shim\HttpServer.cs` | modify | path from `RawUrl` via `CanonicalPath`; core body rewrite |
| `src\RvtDevHarness.Shim\ShimApp.cs` | modify | `RouteRequest`: shape check for `core.*` ops before the Core call |
| `tests\RvtDevHarness.Tests.Unit\HttpRoutingTests.cs` | modify | pure matrices + real-server cases; one moved near-miss |
| `tests\RvtDevHarness.Tests.Unit\PipeServerAuthTests.cs` | modify | authed `core.*` forwarded without token (file new in WP-1.2b) |

Construction sites: no constructor or factory signature changes (`new HttpServer(` sites unchanged: `ShimApp.cs` + `HttpRoutingTests.cs:666,1098`; `PipeServer` unchanged). `PipeServer.cs` needs NO edit: it already forwards `request.Op` and the token-stripped line to the router for every authenticated non-ping op (`PipeServer.cs` `HandleRouted(stream, request, forward)`), and `PipeRequest.Parse` returns a bare `PipeRequest` with `Op="core.x"` for it (`Messages.cs:160-168`).

## 5. Prescribed changes

### 5.1 Why not `AbsolutePath`, and the canonical path
`HttpServer.cs` today: `var path = request.Url?.AbsolutePath ?? string.Empty;`. WP-1.2a audit F3: on net48 (the Revit 2024 runtime) `AbsolutePath` collapses `//` and decodes `%2f`; net8 does not; the unit suite runs net8 only. Replace it with the raw request target, validated by one pure function, so both TFMs give the same answer.
`public static string CanonicalPath(string? rawUrl)` in `HttpRouting`:
1. null/empty, longer than 2048 chars, or first char not `'/'` (absolute-form `http://...`, `*`, authority-form) -> `""`.
2. any char `< 0x21` (controls, space), `0x7F`, `'%'`, `'\\'` or `'#'` -> `""`.
3. otherwise return `rawUrl` UNCHANGED (query string included; no decoding, no collapsing, no case change).
`""` matches no route: unauthenticated -> 401 (route resolution happens after the token), authenticated -> 404, and `IsPing` is false. Consequences, stated: every route is now matched on the raw target, so `//run`, `/run//`, `/run%2f`, `/preview%2Fclear` are 404 on BOTH TFMs; and a query string makes the target match nothing (`POST /run?x=1`, `GET /ping?x=1` are no longer routed - previously `AbsolutePath` dropped the query; no in-tree client sends one: `HttpTransport.cs` posts plain paths). Existing fixed routes ADOPT this (one line in `Handle`, no table change) because a TFM-dependent allow-list is the finding; the rest of `Evaluate` is untouched.

### 5.2 `HttpRouting.cs`
1. `public static bool IsValidCoreName(string? name)`: false unless ALL hold: length 1..64; first char in `[a-z0-9]`; every char in `a-z 0-9 . -` (ordinal char-range compares, no `Regex`, no `char.IsLetter`/culture); no `".."` substring; `name != "reload"`. This is the plan regex `^[a-z0-9.-]{1,64}$` evaluated as end-of-string (a trailing `\n` is not a match: `'\n'` is not in the set), tightened by three rules the regex alone would miss: `"."`/`".."`/`"-x"` (leading non-alphanumeric), `"a..b"`, and `"reload"` (so `core.reload` can never alias the kernel's `core-reload`; `/core/reload` is the existing fixed route).
2. `public static string? CoreOpForPath(string? path)`: `path` must start with the literal `"/core/"` (ordinal, case-sensitive); `name = path.Substring(6)`; return `Ops.CorePrefix + name` iff `IsValidCoreName(name)`, else null. NO trailing-slash tolerance (`/core/x/` -> name `x/` -> invalid), no `Normalize`.
3. `OpForPost` (`HttpRouting.cs`, the `switch (Normalize(absolutePath))`): change `default: return null;` to `default: return CoreOpForPath(absolutePath);` (the ORIGINAL argument, not the normalised one). The six fixed cases stay first, so `/core/reload` (and `/core/reload/`) still map to `Ops.CoreReload`. Update the summary: "six fixed routes plus `POST /core/{name}`".
4. `RequiresRunPayload(string? op)`: `return !Eq(op, Ops.PreviewClear) && !(op != null && op.StartsWith(Ops.CorePrefix, StringComparison.Ordinal));` - a `core.*` payload is feature-defined, so the run-shaped check is skipped (shape only, never a permission). `core-reload` still requires it.
5. `public static string? WithOp(string? json, string op)`: parse `json` as `Dictionary<string, object?>` (inside try; any exception or non-object -> null); `dict["op"] = op;` (existing key keeps its position, else appended); `return JsonCodec.Serialize(dict)` INSIDE the same try (net8 `Infinity` -> `FormatException` -> null).
6. `UnknownRouteMessage` becomes `"unknown route; use GET /ping or POST /run|/query|/eval|/core/reload|/core/<name>|/preview|/preview/clear"`. `Evaluate` code is NOT changed: `OpForPost` already feeds step 4 (route -> 404), so `/core/{name}` sits behind Host -> Origin -> token -> route -> Content-Type exactly like every route. Update the `Evaluate` summary's route line.

### 5.3 `HttpServer.cs`
1. Replace `var path = request.Url?.AbsolutePath ?? string.Empty;` with `var path = HttpRouting.CanonicalPath(request.RawUrl);` (`path` then carries no control chars, so the existing `rejected ` + path Debug lines cannot forge log lines; a rejected malformed target logs an empty path).
2. After the block `var forward = SessionSecret.WithoutToken(body); if (forward == null) { ... "malformed request: expected a JSON object" ... return; }` and BEFORE `var response = _routeRequest(op, forward, null);`, add:
```
if (op.StartsWith(Ops.CorePrefix, StringComparison.Ordinal))
{
    forward = HttpRouting.WithOp(forward, op);
    if (forward == null) { Respond(ctx, 400, new ErrorResponse { Id = parsed.Id, Code = ErrorCodes.Exception, Message = "malformed request: expected a JSON object" }.Encode()); return; }
}
```
   `op` is `decision.Op` from `Evaluate` (URL-derived); the body's own `op` is overwritten here, never consulted. Update the nearby comment ("the parsed request's Op was overwritten...") to add: for `core.*` the forwarded JSON's `op` is rewritten to the URL-derived op.
3. Exact JSON the Core receives for `POST /core/status` with body `{"v":2,"op":"run","id":"c1","runId":"r-7","token":"T","x":[1]}`: op argument `"core.status"`, requestJson `{"v":2,"op":"core.status","id":"c1","runId":"r-7","x":[1]}` (token stripped by `SessionSecret.WithoutToken`, `op` replaced in place, every other member verbatim, key order preserved). Path: `HttpServer.Handle` -> `_routeRequest(op, forward, null)` = `ShimApp.RouteRequest` -> `_coreHost.HandleRequest(opLabel, requestJson, onQueued)` (`CoreHost.cs:152`, transport thread, `TryEnter`/`Exit` guarded, never throws) -> `HarnessCore.HandleRequest` -> `CoreRouter.Route` (1.8a). Response: HTTP 200 with the protocol JSON; `response.Id = parsed.Id` (existing). A body with no `op` parses as a bare ping-shaped request (`Messages.cs:139,161`) and is fine; a body that is not a JSON object stays `400 malformed request: ...`; an `"op":"run"` body on a `core.*` URL yields the same `core.*` op (test 12).

### 5.4 `ShimApp.cs` - `RouteRequest`, the ONE router for both transports
After the `if (string.Equals(opLabel, Ops.CoreReload, StringComparison.Ordinal)) { return RouteCoreReload(requestJson, onQueued); }` block and BEFORE `var fromCore = _coreHost?.HandleRequest(opLabel, requestJson, onQueued);` add:
```
if (opLabel.StartsWith(Ops.CorePrefix, StringComparison.Ordinal) &&
    !HttpRouting.IsValidCoreName(opLabel.Substring(Ops.CorePrefix.Length)))
{
    return new ErrorResponse { Code = ErrorCodes.Exception, Message = "unknown op" };
}
```
Constant text, never echoes the client's op. This is what gives the PIPE the same name rule as HTTP (the pipe's `op` is the envelope field, validated nowhere else); HTTP ops arrive already valid (`OpForPost`). `core.*` is NOT special-cased further: it falls to the existing `_coreHost?.HandleRequest` and the existing `no-core` answer when no core is loaded. Update the `RouteRequest` summary list with this rule. `ping` and `core-reload` are checked earlier and unchanged.

### 5.5 Rails: why a `core.*` op cannot do anything privileged
No new code path reaches `CommandInvoker`: the shim adds no handler; the Core handler registry (1.8a) holds only Core-compiled code; the request carries no type or assembly selection that is read by `core.status`. `core.*` cannot open the gate, lift the guard or issue a permit (no member of those exists on any `core.*` path); `core.reload` is rejected by `IsValidCoreName`, `/core/reload` is the fixed kernel route, and `core-reload` has a hyphen so it never starts with `core.`. A handler that needs the Revit API must use `_kernel.Dispatch` (UI-thread, rail-bracketed, one slot): not in this WP. Core handlers run unbracketed on the transport thread (CLAUDE.md). Response size has no cap (note only; request cap stays `HttpRouting.MaxBodyBytes` 1 MiB).

## 6. Tests
`HttpRoutingTests.cs`, pure fixture:
1. `CanonicalPath_Table` `[TestCase]`s: `null`,`""`,`"core/x"`,`"http://127.0.0.1:1/run"`,`"*"` -> `""`; `"/a%2fb"`,`"/a%2e%2e"`,`"/a\\b"`,`"/a b"`,`"/a\r\nb"`,`"/a\0b"`,`"/a#f"`, `'/'+new string('a',2048)` -> `""`; `"/run"`,`"//run"`,`"/core/x?y=1"`,`"/core/x/"` returned unchanged.
2. `IsValidCoreName_Accepts`: `a`, `status`, `a.b-c9`, `0`, 64 x `a`. `IsValidCoreName_Rejects`: `null`,`""`,65 x `a`,`Status`,`sTatus`,`.`,`..`,`-x`,`.x`,`a..b`,`a/b`,`a b`,`a\n`,`a%2e`,`reload`,`é`,`ａ` (fullwidth), `a_b`.
3. `OpForPost_MapsCoreNames`: `/core/status`->`core.status`, `/core/a.b-c`->`core.a.b-c`; `/core/reload` and `/core/reload/` still `Ops.CoreReload`. `OpForPost_CoreNearMisses_AreNull`: `/core`,`/core/`,`/core//x`,`/core/x/`,`/core/x/y`,`/core/X`,`/Core/x`,`/core/..`,`/core/.`,`/core/reload/x`,`/core/reload//`,`/api/core/x`,`core/x`, 65-char name, `/core/x?y=1`, `/core/a%2eb`. MOVE `[TestCase("/core/reloads")]` out of `OpForPost_ReturnsNullForCoreReloadNearMisses` (now valid: `core.reloads`) into test 3's mapping list; every other existing near-miss list stays.
4. `RequiresRunPayload`: `core.status`,`core.x` -> false; `core-reload`,`core`,`Core.x`,`"core"` -> true (add to the existing true-list).
5. `WithOp`: replaces `op`, keeps other members/order, drops nothing; non-object/`{bad`/`null` -> null; `{"a":1e999}` -> null (net8 `Infinity`).
6. `Evaluate_CoreName` matrix: valid token + `application/json`: `POST /core/status` -> `Dispatch`, `Op=="core.status"`; no/wrong/short token (`AllTokenVariants`) on `POST /core/status`, `/core/Bad`, `/core/a/b`, `/core/` -> 401 `unauthorized` with the same message (route existence not leaked); valid token + `/core/Bad`, `/core/a/b`, `/core/`, 65-char, `/core/x?y=1` -> 404 `UnknownRouteMessage`; `GET /core/status` -> 404; `POST /core/status` with `text/plain` -> 415; wrong Host -> 400, any Origin -> 403 (order unchanged).
`HttpServerAuthTests` (real listener; extend the stub router already recording `_lastOp`/`_lastBody`):
7. `CoreRoute_ValidToken_RoutesWithUrlOpAndRewrittenBody`: POST `/core/status`, body `{"v":2,"op":"run","id":"c1","runId":"r-7","token":"<other>","x":[1]}` -> 200, `_routeCalls==1`, `_lastOp=="core.status"`, `_lastBody` parses with `op=="core.status"`, `id=="c1"`, `runId=="r-7"`, `x==[1]`, NO `token` key; response body parses and `Id=="c1"`.
8. `CoreRoute_NoToken_Is401_AndNothingRouted`; `..._WrongContentType_Is415`; `..._EmptyBody_Is400` (router calls 0).
9. `CoreRoute_InvalidNames_Are404_WithToken_AndNeverRouted` via `Raw(RawPost(path, SessionSecret.HeaderName + ": " + _secret.Reveal() + "\r\n", "{}"))` (HttpClient would normalise dots, so raw sockets): `/core/Status`, `/core/`, `/core/a/b`, `/core/status/`, `/core/status?x=1`, `/core//status`, `//core/status`, `/core/%2e%2e`, `/core/a%2fb`, 65 x `a`; assert status 404 and `_routeCalls==0`. `/core/..` and `/core/status%00`: http.sys may answer 400 itself - assert status in {400,404} and `_routeCalls==0`. Same paths WITHOUT the token -> 401 (or 400 for http.sys-level rejects), `_routeCalls==0`.
10. `FixedRoutes_RawTargetRules` (documents the F3 fix): authenticated `POST //run`, `/run//`, `/run%2f`, `/preview%2Fclear`, `/run?x=1` -> 404 on this TFM; `/run`, `/run/`, `/core/reload` -> routed (`_lastOp` `run`/`run`/`core-reload`); `GET /ping` still the full ping, `GET /ping?x=1` unauthenticated -> 401.
11. `CoreRoute_BodyOpRunOnCoreUrl_StillCoreOp`: body `{"op":"run","assemblyPath":"x.dll","fullClassName":"A.B"}` to `/core/status` -> `_lastOp=="core.status"`, `_lastBody` op `core.status`.
12. `CoreRoute_CoreReloadUrl_IsNotAGenericCoreOp`: `/core/reload` with a run-shaped body -> `_lastOp=="core-reload"`; `/core/reload.` -> `core.reload.`.
`PipeServerAuthTests.cs` (use its existing helpers/stub router):
13. `ValidToken_CoreOp_ReachesRouterAsCoreOp_WithoutToken`: line `{"v":2,"op":"core.status","id":"p1","token":"<hex>"}` -> stub sees op `core.status`, forwarded text has no `token` key; response `Id=="p1"`. `NoToken_CoreOp_IsUnauthorized` already exists (matrix row (h)); keep.
Net new: >= 60 cases (matrices expand); red: before the change tests 3, 6, 7, 9 (`/core/status` -> 404), 12 fail. Router-level `ShimApp.RouteRequest` (5.4) is not unit-reachable (Revit types): covered by `IsValidCoreName` tests 2 and H1.

## 7. Verification (repo root `C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness`; no `git stash/reset/checkout --/clean`; retry once on MSB3027/MSB3021)
1. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj -c "Debug R24" -p:SkipAddinDeploy=true` and `-c "Debug R25" -p:SkipAddinDeploy=true` -> 0 errors.
2. `dotnet build ...\src\RvtDevHarness.Core\RvtDevHarness.Core.csproj -c "Debug R24"` and `-c "Debug R25"`; `dotnet build ...\src\RvtDevHarness.Mcp\RvtDevHarness.Mcp.csproj -c Debug`; `dotnet build ...\src\RvtDevHarness.Cli\RvtDevHarness.Cli.csproj` -> clean.
3. `pwsh -File C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\run-unit-tests.ps1` -> `Failed: 0`; total = (engineer's pre-edit run, reported) + N, N >= 60.
4. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\tests\RvtDevHarness.Tests.Revit\RvtDevHarness.Tests.Revit.csproj -c "Debug R24"` -> builds.
5. Red proof without git: scratch copy of `HttpRoutingTests.cs` with the `Op=="core.status"` assertion (test 6) and the 404 assertion for `/core/Status` (test 9) inverted; both fail; discard.
6. `Select-String -Path C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Shim\HttpServer.cs -Pattern 'AbsolutePath'` -> no code hit (comments only); `Select-String -Path ...\src\RvtDevHarness.Shim\HttpRouting.cs -Pattern 'Regex'` -> no hit; `Select-String -Path ...\src\RvtDevHarness.Shim\ShimApp.cs -Pattern 'IsValidCoreName'` -> exactly one hit.

## 8. Boundaries
Do not touch: `PipeServer.cs`, `SessionSecret.cs`, `CoreHost.cs`, `KernelServices.cs`, `CommandInvoker.cs`, `TransactionGate.cs`, `SaveSyncGuard.cs`, `RailSnapshot.cs`, anything in Protocol/Core/Cli/Mcp, the unit csproj, `Evaluate`'s check order. Rails (CLAUDE.md, verbatim): "Put new request handling and features in Core, not the shim"; "Loopback only: the shim's HTTP listener binds `http://127.0.0.1:<port>/` and nothing else."; "the core is harness code INSIDE the trust boundary ... no protocol path opens the gate or lifts the guard"; "It must stay **zero-dependency** (Revit API + `RvtDevHarness.Protocol` only) ... Never add a PackageReference"; "No dialogs ... anywhere in shim code". Unchanged: every non-ping request needs the token on both transports (`Evaluate` step 3; pipe `!authed` block); the token is stripped before the Core sees the body.

Threat model (entry -> variant -> rule):
| Entry | Variant | Rule |
|---|---|---|
| HTTP `/core/{name}` | no / wrong / duplicate token | `Evaluate` 401 before route resolution (tests 6, 8, 9) |
| HTTP | wrong Host / any Origin / wrong Content-Type / `GET` | 400 / 403 / 415 / 404, `Evaluate` order unchanged (6) |
| HTTP | upper-case, empty, 65 chars, `.`, `..`, `a..b`, `-x`, `reload`, `_`, non-ASCII, fullwidth | `IsValidCoreName` -> 404 (2, 6, 9) |
| HTTP | trailing slash, extra segment, `//`, query string, fragment | exact raw match; `?`/`#`/`/` outside the name rule -> 404 (1, 3, 9) |
| HTTP | `%2e`, `%2f`, `%00`, `\` | `CanonicalPath` -> `""` -> 404 on net48 and net8 alike (1, 9) |
| HTTP | absolute-form / `*` target | `CanonicalPath` -> `""` -> 404/401 |
| HTTP | body `op` set to `run`/`core-reload`/`ping` | URL op decides; forwarded JSON `op` rewritten (7, 11) |
| HTTP | body `token` member | stripped by `WithoutToken` (7) |
| HTTP | body `1e999` on net8 / not an object | `Parse` throws -> 400 at the existing parse step; `WithOp` null -> 400 |
| HTTP | `/core/reload` | fixed route -> `core-reload` (UI-thread kernel swap, unchanged); `/core/reload.` generic (12) |
| Pipe | `core.<valid>` with token | forwarded unchanged path (13) |
| Pipe | `core.<invalid>` (`core.Bad`, `core.`, `core.reload`, 65 chars) with token | `ShimApp.RouteRequest` -> `unknown op` (5.4); without token -> `unauthorized` first (WP-1.2b) |
| Pipe | `Core.x`, `CORE.x`, `core-reload`, `core:x` | not `core.`-prefixed: existing paths (Core unknown-op, or the kernel `core-reload`) |
| Core | any name | exact registry lookup (1.8a) |
Residuals (note only): a same-user process holding the token can call any registered `core.*` handler (by design); response size is uncapped; pre-existing net8 flaw: `SessionSecret.WithoutToken` serialises outside its try, so a body containing both `token` and `1e999` yields a 500 (fail closed) - owned by `SessionSecret.cs`, not this WP.
Siblings: none concurrent (landing order above). A diff in files outside section 4 is not yours.

## 9. Done
- `git diff --stat` over the five section 4 paths is the whole change; `PipeServer.cs` unchanged; `Evaluate` body unchanged.
- Verification 1-4 green, `Failed: 0`, count rises by N >= 60; greps in 6 as stated.
- `/core/status` with a valid token returns 200 and reaches the router as op `core.status` with a token-free, op-rewritten body; every invalid-name row answers 404 (401 without a token) with zero router calls; `/core/reload` still answers as `core-reload`.
- The matching of ALL routes uses `CanonicalPath(RawUrl)`; the behaviour change for fixed routes (query strings, `//`, `%2f` now 404) is documented in the `HttpRouting` summary and covered by test 10.
- H1 (live, Revit 2024 net48 + one Revit 2025): `curl.exe -s -X POST -H "X-RvtHarness-Token: <token from sessions\<pid>.token>" -H "Content-Type: application/json" -d "{}" http://127.0.0.1:<httpPort>/core/status` returns `type:"result"`, `op:"core.status"`, `ok:true`, `data` with five keys (after `reload-core` of the 1.8a core); `/core/Status` and `//core/status` and `/core/a%2fb` return 404 on net48; fixed routes still work from the CLI.

## 10. Research gaps
- G1 BLOCKING (before merge of 1.8b; not before coding, the code is fail-closed): behaviour of `HttpListenerRequest.RawUrl` on net48 (Revit 2024) and net8 (Revit 2025). No fact sheet covers it (`S10-prefix-interception-result.md:43` only prints it; RS-11 does not mention it). Researcher question: "For `System.Net.HttpListener` bound to `http://127.0.0.1:<port>/` on net48 and on net8-windows, what exact string does `HttpListenerRequest.RawUrl` return for these request targets sent over a raw socket: `/core/x`, `//core/x`, `/core/x/`, `/core/a%2fb`, `/core/%2e%2e`, `/core/x?y=1`, `/core/x#f`, `/core/..`, `/core/a\b`, an absolute-form `POST http://127.0.0.1:<port>/core/x HTTP/1.1`, and `OPTIONS *`? Is it ever decoded, collapsed, or stripped of the query, and does http.sys reject any of them (status) before the listener sees them?" Fail-closed means a wrong answer yields 404s, never a mis-route, but the expected-status values in test 9/10 depend on it.
- G2 non-blocking: whether `HttpClient`-style clients ever send absolute-form targets to a loopback listener (assumed not; origin-form only). Covered by G1's absolute-form row.

## Amendment A2 (orchestrator, 2026-11-10, carry-forward from audits WP-1.7 and WP-1.8a)

Files table gains a sixth file, `src\RvtDevHarness.Shim\ShimLog.cs`, for items 1-2 only.

1. WP-1.7 F1: `RunScope` becomes `internal sealed` (nothing outside the shim assembly and the link-compiled
   unit tests uses it). No behaviour change.
2. WP-1.7 F3: `RunScope.Dispose` must never leave an already-disposed scope current: when restoring, walk
   `_previous` past scopes that are already disposed. Tests in `ShimLogTests.cs` are NOT in this WP's file
   set; put the two new tests (out-of-order disposal leaves no stale scope; a following request on the same
   thread sees none) in `HttpRoutingTests.cs` next to the existing `HttpServerAuthTests` scope tests.
3. WP-1.7 F2: add to `PipeServerAuthTests.cs` (a) the router runs inside the request's scope for an
   authenticated pipe request and the scope is gone afterwards, (b) an unauthenticated request and the
   minimal ping never enter a scope, (c) two successive connections on the same loop thread do not leak a
   tag; and to `HttpRoutingTests.cs` one explicit HTTP leak test (request with a runId, then a request
   without one on the same server: the second sees none) that does not depend on test order.
4. WP-1.7 carry-forward: the HTTP `RunScope.Enter` stays directly after `parsed.Op = op;`, inside the `try`;
   preserve the scope-recording fields of the `SetUp` stub router.
5. WP-1.8a F1: a unit test for the net48 `OverflowException` arm of `CoreResultResponse` encoding, if it
   can be written in this WP's test files without a new file; otherwise report it as still open.
