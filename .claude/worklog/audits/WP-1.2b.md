# Audit WP-1.2b - named-pipe current-user ACL + envelope token [sec]

**VERDICT: FAIL** - one major (F1): the spec-prescribed 4096/4096 pipe buffers bring in a response-loss regression. The engineer called it "pre-existing" (deviation 3). It is not: HEAD loses 0/300 replies and this WP loses 8% of `unauthorized` replies, 96% of minimal pings and 99.7% of terminal lines that come straight after an ack, on net8 and on net48. The auth, scrub, ACL and fail-closed work otherwise holds under every probe. The fix is one token per arm (buffers `0, 0`) and is verified below.

Auditor: Opus, 2026-11-09. Scope: unstaged `src\RvtDevHarness.Shim\PipeServer.cs`, `src\RvtDevHarness.Shim\ShimApp.cs`, `tests\RvtDevHarness.Tests.Unit\RvtDevHarness.Tests.Unit.csproj`, untracked `tests\RvtDevHarness.Tests.Unit\PipeServerAuthTests.cs`.

**Snapshot identity:** `$env:TEMP\wp12b-audit-tree` vs the real working tree, SHA-256 (first 16 hex), checked at start and again before writing. All 4 files were equal both times: PipeServer.cs `A11E9FB4E4A5DE45`, ShimApp.cs `3AEADE2541F8E94C`, unit csproj `3616F9E46DD813DB`, PipeServerAuthTests.cs `8C2194D16F5AABAB`. HEAD moved during the audit, from `eddffff` to `bbc43db` (WP-1.4c committed). WP-1.3a's CLI/Mcp files changed in the real tree. Neither touches the four WP-1.2b files.

## Findings

| id | sev | file:line | what is wrong | evidence / failure scenario | minimal fix |
|---|---|---|---|---|---|
| F1 | **major** | `src\RvtDevHarness.Shim\PipeServer.cs:85` (net48) and `:87` (net8) | The `4096, 4096` buffer sizes (spec 5.1.2: "a throughput-only change") change pipe semantics. With HEAD's default size 0, the server's `Write` returns only once the client has read the data. With 4096 the write lands in the buffer at once, and `RunLoop`'s `server.Disconnect()` (`:174-177`) then **discards unread bytes**. So any reply the client has not read yet when the server hangs up is lost. Deviation 3 ("PRE-EXISTING") is wrong: this WP introduced it. | Client shaped like the real CLI (`PipeClient.ExecuteRun`: write, then `ReadLineAsync` at once), 300 tries each. **This WP:** `unauthorized` got 276 / lost 24; minimal ping got 13 / lost 287; authed run with an immediate router got 296 / lost 4; ack+terminal with an immediate router got 1 / lost 299 (second line); reader 30 ms late: 0/50 on every path. Loss = `ReadLineAsync` returns null (EOF), i.e. CLI "The shim closed the pipe before sending a result.", exit 5, not exit 1/10. **HEAD's PipeServer, same probe:** 300/300, 300/300, 300/300, 300/300, and 50/50 even with the 30 ms late reader. **Mutant buffers `0, 0`:** every probe 0 lost; fixture 53/53. **net48 scratch** (same OS call, R24 shim): buffers 0 got 40/40, buffers 4096 got 0/40 with the reader 20 ms late. Live effect: WP-1.3a maps `unauthorized` to exit 10 and its tokenless fallback relies on getting that reply. ~8% of the time it will report exit 5 ("busy/timeout", which invites a retry). Fast `busy`/`no-core`/`version`/malformed replies are lost too. | In `CreateServerStream`, use `0, 0` in both arms: `new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.None, 0, 0, ps)` and `NamedPipeServerStreamAcl.Create(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.CurrentUserOnly, 0, 0, null)`. I compiled and ran both (net48 8-arg PipeSecurity overload with 0: DACL unchanged, `D:P(A;;0x1f019f;;;<user>)`). Optional belt and braces: `try { server.WaitForPipeDrain(); } catch (IOException) { }` before `Disconnect()` (verified: 0 lost, fixture 53/53 plus probes 55/55). Neither adds a DoS class: a client that never reads now blocks the loop exactly like HEAD's, and like a client that never sends `\n` already does today. Add the F4 test. |
| F2 | minor (pre-existing, not introduced) | `PipeServer.cs:157-193` (RunLoop), `:99-117` (preflight to loop gap) | Between `Dispose` of one instance and `CreateServerStream` of the next, the name has **no instance**. Any process (same user here; on a multi-user host any user, since an absent name has no DACL) can create the first instance with N = 1. The loop's create then throws "All pipe instances are busy" on every iteration and the catch-and-continue spins. The Start preflight covers only a squatter that is already there at Start; the gap between the preflight's dispose and the loop's first create is the same window. | P3b: a squatter thread won the name after 1-2 legit exchanges (6 ms). While it held the name: test-process CPU 1297 ms per 1 s wall, and **29,695 `ShimLog.Error` iterations in ~1 s** (mutant counter; ShimLog is a no-op in tests, so in Revit each one is a file append with a stack trace). Clients that arrive meanwhile reach the squatter. The server recovers when the squatter leaves. HEAD's loop is identical, so this is not a regression. | In RunLoop's catch, back off when the create fails (e.g. sleep 50 ms, doubling to 2 s) and log once per streak. Or, after K consecutive create failures, stop the loop with a SECURITY error (fail closed, the same rule as the preflight). Track as a carry-forward WP. A shim change, so batch it into the H1 reinstall. |
| F3 | note -> **WP-1.3a hard requirement** | client side | During an F2 squat a client that sends its token gives the token to the squatter. | P3b: the squatter read 104 bytes; `containsToken=True` (same user here, so nothing beyond reading the token file). Cross-user is possible only on a multi-user host. The DACL cannot stop it, because the squatter owns the instance. | WP-1.3a must keep `PipeOptions.CurrentUserOnly` on the client (the in-flight `PipeClient.cs:60` has it). Its tests should prove that a server owned by someone else is refused before the token is written. |
| F4 | minor (test quality) | `tests\RvtDevHarness.Tests.Unit\PipeServerAuthTests.cs:125-159` (Exchange posts its read before writing), `:87-89` (200 ms sleep in the stub router) | The fixture's client cannot observe F1. Its overlapped read is posted before the request goes out, and the ack test sleeps 200 ms before the terminal line. So the fixture proves the server *writes* the right bytes, not that a real client *receives* them. The fixture passes unchanged both with F1 present and with F1 fixed (53/53 both ways), so it would never catch a regression of F1. | 10/10 green runs as delivered; 53/53 under the `0,0` mutant as well. | Add one test that uses a CLI-shaped client (`PipeOptions.Asynchronous`, write, `Thread.Sleep(30)`, then `StreamReader.ReadLine`) for (a) a tokenless `run` -> `unauthorized`, (b) an ack followed by an immediate terminal line. Both are red under 4096 buffers and green under 0. Then remove the 200 ms sleep. |
| F5 | note | `PipeServer.cs:271-276` | `unauthorized` echoes the request `id` with no length limit. | A 4 MB id was echoed back (4,000,097 bytes, 1.4 s), unauthenticated. JSON-escaped: an injection attempt `x\",\"type\":\"result\"...` parsed back as `ErrorResponse`. The version-error path already did the same on HEAD. Same user only. | Later WP: echo `id` only if it is 128 chars or fewer (else empty), on every pre-auth error path. A request-size cap is spec 5.1.7's recorded residual. |
| F6 | note | `SessionSecret.WithoutToken` (by design) | Only a top-level `token` is scrubbed. A caller who also nests the hex (`"x":{"token":"<hex>"}`) has it forwarded and logged. | Probe: nested-only -> `unauthorized`, so no bypass. Leaks only what the caller chose to send. | Document it. No change. |
| F7 | note | `PipeServer.cs:130-131` | Double blank line in `Stop()`. | cosmetic | Delete one. |
| F8 | note (pre-existing) | `ShimApp.cs:91-96` | The startup-order comment omits the MCP-launcher stage, which runs between the stamp and the pipe (`:233-250`). It was already omitted at HEAD. The new pipe clause is accurate. | read | Optional: add "then the MCP launcher". |
| F9 | note (pre-existing) | `PipeServer.cs:220` with `WithoutToken` returning the line verbatim | A parseable request with no token is logged byte for byte, including raw CR used as JSON whitespace, which can split a Debug log line. HEAD logged the raw line too. | reasoning; Debug level, same user | Later: escape CR/LF in `RequestLogLine` output. |

## Conformance (spec + Amendments A1/A2)

- **Files:** `git diff --stat` shows PipeServer.cs (129 lines changed), ShimApp.cs (24), unit csproj (+7); total 142 insertions, 18 deletions, plus the untracked test file. Nothing else belongs to this WP. The shim csproj is untouched. The unit csproj diff is only the `Linked\PipeServer.cs` link plus a comment.
- **5.1.1** The ctor requires `SessionSecret` (`:52-58`, null -> `ArgumentNullException`). `internal bool Started` is present. OK.
- **5.1.2** `CreateServerStream` matches RS-03b row 4a verbatim apart from deviation (1): `WindowsIdentity` is disposed in a `using`. The SID is captured first, which I verified on net48 (protected, 1 ACE). OK. The buffers follow the spec, but that is F1.
- **5.1.3** RunLoop calls `CreateServerStream`. The rest of the loop is unchanged. OK.
- **5.1.4** The preflight (`:99-109`) logs a SECURITY error and returns; `Started` is set after `_thread.Start()`. `Stop()` returns early when `_thread == null`. OK.
- **5.1.5** Order is read -> empty-ignore -> log via `RequestLogLine` -> parse -> version -> `authed` -> ping split -> unauthorized -> `WithoutToken` forward. Matches the spec. Mutant M4 (auth before version) turns `TooNewProtocolVersion_AnswersVersion_BeforeAuth` red.
- **A2** `RequestLogLine` is pure, `internal static`, returns exactly the spec string, and is the ONLY request-log source. Grep: the one `ShimLog.Debug(RequestLogLine(...))` is at `:220`. The other ShimLog calls log exceptions (IO, preflight, connection) or responses. Covered by tests for top-level token, duplicate keys in 3 orders, `tok\u0065n`, unparseable lines containing the hex, string/array roots, and null.
- **5.2** ShimApp `:254-270` is quoted in the diff: `if (_secret == null) { ShimLog.Error("SECURITY: no session secret; pipe server NOT started (fail closed)."); } else { try { _pipeServer = new PipeServer(_pid, _secret, BuildPing, RouteRequest); _pipeServer.Start(); } ... }`. The startup-order comment is updated (F8 is pre-existing).
- **Step 6 greps:** `new NamedPipeServerStream\(` gives exactly 1 hit, `PipeServer.cs:85` (the `#if NETFRAMEWORK` arm). `PipeOptions.None\)` gives 0 hits.
- Not asked for by the spec: an extra test `Ctor_NullFactories_Throw`, and the ShimApp `_secret` comment tweak. Both harmless.

## Reproduced verification (snapshot, sequential, `--no-incremental`)

| command | tail |
|---|---|
| Shim `-c "Debug R24" -p:SkipAddinDeploy=true` | `Build succeeded. 0 Warning(s) 0 Error(s)` |
| Shim `-c "Debug R25" -p:SkipAddinDeploy=true` | `Build succeeded. 0 Warning(s) 0 Error(s)` |
| Core `Debug R24` / `Debug R25` | `0 Warning(s) 0 Error(s)` / `0 Warning(s) 0 Error(s)` |
| Mcp `-c Debug` | `0 Warning(s) 0 Error(s)` |
| Cli | `0 Warning(s) 0 Error(s)` |
| Tests.Revit `-c "Debug R24"` (build only) | `0 Warning(s) 0 Error(s)` |
| `scripts\run-unit-tests.ps1` run 1 | `Passed!  - Failed:     0, Passed:  1561, Skipped:     0, Total:  1561, Duration: 59 s` |
| run 2 | `Passed!  - Failed:     0, Passed:  1561, Skipped:     0, Total:  1561, Duration: 57 s` |
| fixture `PipeServerAuthTests` x10 | 10/10 `Passed!  - Failed:     0, Passed:    53, Skipped:     0, Total:    53` (596-650 ms) |

The count matches the engineer's claim: 1561 = 1508 + 53.

## Probes (all on random pipe names: the `1_900_000_000+` pid range or `rvtharness-audit-<guid>`; the live pid 27904 pipe and ports 51100/51200 were never touched)

1. **Auth matrix (P1): 255 cases, 0 bad.** 15 ops (`ping, run, query, eval, core-reload, preview, preview-clear, core.x, zzz, Ping, RUN, "", missing, 5, null`) x 17 token forms (absent, wrong, `""`, 123, `{}`, `[hex]`, null, upper-case, leading space, `hex\u0000`, nested, `"Token"`, dup good->wrong, dup wrong->good, `tok\u0065n`, escaped->plain wrong, good).
   - Unauthenticated `ping`/missing/number/null op returns exactly `{"ok":true,"v":2}`. Every other unauthenticated op returns `{"type":"error","id":"ID1","code":"unauthorized","message":"missing or invalid token","stack":null}`, with 0 router calls.
   - **Parser differential: none.** `PipeRequest.Parse` and `WithoutToken` both use `JsonCodec.Parse`, where the last duplicate key wins (`JsonCodec.cs:297` `result[key] = value`). So auth and scrub always see the same `token`. Wrong->good authenticates, and the forwarded line `{"v":2,"op":"run","id":"ID1","assemblyPath":"x.dll","fullClassName":"A.B"}` holds no `token` key and no hex. Good->wrong is refused.
   - `tok\u0065n` is decoded to `token` by both, so it authenticates and is scrubbed.
   - No response contains the hex.
2. **Framing (P1b).**
   - BOM -> `exception` ("Unexpected character '\uFEFF' at position 0").
   - Leading whitespace and CRLF -> authenticated, scrubbed.
   - Raw NUL in the JSON or after the token -> `exception`, 0 routes.
   - Two requests on one connection: only the first is handled. Unauthenticated-then-good on one connection -> `unauthorized`, 0 routes.
   - A partial line followed by close is handled at EOF: authenticated gives 1 route (the reply goes to a dead pipe, which is logged); unauthenticated gives 0.
   - `{"token":"<hex>"}` alone is treated as an authenticated full ping, because a missing op defaults to ping.
   - 4 MB id: F5. ID injection: escaped.
   - The server still serves afterwards.
   - Malformed-message echo carries at most one char or a `\uXXXX` plus a position, sent back to the sender only.
3. **ACL.**
   - net8 server handle: `O:<user>D:(A;;0x1f019f;;;<user>)`, `AreAccessRulesProtected=False` (as RS-11 Q5a says), owner = user. `me.User == me.Owner` (non-elevated).
   - Second process (pwsh, plain client without CurrentUserOnly, the old CLI shape) connected. Its client-handle readback is the same SDDL.
   - A `CurrentUserOnly` client connects.
   - **net48 scratch** (arm copied verbatim from `:75-85`): `O:<user>D:P(A;;0x1f019f;;;<user>)`, protected, 1 rule. Second-process readback is identical. A second concurrent create fails with `IOException 0x800700E7 All pipe instances are busy.` Re-create after dispose works (`CreateNewInstance` is not needed across a gap).
   - Red baseline (old ctor): `D:(A;;FR;;;WD)(A;;FR;;;AN)(A;;FA;;;SY)(A;;FA;;;BA)(A;;FA;;;<user>)`.
   - Different user: reasoned from the DACL alone. The only ACE is the user SID and there is no Everyone/AN/BA/SY, so another non-admin user's `CreateFile` is denied. An admin holding SeTakeOwnership/SeRestore remains out of scope.
   - Squatting: see F2/F3. `Start()` with an existing squatter gives `Started=false`, no throw, router never called (test 7; mutant M6, no preflight, turns it red).
   - ShimApp in that state: the stamp is already written (before the pipe), `_pipeServer` is non-null but not started, and `Stop()` logs "not started" and returns. The CLI's `PipeExists` sees the *squatter's* pipe, so the WP-1.3a `CurrentUserOnly` client is what protects the token (F3). With no squatter but an ACL failure there is no pipe, and the CLI reports exit 3 "no shim pipe" (spec 5.2).
4. **Response race:** F1. Pre-existing? **No.** HEAD is 0 lost on every path, including a reader 30 ms late. Introduced by the buffer change.
   - The real CLI is exposed: it writes, then calls `ReadLineAsync`, so every fast reply races `Disconnect`. That covers the new `unauthorized`, `version`, malformed, `busy`, and any terminal line that follows its ack within microseconds.
   - `WaitForPipeDrain` fix: verified (0 lost). DoS check: a client that never reads blocks the loop (P6: the next client gets `TimeoutException` after 2000 ms, and the server recovers when that client leaves). HEAD and buffers `0,0` behave identically, and a client that never sends `\n` already blocks the loop. No new DoS class.
   - Test workaround: F4.
5. **Lifecycle (P5).**
   - `Stop()` without `Start`: 0 ms, `Started=False`.
   - A stray empty connect from another client leaves the thread alive. Only `Stop()` sets `_stop`, so there is no protocol stop.
   - Process handles: 400 -> 403 after 200 connect/disconnect cycles (noise, no leak).
   - `Stop()`: 0 ms; thread `IsAlive=False` afterwards. A second `Stop()` is OK.
   - Null secret -> `ArgumentNullException` (test 8). `_secret == null` -> pipe never constructed (ShimApp `:254-257`).
6. **Regression/rails.**
   - Shim grep for `TaskDialog|MessageBox|InternalsVisibleTo` finds only the RibbonState comment. No PackageReference changed.
   - No gate/guard/permit member was added. The token check runs in the transport, before `_routeRequest`; bracketing is unchanged.
   - An old v1 CLI (no token) now gets `unauthorized` -> exit 1 (default map) about 92% of the time, and "closed the pipe before sending a result" -> exit 5 the other ~8% (F1). This WP *did* make the race reachable: before it, a tokenless `run` went to the UI thread and its reply came late.
7. **Mutants** (fixture only, 53 tests): M1 token check off -> **24 red**. M2 raw forward + raw log -> **18 red**. M3 old pipe ctor -> **1 red** (`CreateServerStream_Acl_IsExactlyTheCurrentUser`). These three match the engineer's counts. My own: M4 auth before version -> 1 red (`TooNewProtocolVersion_AnswersVersion_BeforeAuth`); M5 unauthenticated ping gets the full ping -> 4 red (`Ping_*Token_ReturnsOnlyOkAndV`); M6 no Start preflight -> 1 red (`Start_WhenTheNameIsAlreadyTaken_FailsClosed`).
   - Hygiene: ShimLog is never `Init`ed in the unit tests, so nothing reaches the real `%LOCALAPPDATA%\RvtDevHarness\logs`. `sessions` held only `27904.json` before and after. Pipe names are random; TearDown stops each server.

## Test quality

The tests are real. The mutants above make the right tests red, and they assert behaviour: response code/body, router call count, forwarded text, ACE list. The one gap is F4: the custom client and the 200 ms sleep hide the delivery regression. Also missing (my P1 covered it, but no fixture test does): transport-level wrong->good duplicate keys (authenticates, forwarded line clean) and `op` missing/number/null with no token (minimal ping).

## Carry-forward

- **WP-1.3a (CLI pipe client):** put the token in `RunRequest.Token` (in flight). Keep `PipeOptions.CurrentUserOnly` on the client (F3; P3b proves a squatter in the gap receives the token). Map `unauthorized` -> 10. Do not rely on getting `unauthorized` until F1 is fixed. The client reads straight after writing, which is exactly the shape that loses replies under 4096 buffers. Its tests should use a real-server, CLI-shaped exchange.
- **WP-1.7 / F2 owner:** RunLoop backoff or fail-closed after repeated create failures; cap the echoed `id` (F5); escape CR/LF in the log (F9).
- **WP-1.8 (pipe `core.*`):** the pipe forwards an authenticated `core.x` with `op=core.x` and the token stripped (P1). Unauthenticated `core.*` -> `unauthorized`, 0 routes.
- **H1 live:**
  - (a) R24 net48 arm: `shim.log` has no 64-hex match.
  - (b) A short client process calling `PipesAclExtensions.GetAccessControl` on its client handle (the pwsh one-liner in P3 works: `Add-Type -AssemblyName System.IO.Pipes.AccessControl; [System.IO.Pipes.PipesAclExtensions]::GetAccessControl($c)`) shows one protected ACE for the user.
  - (c) **R25 (net8 `CurrentUserOnly`) with Revit elevated:** the ACE/owner becomes `WindowsIdentity.Owner`, likely BUILTIN\Administrators (G2). Check whether a non-elevated CLI is refused and whether any elevated process is admitted. Also check a non-elevated CLI with `CurrentUserOnly` against an elevated R24 shim (owner = user SID).
  - (d) After F1 is fixed: a tokenless `rvtharness run` gives `unauthorized` 20/20.

## Spec quality notes

1. **5.1.2 "Buffers become 4096/4096 ... a throughput-only change" is wrong.** On Windows, out-buffer size 0 is what made `Write` wait for the client's read. That property was what kept `Disconnect` from discarding replies. RS-03b chose 4096 as a compile-verified spelling, not on behaviour. Future specs should state "buffers unchanged (0/0)" when only the ACL is meant to change.
2. 5.1.3 says "nothing else in the loop changes" and 5.1.4 says the preflight stops the spinning. In fact it covers only a squatter that is present at Start (F2). The threat-model row "Pipe squatting before shim start" understates the residual: the name is free after **every** request.
3. Spec 8 says the old-CLI outcome is "`unauthorized`, exit 1". With F1 that is probabilistic. After the fix it holds.
4. The engineer's deviation 3 should be corrected in the record: the race was introduced by this WP, not pre-existing.

## Re-audit after fix round 1 (2026-11-09)

**RE-AUDIT VERDICT: PASS** - F1 is closed on both TFMs (0 replies lost on every path, including late readers). The F2 back-off works and is bounded. The loop restructure kept the per-connection semantics. Every build is clean, the fixture is 59/59 twenty times, and the full suite is 1680 with 0 failed twice. No blocker or major remains. The new findings are minor (test quality) or notes.

Auditor: Opus, re-audit. Scope: the STAGED blobs of `src\RvtDevHarness.Shim\PipeServer.cs`, `src\RvtDevHarness.Shim\ShimApp.cs`, `tests\RvtDevHarness.Tests.Unit\RvtDevHarness.Tests.Unit.csproj`, `tests\RvtDevHarness.Tests.Unit\PipeServerAuthTests.cs`. Built and run only in `$env:TEMP\wp12b2-audit-tree`. Probes ran in `$env:TEMP\wp12b2-probe`, mutants in `$env:TEMP\wp12b2-mut`, the net48 scratch in `$env:TEMP\wp12b2-net48`.

**Snapshot identity:** all 4 snapshot files equal the staged blobs (compared with CRLF normalised), at the start and again at the end. SHA-256 of the snapshot files (first 16 hex): PipeServer.cs `D77D514C2DBF8A3C` (new), ShimApp.cs `3AEADE2541F8E94C` and unit csproj `3616F9E46DD813DB` (both unchanged since the first audit), PipeServerAuthTests.cs `2AE5A22C482A0475` (new, LF).
- HEAD moved during the audit, from `94241d3` to `5f66c8b` (WP-1.8a, WP-1.3b and worklog commits). None of those commits touches the four files.
- The unit csproj now shows `MM`. Another agent added an UNSTAGED worktree edit: two `Compile` links, `PythonHostRegistry.cs` and `PythonBridge.cs`. That edit is not part of this WP. The staged blob is still the audited one, so commit the index version only (see R7).

### Finding status (first audit F1-F9)

| id | status | evidence |
|---|---|---|
| F1 | **closed** | Both arms pass `0, 0` (`PipeServer.cs:104`, `:106`), with a comment at `:85-89`. Loss probe, CLI-shaped client (`Asynchronous\|CurrentUserOnly`, write, then `ReadLineAsync`), net8 against the snapshot: 0 ms late, 300 each: unauthorized 300/0 lost, minimal ping 300/0, authed instant router 300/0, ack+instant terminal (2nd line) 300/0. 30 ms late, 300 each: 300/0 on all four paths. 500 ms late, 40 each: 40/0 on all four. **net48:** console with the `#if NETFRAMEWORK` arm extracted verbatim from the snapshot file. SDDL `O:<user>D:P(A;;0x1f019f;;;<user>)`, protected=True, rules=1, In/OutBufferSize 0/0. At 0 ms and 30 ms late, x300, one and two lines: 300/0 each. At 500 ms late, x20: 20/0 each. net8 handle readback: `O:<user>D:(A;;0x1f019f;;;<user>)`, In/Out 0/0 (the same as the first audit). |
| F2 | **changed: mitigated; residual carried forward** | The squatter (holds the name after a legitimate exchange) was measured twice on the same server. Streak 1: 11 create attempts in 3 s (3.7/s), CPU 78 ms per 3 s. Streak 2: 12 attempts in 3 s (4.0/s), CPU 16 ms. The first audit measured ~29,695 attempts in 1 s. The instrumented ShimLog counted, per streak, exactly 1 `SECURITY: PipeServer could not create...` line, 1 ERR line and 1 log call in total during the 3 s. After the squatter left, an authed `run` was served (`no-core` from the stub router), and exactly 1 Info line was logged: `PipeServer created its pipe instance again after 12 failed attempt(s).` (streak 2: 13). A second streak logs its own single SECURITY line, so the counter resets correctly. A failure that is not a squatter (`_pipeName` set by reflection to the reserved name `anonymous`): 8 failures in 2 s, 1 SECURITY line, and `Stop()` takes 0 ms with the loop dead. The residual is no fail-closed after K failures: while a same-user squatter holds the name it still receives clients (R4). |
| F3 | carry-forward, satisfied so far | Staged `src\RvtDevHarness.Cli\PipeClient.cs:60` opens `PipeOptions.Asynchronous \| PipeOptions.CurrentUserOnly`. The test that proves a foreign-owned server is refused belongs to WP-1.3a. |
| F4 | **closed** | `CliExchange` (`PipeServerAuthTests.cs:129-183`) posts no read before the write. The stub router no longer sleeps; the only `Thread.Sleep` calls are the late-read delay (`:141`) and the test's wait helpers (`:567`, `:585`). Under 4096 buffers, all four `LateReader_*` tests went red in each of 4 runs, with 10, 12, 6 and 7 red in total. The other red tests change from run to run because the race decides them. So "8 red" is one sample of a distribution; the four `LateReader_*` tests are the deterministic part. |
| F5 | open (note, carry WP-1.7) | No change: the `id` echo is still uncapped. |
| F6 | open (note, by design) | No change. |
| F7 | **closed** | The double blank line in `Stop()` is gone (diff). |
| F8 | open (note, pre-existing) | ShimApp.cs is byte-identical to the first audit. The startup-order comment (`:89-94`) still does not mention the MCP launcher. |
| F9 | open (note, carry WP-1.7) | No change. |

### New findings

| id | sev | file:line | what | evidence | fix |
|---|---|---|---|---|---|
| R1 | minor (test quality) | `tests\RvtDevHarness.Tests.Unit\PipeServerAuthTests.cs:601-623`; `PipeServer.cs:144`, `:197` | Two mutants survive the fixture: M3 (`_stopSignal.Set()` removed) and M4 (the streak SECURITY line logged on every iteration). The Stop test asserts that `Stop()` takes under 1900 ms. During a squat, `Stop()` itself takes ~500 ms (R3) in both cases, so the assertion cannot see the signal. Nothing in the fixture can observe a log line. | Fixture 59/59 under M3 and under M4. My probe does tell them apart, by timing when the loop thread exits after the `Stop()` call (20 tries each). With the signal: 0,0,0,0,0,0,0,0,8,0,0,0,0,0,0,0,0,0,0,0 ms (max 8, mean 0.4). Under M3: 233,13,45,236,54,25,27,114,41,168,107,51,226,80,183,194,158,199,84,102 ms (min 13, max 236, mean 117). So the shipped code is correct; the gap is only in the tests. | (a) Have the Stop test measure loop-thread exit, not `Stop()` duration: expose `internal bool LoopRunning => _thread?.IsAlive == true` and assert it is false within 50 ms of `Stop()` starting (run `Stop()` on a worker thread). (b) Add an `internal int CreateFailureStreaksLogged` counter, incremented where the SECURITY line is logged. Assert it is 1 after the 1 s squat, and the end-line counter is 1 after the squatter leaves. |
| R2 | note | `PipeServerAuthTests.cs:575-578`, `:605-608` | The two squatter tests turn Inconclusive when the race is not won within 10 s. The NUnit VSTest adapter then drops them from the summary: under mutant M5 the console printed two `Skipped Squatter_...`/`Stop_During...` lines but `Skipped: 0, Total: 57`. A gate that checks only `Failed: 0` would pass a run where the F2 coverage never executed. | All 20 fixture runs and both full-suite runs reported `Total: 59` / `1680`, so in this audit both tests always ran. | When gating, assert the fixture Total is 59. Optional: retry the race once more before going Inconclusive. |
| R3 | note | `PipeServer.cs:151-156` | During a squat, the `Stop()` self-connect reaches the squatter's instance. It either connects to it (empty connect, no token, no bytes) or waits the full 500 ms on a busy instance. That is harmless: the signal has already ended the loop. | R4 probe: `Stop()` took 500 ms in 18 of 20 tries and 0 ms in 2. | None needed. |
| R4 | minor (residual of F2, carry WP-1.7) | `PipeServer.cs:182-204` | There is still no fail-closed after K consecutive failures. A same-user squatter keeps answering clients and receiving their tokens for as long as it holds the name. The DACL and the client's `CurrentUserOnly` stop only cross-user squatters. | The fixer declared this limit. The SECURITY line makes it visible in the log. | WP-1.7: after K failures (e.g. 20 at 250 ms, about 5 s), stop the loop with one SECURITY error. Or keep retrying, but surface the condition in `BuildPing`/HTTP status so the human sees it. |
| R5 | note | `PipeServer.cs:199`; `RailSnapshot.cs:219-224`; `HarnessEventHandler.cs:120,145` | `SECURITY:` prefix and tamper accounting. The prefix matches repo usage: transport fail-closed errors at `ShimApp.cs:187,194,256` and `PipeServer.cs:126` use it too. **No collision:** `RailSnapshot.SecurityLineCount` counts only that class's own `SafeError` calls; no global log line touches it. It feeds only unit tests: grep finds no reader in `src`. The tamper response is decided by `RailSnapshot.TamperCount != tamperBefore` (`HarnessEventHandler.cs:145`). `TamperCount` is incremented only when `RestoreIfChanged` actually found a rail change (`RailSnapshot.cs:197-199`). Nothing in Cli/Core/Mcp parses SECURITY lines. So a pipe-thread streak line logged during a hot-loaded run cannot be miscounted as a tamper and cannot change any response. The only effect: a human who follows the tamper message's "see rvtharness logs" may see a pipe line nearby, but its text is distinct. | grep over `src` (snapshot = HEAD for these files). | None. |
| R6 | note | `PipeServer.cs:48` | `_stopSignal` (a `ManualResetEventSlim`) is never disposed. The loop only calls `Wait(int)` and nothing reads `WaitHandle`, so no kernel handle is allocated. There is one per `PipeServer`, i.e. one per Revit session. Streak and total counters are `int` incremented every 250 ms or more, which would take ~17 years to overflow. The streak resets only on a successful create; a `_stop` during a streak exits without an end line. All correct. | Probe R6: 300 mixed connect/disconnect cycles (ping, tokenless run, empty connect) changed process handles by +1 (393 -> 394); `CreateFailures` = 0; `Stop()` 0 ms; thread dead; second `Stop()` ok; pipe gone. | None. |
| R7 | note (process) | `tests\RvtDevHarness.Tests.Unit\RvtDevHarness.Tests.Unit.csproj` | The worktree has an unstaged edit from another WP (Python bridge links). | `git status`: `MM`; the staged blob equals the audited snapshot. | When committing WP-1.2b, commit the index version. Do not `git add` the worktree csproj into this WP. |

**Not in spec:** the F2 back-off (`_stopSignal`, `_createFailures`, `CreateRetryDelayMs`, `CreateFailures`, and the RunLoop split into create-try plus `using (server)`) was not in spec WP-1.2b. It came in at the audit's recommendation, and the change stays inside the four WP files.

### Item conclusions

1. **F1 closed:** see the table. The never-reading client was compared against HEAD's PipeServer (`git show HEAD:...`, compiled as `HeadPipeServer`). The client connects, writes, never reads, and stays open:

   | server | request | second client | `Stop()` | loop alive after `Stop()` | loop ends after client close |
   |---|---|---|---|---|---|
   | snapshot | authed `run` | `TimeoutException` | 2500 ms | True | 0 ms |
   | snapshot | tokenless `run` | identical | | | |
   | snapshot | minimal `ping` | identical | | | |
   | snapshot | no newline | identical | | | |
   | HEAD | `run` | `TimeoutException` | 2500 ms | True | 0 ms |
   | HEAD | no newline | `TimeoutException` | 2501 ms | True | 0 ms |

   So the behaviour is identical to HEAD. What unblocks the loop is the client closing or exiting. `Stop()` still returns: the self-connect waits 500 ms, then `Join` gives up after 2000 ms, and the background thread outlives it, exactly like HEAD. An unauthenticated same-user client can hold the pipe this way (tokenless `run` or minimal `ping`, then never read), but that is equivalent to the no-newline hold it already had at HEAD. No new DoS class.
2. **Semantics unchanged:** the diff against the first-audited PipeServer covers only the buffers, the comment, the `_stopSignal`/back-off fields, `Stop()`'s `Set()` plus the deleted blank line, and the RunLoop split. `HandleConnection`, `RequestLogLine`, `HandleRouted`, `ReadLine` and `WriteLine` are byte-identical. In the new loop, the per-connection exception catch still wraps `WaitForConnection`, `HandleConnection` and `Disconnect`. `using (server)` disposes on every path, including exceptions and the `_stop` break. Checks:
   - The 255-case auth matrix (first audit P1) re-run against the snapshot: `P1 cases=255 bad=0`.
   - Mutant M5 (`using` removed) turns 21 tests red, so disposal is test-covered.
   - Handle probe: +1 over 300 cycles.
   - Stop self-connect: `Stop()` takes 0 ms and the pipe is gone afterwards.
3. **F2 back-off:** see the F2 row, R1 and R3-R5. `Stop()` during a streak, 20 tries:
   - The `Stop()` call itself took 0 ms in 2 tries, 500-511 ms in 18 (self-connect against the squatter).
   - The loop thread exited 0-8 ms after the call (mean 0.4), against 13-236 ms (mean 117) with the signal removed. This is the signal, not a sleep.
4. **Tests:** mutants against the fixture (59 tests):

   | mutant | red | note |
   |---|---|---|
   | M1 4096 on both arms | 10, 12, 6, 7 | the four `LateReader_*` red every time |
   | M2 delay 0 | 1 | `Squatter_InTheGap_...` |
   | M3 no `_stopSignal.Set()` | 0 | R1 |
   | M4 streak log on every iteration | 0 | R1 |
   | M5 `using (server)` removed | 21 | squatter tests Inconclusive; summary `Total: 57` |
   | M6 4096 on the net48 arm only | 0 | the net8 unit tests compile only the `#else` arm; net48 is covered only by my scratch console and H1 live (a) / (d) |

   Flakiness: fixture x20, every run `Passed!  - Failed:     0, Passed:    59, Skipped:     0, Total:    59`. Full suite x2 green. No Inconclusive in any run.

   Hygiene: the squatter tests use the fixture's random `1_900_000_000+` pid name, dispose the squatter (`using`), and join the racer thread. No real pipe name is touched. `sessions` held only `27904.json` before and after. One `testhost.exe` (pid 13884) runs from the REAL repo's `tests\...\bin`. It started 23:42 and belongs to another agent; I left it alone.
5. **Verification:** tails below.
6. **F1-F9 status:** see the table.

### Reproduced verification (snapshot `$env:TEMP\wp12b2-audit-tree`, sequential, `--no-incremental`)

| command | tail |
|---|---|
| Shim `-c "Debug R24" -p:SkipAddinDeploy=true` | `0 Warning(s)` `0 Error(s)` exit 0 |
| Shim `-c "Debug R25" -p:SkipAddinDeploy=true` | `0 Warning(s)` `0 Error(s)` exit 0 |
| Core `-c "Debug R24"` | `0 Warning(s)` `0 Error(s)` exit 0 |
| Core `-c "Debug R25"` | `0 Warning(s)` `0 Error(s)` exit 0 |
| Mcp `-c Debug` | `0 Warning(s)` `0 Error(s)` exit 0 |
| Cli | `0 Warning(s)` `0 Error(s)` exit 0 |
| Tests.Revit `-c "Debug R24"` (build only) | `0 Warning(s)` `0 Error(s)` exit 0 |
| Unit `-c Debug` build | `0 Warning(s)` `0 Error(s)` |
| fixture `PipeServerAuthTests` | `Passed!  - Failed:     0, Passed:    59, Skipped:     0, Total:    59, Duration: 2 s - RvtDevHarness.Tests.Unit.dll (net8.0)` (and x20 identical) |
| `scripts\run-unit-tests.ps1` run 1 | `Passed!  - Failed:     0, Passed:  1679, Skipped:     1, Total:  1680, Duration: 1 m 2 s - RvtDevHarness.Tests.Unit.dll (net8.0)` |
| run 2 | `Passed!  - Failed:     0, Passed:  1679, Skipped:     1, Total:  1680, Duration: 1 m - RvtDevHarness.Tests.Unit.dll (net8.0)` |

**The total, explained:** 1680 matches the fixer's claim.
- The snapshot holds HEAD `94241d3` plus every staged WP (WP-1.2b, plus WP-1.3a's CLI/Mcp/Protocol/Core tests).
- `PipeServerAuthTests` contributes 59: the first audit's 53 plus the 6 new tests.
- Against the first audit's 1561 (taken at `eddffff`/`bbc43db`), the other +113 come from the WP-1.4c/1.4d commits and the staged WP-1.3a tests, for example `SessionTokenTests` 45. That split is arithmetic only; I did not verify it test by test.
- The one Skipped is `Resolve_LinkedTokenFile_IsRefused`: "Cannot create a symbolic link without privilege on this machine (IOException)". That is an environment skip in the session-token tests, not this WP.

### Updated carry-forward

- **WP-1.7:**
  - R4: fail-closed or a status flag after K consecutive create failures.
  - F5: cap the echoed `id` on every pre-auth error path.
  - F9: escape CR/LF in `RequestLogLine` output.
  - R1: make the back-off observable to tests (loop-exit and streak-log counters).
- **WP-1.8b (pipe `core.*`):** unchanged. An authenticated `core.x` is forwarded with `op=core.x` and the token stripped; an unauthenticated `core.*` gets `unauthorized` with 0 routes (P1 re-run: 0 bad).
- **WP-1.3a:** F3 is satisfied in the staged `PipeClient.cs:60` (`CurrentUserOnly`). Its own test still has to prove that a foreign-owned server is refused.
- **H1 live** (shim reinstall with Revit closed, human restart):
  - (a) R24: `shim.log` has no 64-hex match.
  - (b) Client-handle ACL readback: one protected ACE for the user.
  - (c) R25 elevated or non-elevated owner checks (unchanged from the first audit).
  - (d) Tokenless `rvtharness run` gives `unauthorized` 20/20, on R24 AND R25. This now also covers the net48 `0, 0` arm, which no unit test compiles.
  - (e) New: during a normal session, `shim.log` holds no `SECURITY: PipeServer could not create` line. If one appears, a pipe instance was lost to a squatter, or the create failed; report it.

### Spec quality notes (re-audit)

1. The fix round added the F2 back-off without a spec amendment. Record it as Amendment A3 to WP-1.2b, or as an audit-driven deviation, so WP-1.7 starts from the right baseline: back-off at 250 ms, one SECURITY line per streak, no fail-closed.
2. Mutant counts that depend on races, like "8 red", should be reported as the deterministic subset (the four `LateReader_*` tests) plus a range.
