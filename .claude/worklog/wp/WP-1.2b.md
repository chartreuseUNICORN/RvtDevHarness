# WP-1.2b - named-pipe current-user ACL + envelope token [sec]

PREREQUISITE: WP-1.2a (landed in the tree). This WP reuses, without redefining them: `SessionSecret` (`Matches`, `WithoutToken`), `HttpRouting.MinimalPingBody()`, and the `ShimApp._secret` field / publish step. If any of those is missing, stop and report.

> **Amendment A1 (orchestrator, 2026-11-09, from fact sheet `.claude\worklog\research\RS-11-wp12-gaps.md`) - overrides the text below wherever they differ.**
> - Gaps G1, G3 and G4 are CLOSED by RS-11; read it before writing code. G2 (elevated `Owner` vs `User`) stays open and is an H1 residual, not an engineer decision.
> - 5.1.4 / test 7: a second create of a `maxNumberOfServerInstances == 1` pipe throws `System.IO.IOException` "All pipe instances are busy." (HRESULT 0x800700E7, Win32 231) on both TFMs - NOT `ERROR_ACCESS_DENIED`. The preflight's `catch (Exception)` already covers it; test 7 asserts only `Started == false`, no throw, router never invoked (no error-code assertion).
> - Test 1: on net8 the `CurrentUserOnly` DACL has exactly one FullControl ACE but `AreAccessRulesProtected == false` (RS-11 Q5a); do NOT assert protection in the unit test. The red baseline (plain ctor) grants Everyone and ANONYMOUS LOGON Read,Synchronize plus SYSTEM/Administrators/user FullControl (RS-11 Q5a) - assert the new stream has none of those extra identities.
> - CA1416: the unit csproj gets `<NoWarn>$(NoWarn);CA1416</NoWarn>` in WP-1.2a (its Amendment A1); do not add attributes to shim sources for it.
> - H1 check of the live pipe DACL: PowerShell `Get-Acl` cannot read it (RS-11 Q5c); the documented method is a short client process calling `GetAccessControl()` on its client handle and disconnecting at once.

> **Amendment A2 (orchestrator, 2026-11-09, from WP-1.2a audit F1; given to the engineer in the dispatch).**
> - The pipe request log text comes from a pure `internal static string RequestLogLine(string? requestLine)` in `PipeServer.cs`, returning `"PipeServer request: " + (SessionSecret.WithoutToken(requestLine) ?? "<unparseable request, " + (requestLine?.Length ?? 0) + " chars>")`. It is the only source of that log text.
> - It is unit-tested: top-level token, duplicate `token` keys, the escaped key `"token"`, and an unparseable line that contains the hex.

## 1. Objective

Create the pipe so only the current user can connect, and make every pipe request carry the session token in its envelope (checked with `SessionSecret.Matches` before dispatch), with the same minimal-ping rule as HTTP.

## 2. Plan items covered

Phase 1 item 4 (`PipeServer`), the pipe half of item 13 (tests); Threat-model row 1 (pipe). Strategy §4 row 1.2, group D (beside WP-1.4a).

## 3. Analog

`src\RvtDevHarness.Shim\HttpServer.cs` as changed by WP-1.2a (same injected-factory shape, same decision order, same scrub of the token from logs and forwarded text); tests follow the 1.2a `HttpServerAuthTests` fixture (real transport, counting stub router) and `FakeShimServer.cs` for pipe client mechanics.

## 4. Files

| Path | New/modify | What changes |
|---|---|---|
| `src\RvtDevHarness.Shim\PipeServer.cs` | modify | required `SessionSecret` ctor arg; `internal static CreateServerStream` (the one place the ACL is applied, `#if NETFRAMEWORK` split); preflight in `Start`; token check before dispatch; scrubbed logging/forwarding |
| `src\RvtDevHarness.Shim\ShimApp.cs` | modify | construct `PipeServer` with `_secret`; do not start it when `_secret` is null |
| `tests\RvtDevHarness.Tests.Unit\RvtDevHarness.Tests.Unit.csproj` | modify | link-compile `PipeServer.cs` |
| `tests\RvtDevHarness.Tests.Unit\PipeServerAuthTests.cs` | new | real-pipe tests: ACL readback, unauthorized matrix, ping rule, loop survival, fail closed |

`RvtDevHarness.Shim.csproj` is not touched (WP-1.4a's; default globbing, nothing new to add). Construction sites of `PipeServer`: `new PipeServer(` only `ShimApp.cs:228` in src; none in tests today (grep over `src`, `tests`, `samples`, `templates`); the new test file is the only added one. No existing unit test drives the real `PipeServer` (`FakeShimServer.cs:65` builds its own pipe), so none fails. In-tree clients that send no token get `unauthorized` until WP-1.3: pipe callers are `PipeClient.ExecuteRun` via `ReloadCoreCommand.cs:97` and `RunPlumbing.cs:129`; `RunRequest.Encode()` omits `token` when null (`Messages.cs:128`).

## 5. Prescribed changes

Literal invariants shared with WP-1.2a: envelope key `token` (`PipeRequest.Token`, `Messages.cs:112`; text = 64 lower-case hex chars read from `sessions\<pid>.token`); error code `unauthorized` (`Messages.cs:92`); exit code 10 (`ExitCodes.cs:37`); unauthenticated ping body `{"ok":true,"v":2}` (keys exactly `ok`,`v`); HTTP header name `X-RvtHarness-Token` (not used on the pipe); comparer `SessionSecret.Matches` -> `FixedTimeEquals` (one implementation).

### 5.1 `PipeServer.cs`
1. Ctor: `public PipeServer(int pid, SessionSecret secret, Func<PingResultResponse> pingFactory, Func<string, string, Action?, PipeResponse> routeRequest)`; `_secret = secret ?? throw new ArgumentNullException(nameof(secret))`. No default, no disabled mode. Add `internal bool Started { get; private set; }`.
2. New `internal static NamedPipeServerStream CreateServerStream(string pipeName)`; it REPLACES the construction at `PipeServer.cs:92-97` (`new NamedPipeServerStream(_pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.None)`). Kept from today: `PipeDirection.InOut`, `maxNumberOfServerInstances = 1`, `PipeTransmissionMode.Byte`, `PipeOptions.None` on net48. Buffers become 4096/4096 (the RS-03b compile-verified spelling; today's are the defaults - a throughput-only change, requests are read byte by byte and responses are single lines). Add usings `System.Security.AccessControl`, `System.Security.Principal`. Body, verbatim from RS-03b table row 4a (compile-verified both TFMs):
   ```
   #if NETFRAMEWORK
   SecurityIdentifier sid = WindowsIdentity.GetCurrent().User ?? throw new InvalidOperationException("current user SID unavailable");
   PipeSecurity ps = new PipeSecurity();
   ps.AddAccessRule(new PipeAccessRule(sid, PipeAccessRights.FullControl, AccessControlType.Allow));
   ps.SetOwner(sid);
   ps.SetAccessRuleProtection(true, false);
   return new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.None, 4096, 4096, ps);
   #else
   return NamedPipeServerStreamAcl.Create(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.CurrentUserOnly, 4096, 4096, null);
   #endif
   ```
   `FullControl` includes `CreateNewInstance` (RS-03b s5), so a later instance created by the loop is permitted. `null` security is mandatory with `CurrentUserOnly` (a non-null one throws, RS-03b s5). There is NO fallback to an un-ACL'd stream on any failure.
3. `RunLoop` (`:92`): `using var server = CreateServerStream(_pipeName);` - nothing else in the loop changes (`WaitForConnection` `:99`, `_stop` check `:101`, `HandleConnection` `:106`, `Disconnect` `:108-118`, catch-and-continue `:120-128`).
4. `Start()` (`:48`) preflight, so a deterministic failure fails closed instead of spinning in the catch-and-continue loop: before creating the thread, `try { using (CreateServerStream(_pipeName)) { } } catch (Exception ex) { ShimLog.Error("SECURITY: pipe could not be created with its current-user ACL (or the name is already taken); pipe NOT started (fail closed).", ex); return; }`; on success `Started = true` after `_thread.Start()`. `Stop()` (`:60`): if `_thread == null` log and return (skip the self-connect). With `maxNumberOfServerInstances == 1` the first-instance flag is set, so a pre-existing squatter instance makes this preflight (and any later create) fail (RS-03b s5 / row 4b: flag only when N == 1; Win32 doc: next instance fails with ERROR_ACCESS_DENIED).
5. `HandleConnection` new order (existing line refs are for the unmodified file):
   a. read line `:137`; empty -> ignore `:150-154` (this is also the shim's own `Stop()` self-connect; `_stop` is checked first at `:101`, so the stop path needs no token and Stop's `NamedPipeClientStream` is the same user, allowed by the ACL).
   b. log (`:156`): `ShimLog.Debug("PipeServer request: " + (SessionSecret.WithoutToken(requestLine) ?? "<unparseable request, " + requestLine.Length + " chars>"))`. The raw line is never logged.
   c. `PipeRequest.Parse` (`:158-167`) unchanged: malformed -> `error{exception, "malformed request: ..."}` BEFORE auth (an unparseable line has no token to check; the text only echoes the parse failure).
   d. version check (`:169-178`) unchanged and before auth (reveals only `server v<N>`, which the minimal ping reveals too).
   e. NEW: `bool authed = _secret.Matches(request.Token);` (`Token` null for absent / non-string -> false).
   f. ping (`Ops.Ping` ordinal, `:180`): `authed` -> existing full branch `:184-187` (`_pingFactory()`, `ping.Id = request.Id`); not authed (absent, wrong, empty, malformed) -> `WriteResponseLine(stream, HttpRouting.MinimalPingBody()); return;` (no `id`, no other key; same body as HTTP).
   g. every other op (`run`, `query`, `eval`, `core-reload`, `preview`, `preview-clear`, `core.*`, unknown, mixed-case `Ping`): not authed -> `WriteLine(stream, new ErrorResponse { Id = request.Id, Code = ErrorCodes.Unauthorized, Message = "missing or invalid token" }.Encode()); return;` - the same write-error-and-return path as `:165` and `:171`; `RunLoop` then disconnects (`:108-118`) and accepts the next client. No `ack` is written (it is written only from the router's `onQueued`, `:210`).
   h. authed non-ping: `var forward = SessionSecret.WithoutToken(requestLine)`; if null (cannot happen after a successful `Parse`) answer the `:165` malformed error; pass `forward` instead of `requestLine!` to `HandleRouted` (`:190`) so the token never reaches the core (`ShimApp.RouteRequest` -> `CoreHost.HandleRequest`) or `core-reload`.
6. The token never appears in any response (the unauthorized text is constant) and is never logged. Class-summary: add that the pipe is current-user-ACL'd and every request but a minimal ping needs the envelope token.
7. No request-size cap exists on the pipe today (`ReadLine` `:224-254` accumulates into an unbounded `List<byte>`); none is added here (not required by the plan; HTTP's cap is `HttpRouting.cs:32`). Recorded as a pre-existing same-user-only residual.

### 5.2 `ShimApp.cs`
At the pipe stage (`:226-234`): `if (_secret == null) { ShimLog.Error("SECURITY: no session secret; pipe server NOT started (fail closed)."); } else { try { _pipeServer = new PipeServer(_pid, _secret, BuildPing, RouteRequest); _pipeServer.Start(); } catch (Exception ex) { ShimLog.Error("Failed to start the pipe server.", ex); } }`. Fail-closed decision (both transports): when the token cannot be created or written with its restricted ACL, NEITHER transport starts; the stamp is still written with `httpPort: 0` and no token field; Error lines are logged (no token content). Consequence for clients: `RevitDiscovery.cs:84-91` reports "no shim pipe was found ... Run 'rvtharness install-shim'" (exit 3) although the shim is loaded - the log line is the diagnostic. Update the startup-order comment (`:85-93`) so the pipe is described as ACL'd and token-gated.

### 5.3 `RvtDevHarness.Tests.Unit.csproj`
After the 1.2a `HttpServer.cs` link add: `<Compile Include="..\..\src\RvtDevHarness.Shim\PipeServer.cs"><Link>Linked\PipeServer.cs</Link></Compile>`. `PipeServer.cs` uses only `ShimLog`, `HttpRouting`, `SessionSecret`, Protocol (all already linked). Test TFM is plain `net8.0`, so the `#else` arm is compiled and exercised; the `#if NETFRAMEWORK` arm is compiled only by the Shim `Debug R24` build and verified live at H1.

## 6. Tests (`PipeServerAuthTests.cs`, NUnit; no temp files needed; pipe names unique per test)

Helpers: `secret = SessionSecret.FromHex(new string('b', 64))`; counting stub router (returns `new ErrorResponse{Code=ErrorCodes.NoCore}`, optionally invokes `onQueued`); stub ping factory (`Ok=true, Pid=42, ShimHash="h"`); server on `pid = 1_900_000_000 + <random 0..99,999,999>` so `PipeNaming.ForPid(pid)` cannot equal a real Revit pipe; `NamedPipeClientStream(".", name, PipeDirection.InOut)` + `Connect(2000)`; read one response line with a `StreamReader`.
1. `CreateServerStream_Acl_IsExactlyTheCurrentUser`: `using var s = PipeServer.CreateServerStream("rvtharness-test-" + guid); PipeSecurity ps = s.GetAccessControl();` (RS-03b row 5) -> `ps.GetAccessRules(true, true, typeof(SecurityIdentifier))` has `Count == 1`, `AccessControlType.Allow`, identity in `{WindowsIdentity.GetCurrent().User, .Owner}` (RS-03b s6: the runtime uses `Owner`; their equality is unverified), rights contain `FullControl`. Red: the old `new NamedPipeServerStream(name, InOut, 1, Byte, PipeOptions.None)` in a scratch test yields a different ACL (record its ACE list verbatim in the report).
2. Unauthorized matrix, one `[TestCase]` per request line, each asserts: response parses to `ErrorResponse` `Code == "unauthorized"`, `Id` equals the request id, router calls == 0, and the next connection is served: (a) `run` no token, (b) wrong token, (c) `"token":""`, (d) `"token":123` (number), (e) upper-cased correct hex, (f) correct hex + trailing space, (g) `core-reload`, (h) `core.x`, (i) `preview-clear`, (j) unknown op `zzz`, (k) op `Ping` (capital P), (l) `query`, `eval`, `preview`.
3. `ValidToken_Run_ReachesRouterWithoutTheTokenField`: stub sees op `run`; its `requestJson` does not contain the hex nor a `"token"` key but still contains `assemblyPath`; with `onQueued` the client reads `ack` then the terminal line (order preserved).
4. `Ping_NoToken_WrongToken_ReturnsOnlyOkAndV`: `JsonCodec.Parse` keys exactly `{ok, v}`, `v == ProtocolConstants.Version`; `Ping_ValidToken_ReturnsFullPing`: `PipeResponse.Parse` is `PingResultResponse` with `Pid == 42`, `Id` echoed. No response in any test contains the hex.
5. Unchanged paths: invalid JSON line -> `Code == "exception"`; `v:99` with no token -> `Code == "version"` (version check precedes auth); an empty line gets no response and the server still serves the next client.
6. `Stop_ReturnsPromptly_AndThePipeIsGone`: `Stop()` completes < 3 s and a later `Connect(300)` throws `TimeoutException` (self-connect needs no token).
7. `Start_WhenTheNameIsAlreadyTaken_FailsClosed`: hold `CreateServerStream(name)` open, then `new PipeServer(pid, ...)` for that name's pid... (name derives from pid, so create the holder via `CreateServerStream(PipeNaming.ForPid(pid))`) -> `Start()` does not throw, `Started == false`, router never invoked. (Relies on the first-instance flag, RS-03b s5; if the runtime lets the second create succeed, report verbatim.)
8. `Ctor_NullSecret_Throws` (`ArgumentNullException`).
Expected new test cases N >= 20.

## 7. Verification (repo `C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness`; no `git stash/reset/checkout --/clean`; retry once on MSB3027/MSB3021)

1. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj -c "Debug R24" -p:SkipAddinDeploy=true` (compiles the `PipeSecurity` arm) and `-c "Debug R25"` (the `NamedPipeServerStreamAcl` arm) -> 0 errors.
2. `dotnet build ...\src\RvtDevHarness.Core\RvtDevHarness.Core.csproj -c "Debug R24"` and `-c "Debug R25"`; `dotnet build ...\src\RvtDevHarness.Mcp\RvtDevHarness.Mcp.csproj -c Debug`; `dotnet build ...\src\RvtDevHarness.Cli\RvtDevHarness.Cli.csproj` -> clean.
3. `pwsh -File C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\run-unit-tests.ps1` -> `Failed: 0`, total = (total after WP-1.2a, report it) + N, N >= 20 (report `after - before` verbatim).
4. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\tests\RvtDevHarness.Tests.Revit\RvtDevHarness.Tests.Revit.csproj -c "Debug R24"` -> builds.
5. Red proof without git: in a scratch copy of the test file, invert the `Count == 1` ACL assertion and the `unauthorized` code assertion; both fail; discard.
6. `Select-String -Path C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Shim\PipeServer.cs -Pattern 'new NamedPipeServerStream\('` -> exactly one hit (inside the `#if NETFRAMEWORK` arm of `CreateServerStream`); `-Pattern 'PipeOptions.None\)'` -> no bare 5-arg construction left.

## 8. Boundaries and threat model

Do not touch: anything outside section 4, notably `SessionSecret.cs`, `HttpRouting.cs`, `HttpServer.cs` (1.2a, landed), `PipeClient.cs` and every CLI/Mcp file (WP-1.3), `McpServerLauncher.cs`, `Messages.cs`/`ExitCodes.cs` (WP-1.1, read-only). Siblings concurrent: WP-1.4a owns `TransactionGate.cs`, `SaveSyncGuard.cs`, `RailSnapshot.cs`, `RvtDevHarness.Shim.csproj`, `RailSnapshotTests.cs`, `TransactionGateTests.cs`; WP-1.4b owns `ImplLoader.cs`, `LoaderNet48.cs`, `LoaderAlc.cs`, `CoreHost.cs`, `LoaderNet48Tests.cs`, `LoaderAlcTests.cs`. Unexpected diffs there are theirs.

Rails (CLAUDE.md, verbatim, do not weaken): "Trust boundary (design §19.4): the core is harness code INSIDE the trust boundary ... no protocol path opens the gate or lifts the guard; impls the core invokes still go through `CommandInvoker` ... By design, core code runs **unbracketed** on transport threads" - the token check sits in the transport, before `_routeRequest`, and changes nothing about bracketing. Shim "must stay **zero-dependency** (Revit API + `RvtDevHarness.Protocol` only)... Never add a PackageReference" - `System.IO.Pipes.AccessControl`/`System.Security.*` are in-box (RS-03 shared-framework listing); net48 `PipeSecurity` is `System.Core`. "No dialogs ... anywhere in shim code". No protocol path reads, rotates or discloses the token; no new member opens the gate or lifts the guard.

Pipe-ACL decision: net48 explicit `PipeSecurity` with one `FullControl` ACE for `WindowsIdentity.GetCurrent().User`, protected; net8 `CurrentUserOnly` + `null` (runtime builds one `FullControl` ACE for `WindowsIdentity.Owner`, RS-03b s5 `NamedPipeServerStream.Windows.cs#L102-L118`). Instances/options unchanged (1, `None`).

Threat model (entry -> variant -> rule):
- Another Windows user connects to `\\.\pipe\rvtharness.<pid>`: refused by the DACL (5.1.2); client side sees `UnauthorizedAccessException`/connect failure (`PipeClient.cs:50`). Even if connected: no token -> 5.1.5e-g.
- Same-user process: may connect (trust boundary), but needs the token: op `run|query|eval|core-reload|preview|preview-clear|core.*|<unknown>|Ping` without a valid `token` -> `unauthorized` (5.1.5g); `ping` without one -> minimal body (5.1.5f). Absent, empty, number-typed, wrong, upper-case, padded, null token -> same. Token compared constant-time (`SessionSecret.FixedTimeEquals`).
- Malformed JSON / `v` too new reach a reply before auth: they disclose only a parse message or `server v2` (5.1.5c-d).
- Shim's own `Stop()` self-connect: empty line, ignored (5.1.5a).
- Pipe squatting before shim start (name is `rvtharness.<pid>`, pid is public): with N = 1 the shim's create fails and the preflight stops the pipe, logged (5.1.4) = DoS, not interception of the shim. RESIDUAL for WP-1.3: a squatter running as ANOTHER user could answer a CLI that connects and sends the token; the client should check the server's identity before sending it (API unresearched; record in the design doc's unverified register).
- Residual: net8 `CurrentUserOnly` uses the `Owner` SID. For an elevated administrator token the default owner can be the Administrators group (not verified here), which would admit any admin token and exclude a non-elevated CLI of the same user; net48 uses `User`. See G2. Pre-existing residuals unchanged: single instance means one slow/idle same-user client blocks the loop; unbounded request line (5.1.7).
- Callers: `PipeClient.ExecuteRun` (`ReloadCoreCommand.cs:97`, `RunPlumbing.cs:129`) send no token -> `unauthorized`; `PipeClient.MapErrorExitCode` (`PipeClient.cs:149-169`) has no `unauthorized` case, so it falls to the default (exit 1), and `denied` (HTTP Host/Origin rejections from 1.2a) maps to exit 5 "busy/timeout" - WP-1.3 must map `unauthorized` to exit 10 and handle `denied`. Pipe `ping` is exempt exactly like HTTP `/ping` (same minimal body); nothing in-tree needs a pipe ping: discovery uses `PipeNaming.PipeExists` + the stamp (`RevitDiscovery.cs:78-80,152-179`), and CLI pings go over HTTP (`StatusCommand.cs:95`). WP-1.3 reads `<pid>.token` from `SessionStamp.SessionDir`, puts it in `RunRequest.Token` for pipe calls and in `X-RvtHarness-Token` for HTTP.

## 9. Done
- Files changed = exactly the four section 4 paths (`git diff --stat -- <those paths>`; WP-1.2a's files unchanged by this WP).
- Verification 1-4 green, `Failed: 0`, count rises by N >= 20; verification 6 greps as stated.
- `CreateServerStream` is the only pipe constructor call, ACL readback test shows exactly one Allow ACE for the current identity (test 1), unauthorized matrix (test 2) and ping rule (test 4) pass, the router is never called for an unauthenticated request, the forwarded line carries no token (test 3).
- `ShimApp` starts the pipe only with a non-null `_secret`.
- Deferred to H1 (live, human + agent): net48 `PipeSecurity` arm on Revit 2024: connect with the CLI after WP-1.3 and without a token (`unauthorized`); read the pipe DACL (see G3) and confirm one ACE for the user; optional negative connect as another user; confirm shim.log shows no token content (`Select-String -Path "$env:LOCALAPPDATA\RvtDevHarness\logs\shim.log" -Pattern '[0-9a-f]{64}'` -> nothing).

## 10. Research gaps
- G1 UNVERIFIED (blocks, same as 1.2a G1): RS-03b compiled the ACL/pipe calls on `net48` and `net8.0-windows`; the unit project is `net8.0`. Close with the same `net8.0` probe retarget, covering `NamedPipeServerStreamAcl.Create`, `PipeOptions.CurrentUserOnly`, `PipeStream.GetAccessControl()`.
- G2 UNVERIFIED (non-blocking, residual): whether `WindowsIdentity.Owner` equals `.User` for an elevated administrator token and for a standard token (RS-03b s6). Closing it decides whether net8 should use the source-only explicit `PipeSecurity` form instead of `CurrentUserOnly`.
- G3 UNVERIFIED (H1 tooling, non-blocking): how to read the live pipe's DACL from outside Revit (`Get-Acl -LiteralPath '\\.\pipe\rvtharness.<pid>'` supported? needs `ReadPermissions` on a client stream?). Fallback if not: rely on unit test 1 for net8 and add a one-off in-Revit dogfood check (outside this WP).
- G4 non-blocking observation: the old-constructor ACE list in test 1's red proof, and test 7's reliance on first-instance semantics, are observed not quoted; engineer reports actual output verbatim.
