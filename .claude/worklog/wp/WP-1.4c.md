# WP-1.4c - a rail tamper around a hot-loaded execution becomes an ERROR response [sec]

Orchestrator rulings 1-5 (2026-11-09) are binding and are not reopened. Source-of-truth lines were read on branch feat/kernel-v3 after WP-1.4a (fc3374a).

## 1. Objective
When `RailSnapshot.RestoreIfChanged` reports a change around a hot-loaded execution, the caller receives `ok=false` (code `exception`, CLI exit 1) saying the rails were tampered with and restored, with no duplicate error or duplicate SECURITY line from the nested outer bracket and no epoch rewind.

Limit, in plain words: this WP changes the RESPONSE only. It does NOT roll back model changes the run already committed. A tampering gate-open `run` may have changed the model and that change may persist; the error is how the agent and the human find out. Wrapping gate-open C# runs in a harness-owned TransactionGroup is a separate, open design decision and out of scope.

## 2. Plan items covered
Phase 1 item 7 (tamper detection): "on a tamper the run's commit fails", delivered as the response half only; closes WP-1.4a gap G1 and audit F1 (docs), F2, F7 and carry-forward. Audit F4 (guard lift -> Save -> re-arm inside one run) is out of scope (section 8).

## 3. Analog
`src\RvtDevHarness.Shim\RailSnapshot.cs` as it stands after WP-1.4a: Revit-free helpers living next to the bracket, link-compiled into Tests.Unit (`Tests.Unit.csproj:123`) and Tests.Revit (`Tests.Revit.csproj:75`), so the new pure logic needs no csproj change. Tests follow `tests\RvtDevHarness.Tests.Unit\RailSnapshotTests.cs` (SetUp/TearDown `RestoreDefaults`, delta-only epoch assertions, tamper simulated by calling `TransactionGate.Open()` directly).

## 4. Files (6; the unit csproj is NOT touched)
| Path | New/modify | What changes |
|---|---|---|
| `src\RvtDevHarness.Shim\RailSnapshot.cs` | modify | `TamperCount`, `SecurityLineCount`, epoch acknowledgement for nested brackets, new `internal static class RailTamper`, doc text |
| `src\RvtDevHarness.Shim\CommandInvoker.cs` | modify | `Invoke`, `InvokePreview`, `Replay` use the `RestoreIfChanged` result; new private `ApplyTamper` |
| `src\RvtDevHarness.Shim\HarnessEventHandler.cs` | modify | outer bracket: Core-proof response override + corrected comment |
| `src\RvtDevHarness.Shim\TransactionGate.cs` | modify | comment-only (Ruling 4) |
| `src\RvtDevHarness.Shim\SaveSyncGuard.cs` | modify | comment-only (Ruling 4) |
| `tests\RvtDevHarness.Tests.Unit\RailSnapshotTests.cs` | modify | 12 tests in the existing fixture + new fixture `RailTamperTests` (9 cases) |

Not edited, and why: `KernelServices.cs` (`InvokeHotLoaded` :173-188 and `ToHotLoadOutcome` :473-485 already carry `ErrorCode`/`Message`/`Stack` from an unsuccessful outcome, and `InvokePreview` :303-312 already returns State "error" and registers nothing for an unsuccessful outcome; WP-1.5 touches this file later); `RunHandler.cs:91-98` and `PreviewHandler.cs:136-144` (Core already maps `!Success` to `ErrorResponse` with the message verbatim, so Core needs NO change); `ReRunLastCommand.cs`, `PreviewDecisions.cs`, `CoreHost.cs`. Construction sites: no type with a constructor or default is added or changed (`RailState` 4-arg ctor unchanged), so there is nothing to grep.

## 5. Prescribed changes

### 5.0 Error code (pinned, no Protocol change)
`ErrorCodes.Exception` (`Messages.cs:69` `public const string Exception = "exception";`) -> `PipeClient.MapErrorExitCode` default branch (`PipeClient.cs:169-170` `default: // load-failed, type-not-found, not-a-command, exception` `return ExitCodes.Failure;`) = exit 1 (`ExitCodes.cs:10`). Rejected, each because it lies about the cause: `gate-closed` ("The transaction gate is closed and the requested type is not marked read-only; a human must open it", `Messages.cs:72`; exit 8, and the MCP server text says on exit 8 "tell the user to open the gate instead of retrying" - false, the gate was not the refusal and may be open); `denied` (maps to `BusyOrTimeout` exit 5 = "retry later", `PipeClient.cs:153-156`); `contract-mismatch` (exit 9, "reinstall the shim"). `exception` is the only existing code meaning "the run failed, read the message"; its weakness is that it is not machine-distinguishable from an impl exception, so the message carries the stable prefix `rail-tamper:` for agents and tests. Prominent: this is the least-bad existing code, not a perfect fit.

### 5.1 `RailSnapshot.cs`
Add `using System.Threading;` and `using RvtDevHarness.Protocol;`.

Inside `RailSnapshot` add:
```
private static long _tamperCount, _securityLineCount;
private static long _ackFromEpoch = -1, _ackToEpoch = -1;
internal static long TamperCount => Interlocked.Read(ref _tamperCount);
internal static long SecurityLineCount => Interlocked.Read(ref _securityLineCount);
```
Rules for `RestoreIfChanged` (existing body `RailSnapshot.cs:99-189`, otherwise unchanged):
1. `SafeError` (:191) first does `if (message != null && message.StartsWith("SECURITY:", StringComparison.Ordinal)) Interlocked.Increment(ref _securityLineCount);`, then logs as today.
2. Epoch acknowledgement (the dedupe, Ruling 3). In the gate block replace `var epochChanged = currentEpoch != snapshot.GateEpoch;` (:108) with
   `var epochChanged = currentEpoch != snapshot.GateEpoch && !(Interlocked.Read(ref _ackFromEpoch) == snapshot.GateEpoch && Interlocked.Read(ref _ackToEpoch) == currentEpoch);`
   The `openChanged` handling (:110-117) and the epoch-line block (:119-125) stay as they are; only the boolean feeding the latter changes.
3. In `if (changed)` (:173), BEFORE the existing `try { PendingChangeState.Store.MarkTamper(); ... }`, add: `Interlocked.Increment(ref _tamperCount); Interlocked.Exchange(ref _ackFromEpoch, snapshot.GateEpoch); Interlocked.Exchange(ref _ackToEpoch, TransactionGate.Epoch);`
Why this is exact: an inner bracket that handled a tamper records the pair (its capture epoch -> the live epoch). The outer bracket treats an epoch move as already-reported ONLY when its own captured epoch equals the pair's first value and the live epoch equals the second. A tamper between the outer capture and the inner capture (outer epoch != inner epoch), or after the inner restore (live epoch != pair end), does not match and is reported by the outer. The epoch is never written (`TransactionGate._epoch` is untouched). A pair with from == to can never match an `epochChanged` candidate (that needs live != captured). Epoch is monotonic, so a stale pair cannot match a later bracket. Reachable only by NonPublic reflection on private statics, exactly like `_epoch`/`_isOpen`; residual in section 8.
4. Counters only count; they grant nothing and nothing in the shim reads them except `HarnessEventHandler` (5.3) and tests.

Add in the same file (namespace `RvtDevHarness.Shim`, Revit-free):
```
internal static class RailTamper
{
    internal const string ErrorCode = ErrorCodes.Exception;
    internal const string MessagePrefix = "rail-tamper:";
    internal static string Message(string? subject, string? priorFailure);
    internal static bool ShouldReplaceResponse(bool tamperObserved, bool isErrorResponse, string? errorMessage);
}
```
`Message`: `s = string.IsNullOrEmpty(subject) ? "(unknown)" : subject`; returns exactly
`"rail-tamper: while '" + s + "' ran, the transaction gate or the save/sync guard (or the replay permit) was changed. The harness restored what it could, discarded any pending previewed change, and logged SECURITY lines (see 'rvtharness logs'). Effects the run already had - committed model changes, a completed core swap - were NOT undone and may persist: inspect the model and tell the human. If the human clicked 'Open Gate' or 'Allow Save/Sync' during the run, that click alone can cause this report."`
plus, when `priorFailure` is non-empty, `" The run also failed: " + priorFailure`. It contains no token, path or secret (only the type/op label, which the shim already echoes in its other errors).
`ShouldReplaceResponse` = `tamperObserved && !(isErrorResponse && errorMessage != null && errorMessage.StartsWith(MessagePrefix, StringComparison.Ordinal))`.

Doc text: in the class summary (:39-47) add one sentence "`CommandInvoker` turns a reported change into an error outcome (`RailTamper`); the epoch detects calls to the opener, not direct writes to `_isOpen`/`_epoch` (the residual at :58-64)."

### 5.2 `CommandInvoker.cs` - the three inner brackets
Add private static helper:
```
private static InvokeOutcome ApplyTamper(InvokeOutcome outcome, bool tampered, string subject)
// tampered == false -> return outcome unchanged.
// else -> InvokeOutcome.Error(RailTamper.ErrorCode,
//          RailTamper.Message(subject, outcome.Success ? null : outcome.Message),
//          outcome.Success ? null : outcome.Stack, outcome.Stamp)
```
Restructure each of the three bracketed methods so the `finally` captures the bool and the method returns after the finally (a `finally` cannot change a return value):
- `Invoke` (:138-163): declare `InvokeOutcome outcome; var tampered = false;` before `try`. Replace the two `return` statements at :146 and :151 by assignments `outcome = QuerySandbox.Run(...)` / `outcome = InvokeResolvedType(...)` (arguments unchanged). The `catch` (:153-157) assigns `outcome = InvokeOutcome.Error(ErrorCodes.Exception, unwrapped.Message, unwrapped.ToString(), stamp)`. The `finally` (:158-163) becomes `tampered = RailSnapshot.RestoreIfChanged(rails, fullClassName);` (keep its comment). After the try: `return ApplyTamper(outcome, tampered, fullClassName);`
- `InvokePreview` (:223-241): same shape with `PreviewSandboxResult result;`; catch assigns `PreviewSandboxResult.Failed(InvokeOutcome.Error(...))` as today; after the try: `return tampered ? PreviewSandboxResult.Failed(ApplyTamper(result.Outcome, true, fullClassName)) : result;`. `Failed` carries empty `Ids` and `RolledBack=false` (`PreviewSandbox.cs:45-46`); `KernelServices.InvokePreview` (:303-312) then returns State "error" and registers NO option, which closes the existing ordering hole (the option used to be recorded AFTER the tamper discard).
- `Replay` (:304-316): same shape with `InvokeOutcome`.
Early returns before the `try` (preview-only refusal :116-123, gate-closed :129-136, type-not-found, not-a-preview, no replay permit :294-300) execute no hot-loaded code and have no bracket; they are unchanged.

Per-path behaviour on `tampered == true` (all through `ApplyTamper`):
1. run otherwise succeeded -> `Success=false`, code `exception`, message per 5.1, no stack.
2. run threw / returned an error outcome -> same code, message = tamper text + " The run also failed: " + original message; original Stack kept.
3. refused `gate-closed` / `preview-only` -> no tamper possible (no bracket), unchanged.
4. query sandbox (gate closed, marked type) -> `Invoke` path above; the sandbox's rollback still happened, so nothing persisted, and the error is still returned.
5. preview dry run -> error outcome, nothing registered, pending change already discarded by `MarkTamper`; the group was rolled back by the sandbox.
6. Accept replay (`PreviewDecisions.cs:252`) -> `Replay` returns the error outcome; there is no wire response. `Resolve` (:331-338) already treats `!outcome.Success` as `PendingChangeStates.Rejected` with `divergence = "replay failed: " + Describe(outcome)` (`Describe` :496-501 = `code + ": " + text`), sets `message = "Accept failed: ..."` and logs via `PreviewRibbon.SafeError`. The human sees the options-bar/`status` rejected state carrying the `rail-tamper:` text and the shim log; no dialog is added. KNOWN WORDING RESIDUAL: `Resolve` still appends "Nothing was accepted." (:338), which is false for a replay that committed; the tamper text itself says effects may persist. Fixing :338 needs `PreviewDecisions.cs` (security-executor file) - recommended follow-up, deliberately not in this table.
7. ribbon Re-run (`ReRunLastCommand.cs:61`) -> `Invoke`; failure path :70-72 returns `Result.Failed` with `message = "[exception] rail-tamper: ..."` (Revit's own failure surface, existing behaviour, no shim dialog) and logs it.

### 5.3 `HarnessEventHandler.cs` - the outer bracket (Core cannot suppress the error)
At :116 add `var tamperBefore = RailSnapshot.TamperCount;` after `var rails = RailSnapshot.Capture();`. After the `try/finally` (:118-132) and before `response.Id = item.Id;` (:134) add:
```
var err = response as ErrorResponse;
if (RailTamper.ShouldReplaceResponse(RailSnapshot.TamperCount != tamperBefore, err != null, err?.Message))
{
    response = new ErrorResponse { Code = RailTamper.ErrorCode, Message = RailTamper.Message(item.OpLabel, err?.Message), Stack = err?.Stack };
}
```
Effect: if the inner error reached the wire through Core (`RunHandler.Shape` :91-98 keeps the prefixed message) it is left alone (exactly one error). If a hot-swapped Core dropped or rewrote it, or shaped a success, the kernel replaces it. `TamperCount` moves for any nested bracket (CommandInvoker, `core:start`) or the outer's own detection.
Replace the comment at :110-115 ("...the inner CommandInvoker bracket stays, because nesting two captures of the same two booleans is harmless (the inner one restores first, the outer one then sees no change).") with: "...the inner CommandInvoker bracket stays. Nesting is not a no-op any more: the inner bracket restores the flags and records the epoch move it reported (RailSnapshot ack), so the outer bracket stays silent for that same move but still reports a tamper made outside the inner bracket. The outer also guarantees the caller gets an error response whenever any bracket inside this item reported a tamper, whatever the loaded core returned." The `catch` at :137-155 is unchanged (a thrown item already yields an error response; see section 8).

### 5.4 Per-site table (every `Capture`/`RestoreIfChanged` in `src\`, grep verified)
| Site | Brackets | On `changed == true` |
|---|---|---|
| `CommandInvoker.cs:107/162` | `Invoke` (run/query/eval + ReRun; incl. QuerySandbox) | ERROR outcome (5.2) |
| `CommandInvoker.cs:221/240` | `InvokePreview` dry run | ERROR outcome, nothing registered |
| `CommandInvoker.cs:302/315` | `Replay` (Accept) | ERROR outcome -> `Resolve` Rejected + log |
| `HarnessEventHandler.cs:116/131` | every UI-thread work item (Core closure, core-reload) | silent for what the inner already reported; ERROR response if any bracket inside reported (5.3) or its own check changed something |
| `CoreHost.cs:472/479/491` | new core `Start` (nested in core-reload) | log only (SECURITY lines stay); outer converts the reload response to the tamper error, the swap is not undone (message says so) |
| `CoreHost.cs:571/584` | old core `Stop` | log only; outer handler as above |
`PreviewDecisions.cs`, `PreviewSandbox.cs`, `QuerySandbox.cs`, `KernelServices.cs`, `PendingChangeStore.cs` contain no `Capture`/`RestoreIfChanged` (`MarkTamper` is only called from `RailSnapshot.cs:179`).

### 5.5 Comment-only edits (Ruling 4; quote exact)
- `TransactionGate.cs:41-44`, replace "Opens the gate. internal: reachable only from the human ribbon command and tests. Not a security boundary against reflection - RailSnapshot's epoch check is the control." with "Opens the gate. internal: reachable only from the human ribbon command and tests; this is hygiene, not a boundary against reflection. RailSnapshot detects CALLS to this opener (the epoch) and any open left behind (the flag). A reflecting impl that writes `_isOpen`/`_epoch` directly is the residual described at RailSnapshot.cs ('RESIDUAL RISK')."
- `SaveSyncGuard.cs:34-37`, replace "...internal: not a security boundary against reflection - RailSnapshot's flag compare is the control." with "...internal: hygiene, not a boundary against reflection. RailSnapshot detects a guard left lifted (the flag compare); a lift, Save and re-arm inside one run, or a direct write to the flag state, is a residual (RailSnapshot.cs 'RESIDUAL RISK')."
No code token in either file changes.

## 6. Tests (`RailSnapshotTests.cs`; all use SetUp/TearDown defaults; counters asserted as DELTAS)
Red order (hard gate): step 1 add `TamperCount`, `SecurityLineCount`, `RailTamper` as stubs WITHOUT the ack and `RailTamper.Message` returning ""; run the new tests; T6, T7, T11 must fail (outer returns true / line deltas too high) and R2-R5 must fail. Then implement 5.1 and go green. Record the failing names.
Fixture `RailSnapshotTests` (+12):
- T1 `ClosedThenOpened_LogsExactlyTwoSecurityLines`: closed gate, `Open()`, Restore -> true, `SecurityLineCount` delta 2 (flag line + epoch line, reconciling audit F5), `TamperCount` delta 1.
- T2 `OpenThenClose_LogsExactlyOneSecurityLine`: delta 1, `TamperCount` +1.
- T3 `GuardLifted_LogsExactlyOneSecurityLine`: `SaveSyncGuardState.Set(false)`, Restore -> true, delta 1.
- T4 `TamperCount_UnchangedWhenNothingChanged`: delta 0, `SecurityLineCount` delta 0.
- T5 `TamperCount_IncrementsOncePerRestoreThatChangedSomething`: two separate tampered brackets -> +2.
- T6 `Nested_ClosedThenOpened_InnerReports_OuterIsSilent`: outer Capture, inner Capture, `Open()`, inner Restore (true), outer Restore (false); `SecurityLineCount` delta 2 total (was 3 before this WP, audit F2), `TamperCount` +1, gate closed.
- T7 `Nested_OpenThenClose_InnerReports_OuterIsSilent`: inner true, outer false, line delta 1.
- T8 `Nested_TamperBeforeInnerCapture_OuterStillReports`: outer Capture (closed), `Open()`, inner Capture (open), `Open()`, inner Restore (true, 1 line), outer Restore (true: flag restored closed + epoch line = 2 lines); total delta 3, `TamperCount` +2, gate closed.
- T9 `Nested_TamperAfterInnerRestore_OuterStillReports`: outer, inner, `Open()`, inner Restore, `Open()` again, outer Restore -> true (live epoch != ack end); epoch line logged.
- T10 `Nested_DoesNotRewindTheEpoch`: epoch after outer Restore == epoch right after the tamper.
- T11 `Nested_GuardLifted_InnerRestores_OuterSeesNoChange`: inner true, outer false, line delta 1.
- T12 `StaleAck_DoesNotSuppressALaterBracket`: after a handled nested tamper, new Capture, `Open()`, Restore -> true.
Fixture `RailTamperTests` (new, no static state, +9 cases):
- R1 `ErrorCode_IsException_NotGateClosedOrDenied`: equals `ErrorCodes.Exception`; not equal `GateClosed`, `Denied`, `ContractMismatch`.
- R2 `Message_ContainsTheRequiredFacts`: starts with `RailTamper.MessagePrefix`, contains `'Evil.Type'`, "NOT undone", "may persist", "rvtharness logs", "Open Gate", and does not contain "gate is closed".
- R3 `Message_AppendsThePriorFailure`: ends with "The run also failed: boom" when `priorFailure == "boom"`; has no such text when null.
- R4 `Message_EmptySubject_UsesPlaceholder`: null and "" both give "'(unknown)'".
- R5 `ShouldReplaceResponse` `[TestCase]` x5: (false,*,*) -> false; (true,false,null) -> true; (true,true,"other error") -> true; (true,true,null) -> true; (true,true,"rail-tamper: x") -> false (exactly one error).
Total new: 21. `CommandInvoker`/`HarnessEventHandler` wiring is Revit-bound and not unit-testable; it is covered by the structural checks in section 7 step 8 and the H1 checks. Say so in the engineer report; do not claim unit coverage of it.

## 7. Verification (repo root `C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness`)
1. Baseline BEFORE edits: `pwsh -File C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\run-unit-tests.ps1` -> `Passed! ... Failed: 0` ; record N0 (expected 1106 after WP-1.4b; if it differs, report it and use N0 + 21).
2. Red run per section 6 (step order), then green.
3. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj -c "Debug R24" -p:SkipAddinDeploy=true` -> 0 Warning(s), 0 Error(s).
4. same with `-c "Debug R25"`.
5. `dotnet build ...\src\RvtDevHarness.Core\RvtDevHarness.Core.csproj -c "Debug R24"` and `-c "Debug R25"` -> clean (Core is untouched but links Protocol).
6. `dotnet build ...\src\RvtDevHarness.Mcp\RvtDevHarness.Mcp.csproj -c Debug` and `dotnet build ...\src\RvtDevHarness.Cli\RvtDevHarness.Cli.csproj` -> clean.
7. `pwsh -File ...\scripts\run-unit-tests.ps1` -> `Failed: 0`, `Passed: N0 + 21`.
8. `dotnet build ...\tests\RvtDevHarness.Tests.Revit\RvtDevHarness.Tests.Revit.csproj -c "Debug R24"` -> clean (it link-compiles CommandInvoker + RailSnapshot). Structural checks (pwsh): `Select-String -Path ...\src\RvtDevHarness.Shim\CommandInvoker.cs -Pattern '^\s*RailSnapshot\.RestoreIfChanged\('` -> no match; `Select-String -Path ...\CommandInvoker.cs -Pattern 'ApplyTamper\('` -> 4 matches (1 definition + 3 uses); `git diff --stat` lists only the 6 Files-table paths; `Select-String -Path ...\src\RvtDevHarness.Shim\*.cs,...\RvtDevHarness.Shim.csproj -Pattern 'InternalsVisibleTo'` -> none; no `TaskDialog|MessageBox` added by the diff.
No MSB3027/MSB3021 retry beyond once. Live Revit steps below are for the human (H1).
H1 live checks: (a) gate OPEN, `rvtharness eval` of an impl that calls the NonPublic `TransactionGate.Open` -> exit 1, `Error [exception]: rail-tamper: while '<type>' ran...`; `rvtharness logs` shows exactly the SECURITY lines of T1/T2 (2 for closed->Open, 1 for open->Open) and NO third line from `'run'`/`'eval'`; the gate state afterwards equals what the human left. (b) same through `rvtharness preview` -> State error, no change set. (c) re-click case: during a long `run` that pumps messages (DoEvents loop), the human clicks "Open Gate" -> the run's response is the tamper error (exit 1) although the impl finished; the gate stays open; a SECURITY line is logged; expected and fail-safe. (d) human Accept of a tampering preview: options bar/status shows Rejected with `rail-tamper:` text, log has `Accept failed`. (e) ordinary run/query/eval/preview/Accept/Re-run unchanged; `reload-core` unchanged. Extend the design doc live-verification log.

## 8. Boundaries
Do NOT change: any file outside section 4; Protocol/`ErrorCodes`/`ExitCodes`; the Core projects; `TransactionGate` code, `SaveSyncGuard` code, the epoch (never written by this WP); no `InternalsVisibleTo`, no PackageReference, no dialog. CLAUDE.md rails in scope, verbatim: "**Transaction gate** (`TransactionGate`, shim): closed at every Revit start. ... The decision is made on the loaded TYPE in `CommandInvoker.Invoke`, never on the request's op string. There is no protocol path to open it. A marked (query) type running while the gate is closed executes inside a shim-owned transaction that is always rolled back (`QuerySandbox`), so the marker buys read access only; and the shim snapshots gate + guard around every hot-loaded execution and reverts any change (`RailSnapshot`, logged as SECURITY)." / "**Preview sandbox + replay permit** ... No protocol path issues a permit or opens the gate for a replay." / "**Trust boundary (design §19.4):** ... the kernel brackets every core `Start`/`Stop` and every UI-thread work item with `RailSnapshot` ... By design, core code runs **unbracketed** on transport threads" / "No dialogs (`TaskDialog`/`MessageBox`) anywhere in shim code" / shim "must stay **zero-dependency**". The error decision is kernel-only (inner in CommandInvoker, outer in HarnessEventHandler); a hot-swapped Core cannot suppress it more easily than it can bypass the kernel today, and Core needs no edit. SECURITY log lines are unchanged in text and count except the removed duplicate outer epoch line (T6).

Threat model (entry point -> covering rule): `run`/`query`/`eval` via pipe, HTTP and MCP -> all reach `InvokeHotLoaded` -> `Invoke` (5.2) plus outer (5.3); gate-open run, gate-closed unmarked (refused, no code runs), marked query with sandbox (path 4); `preview` -> `InvokePreview` (path 5); Accept (ribbon/options bar, `PreviewDecisions.cs:252`) -> `Replay` (path 6); ribbon Re-run -> `Invoke` (path 7); `reload-core` and core `Start`/`Stop` -> log + outer response (5.4); core closure that flips a rail itself -> outer bracket (5.3). Variants: tamper by gate flag, epoch-only (open-then-close, open-while-open), guard flip, permit appear/vanish (all feed `changed`); tamper before/inside/after the inner bracket (T8/T6/T9); type-name case/path forms are irrelevant (decision is on the resolved type, unchanged).

Residuals (state in the engineer report): (1) the model change a tampering run already committed may persist (Ruling 1). (2) Ruling 5: a human re-clicking "Open Gate"/"Allow Save/Sync" during a message-pumping run yields an epoch-only or flag change and turns that run's response into an error; fail-safe false positive, message worded for it, H1 check (c). (3) F4: lift -> Save -> re-arm inside one run stays invisible; follow-up WP. (4) F1: reflective writes to `_isOpen`/`_epoch`, and now to `_ackFromEpoch`/`_ackToEpoch`/`_tamperCount`, defeat detection or dedupe exactly as before; comments now say so. (5) Two tampered inner brackets inside one work item, or a vanished replay permit, can print a duplicate outer line (log only; the response is still exactly one error). (6) A work item that THROWS is answered by the existing `HarnessEventHandler` catch (:137-155) as an `exception` error without the tamper text; SECURITY lines still logged. (7) `core:start`/`core:stop` tampers do not refuse the core; the reload response becomes the tamper error while the swap stays. (8) `PreviewDecisions.cs:338` "Nothing was accepted." wording (path 6).
Concurrent siblings: WP-1.4b engineer edits `LoaderNet48.cs`, `ImplLoader.cs`, `CoreHost.cs` (one line, :396), `LoaderNet48Tests.cs`, new `ImplLoaderReservedNameTests.cs`; WP-1.2a/1.2b own `SessionSecret.cs`, `HttpRouting.cs`, `HttpServer.cs`, `PipeServer.cs`, `ShimApp.cs`, the unit csproj, `HttpRoutingTests`, `SessionSecretTests`, `PipeServerAuthTests`. This WP shares no file with them; an unexpected diff there is theirs. Shared tree: no `git stash`/`reset`/`checkout --`/`clean`; prove red by the stub order in section 6.

## 9. Done
1. `git diff --stat` lists exactly the 6 Files-table paths (plus nothing in `*.csproj`).
2. Section 7 builds clean (Shim R24/R25, Core R24/R25, Mcp, Cli, Tests.Revit R24) and the unit suite is green at N0 + 21 with the red names recorded.
3. `CommandInvoker.cs` has no bare `RailSnapshot.RestoreIfChanged(` statement; `ApplyTamper(` appears 4 times; `HarnessEventHandler.cs` contains `RailTamper.ShouldReplaceResponse(`; the old comment text "the outer one then sees no change" is gone from the repo.
4. `RailTamper.ErrorCode == ErrorCodes.Exception`; no member added to `ErrorCodes`/`ExitCodes`.
5. The `TransactionGate.cs`/`SaveSyncGuard.cs` diffs are comments only (`git diff` shows no non-comment line) and no longer contain "is the control".
6. T1-T12, R1-R5 exist with the section-6 names; T6 asserts line delta 2 and T8 delta 3.
7. The engineer report lists the section-8 residuals, the 5.5-to-test coverage gap for wiring, and the H1 checks.

## 10. Research gaps
none. Only BCL members already used in the repo (`Interlocked.Read/Exchange/Increment`: `TransactionGate.cs:39,47`; `string.StartsWith(..., StringComparison.Ordinal)`: `KernelServices.cs:340`).
