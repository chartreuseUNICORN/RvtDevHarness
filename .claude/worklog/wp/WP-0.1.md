# WP-0.1 [sec] — harden the MCP `serve` transport in `ServeHost.cs`

## 1. Objective

Close four transport gaps in the MCP `serve` HTTP pipeline — empty-host bypass, no port check, a
porous Origin allowlist, no Content-Type/body-size limits — without touching auth (bearer tokens
are Phase 1) or any other file.

## 2. Plan items covered

Plan `we-need-to-harden-adaptive-mist.md`, Phase 0 item 1, `ServeHost.cs` [sec] (lines 134-139):
`AllowEmptyHosts=false`; allowed hosts exactly `127.0.0.1:{port}`/`localhost:{port}`; reject any
`Origin` header; `POST /mcp` requires `Content-Type: application/json` else 415; cap Kestrel
`MaxRequestBodySize` at 1 MiB; shrink `/healthz` to what `McpServerLauncher.DefaultHealthOk`
needs; plan item 6: extend `ServeHostIntegrationTests` for bad Host, Origin, wrong Content-Type,
oversized body.

Threat-model row (plan "Threat model" table): the Origin/Host/Content-Type half of "Per-session
bearer token … plus Origin rejection, a Host check and JSON-only POST" — the **token itself is
out of scope**, Phase 1 (plan line 102; strategy §4 Phase 0 table, WP-0.1 row).

## 3. Analog

`ServeHostIntegrationTests.cs` for both code and tests: new middleware follows the existing
Origin block's shape (`app.Use(async (context, next) => {...; return;} await next(context));`
added after `app.Build()`, before `app.MapMcp`); new tests follow
`GetHealthz_WithForeignHostHeader_IsRejected`/`GetHealthz_WithForeignOriginHeader_IsForbidden`:
raw `HttpClient`, one header set, one assertion on `response.StatusCode`.

## 4. Files

| Path | New/modify | What changes |
|---|---|---|
| `src\RvtDevHarness.Mcp\ServeHost.cs` | modify | `Build()`: flip `AllowEmptyHosts`; add a Host-port middleware; make the Origin middleware reject unconditionally; add a Content-Type gate for `POST /mcp`; add `MaxRequestBodySize` to the existing `ConfigureKestrel` call; shrink `/healthz`'s body. Remove the now-unused `IsLoopbackOrigin`. |
| `tests\RvtDevHarness.Tests.Unit\ServeHostIntegrationTests.cs` | modify | Add the 6 `[Test]` methods in §6. No change to existing tests. |

Nothing outside this table may change. `ServeOptions.cs` is sibling WP-0.2's file (§8) — do not
edit it, even though `options.RevitPid`/`options.Port` are read here unchanged.

## 5. Prescribed changes

All inside `ServeHost.Build(...)` (`ServeHost.cs:45-120`) unless noted.

### Rule 1 — `AllowEmptyHosts=false`

In `PostConfigure<HostFilteringOptions>` (`ServeHost.cs:67-71`), change `o.AllowEmptyHosts = true;`
to `o.AllowEmptyHosts = false;`. `AllowedHosts` stays `new[] { "127.0.0.1", "localhost" }` (port
numbers excluded from entries — RS-02 §1). Effect: an empty `Host` header gets 400 from the
framework's own `HostFilteringMiddleware` (RS-02 §1), which runs ahead of every `app.Use(...)` call
(RS-02 §2) — before any of this WP's own middleware.

### Rule 2 — Host-port check (new middleware, first, right after `var app = builder.Build();`)

`AllowedHosts` entries are name-only (port excluded), so port enforcement needs its own check.
Learn the bound port from the live connection, not the `port` local: with `portOverride: 0` (the
test fixture's "any free loopback port"), `port` stays `0` and cannot be compared against.
`HttpContext.Connection.LocalPort` (`int`, confirmed by reflection against this machine's
`Microsoft.AspNetCore.Http.Abstractions.dll`, net8.0) is the actual accepted-connection port, so
it is correct in both the test and production.

```csharp
app.Use(async (context, next) =>
{
    var hostPort = context.Request.Host.Port; // int?, confirmed by reflection on this machine
    if (hostPort is null || hostPort.Value != context.Connection.LocalPort)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        await context.Response.WriteAsync("Bad Request: Host port mismatch.");
        return;
    }
    await next(context);
});
```
Rules: (1) `Host` with no port (`HostString.Port` null) → 400. (2) `Host` port ≠
`context.Connection.LocalPort` → 400. (3) Matching port → passes.

### Rule 3 — Origin: reject any, not just non-loopback

Replace the existing block (`ServeHost.cs:94-107`, condition
`!string.IsNullOrEmpty(origin) && !IsLoopbackOrigin(origin)`) so the condition is just
`!string.IsNullOrEmpty(origin)` — i.e. drop the `IsLoopbackOrigin` allowlist entirely:
```csharp
app.Use(async (context, next) =>
{
    var origin = context.Request.Headers["Origin"].ToString();
    if (!string.IsNullOrEmpty(origin))
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        await context.Response.WriteAsync("Forbidden: cross-origin request.");
        return;
    }
    await next(context);
});
```
Delete the now-unused private `IsLoopbackOrigin(string)` (`ServeHost.cs:143-157`) — nothing else
calls it. Keep the 403 body text unchanged (`"Forbidden: cross-origin request."`) — the existing
`GetHealthz_WithForeignOriginHeader_IsForbidden` test only asserts the status code.

Rules: (1) any non-empty `Origin` → 403, regardless of value. (2) no `Origin` → passes.

### Rule 4 — Content-Type gate on `POST /mcp`

Add a third middleware, after Origin, before `app.MapMcp("/mcp")`:
```csharp
app.Use(async (context, next) =>
{
    if (HttpMethods.IsPost(context.Request.Method) &&
        string.Equals(context.Request.Path.Value, "/mcp", StringComparison.OrdinalIgnoreCase))
    {
        var mediaType = context.Request.ContentType?.Split(';')[0].Trim();
        if (!string.Equals(mediaType, "application/json", StringComparison.OrdinalIgnoreCase))
        {
            context.Response.StatusCode = StatusCodes.Status415UnsupportedMediaType;
            await context.Response.WriteAsync("Unsupported Media Type: application/json required.");
            return;
        }
    }
    await next(context);
});
```
Uses a plain split-on-`;` comparison, not `MediaTypeHeaderValue.TryParse` — RS-02 §4 flags that
type as ambiguous between `Microsoft.Net.Http.Headers`/`System.Net.Http.Headers` with different
shapes; the plain comparison needs no such type and meets the plan's wording exactly.

Rules: (1) `POST /mcp` with media type (text before first `;`, trimmed) `application/json`
(case-insensitive) → passes; `application/json; charset=utf-8` passes (charset discarded by the
split). (2) `POST /mcp` with any other/no Content-Type → 415. (3) any other method or path
(`GET /mcp`, `DELETE /mcp`, `GET /healthz`) → untouched; the guard excludes them regardless of
what `MapMcp` itself registers.

### Rule 5 — Cap request body size

In the existing `builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, port));`
(`ServeHost.cs:52`), add the limit in the same lambda:
```csharp
builder.WebHost.ConfigureKestrel(k =>
{
    k.Listen(IPAddress.Loopback, port);
    k.Limits.MaxRequestBodySize = 1024 * 1024; // 1 MiB
});
```
`MaxRequestBodySize` is `long?` on `KestrelServerLimits`, default ~28.6 MB (RS-02 §3); Kestrel
itself answers an over-limit body with 413 (enforced on read, or immediately from `Content-Length`
if that already exceeds the limit) — no application code needed.

### Rule 6 — Shrink `/healthz`

`McpServerLauncher.DefaultHealthOk` (`src\RvtDevHarness.Shim\McpServerLauncher.cs:618-639`, read
only, not in the file set) reads nothing from the body — only
`response.StatusCode == HttpStatusCode.OK` (line 632). No other repo code reads
`pid`/`revitPid`/`port` from `/healthz`. Replace the `Results.Json(new { ok = true, pid =
Environment.ProcessId, revitPid = options.RevitPid, port })` body with
`Results.Json(new { ok = true })`. Rule: body is exactly `{"ok":true}`. Existing
`GetHealthz_OnLoopback_ReturnsOk` (`Does.Contain("\"ok\":true")`) is unaffected.

## 6. Tests

All in `ServeHostIntegrationTests.cs`, same pattern as the existing `GetHealthz_With...` tests.

| Test name | Request | Assertion | Red case today |
|---|---|---|---|
| `GetHealthz_WithEmptyHostHeader_IsRejected` | GET `/healthz`, `Headers.Host = ""` | `StatusCode == 400` | `AllowEmptyHosts=true` lets it through → 200 |
| `GetHealthz_WithWrongPortInHostHeader_IsRejected` | GET `/healthz`, `Headers.Host = "127.0.0.1:1"` (≠ `_port`) | `StatusCode == 400` | No port check; `AllowedHosts` is name-only → 200 |
| `GetHealthz_WithLoopbackOriginHeader_IsForbidden` | GET `/healthz`, `Origin: http://127.0.0.1` | `StatusCode == 403` | `IsLoopbackOrigin` allows it → 200 |
| `PostMcp_WithTextPlainContentType_IsUnsupportedMediaType` | POST `/mcp`, `Content-Type: text/plain`, non-empty body | `StatusCode == 415` | No Content-Type gate → reaches the MCP handler, not 415 |
| `PostMcp_WithJsonContentTypeAndCharset_IsNotRejectedForMediaType` | POST `/mcp`, `Content-Type: application/json; charset=utf-8`, minimal JSON-RPC-shaped body | `Is.Not.EqualTo(HttpStatusCode.UnsupportedMediaType)` | Guards a naive raw-header equality check (includes `;charset=...`) that would wrongly 415 — a plausible wrong implementation, not today's actual behaviour |
| `PostMcp_WithBodyOverOneMebibyte_IsPayloadTooLarge` | POST `/mcp`, `Content-Type: application/json`, body = 1 MiB + 1 byte | `StatusCode == 413` | Default limit ~28.6 MB accepts it → not 413 |

Existing tests (`GetHealthz_WithForeignOriginHeader_IsForbidden`,
`GetHealthz_WithForeignHostHeader_IsRejected`, `GetHealthz_OnLoopback_ReturnsOk`, the four
`ListTools`/`ListResources`/`CallTool`/`ReadResource` tests) must still pass unmodified.

## 7. Verification

Run from `C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness`:

1. `dotnet build src\RvtDevHarness.Mcp\RvtDevHarness.Mcp.csproj -c Debug` — clean build, 0 errors.
2. `scripts\run-unit-tests.ps1` — `Failed: 0`, including the 6 new tests and all pre-existing
   `ServeHostIntegrationTests` green.
3. `dotnet build tests\RvtDevHarness.Tests.Revit\RvtDevHarness.Tests.Revit.csproj` — not touched;
   build only to confirm nothing else broke. No live-Revit behaviour to verify for this WP (pure
   HTTP middleware, exercised entirely in-process by `ServeHostIntegrationTests`).

Both shim TFMs and both Core TFMs are untouched by this WP's source — record in the engineer
report that they were not rebuilt, since nothing in their source changed.

**H0 checkpoint (human, after this WP and its siblings land):** curl checks — bad Host → 400, any
Origin → 403, `text/plain` → 415, body > 1 MiB → 413 — plus confirm Claude Code's MCP tools still
work through `serve`. Not run by the engineer or this spec; recorded so the human knows it is owed.

## 8. Boundaries

- **No bearer token, no `Authorization` check** — Phase 1 (plan line 102: "the token itself is
  Phase 1, NOT this WP"; "Threat model" table).
- **Do not touch** `ServeOptions.cs`, `BridgeOptions.cs`, `Program.cs`, `StdioHost.cs`,
  `HarnessTools.cs`, `HarnessToolArgs.cs`, `RepoPath.cs`, `BridgeCore.cs`, `HarnessResources.cs`,
  `RepoPolicy.cs`, `HarnessToolArgsTests.cs`, `BridgeCoreTests.cs`, `RepoPolicyTests.cs` — sibling
  WP-0.2's files, running concurrently (strategy §4, Phase 0, Group A). A need for anything from
  `ServeOptions.cs` beyond what's already read is a follow-up, not an in-WP edit.
- **Do not touch** `McpServerLauncher.cs` or anything under `src\RvtDevHarness.Shim\` — read-only
  context for Rule 6 only. Per `RvtDevHarness\CLAUDE.md`'s delegation table, touching
  `McpServerLauncher.cs`/`ToggleMcpServerCommand` goes to `security-executor`, not this WP.
- **No new `PackageReference`.** Every type used (`HostFilteringOptions`, `KestrelServerLimits`,
  `HttpMethods`, `PathString`, `HostString`, `ConnectionInfo`) is already reachable from
  `ServeHost.cs`'s existing usings or the ASP.NET Core framework reference.
- **Loopback-only binding stays.** `k.Listen(IPAddress.Loopback, port)` unchanged; this WP adds a
  limit in the same `ConfigureKestrel` call, not a new listener.
- Rail quoted from `RvtDevHarness\CLAUDE.md`: "Loopback only: the shim's HTTP listener binds
  `http://127.0.0.1:<port>/` and nothing else." — this WP's `serve` listener is the MCP analog and
  stays loopback-only.
- Scope cap (strategy §3): ≤ 6 files (this WP touches 2), one build cluster (Mcp).

## 9. Done

- `ServeHost.cs` has: `AllowEmptyHosts = false`; a Host-port middleware comparing
  `context.Request.Host.Port` to `context.Connection.LocalPort`; an Origin middleware that 403s on
  any non-empty `Origin`, with no `IsLoopbackOrigin` left (`grep -n IsLoopbackOrigin ServeHost.cs`
  → nothing); a Content-Type gate 415-ing non-`application/json` `POST /mcp`;
  `k.Limits.MaxRequestBodySize = 1024 * 1024` in the existing `ConfigureKestrel` lambda; `/healthz`
  returning only `{ ok = true }` (`grep -n "revitPid = options.RevitPid" ServeHost.cs` → nothing).
- `ServeHostIntegrationTests.cs` contains the 6 new tests named in §6 by name.
- §7's build and `scripts\run-unit-tests.ps1` commands both exit 0, `Failed: 0`.
- No file outside §4's table has a diff (`git diff --stat` against the WP's base commit lists only
  the two paths in §4).

## 10. Research gaps

- **Content-Type parsing API.** RS-02 §4 flags `MediaTypeHeaderValue.TryParse` as ambiguous
  (`Microsoft.Net.Http.Headers` vs `System.Net.Http.Headers`, different shapes) and its own cited
  URL as wrong. This spec sidesteps it by prescribing a plain `Split(';')[0].Trim()` comparison on
  `HttpRequest.ContentType` (Rule 4), which needs no such type — nothing here is `UNVERIFIED`, but
  the engineer must not substitute `MediaTypeHeaderValue` without re-verifying which namespace's
  overload resolves in this project.
- **Exact HTTP methods `MapMcp("/mcp")` registers** (whether `GET`/`DELETE` are mapped under
  `Stateless = true`; whether unset `EnableLegacySse` means no `/sse`/`/message` routes) was not
  traced into the SDK's compiled routing — its XML doc confirms legacy SSE endpoints are added
  only when `EnableLegacySse` is explicitly set (unset here) but doesn't enumerate the Streamable
  HTTP endpoint's own verbs. Does not block Rule 4: the gate is a method+path condition
  (`HttpMethods.IsPost(...) && path == "/mcp"`), correct regardless of which other verbs `MapMcp`
  maps on the same path.
