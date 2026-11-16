# WP-1.9d - CLI transports: validate the pipe caller token, scrub escaped echoes, pin CurrentUserOnly through a factory seam [sec]

SPLIT NOTE. Sibling of WP-1.9a (shim) and WP-1.9c (MCP serve + `ProcessRunner`); disjoint file sets, may run concurrently. This WP holds audit `WP-1.3a` re-audit R1 (which also closes first-audit F9), R2 and R3. None of the in-flight files (`AppEventRelay.cs`, `KernelServices.cs`, `CoreHost.cs`, `ShimApp.cs`, `HarnessCore.cs`, the unit csproj, `AppEventRelayTests.cs`, `TestFakes.cs`, `MessagesTests.cs`) is touched; no new source file, so no unit csproj item and no landing-order constraint. CLI-only: no shim reinstall.

## 1. Objective
Make the pipe client apply the same 64-hex rule to a caller-supplied token as the HTTP client does, scrub the token out of the decoded parse-error text and out of full ping results, and route the client pipe construction through a seam so a test proves `Asynchronous | CurrentUserOnly` is what `ExecuteRun` really passes.

## 2. Plan items covered
Phase 1 follow-ups: audit `WP-1.3a` re-audit R1 (+ F9), R2, R3. R4/R5/R6, F6, F10 and the partial-echo limit stay as ruled (accepted residuals).

## 3. Analog
`src\RvtDevHarness.Cli\HttpTransport.cs` `CallerLookup` (the rule to copy to the pipe) and `PipeClient.Redact(RunResultResponse/PreviewResultResponse, ...)` (field scrub style) in `src\RvtDevHarness.Cli\PipeClient.cs`. Test style: `PipeClientTests.cs` `OneShotErrorServer` + `EscapedEchoReply`; `HttpTransportTests.cs` `_responder`/`PublishSession`.

## 4. Files
| Path | New/modify | What changes |
|---|---|---|
| `src\RvtDevHarness.Cli\PipeClient.cs` | modify | `PipeFactory` seam; caller-token validation; always send `lookup.Token`; redact parse-error text; `Redact(PingResultResponse, ...)` |
| `src\RvtDevHarness.Cli\HttpTransport.cs` | modify | `CallerLookup` private -> internal; redact the two `Malformed` texts; scrub the full ping result |
| `tests\RvtDevHarness.Tests.Unit\PipeClientTests.cs` | modify | caller-token, escaped-type, factory, ping-scrub tests; two shared reply helpers |
| `tests\RvtDevHarness.Tests.Unit\HttpTransportTests.cs` | modify | escaped ping fields, escaped type on ping and execute |

Construction sites: no constructor/factory signature changes; `PipeClient` stays `public static`; `new HttpTransport()` call sites (src and tests) are unchanged. `IHttpTransport` unchanged. Protocol untouched (the ping scrub reads existing public members only).

## 5. Prescribed changes

### 5.1 `PipeClient.cs`
1. R3 seam. After `ClientPipeOptions` (anchor: `internal static PipeOptions ClientPipeOptions => PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;`) add
```
internal static Func<string, PipeOptions, NamedPipeClientStream> PipeFactory { get; set; } =
    (name, options) => new NamedPipeClientStream(".", name, PipeDirection.InOut, options);
```
   with a doc comment: test seam, `ExecuteRun` creates its pipe ONLY through it and always passes `ClientPipeOptions`. The default names a local pipe from its parameter; it resolves to no user location. In `ExecuteRun` replace `using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, ClientPipeOptions);` with `using var pipe = PipeFactory(pipeName, ClientPipeOptions);`. Fix the doc comment on `ClientPipeOptions`: "pinned by a test" now refers to the factory test.
2. R1/F9. Replace the block `var priorToken = request.Token; TokenLookup lookup; if (priorToken != null) { lookup = new TokenLookup { Token = priorToken, Source = "caller" }; } else { lookup = SessionToken.ForPipe(pipeName); }` with
```
var priorToken = request.Token;
var lookup = priorToken != null ? HttpTransport.CallerLookup(priorToken) : SessionToken.ForPipe(pipeName);
```
   (`CallerLookup` returns Token = the value only if `SessionToken.IsWellFormed`, else Token = null with a "(not sent)" Problem.) Then in the encode block replace `if (priorToken == null) { request.Token = lookup.Token; }` by the unconditional `request.Token = lookup.Token;`. The `finally { request.Token = priorToken; }` is kept, so the caller's object is restored. Rules: a well-formed caller token is sent and redacted exactly as before; a non-well-formed one is neither sent (the envelope has no `token` member) nor used by `Redact`; `Annotate`/`UnauthorizedMessage` then describe the dropped token through `lookup.Problem`.
3. R2(b). The catch quoted as `return Transport(ExitCodes.BusyOrTimeout, $"Malformed response from the shim: {ex.Message}");` becomes `... {Redact(ex.Message, lookup.Token)}`. (`PipeResponse.Parse` throws `Unknown response type '{type}'.` with the decoded value, `Messages.cs`, so a literal match catches an escaped echo.)
4. R2(a). Add next to the other `Redact` overloads:
```
internal static PingResultResponse Redact(PingResultResponse p, string? token)
```
   Rules: if `string.IsNullOrEmpty(token)` return `p` unchanged; scrub in place `Id`, `RevitVersion`, `ShimVersion`, `ShimHash`, `CoreStamp`, `CoreAssembly` with `Redact(string, string?)`; scrub `CoreStatus` and `PendingChange` (each may be null) with a private recursive `RedactBag`: for a `Dictionary<string, object?>` replace each STRING value (copy the key list first, as the preview overload does); recurse into nested `Dictionary<string, object?>` and `List<object?>` elements (the only container types `JsonCodec.Parse` produces, `JsonCodec.cs` `ReadObject`/`ReadArray`; depth is capped by `JsonCodec.MaxDepth = 64`, so the recursion is bounded); keys and non-string values are left alone (a literal key echo is covered by the raw-body scrub). Returns `p`.

### 5.2 `HttpTransport.cs`
1. `private static TokenLookup CallerLookup(string token)` becomes `internal static` (anchor: `private static TokenLookup CallerLookup(string token)`); body unchanged.
2. In `Ping`: `problem = $"Malformed /ping response from port {port}: {ex.Message}";` -> `{PipeClient.Redact(ex.Message, lookup.Token)}`; and the success branch `if (parsed is PingResultResponse ping) { return ping; }` -> `return PipeClient.Redact(ping, lookup.Token);`.
3. In `Execute`: `return Transport(ExitCodes.BusyOrTimeout, $"Malformed response from the shim's HTTP listener: {ex.Message}");` -> `{PipeClient.Redact(ex.Message, lookup.Token)}`.
4. Nothing else (the proxy/redirect handler, `IsMinimalPing`, the header carrier stay).

## 6. Tests (13 new test cases: 7 + 1 + 1 + 1 in PipeClientTests, 3 in HttpTransportTests)
Shared helpers in `PipeClientTests.cs` beside `EscapedEchoReply` (both `internal static string`, so `HttpTransportTests` can call them): `EscapedTypeReply(string hex)` = `{"type":"` + `\u0061` + `hex.Substring(1)` + `"}`; `EscapedPingReply(string hex)` = a `type:result`/`op:ping` object with `ok:true`, `shimVersion`, `coreStamp`, `coreAssembly` each the escaped token, `coreStatus: {"k":"<esc>","n":["<esc>"]}` and `pendingChange: {"opt":[{"label":"<esc>"}]}`.
`PipeClientTests.cs`:
- `CallerToken_NotWellFormed_IsNeitherSentNorUsedToRedact` (`[TestCase]` "ok", "true", "e", "a", " ", "not valid", ""): `SessionToken.EnvOverride` stays the fixture's null; `OneShotErrorServer` replying `new RunResultResponse { Id = IdOf(line), Ok = true, Message = "ok true e a" }.Encode()`; `request.Token = token`. Asserts: `ExitCode == ExitCodes.Ok`, `Result.Ok`, `Result.Message == "ok true e a"` (not redacted), `TransportProblem` null, `server.ReceivedLine` does not contain `"token"`, `request.Token == token` afterwards. Red before: audit evidence `'ok'` -> exit 1, `'true'`/`'e'` -> exit 5 Malformed, and the line carries `"token"`. Kills: dropping the validation (R1).
- `EchoingPeer_EscapedTypeField_MalformedText_NeverReturnsTheToken`: env token `Hex`, server replies `EscapedTypeReply(Hex)`; sanity `server.SentLine` lacks `Hex`; `ExitCode == ExitCodes.BusyOrTimeout`; `TransportProblem` contains `"Unknown response type '" + PipeClient.RedactedText + "'"`; `AssertNoToken(result, Hex)`. Kills: unscrubbed `ex.Message`.
- `ExecuteRun_OpensTheClientPipeOnlyThroughPipeFactory_WithAsynchronousAndCurrentUserOnly`: save `original = PipeClient.PipeFactory`; in `try` set a factory that records `(name, options)` and delegates to `original`; run `PipeClient.ExecuteRun` against `new FakeShimServer(ShimServerBehavior.Success)`; assert exactly one call, name == `server.PipeName`, options `== PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly`, `ExitCode == Ok`; `finally` restores `original`. Kills M8 (options inlined as `Asynchronous`), a direct `new NamedPipeClientStream(...)`, and dropping `CurrentUserOnly`. The existing `ClientPipeOptions_AreAsynchronousAndCurrentUserOnly` stays.
- `Redact_PingResult_ScrubsEveryStringFieldAndNestedValues` (pure): a `PingResultResponse` with `Hex` in all six string fields and nested in `CoreStatus`/`PendingChange` (dict value, list element, nested dict) -> after `PipeClient.Redact(p, Hex)` `p.Encode()` does not contain `Hex` (ignore case), each field equals `"<redacted>"`, a key literally equal to `"k"` and a long value `42` are unchanged; with `token` null/empty the object is unchanged. Kills the recursion and the null guard.
`HttpTransportTests.cs`:
- `EchoingPeer_EscapedPingFields_AreRedactedFromTheParsedPing`: `PublishSession(Hex)`; `_responder = (_, _) => PipeClientTests.EscapedPingReply(Hex)`; `Ping` returns non-null, `problem` null; `_lastResponse` lacks `Hex` (sanity); `ShimVersion`, `CoreStamp`, `CoreAssembly` equal `"<redacted>"`; `ping.Encode()` lacks `Hex` (ignore case). Red before: audit probe `shimVersionIsToken=True`. Kills: removing the `Redact(ping, ...)` call.
- `EchoingPeer_EscapedType_Ping_MalformedProblem_NeverContainsTheToken`: `_responder` returns `EscapedTypeReply(Hex)`; `ping` null; `problem` starts with `"Malformed /ping response from port "`, contains `"Unknown response type '" + PipeClient.RedactedText + "'"`, lacks `Hex`.
- `EchoingPeer_EscapedType_Execute_MalformedProblem_NeverContainsTheToken`: same reply through `Execute(_port, "/query", SampleRequest(), Timeout)`; `ExitCode == BusyOrTimeout`; `TransportProblem` as above; `AssertNoToken(result, Hex)`.
All tests use the fixtures' existing temp session dirs / `EnvOverride`; fake tokens only; no real token file, no port in 51000-51300.

## 7. Verification
Run builds one at a time; retry once on MSB3027/MSB3021.
1. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Cli\RvtDevHarness.Cli.csproj -c Debug` and `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Mcp\RvtDevHarness.Mcp.csproj -c Debug` (the Mcp project consumes `PipeClient.Redact`) -> `0 Warning(s)` `0 Error(s)` each.
2. Definition-of-done builds (not edited here): shim `-c "Debug R24" -p:SkipAddinDeploy=true` / `"Debug R25"`, Core `"Debug R24"` / `"Debug R25"`, Tests.Revit `"Debug R24"` under `C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness` -> 0 errors each.
3. `pwsh -File C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\run-unit-tests.ps1 -filter "FullyQualifiedName~PipeClientTests|FullyQualifiedName~HttpTransportTests|FullyQualifiedName~SessionTokenTests|FullyQualifiedName~McpBearerTests"` -> `Failed: 0` (the known symlink test may stay Skipped); then the full script -> `Failed: 0`, total up by exactly 13 over the pre-change run (state both numbers).
4. Red proofs in a scratch copy under `$env:TEMP` (no `git stash`/`reset`/`checkout --`/`clean`): restore `if (priorToken == null)` around `request.Token = lookup.Token;` and use `new TokenLookup { Token = priorToken, ... }` -> the rows "ok"/"true"/"e"/"a" fail; inline `PipeOptions.Asynchronous` at the factory call -> the factory test fails; drop the `Redact(ping, ...)` call -> the ping-fields test fails; drop `Redact(ex.Message, ...)` at each of the three sites -> the matching escaped-type test fails.
5. Greps (pwsh `Select-String`, counts): `src\RvtDevHarness.Cli\PipeClient.cs` `-Pattern 'new NamedPipeClientStream\('` -> 1 (the default factory only) and `-Pattern 'PipeFactory\('` -> 1 (the call in `ExecuteRun`); `src\RvtDevHarness.Cli\HttpTransport.cs` `-Pattern 'internal static TokenLookup CallerLookup'` -> 1 and `-Pattern 'Redact\(ex\.Message'` -> 2 (`PipeClient.Redact(ex.Message` in `Ping` and `Execute`); `PipeClient.cs` `-Pattern 'Redact\(ex\.Message'` -> 1. Do not spell these tokens in comments.
6. Human H1-a (still the only behavioural proof of the cross-user control): an elevated pwsh hosts a pipe `rvtharness.<unused pid>` with the default owner; a non-elevated `rvtharness run --pipe rvtharness.<that pid>` with a fake env token must exit 3 `Could not connect to pipe ...` and the elevated host receives 0 bytes.

## 8. Boundaries
No change to: Protocol (frozen: Version 2, ContractVersion 3; `ExitCodes` never renumbered), the shim, `SessionToken.cs` (resolution rules, `IsWellFormed`), the HttpClient handler (`UseProxy = false`, `AllowAutoRedirect = false`), `MapErrorExitCode`, `Annotate` behaviour for well-formed tokens, any CLI verb, any csproj. The test seam is `internal` (the CLI `InternalsVisibleTo` already names the unit tests and `RvtDevHarness.Mcp`); no production code sets `PipeFactory`. Tests restore every static they swap (`PipeFactory`, `EnvOverride`, `BaseDirOverride`) in `finally`/`TearDown`.
CLAUDE.md rails in scope, verbatim: "Loopback only: the shim's HTTP listener binds `http://127.0.0.1:<port>/` and nothing else."; "There is no protocol path to open it." (gate); "Additive changes only (new ops/fields with defaults); never renumber `ExitCodes`." (Protocol untouched). Audit WP-1.3a carry-forwards stay binding: every `HttpClient` that carries the token uses `UseProxy = false`, `AllowAutoRedirect = false`.
Threat model (each entry point, variant, covering rule):
| Entry | Variant | Rule |
|---|---|---|
| `PipeClient.ExecuteRun` caller token (`request.Token`) | well-formed 64-hex / short / non-hex / empty / whitespace / CRLF-injected | 5.1.2: only well-formed is sent and redacted; others dropped with Problem text |
| `HttpTransport.Execute` caller token | same set | already `CallerLookup`; now the same function serves both transports |
| `HttpTransport.Ping` | no caller token; resolved file/env token | 5.2.2 scrubs parse errors and the full ping result |
| Server echo of the sent token | literal / upper-case / JSON `\u`-escaped in parsed fields / escaped in `type` (parse-error text) / escaped in ping fields and nested bags | raw-body scrub (existing), parsed-field scrubs (existing + 5.1.4), parse-error redaction (5.1.3, 5.2.2-3) |
| Same | partial echo (prefix/suffix, split across fields) | NOT covered: accepted residual (audit R2 ruling); only a peer that already holds the token can cause it |
| Client pipe open | any caller of `ExecuteRun` (`run`, `query`, `eval`, `preview`, `status`, `reload-core`, MCP facade) | single construction point through `PipeFactory` with `ClientPipeOptions` (5.1.1) |
| Cross-user squatter pipe | different SID / elevation | `CurrentUserOnly` (unchanged); proven structurally by the factory test, behaviourally by H1-a |
Concurrent siblings: WP-1.9a (`HttpRouting.cs`, `HttpServer.cs`, `McpServerLauncher.cs`, `HttpRoutingTests.cs`, `McpServerLauncherTests.cs`), WP-1.9c (`ServeHost.cs`, `McpBearerTests.cs`, `CliEnvironment.cs`, `CliEnvironmentScrubTests.cs`), and the in-flight engineer's files. An unexpected diff there is theirs. `McpClientUpstream.cs` also calls `PipeClient.Redact(string, string?)`: its signature must not change.

## 9. Done
- Only the four Files-table paths changed (`git diff --stat -- <those four paths>`); the `PipeClient.Redact(string, string?)` and `Redact(ErrorResponse|RunResultResponse|PreviewResultResponse, string?)` signatures are unchanged (Mcp builds).
- Verification 1-3 clean with the measured counts (+13); 4 red proofs fail the named tests; 5 greps hold.
- A caller token `"ok"` yields exit 0 on the pipe with the reply intact and no `token` member on the wire.
- No `ex.Message` that came from `PipeResponse.Parse` reaches a returned string unredacted (greps in 7.5).
- H1-a is listed for the human, not claimed done.

## 10. Research gaps
none (`NamedPipeClientStream(string, string, PipeDirection, PipeOptions)` is the constructor already used at the quoted `PipeClient.cs` line; `JsonCodec` container types and `MaxDepth` are read from `src\RvtDevHarness.Protocol\JsonCodec.cs`).
