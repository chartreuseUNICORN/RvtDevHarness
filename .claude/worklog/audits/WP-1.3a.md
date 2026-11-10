VERDICT: PASS (re-audit 2026-11-10: F1/F2/F4/F5-M6/F8 closed, minors R1-R3 open; first audit FAIL: 1 major, the CLI's HttpClient honoured HTTP_PROXY so the token header went to the proxy)

# Audit WP-1.3a: CLI token on pipe and HTTP, exit 10/11, minimal ping [sec]

Auditor: fresh-context adversarial pass, 2026-11-09. Inputs: spec `.claude\worklog\wp\WP-1.3a.md` (no Amendment block), staged change set on `feat/kernel-v3` (HEAD bbc43db). All builds, tests, mutants and probes ran in frozen copies under `$env:TEMP` (`wp13a-audit-tree` and the probe/mutant copy `wp13a-probe-tree`). The only write to the real repo is this file.

## Snapshot identity

`git ls-files -s` (staged blobs) compared with `git hash-object` on the snapshot files:

| File | staged blob | snapshot, filtered (autocrlf=true) | raw bytes |
|---|---|---|---|
| src/RvtDevHarness.Cli/SessionToken.cs | 8fe38558 | 8fe38558 | 8fe38558 |
| src/RvtDevHarness.Cli/PipeClient.cs | 2d167d68 | 2d167d68 | b7723186 (CRLF) |
| src/RvtDevHarness.Cli/HttpTransport.cs | 39312f49 | 39312f49 | f5d05840 (CRLF) |
| tests/.../SessionTokenTests.cs | 6206abf0 | 6206abf0 | 6206abf0 |
| tests/.../PipeClientTests.cs | b870c1c7 | b870c1c7 | b870c1c7 |
| tests/.../HttpTransportTests.cs | 1a841e35 | 1a841e35 | e5eb5b57 (CRLF) |

All six match. The three raw-byte differences are CRLF line endings only (`git hash-object` with the autocrlf filter matches). `git diff --cached --stat`: exactly the six files, `6 files changed, 1433 insertions(+), 8 deletions(-)`. Protocol, Shim, the unit csproj, `IHttpTransport`, `TestFakes.cs` and `FakeShimServer.cs` are untouched by this WP.

## Findings

| id | sev | file:line | what | evidence / failure scenario | suggested fix |
|---|---|---|---|---|---|
| F1 | **major** | `src\RvtDevHarness.Cli\HttpTransport.cs:~236` `CreateClient` (`new HttpClient { Timeout = timeout }`) | The default handler uses `HttpClient.DefaultProxy`, which honours `HTTP_PROXY`/`HTTPS_PROXY` and does NOT bypass `127.0.0.1`. Every `query`/`eval`/`preview`/`preview-clear`/`status`/`reload-core` ping therefore sends the `X-RvtHarness-Token` header in plaintext to the configured proxy. That proxy can be a remote corporate proxy, a logging proxy, or a local proxy owned by another user. The spec's threat-model line "HTTP is plaintext loopback; sniffing needs an admin-level process" is false whenever a proxy is configured. Before this WP no secret was sent, so the WP introduced the disclosure. It is also a functional break: with a proxy set, every HTTP verb fails. | Probe console (`wp13a-probe-tree\proxyprobe`) set `HTTP_PROXY=http://127.0.0.1:<p>` in-process and ran `HttpTransport.Execute(<other port>, "/query", ...)` with an env token. Output, verbatim: `PROXYPROBE exit=5 proxy-contacted url=http://127.0.0.1:59254/query header=TOKEN problem=Malformed response from the shim's HTTP listener: Unexpected end of input at position 0.` So the proxy received the absolute loopback URL and the token header. Another Windows user who can read that proxy's logs and reach this machine's loopback gets past the one control meant to stop other users (threat-model row 1). | In `CreateClient`: `return new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = timeout };` (the repo's own HTTP tests already use `UseProxy = false`, `HttpRoutingTests.cs:697`). Add a test that pins it (for example, an internal handler factory asserted to have `UseProxy == false` and `AllowAutoRedirect == false`, or a child-process test with `HTTP_PROXY` pointing at a capture listener that must stay uncontacted) and amend spec 5.3.5, which froze `CreateClient`. |
| F2 | minor | `HttpTransport.cs` `CreateClient` (same line) | Auto-redirect is on, so a 3xx from the listener re-sends the custom token header to the `Location` target, which may be any host. | `Probe_RedirectForwardsHeader`: listener A answered 307 to listener B. Output: `PROBE redirect: exit=0 redirectedTargetGotHeader=True seen=TOKEN`. Only the peer that already received the token can redirect, so this adds no new party today; it is defence in depth. | Same one-line fix as F1 (`AllowAutoRedirect = false`). |
| F3 | minor (pre-existing server root cause; new critical path) | client `PipeClient.cs:71-98` (read issued after write); server `src\RvtDevHarness.Shim\PipeServer.cs:170-176,364-369` (`Disconnect()` with no `WaitForPipeDrain`; also at HEAD `PipeServer.cs:112`) | The server writes its one-line reply and immediately calls `DisconnectNamedPipe`, which discards unread data. When that wins the race, the CLI reports exit 5 "The shim closed the pipe before sending a result." instead of exit 10 plus the lockstep message, or instead of the real result. The `unauthorized` reply is always immediate, so a 1.3a user who hits this race gets no actionable text. | Real `PipeServer` against real `PipeClient`, pipe `rvtharness.<9-digit pid>`, 100 runs per mode: `good: routes=100 hist=1:no-core x98 \| 5:The shim closed the pipe before sending a result. x2`; `bad: hist=10:unauthorized x99 \| 5:... x1`; `none: hist=5:... x2 \| 10:unauthorized x98`. `PipeServerAuthTests.cs:118-124` documents the same race and works around it in the test client. | Shim (WP-1.2b owner, needs a restart cycle): `server.WaitForPipeDrain()` (try/catch IOException) before `Disconnect()`. Optional client mitigation in this WP: start `reader.ReadLineAsync()` before `pipe.Write`. |
| F4 | minor | `PipeClient.cs:184-196` `Annotate`, `case ErrorResponse` in both transports | The `version` message and every un-annotated code (`exception`, `denied`, ...) pass the server's text through verbatim. A peer that echoes the request line puts the envelope token into `Error.Message`, which reaches stdout, `--json` output and MCP tool results. Spec rule 5.1.8 says the token is never in a message. | Fake pipe servers that echo the received line: `PROBE echo pipe exception: exit=1 leaks=True text=echo {"v":2,"op":"run","id":"","token":"<TOKEN>",...` and `PROBE echo pipe version: exit=7 leaks=True`. A non-JSON echo is not reflected (`Malformed response from the shim: Response missing 'type'.`), and an HTTP HTML echo is not reflected (`Unexpected character '<' at position 0.`). The real shim's texts are constant ("missing or invalid token", "server v2", `PipeServer.cs:239,275`), so only a peer that already holds the token can cause this. | In `Annotate`, when `l.Token != null`, replace occurrences of `l.Token` in `e.Message` with `<redacted>` for every code. Add a no-leak test using an echo server. |
| F5 | note | tests | Three mutants survive: removing `PipeOptions.CurrentUserOnly` (M4), removing the ReparsePoint refusal (M7; the only covering test is skipped on this machine), and moving the token restore out of `finally` (M6). The client half of the different-user-squatter control is not test-protected. | Mutant table below. | Pin `CurrentUserOnly` (for example, a pipe-options factory method asserted by a test), and run the symlink test in CI with Developer Mode enabled. |
| F6 | note | `SessionToken.cs:150-195` (spec 5.1.5/5.1.6) | The env token is sent to ANY `--port` that no single stamp advertises and to any custom `--pipe` name. The pipe is protected by `CurrentUserOnly`. HTTP has no peer identity check, so a DIFFERENT-user process listening on a loopback port the CLI is pointed at receives the env token. The spec's residual analysis covers only the same-user case. | By design per the spec. URL construction is `BaseUrl(port) => $"http://127.0.0.1:{port}/"` (`HttpTransport.cs:240`), with `port` an `int`, so the host cannot be redirected (apart from F1/F2). | Spec decision. Record it in the threat model. Option: send the env token over HTTP only when a stamp vouches for the port. |
| F7 | note | `SessionToken.cs:211-273` | A hard link, or a `sessions` directory that is itself a junction, is accepted. A grow-after-length-check TOCTOU reads the first 64 bytes. All of these need write access to the user's `%LOCALAPPDATA%`, which means the same user, who is inside the trust boundary. | `PROBE hardlink created=True: source=file tokenSet=True`; `PROBE junction-dir exit=0: source=file tokenSet=True`; directory-as-file gives "not found"; exclusive lock gives `could not be read (IOException)`; a symlink cannot be created unprivileged (`IOException`). | Accept. |
| F8 | note | `HttpTransport.cs:202-233` `IsMinimalPing` | Accepts extra keys (per the spec), truncates `v:2.9` to 2 ("same version"), and overflows `1e30` to `v-9223372036854775808` in the text. Cosmetic only. It cannot match a full ping, which always has `type`. | Probe matrix in Probes item 5. | Optional: require an integral `v` in the int range. |
| F9 | note | `PipeClient.cs:48-51` vs `HttpTransport.cs:183-188` | Deviation 3 asymmetry. The pipe sends any non-null caller token, while HTTP drops a non-hex one. No production code sets `request.Token` (grep over `src`: only the transports and `Messages.cs` parse). The pipe value is JSON-escaped and compared in constant time, so this is not exploitable, only inconsistent. | grep | Optional: apply `CallerLookup` on the pipe too. |
| F10 | note | `SessionToken.cs:69-70` | `[0-9]{1,9}` gives a 10-digit pid (at most 2^31-1 parses) no file token. Windows pids are DWORDs but never that large in practice. My first probe used 1.9e9 pids (the `PipeServerAuthTests` convention) and fell back to env/none for that reason. | probe | Accept, or use `{1,10}` with `int.TryParse`. |

No blockers. F1 is the only major.

## Spec conformance (section 5)

- 5.1 `SessionToken`/`TokenLookup`: all members present with the specified signatures. Resolve order is file then env. The file step order is exists, reparse, length == 64, `FileShare.ReadWrite|Delete` read of exactly 64 bytes, then `IsWellFormed`. Problems name the path or the exception type name, never the content. The env step's "(ignored)" note and the "none" text match. `ForPipe` regex `^rvtharness\.(?<p>[0-9]{1,9})\z` uses `NumberStyles.None`. `ForPort` handles port <= 0, the IO/UA catch, and the unique-match rule with the "no unique session stamp advertises port N" prefix. `UnauthorizedMessage` and `VersionHint` match the spec text exactly. Conforms.
- 5.2 `PipeClient`: caller-or-lookup, set and restore in `finally`, the 4-arg constructor with `Asynchronous | CurrentUserOnly`, the widened connect catch keeping exit 3, `Annotate` (unauthorized replaces the message, version appends), `MapErrorExitCode` +10/+11 above `default` with `denied` still 5, and the comment line added. Conforms.
- 5.3 `HttpTransport`: `SendAsync` plus the header on ping and execute, the body encoded with the token null, minimal-ping text exact, `Annotate` before mapping, interface/ctor/`Describe` unchanged. Deviation 3 (non-hex caller token not sent) is extra hardening and acceptable. Conforms, apart from F1, which the spec itself froze.
- Section 9 Done: unauthorized 10, py-host-unavailable 11, denied 5 (tests and probe). Both transports carry the token (Pipe test 2, Http test 1, and the real-server probes). No source means no field or header. File beats env. Malformed content never leaks. The minimal-ping text is pinned. The `GetNamedPipeServerProcessId` grep returns nothing.
- Deviation 1 (`Is.EqualTo` to `Does.StartWith("bad protocol version")`) is a fair replacement. The shim's text must still lead, and the appended hint is pinned separately by `Execute_VersionError_AppendsHint` and by `VersionReject_MessageCarriesLockstepHint` (`StartWith("unsupported protocol version")` plus "lockstep" plus "protocol v2"). No regression is hidden.
- Deviation 2 (symlink test ignored) is reproduced: `Skipped Resolve_LinkedTokenFile_IsRefused` with "(IOException)". Deviation 4 (no `rvtharness.<pid>` wire test) is covered by my real-`PipeServer` probe below. Deviation 5 (extra tests) is fine.

## Reproduced verification (snapshot, one at a time, `--no-incremental`)

| Command | Tail |
|---|---|
| `dotnet build src\RvtDevHarness.Cli\RvtDevHarness.Cli.csproj --no-incremental` | `0 Warning(s)` / `0 Error(s)` |
| `dotnet build src\RvtDevHarness.Mcp\RvtDevHarness.Mcp.csproj -c Debug --no-incremental` | `0 Warning(s)` / `0 Error(s)` |
| `dotnet build src\RvtDevHarness.Shim\... -c "Debug R24" -p:SkipAddinDeploy=true --no-incremental` | `0 Warning(s)` / `0 Error(s)` |
| same `-c "Debug R25"` | `0 Warning(s)` / `0 Error(s)` |
| `dotnet build src\RvtDevHarness.Core\... -c "Debug R24" --no-incremental` | `0 Warning(s)` / `0 Error(s)` |
| same `-c "Debug R25"` | `0 Warning(s)` / `0 Error(s)` |
| `dotnet build tests\RvtDevHarness.Tests.Revit\... -c "Debug R24" --no-incremental` (build only) | `0 Warning(s)` / `0 Error(s)` |
| `pwsh -File scripts\run-unit-tests.ps1`, run 1 | `Passed!  - Failed:     0, Passed:  1644, Skipped:     1, Total:  1645, Duration: 1 m 1 s - RvtDevHarness.Tests.Unit.dll (net8.0)` |
| run 2 | `Passed!  - Failed:     0, Passed:  1636, Skipped:     9, Total:  1645, Duration: 1 m - RvtDevHarness.Tests.Unit.dll (net8.0)`. The 8 extra skips are all `HttpRoutingTests` (WP-1.2a fixture): "No free loopback port could be bound for HttpServer on this machine." This is an environmental port flake, not this WP. |
| run 3 | `Passed!  - Failed:     0, Passed:  1644, Skipped:     1, Total:  1645, Duration: 1 m 1 s - RvtDevHarness.Tests.Unit.dll (net8.0)` |
| three fixtures x5 (`SessionTokenTests\|PipeClientTests\|HttpTransportTests`) | 5/5 `Passed!  - Failed:     0, Passed:   107, Skipped:     1, Total:   108` |

New-case count: the fixtures have 108 cases now. `PipeClientTests` plus `HttpTransportTests` at HEAD have 11 + 13 = 24 `[Test]/[TestCase]` attributes, so N = 84 and T0 = 1645 - 84 = 1561, which matches the engineer's claim (N >= 45 holds).
`%LOCALAPPDATA%\RvtDevHarness\sessions` (names only) was `27904.json` before and after every run, unchanged. No `rvt-st-*` temp directory was left behind. (My own probe left one `rvt-audit-*` directory, a junction case, which I removed.)
Grep criteria: `Select-String src\RvtDevHarness.Cli\*.cs -Pattern Token` hits `SessionToken.cs` 41, `PipeClient.cs` 16, `HttpTransport.cs` 19, and `Program.cs` 1. The `Program.cs` hit is pre-existing ("Any other token is an unknown-argument error.", identical at HEAD). No `Console.`/`env.Out`/`env.Error` line touches `.Token`. `GetNamedPipeServerProcessId` returns 0 hits.

## Probes (attack items 1-8)

Probe fixture `AuditProbeTests` ran in the probe copy of the unit project. It used temp session directories, `EnvOverride`, random `rvtharness-test-<guid>` names or `rvtharness.<9-digit pid>`, and ports 52000-59999. It never touched the live pipe or ports 51000-51300.

1. **Token leakage.** On success, 401, minimal ping, connect failure, malformed reply and the caller non-hex token, no returned string contains the token. Checked by the real-server probes (`leak=False`) and by the engineer's `NoLeak`/no-leak tests. The caller's `request.Token` is restored on both transports (`restored=True` for the non-hex caller case; tests cover the hex case). The HTTP body never carries the token (`body-has-token=False body-has-hex=False`). Headers are not in `Describe(ex)` because only `inner.Message` of a transport exception is used, and a header FormatException cannot occur because tokens are hex-validated. Leaks found: F1 (proxy) and F4 (an echoing peer through non-annotated codes and the version text). The CLI has no log writer. MCP results carry stdout, so F4 would also reach a tool result.
2. **File strictness.** Length 0/63/65, 64+newline, BOM, upper case, non-hex and a 4 MiB file are all malformed (tests). Directory in place of the file gives "not found". An exclusive lock gives "could not be read (IOException)". A NUL-padded file gives none. Env with a leading space is ignored with the note. Hard link and junctioned directory are accepted (F7). A symlink cannot be created unprivileged. pid <= 0 skips the file (test `Resolve_NonPositivePid_SkipsTheFile`, `rvtharness.0` row). Only a pid parsed from `rvtharness.<pid>` or from the single stamp naming the port selects a file. ForPipe: `rvtharness.17` gives file; `RVTHARNESS.17`, Arabic-Indic digits, a trailing space, `\\.\pipe\rvtharness.17`, `\n` and `..\` give none; `rvtharness.017` gives file for pid 17 (harmless). ForPort: two stamps on one port give no file token; `httpPort 0` gives none.
3. **Wrong party.** URL host is fixed (`http://127.0.0.1:{int}/`), so a non-loopback host is impossible except via proxy (F1) or redirect (F2). The pipe uses `CurrentUserOnly` on the only connect path (`PipeClient.cs:60`). Against a server whose DACL grants only LocalSystem: `PROBE dacl: exit=3 problem=Could not connect to pipe '...': Access to the path is denied.`, and the raw client threw `System.UnauthorizedAccessException`. The owner-mismatch path could not be provoked without elevation. The .NET 8 source (`NamedPipeClientStream.Windows.cs:136-149`, release/8.0) compares the pipe OWNER with `WindowsIdentity.GetCurrent().Owner` and throws `UnauthorizedAccessException` (`UnauthorizedAccess_NotOwnedByCurrentUser`), which the widened catch turns into exit 3. On this machine `User == Owner` and the session is not elevated. The env-fallback breadth is F6.
4. **Exit codes.** Unauthorized gives 10 and py-host-unavailable gives 11 on both transports (tests and real servers). Denied gives 5. Unknown codes give 1 (unchanged `default`). Protocol is untouched, so `ExitCodes` is not renumbered. `Annotate` touches only `unauthorized` and `version`, and the hint texts are constants with no token.
5. **Minimal ping.** `{"ok":true,"v":2}`, whitespace and reordered keys, and extra keys give true. `v:"2"`, `ok:false`, a missing `v`, a body with `type`, `[1]` and an empty body give false. Fractional and overflow cases are F8. Against the real `HttpServer`: no token gives `The shim on port 56431 answered /ping with the minimal unauthenticated reply (protocol v2): it did not accept the session token. Token source: none - no token was sent. ...`, and the correct token gives a full ping (`pid=7`). They cannot be confused.
6. **Wire compatibility (real shim classes).** Real `HttpServer` (link-compiled, real `HttpRouting.Evaluate`): no token gives `exit=10 code=unauthorized` with the lockstep text and `routes=0`. A wrong file token gives exit 10 and `routes=0`. The correct file token gives `exit=0 ok=True routes=1`, with the forwarded body free of the token. Env fallback gives exit 0. The header name equals `SessionSecret.HeaderName` (pin test), and the value passes the exact compare (routes reached). Real `PipeServer` on `rvtharness.<pid>` with the `<pid>.token` file: correct gives the route reached with `fwd-has-token=False`; wrong or absent gives exit 10 with `Token source: file` / `none - ... not found`. The 1-2% disconnect race is F3.
7. **Test quality.** Mutants on the three fixtures (net8):

   | mutant | result |
   |---|---|
   | M1 drop `unauthorized`->10 | red 5 (incl. `MapErrorExitCode_Rows("unauthorized",10)`, both end-to-end 401 tests) |
   | M2 no header in `Execute` | red 5 |
   | M3 `IsMinimalPing` always false | red 4 |
   | M4 remove `CurrentUserOnly` | **0 red** (F5) |
   | M5 length check `!=` -> `<` | red 2 (Long65, TrailingNewline) |
   | M6 token restore not in `finally` | **0 red** (F5; `Encode` has no realistic throw) |
   | M7 remove ReparsePoint check | **0 red** (F5; only covering test is skipped) |
   | M8 HTTP body carries token | red 3 |

   The engineer's A/B/C mutants are not defined in the report, so their counts (14/7/2) could not be reproduced exactly. M1/M2/M3 are the closest analogs, and each is red. The spec's red proof (step 6: unauthorized row inverted, `_lastTokenValues` assertion inverted) is equivalent to M1/M2. Isolation: every fixture sets `SessionStamp.BaseDirOverride` and `EnvOverride`. Nothing touched real `%LOCALAPPDATA%` (listing unchanged) or the real `RVTHARNESS_TOKEN`. HTTP tests use the pre-existing 55210-55260 range. `SessionTokenTests` uses port number 51111 in stamps only (no socket). Pipes use `rvtharness-test-<guid>`.
8. **Verification.** See the table above. Every leg is green.

## Carry-forward

- **WP-1.3b**: MCP tool results carry CLI stdout, so F4 (an echoed token in error text) would surface in `structuredContent`. Add the 1.3b grep/no-leak proof against an echoing fake as well as the real shim. `status` stays exit 0 on a minimal (unauthenticated) ping per spec 5.3.2 DECISION, and the `httpPingProblem` text is the only signal. 1.3b's SKILL.md row must say this and must document exit 10/11.
- **WP-1.3c**: the bridge and `McpClientUpstream`/`SessionLocator` must reuse `SessionToken.Resolve` (strict read, file before env) rather than a second reader, and every `HttpClient` they create must set `UseProxy = false, AllowAutoRedirect = false` (F1/F2 apply equally to a Bearer header). `McpServerLauncher` puts the token only in the child env, never in argv.
- **Shim / WP-1.2b owner**: F3, `WaitForPipeDrain` before `Disconnect` in `PipeServer.RunLoop`. Needs a restart cycle.
- **H1 live checks** (in addition to spec section 9): (a) `CurrentUserOnly` matrix, from the .NET source (owner vs `WindowsIdentity.Owner`). R24 (net48 shim sets the owner to the user SID) with an elevated CLI is expected to be REFUSED (CLI owner = Administrators), giving exit 3. R25 (net8 server `CurrentUserOnly`, owner = server's `Owner`) with elevated Revit and a non-elevated CLI is expected to be REFUSED. Non-elevated on both sides is expected to connect. Record the observed results. (b) Run `status`/`query` with `HTTP_PROXY` set in the shell (after the F1 fix) and confirm direct loopback. (c) `run`/`reload-core` x20 against the real shim with a renamed token file: count exit 10 vs exit 5 (F3 rate across processes).

## Spec quality notes

- 5.3.5 froze `CreateClient`, and the threat model claims "HTTP is plaintext loopback; sniffing needs an admin-level process". Both are wrong under an env proxy (F1). Any spec that adds a secret to an `HttpClient` request must also set the handler (`UseProxy=false`, `AllowAutoRedirect=false`).
- The residual for HTTP "token to the wrong peer" considers only same-user listeners. The env-fallback rule (5.1.6, zero stamps -> env) also sends the token to a different-user listener on an unvouched port (F6). Say so, or restrict env to stamp-vouched ports.
- The spec did not ask for an echo-scrub of server text (F4). Rule 5.1.8 ("never in any message") is only guaranteed if the server is trusted. State that assumption or add the scrub.
- Spec section 6 test 10 relies on `File.CreateSymbolicLink`, which cannot run unprivileged, so the link-refusal rule (5.1.2b) has no executing test on a standard dev box. Prefer a test seam (inject `FileAttributes`) or a Developer-Mode CI leg.
- The `PipeServerAuthTests` convention of 10-digit pids (1.9e9+) does not combine with the 1.3a `{1,9}` regex. A future wire test copying that convention silently tests the env path (F10).
- Verification step 6 ("invert ... in a scratch copy") does not name the mutants. The engineer's "A/B/C" counts are therefore unreproducible. Ask engineers to state each mutant as a described diff.

## Re-audit (2026-11-10, after fix round)

**RE-AUDIT VERDICT: PASS.** F1 (proxy) and F2 (redirect) are closed. A separate-process probe with `HTTP_PROXY`/`http_proxy`/`ALL_PROXY` set got 0 proxy connections, and a default `HttpClient` in the same process reached the proxy (positive control). 301/302/303/307/308 led to 0 follow-ups. F4 is closed for literal and case-variant echoes on every code. F5/M6 and F8 are closed. Every build is clean. The three fixtures gave 153 (152 passed, 1 skipped) five times out of five, and the full suite gave 1784 with 0 failed twice. No blocker or major remains. The new findings are minor: an unvalidated pipe caller token can now corrupt replies through `Redact`, but no production code sets a caller token; one admitted residual, a \u-escaped echo in shapes that only the raw scrub covers, confirmed by probe; and one admitted test hole, M8. The rest are notes.

Auditor: Opus, re-audit, fresh context. Scope: the STAGED blobs of the six WP files. Built and run only in `$env:TEMP\wp13a-reaudit-tree`. Probes ran in `$env:TEMP\wp13a-reaudit-probe`, a separate net8 console that references the snapshot-built `rvtharness.dll`. Mutants ran in `$env:TEMP\wp13a-reaudit-mut`. The only write to the real repo is this section and the first line of this file.

**Snapshot identity:** all six snapshot files equal the staged blobs at the start and again at the end (`git hash-object --path=<f>`, autocrlf filter):

| File | staged blob | snapshot (filtered) | raw bytes |
|---|---|---|---|
| src/RvtDevHarness.Cli/SessionToken.cs | 8fe38558 (unchanged since the first audit) | 8fe38558 | 8fe38558 |
| src/RvtDevHarness.Cli/PipeClient.cs | 4049c3c0 (was 2d167d68) | 4049c3c0 | 0d30a87e (CRLF) |
| src/RvtDevHarness.Cli/HttpTransport.cs | 75305a66 (was 39312f49) | 75305a66 | 53e875f9 (CRLF) |
| tests/.../SessionTokenTests.cs | 6206abf0 (unchanged) | 6206abf0 | 6206abf0 |
| tests/.../PipeClientTests.cs | a1d1bd6f (was b870c1c7) | a1d1bd6f | a1d1bd6f |
| tests/.../HttpTransportTests.cs | 97dec4bf (was 1a841e35) | 97dec4bf | 78cbc220 (CRLF) |

- The six WP-1.7 files in the snapshot (`ShimLog.cs`, `HarnessEventHandler.cs`, `PipeServer.cs`, `HttpServer.cs`, `ShimLogTests.cs`, `HttpRoutingTests.cs`) equal `HEAD` c0384ae.
- `git diff --cached --stat` over the six paths: `6 files changed, 2307 insertions(+), 16 deletions(-)`.
- The fix-round delta from the first-audit blobs is confined to `PipeClient.cs`, `HttpTransport.cs` and the two test files (blob-to-blob diff). For `HttpTransport.cs` it is exactly: the handler, the scrubs, and the `IsMinimalPing` range guards.
- During the audit HEAD moved from c0384ae to 38cb763 (`97cf021` WP-1.5a and its worklog commit). Neither touches the six files.
- The working tree also holds foreign edits that are not part of this WP: an unstaged `src/RvtDevHarness.Cli/CliEnvironment.cs` (WP-1.3c-i child-env scrub), plus newly staged WP-1.7/WP-1.4e shim files. Commit only the six index blobs for this WP.

### Finding status (first audit F1-F10)

| id | status | evidence |
|---|---|---|
| F1 | **closed** | `HttpTransport.CreateHandler()` (`HttpTransport.cs:251-254`) returns `HttpClientHandler { UseProxy = false, AllowAutoRedirect = false }`. `CreateClient` (`:256-268`) is the only `HttpClient`/handler construction in `src\RvtDevHarness.Cli` (grep for `new HttpClient\|HttpClientHandler\|SocketsHttpHandler\|WebRequest\|WebClient`: these two lines only). **Separate-process probe**, `Probe.exe proxy`, child env `HTTP_PROXY=http_proxy=ALL_PROXY=http://127.0.0.1:55402`, `RVTHARNESS_TOKEN=<fake hex>`, session dir redirected to an empty temp dir: `PING result=True problem=null targetContacts=1 targetToken=True proxyContacts=0 proxyToken=False`; `EXEC exit=0 tp=null targetContacts=2 targetToken=True proxyContacts=0 proxyToken=False`; positive control in the same process, a default `HttpClient` with the header: `CONTROL defaultHttpClient proxyContacts=1 proxyToken=True`. The same with `ALL_PROXY` alone: proxy 0 for the transport, control 1. In-suite: `ConfiguredProxy_IsNeverUsed(False/True)` plus `CreateHandler_NeverUsesAProxy_NeverFollowsRedirects`. Mutants M1 and M3 are red. |
| F2 | **closed** | `Probe.exe redirect <s>` (first hop 55404 answers `<s>` with `Location: http://127.0.0.1:55403<path>`), for each of 301/302/303/307/308: `pingNull=True ... execExit=5 ... firstHopToken=True firstHopContacts=2 locationContacts=0 leak=False`. The problem text is `Malformed response from the shim's HTTP listener: Unexpected end of input at position 0.`, which is acceptable. Mutant M2 is red (4 tests). |
| F3 | closed upstream (not re-measured here) | Server-side drain race, fixed by WP-1.2b's fix round. Its re-audit measured 0 replies lost on every path with this client shape. H1 check (c) below stays. |
| F4 | **closed** (residual R2) | Raw text is scrubbed before parsing on the pipe (`PipeClient.cs:150`), on HTTP execute and on HTTP ping. The parsed `ErrorResponse`/`RunResultResponse`/`PreviewResultResponse` fields are scrubbed too, and so are the ping error and the catch text. `Annotate` scrubs for every code before annotating. Probes against a raw-TCP echo peer: chunked body, UTF-8 BOM and upper-cased echo all give `leakFull=False` (`"message":"echo <redacted>"`). A gzip body gives exit 5 Malformed with no leak (automatic decompression is off, the `HttpClientHandler` default). In-suite echo tests cover every field of each shape and the \u-escaped echo in the parsed fields. Mutants M4, M5a/b/c, M6 and M11-M13 are red. |
| F5 | **M6 closed; M4 partially closed (R3); M7 open** | M6: `ThrowingRunRequest` tests on both transports. Mutants M9 and M9b (restore moved out of `finally`) are red. M4: `ClientPipeOptions` is pinned (M7 here is red), but inlining `PipeOptions.Asynchronous` at the constructor survives (M8). The reparse-point test is still `Skipped` on this machine. |
| F6 | open (note, spec decision) | No change. The env token still goes to any unvouched `--port`. |
| F7 | accepted | `SessionToken.cs` is byte-identical to the first audit. |
| F8 | **closed** | `IsMinimalPing` requires `long` in the int range, or an integral `double` in the int range (`HttpTransport.cs:229-238`). Tests reject `2.9`, `0.5`, `±1e30`, `2147483648`, `-2147483649`, `2147483648.0`. Mutant M10 is red (3). Cosmetic leftover: a negative integral `v` (`-1`) is accepted and printed as `v-1`. |
| F9 | open, now with a consequence (R1) | The pipe still sends any non-null caller token. Since the fix round it also feeds that value to the raw scrub. |
| F10 | open (note) | No change. |

### New findings

| id | sev | file:line | what | evidence | fix |
|---|---|---|---|---|---|
| R1 | minor | `src\RvtDevHarness.Cli\PipeClient.cs:56-61` (caller token taken unvalidated), `:150` (raw scrub), `:221-229` `Redact` | The pipe path accepts any non-null `request.Token` as the "sent" token, and the new raw-line scrub replaces every case-insensitive occurrence of it before parsing. A short or non-hex caller token therefore rewrites the JSON reply. A 1-char or whitespace token redacts everywhere it occurs (`Redact("aAa","a")` gives `<redacted><redacted><redacted>`; `" "` replaces every space). A token equal to a key or literal flips or breaks the reply. HTTP is immune because `CallerLookup` (`HttpTransport.cs:192-197`) drops a non-hex caller token. Resolved file and env tokens are always 64-hex, and a 64-hex run cannot collide with JSON structure. **Not reachable in production:** grep over `src` finds no writer of `request.Token` other than the transports' own save/restore. | `Probe.exe pipecaller <tok>` against a one-shot pipe answering `RunResultResponse{ok:true}`: `'ok': exit=1 tp=null resultOk=False` (a success silently reported as failure); `'true': exit=5 tp=Malformed response from the shim: Unexpected character '<' at position 49.`; `'e': exit=5 ... Invalid literal at position 67.`; 64-hex: `exit=0 resultOk=True`. Raw-scrub matrix on an encoded result: token `ok` gives `ok=False`, `true`/`"id"`/`"`/`:` give FormatException, `type` gives `Response missing 'type'.`, and `1` is harmless. | Use the same rule on the pipe as on HTTP. Move `CallerLookup` into `SessionToken` or `PipeClient` and apply it in `ExecuteRun`: a non-well-formed caller token is neither sent nor used for redaction, and gets the same "(not sent)" `Problem`. Add a pipe test with caller token `"ok"` that expects exit 0. This also closes F9. |
| R2 | minor (admitted residual) | `HttpTransport.cs:86-89` (full `PingResultResponse` returned with no field scrub); `PipeClient.cs:159` and `HttpTransport.cs:155` (`FormatException.Message` passed through); `Messages.cs:336` (`Unknown response type '{type}'`) | A peer that echoes the token with one character \u-escaped defeats the literal raw scrub. Two shapes have no parsed-field scrub after that. (a) Full ping fields: `status` prints `CoreAssembly`/`CoreStamp`/`CoreStatus`, and `ReloadCoreCommand` reads `CoreStamp`. (b) The `Malformed response` text, because `PipeResponse.Parse` decodes the escaped `type` and echoes it. A split or partial echo (a 40-char prefix) is not caught anywhere. Only the peer that received the token can do this, so the harm is limited to the token reaching stdout, `--json` output, an MCP result or a transcript. | `Probe.exe echo`: `ECHO pingEsc: ping=True shimVersionIsToken=True`; `ECHO typeEsc: exit=5 leak=True tp=Malformed response from the shim's HTTP listener: Unknown response type '<the 64-hex token>'.` (the output printed the fake probe token in full); `ECHO partial: ... leakPrefix40=True`. | (1) Wrap `ex.Message` in `PipeClient.Redact(..., lookup.Token)` in both `Malformed response` paths and in the ping `Malformed /ping response` path. The message holds the decoded value, so a literal match catches it. (2) Add `Redact(PingResultResponse, token)` over its string fields and the string values of `CoreStatus`, and apply it at `HttpTransport.cs:86`. Accept partial echoes. |
| R3 | minor (test quality, admitted) | `PipeClient.cs:39`, `:70`; `tests\...\PipeClientTests.cs:512-518` | The client half of the cross-user-squatter control is pinned only as a property value. The comment at `:34-38` says "pinned by a test", which overclaims. If the constructor argument at `:70` reverts to `PipeOptions.Asynchronous`, the fixture stays 153/153 green. | Mutant M8: `Passed!  - Failed:     0, Passed:   152, Skipped:     1, Total:   153`. | Add a test seam, `internal static Func<string, PipeOptions, NamedPipeClientStream> PipeFactory` (default `(n, o) => new NamedPipeClientStream(".", n, PipeDirection.InOut, o)`). `ExecuteRun` creates its pipe only through it, and a test swaps it to capture the options `ExecuteRun` actually passed and asserts `Asynchronous \| CurrentUserOnly`. Until then the H1 elevated-owner check (H1-a) is the only behavioural proof. **Ruling: acceptable for this PASS.** The shipped code is correct (read at `:70`). A behavioural unit test needs a pipe owned by another SID, which an unelevated test cannot create, and the H1 check below covers it. Do the seam before Phase 1 closes. |
| R4 | note | `HttpTransport.cs:56`, `:134` (`Redact(Describe(ex, port).Problem, ...)`) | The catch-text scrub is untested (mutant M14 survives). It is equivalent in practice: `Describe` uses only `inner.Message` of a transport exception (`HttpRequestException`/`SocketException`/cancel), and those messages never contain request header values. | M14: `Passed!  - Failed:     0, Passed:   152, Skipped:     1, Total:   153`. | Keep it as defence in depth. No test required. |
| R5 | note | other fixtures that reach `PipeClient.ExecuteRun` through `FakeShimServer` (for example `RunCommandTests`) | They set `BaseDirOverride` but not `SessionToken.EnvOverride`. On a machine where the developer exported `RVTHARNESS_TOKEN`, that value is sent to the in-process fake pipe. It stays inside the test process and no file is read, because test pipe names never match `rvtharness.<pid>`. `RVTHARNESS_TOKEN` is not set in this environment (`Test-Path Env:RVTHARNESS_TOKEN` gives `False`). | grep: `EnvOverride` appears only in the three WP fixtures. | Optional: an assembly-level `[SetUpFixture]` that sets `SessionToken.EnvOverride = _ => null`. |
| R6 | note (process) | working tree | HEAD moved during the audit (WP-1.5a). Unstaged `CliEnvironment.cs` belongs to WP-1.3c-i. | `git status` | Commit the six index blobs only. |

### Rulings on admitted residuals and deviations

- **M4 structural-only pin:** acceptable for PASS as R3 (minor), on the condition that H1-a runs and that the seam test lands before Phase 1 closes.
- **Exact-match redaction only:** acceptable as R2 (minor). Two cheap fixes, `Redact(ex.Message)` and a ping field scrub, close the two confirmed \u-escape shapes. The partial-echo limit is accepted.
- **`Describe(ex)` scrub untested:** R4, accepted.
- **A short non-hex caller token over-redacts:** worse than "over-redacts". It can flip `ok` and turn results into Malformed (R1). Minor only because no production caller exists. Fix it together with F9.
- **F3/F6/F7/F9/F10:** statuses as above.
- **Spec 5.3.5 "CreateClient frozen" deviation:** **accepted.** The freeze was a spec error (first-audit spec note). The change is the minimum needed: the same signature and the same `Timeout`, `disposeHandler: true`, and the handler disposed if construction throws. `IHttpTransport`, the constructor, `Describe` and `Transport` are unchanged. The PM should amend spec 5.3.5 to read "CreateClient: handler from `CreateHandler()` (`UseProxy=false`, `AllowAutoRedirect=false`)".
- **Added `internal` surface (`CreateHandler`, `ClientPipeOptions`, `Redact` overloads, `RedactedText`):** the audit's own fix suggestions asked for these. They are not in the spec, but they stay inside the WP's files. Accepted.

### Attack items

1. **First-audit findings:** see the status table. Both the proxy and the redirect probe ran in a separate process. The CLI exe itself (`rvtharness status`) was **not** used for the proxy probe. Its discovery reads the real `%LOCALAPPDATA%\RvtDevHarness\sessions` (`SessionStamp.SessionDir` uses `GetFolderPath`, which no env var redirects) and would select and ping the live Revit (pid 27904, port 51100), and both of those are forbidden here. The probe console instead calls the snapshot-built `rvtharness.dll` `HttpTransport` with `SessionStamp.BaseDirOverride` set by reflection to an empty temp dir. The proxy env vars are read fresh at process start, unlike the in-test `HttpClient.DefaultProxy` substitution, and the positive control proves they were honoured.
2. **`Redact`:** an empty or null token is a no-op. A 1-char or space token redacts everything it matches, which is R1 and reachable only through a pipe caller token. A token equal to `dact` inside `<redacted>` gives `<re<redacted>ed>`: a single pass, no loop. Null fields are handled (`RedactNullable`, `Stack`/`RunId`/`TempFolder`). Dictionary keys in `Elements` are covered only by the raw scrub, which a test documents. Performance: 5 MB with no match takes 1 ms, and a 5 MB HTTP reply with 82 embedded tokens takes `ms=92` end to end with `redactions=82 leak=False`. With a 64-hex token the raw scrub cannot corrupt JSON. With a caller token it can (R1). A caller token is validated as 64-hex on HTTP but not on the pipe (R1). Worst realistic consequence: none in production, because no caller exists. With a future caller, a success could be reported as failure, or a result turned into exit 5. The match is case-insensitive (M6 red). The \u-escape, BOM, chunked and gzip cases are covered in F4/R2.
3. **Token never leaks:** the three production files have no `Console`, `env.Out`/`env.Error`, `ToString()`, `Trace` or log call (grep). `EnvVarName` appears only in the `Describe`/`Problem` texts, as the name and never the value. The header name is never placed in any message. Connect and write failure messages come before or without any token. Test isolation: every fixture that resolves a token sets `SessionStamp.BaseDirOverride` and `EnvOverride` to temp values (`PipeClientTests.cs:25-42`, `HttpTransportTests.cs:47-67`, `SessionTokenTests` unchanged). No other fixture drives the real `HttpTransport` (grep); R5 is the pipe-env note. Sessions directory listing, names only: `27904.json` before and after both full-suite runs. No `rvt-st-*` directories were left in `%TEMP%`.
4. **Regressions:** the non-token paths are unchanged against HEAD. Encode was already inside the `try` at HEAD, the Malformed and unreachable texts are identical, exit codes are unchanged (rows pass), and timeouts are unchanged. `disposeHandler: true` is explicit, and the handler is disposed if the `HttpClient` construction or `Timeout` throws (`HttpTransport.cs:258-267`). `HttpClient.DefaultProxy` is restored in `finally` (`HttpTransportTests.cs:683-704`). The repo has no `[Parallelizable]`/`LevelOfParallelism` anywhere (grep), so NUnit runs fixtures serially and nothing can race the swap. Three fixtures 5/5 and full suite 2/2 green.
5. **Test quality:** 17 mutants, 15 red and 2 survivors (M8 = R3, M14 = R4). See the table below.
6. **Rails and hygiene:** the change is the six files only. The Protocol is unchanged (no staged path under `src/RvtDevHarness.Protocol`). There is no PackageReference in any staged csproj diff, and the shim is not touched by this WP. Test ports are 55210-55259 (listener), 55300-55399 (capture) and 51111 as a stamp number only, with no socket. Probe ports were 55401-55405. The comments match the code, except that "pinned by a test" at `PipeClient.cs:34-38` overclaims (R3). The proxy comment at `HttpTransport.cs:246-249` ("does not bypass 127.0.0.1") is confirmed by the positive control. The CreateClient ruling is above.
7. **Verification:** tails below.

### Mutants (fixture filter, expected baseline 153 / 152 passed / 1 skipped)

| mutant | result | red tests |
|---|---|---|
| M1 `UseProxy = true` | red 3 | `ConfiguredProxy_IsNeverUsed(False/True)`, `CreateHandler_...` |
| M2 `AllowAutoRedirect = true` | red 4 | `CreateHandler_...`, `Redirect_IsNeverFollowed_...` x3 |
| M3 `CreateClient` ignores the handler (`new HttpClient()`) | red 5 | proxy x2, redirect x3 |
| M4 `Redact` removed from `Annotate` | red 7 | `Annotate_RedactsTheSentTokenFromEveryField_ForEveryCode` x4, `Annotate_TokenAsTheCode_...`, `EchoingPeer_JsonEscapedEcho_...("error")` x2 (pipe and HTTP) |
| M5a pipe raw scrub removed | red 1 | `EchoingPeer_PreviewResult_NeverReturnsTheToken` (element key) |
| M5b HTTP ping raw scrub removed | red 1 | `EchoingPeer_PingResult_NeverReturnsTheToken` |
| M5c HTTP execute raw scrub removed | red 1 | `EchoingPeer_RunAndPreviewResults_NeverReturnTheToken` |
| M6 `OrdinalIgnoreCase` to `Ordinal` | red 8 | echo error x3, Annotate x4, `EchoingPeer_UpperCasedEcho_IsRedactedToo` |
| M7 `ClientPipeOptions` without `CurrentUserOnly` | red 1 | `ClientPipeOptions_AreAsynchronousAndCurrentUserOnly` |
| **M8 ctor argument inlined as `PipeOptions.Asynchronous`** | **survives** | none (R3) |
| M9 pipe token restore moved out of `finally` | red 2 | `TransportThrowsMidExchange_IOException_/Unhandled_TokenIsRestored` |
| M9b HTTP token restore moved out of `finally` | red 1 | `TransportThrowsMidExchange_CallerTokenIsRestored` |
| M10 `IsMinimalPing` accepts 2.5 (no `Math.Floor` check) | red 3 | `IsMinimalPing_OtherShapes_AreNot` (2.9, 0.5), `Ping_FractionalMinimalVersion_...` |
| M11 pipe `Redact(runResult)` removed | red 1 | `EchoingPeer_JsonEscapedEcho_...("result")` |
| M12 preview element-value scrub removed | red 2 | `EchoingPeer_JsonEscapedEcho_...("preview")` (pipe and HTTP) |
| M13 HTTP `Redact(previewResult)` removed | red 1 | `EchoingPeer_JsonEscapedEcho_...("preview")` |
| **M14 ping catch text not scrubbed** | **survives** | none (R4, equivalent in practice) |

The red tests assert behaviour (contact counts, no token in any returned text, exit codes, restored token). The one exception is `ClientPipeOptions_...`, which is structural.

### Reproduced verification (snapshot, one at a time, `--no-incremental` where the tool accepts it)

| Command | Tail |
|---|---|
| `dotnet build src\RvtDevHarness.Cli\RvtDevHarness.Cli.csproj --no-incremental` | `0 Warning(s)` / `0 Error(s)` |
| `dotnet build src\RvtDevHarness.Mcp\RvtDevHarness.Mcp.csproj -c Debug --no-incremental` | `0 Warning(s)` / `0 Error(s)` |
| `dotnet build src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj -c "Debug R24" -p:SkipAddinDeploy=true --no-incremental` | `0 Warning(s)` / `0 Error(s)` (output `bin\Debug R24\net48\RvtDevHarness.Shim.dll`) |
| same, `-c "Debug R25"` | `0 Warning(s)` / `0 Error(s)` |
| `dotnet build src\RvtDevHarness.Core\... -c "Debug R24"` / `"Debug R25"` `--no-incremental` (extra) | `0 Error(s)` / `0 Error(s)` |
| `dotnet build tests\RvtDevHarness.Tests.Unit\... --no-incremental`, then `dotnet test --no-build --filter "FullyQualifiedName~SessionTokenTests\|FullyQualifiedName~PipeClientTests\|FullyQualifiedName~HttpTransportTests"` (`dotnet test --no-incremental` is rejected by the SDK 10 MSBuild: `MSB1001: Unknown switch`) | run 1: `Skipped Resolve_LinkedTokenFile_IsRefused [13 ms]` / `Passed!  - Failed:     0, Passed:   152, Skipped:     1, Total:   153, Duration: 10 s - RvtDevHarness.Tests.Unit.dll (net8.0)`; runs 2-5: identical tail x4 |
| `pwsh -NoProfile -File scripts\run-unit-tests.ps1`, run 1 | `Passed!  - Failed:     0, Passed:  1783, Skipped:     1, Total:  1784, Duration: 1 m 2 s - RvtDevHarness.Tests.Unit.dll (net8.0)` |
| run 2 | `Passed!  - Failed:     0, Passed:  1783, Skipped:     1, Total:  1784, Duration: 1 m 3 s - RvtDevHarness.Tests.Unit.dll (net8.0)` |
| `dotnet build tests\RvtDevHarness.Tests.Revit\RvtDevHarness.Tests.Revit.csproj -c "Debug R24" --no-incremental` | `0 Warning(s)` / `0 Error(s)` |

The fixture count matches the fix-round claim (153: 152 passed, 1 skipped). The single skip is the `CreateSymbolicLink` privilege case, as before. The full-suite total (1784) also includes the WP-1.4e/WP-1.5a baseline in the snapshot. Grep `GetNamedPipeServerProcessId` over `src\RvtDevHarness.Cli\*.cs` finds 0.

### Probes (all separate-process, fake token, temp session dir, loopback 55401-55405, never 51000-51300)

| probe | result |
|---|---|
| proxy, all three env vars | proxy contacts 0 (ping and execute), target got the header; control default client contacts the proxy (1, with the header) |
| proxy, `ALL_PROXY` only | the same |
| redirect 301/302/303/307/308 | Location target contacts 0 each; first hop got the token; no leak |
| echo: chunked / BOM / upper-case | `leakFull=False`, message `echo <redacted>` |
| echo: gzip with `Content-Encoding` | exit 5 Malformed, not decompressed, no leak |
| echo: partial (40-char prefix + rest) | `leakPrefix40=True` (R2, accepted) |
| echo: \u-escaped in a full ping `shimVersion` | `shimVersionIsToken=True` (R2) |
| echo: \u-escaped as the response `type` | `Unknown response type '<token>'` in `TransportProblem` (R2) |
| 5 MB reply with 82 tokens | exit 0, 92 ms, 82 redactions, no leak |
| `Redact` edge cases | `''` and null are no-ops; `' '` and `'a'` over-redact; `dact` gives `<re<redacted>ed>` |
| pipe caller token `ok` / `true` / `e` / 64-hex | exit 1 ok=False / 5 / 5 / 0 (R1) |

### Carry-forward

- **WP-1.3c-i / WP-1.3c-ii:**
  - Every new HTTP client must be built like `HttpTransport.CreateHandler()` (`UseProxy = false`, `AllowAutoRedirect = false`). That includes the ModelContextProtocol `HttpClientTransport` in `src\RvtDevHarness.Mcp\McpClientUpstream.cs:53`, which builds its own `HttpClient` unless one is passed, and any Bearer-carrying health check. The shim's `McpServerLauncher` healthz uses `HttpWebRequest`. If it ever carries a token, set `request.Proxy = null` and `AllowAutoRedirect = false` explicitly. Whether net48's default proxy bypasses loopback is UNVERIFIED here.
  - Pin each client with a proxy-capture test and a redirect test like `ConfiguredProxy_IsNeverUsed` and `Redirect_IsNeverFollowed_...`.
  - Reuse `SessionToken.Resolve` and `PipeClient.Redact` (including R2's `ex.Message` scrub) for any server text that could echo the Bearer.
  - Validate any caller-supplied token as 64-hex before sending it or redacting with it (R1).
  - Keep the token out of argv.
- **H1 live checks** (in addition to spec section 9 and first-audit H1 a-c):
  - (a) **Elevated-owner pipe.** An elevated pwsh hosts a pipe `rvtharness.<unused pid>` with the default owner (BUILTIN\Administrators). Then a non-elevated `rvtharness run --pipe rvtharness.<that pid>` with a fake env token must exit 3 `Could not connect to pipe ...` and the elevated host must receive 0 bytes. This is the only behavioural proof of R3/M8 until the seam test exists.
  - (b) `$env:HTTP_PROXY='http://127.0.0.1:<capture port>'` in the shell, then `rvtharness status` and `rvtharness query` against the real shim: they succeed directly and the capture listener sees 0 connections.
  - (c) Unchanged: the first-audit F3 count across processes.
- **Spec amendment (PM):** amend spec 5.3.5 as ruled above. Add to rule 5.1.8: "server text is scrubbed of the sent token (literal, case-insensitive, raw and per field); a JSON-escaped or partial echo is a documented residual".
