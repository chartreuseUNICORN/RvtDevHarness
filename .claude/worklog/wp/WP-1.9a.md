# WP-1.9a - Shim follow-up: log-line helper, non-ASCII refusal, launcher fail-closed wording and spawn builder [sec]

SPLIT NOTE (read first). The brief's findings span 13 files, over the 6-file / ~400-line cap, so they are split into three disjoint WPs: **1.9a** (this file, shim: WP-1.8b F1+F2, WP-1.3c-i F1 + the launcher half of F2), **1.9c** (`WP-1.9c.md`, MCP serve + CLI `ProcessRunner`: WP-1.3c-ii F1 + the CLI half of WP-1.3c-i F2), **1.9d** (`WP-1.9d.md`, CLI transports: WP-1.3a R1/R2/R3, which also closes F9). The file sets are disjoint and may run concurrently. None touches the in-flight files (`AppEventRelay.cs`, `KernelServices.cs`, `CoreHost.cs`, `ShimApp.cs`, `HarnessCore.cs`, `RvtDevHarness.Tests.Unit.csproj`, `AppEventRelayTests.cs`, `TestFakes.cs`, `MessagesTests.cs`). **No unit csproj change is needed**: `HttpRouting.cs`, `HttpServer.cs` and `McpServerLauncher.cs` are already link-compiled (csproj `Compile Include` entries for all three), so there is no landing-order constraint on WP-1.6a/1.6b.

## 1. Objective
Make the four `HttpServer` request log lines impossible to build without the query-stripping helper, refuse every char above `0x7E` in the canonical request path, make the launcher's fail-closed path log exactly one source-neutral line that never carries an exception object, and pin the launcher's `ApplyChildEnvironment` wiring with a spawn-free builder.

## 2. Plan items covered
Phase 1 follow-ups (open minors, no new plan item): audit `WP-1.8b` F1 and F2; audit `WP-1.3c-i` F1 and F2 (launcher half, mutant M10; the `Run` half, M8, is in WP-1.9c). `WP-1.3c-i` F3-F8 and `WP-1.8b` F3-F8 stay as the audits ruled (out of scope).

## 3. Analog
`src\RvtDevHarness.Shim\HttpRouting.cs` as it stands (`CanonicalPath` + `PathForLog`: pure, Revit-free, link-compiled, table-tested in `HttpRoutingTests.cs`) for the HTTP half; `McpServerLauncher.ApplyChildEnvironment` + its tests in `McpServerLauncherTests.cs` for the launcher half. Same style: pure `internal`/`public static` helper, `[TestCase]` tables.

## 4. Files
| Path | New/modify | What changes |
|---|---|---|
| `src\RvtDevHarness.Shim\HttpRouting.cs` | modify | `CanonicalPath` refuses `c > 0x7E`; new `RequestLogText` helper after `PathForLog` |
| `src\RvtDevHarness.Shim\HttpServer.cs` | modify | the 4 log lines call `RequestLogText`; `logPath` local removed; comment reworded |
| `src\RvtDevHarness.Shim\McpServerLauncher.cs` | modify | `ReadToken(out string reason)`; one source-neutral log line; new `CreateStartInfo`; `StartRealProcess` uses it |
| `tests\RvtDevHarness.Tests.Unit\HttpRoutingTests.cs` | modify | CanonicalPath rows moved/added; `RequestLogText` tests |
| `tests\RvtDevHarness.Tests.Unit\McpServerLauncherTests.cs` | modify | two assertions updated; new log-shape and `CreateStartInfo` tests |

Construction sites: no constructor or factory signature changes (`new HttpServer(`: `ShimApp.cs` + `HttpRoutingTests.cs`; `new McpServerLauncher(`: only inside `CreateDefault` + `McpServerLauncherTests.cs`). None is edited. `PipeServer.cs`, `ShimApp.cs`, Protocol: untouched.

## 5. Prescribed changes

### 5.1 `HttpRouting.cs` (WP-1.8b F2)
1. In `CanonicalPath`, the loop condition quoted as `if (c < (char)0x21 || c == (char)0x7F || c == '%' || c == '\\' || c == '#')` becomes `if (c < (char)0x21 || c > (char)0x7E || c == '%' || c == '\\' || c == '#')`. (`> 0x7E` subsumes the `0x7F` test; `0x7E` `~` stays allowed.)
2. Reword the doc-comment sentence `or contains any char below <c>0x21</c> (controls, space), <c>0x7F</c>, <c>%</c>, <c>\</c> or <c>#</c>` to name "any char below `0x21` or above `0x7E` (controls, space, DEL and every non-ASCII char, whatever the machine code page decoded it from), `%`, `\` or `#`". Add the reason: the listener ANSI-decodes the raw bytes, so under a UTF-8 ACP `C2 85` / `E2 80 A8` would otherwise reach the text log as U+0085 / U+2028. Also change "carries no control character into a log line" to say it carries no control or non-ASCII char.
3. Add directly after `PathForLog` (anchor: its closing `return q < 0 ? path : path.Substring(0, q) + QueryLogMarker;` and the `}`):
```
public static string RequestLogText(string? method, string? canonicalPath, string? suffix)
{
    return (method ?? string.Empty) + " " + PathForLog(canonicalPath) + (suffix ?? string.Empty);
}
```
   with a summary stating it is the ONLY way an `HttpServer` request log line is built. Rules: (a) the path always goes through `PathForLog` inside the helper, so no caller can print a query; (b) null `method`/`suffix` are empty; (c) it never throws; (d) it does not validate `canonicalPath` (callers pass the `CanonicalPath` result).

### 5.2 `HttpServer.cs` (WP-1.8b F1)
1. Delete the local `var logPath = HttpRouting.PathForLog(path);` (the line after `var path = HttpRouting.CanonicalPath(request.RawUrl);`). Keep `var path = ...` unchanged.
2. Reword the comment above it: replace `...and those lines print only logPath, whose query string (if any) is replaced by a constant marker.` with `...and every request log line is built by HttpRouting.RequestLogText, which replaces the query string (if any) with a constant marker.` The word `logPath` must not remain anywhere in the file.
3. Rewrite exactly the four call sites (anchors are the current texts):
   - `ShimLog.Debug("HttpServer rejected " + method + " " + logPath + ": " + decision.Status);` -> `ShimLog.Debug("HttpServer rejected " + HttpRouting.RequestLogText(method, path, ": " + decision.Status));`
   - `ShimLog.Debug("HttpServer request: " + method + " " + logPath + " (unauthenticated ping)");` -> `ShimLog.Debug("HttpServer request: " + HttpRouting.RequestLogText(method, path, " (unauthenticated ping)"));`
   - `ShimLog.Debug("HttpServer request: " + method + " " + logPath);` -> `ShimLog.Debug("HttpServer request: " + HttpRouting.RequestLogText(method, path, string.Empty));`
   - the multi-line `ShimLog.Debug("HttpServer request: " + method + " " + logPath + " " + (SessionSecret.WithoutToken(body) ?? "<unparseable body, " + body.Length + " chars>"));` -> same call with `HttpRouting.RequestLogText(method, path, " " + (SessionSecret.WithoutToken(body) ?? "<unparseable body, " + body.Length + " chars>"))` in place of `method + " " + logPath + " " + (...)`.
   The log text is byte-identical to today for every canonical path without a non-ASCII char.
4. Nothing else in the file changes. `request.RawUrl` stays read in exactly one place (the `CanonicalPath` call).

### 5.3 `McpServerLauncher.cs` (WP-1.3c-i F1, F2 launcher half)
1. `ReadToken` (anchor: `private string? ReadToken()`) becomes `private string? ReadToken(out string reason)`:
   - source throws -> `reason = "reading it threw " + ex.GetType().Name;` return null. NO `Log` call: the exception object and its message are never logged.
   - source returns null -> `reason = "none available"`; return null.
   - `!IsWellFormedToken(token)` -> `reason = "malformed"`; return null.
   - otherwise `reason = string.Empty`; return the token. Update its doc comment (it no longer logs).
2. In `Start` (anchor: `var token = ReadToken();` and the `if (token == null)` block) use `var token = ReadToken(out var tokenProblem);` and replace the log text `"MCP server: no session secret (the token file could not be published at startup); not started - fail closed."` with `"MCP server: no usable session secret (" + tokenProblem + "); not started - fail closed."`, still `Log(..., null)` then `return false;`. Result: exactly ONE log line on each of the three fail-closed paths, no exception object, and the text is true for all three (it no longer blames token-file publication).
3. Add next to `ApplyChildEnvironment`: `internal static ProcessStartInfo CreateStartInfo(string exePath, string arguments, string token)`. It returns `new ProcessStartInfo { FileName = exePath, Arguments = arguments, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true }` after calling `ApplyChildEnvironment(startInfo, token)` on it (the existing initialiser moved verbatim; no member added or removed; no spawn).
4. In `StartRealProcess` (anchor: `var startInfo = new ProcessStartInfo` ... `ApplyChildEnvironment(startInfo, token);`) replace that whole block (initialiser + the call) with `var startInfo = CreateStartInfo(exePath, arguments, token);`. The `try { ... WorkingDirectory ... }` block and everything after stay unchanged.

## 6. Tests (21 new test cases)
`HttpRoutingTests.cs`:
- `CanonicalPath_Table_Rejected`: ADD rows `"/a\u0085b"`, `"/a\u2028b"`, `"/a\u00e9b"`, `"/a\uff41b"`, `"/\u0080"` (+5). Red before: all five return the input. Kills: removing `c > 0x7E`.
- `CanonicalPath_Table_ReturnedUnchanged`: REMOVE `[TestCase("/core/\u00e9")]`; ADD `"/a~b"` and `"/~"` (net +1; pins the `0x7E` boundary, kills a mutant `c >= 0x7E`).
- `RequestLogText_Table` (new, `[TestCase]`, +5): `("POST","/run","","POST /run")`; `("POST","/run?token=" + Hex64," x","POST /run?<query> x")`; `("GET",null,null,"GET ")`; `(null,"/ping",null," /ping")`; `("POST","/run??x=1",": 401","POST /run?<query>: 401")`. Kills a helper that skips `PathForLog` (F1's mutant M8 class), swaps arguments, or drops the suffix.
- `RequestLogText_WithATokenQuery_NeverContainsTheToken` (+1): `RequestLogText("POST", HttpRouting.CanonicalPath("/run?token=" + Hex64), " body")` equals `"POST /run?<query> body"` and contains neither `Hex64` nor `"token"`.
- `RequestLogText_OfANonAsciiTarget_CarriesNoLineBreakChar` (+1): `RequestLogText("GET", HttpRouting.CanonicalPath("/a\u2028b?x"), "")` equals `"GET "` and contains none of `\u2028`, `\u0085`, `\n`, `\r`.
Honest limit: the four call sites cannot be unit-pinned (the logger writes under the real `%LOCALAPPDATA%`; no capture seam exists and none may be added). They are pinned structurally by the Done greps (`logPath` gone, `RequestLogText(` exactly 4 hits, one `request.RawUrl`), so a regression must change a tested signature or visibly re-add a concatenation.

`McpServerLauncherTests.cs`:
- `Start_NoSecret_FailsClosed`: change `Contains("no session secret")` to `Contains("no usable session secret")` and add `Assert.That(_messages[0], Does.Contain("none available"))`. The existing Count == 1 stays.
- `Start_TokenSourceThrows_FailsClosed`: the source becomes `() => throw new InvalidOperationException("boom-" + Hex)`; assert `_messages` Count == 1, `_messages[0]` contains `"reading it threw InvalidOperationException"`, and `_messages` has none containing `"boom"` or `Hex`. Red before: two lines, the first via `Log(..., ex)`. Kills: logging `ex` or `ex.Message`; a second line.
- `Start_MalformedToken_LogsOneSourceNeutralLine` (new, +7, `[TestCase]` over the same seven malformed literals as `Start_MalformedToken_FailsClosed`): `_messages` Count == 1, contains `"no usable session secret (malformed)"`, does not contain the token literal when non-empty, does not contain `"token file could not be published"`. Kills the old misleading text.
- `CreateStartInfo_PutsTheTokenOnlyInTheEnvironmentBlock` (new, +1): `var psi = McpServerLauncher.CreateStartInfo(ExePath, "serve --port 51200 --pid 4242", Hex);` asserts `psi.EnvironmentVariables["RVTHARNESS_TOKEN"] == Hex`, `psi.Arguments == "serve --port 51200 --pid 4242"` and does not contain `Hex`, `psi.FileName == ExePath`, `UseShellExecute == false`, and `CreateNoWindow`, `RedirectStandardOutput`, `RedirectStandardError` all true. Kills M10 (the env application removed from the spawn path) and a builder that puts the token in `Arguments`. Spawns nothing.
Residual: replacing the `CreateStartInfo` call in `StartRealProcess` by an inline initialiser is not test-killable; the Done grep (2 hits in `McpServerLauncher.cs`: definition + that call) is its pin.

## 7. Verification
Run one at a time (shared tree; on MSB3027/MSB3021 retry once):
1. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj -c "Debug R24" -p:SkipAddinDeploy=true` and the same with `-c "Debug R25"` -> `0 Warning(s)` `0 Error(s)` each.
2. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Core\RvtDevHarness.Core.csproj -c "Debug R24"` and `-c "Debug R25"` -> 0 errors.
3. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\tests\RvtDevHarness.Tests.Revit\RvtDevHarness.Tests.Revit.csproj -c "Debug R24"` -> 0 errors.
4. `pwsh -File C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\run-unit-tests.ps1 -filter "FullyQualifiedName~HttpRoutingTests|FullyQualifiedName~HttpServerAuthTests|FullyQualifiedName~McpServerLauncherTests"` -> `Failed: 0`; then the full script -> `Failed: 0`, total up by exactly 21 over the pre-change run (state both numbers).
5. Red proofs in a scratch copy under `$env:TEMP` (never `git stash`/`reset`/`checkout --`/`clean`): revert `CanonicalPath` to `c == (char)0x7F` and the new Rejected rows fail; remove `PathForLog(` from `RequestLogText` and the `RequestLogText_*` tests fail; remove `ApplyChildEnvironment(startInfo, token);` from `CreateStartInfo` and `CreateStartInfo_*` fails; log `ex.Message` in the throw path and the throwing-source test fails.
6. Greps (pwsh `Select-String`, counts): `C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Shim\HttpServer.cs` `-Pattern 'logPath'` -> 0; `-Pattern 'HttpRouting\.RequestLogText\('` -> 4; `-Pattern 'request\.RawUrl'` -> 1. `...\McpServerLauncher.cs` `-Pattern 'CreateStartInfo\('` -> 2 and `-Pattern 'ReadToken\(out'` -> 2 (definition + call). Doc comments must not spell `RequestLogText(` or `CreateStartInfo(` with a parenthesis.
7. Human (H1, after shim reinstall with Revit closed + restart): `curl.exe -s -o NUL "http://127.0.0.1:<httpPort>/run?token=abc"`, then `shim.log` shows `?<query>` and no `abc`; with a deliberately unreadable secret the MCP ribbon button logs one `no usable session secret (...)` line.

## 8. Boundaries
No change to: Protocol; `ShimApp.cs`; `PipeServer.cs`; `Evaluate`/`OpForPost`/route tables; `PathForLog`/`QueryLogMarker` semantics; `BuildArguments`, `Stop`, `PublishStampPort`, `DefaultHealthOk`; the shim csproj (no PackageReference, no `InternalsVisibleTo`, no dialogs). Tests never touch `%LOCALAPPDATA%\RvtDevHarness`, ports 51000-51300 or a real token file; no test spawns a process. No `git stash`, `git reset`, `git checkout --`, `git clean`.
CLAUDE.md rails in scope, verbatim: "no protocol path opens the gate or lifts the guard"; "Loopback only: the shim's HTTP listener binds `http://127.0.0.1:<port>/` and nothing else."; "It must stay **zero-dependency** (Revit API + `RvtDevHarness.Protocol` only)"; "Never add a PackageReference to it"; "No dialogs (`TaskDialog`/`MessageBox`) anywhere in shim code".
Threat model (entry points this change guards, each variant, covering rule):
| Entry | Variant | Rule |
|---|---|---|
| HTTP request target in a log line | query string carrying the token (`/run?token=`), header present or absent | `RequestLogText` -> `PathForLog` (5.1.3, 5.2.3) |
| same | non-ASCII chars decoded from raw bytes (U+0085, U+2028, U+2026, accented, fullwidth) under any ACP | `CanonicalPath` returns `""` for `> 0x7E` (5.1.1); the log then prints an empty path |
| same | control chars, `%`, `\`, `#`, absolute-form, `*`, > 2048 chars | unchanged earlier rules |
| same | upper/lower-case path | `CanonicalPath` never changes case; unchanged |
| the four log sites | reject / unauthenticated ping / authed ping / dispatched body | all four rewritten (5.2.3), grep-pinned |
| Launcher token source | returns null / malformed / throws (message carrying the token) | `ReadToken(out reason)`; reason never contains the message (5.3.1) |
| Launcher child spawn | the only spawn site `StartRealProcess`, reached only from `ToggleMcpServerCommand` via `Start()` | `CreateStartInfo` (5.3.3-4); the `UseShellExecute` refusal stays in `ApplyChildEnvironment` |
| Pipe transport / other callers | not touched | n/a |
Out of scope: the HTTP method text in the log line (unchanged), WP-1.8b F3-F8, WP-1.3c-i F3-F8. Concurrent siblings: WP-1.9c (`ServeHost.cs`, `McpBearerTests.cs`, `CliEnvironment.cs`, `CliEnvironmentScrubTests.cs`), WP-1.9d (`PipeClient.cs`, `HttpTransport.cs`, `PipeClientTests.cs`, `HttpTransportTests.cs`), and the in-flight engineer's files listed in the split note. An unexpected diff there is theirs.

## 9. Done
- Only the five Files-table paths changed (`git diff --stat -- <those five paths>`).
- Verification 1-3 clean; 4 green with the exact +21; 5 red proofs fail the named tests; 6 greps give 0 / 4 / 1 / 2 / 2.
- `CanonicalPath("/core/\u00e9")` is `""`; `"/a~b"` is returned unchanged.
- The throwing-source test proves one log line and no `boom`/token text.
- The report lists the H1 item (7) for the human and states the call-site pin limit.

## 10. Research gaps
none (`ProcessStartInfo.EnvironmentVariables` on net48/net8 is already used at `McpServerLauncher.cs` `startInfo.EnvironmentVariables[TokenEnvVar] = token;`, fact sheet RS-12 Q5; the R24/R25 builds prove it).
