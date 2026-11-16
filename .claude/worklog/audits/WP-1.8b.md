# Audit WP-1.8b - `POST /core/{name}`, pipe `core.*`, raw-target routing, RunScope hardening [sec]

VERDICT: PASS

No blocker or major findings. There is 1 minor finding and 7 notes. Every prescribed change in spec sections 5.1 to 5.4, plus Amendment A2 items 1 to 4, is present and matches the spec. A2 item 5 is open, and that is accepted (see F6). All builds are clean: shim R24/R25, core R24/R25 and Tests.Revit R24 each report 0 warnings and 0 errors. The full unit suite reproduces at Total 2343 and Failed 0. Against a baseline (the same snapshot with the six files reverted to their HEAD blobs) that is +318 tests, well above N >= 60. Of 12 production mutants, 11 are killed. The survivor is the log call-site mutant (F1), which the implementer had already flagged as not test-proven. I probed HttpListener myself on net8 (pwsh 7) and on net48 (Windows PowerShell 5.1). On both runtimes `RawUrl` delivers the raw bytes ANSI-decoded and undecoded, and nothing is percent-decoded before `CanonicalPath`. That matches RS-13.

## Snapshot identity

The snapshot is `$env:TEMP\wp18b-audit-tree`. I compared it against the real repo's index with `git hash-object` vs `git rev-parse :<path>`. All six WP files match their staged blobs: HttpRouting.cs b4eaba413c, HttpServer.cs 5f2d15cd77, ShimApp.cs 06ddf159e1, ShimLog.cs e15566f7ef, HttpRoutingTests.cs 07da4d0396, PipeServerAuthTests.cs 60c1c749fc. `PipeServer.cs`, `SessionSecret.cs` and `RvtDevHarness.Shim.csproj` equal HEAD 3d7abd7 (unchanged). `git diff --cached --stat` over the six paths reports `6 files changed, 1156 insertions(+), 22 deletions(-)`. Nothing else in Protocol, Core, Cli or Mcp is part of this WP, and the shim csproj is untouched. I ran builds, tests and probes only in the snapshot or in further copies (`$env:TEMP\wp18b-mut`, `$env:TEMP\wp18b-base`). The only write to the real repo is this file.

## Findings

| id | sev | file:line | what | evidence / failure scenario | minimal fix |
|---|---|---|---|---|---|
| F1 | minor | src/RvtDevHarness.Shim/HttpServer.cs:264,273,278,321 | No test protects the four log call sites that must print `logPath` (`PathForLog`) rather than the raw target. If any of them regresses to `path` or `request.RawUrl`, the query string reaches `shim.log`/`shim.clef` again. A misbehaving client could put the token in that query. The pure `PathForLog` table is tested; the wiring is not. | Mutant M8 replaced `logPath` with `request.RawUrl` in the reject line. Filtered run: `Passed! - Failed: 0, Passed: 800, Total: 800`, so it survived. Scenario: `POST /run?token=<hex>` without a header is answered 401 and logged at Debug before auth, with the token text in the line. | Build each of the four lines with one pure helper, e.g. `HttpRouting.RequestLogText(method, canonicalPath, suffix)`, which applies `PathForLog` internally, and unit-test that helper with a token query. Then the call sites cannot bypass it without changing a tested signature. A file-capturing ShimLog test is not an option because the logger writes under the real `%LOCALAPPDATA%`. |
| F2 | note | src/RvtDevHarness.Shim/HttpRouting.cs:116-121 | `CanonicalPath` refuses below 0x21, 0x7F, `%`, `\` and `#`, but passes every char >= 0x80. HttpListener ANSI-decodes the raw target bytes (`PtrToStringAnsi`), so what reaches the log text line depends on the machine code page. Under ACP 1252 no line-break char can appear. Under the "UTF-8 for worldwide language support" setting (ACP 65001), bytes `C2 85` / `E2 80 A8` would decode to U+0085 / U+2028. Those would reach the unescaped `shim.log` text line pre-auth, through the 401 reject log line. The CLEF line is JSON-escaped and stays safe. Routing is unaffected, because no route or core name accepts non-ASCII. | My probe (scratch listener on 55851-55882, raw TcpClient) gave the same result on net8.0.33 and on net48 (4.0.30319.42000), ACP 1252. Byte 0x85 arrives as U+2026, `E2 80 A8` arrives as `00E2 20AC 00A8`, `C3 A9` arrives as `00C3 00A9`, and 0x1B/0x7F/0x8D are refused by http.sys (400, listener not fired). The class doc says the result "carries no control character into a log line", which is true only for C0 controls and DEL. | Add `c > (char)0x7E` to the refusal set in `CanonicalPath`. No valid route contains non-ASCII, so routing does not change. Add `"/a\u0085b"`, `"/a\u2028b"` and `"/a\u00e9b"` to `CanonicalPath_Table_Rejected` and move `"/core/\u00e9"` out of `_ReturnedUnchanged`. |
| F3 | note | src/RvtDevHarness.Shim/ShimLog.cs:242,301-324 | Chain-aware `Dispose` is correct for same-thread, out-of-order and double dispose, and a foreign-thread dispose no longer corrupts the disposing thread. One gap remains: when a scope is disposed on a thread other than the one that entered it, the entering thread's `_current` still points at the disposed scope. `Current`/`CurrentRunId` do not skip disposed scopes, so later log lines on that thread keep the old tag until the next Enter/Dispose there. | None of the three call sites can trigger this. `HttpServer.Handle:361` and `PipeServer:337` use synchronous `using var` with no `await`, and `HarnessEventHandler.Execute:113` is a UI-thread method-level `using var`. My test `RunScope_PredecessorDisposedOnAnotherThread_IsSkippedWhenRestoring` covers the foreign dispose of a PREDECESSOR. It does not cover the foreign dispose of the CURRENT scope. | Optional: make `Current` return the first non-disposed scope on the chain, or document "dispose on the entering thread" as a precondition next to "Always use with `using`". |
| F4 | note | spec section 7 verification 6 | `Select-String ... HttpRouting.cs -Pattern 'Regex'` returns 1 hit, not "no hit": the doc comment of `IsValidCoreName` says "no regex", and Select-String is case-insensitive. A case-sensitive `rg 'Regex'` finds no match. The code is conformant. | `Regex in HttpRouting: 1` (Select-String), Grep tool `Regex`: no matches. | Spec template: use `-CaseSensitive` or grep for `System.Text.RegularExpressions`. |
| F5 | note | src/RvtDevHarness.Shim/HttpRouting.cs:128-145 (`QueryLogMarker`, `PathForLog`); HttpServer.cs:230 | This is an addition that spec section 5 did not prescribe. Spec 5.3.1 only said the canonical path cannot forge log lines. Replacing the query with `?<query>` in log lines goes beyond that. It is benign and inside the file set, and it closes a real leak: before this WP, `AbsolutePath` dropped the query, so logging the raw target without the marker would have introduced one. It has 10 tests. | `PathForLog_Table` (9 cases) plus `PathForLog_OfACanonicalTargetWithATokenQuery_NeverContainsTheToken`, all green. | None. The orchestrator should record it as an accepted deviation. |
| F6 | note | A2 item 5 (WP-1.8a F1 carry-forward) | A2 item 5 is reported open, and I accept that ruling. The `OverflowException` arm lives in `Protocol/Messages.cs`, and spec section 8 forbids touching Protocol. The unit suite is net8-only, where `1e999` surfaces as `FormatException`, so no test in this WP's two test files can fail without the arm. | n/a | Carry forward to the next WP that touches `Messages.cs`: extract `IsBadPayload(Exception)` and test it with `new OverflowException()`, or add a net48 Protocol test leg. |
| F7 | note (pre-existing, out of scope) | src/RvtDevHarness.Shim/ShimApp.cs:632 | The `RouteRequest` catch logs the client's op verbatim and unbounded: `"ShimApp.RouteRequest failed for op '" + op + "'."`. On the pipe that op is the envelope field. The new 5.4 check returns a constant `unknown op` and cannot throw (`Substring` after a `StartsWith` of the same prefix), so this WP adds no path into that catch. | Code reading only. The new branch at :612-616 echoes nothing. | Later: log `RunScope.Sanitize(op)` or a length only. |
| F8 | note | HttpServer.cs:393-406 | By design (spec 5.3.2) only `core.*` bodies get their `op` member rewritten. For fixed routes the forwarded JSON keeps the body's own `op`, while the router receives the URL op. Core routes on the argument, so this is not a bypass. Any future Core code that reads `op` from the JSON of a fixed route would see client text. | Pre-existing behaviour for fixed routes, unchanged. | None now. If a Core handler ever reads the body `op`, rewrite it for every route. |

## Conformance (spec sections 4, 5, 9, A1, A2)

- 5.1 `CanonicalPath`: covers null/empty, length > 2048, first char not `/`, any char < 0x21, 0x7F, `%`, `\` and `#`. Otherwise the input is returned unchanged. The code at HttpRouting.cs:104-125 matches the spec exactly.
- 5.2.1 `IsValidCoreName`: 1..64 chars, first char `[a-z0-9]`, `[a-z0-9.-]` throughout, no `..`, not `reload`. It uses ordinal ranges only, with no Regex and no culture.
- 5.2.2 `CoreOpForPath`: ordinal `/core/` prefix, `Substring(6)`, no Normalize, so there is no trailing-slash tolerance (mutant M7 is killed).
- 5.2.3 `OpForPost`: the default arm calls `CoreOpForPath(absolutePath)` on the ORIGINAL argument, and the six fixed cases come first, so `/core/reload` and `/core/reload/` stay `core-reload`.
- 5.2.4 `RequiresRunPayload`: exempts only `preview-clear` and the ordinal `core.` prefix. `core-reload`, `core`, `Core.x`, `CORE.x`, `core-x` and ` core.x` all stay true (mutant M6 is killed). Ops reach this function only from `OpForPost`, and the only `core.`-prefixed ops `OpForPost` can return come from `CoreOpForPath`. So nothing is widened for non-core ops.
- 5.2.5 `WithOp`: parse and serialize happen inside one try. The result is null for a non-object or for Infinity. An existing key keeps its position. The hand-rolled `JsonCodec.ReadObject` uses `result[key] = value` (last duplicate wins, and the escaped `"\u006fp"` key decodes to the same key `op`), so the forwarded JSON always holds exactly one `op`, equal to the URL op (tests `WithOp_DuplicateOpKeys_EndUpAsOneUrlOp` and `CoreRoute_AnyBodyOp_IsOverwrittenByTheUrlOp` x4; mutants M4 and M11 are killed). A nested `op` is left alone, as intended.
- 5.2.6 `UnknownRouteMessage` is updated, and the `Evaluate` body is unchanged apart from its doc comment.
- 5.3: HttpServer.cs:229 reads `CanonicalPath(request.RawUrl)`. No code reads `request.Url` any more (the only `AbsolutePath` hit is the comment at :225). The core rewrite block (:393-406) sits after the `WithoutToken` null check and before `_routeRequest`.
- 5.4: ShimApp.cs:612-616 is placed exactly after the `core-reload` block and before `_coreHost?.HandleRequest`. It returns a constant `unknown op` and echoes nothing (`IsValidCoreName` in ShimApp: exactly 1 hit).
- A2.1: `RunScope` is `internal sealed` (ShimLog.cs:217). Users outside the shim in `src`: none. The shim has no InternalsVisibleTo, and the tests link-compile the file.
- A2.2: `Dispose` is chain-aware (:301-324). It has 2 required tests plus 1 extra (`RunScope_OutOfOrderDisposal_LeavesNoStaleScope`, `RunScope_AfterOutOfOrderDisposal_AFollowingRequestOnTheSameThreadSeesNone`, `RunScope_PredecessorDisposedOnAnotherThread_IsSkippedWhenRestoring`).
- A2.3: the pipe tests (a) `Scope_AuthedRequest_RouterRunsInsideIt_AndItIsGoneAfterwards`, (b) `Scope_UnauthenticatedRequest_AndPings_NeverEnterAScope` and (c) `Scope_TwoSuccessiveConnections_DoNotLeakATag` are present, plus the HTTP test `HttpRequestScope_IsDisposedAfterTheResponse_AndNoLaterRequestSeesIt`. That test is order-independent: it enters and checks its own scope, with no fixture-order dependency.
- A2.4: `using var runScope = RunScope.Enter(parsed.RunId, parsed.Id);` (HttpServer.cs:361) still follows `parsed.Op = op;` (:356), with only a comment between them, inside the `try`. The `SetUp` stub fields that record the scope are preserved.
- A2.5: open, see F6.
- All three `RunScope.Enter` call sites exist and are disposed on every path through `using var`: HttpServer.cs:361, PipeServer.cs:337 and HarnessEventHandler.cs:113.
- Check order (Host 400, then Origin 403, then token 401, then route 404, then Content-Type 415) is unchanged: HttpRouting.cs:343-374. Route resolution happens only after `if (!authed) return 401`. `IsPing` evaluates the path before the token, but it only distinguishes `GET /ping` exactly, which is public by design. So an unauthenticated caller cannot tell a valid core name from an invalid one, nor a 404 from a 415 (test `Evaluate_CoreName_WithoutAValidToken_Is401_WhetherOrNotTheNameExists` plus `CoreRoute_InvalidTargets_AreNeverRouted_404WithToken_401Without` on the real listener).
- Behaviour change (fixed routes with a query or an alternate spelling now give 404): no in-repo client sends one. `HttpTransport.cs` posts plain `/ping`, `/run`, `/query`, `/eval`, `/preview` and `/preview/clear` (`SnippetPlumbing.cs:230`, `PreviewCommand.cs:130`). A grep for `127.0.0.1:...<route>?` across `scripts`, `.claude\skills`, `src\RvtDevHarness.Mcp` and `templates` found no match. The only `?` targets in the tree are in the WP's own tests.

## Reproduced verification (in the snapshot)

| command | result |
|---|---|
| `dotnet build src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj -c "Debug R24" -p:SkipAddinDeploy=true --no-incremental` | exit 0, `0 Warning(s)` `0 Error(s)` |
| same, `-c "Debug R25"` | exit 0, `0 Warning(s)` `0 Error(s)` |
| `dotnet build src\RvtDevHarness.Core\RvtDevHarness.Core.csproj -c "Debug R24"` / `"Debug R25"` | exit 0 / exit 0, `0 Warning(s)` `0 Error(s)` each |
| `dotnet build tests\RvtDevHarness.Tests.Revit\RvtDevHarness.Tests.Revit.csproj -c "Debug R24"` | exit 0, `0 Warning(s)` `0 Error(s)` |
| `dotnet build tests\RvtDevHarness.Tests.Unit\... -c Debug --no-incremental`, then `dotnet test --no-build` (full) | `Passed!  - Failed:     0, Passed:  2341, Skipped:     2, Total:  2343, Duration: 1 m 2 s - RvtDevHarness.Tests.Unit.dll (net8.0)` |
| skipped: `Resolve_LinkedTokenFile_IsRefused` (no symlink privilege, known) and `TryBind_LogsEachFailedAttemptAtTheCallersLevel` ("Ports 52140/52141 are not both free", environmental); re-run alone | `Passed!  - Failed:     0, Passed:     1, Skipped:     0, Total:     1` |
| baseline (`$env:TEMP\wp18b-base` = snapshot with the six files at HEAD blobs, byte-exact) full suite | `Passed!  - Failed:     0, Passed:  2024, Skipped:     1, Total:  2025` -> N = 2343 - 2025 = **+318** |
| filter `HttpRoutingTests|HttpServerAuthTests|PipeServerAuthTests`: baseline vs staged | `Total:   174` -> `Total:   363` (both `Failed: 0`) |
| verification 6 greps | `AbsolutePath` in HttpServer.cs: only the comment at :225. `Regex` in HttpRouting.cs: 1 case-insensitive comment hit (F4), 0 code. `IsValidCoreName` in ShimApp.cs: exactly 1 |

The implementer's numbers (2343 total, 1 skipped) reproduce. My second skip is the environmental port collision, which passes when re-run.

## Mutants (scratch copy `$env:TEMP\wp18b-mut`; filter `HttpRouting|HttpServerAuth|PipeServerAuth|ShimLog|HttpGate`, 800 tests)

| id | mutation | result | first failing tests |
|---|---|---|---|
| M1 | `CanonicalPath` accepts `%` | killed (3) | `CanonicalPath_Table_Rejected("/a%2fb")`, `("/a%2Fb")`, `("/a%2e%2e")` |
| M2 | `IsValidCoreName` accepts `reload` | killed (2) | `IsValidCoreName_Rejects_reload`, `OpForPost_CoreReloadStaysTheFixedKernelRoute("/core/reload")` |
| M3 | `..` rule removed | killed (2) | `RawTarget_core-a-dotdot-b`, `IsValidCoreName_Rejects_a..b` |
| M4 | `HttpServer` skips `WithOp` | killed (8) | `CoreRoute_AnyBodyOp_IsOverwrittenByTheUrlOp(core-reload/ping/preview)` |
| M5 | `Dispose` restores `_previous` (pre-A2) | killed (7) | `RunScope_PredecessorDisposedOnAnotherThread_IsSkippedWhenRestoring`, ... |
| M6 | `RequiresRunPayload` exempts the `"core"` prefix (incl. `core-reload`) | killed (3) | `RequiresRunPayload_HoldsForEveryOtherOp("core-reload")`, `_IsTrueForCoreLookalikes("core")` |
| M7 | `CoreOpForPath(Normalize(path))` (trailing slash tolerated) | killed (4) | `OpForPost_CoreNearMisses_AreNull("/core/x/")`, `RawTarget_core-x-slash` |
| M8 | reject log line prints `request.RawUrl` instead of `logPath` | **survived** (800/800) | none, see F1 |
| M9 | first-char rule removed | killed (7) | `RawTarget_core-dot`, `RawTarget_core-dash-x`, `IsValidCoreName_Rejects_dot` |
| M10 | first char `/` not required (absolute-form accepted) | killed (4) | `CanonicalPath_Table_Rejected("http://127.0.0.1:1/run")`, `("http://example.invalid/core/x")` |
| M11 | `WithOp` keeps an existing body `op` | killed (8) | `WithOp_DuplicateOpKeys_EndUpAsOneUrlOp`, `WithOp_ReplacesOp_InPlace_...` |
| M12 | `Dispose` does not skip disposed predecessors | killed (7) | `RunScope_PredecessorDisposedOnAnotherThread_IsSkippedWhenRestoring`, ... |

The ShimApp 5.4 check cannot be unit-tested (it uses Revit types), so I made no mutant for it. It is covered by `IsValidCoreName` (M2, M3, M9) and by row H1-4 below. Red proof: before the change `/core/status` is 404 (the baseline `OpForPost` default arm returns null), so tests 3, 6, 7, 9 and 12 fail by construction. The mutants above show that each new assertion is tied to the behaviour the spec names.

## Rail probes

| probe | result |
|---|---|
| `/core/*` with no, wrong or duplicate token | 401 before route resolution (HttpRouting.cs:360-363 precedes :365). Real-listener tests assert 401 without a token for every invalid target and 404 with a token, with `_routeCalls==0`. |
| Body claims `op` = `run`/`core-reload`/`ping`/`preview`/`core.other` on `/core/status` | The router receives `core.status`, and the forwarded JSON `op` is `core.status` (M4/M11 killed). The token member is stripped (test 7). |
| `core.reload` alias of the kernel swap | Refused by `IsValidCoreName` (M2 killed). `core-reload` contains no `.`. `/core/reload.` gives the generic `core.reload.`, which is not the kernel route (test 12). |
| Encoded or dot-segment spellings that net48 `AbsolutePath` would collapse to `/run` (`/core/%2e%2e/run`, `/core/../run`, `//run`, `/run%2f`, `/%72un`, `/run\`) | 404 on the raw target (`FixedRoutes_RawTargetRules_NearMissesAre404_AndNeverRouted`). My own net48 and net8 listener probe confirms `RawUrl` is not percent-decoded on either runtime. |
| Absolute-form / `OPTIONS *` | `CanonicalPath` returns `""` (M10 killed). `OptionsAsterisk_IsNeverRouted_404WithToken_401Without` passes. |
| Protocol path to a human-only control (gate, guard, permit, ribbon) | The new code reaches only `CoreHost.HandleRequest` (existing). The diff references no `TransactionGate`, `SaveSyncGuard`, `PendingChangeStore` or `CommandInvoker` member. `core.*` never reaches `CommandInvoker` from the shim. |
| Hot-loaded type spoofing a name / reflection to an internal member | Not touched by this WP (no loader or invoker change). `RunScope` becoming internal reduces public surface. |
| Shim zero-dependency / dialogs | The shim csproj equals HEAD (no new PackageReference). The shim has no InternalsVisibleTo. The only `TaskDialog`/`MessageBox` text in the shim is the existing "never a dialog" comment in RibbonState.cs. |
| Log leakage | The request path is logged only through `PathForLog` (4 sites). The token never appears: it is header-only, and the body is logged through `WithoutToken`. The call sites are not test-protected (F1). Non-ASCII text can reach the text log pre-auth, depending on the code page (F2). |
| Pipe `core.<invalid>` | Constant `unknown op`, echoes nothing (code reading; H1-4). |

## Spec quality notes

- Section 9 "Done" says "the five section 4 paths", but A2 makes it six. Verification 6 (`'Regex'` with case-insensitive Select-String) cannot return "no hit" while the doc comment says "no regex" (F4).
- Section 5.1 defines `CanonicalPath` on C0 controls only. It should state the policy for chars >= 0x80, given that RawUrl is ANSI-decoded and depends on the code page (F2).
- Section 6 test 9 expected `/core/..` might be answered 400 by http.sys. RS-13 shows that target reaches the listener (200) on both runtimes, so the real answer is 404. A1 already makes RS-13 authoritative.
- The spec never mentions query-string scrubbing in logs. Moving to `RawUrl` makes it necessary, and the implementer added it unprompted (F5). Future specs that change what is logged should name the log scrub explicitly.
- Section 6 "Router-level ShimApp.RouteRequest is not unit-reachable" is accurate. The pipe name rule therefore rests on H1-4 alone.

## H1 live checks for the human (Revit 2024 net48, and once on Revit 2025)

| # | action | expected |
|---|---|---|
| H1-1 | After `reload-core` of the 1.8a core: `curl.exe -s -X POST -H "X-RvtHarness-Token: <token>" -H "Content-Type: application/json" -d "{}" http://127.0.0.1:<httpPort>/core/status` | `type:"result"`, `op:"core.status"`, `ok:true`, `data` with five keys |
| H1-2 | The same request with `/core/Status`, `//core/status`, `/core/a%2fb`, `/core/%2e%2e/run`, `/run?x=1` (use `curl --path-as-is`) | 404 `unknown route ...` on net48 AND net8, nothing in the journal |
| H1-3 | The same targets without the token header | 401 for each (or http.sys 400 for the http.sys-rejected ones) |
| H1-4 | A pipe request `{"v":2,"op":"core.Bad","id":"p","token":"<token>"}`, and then `core.reload` | `type:"error"`, message exactly `unknown op` (no echo) |
| H1-5 | CLI `rvtharness query`/`eval`/`preview`/`preview --clear`/`reload-core` | unchanged behaviour (fixed routes still match) |
| H1-6 | `shim.log` after H1-2/H1-3 with a `?token=abc` query | lines show `?<query>`, never `abc` |

## Carry-forward

1. F1: route the four log lines through one tested pure helper (next HttpServer touch).
2. F2: refuse chars > 0x7E in `CanonicalPath` (one-line change plus three test cases).
3. F6 / WP-1.8a F1: still open. Test the net48 `OverflowException` arm through an extracted predicate or a net48 Protocol leg (next Messages.cs touch).
4. F3: optional `RunScope.Current` that skips disposed scopes, or a documented same-thread precondition.
5. F7: sanitize the op in the `RouteRequest` catch log (pre-existing).
6. Still open from WP-1.8a: F2 (DepthOf string-leaf test) and F3 (null-handler seam in CoreRouter).