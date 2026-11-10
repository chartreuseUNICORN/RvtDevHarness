VERDICT: PASS

# Audit WP-1.3c-ii - MCP `serve` requires the Bearer; the stdio bridge reads the token file and sends it [sec]

There are no blockers or majors. There is 1 minor finding and 10 notes.

The Bearer gate holds against every route, method, header and encoding I tried (61 raw-socket probes). Only an exact `GET /healthz` gets through without the token, plus forms the framework normalises to that same path (`/HEALTHZ`, `/./healthz`, `/%68ealthz`, `/healthz?x`, absolute-form). Those forms only ever reach the `{"ok":true}` endpoint.

The middleware order is Host 400 -> Origin 403 -> Bearer 401 -> Content-Type 415 -> routing 404/405. `serve` refuses to start without a well-formed token (exit 7). The bridge reads the token from the file only, re-reads it on every connect, and opens no socket without it. It sends the token directly: a configured environment proxy was not used (shown against a control) and no redirect was followed. Handles stayed flat over 200 failed connects.

The one minor finding: in production, ASP.NET Core's default builder copies `RVTHARNESS_TOKEN` into `IConfiguration`. That contradicts the code comment and spec 5.1.4, and the test meant to catch it is vacuous. It gives no new exposure, because the same value sits in the process environment by design.

## Snapshot identity

At audit end, HEAD was 7a26849. HEAD moved during the audit from 82ebf85 when WP-1.5b was committed as d7743f8/7a26849. That commit holds the PySandbox files that were staged baseline in the snapshot. `git diff --cached --stat` is now exactly the six WP paths: `6 files changed, 1419 insertions(+), 17 deletions(-)`. No WP path has unstaged changes.

I compared each index blob with `git hash-object --path=<p>` of the snapshot file. The snapshot is `$env:TEMP\wp13cii-audit-tree`, with CRLF normalised by the path filter.

| path | index blob | snapshot |
|---|---|---|
| src/RvtDevHarness.Mcp/ServeHost.cs | 069437a | 069437a |
| src/RvtDevHarness.Mcp/McpClientUpstream.cs | 28987a4 | 28987a4 |
| src/RvtDevHarness.Cli/AssemblyInfo.cs | 19e8319 | 19e8319 |
| tests/RvtDevHarness.Tests.Unit/ServeHostIntegrationTests.cs | 7d74eb9 | 7d74eb9 |
| tests/RvtDevHarness.Tests.Unit/BridgeRelayIntegrationTests.cs | 5231854 | 5231854 |
| tests/RvtDevHarness.Tests.Unit/McpBearerTests.cs | 690ed4e | 690ed4e |

The unit csproj change in the snapshot (the `PySandboxDecision.cs` link) belongs to WP-1.5b, which is now committed. It is not part of this WP.

## Findings

| id | sev | file:line | what | evidence / failure scenario | suggested fix |
|---|---|---|---|---|---|
| F1 | minor | src/RvtDevHarness.Mcp/ServeHost.cs:122-123 (comment), :130 (`WebApplication.CreateBuilder(new string[0])`); McpBearerTests.cs:652-655 | `CreateBuilder` loads the environment-variables configuration source. In production the shim launcher sets `RVTHARNESS_TOKEN`, so `IConfiguration["RVTHARNESS_TOKEN"]` holds the live token. Any DI component can read it, and any future config dump would print it. This breaks the comment "never put in IConfiguration" and spec 5.1.4. Test 6.1.11 enumerates `app.Configuration` without the env var set, so it passes vacuously. | Probe P3, in-process with a fake token in the env: `IConfiguration[RVTHARNESS_TOKEN] equals token = True`; `app.Configuration.AsEnumerable has token = True`. Nothing reads or dumps config today: no HttpLogging, no diagnostics endpoint, no config logging. Every in-process component can already call `Environment.GetEnvironmentVariable`, and spec 5.1.6 deliberately keeps the variable for the in-process CLI fallback. So there is no new exposure, only an untrue invariant. | Either (a) after `CreateBuilder`, remove the unprefixed `EnvironmentVariablesConfigurationSource` from `builder.Configuration.Sources` (keep the `ASPNETCORE_` prefixed one), or (b) reword the comment to "not in DI or logs; the env var itself is visible to IConfiguration and in-process code by design". In both cases make 6.1.11 real: set `RVTHARNESS_TOKEN` (fake) in try/finally before `Build`, then assert the outcome you chose. |
| F2 | note | McpClientUpstream.cs DisposeAsync (`_transport.DisposeAsync`) | Mutant M18 (upstream never disposes the transport) survives all 143 tests. Deviation 2b is therefore correct but untested. | Probe P5: `HttpClient still usable after McpClient.DisposeAsync (transport NOT disposed by client); disposed after transport dispose; double transport dispose ok`. Without 2b, every reconnect leaks one HttpClient and handler. | Optional test: inject a counting handler or check `ObjectDisposedException` on the owned client after `upstream.DisposeAsync()`. A seam would be needed. |
| F3 | note | ServeHost.cs:111 | Mutant M5 (`FixedTimeEquals` -> `SequenceEqual`) survives, as expected. It behaves identically, and timing is not unit-testable. | Mutant table. | None. |
| F4 | note | McpClientUpstream.cs:94-99 | Stamps are matched on the `pid` field in the file content. A same-user process can write `9999.json` claiming pid 4242 with its own port, and `ResolveBearerToken(<its port>)` then returns the live session's token. This is inside the residual spec 5.2.5 accepts: same user, and that process could read `4242.token` itself. | Probe P7: `forged 9999.json (content pid 4242, port 47011): RETURNS live token for port 47011`. | Hardening, optional (a later WP, SessionStamp level): ignore a stamp whose file name differs from its `pid`. |
| F5 | note | McpClientUpstream.cs ListTools/CallTool/ReadResource | Exceptions after a successful connect are not scrubbed (admitted gap). A server that echoes the bearer in a later error body would land it in BridgeCore's log and in a tool's error text. Only a same-user squatter can do this, and it already holds the token. The real server's 401 body is a constant. | Code read; connect-time scrub proven by M12 (killed). | Later: route `Describe(ex)` through `PipeClient.Redact` with the connection's token, or wrap the upstream calls with the same scrub. |
| F6 | note | ServeHost.cs:145-148 (log filters) | No `Authorization` header value is logged at any level. With the framework filters forced to Trace, Hosting/Routing/HostFiltering/Kestrel.BadRequests echo values the caller placed in the URL, the Host header, or a malformed header name. At the production Warning filter none of these are emitted. `CreateBuilder` also loads env config, so a provider-specific `Logging__Console__LogLevel__Microsoft.AspNetCore=Debug` in serve's environment could re-enable them. Only whoever controls serve's environment (the shim launcher) could set that. | Probe P8 (Trace): `trace lines=127 tokenHits=10`, all in request URL/host/bad-header-name lines, none from `Authorization`. The shipped `ServeLogging_NeverCarriesTheToken` passes at the real filter levels. | None required. Removing the env config source (F1 a) closes the override path too. |
| F7 | note | ServeHost.cs:92-112 | Kestrel trims optional whitespace around header values, so `Authorization:    Bearer <tok>   ` is accepted. That is HTTP parsing, not padding inside the field value. It is not a bypass: the exact token is still required. | Probe P1 rows `trailing spaces (OWS)` and `leading OWS` -> 200. | Spec wording only (see spec notes). |
| F8 | note | ServeHostIntegrationTests.cs:102, McpBearerTests.cs:346/:610/:626 | These test clients use the SDK's default HttpClient, which honours `HTTP_PROXY`. Loopback is NOT bypassed: probe P6 shows `bypassed=False`. On a developer machine with a proxy set, these tests would send the fake bearer to the proxy, or fail. Test-only, fake tokens. | Probe P6 control: default HttpClient contacts=1. | Optional: pass `new HttpClient(HttpTransport.CreateHandler())` in the test transports. |
| F9 | note (carry-forward) | BridgeCore.cs:139/156/238 (unchanged) | A 401 (token mismatch) reaches Claude as "MCP server is not active - click 'MCP Server' ...", which points the human the wrong way. `StatusCode` is preserved (`HttpRequestException.StatusCode == Unauthorized`, test + probe), so a later exit-10 mapping can use it. No code reads `InnerException`/`StatusCode` today (grep). | Probe P5 `last=HttpRequestException: ... 401 (Unauthorized). Response body: Unauthorized: bearer token required.; status=Unauthorized`. | WP-1.3b follow-up: in `BridgeCore`, map `HttpRequestException{StatusCode:401}` to the exit-10 wording. |
| F10 | note | src/RvtDevHarness.Cli/AssemblyInfo.cs:4 | `InternalsVisibleTo("RvtDevHarness.Mcp")` exposes all CLI internals (`SessionToken`, `PipeClient.Redact`, `HttpTransport.CreateHandler`, ...) at compile time to any assembly named so. The assembly is not strong-named. IVT is not a runtime boundary (reflection reaches internals anyway), nothing hot-loads into the CLI/MCP processes, and both ship together. No impact. It was not added to the shim (grep: no `InternalsVisibleTo` in src/RvtDevHarness.Shim). | grep. | None. |
| F11 | note | spec section 9 "auditor may run dotnet run ... serve" | Not run: my boundary forbids starting a real `RvtDevHarness.Mcp.exe`. Covered in-process instead. `Run_WithoutAWellFormedTokenVariable_Exits7_AndEchoesNothing` (unset and upper-case) passes, and mutant M8 is killed by it. `Program.cs:29-48` reaches `ServeHost.Run` with no earlier env read. | Test + mutant. | H1 may run it. |

## Conformance (spec sections 4, 5, 9)

- **Files:** exactly the six section 4 paths (see snapshot identity). There is no PackageReference, csproj, Protocol, Shim, StdioHost, BridgeCore, SessionLocator, HarnessTools, CliToolRunner or McpAuditLog change. `ServerInstructions` is unchanged by this WP.
- **5.1.1** `TokenEnvVar = "RVTHARNESS_TOKEN"` (:49). **5.1.2** `TryReadToken`: ordinal [0-9a-f], 64 characters, `token=""` on failure, and a null getter returns false. Probe P4 fuzz returned false with an empty token for null, empty, whitespace, 63, 65, upper case, an Arabic-Indic digit, a fullwidth digit, quoted 64/66, `\n`, CRLF and NUL; only the valid token returned true. **5.1.3** `BearerMatches`: null -> false; length check against `7 + expected.Length`; ordinal `StartsWith("Bearer ")`; UTF-8 bytes length recheck; `FixedTimeEquals`. An extra guard returns false for a null or empty `expected`: harmless and stricter. **5.1.4** `Build(..., string? bearerToken, int? portOverride = null)`. The token is not in DI (`GetService<string>`/`<byte[]>` null; `AddSingleton(.*[tT]oken` grep empty). It IS in `IConfiguration` via env import (F1). **5.1.5** The middleware sits after Origin and before Content-Type, with the exact exempt rule, a constant body and `WWW-Authenticate: Bearer`. **5.1.6** `Run` reads the token first and exits 7 (`ExitCodes.UsageOrConfig = 7`, Protocol/ExitCodes.cs:28, not renumbered) with the constant stderr line. **5.1.7** No token in logs (F6) or the 401 body.
- **5.2.1** `ResolveBearerToken` matches (a)-(f) word for word. It adds the 1..65535 range check (deviation 2c) and `CultureInfo.InvariantCulture` formatting. `SessionToken.Resolve(pid, SessionDir, _ => null)` makes it file-only. **5.2.2** Both overloads exist; `StdioHost.cs:47` still binds the `(int, CancellationToken)` method group (it builds). `EndpointFor(port)` runs before `ResolveBearerToken`. That is pure validation with no I/O, so "nothing sent without a token" holds (`ConnectAsync_NoTokenFile_OpensNoConnection`: 0 contacts). **5.2.3** No static, field or cache. M14 (cache) is killed by 10 tests. **5.2.4/5.2.5** unchanged wrapper; residuals as stated (F4, F9).
- **5.3** One IVT line, on the CLI only.
- **Section 9 Done:** matrix, absent-token, ordering, bridge header and re-read are all green. The new-case count N = 122 (121 `McpBearerTests` + 1 `BridgeRelay`) >= 90. The sessions-dir count before/after was not taken, because my boundary forbids reading the real `%LOCALAPPDATA%\RvtDevHarness`. Every test I ran used `BaseDirOverride` temp roots.

## Deviations

| # | deviation | ruling | reason |
|---|---|---|---|
| 1 | Caller-owned `HttpClient(HttpTransport.CreateHandler(), disposeHandler: true)` with `ownsHttpClient: true`, although A1 said none | **ACCEPT** | The binding WP-1.3a carry-forward (no proxy, no redirect on every HTTP client) cannot be met with the SDK's internal client. Proven: a fresh process with `HTTP_PROXY`/`ALL_PROXY` pointing at a counter showed the default HttpClient control contacting it (1) and the bridge not (0), while still listing 11 tools. 301/302/307/308 redirects: the first hop saw the bearer and the Location target got 0 contacts. M11 (default client) is killed by 3 tests. `AdditionalHeaders` is still the header mechanism and `OAuth` is unset, as A1 requires. |
| 2a | Connect-time scrub: rethrow with the token redacted; `HttpRequestException` keeps `StatusCode`; inner exception dropped | **ACCEPT** | `BridgeCore.Describe` uses only `GetType().Name` + `Message`, and nothing in Mcp reads `InnerException`/`StatusCode` (grep), so dropping the inner exception loses nothing callers rely on. `StatusCode` survives for the future exit-10 mapping. M12 is killed. The scrub is applied only when the token is present, so ordinary errors keep their original type and stack. |
| 2b | The upstream holds and disposes the `HttpClientTransport` | **ACCEPT** | Probe: `McpClient.DisposeAsync` leaves the transport and HttpClient alive; transport dispose disposes the client; double dispose (transport and upstream) is safe. Handles stayed at 523 -> 523 over 200 failed connects, with 0 established connections left. Untested (F2). |
| 2c | Port range 1..65535 in `ResolveBearerToken` | **ACCEPT** | A stamp has `McpPort=0` while the server is off, so port 0 must never select a session. M13 is killed. |

## Reproduced verification (snapshot, one at a time, `--no-incremental` builds)

- Mcp `-c Debug`: `Build succeeded.` `0 Warning(s)` `0 Error(s)`.
- Cli: `0 Warning(s)` `0 Error(s)`.
- Shim `Debug R24 -p:SkipAddinDeploy=true`: `0 Warning(s)` `0 Error(s)`. Shim `Debug R25`: `0 Warning(s)` `0 Error(s)`.
- Core `Debug R24`: `0 Warning(s)` `0 Error(s)`. Core `Debug R25`: `0 Warning(s)` `0 Error(s)`.
- Tests.Unit build: `0 Warning(s)` `0 Error(s)`.
- Fixtures `FullyQualifiedName~ServeHost|FullyQualifiedName~BridgeRelay|FullyQualifiedName~McpBearer`: `Passed!  - Failed:     0, Passed:   143, Skipped:     0, Total:   143, Duration: 1 s - RvtDevHarness.Tests.Unit.dll (net8.0)`. Run 5 more times: 5/5 identical. Split: McpBearer 121, ServeHostIntegration 16, BridgeRelay 6.
- Full suite, run 1: `Passed!  - Failed:     0, Passed:  2024, Skipped:     1, Total:  2025, Duration: 1 m 4 s - RvtDevHarness.Tests.Unit.dll (net8.0)`. Run 2: `Passed!  - Failed:     0, Passed:  2024, Skipped:     1, Total:  2025, Duration: 1 m 2 s`. The stderr line `McpAuditLog: failed to write a line.` is the pre-existing warn-once test (WP-0.4).
  - Explanation: 1835 (HEAD 82ebf85 total per the WP-1.3c-i audit) + 68 (`PySandboxDecisionTests`, WP-1.5b, now committed) + 122 (this WP) = 2025.
- Tests.Revit `-c "Debug R24"`: `0 Warning(s)` `0 Error(s)`.
- Structural greps:
  - `RVTHARNESS_TOKEN|Bearer|\.Token\b` over Mcp/*.cs: hits only in ServeHost.cs and McpClientUpstream.cs. The only `Console`/`Write` hit is the constant refusal line (:277), which prints the variable NAME, never the value.
  - `AddSingleton\(.*[tT]oken` in ServeHost.cs: nothing.
  - No `UseHttpLogging`/`AddHttpLogging`/`GetEnvironmentVariables` in src.
  - The shim and Mcp csprojs have no new PackageReference, and Mcp has no Revit reference.
- Red proof: covered by the mutants below. Removing the Bearer check fails 52 tests; omitting the header fails 9.

## Rail probes (in-process `ServeHost.Build(..., Token, portOverride: 0)`, OS-chosen ports, fake tokens; copy `$env:TEMP\wp13cii-probe`)

P1 raw socket, 61 requests:

- **401 with the constant body `Unauthorized: bearer token required.` and `WWW-Authenticate: Bearer`:**
  - Methods and verbs: POST/GET(SSE)/DELETE(with `Mcp-Session-Id`)/PUT/TRACE `/mcp`; OPTIONS `*`; WebSocket upgrade; h2c upgrade.
  - Paths: legacy `/sse`, `/message`, `/mcp/sse`, `/mcp/message`; `/healthz/`, `//healthz`, `/healthz;x`; HEAD/POST/OPTIONS `/healthz`; `/healthz/../mcp`, `/healthz/..%2fmcp`, `/healthz%2f..%2fmcp`; GET `/nonexistent`.
  - Request forms: absolute-form `/mcp`; HTTP/1.0 with Host.
  - Authorization variants: lower-case scheme, tab separator, comma-joined, two lines, trailing data, 65 characters, upper-case hex, fullwidth-digit UTF-8.
  - Token sent anywhere else: query `access_token`, Cookie, `X-RvtHarness-Token`, `Proxy-Authorization`.
- **200 `{"ok":true}`:** `GET /healthz`, `/HEALTHZ`, `/healthz?x`, `/./healthz`, `/%68ealthz`, absolute-form `/healthz`. All route to the same endpoint, whose headers are Content-Type, Server and Transfer-Encoding only: no version, pid or port.
- **Pre-auth framework refusals (identical regardless of token):** 400 for HTTP/1.0 without Host, `%00`, an absolute-form foreign host, and a foreign Host with the correct bearer. The 1 MB header has its connection reset by Kestrel. 403 for an Origin with the correct bearer and for a CORS preflight.
- **With the bearer:** `/mcp` POST -> 200 SSE; GET/DELETE `/mcp` -> 405 (stateless); `/sse`, `/mcp/sse`, `/mcp/message` -> 404 (the legacy SSE endpoints are not mapped).
- No response echoed the token (`tokenEcho=False` everywhere).
- CONNECT timed out: the probe omitted `Connection: close`. Inconclusive and not security-relevant, since it never reaches application code without passing the same middleware.

Other probes:

- P2: an authenticated `initialize` returns no `Mcp-Session-Id` (stateless). `tools/list` with a session id and no bearer -> 401.
- P3: env import into `IConfiguration` (F1).
- P4: fuzz (see 5.1.2). `BearerMatches` with a NUL in last position -> false; with null `expected` -> false.
- P5: redirects 301/308 -> 0 target contacts, `toStringHasToken=False`; disposal and leak results as in 2b.
- P6: env proxy in a fresh process -> bridge contacts 0 (control 1).
- P7: forged stamp (F4).
- P8: Trace logging (F6).

Shim: no PackageReference and no dialog added (the WP touches no shim file). Loopback only: `k.Listen(IPAddress.Loopback, port)` is unchanged, and the bridge URI is the structural `127.0.0.1`. The MCP tool surface is unchanged: no tool or resource gained a port, pipe, URL, endpoint or token parameter. CLI code reads the env var only in `SessionToken` (Describe never prints it). `ServerInstructions` is untouched and still true.

## Mutants (copy `$env:TEMP\wp13cii-mut`, three fixtures, 143 tests)

| id | mutant | result |
|---|---|---|
| M1 | Bearer check removed | killed (52 failed) |
| M2 | `/healthz` segment-prefix match | killed (5) |
| M3 | `/healthz` exempt with no token | killed (4) |
| M4 | scheme OrdinalIgnoreCase | killed (11) |
| M5 | FixedTimeEquals -> SequenceEqual | **survives** (behaves identically, F3) |
| M6 | Bearer middleware moved after MapMcp/MapGet | killed (1: `NoBearer_PostMcpTextPlain_Is401_NotA415`) |
| M7 | Bearer middleware before Origin | killed (1: `NoBearer_WithLoopbackOrigin_Is403`) |
| M8 | Run continues without token | killed (2) |
| M9 | bridge falls back to env | killed (1) |
| M10 | bridge header not sent | killed (9) |
| M11 | default `new HttpClient()` | killed (3) |
| M12 | scrub removed | killed (1) |
| M13 | port 0 accepted | killed (1) |
| M14 | token cached | killed (10) |
| M15 | TryReadToken accepts upper hex | killed (3) |
| M16 | Build skips token validation | killed (3) |
| M17 | WWW-Authenticate removed | killed (4) |
| M18 | upstream does not dispose transport | **survives** (F2) |

## Carry-forward

- WP-1.3b F1 (SKILL.md status list, and documenting 401/exit 10) is still open.
- Exit-10 wording for an MCP 401 in BridgeCore (F9).
- C8 docs: direct Streamable-HTTP clients must send `Authorization: Bearer <sessions\<pid>.token>`. The `.mcp.json`/Claude Desktop stdio configs need no token. Update the mcp-client wiring docs.
- Phase 2/3: post-connect scrub (F5), stamp filename == pid (F4), env config source removal (F1).

## H1 live-check list (human, Revit 2024, after the shim reinstall)

1. With Revit closed: shim reinstall and restart, then `install-mcp` (no `RvtDevHarness.Mcp` process running).
2. The ribbon "MCP Server" button starts the server; `mcpPort` appears in the stamp.
3. `curl.exe -i -X POST http://127.0.0.1:<mcpPort>/mcp` -> 401 + `WWW-Authenticate: Bearer`. The human repeats it with `Authorization: Bearer <file>` and expects 200. `curl.exe -i http://127.0.0.1:<mcpPort>/healthz` -> 200.
4. Claude Code AND Claude Desktop through the stdio bridge list 11 tools, and `harness_status` returns exit 0.
5. Restart Revit and turn the button back on: the next tool call succeeds without restarting the client.
6. Rename the token file: the tool result names the token file. Restore it: the next call recovers.
7. Start the client with `HTTP_PROXY`/`HTTPS_PROXY` set to a dead port: the bridge still works.
8. `Select-String -Path "$env:LOCALAPPDATA\RvtDevHarness\logs\*" -Pattern '[0-9a-f]{64}'` and the audit ledger (excluding `argsHash`) show no token.

## Spec quality notes

- 5.1.4 / threat table "not in IConfiguration": the spec missed that `WebApplication.CreateBuilder` imports environment variables. Test 6.1.11 as written cannot detect it (F1). Future specs should either name the configuration source to remove or drop the claim.
- 5.1.3 "no padding": HTTP optional whitespace around the field value is stripped by Kestrel before the middleware sees it. State the rule as being on the parsed field value (F7).
- A1 "No caller-owned HttpClient" conflicted with the binding no-proxy/no-redirect carry-forward from WP-1.3a. The engineer correctly chose the binding rule. Amendments should be checked against carry-forwards.
- The order rationale in 5.1.5 implies `app.Use` placement relative to `MapMcp` is irrelevant. M6 shows it matters here: moving the middleware after the `Map*` calls let the Content-Type 415 precede the 401. Keep the explicit placement rule.
- Section 9 sessions-dir before/after and the `dotnet run serve` check both conflict with the auditor boundary (no real `%LOCALAPPDATA%`, no real Mcp.exe). Assign them to H1 or the engineer.