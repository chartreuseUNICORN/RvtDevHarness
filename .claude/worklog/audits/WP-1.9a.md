VERDICT: PASS (0 blockers, 0 majors; 1 minor, 7 notes). WP-1.8b F1 and F2 are closed, WP-1.3c-i F1 is closed, and the launcher half of WP-1.3c-i F2 (M10) is closed. Two residuals survive mutation, and the spec declared both: a call site that bypasses `RequestLogText` (A15), and an inline initialiser in `StartRealProcess` (A14). Greps pin both.

# Audit WP-1.9a: Shim follow-up: log-line helper, non-ASCII refusal, launcher fail-closed wording and spawn builder [sec]

## Snapshot identity and scope

- The snapshot is `$env:TEMP\wp19a-audit-tree`, with no `.git`. I compared it against the real repo's index with `git show :<path>`, normalising line endings. All five WP files equal their staged blobs (`snap==staged True`). `RvtDevHarness.Shim.csproj`, `PipeServer.cs` and `ShimApp.cs` equal HEAD `1d32ca7` (`staged==HEAD True`).
- `git diff --cached --stat` over the five paths reports `5 files changed, 181 insertions(+), 33 deletions(-)`: HttpRouting.cs +27, HttpServer.cs +18, McpServerLauncher.cs +60, HttpRoutingTests.cs +48, McpServerLauncherTests.cs +61. No other path belongs to this WP. Protocol, Core, Cli and Mcp are untouched by it (the other staged files there belong to WP-1.9c and WP-1.9d).
- I ran builds, tests and probes only in the snapshot or in copies: `$env:TEMP\wp19a-auditor-head` (HEAD baseline), `$env:TEMP\wp19a-auditor-mut` (mutants) and `$env:TEMP\wp19a-auditor-probe` (HttpListener and matrix probe). The only write to the real repo is this file.

## Findings

| id | sev | file:line | what | evidence / failure scenario | minimal fix |
|---|---|---|---|---|---|
| F1 | minor (pre-existing, out of scope) | src/RvtDevHarness.Shim/HttpServer.cs:320-324, :413 | The body Debug line and the response Debug line put JSON string VALUES into the unescaped `shim.log` text line as raw chars. A body string holding U+2028, U+0085 or U+2029 reaches the log as a line break for a log reader. The path is now clean, but the suffix is not. | Probe: `SessionSecret.WithoutToken("{\"op\":\"run\",\"x\":\"a<U+2028>b<U+0085>c\\n\",\"token\":\"abc\"}")` returns `... 0061 2028 0062 0085 0063 005C 006E ...`. The token is stripped, but the separators survive raw. Only an AUTHENTICATED caller (a token holder) reaches this line, so the worst it can do is forge log-looking lines. The CLEF line is JSON-escaped and stays safe. | Later WP: escape chars above 0x7E and below 0x20 in the text-line message inside `ShimLog.BuildTextLine` (one place covers every line), or have `JsonCodec.Serialize` emit `\u2028`/`\u2029`/`\u0085`. |
| F2 | note (declared residual) | src/RvtDevHarness.Shim/HttpServer.cs:264,273,278,321 | The four call sites are pinned only by greps. Mutant A15 (the reject line rebuilt as `method + " " + path + ...`) survives the whole HttpRouting/HttpServer fixture. | A15: `Failed: 0, Passed: 313`. Done greps: `logPath=0 RequestLogText(=4 RawUrl=1`. A regression has to re-add a visible concatenation and would break the greps. That is the pin spec section 6 accepts, and with no log-capture seam it is the best available. | None in this WP. A future `ShimLog` sink seam (test-only `Action<string>`) would make the call sites testable. |
| F3 | note (declared residual) | src/RvtDevHarness.Shim/McpServerLauncher.cs:782 | Replacing `CreateStartInfo(...)` in `StartRealProcess` with an inline initialiser that has no `ApplyChildEnvironment` survives (A14). | A14: `Failed: 0, Passed: 48`. Grep `CreateStartInfo(` = 2 (definition + this call). The H1 live check (the MCP button comes up healthy) is the runtime backstop. | None. Accepted by spec section 6. |
| F4 | note | tests/RvtDevHarness.Tests.Unit/HttpRoutingTests.cs:276; McpServerLauncherTests.cs:33,552-556 | Undeclared additions: a sixth Rejected row `"/a\U0001F600b"` (a surrogate pair), and an `_exceptions` capture in the fixture's log sink, asserted in the throwing-source test (`Is.All.Null`). That makes +22 tests where the spec said +21. Both are inside the file set and strengthen the tests. | Baseline 2364 -> 2386 (+22). | The orchestrator should record +22 as an accepted deviation. |
| F5 | note | src/RvtDevHarness.Shim/HttpServer.cs:227 | The reworded comment still says the canonical path "carries no control character". It now also carries no non-ASCII char. Spec 5.2.2 reworded only the second half of the sentence, so the code conforms. | Code reading. | Optional wording: "no control or non-ASCII character". |
| F6 | note | src/RvtDevHarness.Shim/McpServerLauncher.cs:442 | `ex.GetType().Name` is logged unsanitised. It is not attacker-influenced today: the only production source is `() => secret?.Reveal()` (ShimApp.cs:272 -> `CreateDefault`), and `Reveal()` is a field read (`=> _hex`) that cannot throw. Hot-loaded code cannot supply the source (the constructor is called only in `CreateDefault`, and the shim stays unresolvable from impls). | `Select-String 'new McpServerLauncher\('` gives only McpServerLauncher.cs:366. SessionSecret.cs:92 `internal string Reveal() => _hex;`. | None. If a future source can throw a foreign type, log only types from `System.*`, or a constant. |
| F7 | note | src/RvtDevHarness.Shim/HttpRouting.cs (CanonicalPath) | http.sys rewrites a raw DEL byte. `GET /a<7F>b` arrives as `RawUrl="/a?"` (the `b` is dropped), passes `CanonicalPath`, and is logged as `/a?<query>`. It matches no route. This is pre-existing and harmless, and recorded only because WP-1.8b's probe saw 0x7F refused with a 400 on its run. | Probe on net8 and net48 alike: `path 7F | RawUrl=[002F 0061 003F] canon=[002F 0061 003F] log=[... 002F 0061 003F 003C 0071 0075 0065 0072 0079 003E]`. | None. |
| F8 | note (spec quality) | spec section 7 item 4 | The VSTest `--filter` run silently drops rows whose display name holds a C1 control char. In my filtered mutant runs, `CanonicalPath_Table_Rejected("/\u0080")` never appears among the failures of A1 or A3, although both mutants accept U+0080. The unfiltered full run does count it (2386). | A1 failures list `"/a\x0085b"` but not `"/\x0080"`. Filtered fixture total 313. | Spec template: judge table rows by an unfiltered run, as the implementer noted. |

## Status of the findings this WP closes

| finding | status | evidence |
|---|---|---|
| WP-1.8b F1 (call sites not protected, M8) | CLOSED, to the extent the spec allows | All four lines go through `HttpRouting.RequestLogText`, which calls `PathForLog` internally (HttpRouting.cs:163-166). The helper is table-tested; A4 (helper skips `PathForLog`), A5 and A6 are killed. `logPath` has 0 hits. The wiring itself is grep-pinned (F2). |
| WP-1.8b F2 (non-ASCII reaches the text log) | CLOSED | `c > (char)0x7E` at HttpRouting.cs:124. Full BMP matrix, net8 and net48: `matrix accepted=91 rejected=65445 bad=0` (accepted = 0x21..0x7E minus `%`, `\`, `#`). Live HttpListener on both TFMs: `C2 85`, `E2 80 A8`, `85`, `E9`, `F0 9F 98 80` and `EF BB BF` all give `canon=[]` and log `GET ` only. |
| WP-1.3c-i F1 (two lines, misleading text, exception object) | CLOSED | `ReadToken(out reason)` no longer logs. `Start` logs exactly one line, `no usable session secret (<reason>)`, with `ex=null`. Tests assert Count == 1, the reason text, no `boom`/token, and `_exceptions` all null. A7, A8, A9, A10 and A16 are killed. |
| WP-1.3c-i F2, launcher half (M10) | CLOSED, residual A14 | `CreateStartInfo` holds `ApplyChildEnvironment`. Its test kills A11 (env removed), A12 (token in Arguments) and A13 (redirect flag). The call in `StartRealProcess` is grep-pinned (F3). |

## Attack items

1. **CanonicalPath.** The matrix above covers every BMP char. Extra cases: a surrogate pair, a lone high surrogate, a lone low surrogate, U+FEFF (alone and inside a path), a combining U+0301, U+FFFD, `/core/x`+U+2029 and `/run`+U+0085 all give `""`. The check order Host 400 -> Origin 403 -> token 401/ping -> route 404 -> Content-Type 415 is unchanged (`Evaluate` was not edited). A non-ASCII path now becomes `""`, which unauthenticated gives 401 and authenticated gives 404. That is the same status as before, because no route or core name ever accepted non-ASCII (`IsValidCoreName` is `[a-z0-9.-]`). No auth-visible change.
2. **HttpListener probe** (`$env:TEMP\wp19a-auditor-probe`, OS-chosen loopback ports 60094/60260, outside 51000-51300, ACP 1252, .NET 8.0.33 and .NET Framework 4.8.9363.0). `RawUrl` for `C2 85` is `002F 0061 00C2 2026 0062`; for `E2 80 A8` it is `002F 0061 00E2 20AC 00A8 0062`. The machine is not on a UTF-8 ACP, so the U+0085/U+2028 decoding is inferred (WP-1.8b F2); under the new rule it does not matter which ACP decoded the bytes. The query token case logs `GET /ping?<query>`.
3. **Method field.** A non-token method never reaches the app on either TFM. http.sys answers `HTTP/1.1 400 Bad Request` for method bytes `C3 A9`, `C2 85`, `01`, TAB and CR. So `method` cannot carry a space, CR/LF or non-ASCII into the log.
4. **RequestLogText edge cases.** `(null,null,null)` gives `" "`; `("","","")` gives `" "`; `("POST","/a?b?c"," s?t=1")` gives `POST /a?<query> s?t=1` (the suffix passes through unfiltered, by design). `("GET","?token=x","")` gives `GET ?<query>`. `("GET","/run?",null)` gives `GET /run?<query>`. It never throws.
5. **Other `ShimLog` calls in HttpServer.cs** (sweep): :237 logs `RemoteEndPoint` (IP:port, not client text). :264/:273/:278/:321 go through the helper. :413 is the response line (F1). The rest are constant text plus an exception. No line prints `RawUrl`, `Url`, the query, a header value or the token. `request.RawUrl` has 1 hit (the `CanonicalPath` call). The body line uses `SessionSecret.WithoutToken(body)`, and the probe confirms that the `token` member is stripped.
6. **Launcher.** All three fail-closed paths return before `FindFreePort`, `_startProcess` and `PublishStampPort` (McpServerLauncher.cs:242-247). The existing tests `Start_NoSecret_FailsClosed` (probed == 0, no stamp) and `Start_TokenSourceThrows_FailsClosed` (`_starts` empty) still pass. `CreateStartInfo` against the HEAD initialiser: FileName, Arguments, `UseShellExecute=false`, `CreateNoWindow=true`, `RedirectStandardOutput=true` and `RedirectStandardError=true` are identical, then `ApplyChildEnvironment`. `WorkingDirectory` is still set in `StartRealProcess` afterwards, unchanged. The token is never in `Arguments` (A12 is killed). `new ProcessStartInfo` appears exactly once in the shim (McpServerLauncher.cs:406, inside `CreateStartInfo`). `process.Start()` appears only at :807.
7. **Tests.** Fake tokens only (`Hex`, `Hex64` constants). `ExePath` is the fake `C:\harness\mcp\...`. The stamp dir is a `Path.GetTempPath()` GUID dir. The `CreateStartInfo` test builds a psi only (the port 51200 is an argument string, never bound). No test calls `ShimLog.Init` (only a comment in ShimLogTests.cs), so no `ShimLog` write reaches `%LOCALAPPDATA%`. The five files contain no raw U+0085/U+2028/U+2029: their non-ASCII is only the pre-existing U+2014/U+00A7 in comments, and added diff lines with non-ASCII = 0. Test inputs use `\u`/`\U` escapes or `(char)` casts.

## Mutants (separate copy `$env:TEMP\wp19a-auditor-mut`, `--no-incremental` build per mutant; filter `HttpRouting|HttpServer` (313) for routing/server mutants, `McpServerLauncherTests` (48) for launcher mutants)

| id | mutation | result |
|---|---|---|
| A1 | `c > 0x7E` back to `c == 0x7F` | killed: `Failed: 6, Passed: 296, Skipped: 11, Total: 313` (the 11 skips were HttpServer port tests colliding with my concurrent background run; later runs show 0 skips) |
| A2 | `c >= 0x7E` | killed: `Failed: 2` (`"/a~b"`, `"/~"`) |
| A3 | `c == 0x7F \|\| c > 0xFF` | killed: `Failed: 2` (`"/a\x0085b"`, `"/aéb"`) |
| A4 | helper skips `PathForLog` | killed: `Failed: 3` |
| A5 | helper drops the suffix | killed: `Failed: 3` |
| A6 | helper swaps method and path | killed: `Failed: 7` |
| A7 | reason carries `ex.Message` | killed: `Failed: 1` (`Start_TokenSourceThrows_FailsClosed`) |
| A8 | extra `Log("x", ex)` in the throw path | killed: `Failed: 1` |
| A9 | null source reports "malformed" | killed: `Failed: 1` (`Start_NoSecret_FailsClosed`) |
| A10 | malformed reason echoes the token | killed: `Failed: 7` |
| A11 | `CreateStartInfo` without `ApplyChildEnvironment` | killed: `Failed: 1` (`CreateStartInfo_PutsTheTokenOnlyInTheEnvironmentBlock`) |
| A12 | token appended to `Arguments` | killed: `Failed: 1` |
| A13 | `RedirectStandardError = false` | killed: `Failed: 1` |
| A14 | `StartRealProcess` inline initialiser, no env | **survived**: `Failed: 0, Passed: 48` (F3, declared) |
| A15 | reject call site prints raw `path` | **survived**: `Failed: 0, Passed: 313` (F2, declared) |
| A16 | fail-closed line drops the reason | killed: `Failed: 9` |

14 of 16 killed. Both survivors are the residuals spec section 6 names.

## Reproduced verification (snapshot, one at a time)

- Shim `Debug R24` (also with `--no-incremental`): `0 Warning(s)` `0 Error(s)`
- Shim `Debug R25` (also with `--no-incremental`): `0 Warning(s)` `0 Error(s)`
- Core `Debug R24`: `0 Warning(s)` `0 Error(s)`. Core `Debug R25`: `0 Warning(s)` `0 Error(s)`
- Tests.Revit `Debug R24`: `0 Warning(s)` `0 Error(s)`
- `scripts\run-unit-tests.ps1` (full, unfiltered): `Passed!  - Failed:     0, Passed:  2385, Skipped:     1, Total:  2386, Duration: 1 m 3 s - RvtDevHarness.Tests.Unit.dll (net8.0)`
- HEAD baseline (five files at `1d32ca7` blobs): `Passed!  - Failed:     0, Passed:  2363, Skipped:     1, Total:  2364`. The delta is +22 (F4).
- Done greps (Select-String): HttpServer.cs `logPath` 0, `HttpRouting\.RequestLogText\(` 4, `request\.RawUrl` 1. McpServerLauncher.cs `CreateStartInfo\(` 2, `ReadToken\(out` 2. Doc comments spelling either name with a parenthesis: 0.
- Red proofs (spec item 5) are reproduced by mutants A1, A4, A11 and A7.

## Rail probes

- Zero-dependency: the shim csproj is unchanged from HEAD. Its PackageReferences are only the reference-only `Nice3point.Revit.Api.*` packages with `ExcludeAssets=runtime`. No `InternalsVisibleTo`.
- No dialogs: `TaskDialog`/`MessageBox` hits in the shim are only the RibbonState.cs comment.
- Loopback only: `PrefixFor` is still `"http://127.0.0.1:" + port + "/"` (HttpRouting.cs:84-85), and the non-loopback refusal at HttpServer.cs:234-244 is untouched.
- Gate and guard: the diff touches no gate, guard, permit or preview code. No protocol path is added. `Start` is still reached only from the ribbon command.
- Token: not in argv (A12), not in any log line (A7, A10, plus the path probe), and the exception object is never handed to the sink (`_exceptions` all null).

## H1 live checks for the human (after a shim reinstall with Revit closed, then a restart)

| # | check | expected |
|---|---|---|
| H1-a | `curl.exe -s -o NUL "http://127.0.0.1:<httpPort>/run?token=abc"` | `shim.log` shows `HttpServer rejected POST /run?<query>: 401` (or GET), and no `abc` |
| H1-b | `curl.exe -s -o NUL --path-as-is "http://127.0.0.1:<httpPort>/a%C3%A9"`, plus a raw-byte target sent with a small TCP client | the reject line shows an empty path (`rejected GET : 401`) |
| H1-c | the MCP ribbon button with an unusable secret (if one can be arranged) | exactly one `MCP server: no usable session secret (...); not started - fail closed.` line, no stack trace |
| H1-d | the MCP ribbon button normally | the server starts healthy (backstop for A14: the env block still carries `RVTHARNESS_TOKEN`) |

## Carry-forward

- F1: raw U+2028/U+0085/U+2029 inside authenticated body and response JSON reach `shim.log` text lines. Fix centrally in `ShimLog.BuildTextLine`.
- F2/F3: grep-only pins for the four HTTP log call sites and the `StartRealProcess` builder call. They need a log-sink seam to become testable.
- WP-1.8b F3-F8 and WP-1.3c-i F3-F8 stay as those audits ruled.

## Spec quality notes

- The spec counted +21 tests. The implementation adds 22 (F4). Fine, but the count criterion should say "at least".
- Verification 4 relies on a filtered run. Rows with C1 control chars in their display names are silently dropped by the filter (F8), so a table change should be judged by the unfiltered total.
- The threat-model table puts the HTTP method out of scope. My probe shows http.sys already blocks any non-token method on both TFMs, so that ruling is safe. Record it as evidence rather than an assumption.