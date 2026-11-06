# Audit — WP-0.1 [sec] MCP `serve` transport hardening

Auditor: opus (medium), 2026-11-06. Diff scope: `src\RvtDevHarness.Mcp\ServeHost.cs`,
`tests\RvtDevHarness.Tests.Unit\ServeHostIntegrationTests.cs`.

**Verdict: FAIL** — one major finding (F1, spec defect), two minors, five notes.
Disposition (orchestrator): escalated to `security-executor` per strategy §2 (first FAIL on a `[sec]` WP);
fix F1 + F2 + F3, then focused re-audit.

## Findings

| id | severity | file:line | what is wrong | failure scenario | minimal fix |
|---|---|---|---|---|---|
| F1 | major | `ServeHost.cs:133` | Content-Type gate matches `Path.Value == "/mcp"` only; routing also sends `/mcp/` and `/MCP/` to `MapMcp("/mcp")`, so those POSTs skip the gate. The SDK's own check accepts any `+json` media type. | `POST /mcp/` with `Content-Type: application/evil+json` and a `tools/list` body → **200** with the full tool list (same request to `/mcp` → 415). `POST /mcp/` with no Content-Type → 500. No browser exploit today (Origin 403 + SDK 415 on the browser "simple" types), but the plan's rule is beaten with one character. | `context.Request.Path.StartsWithSegments("/mcp", StringComparison.OrdinalIgnoreCase)` instead of the equality; add test `POST /mcp/` with `application/x+json` → 415. |
| F2 | minor | `ServeHostIntegrationTests.cs` `GetHealthz_WithEmptyHostHeader_IsRejected` | Does not isolate Rule 1: with no port, `Host.Port` is null so the port middleware also returns 400. | If `AllowEmptyHosts` regresses to `true` the test still passes. Live: empty Host returns the host-filtering body "Bad Request - Invalid Hostname". | Also assert the body contains `Invalid Hostname`. |
| F3 | minor | `ServeHostIntegrationTests.cs` `PostMcp_WithBodyOverOneMebibyte_IsPayloadTooLarge` | After an `HttpRequestException` the test retries with `ResponseHeadersRead`, which changes nothing about the upload and hides the first failure. | A mid-upload reset throws twice; only the second is reported. | Remove the retry (or assert on the reset explicitly). |
| N1 | note | `ServeHost.cs:104` | `Host: 127.0.0.1:0<port>` parses to the same int → 200. Harmless. | — | none |
| N2 | note | `ServeHost.cs:118-119` | Empty `Origin:` header passes (spec says `IsNullOrEmpty`). Browsers never send it. | — | none, or reject on "header present" |
| N3 | note | pre-existing | `application/json ;charset=x` passes the gate then the SDK's `ReadFromJsonAsync` throws → 500 (was 500 before). | — | follow-up |
| N4 | note | runtime log | Over-limit bodies log a full stack trace at `fail: Microsoft.AspNetCore.Server.Kestrel[13]` → stderr → `shim.clef` as `mcp:` lines. | A local client can make `shim.clef` noisy. | optional filter |
| N5 | note | Done criterion | `git diff --stat` also shows the unrelated pre-existing `CLAUDE.md` edit. | — | scope the criterion to the WP's paths |

## Reproduced verification

- `dotnet build src\RvtDevHarness.Mcp\RvtDevHarness.Mcp.csproj -c Debug` → `0 Warning(s) 0 Error(s)`.
- `pwsh -File scripts\run-unit-tests.ps1` → `Passed! - Failed: 0, Passed: 958, Skipped: 0, Total: 958`, exit 0.
- `dotnet build tests\RvtDevHarness.Tests.Revit\RvtDevHarness.Tests.Revit.csproj` → `0 Warning(s) 0 Error(s)`.
- csproj unchanged (no new PackageReference). `IsLoopbackOrigin` and `revitPid` gone. Live `GET /healthz` → `{"ok":true}`.
- All six spec-named tests present; helper `SendRawGetRequestAsync` added (unrequested, justified).

## Rail probes (patched server on 51987, base server built from `git archive HEAD` on 51988)

Host header (`GET /healthz`), patched/base: `127.0.0.1:P` 200; `localhost:P` 200; `LOCALHOST:P` 200; no port 400;
`127.0.0.1:1` 400/**200**; `127.0.0.1.evil.example:P` 400; `[::1]:P` 400; `127.0.0.1:0P` 200 (N1); `localhost.:P` 400;
`user@127.0.0.1:P` 400; `127.0.0.1:P:P` 400; `127.0.0.1:+P` 400; `127.0.0.1: P` 400; port P+65536 400;
`evil.example:P` + `X-Forwarded-Host: 127.0.0.1:P` 400; `127.0.0.1:1` + X-Forwarded-Host/Port=P 400;
good Host + `X-Forwarded-Host: evil` 200 (no forwarded-headers middleware); absolute-form `http://evil.example:P/healthz` 400;
absolute-form with `Host: evil` 400. Raw socket: empty `Host:` 400 "Invalid Hostname"; no Host 400; HTTP/1.0 no Host 400;
two Host headers 400; tab-padded valid Host 200. Paths: `/healthz/` 200, `/healthz?x=1` 200, `/HEALTHZ` 200.

Origin, patched/base: `http://127.0.0.1` 403/**200**; `http://localhost:P` 403/**200**; `null` 403; lowercase `origin:` 403;
empty `Origin:` 200 (N2); duplicated empty+evil 403; duplicated evil+evil2 403; on `POST /mcp` 403.

Content-Type on `POST /mcp` (Accept sent), patched/base: `application/json` 200; `application/JSON` 200;
`application/json ;charset=x` 500 (N3)/500; `application/json-patch+json` **415**/200; `application/x+json` 415; `text/json` 415;
`text/plain` 415; multipart 415; form-urlencoded 415; missing Content-Type with body **415**/500; `;application/json` 415/500;
method `PoSt` 415.

Path variants with `text/plain`: `/mcp/` 415 (SDK); `/MCP` 415 (gate); `/mcp?x=1` 415 (gate); `/%6Dcp` 415; `/mcp/.` 415;
`/x/../mcp` 415; `//mcp` 404; `/mcp%2F` 404.
Gate bypass (F1): `POST /mcp/` `application/json-patch+json` **200**; `POST /mcp/` `application/evil+json` **200**;
`POST /MCP/` `application/x+json` **200**; `POST /mcp/` no Content-Type **500**.
Methods untouched: `GET /mcp` 405 (also with text/plain); `DELETE /mcp` 405; `POST /healthz` 405; `OPTIONS /mcp/` 405 (403 with Origin).

Body size, patched/base: exactly 1 MiB (whitespace) 400/400; 1 MiB+1 with Content-Length **413**/400; same without explicit
Accept 413/400; 1 MiB+1 chunked **413**/400; 1 MiB+1 `text/plain` 415 (gate answers before body read).

Specific questions: (a) stdio bridge (`McpClientUpstream.cs:34-45`, `UriBuilder` with port) and `DefaultHealthOk`
(`McpServerLauncher.cs:618-639`, status-code only, no Origin) unaffected; launcher port ≥1024 (`McpLauncherConfig.cs:141`) so
Host always carries the port. (b) `Connection.LocalPort` reliable: Kestrel binds `IPAddress.Loopback:port` only; `portOverride: 0`
fixture passes. (c) no legitimate client in the repo sends Origin. (d) yes — F1. Middleware order: host filtering runs before the
three `app.Use` middlewares (empty Host gets the host-filtering body). Concurrency: stateless lambdas.

Tests catch a regression? wrong-port yes (base 200); loopback-Origin yes (base 200); 413 yes (base 400); text/plain no (base
already 415); charset no (guard by design); empty-Host not isolated (F2). Matches the engineer's "4 of 6 red".

## Spec quality notes

1. Rule 4's "exact `/mcp`" overlooked routing's trailing-slash tolerance (root cause of F1).
2. §6 red case for `text/plain` is wrong: the SDK's `StreamableHttpHandler` already returned 415.
3. §6 did not foresee the SDK's 406 Accept check hiding the 413; engineer correctly added the Accept header.
4. The empty-Host test as specified cannot isolate Rule 1 once Rule 2 exists (F2).
5. RS-02 §5 claims `IHeaderDictionary.Origin` does not exist; it does (net8 ref `Microsoft.AspNetCore.Http.Features.xml`). Harmless here.
6. Spec silent on malformed charset (N3) and Kestrel `fail`-level logging of over-limit bodies (N4).
7. Done criterion "diff lists only two paths" should be scoped to the WP's paths (N5).

## Re-audit after security-executor fix (same auditor, 2026-11-06)

**Verdict: PASS.** F1, F2, F3 closed; no new findings; N1–N5 unchanged (N5 now also covers sibling-WP files in the tree).

- F1: gate is now `HttpMethods.IsPost(...) && Path.StartsWithSegments("/mcp", OrdinalIgnoreCase)` plus a three-line comment;
  new tests `PostMcpWithTrailingSlash_WithPlusJsonContentType_IsUnsupportedMediaType` / `..._WithJsonContentType_IsNotRejectedForMediaType`.
- F2: empty-Host test asserts `HTTP/1.1 400` and body contains `Invalid Hostname`; live, Host-without-port gets the "port mismatch" body instead, so the assertion isolates Rule 1.
- F3: 413 test is a single `SendAsync`, no try/catch.
- Rules 1–3, 5, 6 unchanged. Suite: `Passed! - Failed: 0, Passed: 969, Skipped: 0, Total: 969`.
- Probes (evil+json / none / json): `/mcp` 415/415/200; `/mcp/` 415/415/200; `/MCP/` 415/415/200; `/mcp//` 415/415/404;
  `/%6Dcp/` 415/415/200; `/mcp/?x=1` 415/415/200; `/mcp/x` 415/415/404; `/Mcp/./` 415/415/200; `/mcpx` 404; `/mcp%2F` 404.
  Other rails: `Host: 127.0.0.1:1` 400; `Origin: http://127.0.0.1` 403; 1 MiB+1 chunked 413; 1 MiB+1 to `/mcp/` 413; `GET /healthz` 200.
- Open follow-ups carried to the Phase 0 wrap-up: N2 (empty Origin passes), N3 (bad charset → 500), N4 (Kestrel fail-level log noise).
