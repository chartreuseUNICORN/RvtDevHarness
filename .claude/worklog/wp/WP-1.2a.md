# WP-1.2a - session secret + HTTP token/Host/Origin/Content-Type enforcement [sec]

SIZE NOTICE: 7 files (strategy cap 6; the 7th is a 6-line csproj link) and ~550 diff lines incl. tests. Offered cut if the orchestrator wants it: 1.2a-i = `SessionSecret.cs` + `SessionSecretTests.cs` + csproj + `ShimApp.cs` lifecycle; 1.2a-ii = `HttpRouting.cs` + `HttpServer.cs` + `HttpRoutingTests.cs`. Prerequisite for WP-1.2b (pipe), which reuses `SessionSecret`, `HttpRouting.MinimalPingBody`, `SessionSecret.WithoutToken`.

> **Amendment A1 (orchestrator, 2026-11-09, from fact sheet `.claude\worklog\research\RS-11-wp12-gaps.md`) - overrides the text below wherever they differ.**
> - Gaps G1, G2 and G3 are CLOSED by RS-11; read it before writing code. The 7-file table is accepted as one WP (orchestrator ruling; the 7th file is the csproj link).
> - CA1416: every RS-03b call compiles on plain `net8.0` with no package but emits CA1416 warnings there (RS-11 Q1). In `RvtDevHarness.Tests.Unit.csproj` (already in this WP's table) add `<NoWarn>$(NoWarn);CA1416</NoWarn>` to the main `PropertyGroup` with a one-line comment (Windows-only shim sources are link-compiled; the suite runs on Windows only). Do not add platform attributes to shim sources. The unit build must add 0 warnings.
> - `HttpListenerRequest` facts (RS-11 Q2, same on net48 and net8): an absent header gives `GetValues(name) == null`; a header sent twice arrives as ONE joined value (`"abc, def"`), so `Count == 1` is not a duplicate detector - keep the rule as written (the joined value fails the constant-time compare, so two headers, even two correct ones, are still 401) and keep the pure-`Evaluate` tests for a two-element list, but the adapter must pass `GetValues` through unmodified (no splitting on commas) and the spec's claim "duplicate detected by count" is replaced by "duplicate rejected because the joined value does not match". The listener TRIMS leading/trailing spaces and tabs of a header value before the shim sees it, so `" tok"`/`"tok "` on the wire authenticate; the no-trim rule applies to what `Evaluate` receives and its tests stay as written - state this in the threat-model text instead of "whitespace-padded -> 401" for the wire.
> - Absent `Host`, duplicate `Host` and duplicate `Content-Type` are answered by http.sys itself with an HTML 400 and never reach the shim (RS-11 Q2h/i). `Evaluate` keeps its rules for them (defence in depth, unit-tested on the pure function), but no test or H1 step may expect the shim's JSON body for those three wire cases. Empty `Host`, `Host: evil.example`, wrong port and `localhost:<port>` ARE delivered and are the shim's to judge.
> - An empty `Origin:` arrives as `[""]` (count 1) - the "any Origin header -> 403" rule must treat that as present (RS-11 Q2e).
> - Answering 401 without reading the body is safe: the client sees the 401 then EOF, chunked or not (RS-11 Q2j).
> - `File.Delete` on the still-open `FileShare.None` token file throws `IOException` (RS-11 Q3): the shutdown path must dispose the handle (if one is held) before deleting, and the stale-file delete failure path stays "return null, never reuse".

## 1. Objective

Generate a per-session 32-byte secret at shim startup, publish it only in a current-user-ACL'd file `sessions\<pid>.token`, and make the shim HTTP listener refuse every request that lacks it (and every bad Host, any Origin, non-JSON POST), with a minimal unauthenticated `/ping`.

## 2. Plan items covered

Phase 1 item 2 (`SessionSecret`), item 3 (`HttpRouting`/`HttpServer`), the HTTP half of item 13 (tests); Threat-model row 1; "Open risks" S10 (bearer, not HMAC). Strategy §4 row 1.2, group D (beside WP-1.4a).

## 3. Analog

`src\RvtDevHarness.Shim\HttpPortProbe.cs` (+ `HttpPortProbeTests.cs`): Revit-free static class, `Action<string, Exception?> log` seam instead of `ShimLog`, never throws, link-compiled into the unit project, tested with real listeners. Rule wording for Host/Origin/415 is reused from `.claude\worklog\wp\WP-0.1.md` Rules 2-4, hardened by its audit (`audits\WP-0.1.md` F1: a path variant `/mcp/` bypassed the gate; N1 leading-zero port accepted; N2 empty `Origin` accepted).

## 4. Files

| Path | New/modify | What changes |
|---|---|---|
| `src\RvtDevHarness.Shim\SessionSecret.cs` | new | token generate/encode, ACL'd file publish/delete, constant-time compare, `WithoutToken` log/forward scrub |
| `src\RvtDevHarness.Shim\HttpRouting.cs` | modify | pure `Evaluate(...)` gate (Host, Origin, token, route, Content-Type), `MinimalPingBody()`, `HttpDecision`/`HttpAction` |
| `src\RvtDevHarness.Shim\HttpServer.cs` | modify | required `SessionSecret` ctor arg; call `Evaluate` before reading any body; scrub token from logs and forwarded body; fix the "no authentication" doc |
| `src\RvtDevHarness.Shim\ShimApp.cs` | modify | `_secret` field; `Publish` before the HTTP listener; HTTP not started when null; delete at shutdown |
| `tests\RvtDevHarness.Tests.Unit\RvtDevHarness.Tests.Unit.csproj` | modify | link-compile `SessionSecret.cs` and `HttpServer.cs` (lines in section 5.5) |
| `tests\RvtDevHarness.Tests.Unit\SessionSecretTests.cs` | new | compare, encoding, ACL readback in a temp dir, stale-file, scrub |
| `tests\RvtDevHarness.Tests.Unit\HttpRoutingTests.cs` | modify | add fixture `HttpGateTests` (pure) and `HttpServerAuthTests` (real loopback server); existing tests untouched |

`RvtDevHarness.Shim.csproj` is NOT touched (WP-1.4a owns it): it is `Sdk="Microsoft.NET.Sdk"` (`Shim.csproj:1`) with no `<Compile>` item and no `EnableDefaultCompileItems` (grep count 0), so the new `.cs` is globbed in. Construction sites of changed ctors: `new HttpServer(` only `ShimApp.cs:175` (src); none in tests (grep over `src`, `tests`, `samples`, `templates`). No test today drives the real HttpServer/PipeServer (`FakeShimServer.cs:65` is its own pipe), so no existing unit test fails. One LIVE-only test breaks: `tests\RvtDevHarness.Tests.Revit\DogfoodTests.cs:138-181` (`ShimCoexistence_HttpPingReachable`, unauthenticated `GET /ping`, then `PipeResponse.Parse(body) as PingResultResponse`) - it will fail at H1 until it reads the token file; outside this table, assigned to WP-1.3 (orchestrator: add it to 1.3's table).

## 5. Prescribed changes

Literal invariants shared with WP-1.2b: header `X-RvtHarness-Token`; file `<SessionStamp.SessionDir>\<pid>.token`; token = 32 bytes from `RandomNumberGenerator`, encoded as 64 lower-case hex chars `[0-9a-f]`, the same text in file, header and pipe envelope key `token` (`Messages.cs:112`); file content exactly those 64 ASCII bytes (no newline, no BOM); error code `unauthorized` (`Messages.cs:92`); exit code 10 (`ExitCodes.cs:37`); unauthenticated ping body `{"ok":true,"v":2}` (keys exactly `ok`,`v`; `v` = `ProtocolConstants.Version`, `Messages.cs:9`).

### 5.1 `SessionSecret.cs` (new; `namespace RvtDevHarness.Shim`; usings: System, System.IO, System.Security.AccessControl, System.Security.Cryptography, System.Security.Principal, System.Text, System.Collections.Generic, RvtDevHarness.Protocol; no ShimLog, no Revit)

```
public sealed class SessionSecret {
  public const string HeaderName = "X-RvtHarness-Token";
  public const int ByteLength = 32;  public const int HexLength = 64;
  private readonly string _hex;
  private SessionSecret(string hex)
  public static SessionSecret Generate()
  internal static SessionSecret FromHex(string hex)      // test vectors; throws ArgumentException unless exactly 64 chars of [0-9a-f]
  internal string Reveal()                               // ONLY caller in src: Publish
  public bool Matches(string? candidate)                 // => FixedTimeEquals(candidate, _hex)
  public static bool FixedTimeEquals(string? provided, string? expected)
  public static string PathFor(string sessionDir, int pid)   // Path.Combine(sessionDir, pid.ToString(CultureInfo.InvariantCulture) + ".token")
  public static SessionSecret? Publish(string sessionDir, int pid, Action<string, Exception?> log)
  public static void Delete(string sessionDir, int pid, Action<string, Exception?> log)
  public static string? WithoutToken(string? json)
  // no ToString override, no public/other member returns the hex
}
```
Rules:
1. `Generate`: `byte[] buf = new byte[32]; using (RandomNumberGenerator rng = RandomNumberGenerator.Create()) rng.GetBytes(buf);` (RS-03b table row 1, compile-verified 0 warnings on both TFMs). Hex: `BitConverter.ToString(buf).Replace("-", string.Empty).ToLowerInvariant()` (same idiom as `ShimApp.cs:840`).
2. `FixedTimeEquals` (the ONE comparer, both TFMs; `CryptographicOperations` is net8-only, RS-03 s2):
   ```
   if (provided == null || expected == null || expected.Length == 0) return false;   // absent is not secret
   int diff = provided.Length ^ expected.Length;
   for (int i = 0; i < expected.Length; i++)          // iteration count depends only on the SECRET's (public, fixed) length
       diff |= (i < provided.Length ? provided[i] : 0) ^ expected[i];
   return diff == 0;
   ```
   No early exit anywhere; a length mismatch makes `diff` non-zero but the loop still runs `expected.Length` times; no `string.Equals`/`SequenceEqual` on the secret.
3. `Publish(sessionDir, pid, log)`: `sessionDir` is REQUIRED - null/empty/whitespace throws `ArgumentException` (programmer error; never defaults to `%LOCALAPPDATA%`; only `ShimApp` passes `SessionStamp.SessionDir`, `SessionStamp.cs:32`). Everything else never throws; any failure returns null after best-effort `File.Delete(path)` of a partial file and one `log("SESSION SECRET: ... (fail closed)", ex)` that NEVER contains the token, a prefix, or a hash. Steps:
   a. `Directory.CreateDirectory(sessionDir)` (the stamp's own `Save` runs later, `ShimApp.cs:201`; the token needs the dir first).
   b. Stale file: `File.Delete(path)` (no exception when absent, RS-03 s6; existing use `SessionStamp.cs:101`). If it throws (sharing violation / access) -> log, return null; the stale file is never read, reused or overwritten in place.
   c. `SecurityIdentifier sid = WindowsIdentity.GetCurrent().User ?? throw ...;` (RS-03b row 6, `User` is the ACE trustee). `FileSecurity fs = new FileSecurity(); fs.SetOwner(sid); fs.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, AccessControlType.Allow)); fs.SetAccessRuleProtection(true, false);` (RS-03b row 2a) - protected DACL, no inherited ACE, exactly one ACE.
   d. Create in ONE call so the file never exists with an inherited ACL (RS-03b row 2b): 
      `#if NETFRAMEWORK` `using (FileStream f = new FileStream(path, FileMode.CreateNew, FileSystemRights.FullControl, FileShare.None, 4096, FileOptions.None, fs))` `#else` `using (FileStream f = new FileInfo(path).Create(FileMode.CreateNew, FileSystemRights.FullControl, FileShare.None, 4096, FileOptions.None, fs))` `#endif`.
      Write `new UTF8Encoding(false).GetBytes(hex)` (64 bytes), `Flush()`. `CreateNew` also fails if a racing process created the name between b and d -> return null.
   e. Success: `log("SESSION SECRET: token file written to <path>", null)` (path only) and return the instance.
4. `Delete`: `File.Delete(PathFor(...))` in try/catch -> `log` on failure; no throw; no-op when absent.
5. `WithoutToken(json)`: null -> null. `JsonCodec.Parse(json) as Dictionary<string, object?>` inside try/catch(Exception) -> null when unparseable or not an object. If the object has no `"token"` key return `json` UNCHANGED (verbatim path preserved); else `Remove("token")` and return `JsonCodec.Serialize(dict)` (`JsonCodec.Parse/Serialize` public, `JsonCodec.cs:28,43`).

### 5.2 `HttpRouting.cs` (existing members unchanged; add `using System.Collections.Generic;`)

```
public enum HttpAction { Reject, PingMinimal, PingFull, Dispatch }
public sealed class HttpDecision { public HttpAction Action; public int Status; public string Code; public string Message; public string? Op; }  // Status 200 and Code "" for non-Reject
public const string UnknownRouteMessage = "unknown route; use GET /ping or POST /run|/query|/eval|/core/reload|/preview|/preview/clear";  // verbatim from HttpServer.cs:243
public static string MinimalPingBody()   // JsonCodec.Serialize(new Dictionary<string, object?>{ ["ok"]=true, ["v"]=(long)ProtocolConstants.Version })
public static HttpDecision Evaluate(string method, string absolutePath, int boundPort,
    IReadOnlyList<string> hostValues, IReadOnlyList<string> originValues, IReadOnlyList<string> tokenValues,
    string? contentType, SessionSecret secret)     // secret null -> ArgumentNullException
```
`Evaluate` is pure; it is called BEFORE any request body is read. Check order (first failing check wins; status shown):
1. **Host -> 400** `ErrorCodes.Denied`, message `"bad Host header"`: `boundPort <= 0`, or `hostValues` null/`Count != 1`, or the single value is not `string.Equals(v, "127.0.0.1:"+p, OrdinalIgnoreCase)` or `"localhost:"+p` where `p = boundPort.ToString(CultureInfo.InvariantCulture)`. Exact string compare, so `127.0.0.1`, `127.0.0.1:051100`, `127.0.0.1:51100 `, `[::1]:51100`, `localhost.:51100`, two Host headers, empty -> all 400 (closes WP-0.1 audit N1).
2. **Origin -> 403** `Denied`, `"cross-origin requests are refused"`: `originValues.Count >= 1` - ANY Origin header, including an empty value and `null` (closes N2). Applies to `/ping` too.
3. **Token**: `authed = tokenValues != null && tokenValues.Count == 1 && secret.Matches(tokenValues[0])`. No trimming, case-sensitive: `" tok"`, `"tok "`, upper-case hex, two headers (even two correct ones), comma-joined values -> not authed.
   - `IsPing(method, path)` (existing, `GET` ordinal, `/ping` or `/ping/`): authed -> `PingFull`; otherwise (absent, wrong, malformed, duplicate) -> `PingMinimal` (200, never 401: ping is the liveness probe).
   - Any other request, authed or not unknown-path or wrong-method alike: not authed -> **401** `ErrorCodes.Unauthorized`, `"missing or invalid " + SessionSecret.HeaderName`. This precedes route resolution so an unauthenticated caller learns nothing about which routes exist.
4. **Route -> 404** `ErrorCodes.Exception`, `UnknownRouteMessage`: `op = method == "POST" (ordinal) ? OpForPost(path) : null`; null -> 404 (`GET /run`, `HEAD /ping`, `/run/extra`, `/RUN` with a valid token stay 404, as today `HttpServer.cs:233-246`; no 405).
5. **Content-Type -> 415** `Exception`, `"Content-Type must be application/json"`: media type = text before the first `;`, `Trim()`med, must `OrdinalIgnoreCase`-equal `application/json`; null/empty/`;application/json`/`application/jsonx`/`application/x+json`/`text/plain` -> 415. `application/json; charset=utf-8` and `application/json ;charset=x` pass (the CLI sends the former, `HttpTransport.cs:84`).
6. Otherwise `Dispatch` with `Op = op`.
Later, unchanged, inside `HttpServer` after `Dispatch`: 413 on `ContentLength64 > MaxBodyBytes` (`HttpServer.cs:248`), body read capped at `MaxBodyBytes` (`:358`), 400 malformed (`:278`), 400 shape (`:289`), 400 version (`:304`). Full order: loopback-peer 403 (`:214`) -> Host 400 -> Origin 403 -> token 401 -> route 404 -> Content-Type 415 -> 413 -> read body -> parse 400 -> shape 400 -> version 400 -> dispatch.

### 5.3 `HttpServer.cs`
1. Ctor becomes `public HttpServer(SessionSecret secret, Func<PingResultResponse> pingFactory, Func<string, string, Action?, PipeResponse> routeRequest)`; `_secret = secret ?? throw new ArgumentNullException(nameof(secret))`. No optional/default/"disabled" mode exists.
2. In `Handle`, keep lines `:205-223` (method/path, non-loopback 403). Replace `:225-246` (ping branch + route/404) with:
   ```
   var h = request.Headers;  // UNVERIFIED (G2)
   var d = HttpRouting.Evaluate(method, path, BoundPort, Values(h, "Host"), Values(h, "Origin"), Values(h, SessionSecret.HeaderName), request.ContentType, _secret);
   switch (d.Action) {
     case Reject: ShimLog.Debug("HttpServer rejected " + method + " " + path + ": " + d.Status); Respond(ctx, d.Status, new ErrorResponse{Code=d.Code, Message=d.Message}.Encode()); return;
     case PingMinimal: Respond(ctx, 200, HttpRouting.MinimalPingBody()); return;
     case PingFull: var ping = _pingFactory(); Respond(ctx, 200, ping.Encode()); return;   // today's body, unchanged
     case Dispatch: op = d.Op; break;
   }
   ```
   `private static IReadOnlyList<string> Values(System.Collections.Specialized.NameValueCollection h, string name)` returns `h.GetValues(name) ?? new string[0]` (UNVERIFIED G2). Never log header values.
3. `:269` logs the body: log `SessionSecret.WithoutToken(body) ?? "<unparseable body, " + body.Length + " chars>"`. At `:318` forward `var forward = SessionSecret.WithoutToken(body)` (non-null: `Parse` at `:274` already succeeded; if null anyway -> 400 malformed) to `_routeRequest(op, forward, null)`. The HTTP token carrier is ONLY the header; a body `token` field is never accepted as auth and is stripped before the core sees it. The token never appears in any response (401 text is constant; `ex.Message` paths contain none).
4. Replace the class-summary bullet at `:23-27` ("There is no authentication, by design ...") with: every route except `GET /ping` requires `X-RvtHarness-Token` (constant-time compare against the session secret); the token is the only defence against OTHER local users/processes (loopback is reachable by all local users); Host/Origin/Content-Type are checked before the body is read. Keep the loopback and body-cap bullets.
5. Chunked: no special handling. `Transfer-Encoding: chunked` (`ContentLength64 == -1`) reaches `TryReadBody` only after `Dispatch`; an unauthenticated chunked request is answered 401 and its body is never read. Cap stays enforced per bytes read (`:358`).

### 5.4 `ShimApp.cs`
1. Field `private SessionSecret? _secret;` near `_stamp` (`:30`).
2. Between `_coreHost.AutoLoad(...)` (`:169`) and the HTTP `try` (`:173`), i.e. BEFORE either transport can accept: 
   `try { _secret = SessionSecret.Publish(SessionStamp.SessionDir, _pid, SafeLauncherLog); } catch (Exception ex) { _secret = null; ShimLog.Error("SECURITY: session secret could not be created.", ex); }` (`SafeLauncherLog` is `ShimApp.cs:679`; Info for null-ex, Error otherwise).
3. Fail closed: `_secret == null` -> log Error `"SECURITY: no session secret; HTTP transport NOT started (fail closed, no unauthenticated fallback)."`, do not construct `HttpServer`; `httpPort` stays 0 (`:184`) so the stamp advertises `httpPort: 0`. The stamp is still written (never contains the token, `SessionStamp.cs:42-52` has no such field - do not add one). Otherwise `new HttpServer(_secret, BuildPing, RouteRequest)` (`:175`). The pipe is untouched in this WP (WP-1.2b decides it).
4. `OnShutdown`: immediately before the `SessionStamp.Delete(_pid)` block (`:437`), own try/catch: `if (_secret != null) SessionSecret.Delete(SessionStamp.SessionDir, _pid, SafeLauncherLog); _secret = null;`. A crash leaves a stale ACL'd file; the next start with that pid deletes it (5.1 step b); a stale token is harmless (no process holds that secret).
5. Update the startup-order comment (`:85-93`) to name "session secret" before the HTTP listener.

### 5.5 `RvtDevHarness.Tests.Unit.csproj` (inside the existing last `<ItemGroup>`, after `HttpPortProbe` `:137-139`)
```
<Compile Include="..\..\src\RvtDevHarness.Shim\SessionSecret.cs"><Link>Linked\SessionSecret.cs</Link></Compile>
<Compile Include="..\..\src\RvtDevHarness.Shim\HttpServer.cs"><Link>Linked\HttpServer.cs</Link></Compile>
```
Also fix the stale comment at `:132` ("HttpServer.cs itself is NOT linked ... depends on RequestDispatcher"): `HttpServer.cs` takes injected factories and uses only `ShimLog`, `HttpPortProbe`, `HttpRouting`, Protocol (read in full). Test TFM is plain `net8.0`, so the `#else` branches compile.

## 6. Tests (NUnit; temp dirs only: `Path.Combine(Path.GetTempPath(), "rvt-ss-" + Guid.NewGuid().ToString("N"))`, deleted in TearDown; NEVER `%LOCALAPPDATA%`)

`SessionSecretTests.cs`:
1. `Generate_Is64LowerHex_AndTwoSecretsDiffer`; `FromHex_RejectsWrongLengthUpperCaseAndNonHex` (ArgumentException).
2. `FixedTimeEquals_*` as `[TestCase]` rows: equal -> true; differs in first char / last char / middle -> false; shorter, longer, prefix-of-secret, empty -> false; null provided, null expected, both null -> false; `" "+tok`, `tok+" "`, upper-cased -> false. `Matches` delegates. Red: type does not exist.
3. `Publish_WritesExactly64Bytes_NoNewline_EqualToReveal`; `Publish_FileName_IsPidDotToken_AndNoJsonFileCreated` (`Directory.GetFiles(dir,"*.json")` empty, so `SessionStamp.ListAll`/`SessionStampFiles.ListPids` never see it, `SessionStamp.cs:82`, `SessionLocator.cs:161`).
4. `Publish_FileAcl_OneAceForCurrentUser_Protected`: `FileSecurity fs = new FileInfo(path).GetAccessControl();` (RS-03b row 3) -> `fs.AreAccessRulesProtected == true`; `rules = fs.GetAccessRules(true, true, typeof(SecurityIdentifier))` has `Count == 1`, `IdentityReference == WindowsIdentity.GetCurrent().User`, `AccessControlType.Allow`, `!IsInherited`, `(FileSystemRights & FullControl) == FullControl`. Red: a plain `File.WriteAllText` would inherit >1 ACE and be unprotected.
5. `Publish_ReplacesStaleFile`: pre-create `<pid>.token` containing `stale`; Publish -> 64 hex, protected ACL. `Publish_StaleFileHeldOpen_ReturnsNull_AndLeavesIt`: hold it with `new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None)` -> returns null, log captured, content still `stale`.
6. `Publish_UnusableDirectory_ReturnsNullNotThrow` (sessionDir = path of an existing FILE); `Publish_NullOrEmptyDir_ThrowsArgumentException`.
7. `Publish_NeverLogsTheTokenOrAPrefix`: across success and failure runs no captured log line contains `Reveal()` or `Reveal().Substring(0,8)`.
8. `Delete_RemovesFile`; `Delete_MissingFile_DoesNotThrow`.
9. `WithoutToken`: removes `token` from `{"v":2,"op":"run","token":"<hex>","id":"a"}` (result parses, still has op/id, no hex); no-token JSON returned `ReferenceEquals`/string-equal unchanged; garbage and `[]` -> null; null -> null.

`HttpRoutingTests.cs` fixture `HttpGateTests` (pure `Evaluate`; helper `E(method,path, host="127.0.0.1:51100", origin=none, token=valid, ct="application/json")`, secret from `SessionSecret.FromHex(new string('a',64))`): one row per variant in the 5.2 rules and section 8 table: valid POST for each of the six routes and each with trailing slash -> Dispatch + correct op; Host rows (400); Origin rows incl. empty and two values (403); token rows (401) for POST `/run`, unknown path, `GET /run`, `HEAD /ping`, `/Ping`, `/ping/x`; same rows WITH a valid token -> 404 (and `GET /ping` / `/ping/` -> PingFull); ping with absent/wrong/duplicate/whitespace token -> PingMinimal; Content-Type rows (415/pass); ORDER rows: everything wrong at once -> 400, fix Host -> 403, fix Origin -> 401, add token -> 404, known path -> 415, fix CT -> Dispatch. `MinimalPingBody_HasExactlyOkAndV`: `JsonCodec.Parse` keys == {`ok`,`v`}, `ok == true`, `v == ProtocolConstants.Version`. Red: `Evaluate` missing (compile error); existing `IsPing`/`OpForPost` tests stay green unmodified.

`HttpRoutingTests.cs` fixture `HttpServerAuthTests` (real `HttpServer` over loopback; stub `routeRequest` counts calls; `HttpClient`; raw `TcpClient` for duplicate-header and chunked cases; SetUp `Start()`, TearDown `Stop()`; `BoundPort` from the server):
- no token `POST /run` -> 401, body parses to `ErrorResponse{Code="unauthorized"}`, stub calls == 0; wrong token -> 401; valid token + `application/json; charset=utf-8` -> 200 and stub got op `run` with a body that does NOT contain the token even if the posted body carried a `"token"` field.
- `GET /ping` no token -> 200 body keys exactly `ok`,`v`; with token -> contains `pid` and `shimHash` keys.
- `Origin: http://127.0.0.1:<port>` -> 403; `Host: 127.0.0.1:1` -> 400; valid token + `text/plain` -> 415; stub calls 0 in all three.
- raw socket: two `X-RvtHarness-Token` lines (both valid) -> 401; `Transfer-Encoding: chunked` POST without token -> 401 and stub calls 0.
- no response body in any case contains the token (`Does.Not.Contain(secret.Reveal())`).
- Construction: `new HttpServer(null!, ...)` throws `ArgumentNullException`.

Expected new test cases N >= 60 (count NUnit cases, report `after - before` verbatim).

## 7. Verification (repo `C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness`; no `git stash/reset/checkout --/clean`; retry once on MSB3027/MSB3021)

1. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj -c "Debug R24" -p:SkipAddinDeploy=true` and `-c "Debug R25"` -> 0 errors (proves both `#if NETFRAMEWORK` arms compile).
2. `dotnet build ...\src\RvtDevHarness.Core\RvtDevHarness.Core.csproj -c "Debug R24"` and `-c "Debug R25"`; `dotnet build ...\src\RvtDevHarness.Mcp\RvtDevHarness.Mcp.csproj -c Debug`; `dotnet build ...\src\RvtDevHarness.Cli\RvtDevHarness.Cli.csproj` -> clean.
3. Before tests: `(Get-ChildItem "$env:LOCALAPPDATA\RvtDevHarness\sessions" -Force -ErrorAction SilentlyContinue | Measure-Object).Count` -> note N0. `pwsh -File C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\run-unit-tests.ps1` -> `Failed: 0`, total = (baseline, 1061 after WP-1.1, +13 if WP-1.4a already landed) + N. Re-run the count: must equal N0 (no `.token` created under the real directory).
4. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\tests\RvtDevHarness.Tests.Revit\RvtDevHarness.Tests.Revit.csproj -c "Debug R24"` -> builds (it links `ShimLog.cs`, not the changed files, `Tests.Revit.csproj:60`). Do not `dotnet test` it.
5. Red proof without git: invert assertion 4 (`AreAccessRulesProtected` to `Is.False`) and the 401 assertion in a scratch copy of the test file; both fail; discard the copy.
6. `Select-String -Path C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Shim\*.cs -Pattern 'Reveal\(' ` -> hits only in `SessionSecret.cs`. `Select-String ...\HttpServer.cs -Pattern 'no authentication'` -> nothing.

## 8. Boundaries and threat model

Do not touch: anything outside section 4, notably `PipeServer.cs` (1.2b), CLI/Mcp sources (WP-1.3), `McpServerLauncher.cs`, `SessionStamp.cs`, `Messages.cs`/`ExitCodes.cs` (WP-1.1, uncommitted in the tree, read-only). Siblings now running: WP-1.4a owns `TransactionGate.cs`, `SaveSyncGuard.cs`, `RailSnapshot.cs`, `RvtDevHarness.Shim.csproj`, `RailSnapshotTests.cs`, `TransactionGateTests.cs`; WP-1.4b owns `ImplLoader.cs`, `LoaderNet48.cs`, `LoaderAlc.cs`, `CoreHost.cs`, `LoaderNet48Tests.cs`, `LoaderAlcTests.cs`. An unexpected diff there is theirs. WP-1.2b runs AFTER this WP (same `ShimApp.cs` and unit csproj).

Rails (CLAUDE.md, verbatim, do not weaken): "Loopback only: the shim's HTTP listener binds `http://127.0.0.1:<port>/` and nothing else." (`HttpRouting.PrefixFor` untouched; Host check is additional). "Trust boundary (design §19.4): ... no protocol path opens the gate or lifts the guard". Shim "must stay **zero-dependency** (Revit API + `RvtDevHarness.Protocol` only)... Never add a PackageReference to it" (`System.Security.AccessControl` etc. are framework, RS-03 shared-framework listing). "No dialogs (`TaskDialog`/`MessageBox`) anywhere in shim code". No protocol path reads, rotates or discloses the token; no ribbon/UI for it; no new member opens the gate or lifts the guard.

Decisions (S10, `research\S10-prefix-interception-result.md`): bearer + loopback + Host check, no HMAC. A second same-user non-admin process could not register any overlapping prefix while the shim holds `http://127.0.0.1:<port>/` (error 5 / 183). Residual: a process that registers `http://127.0.0.1:<port>/run/` BEFORE the shim starts makes the shim's registration of that port fail (error 5) - denial of service, not interception. Existing handling: `HttpPortProbe.TryBind` catches the failure, logs Debug, tries the next of 50 ports (`HttpPortProbe.cs:41-69`); only if all 50 fail does `HttpServer` log Error and run pipe-only with `BoundPort 0` (`HttpServer.cs:75-83`); the stamp publishes the port actually bound (`ShimApp.cs:184,194`), never a squatted one. Unchanged here.

Threat model (entry -> variant -> rule):
- `GET /ping`, `/ping/` -> no/wrong/dup/whitespace token: minimal `{ok,v}` (5.2.3); valid: today's body. With `Origin` or bad Host: 403/400 first (5.2.1-2). `/Ping`, `/ping/x`, `HEAD|POST|PUT|DELETE|OPTIONS /ping`: not ping -> 401 w/o token, 404 with.
- `POST /run,/query,/eval,/core/reload,/preview,/preview/clear` (+ one trailing slash): token (401) -> CT (415) -> caps. Case variants (`/RUN`), `//run`, `/run//`, `/run/x`, `/runs`, `/api/run`, query strings (`AbsolutePath` excludes them, existing `OpForPost` allow-list): 401 w/o token, 404 with. Percent-encoded forms: whatever `AbsolutePath` yields must equal an allow-list string exactly or 404.
- Every other method (GET/HEAD/PUT/DELETE/PATCH/OPTIONS/TRACE) on every path: 401 w/o token, 404 with; OPTIONS preflight from a browser carries Origin -> 403; no CORS header is ever sent.
- Header variants: duplicate/whitespace/upper-case/comma-joined token -> 401; token only honoured in the header, never the body, never the query. Duplicate/absent/empty Host, wrong port, leading-zero port, IPv6, trailing dot -> 400. DNS-rebinding page (`Host: evil:<port>`) -> 400 and its fetch carries Origin -> 403. Missing/other Content-Type -> 415. `Transfer-Encoding: chunked`/oversize: only after auth; 413 unchanged.
- Callers: CLI `HttpTransport.Ping` (`StatusCommand.cs:95`, `ReloadCoreCommand.cs:244`) and `Execute` (`SnippetPlumbing.cs:232`, `PreviewCommand.cs:130`), and MCP tools (in-process over the same CLI commands): send no token -> `unauthorized` until WP-1.3 (named in the brief; not changed here). `status` in the interim gets the minimal ping body and `PipeResponse.Parse` throws `"Response missing 'type'."` (`Messages.cs:322`), reported as "Malformed /ping response" (`HttpTransport.cs:58`) - WP-1.3 must parse the minimal body and send the header. Discovery does NOT need a ping: `RevitDiscovery.cs:78` uses `PipeNaming.PipeExists` (file existence) and the stamp file (`:80`); staleness uses stamp hash (`:162-179`), so version/hash discovery keeps working with no token. WP-1.3 reads `<pid>.token` beside `<pid>.json`. `McpServerLauncher` `/healthz` (`McpServerLauncher.cs:618-639`) targets the MCP child, not the shim. Tests.Revit `DogfoodTests.cs:138` breaks live (see section 4).
- Token confidentiality: file DACL one ACE (current user SID), created protected in one call; never in stamp, argv, log (all shim log lines about it exclude it), response, or the body forwarded to the core. Other local users: can reach the loopback port but cannot read the file or guess 256 bits; compare is constant time. Same-user processes can read the file: inside the stated trust boundary, as before. Hot-loaded in-process code can reach it by reflection: same trust boundary, unchanged.
- Fail closed: secret/ACL/write failure -> no HTTP listener, `httpPort: 0`, Error logged, no fallback to unauthenticated.

## 9. Done
- Files changed = exactly the section 4 table (`git diff --stat -- <those 7 paths>`; `Shim.csproj` has no diff from this WP).
- Verification 1-4 green; `Failed: 0`; count rises by N (N >= 60) with the real sessions directory unchanged (step 3).
- `HttpRouting.Evaluate` implements the section 5.2 order; every row in sections 6 and 8 has a test; `/ping` unauthenticated body keys == {ok, v}.
- `SessionSecret.Publish` is the only creator of the file; ACL readback test passes (one ACE, protected); stale-file and delete-failure paths tested; compare cases tested incl. null/empty/length.
- `ShimApp` publishes before `HttpServer` start, skips `HttpServer` when null, deletes at shutdown (auditor inspects `ShimApp.cs`; not unit-testable).
- Deferred to H1 (live, human): `curl.exe -i http://127.0.0.1:<port>/run` -> 401; with `-H "Origin: http://x"` -> 403; `-H "Host: evil:<port>"` -> 400; token header + `Content-Type: text/plain` -> 415; unauthenticated `/ping` body has only `ok`,`v`; `icacls "$env:LOCALAPPDATA\RvtDevHarness\sessions\<pid>.token"` shows one ACE and `/inheritance` absent; file removed after Revit exit.

## 10. Research gaps
- G1 UNVERIFIED (blocks): RS-03b compile-verified the ACL/identity calls on `net48` and `net8.0-windows` only; the unit project is plain `net8.0` (`Tests.Unit.csproj:4`). Close: rebuild RS-03b's `Rs03bProbe` with `net8.0` added to `TargetFrameworks` and confirm `FileSecurity`, `FileInfo.Create(... FileSecurity)`, `FileInfo.GetAccessControl()`, `WindowsIdentity.GetCurrent().User`, `GetAccessRules` compile with 0 errors. If not, the temp-dir ACL tests need `net8.0-windows` (csproj change = orchestrator decision).
- G2 UNVERIFIED (blocks the HttpServer adapter only; `Evaluate` is pure): `HttpListenerRequest.Headers` (`NameValueCollection`), `GetValues(name)` (null when absent? `[""]` for `Origin:` with empty value? one element per duplicate header or comma-joined? name case-insensitive?), `HttpListenerRequest.ContentType`, and whether http.sys rejects duplicate/absent `Host` or malformed requests before the listener sees them, on net48 and net8. Not used elsewhere in the repo. Close with an S10-style probe (raw `TcpClient` against an `HttpListener` on a free port, both runtimes) over: no/empty/dup `Host`, `Origin:` empty and dup, dup `X-RvtHarness-Token`, token with leading/trailing spaces, `Content-Type` dup. Spec behaviour above is pinned regardless; the probe only confirms the adapter reads those cases as lists/strings as assumed.
- G3 non-blocking observation: sharing-violation behaviour of `File.Delete` on a same-process handle opened `FileShare.None` (RS-03 s6 "not checked"); expected `IOException`. If the stale-held-open test does not behave so, engineer reports verbatim; do not weaken the production rule (delete failure -> null).
