VERDICT: PASS (0 blocker, 0 major, 2 minor, 5 note)

# Audit WP-1.7: ShimLog RunScope (per-request run/request ids in log lines)

Auditor: independent, read-and-run only. Date 2026-11-10. Spec `.claude\worklog\wp\WP-1.7.md`; plan Phase 1 item 9.

## Snapshot identity

- Built and tested only in `$env:TEMP\wp17-audit-tree`. Each of the six WP files there equals the staged blob (`git hash-object` of the snapshot file == `git rev-parse :<path>`). Staged blobs: `ShimLog.cs` ae7d75646b, `HarnessEventHandler.cs` b1446a5d2b, `PipeServer.cs` 63e72d1470, `HttpServer.cs` 11833d57c2, `ShimLogTests.cs` 8f77df836e, `HttpRoutingTests.cs` e5d3b906e7. The files use LF line endings in both the index and the snapshot.
- HEAD moved during the audit, from 38cb763 to 4bfcde3, when WP-1.4e (e1fe2cf) and WP-1.3a (83e1fe5) were committed. Neither commit touches any of the six files. `git diff --cached --numstat` over the six files is identical before and after the move: HarnessEventHandler 13/0, HttpServer 5/0, PipeServer 5/0, ShimLog 145/9, HttpRoutingTests 41/0, ShimLogTests 241/0.
- Sibling agents staged other files mid-audit (`CliEnvironment.cs`, `McpServerLauncher.cs`, `SessionSecret.cs`, `ShimApp.cs` and tests). They are not part of this WP and not part of the snapshot.

## Findings

| id | sev | file:line | what | evidence | suggested fix |
|---|---|---|---|---|---|
| F1 | minor | `src\RvtDevHarness.Shim\ShimLog.cs:217` | `RunScope` is `public` (the spec prescribes it), but nothing outside the shim assembly needs it. Core references only Protocol, and the tests link-compile the file. Being public lets IronPython code (`pyhost.py` does `clr.AddReference("RvtDevHarness.Shim")`, plan Phase 2.4) and impls call `RunScope.Enter` without reflection to put any sanitised run tag on kernel lines, including SECURITY lines, that later run on the same thread. That is no new capability, because `ShimLog` is already public and its free-text messages are unsanitised. It is still surface the WP-1.4e convention (minimal public surface) would not add. | Grep: `RunScope` is referenced only from `ShimLog.cs`, `HarnessEventHandler.cs`, `HttpServer.cs`, `PipeServer.cs` and the unit tests. `public static class ShimLog` is at `ShimLog.cs:36`. | Make it `internal sealed class RunScope`. All callers are in the same assembly, and the unit project compiles the file in. The spec should be amended to say so. Not blocking. |
| F2 | minor | `src\RvtDevHarness.Shim\PipeServer.cs:337` (no test) | No test covers the pipe insertion. Mutants M14 (pipe `Enter` removed) and M15 (pipe `Enter` moved above `authed`) both survive the 202-test fixture set. The spec deferred this to H1 because `PipeServerAuthTests.cs` belonged to WP-1.2b. WP-1.2b is now committed, and `PipeServer.cs` is link-compiled, so a unit test is feasible: probe P7 below does it in about 40 lines. Also, leak mutant M7b (HTTP `using` dropped) is killed only by accident, through `RunScope_IsPerThread` landing on a pool thread the HTTP test had polluted. That depends on test order and is not intended coverage. | Mutant table below; probe P7 passes on the WP code. | Follow-up (or WP-1.8b if the PM agrees): add a `PipeServerAuthTests` case in which the stub router records `RunScope.CurrentRunId`/`CurrentReqId` (authenticated run gives the ids; unauthenticated run gives a router-call count of 0; authenticated ping gives a null scope; the next run without a runId gives null). Add one HTTP case asserting `RunScope.Current` is null inside a fresh `Task.Run` after a request. Not blocking: the spec explicitly deferred it. |
| F3 | note | `ShimLog.cs:295-304` (`Dispose`) | The engineer called the stale case unreachable. It is unreachable for harness code: all three `Enter` calls are method-level `using var` on synchronous paths. It is reachable for any code that holds an inner scope and disposes it after its outer scope (Python or impl code, see F1). The disposed outer scope then becomes current again and stays current on the UI thread across later `Execute` calls, until Revit restarts. | Probe P6: `outer=Enter(A)`, `leaked=Enter(X)`, `outer.Dispose()` leaves Current null (good). Later, `leaked.Dispose()` gives `stale=A`; the next `using (Enter(C)){}` gives `afterNext=A`; a "ribbon click" line written after that has `HarnessRun=A`. | Make `Dispose` chain-aware: walk from `_current` through `_previous`; if `this` is found, set `_current = _previous` (this also unwinds leaked inner scopes); if not found, do nothing (the scope was already unwound). Only log attribution is affected. |
| F4 | note | `ShimLog.cs:276` (`':'` allowed) | Because `:` is in the allowed set, a token holder can get `SECURITY:` inside the tag: `[run=..._SECURITY:_forged_]`. A naive `Select-String 'SECURITY:'` over `shim.log` then flags every line of that request. Only false positives are possible. Spaces become `_`, so `SECURITY: ` (with the space) and the line prefix cannot be forged, and `RailSnapshot.SecurityLineCount` counts messages, not formatted lines. This adds nothing new: the pre-existing `HttpServer request:`/`PipeServer request:` Debug lines already log the raw `runId`, spaces included. | Probe P3 text line: `... (S4242/sess0001) [run=x___2026__ERR___S1_abcd1234__SECURITY:_forged_] SECURITY: inside`. | Optional: drop `:` from the alphabet. The plan's minted ids (`yyyyMMddTHHmmssfff-<8hex>`) do not need it. Human greps should anchor on `) SECURITY:` or `] SECURITY:`. |
| F5 | note | `HarnessEventHandler.cs:113` | `RunScope.Enter` runs outside `Execute`'s try, which bears on the rule that `Execute` must never throw. It can only throw on out-of-memory: `Sanitize` allocates at most 64 chars and handles null. If it ever threw, the slot would not be released. | Code reading; P1 fuzz (20 000 inputs, 1 MB input) shows no throw. | None required. A later edit could wrap the `Enter` call in the try at zero cost. |
| F6 | note | design | A nested message pump inside a work item (Revit progress UI, or hot-loaded code calling WPF `ShowDialog`) runs other UI-thread handlers while `Execute`'s scope is active. For example, an options-bar click handler's log line would be tagged with the run. `DocumentChanged`/`PreviewStaleness` lines fired by the run's own commits are tagged too, which is arguably correct. | Reasoning: `[ThreadStatic]` is per thread, not per call stack. | Accept. Mention it in the H1 log reading. |
| F7 | note | design / Phase 3 | Run ids are attribution, not authentication. Any token holder can tag its lines with another run's id, so the Phase 3 `rvtharness watch <runId>` merge on `HarnessRun` can be polluted by a second client. `--run-id` values outside `[A-Za-z0-9._:-]` or longer than 64 characters are stored transformed, so a naive equality match misses them. | Plan lines 299 and 312; `Sanitize`. | Phase 3: validate `--run-id` against the same alphabet and cap (or match against `Sanitize(runId)`), and document that `HarnessRun` is not authenticated. |

No blocker or major findings.

## Conformance (spec section 5)

- 5.1.1-4 `RunScope`: present as prescribed. Shape: `[ThreadStatic] _current`, private ctor, `RunId`/`ReqId`, `Current`/`CurrentRunId`/`CurrentReqId`, `Enter`, `internal Sanitize`, idempotent `Dispose` restoring `_previous`, `internal const MaxLength = 64`. `Sanitize` uses ordinal ranges `A-Z a-z 0-9 - _ . :` and maps everything else to `_`; it truncates before allocating. Fuzz P1 holds: 20 000 random strings (CR, LF, NUL, U+0085, U+2028/2029, bidi U+202E/U+200F, lone surrogates, BOM, fullwidth `［`, brackets, quotes, backslash, braces, random BMP) give output of length `min(64,len)`, only allowed chars and idempotent. A surrogate pair split at the 64 cut gives `a×63 + "_"`. 1 MB of LF gives 64 `_`. `reqId` uses the same rule and cap; mutant M8 is killed.
- 5.1.5 `BuildClefLine`: the 7-arg signature has optional params; `clef["RunId"] = runId;` is unchanged (grep gives exactly 1 hit); `HarnessRun`/`ReqId` are added only when non-null, after `RunId`. P1 shows key order `@t, @mt, Session, RunId, HarnessRun, ReqId`. P2: unsanitised values `@t`, `","@l":"Fatal`, `","RunId":"forged` and `\u2028\u2029\u0085\0\uD800` never add or overwrite a key (count 6, `RunId=="sess"`, no `@l`) and never contain CR/LF. The keys are literals, so a collision with `RunId`/`@t`/`@mt`/`@l`/`@x`/`Session` is impossible.
- 5.1.6 `BuildTextLine`: exact format; tag only when `harnessRun != null`; `ReqId` is not in the text. Golden probe P4 compares the HEAD formula `$"{ts} [{lvl}] (S{pid}/{runId}) {m}" (+ NewLine + ex)` with `BuildTextLine(..., null, ...)` over 3 levels × 6 messages (incl. null, empty, CRLF, `SECURITY: x`) × 3 exception shapes (incl. AggregateException with a CRLF message) × 4 pids (0, -1, 4242, MaxValue). All are byte-identical.
- 5.1.7 `Write`: reads `RunScope.Current` inside `lock (Gate)` after the `_initialized` check. `Init`/`AppendLine`/paths are unchanged. Reading a `[ThreadStatic]` field cannot throw, so no new exception path exists. End-to-end probe P3 (ShimLog private fields pointed at a temp dir by reflection, no `Init`, nothing under the real LOCALAPPDATA) shows lines outside the scope untagged and lines inside it tagged with sanitised ids in both files, `RunId` per-session on every line, and 5 CLEF lines for 5 writes.
- 5.1.8: the summary is updated and true to the code.
- 5.2: `WorkItem.RunId` is captured at the end of the ctor; the ctor signature is unchanged; `RequestDispatcher.cs` is untouched (one construction site, `:87`, called synchronously on the transport thread from `Dispatch`). The method-level `using var runScope = RunScope.Enter(item.RunId, item.Id);` sits between the no-item return and the `try`. **The `try`/`catch`/`finally` text of `Execute`, from `try { if (item.Abandoned)` to the end of the method, is byte-identical to HEAD** (substring comparison, 3650 chars, `identical=True`). `RailTamper.ShapeResponse`, `outerChanged` and `Release` are unchanged, so WP-1.4d's behaviour-identity holds.
- 5.3 Pipe: one `using var` after the `if (!authed) {...return;}` block and before `// What the router ... never carries the envelope token.` The parse → version → auth → ping order, the minimal unauthenticated ping, the router-free `unauthorized`, the scrubbed `RequestLogLine`, the buffers and the create-failure back-off are untouched (5-line diff).
- 5.4 HTTP: one `using var` right after `parsed.Op = op;`, inside the `try`. The order Host 400 → Origin 403 → token 401 → route 404 → Content-Type 415 → 413 → parse 400 → shape 400 is untouched (5-line diff).
- 5.5: the threads and writers match, with one wording issue (spec quality note 1).
- Tests (section 6): items 1-9 are present, plus extras (late second dispose, exception restore, no leak to the next request, hostile 1 MB `Enter`, a second HTTP test with a hostile id followed by a request without a runId). N = 28 (ShimLogTests 26, HttpServerAuthTests 2). The 2 existing ShimLogTests are unchanged (0 deleted lines in the file).
- Diff scope: exactly the six section-4 files.
- No `Autodesk`, dialog, async, `Task.` or `await` in `ShimLog.cs`. No PackageReference or InternalsVisibleTo change (shim csproj not in the diff). No Protocol, ErrorCodes or ExitCodes change.

## Rulings on deviations

- Extra tests beyond section 6: allowed. They are additive, Revit-free and do not call `Init`.
- `RunScope` is public: conforms to the spec; see F1 for whether that is wise.
- Lines tagged on the `PipeServer could not prepare the request` error path (inside the pipe scope): fine, the request is authenticated.

## Reproduced verification (snapshot, one at a time, `--no-incremental`)

- Shim `-c "Debug R24" -p:SkipAddinDeploy=true`: `0 Warning(s)` / `0 Error(s)` (DLL written 07:40:15).
- Shim `-c "Debug R25" -p:SkipAddinDeploy=true`: `0 Warning(s)` / `0 Error(s)` (07:40:17).
- Core R24: `0 Warning(s)` / `0 Error(s)`. Core R25: `0 Warning(s)` / `0 Error(s)`.
- Mcp `-c Debug`: `0 Warning(s)` / `0 Error(s)`. Cli: `0 Warning(s)` / `0 Error(s)`.
- Fixtures (`ShimLogTests|HttpRoutingTests|HttpServerAuthTests|PipeServerAuthTests`): `Passed!  - Failed:     0, Passed:   202, Skipped:     0, Total:   202, Duration: 2 s - RvtDevHarness.Tests.Unit.dll (net8.0)`. The same result came from 5 further runs (`--no-build`), 5/5.
- Full unit suite: `Passed!  - Failed:     0, Passed:  1811, Skipped:     1, Total:  1812, Duration: 1 m 2 s - RvtDevHarness.Tests.Unit.dll (net8.0)`.
  - Explanation: in a copy of the snapshot with only the six files reverted to their HEAD blobs, the run gave `Passed!  - Failed:     0, Passed:  1783, Skipped:     1, Total:  1784`. 1812 − 1784 = **28** (≥ 17). The 1784 baseline is HEAD 4bfcde3 content, including the now-committed WP-1.3a and WP-1.4e tests.
- Tests.Revit `-c "Debug R24"`: `0 Warning(s)` / `0 Error(s)`.
- Grep `clef\["RunId"\] = runId` gives 1. Grep `RunScope\.Enter` in `Shim\*.cs` gives 3: `HarnessEventHandler.cs:113`, `HttpServer.cs:355`, `PipeServer.cs:337`.
- Red proof (spec 7.5) is covered by mutants: M9 (HarnessRun over RunId) fails `BuildClefLine_WithScopeIds_*`, and M11 (text tag dropped) fails `BuildTextLine_WithRunId_*`.

## Rail and abuse probes

All probes are in `$env:TEMP\wp17-probe\tests\RvtDevHarness.Tests.Unit\AuditProbeWp17.cs`. Logs went to `%TEMP%\wp17-probe-logs\<guid>`, through ShimLog's private fields set by reflection; `Init` was never called. Test ports were OS-chosen with 51000-51300 skipped. Result: 11/11 pass after correcting one regex in my own P3 (see F4).

- **P1, `Sanitize` fuzz.** 20 000 inputs plus a surrogate pair at the cut plus 1 MB. Result: one physical line, exactly 2 `]` in a tagged text line, idempotent, key set fixed.
- **P2, `BuildClefLine` with unsanitised values.** Result: no forged or duplicated property; output stays valid JSON on one line.
- **P3, `Write` end to end.** A hostile id `x]\r\n2026 [ERR] (S1/abcd1234) SECURITY: forged\u2028` becomes `[run=x___2026__ERR___S1_abcd1234__SECURITY:_forged_]`. Results:
  - no line break inside the tag;
  - the tag closes only where the builder closes it;
  - the line cannot be made to start with a forged prefix;
  - untagged before and after the scope.
- **P4, golden comparison against HEAD.** Byte-identical with no scope.
- **P5, concurrency.** 16 threads × 200 scoped writes, plus untagged writes interleaved. Result: 3200 tagged lines, each with its own thread's `HarnessRun`/`ReqId`, every untagged line has no tag, and the text and CLEF line counts are equal. No cross-tagging.
- **P6, stale case.** Reachable with a held inner handle (F3).
- **P7, pipe end to end.** Run on the real `PipeServer` over a real pipe with a random pid in the 1.9e9 range.
  - Unauthenticated run with `runId:"EVIL"`: router not called; no `[run=` line contains EVIL.
  - Authenticated ping with `runId:"PINGRUN"`: the ping factory sees a null scope; no `[run=PINGRUN]` anywhere.
  - Authenticated run `id:"q]1", runId:"r-9"`: the router and the ack callback see `r-9`/`q_1`. `[run=r-9] router line` and `[run=r-9] PipeServer response:` are present. `PipeServer request:` is untagged.
  - Next authenticated run with no runId on the same pipe thread: router sees runId null and reqId `q2`. No leak across connections.
  - The 64-hex token appears in neither file.
- **P8, HTTP end to end.** Requests: no token (401), wrong token (401), `/nope` (404), `text/plain` (415), unparseable body (400), `v:999` (400), and a good request.
  - Results: no `[run=NOTOKEN|BADTOKEN|NOROUTE|BADCT` lines. `HttpServer rejected ...` and `HttpServer request:` lines are untagged. `[run=GOODRUN] router line` and `[run=GOODRUN] HttpServer response:` are present. The token is never logged.
  - The `v:999` request is inside the scope by spec (after `parsed.Op`) and only produces a `Respond`, so no tagged line results.
- **Rail independence.**
  - Readers of `RunScope`: only `ShimLog.Write` and `WorkItem`'s ctor. `WorkItem.RunId` is read only by `Execute`'s `Enter`. No gate, guard, permit, `RailSnapshot`, `QuerySandbox`, `PreviewSandbox` or `CommandInvoker` code reads either.
  - `RailSnapshot.SafeError` counts `message.StartsWith("SECURITY:")` before formatting (`RailSnapshot.cs:260`), so `SecurityLineCount` is unaffected.
  - Log consumers: `LogsCommand` (CLI `logs` and MCP `harness_logs`) parses CLEF only and reads `@t/@l/@mt/@x`; extra keys are ignored. No code parses the `shim.log` text format.
- **Thread hops and async.**
  - There is no `async`, `await`, `Task.Run`, `ContinueWith` or timer in `HttpServer`/`PipeServer`/`HarnessEventHandler`/`RequestDispatcher`/`KernelServices`. `HttpServer` uses `ThreadPool.QueueUserWorkItem(_ => Handle(ctx))`, which is synchronous.
  - Core has no `async`, `Task.Run` or `ThreadPool` (grep count 0). `KernelServices.Log` calls `ShimLog` synchronously on the calling thread.
  - `reload-core` (`ShimApp.RouteCoreReload` → `Dispatch`) builds its `WorkItem` under the transport scope, so core Start/Stop lines during a reload are tagged (spec quality note 1).
- **Token.** No added line in the diff references `Token`/`Reveal`/`secret`. The scope stores only the sanitised `runId`/`id`. P7 and P8 confirm the token appears in neither file.

## Mutants

Built in `$env:TEMP\wp17-mut`, each restored after its run. Every run used the 4-fixture filter.

| # | mutant | result |
|---|---|---|
| M1 | `Sanitize` returns the input | killed (12) |
| M2 | cap removed | killed (3) |
| M3 | `Dispose` no-op | killed (7) |
| M4 | `Dispose` sets `_current = null` | killed (2: Nested, SecondDisposeOfInner) |
| M5 | `_disposed` guard removed | killed (1: LateSecondDispose) |
| M6 | HTTP `Enter` removed | killed (2) |
| M7 | extra `Enter` before `Evaluate` (structural "before auth"; the real ids are not available before the body is read) | killed (2) |
| M7b | HTTP `using` dropped (scope leaks to the pool thread) | killed (1), only incidentally by `RunScope_IsPerThread` (F2) |
| M8 | `reqId` not sanitised | killed (3) |
| M9 | `RunId = harnessRun ?? runId` | killed (3) |
| M10 | `RunScope.Current` read outside the lock | **survived**. This is an equivalent mutant: the field is `[ThreadStatic]`, so where it is read does not matter. Not a gap. |
| M11 | text tag dropped | killed (2) |
| M12 | `Enter` swaps run and req | killed (8) |
| M13 | `:` disallowed | killed (1) |
| M14 | pipe `Enter` removed | **survived** (F2) |
| M15 | pipe `Enter` moved above auth | **survived** (F2). Probe P7 would kill it. |

HarnessEventHandler mutants cannot be reached in unit tests (the file is not linked); they are H1 checks.

Test hygiene:
- No test calls `ShimLog.Init`, so nothing is written under the real `%LOCALAPPDATA%\RvtDevHarness`.
- `HttpServerAuthTests` skips ports 51000-51300.
- The new tests restore `RunScope` to null on every path; `using` and `finally` are used throughout.

## Carry-forward

- **WP-1.8b** (shares `HttpServer.cs`/`HttpRoutingTests.cs`):
  - Keep `using var runScope = RunScope.Enter(parsed.RunId, parsed.Id);` directly after `parsed.Op = op;` and inside the `try`. Never above `Evaluate` or the body parse. Any new reject path added before it stays untagged.
  - The `HttpServerAuthTests.SetUp` stub router now records `_scopeRunId`/`_scopeReqId`. Preserve those fields when rebasing.
  - Consider landing F2's tests there.
- **WP-1.5c / WP-1.6** (new UI-thread work):
  - `InvokePython` (`KernelServices.cs:554`, which takes an explicit `runId`) inherits a tag only if its `WorkItem` is built on a thread inside a request scope.
  - If it can be called outside `HandleRequest`, wrap the `Dispatch` in `using (RunScope.Enter(runId, requestId))`, or add an optional run-id argument to the `WorkItem` ctor (a WP-1.7 boundary forbade that here).
  - PySandbox work inside `Execute` is covered automatically.
  - `AppEventRelay` (Idling/Document* forwarders) must NOT enter a scope (no request).
  - Any new kernel `ExternalEvent` handler stays untagged unless it carries ids the way `WorkItem` does.
  - If Python code gets `clr.AddReference("RvtDevHarness.Shim")`, apply F1 (make `RunScope` internal) and F3 first.
- **Phase 3:** apply F7: alphabet and cap for `--run-id`, and a sanitised match for `watch`.

## H1 live checks (human + agent, Revit 2024 and 2025)

1. `rvtharness run` (CLI that sends `runId`; WP-1.3) gives `Select-String -Path "$env:LOCALAPPDATA\RvtDevHarness\logs\shim.clef" -Pattern 'HarnessRun'`. Expect it on:
   - the `PipeServer response:`/`HttpServer response:` line;
   - core lines written during `HandleRequest`;
   - a line written on the UI thread inside the work item (e.g. `CommandInvoker` or a RailSnapshot line).
2. `shim.log` shows `[run=<id>]` on the same lines, and `RunId` stays the 8-hex session id on every line.
3. After the run, click Open Gate, Close Gate or Accept on the ribbon. Those lines carry no `HarnessRun` and no `[run=`, which proves there is no UI-thread leak.
4. An unauthenticated pipe request and a wrong-token HTTP request carrying a `runId` produce no tagged line.
5. Two runs back to back with different runIds: no line from run 2 carries run 1's id.
6. `reload-core` with a runId: the Start/Stop lines of the new core are tagged (expected; spec quality note 1).

## Spec quality notes

1. Section 5.5 says core `Start`/`Stop` logs are not tagged. That is true for `CoreHost.AutoLoad` at startup, but during `reload-core` the swap runs inside a dispatched `WorkItem` and is tagged. The wording should say so. The behaviour is fine.
2. The pipe test was deferred because "needs `PipeServerAuthTests.cs` (WP-1.2b's file)". That reason expired once WP-1.2b was committed (`PipeServer.cs` is link-compiled), and the deferral left the threat-model row "Pipe thread unauthenticated request → Enter after !authed" unguarded by any test (F2).
3. `public sealed class RunScope` is prescribed without a reason. Given WP-1.4e's minimal-surface direction and Phase 2's `clr.AddReference("RvtDevHarness.Shim")`, the spec should have chosen `internal` (F1).
4. `:` is in the allowed alphabet without a reason (F4). The plan's run-id format does not need it.
5. The `Dispose` rule ("out-of-order disposal still restores this scope's `_previous`") is correct for leaked inner scopes but re-installs a disposed outer scope when an inner is disposed after it. The spec should have specified chain-aware unwinding (F3).
6. The WP header says `[mech]`, but the work has a threat model and was audited as `[sec]`. Tag it `[sec]` so the audit depth is predictable.