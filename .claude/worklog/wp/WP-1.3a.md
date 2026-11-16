# WP-1.3a - CLI client lockstep: session token on both transports, exit 10/11, minimal-ping handling [sec]

SPLIT NOTICE: the sweep of WP-1.3 gives 15 files (CLI x3, Mcp x4 + `Program.cs`, 2 test files, `DogfoodTests.cs`, 3 docs) - over the 6-file cap. 1.3a (this file) = CLI transport/token/exit codes, 6 files. 1.3b (`WP-1.3b.md`) = MCP surface, `Program.cs` usage text, Tests.Revit dogfood, docs. 1.3b is independent of 1.3a at the file level (disjoint) and may run in parallel. NOT covered by either (strategy row 1.3 also lists them; orchestrator must schedule a WP-1.3c): `McpServerLauncher.cs` env var, `ServeHost.cs` Bearer, `SessionLocator`/`McpClientUpstream.cs` token read (plan Phase 1 item 5). The stdio bridge talks to the MCP HTTP server, never the shim, so it needs the token only for that Bearer (1.3c), not for 1.3a/b. 1.3c must run AFTER 1.3b (1.3b edits one line range of `ServeHost.cs`).

## 1. Objective

Make the `rvtharness` CLI read the per-session token from its owner-only file (or `RVTHARNESS_TOKEN`) and send it on every pipe and HTTP request, verify the pipe server is the same user, map `unauthorized`/`py-host-unavailable` to exit 10/11 with an actionable message, and handle the shim's minimal `{"ok":true,"v":2}` ping without a "Malformed" error.

## 2. Plan items covered

Phase 1 item 10 "Lockstep": "The CLI's `HttpTransport` and pipe client send the token and `runId`, and map `Unauthorized` to the new exit code. The error message tells the user to update." (`we-need-to-harden-adaptive-mist.md:225-226`); WP-1.1 audit "WP-1.3 (CLI mapping)" (`audits\WP-1.1.md:132-136`); WP-1.2b residual (different-user pipe squatter). `runId` is deliberately NOT sent: the plan puts minting in Phase 3 ("The CLI mints run ids as `yyyyMMddTHHmmssfff-<8hex>`, or accepts `--run-id`", `...adaptive-mist.md:298-299`, new `Cli\Runs\RunId.cs`); there is no generator today, `PipeRequest.RunId` is optional and omitted when null, so nothing breaks. Item 10's "and runId" is satisfied in Phase 3.

## 3. Analog

`src\RvtDevHarness.Cli\PipeClient.cs` + `HttpTransport.cs` themselves (static helper + `internal` hooks tested through `InternalsVisibleTo("RvtDevHarness.Tests.Unit")`, `Cli\AssemblyInfo.cs:3`); the test-override pattern is `LastRun.BaseDirOverride` (`LastRun.cs:21`) / `SessionStamp.BaseDirOverride` (`SessionStamp.cs:30`). New file `SessionToken.cs` follows `SessionStamp.cs`'s shape (static, file in `SessionStamp.SessionDir`).

## 4. Files

| Path | New/modify | What changes |
|---|---|---|
| `src\RvtDevHarness.Cli\SessionToken.cs` | new | `TokenLookup`, `SessionToken`: strict token-file read, env fallback, pipe-name/port to pid resolution, constants mirroring the shim, user-facing message builders |
| `src\RvtDevHarness.Cli\PipeClient.cs` | modify | attach token to the envelope, `CurrentUserOnly` client, map 10/11, annotate `unauthorized`/`version` errors |
| `src\RvtDevHarness.Cli\HttpTransport.cs` | modify | `X-RvtHarness-Token` header on ping and execute, token stripped from the POST body, minimal-ping detection, annotate errors |
| `tests\RvtDevHarness.Tests.Unit\SessionTokenTests.cs` | new | lookup matrix, malformed files, env precedence, pid/port resolution, pin-equality with the shim constants, no-leak |
| `tests\RvtDevHarness.Tests.Unit\PipeClientTests.cs` | modify | fixture isolation SetUp/TearDown; token-on-the-wire, mapping rows, 401-equivalent end to end |
| `tests\RvtDevHarness.Tests.Unit\HttpTransportTests.cs` | modify | fixture isolation; header capture in `Serve`; token/401/minimal-ping tests |

Unit csproj is NOT touched: it already link-compiles `SessionSecret.cs` (`Tests.Unit.csproj:143-145`, WP-1.2a), which the pin tests use (`SessionSecret.HeaderName`, `SessionSecret.PathFor`, spec 1.2a 5.1; code `SessionSecret.cs:35,115`). If `SessionSecret.cs` is not linked when you start, stop and report (1.2a not landed). Protocol is frozen, so the header name / file name / env var are defined in the CLI with a mirror comment.

Construction sites (no new constructor/default introduced): `new HttpTransport()` at `CliEnvironment.cs:175` and `HttpTransportTests.cs:148,166,175,195,216,230,243,254,263` stay valid (ctor unchanged); `IHttpTransport` is UNCHANGED, so `FakeHttpTransport` (`TestFakes.cs:75`) and every command test are untouched. `FakeShimServer.cs` is unchanged: it already stores the request line in `ReceivedRequestJson` (`:50,81`). Real-location rule: `SessionToken.Resolve` takes `sessionDir` as a REQUIRED parameter; only the thin `ForPipe`/`ForPort` wrappers use `SessionStamp.SessionDir` (the same directory `RevitDiscovery.cs:58,80` already reads). All three test fixtures set `SessionStamp.BaseDirOverride` to a temp dir (existing convention, e.g. `StatusCommandTests.cs:28-29`) and `SessionToken.EnvOverride`; tests never read or write `$env:LOCALAPPDATA\RvtDevHarness`.

## 5. Prescribed changes

### 5.1 `SessionToken.cs` (namespace `RvtDevHarness.Cli`; usings System, System.Collections.Generic, System.Globalization, System.IO, System.Linq, System.Text, System.Text.RegularExpressions, RvtDevHarness.Protocol)

```
internal sealed class TokenLookup {
  public string? Token;     // 64 lower-case hex, or null
  public string Source;     // "file" | "env" | "caller" | "none"
  public string? Problem;   // why a preferred source failed; NEVER contains token or file content
  public string Describe(); // "Token source: <file|env RVTHARNESS_TOKEN|caller|none - no token was sent>." + (Problem != null ? " " + Problem + "." : "")
}
internal static class SessionToken {
  internal const string HeaderName = "X-RvtHarness-Token";   // mirrors SessionSecret.HeaderName (Shim\SessionSecret.cs:35)
  internal const string EnvVarName = "RVTHARNESS_TOKEN";     // plan Phase 1 item 5; no shim constant yet
  internal const int HexLength = 64;
  internal static Func<string, string?>? EnvOverride { get; set; }   // test hook (BaseDirOverride pattern); null in production
  internal static string FileNameFor(int pid);                       // pid.ToString(InvariantCulture) + ".token"; mirrors SessionSecret.PathFor (Shim\SessionSecret.cs:115)
  internal static bool IsWellFormed(string? s);                      // exactly 64 chars, each in [0-9a-f]
  internal static TokenLookup Resolve(int? pid, string sessionDir, Func<string, string?> getEnv);
  internal static TokenLookup ForPipe(string pipeName);
  internal static TokenLookup ForPort(int port);
  internal static string UnauthorizedMessage(TokenLookup l);
  internal static string VersionHint { get; }
}
```
Rules:
1. `Resolve`: `sessionDir` null/empty/whitespace -> `ArgumentException` (programmer error). Order = file first, env second (DECISION: the file is per-pid and exact for the targeted Revit; the env var is one process-wide value and is wrong as soon as two Revit sessions run, so it is a FALLBACK, never an override; it is what the `serve` child will carry after plan item 5, and the only source when no pid is known, e.g. `--pipe <custom>`).
2. File step (only when `pid` has a value > 0): `path = Path.Combine(sessionDir, FileNameFor(pid))` (pid is an `int`, so no separator/`..` can enter). All failures are non-throwing and set `Problem` (text includes the path, never content):
   a. `new FileInfo(path)`; `!Exists` -> `"token file '<path>' not found"`.
   b. `(Attributes & FileAttributes.ReparsePoint) != 0` -> `"token file '<path>' is a link; refused"` (no symlink following).
   c. `Length != 64` -> `"token file '<path>' is malformed (expected exactly 64 lower-case hex characters, no newline or BOM)"`.
   d. Open `new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)`, read exactly 64 bytes, `Encoding.ASCII.GetString`; `!IsWellFormed` -> same malformed text; `IOException`/`UnauthorizedAccessException` -> `"token file '<path>' could not be read (<ex.GetType().Name>)"` (type name only, not `ex.Message`).
   Success -> `Source = "file"`, return (the env var is not consulted).
3. Env step: `v = getEnv(EnvVarName)`; null/empty -> skip; `IsWellFormed(v)` -> `Source = "env"`, `Token = v`, `Problem = null`; otherwise append `"RVTHARNESS_TOKEN is set but is not 64 lower-case hex characters (ignored)"` to `Problem`.
4. Neither -> `Source = "none"`, `Token = null`; `Problem` = the collected text, or `"no session pid is known and RVTHARNESS_TOKEN is not set"` when nothing was tried. A missing/unreadable/malformed token is NOT a CLI-side error: the request is sent WITHOUT a token so the shim answers `unauthorized` and the user gets the one actionable message (rule 8).
5. `ForPipe(pipeName)`: match `^rvtharness\.(?<p>[0-9]{1,9})\z` (ordinal, `\z` not `$`, so a trailing newline fails); parsed pid > 0 -> `Resolve(pid, SessionStamp.SessionDir, getEnv)`; no match (`--pipe` custom names, test pipes `rvtharness-test-<guid>`) -> `Resolve(null, ...)`. `getEnv = EnvOverride ?? Environment.GetEnvironmentVariable`.
6. `ForPort(port)`: `port <= 0` -> `Resolve(null,...)`. `matches = SessionStamp.ListAll().Where(s => s.HttpPort == port && s.Pid > 0).ToList()` inside `try { } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)` (-> none). Exactly one match -> `Resolve(match.Pid, SessionStamp.SessionDir, getEnv)`; zero or 2+ -> `Resolve(null, ...)` with `Problem` prefixed `"no unique session stamp advertises port <port>"` (never guess among several). This covers `--port <n>` runs where discovery failed (`SnippetPlumbing.cs:172-192`, `PreviewCommand.cs:93-107`).
7. `UnauthorizedMessage(l)` returns EXACTLY: `"The shim rejected the session token (unauthorized). " + l.Describe() + " Check that the CLI and the installed shim are the same build (update both in lockstep: run 'rvtharness install-shim' with Revit closed, then restart Revit), that you target the right Revit (--pid), and that sessions\\<pid>.token exists for it."` (C# string `"sessions\\<pid>.token"`). `VersionHint` = `" This CLI speaks protocol v" + ProtocolConstants.Version + "; the shim speaks a different version - update the CLI and the shim in lockstep ('rvtharness install-shim' with Revit closed, then restart Revit)."`
8. The token value appears in exactly two places in this assembly: `TokenLookup.Token` and the outgoing header/envelope. It is never in `Describe()`, any message, `Problem`, an exception message, stdout/stderr, or a result object (`PipeClientResult` has no token field; do not add one).

### 5.2 `PipeClient.cs` (hooks: `ExecuteRun` `:42`, connect `:44-53`, write `:57-61`, `case ErrorResponse` `:135-140`, `MapErrorExitCode` `:149-172`)
1. At the top of `ExecuteRun`: `var priorToken = request.Token; TokenLookup lookup; if (priorToken != null) lookup = new TokenLookup { Token = priorToken, Source = "caller" }; else { lookup = SessionToken.ForPipe(pipeName); }`. Encode inside `try { if (priorToken == null) request.Token = lookup.Token; bytes = ...GetBytes(request.Encode() + "\n"); } finally { request.Token = priorToken; }` - the caller's object is not left holding the token. `RunRequest.Encode()` omits `token` when null (`Messages.cs:128`), so a null lookup sends no field.
2. `:44` becomes `new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly)` - same 4-arg overload already used; fact sheet RS-11 Q4 (`RS-11-wp12-gaps.md:87`): on a client stream it "indicates that the pipe can only connect to a server created by the same user ... On Windows, it verifies both the user account and elevation level". This is the in-box defence against a different-user squatter before the token is written. UNVERIFIED (non-blocking): the exception type thrown on an identity mismatch; so the connect `catch` (`:50`) widens to `catch (Exception ex)` and keeps the message `$"Could not connect to pipe '{pipeName}': {ex.Message}"` + exit 3. If any existing `PipeClientTests` fail only because of `CurrentUserOnly` against `FakeShimServer` (default-ACL pipe, same user), STOP and report verbatim; do not silently drop the flag. `GetNamedPipeServerProcessId` (P/Invoke) is NOT used (UNVERIFIED, and a same-user squatter is inside the trust boundary).
3. `:135-140`: `case ErrorResponse error: Annotate(error, lookup); return new PipeClientResult { ExitCode = MapErrorExitCode(error.Code), Error = error };`
4. New `internal static ErrorResponse Annotate(ErrorResponse e, TokenLookup l)` (shared with `HttpTransport`): `Code == ErrorCodes.Unauthorized` -> `e.Message = SessionToken.UnauthorizedMessage(l)`; `Code == ErrorCodes.Version` -> `e.Message = e.Message + SessionToken.VersionHint`; returns `e`. Other codes untouched.
5. `MapErrorExitCode` (`:151-171`): add `case ErrorCodes.Unauthorized: return ExitCodes.Unauthorized;` (10) and `case ErrorCodes.PyHostUnavailable: return ExitCodes.PyHostUnavailable;` (11), above `default`. Everything else byte-identical. DECISION `denied` stays `BusyOrTimeout` (5) (`:154`): the shim also uses `denied` for "external event was denied/timed out" and "run unavailable (degraded startup)" (`RequestDispatcher.cs:80,172`, `ShimApp.cs:652`), where 5 is correct; the HTTP Host (400) / Origin (403) `denied` can only reach this CLI on a wrong `--port` (HttpClient sets the right Host and never sends Origin), and no spare exit code may be added (Protocol frozen). Rows pin it.
6. The summary comment of `MapErrorExitCode` gains one line naming 10/11.

### 5.3 `HttpTransport.cs` (hooks: `Ping` `:34-75`, `Execute` `:77-131`, `CreateClient` `:133`)
1. `Ping`: `var lookup = SessionToken.ForPort(port);` build `using var req = new HttpRequestMessage(HttpMethod.Get, BaseUrl(port) + "ping"); if (lookup.Token != null) req.Headers.Add(SessionToken.HeaderName, lookup.Token);` and `client.SendAsync(req)` replacing `client.GetAsync` (`:42`); `HttpRequestMessage`/`Headers.Add(name, value)`/`SendAsync` are used in the repo (`ServeHostIntegrationTests.cs:184,198,200`). A `catch` problem string (`Describe`, `:47`) never includes the header.
2. Before `PipeResponse.Parse(body)` (`:54`): `if (IsMinimalPing(body, out long v))` -> `problem = $"The shim on port {port} answered /ping with the minimal unauthenticated reply (protocol v{v}): it did not accept the session token. " + lookup.Describe() + (v != ProtocolConstants.Version ? $" The shim speaks protocol v{v}, this CLI v{ProtocolConstants.Version}." : "")`; return null. `IsMinimalPing`: `JsonCodec.Parse` (catch `FormatException` -> false) is a `Dictionary<string, object?>` with NO `type` key, `ok == true` and a numeric `v` (long or double). This replaces the `"Response missing 'type'."` -> "Malformed /ping response" path (`Messages.cs:322`, `HttpTransport.cs:58`) for exactly this shape; every other malformed body keeps the old text. Consequence for callers (unchanged code): `StatusCommand.cs:95-96,127,311` prints/serialises the string as `HTTP ping failed: ...` / `httpPingProblem`; `ReloadCoreCommand.cs:244` ignores it (`out _`). DECISION: `status` keeps "discovery alone decides the exit code" (`StatusCommand.cs:60-62,75`); an unauthenticated ping stays exit 0 with the line above. Reason: exit 10 from `status` would make "is a shim selectable" and "is this CLI authenticated" the same signal and break scripts that gate on `status` exit 0; the message and `httpPingProblem` carry the fact. (Orchestrator may override; it is a one-line change in `StatusCommand.cs`, outside this WP's table.)
3. `Execute`: `var lookup = request.Token != null ? new TokenLookup { Token = request.Token, Source = "caller" } : SessionToken.ForPort(port);` Build `HttpRequestMessage(HttpMethod.Post, BaseUrl(port) + path.TrimStart('/'))` with `Content = content` (same `StringContent`, same `application/json; charset=utf-8` as `:83-84`, which the shim's Content-Type rule accepts) and `Headers.Add(SessionToken.HeaderName, lookup.Token)` when non-null; send with `SendAsync`. Body: encode with `Token` temporarily null (`var prior = request.Token; request.Token = null; try { json = request.Encode(); } finally { request.Token = prior; }`): the HTTP carrier is the header only; the shim ignores/strips a body token anyway (1.2a 5.3.3), so none is sent.
4. `:120-125` `case ErrorResponse error`: `PipeClient.Annotate(error, lookup);` then the existing `PipeClient.MapErrorExitCode(error.Code)`. The 401 reply is JSON `ErrorResponse{code:"unauthorized"}` (1.2a 5.2.3), parsed regardless of status code (existing behaviour, `HttpTransportTests.cs:238-247`), so 401 -> exit 10 falls out of the shared mapping. A non-JSON reply (http.sys HTML 400) keeps `Malformed response ...` + exit 5 (`:101`).
5. `IHttpTransport` signatures, `CreateClient`, `Describe`, `Transport` unchanged.

## 6. Tests (temp dirs: `Path.Combine(Path.GetTempPath(), "rvt-st-" + Guid.NewGuid().ToString("N"))`, removed in TearDown; every fixture SetUp saves/sets `SessionStamp.BaseDirOverride` = temp and `SessionToken.EnvOverride = _ => null`; TearDown restores both)

`SessionTokenTests.cs` (hex fixture `new string('a', 64)`):
1. `IsWellFormed` `[TestCase]`: 64 lower hex -> true; 63/65 chars, upper-case, `g`, empty, null, `hex+"\n"`, `" "+hex`, BOM-prefixed -> false.
2. `Resolve_FileOk_ReturnsTokenFromFile`: file written with `new UTF8Encoding(false)` (no newline) -> `Source=="file"`, `Token==hex`. Red: type absent.
3. `Resolve_FileMissing_NoEnv_SendsNoToken`: `Token==null`, `Source=="none"`, `Problem` contains `"not found"` and the file path.
4. `Resolve_MalformedFile_*` rows: trailing `"\n"`, BOM, 63 chars, 65 chars, upper-case, non-hex of length 64 -> `Token==null`, `Problem` contains `"malformed"`, and `Problem` does NOT contain the file's content (write a recognisable 64-char body such as `"Z"*64` and assert `Does.Not.Contain("ZZZZ")`).
5. `Resolve_MalformedFile_EnvValid_UsesEnv` (`Source=="env"`); `Resolve_ValidFile_EnvDifferent_FileWins`; `Resolve_EnvMalformed_IsIgnored` (`Token==null`, `Problem` contains `"ignored"`); `Resolve_NullPid_EnvOnly`; `Resolve_NullOrEmptyDir_Throws` (`ArgumentException`).
6. `ForPipe`: `rvtharness.4242` with a valid `4242.token` in the temp dir -> file token; rows that must NOT touch the file (it exists and is valid, expect `Source=="none"`): `rvtharness.4242x`, `rvtharness.-4242`, `rvtharness.4242\n`, `..\rvtharness.4242`, `rvtharness.12345678901`, `rvtharness-test-<guid>`, `""`.
7. `ForPort`: one stamp (`new SessionStamp{Pid=4242,HttpPort=51111}.Save()` into the temp dir) + token file -> token; two stamps same port -> `Token==null`, `Problem` contains `"no unique session stamp"`; zero stamps + env valid -> `Source=="env"`.
8. Pins: `HeaderName_EqualsShimConstant` (`SessionToken.HeaderName == RvtDevHarness.Shim.SessionSecret.HeaderName`, and the literal `"X-RvtHarness-Token"`); `FileNameFor_EqualsShimPathForFileName` (`Path.GetFileName(SessionSecret.PathFor("d", 4242)) == SessionToken.FileNameFor(4242)`); `EnvVarName_IsRvtharnessToken`.
9. `UnauthorizedMessage_ContainsLockstepAdvice_AndNoToken`: for a lookup with `Token=hex`, the message contains `"lockstep"`, `"install-shim"`, `"--pid"` and `Does.Not.Contain(hex)`.
10. `Resolve_LinkedTokenFile_IsRefused`: create a symbolic link to a valid token file; `Token==null`, `Problem` contains `"link"`. UNVERIFIED API (`File.CreateSymbolicLink`): if it throws `UnauthorizedAccessException`/`IOException` (no privilege) call `Assert.Ignore`; engineer reports which.

`PipeClientTests.cs` (add `[SetUp]/[TearDown]` as above; existing tests untouched):
1. `MapErrorExitCode` `[TestCase]` rows: `unauthorized`->10, `py-host-unavailable`->11, `denied`->5 (pins the unchanged decision), `version`->7, `busy`->5, `gate-closed`->8, `contract-mismatch`->9. Red: 10 and 11 rows fail today (`default` -> 1).
2. `Request_CarriesTheEnvToken_InTheEnvelope`: `EnvOverride = n => n == "RVTHARNESS_TOKEN" ? hex : null`; `FakeShimServer(Success)`; after `ExecuteRun`, `((RunRequest)PipeRequest.Parse(server.ReceivedRequestJson!)).Token == hex`; the caller's `request.Token` is still null.
3. `Request_WithNoTokenSource_OmitsTheTokenField`: `ReceivedRequestJson` does not contain `"token"`.
4. `Request_CallerToken_IsNotOverwritten`: `request.Token = "b"*64`, env gives `"a"*64` -> wire has `b...`.
5. `Unauthorized_EndToEnd_MapsToExit10_WithHint`: a private one-shot `NamedPipeServerStream` helper in the test file (name `rvtharness-test-<guid>`, `PipeOptions.Asynchronous`) reads one line and writes `new ErrorResponse{Id=<req id>, Code=ErrorCodes.Unauthorized, Message="missing or invalid token"}.Encode()+"\n"`; assert `ExitCode==10`, `Error.Code=="unauthorized"`, `Error.Message` contains `"lockstep"` and `"no token was sent"`, and none of `Error.Message`, `TransportProblem`, `Result` serialisation contains the env token hex when env had one (second case).
6. `VersionReject_MessageCarriesLockstepHint`: existing `VersionReject` server -> `ExitCode==7`, `Error.Message` contains `"protocol v2"` (`ProtocolConstants.Version`).

`HttpTransportTests.cs` (add fixture SetUp/TearDown; in `Serve` (`:96`) capture `_lastTokenValues = context.Request.Headers.GetValues("X-RvtHarness-Token")` (RS-11 Q2: null when absent, one joined value if duplicated) before replying):
1. `Execute_SendsTokenHeader_AndBodyHasNoToken`: temp stamp `{Pid=4242, HttpPort=_port}` saved + `4242.token`; after `Execute`, `_lastTokenValues` is `[hex]`; `PipeRequest.Parse(_lastBody!).Token` is null; `_lastBody` does not contain hex. Red: no header today.
2. `Execute_NoStampNoEnv_SendsNoHeader`: `_lastTokenValues == null`.
3. `Execute_EnvFallback_SendsEnvToken`; `Execute_FileBeatsEnv`; `Execute_CallerRequestToken_IsUsedAndRestoredToNull`.
4. `Execute_401Unauthorized_MapsToExit10_WithHint`: `_statusCode=401`, body `ErrorResponse{unauthorized,"missing or invalid X-RvtHarness-Token"}` -> `ExitCode==10`, message contains `"lockstep"` and `Describe()` text (`"Token source:"`), no hex.
5. `Execute_PyHostUnavailable_MapsTo11`; `Execute_VersionError_AppendsHint`.
6. `Ping_SendsTokenHeader`: stamp+file -> header captured; full body still parses (existing `Ping_ParsesThePingResult` stays green).
7. `Ping_MinimalBody_ReportsNotAuthenticated`: `_responseBody = "{\"ok\":true,\"v\":2}"` -> `ping==null`, `problem` contains `"minimal unauthenticated reply (protocol v2)"` and `"did not accept the session token"`, does NOT contain `"Malformed"`; with a token sent, `problem` does not contain hex. `Ping_MinimalBody_OtherVersion_NamesBothVersions` (`{"ok":true,"v":9}` -> contains `"shim speaks protocol v9, this CLI v2"`). `Ping_BodyWithoutTypeAndWithoutOk_StillMalformed` (`{"x":1}` -> contains `"Malformed /ping response"`).
8. `NoLeak`: across tests 1,4,7 the concatenation of every returned string (`problem`, `TransportProblem`, `Error.Message`) never contains the token hex.
Expected new cases N >= 45 (count NUnit cases, report `after - before` verbatim).

## 7. Verification (no `git stash/reset/checkout --/clean`; retry once on MSB3027/MSB3021)

1. Baseline first: `pwsh -File C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\run-unit-tests.ps1` -> record total T0 and `Failed`.
2. `(Get-ChildItem "$env:LOCALAPPDATA\RvtDevHarness\sessions" -Force -ErrorAction SilentlyContinue | Measure-Object).Count` -> N0 (before) and again after step 4: equal.
3. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Cli\RvtDevHarness.Cli.csproj` and `dotnet build ...\src\RvtDevHarness.Mcp\RvtDevHarness.Mcp.csproj -c Debug` -> 0 errors, 0 new warnings. Regression builds: `dotnet build ...\src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj -c "Debug R24" -p:SkipAddinDeploy=true`, same `-c "Debug R25"`; `dotnet build ...\src\RvtDevHarness.Core\RvtDevHarness.Core.csproj -c "Debug R24"` and `-c "Debug R25"` -> unchanged green.
4. `pwsh -File C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\run-unit-tests.ps1` -> `Failed: 0`, total = T0 + N (N >= 45).
5. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\tests\RvtDevHarness.Tests.Revit\RvtDevHarness.Tests.Revit.csproj -c "Debug R24"` -> builds (not run).
6. Red proof without git: in a scratch COPY of the test files invert (a) the `unauthorized`->10 row to expect 1, (b) the `_lastTokenValues` assertion to `Is.Null`; both fail; discard the copies.
7. `Select-String -Path C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Cli\*.cs -Pattern 'Token'` -> hits only in `SessionToken.cs`, `PipeClient.cs`, `HttpTransport.cs` and pre-existing `Messages`-based files; no `Console`/`env.Out`/`env.Error` line receives a `.Token`.

## 8. Boundaries and threat model

Must NOT change: `src\RvtDevHarness.Protocol\` (frozen), `src\RvtDevHarness.Shim\` (all), `RvtDevHarness.Tests.Unit.csproj`, `IHttpTransport`, `TestFakes.cs`, `FakeShimServer.cs`, any command file (`StatusCommand`, `ReloadCoreCommand`, `RunPlumbing`, `SnippetPlumbing`, `PreviewCommand`), `RevitDiscovery.cs` (no ping/token needed there: pipe existence + stamp, `RevitDiscovery.cs:78-80`). Concurrent: WP-1.2a/1.2b/1.4c/1.7/1.8 own Shim files + `HttpRoutingTests.cs`/`SessionSecretTests.cs`/`PipeServerAuthTests.cs`/unit csproj; WP-1.3b owns `src\RvtDevHarness.Mcp\*`, `Cli\Program.cs`, `DogfoodTests.cs`, `CliToolRunnerTests.cs`, SKILL.md, README files. An unexpected diff there is theirs.
Rails (CLAUDE.md, verbatim): "no protocol path opens the gate or lifts the guard"; "Loopback only: the shim's HTTP listener binds `http://127.0.0.1:<port>/` and nothing else" (client keeps `BaseUrl`, `HttpTransport.cs:138`); "The CLI's preflight (`SnippetPreflight`) refuses, before anything is built" untouched. The only ways to obtain the token are reading the owner-only file and the env var; no new verb, flag, output or MCP field exposes it.

Call-site table (every request/ping, transport, token source; all resolved INSIDE the transports, so no caller can forget):

| Call site | Transport | Token source |
|---|---|---|
| `RunPlumbing.cs:129` (`run`, `reload-run`, `test`) | pipe `PipeClient.ExecuteRun` | `ForPipe(pipeName)`: file by pid parsed from `rvtharness.<pid>`, else env |
| `ReloadCoreCommand.cs:97` (`reload-core`) | pipe | same |
| `SnippetPlumbing.cs:232` (`query`, `eval`, `preview`) | HTTP `Execute` | `ForPort(port)`: unique stamp with that port -> file, else env |
| `PreviewCommand.cs:130` (`preview-clear`) | HTTP `Execute` | same |
| `StatusCommand.cs:95` (gate probe) | HTTP `Ping` | same |
| `ReloadCoreCommand.cs:244` (installed-core report) | HTTP `Ping` | same |
| `RevitDiscovery.cs:78-80`, MCP `harness_status` (runs `status` in-process via `CliToolRunner`) | no ping / the `status` row | none needed / as `status` |

Threat model (entry -> variant -> rule):
- Token-file path: pid from the pipe name is `[0-9]{1,9}` or from a stamp's `int` -> no traversal (5.1.5, 5.1.2); a `--pipe ..\x` name never matches -> env only. Symlink/junction token file -> refused (5.1.2b). Oversized/odd content -> length check before any read (5.1.2c). Other-user readers: file ACL is the shim's (1.2a); CLI adds no copy of the token to disk.
- Token to the wrong peer. Pipe: a squatter owned by ANOTHER user is refused client-side by `CurrentUserOnly` (5.2.2; exception type UNVERIFIED, connect failure -> exit 3). A same-user squatter is inside the stated trust boundary (it can read the token file itself). HTTP: `httpPort` comes from the same-user-writable stamp; a same-user process could point the CLI at its own port and capture the header - RESIDUAL, same trust boundary (that process can already read the token file); other users cannot write `%LOCALAPPDATA%` of this user. Ambiguous port (2+ stamps) sends no file token (5.1.6). HTTP is plaintext loopback; sniffing needs an admin-level process.
- Token in process environment (`RVTHARNESS_TOKEN`): visible to same-user processes and children; accepted for the `serve` child per plan item 5; the CLI never sets or exports it (`CliEnvironment.cs:114-123` `ProcessStartInfo` untouched).
- Leakage: not in argv (no flag), logs (the CLI has no log writer; the shim-side scrub is 1.2a/b), `PipeClientResult`, any `Describe()`/`Problem`/message (5.1.8, tests 4,9; PipeClient 5,6; Http 8), `env.Out`/`env.Error`, `--json` output. MCP tool results and the audit ledger carry stdout plus `args` only (`McpAuditLog.cs:59,87-100`: `redactedArgs`, `argsHash`; no env, no request body) - 1.3b adds the grep proof.
- Missing/unreadable/malformed file: request goes out token-less -> `unauthorized` -> exit 10 + `UnauthorizedMessage` (names source and cause). Duplicate/odd env values: invalid -> ignored with a note.
- Old/new skew: v2 CLI -> v1 (token-less) shim: POST verbs get `version` (the v1 shim rejects `v:2`, `PipeServer.cs:169`/`HttpServer.cs:304`) -> exit 7 with `VersionHint` appended (5.2.4); v1 CLI -> v2 shim: no token -> `unauthorized`, shown by the OLD CLI as `Error [unauthorized]: missing or invalid ...` with exit 1 (its `default`; cannot be fixed retroactively - the SKILL.md row from 1.3b tells agents). `GET /ping` is not version-checked and a FULL ping carries no `v` (`Messages.cs:643-665` `WriteFields` has no `v`), so a successful authenticated ping cannot prove compatibility; `status` never claims compatibility from ping (it reports gate/guard/core only, staleness is hash-based, `RevitDiscovery.cs:179-188`) and the first POST verb is the version check. Only the minimal body exposes `v` (reported in 5.3.2).
- Pipe `ping`: no CLI path pings over the pipe (`PipeClient.ExecuteRun` ignores a stray ping result, `:141-143`).

## 9. Done
- Files changed = exactly the section 4 table (`git diff --stat -- <the 6 paths>` plus the two new files untracked).
- Verification 3-5 green; `Failed: 0`; count = T0 + N, N >= 45; sessions dir count unchanged (step 2).
- `MapErrorExitCode("unauthorized") == 10`, `("py-host-unavailable") == 11`, `("denied") == 5` (tests).
- A request on each transport carries the token (tests Pipe 2, Http 1); no token source -> no field/header (Pipe 3, Http 2); file beats env; malformed file never leaks content.
- `{"ok":true,"v":2}` ping -> `problem` text pinned in 5.3.2, not "Malformed".
- Grep: `Select-String` for `GetNamedPipeServerProcessId` in src\RvtDevHarness.Cli -> nothing.
- Deferred to H1 (human + agent, live): `status`/`run`/`query`/`eval`/`preview`/`preview-clear`/`reload-core` against the reinstalled shim with the token (exit 0); `RVTHARNESS_TOKEN` unset and file renamed -> exit 10 with the message; `curl.exe -i -X POST http://127.0.0.1:<port>/query` no token -> 401; `-H "Host: evil:<port>"` + valid token -> 400; old CLI against the new shim -> its `unauthorized` text; v2 CLI against a v1 shim -> exit 7 + hint; `CurrentUserOnly` client connects to the real pipe on R24 (net48 server) and R25.

## 10. Research gaps
- UNVERIFIED (non-blocking): exception type/behaviour of `NamedPipeClientStream.Connect` when `PipeOptions.CurrentUserOnly` identity verification fails (docs quote only the intent, RS-11 `:87`); covered by the widened catch; engineer reports the observed type if a mismatch can be provoked. Also whether a default-ACL same-user `FakeShimServer` connects with the flag (5.2.2 stop rule).
- UNVERIFIED (non-blocking, test only): `File.CreateSymbolicLink` privilege behaviour (test 10 may be ignored).
- UNVERIFIED (non-blocking, H1): net8 `CurrentUserOnly` uses `WindowsIdentity.Owner` while the verifying client checks "user account and elevation level": an elevated shim vs a non-elevated CLI may be refused (RS-11 Q4 / WP-1.2b G2 residual). Revit is normally not elevated.
- Spec/code observations on the server side (none blocking): `SessionSecret.cs:35,115` match spec 1.2a; `HttpServer.cs:269` returns `HttpRouting.MinimalPingBody()` as specified. `PipeServer.cs` 1.2b changes not yet in the tree (1.2b runs after 1.2a), so the pipe `unauthorized` text `"missing or invalid token"` is taken from the 1.2b spec only.
