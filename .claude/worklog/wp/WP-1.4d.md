# WP-1.4d - close WP-1.4c audit F1, F2, F5: outer-bracket override cannot be suppressed, Revit-free tamper helpers, residual comment [sec]

Split note: the brief's whole scope (F1-F5) is 7 files (RailSnapshot, CommandInvoker, HarnessEventHandler, TransactionGate, PreviewDecisions, ReRunLastCommand, RailSnapshotTests), over the 6-file cap. It is split: this WP-1.4d = F1+F2+F5 (4 files); WP-1.4e = F3+F4+PreviewDecisions wording (5 files). 1.4e DEPENDS on this WP (uses `RailTamper.ToErrorParts` and `IsReport`) and both edit `RailSnapshot.cs` and `RailSnapshotTests.cs`, so they run SEQUENTIALLY: 1.4d first, merged/committed, then 1.4e. Source of truth: HEAD bbc43db, branch feat/kernel-v3.

## 1. Objective
A tamper reported by the HarnessEventHandler outer bracket always reaches the caller as the kernel's message even when the impl supplied a `rail-tamper:` error text, and the response-shaping decisions live in Revit-free, unit-tested `RailTamper` helpers.

## 2. Plan items covered
Phase 1 item 7 (tamper becomes a failed commit), follow-up of WP-1.4c audit findings F1 (minor), F2 (minor), F5 (note), F6 (doc part), F10 (RunId carry-over). Threat model: plan Phase 1 item 11 (hot-loaded code runs only through the kernel brackets).

## 3. Analog
`src\RvtDevHarness.Shim\RailSnapshot.cs` `RailTamper` (:246-273) as left by WP-1.4c: pure Revit-free helpers next to the bracket, link-compiled into Tests.Unit (`Tests.Unit.csproj:126`) and Tests.Revit (`Tests.Revit.csproj:75`), so no csproj change. Tests follow `RailTamperTests` in `tests\RvtDevHarness.Tests.Unit\RailSnapshotTests.cs:589-638`.

## 4. Files (4; no csproj, no Protocol; no constructor/factory added, so no `new Type(` sites to list)
| Path | New/modify | What changes |
|---|---|---|
| `src\RvtDevHarness.Shim\RailSnapshot.cs` | modify | `RailTamper`: `IsReport`, `TamperErrorParts` struct, `ToErrorParts`, 4-arg `ShouldReplaceResponse`, `ShapeResponse`; F5 sentence; F6 doc fix |
| `src\RvtDevHarness.Shim\CommandInvoker.cs` | modify | `ApplyTamper` (:179-191) becomes a thin wrapper over `RailTamper.ToErrorParts` |
| `src\RvtDevHarness.Shim\HarnessEventHandler.cs` | modify | keep the outer bracket's own result; replace :138-151 by `RailTamper.ShapeResponse`; comment |
| `tests\RvtDevHarness.Tests.Unit\RailSnapshotTests.cs` | modify | update the R5 `ShouldReplaceResponse` test to 4 args; add tests (section 6) |
Sibling-only files (do NOT touch): `TransactionGate.cs`, `PreviewDecisions.cs`, `ReRunLastCommand.cs` belong to WP-1.4e. Callers of the changed `ShouldReplaceResponse`: `HarnessEventHandler.cs:143` and `RailSnapshotTests.cs:636` only (grep verified at HEAD).

## 5. Prescribed changes

### 5.1 `RailSnapshot.cs` - `RailTamper` (namespace `RvtDevHarness.Shim`, stays `internal static class`, Revit-free; `using RvtDevHarness.Protocol;` already present :3)
Add, inside `RailTamper`:
```
internal readonly struct TamperErrorParts
{
    internal TamperErrorParts(string message, string? stack) { Message = message; Stack = stack; }
    internal string Message { get; }
    internal string? Stack { get; }
}
internal static bool IsReport(string? message);
internal static TamperErrorParts ToErrorParts(string? subject, bool runSucceeded, string? priorMessage, string? priorStack);
internal static bool ShouldReplaceResponse(bool tamperObserved, bool outerChanged, bool isErrorResponse, string? errorMessage);
internal static PipeResponse ShapeResponse(PipeResponse response, bool tamperObserved, bool outerChanged, string label);
```
(A named struct, not a tuple, so no ValueTuple question on net48.)
1. `IsReport(m)` = `m != null && m.StartsWith(MessagePrefix, StringComparison.Ordinal)`.
2. `ToErrorParts(subject, ok, prior, stack)` = `new TamperErrorParts(Message(subject, ok ? null : prior), ok ? null : stack)`. This is the exact logic now in `CommandInvoker.cs:186-190` (`outcome.Success ? null : outcome.Message` / `outcome.Success ? null : outcome.Stack`).
3. `ShouldReplaceResponse` REPLACES the 3-arg version (:270-272):
   before `=> tamperObserved && !(isErrorResponse && errorMessage != null && errorMessage.StartsWith(MessagePrefix, StringComparison.Ordinal));`
   after `=> tamperObserved && (outerChanged || !(isErrorResponse && IsReport(errorMessage)));`
   Meaning: an inner `rail-tamper:` error is left alone ONLY when the outer bracket itself saw no change (so every change the outer saw is one the inner already reported and put in that message, or the inner text is the kernel's). If the outer saw a change, the kernel's message always replaces the response (F1). `outerChanged` implies `tamperObserved` in the handler (a changed outer bracket increments `TamperCount`), so no state needs to be rejected.
4. `ShapeResponse`:
```
var err = response as ErrorResponse;
if (!ShouldReplaceResponse(tamperObserved, outerChanged, err != null, err?.Message)) return response;   // same instance
var parts = ToErrorParts(label, err == null, err?.Message, err?.Stack);
return new ErrorResponse { Code = ErrorCode, Message = parts.Message, Stack = parts.Stack, RunId = err?.RunId };
```
   `ErrorResponse.RunId` exists (`Messages.cs:711`), closing audit F10 for errors. `Id` is NOT set here; the handler sets it afterwards (`HarnessEventHandler.cs:153`).
   When the replaced response was an error, its text is appended after "The run also failed:" (so an impl-forged prefix text is quoted AFTER the kernel's explanation, never instead of it).
5. F5, in the RESIDUAL RISK paragraph (`RailSnapshot.cs:63-76`), after the sentence ending "this rail catches the straightforward in-band attempt." (:69) insert exactly: "Reflection that writes `_isOpen`/`_epoch`/`_ackFromEpoch`/`_ackToEpoch`/`_tamperCount` directly, or calls the NonPublic `TransactionGate.RestoreGateState(true)` or `RailSnapshot.RestoreIfChanged` with a forged `RailState`, is not detected."
6. F6 doc: in the `RailTamper` summary (:241-244) replace "Agents and tests recognise the report by <see cref=\"MessagePrefix\"/>." with "The prefix identifies the report but is not proof of a tamper (an impl can put it in its own error text); the SECURITY log (<c>rvtharness logs</c>) is the authoritative record."
No other member of `RailSnapshot`/`RailState` changes in this WP (visibility is WP-1.4e).

### 5.2 `CommandInvoker.cs` - `ApplyTamper` (:179-191), signature unchanged `private static InvokeOutcome ApplyTamper(InvokeOutcome outcome, bool tampered, string subject)`
Replace the body after `if (!tampered) { return outcome; }` (:181-191) by:
```
var parts = RailTamper.ToErrorParts(subject, outcome.Success, outcome.Message, outcome.Stack);
return InvokeOutcome.Error(RailTamper.ErrorCode, parts.Message, parts.Stack, outcome.Stamp);
```
The four `ApplyTamper(` uses (:169, :275 and the Replay one, plus the definition) are untouched. Behaviour is byte-identical to HEAD.

### 5.3 `HarnessEventHandler.cs` (Execute, :119-155)
1. Before `PipeResponse response;` (:121) declare `bool outerChanged;`.
2. In the finally (:133-136) replace `RailSnapshot.RestoreIfChanged(rails, item.OpLabel);` with `outerChanged = RailSnapshot.RestoreIfChanged(rails, item.OpLabel);` (definitely assigned after try/finally; if `item.Work` throws, control goes to the existing catch :156, unchanged).
3. Replace :138-151 (comment + `var err...` + `if (...) { response = new ErrorResponse {...}; }`) with:
```
// A tamper reported by ANY bracket inside this item (CommandInvoker, core Start/Stop) or by this bracket
// itself must reach the caller as an error even if a hot-swapped core dropped, rewrote or shaped a success
// out of it. An inner error carrying the tamper prefix is left alone ONLY when this outer bracket saw no
// change of its own: the prefix is impl-suppliable, so it never suppresses the kernel's message when the
// outer bracket found a change (impl code can run after the inner restore, e.g. AssemblyLoadContext.Unloading).
response = RailTamper.ShapeResponse(response, RailSnapshot.TamperCount != tamperBefore, outerChanged, item.OpLabel);
```
   `response.Id = item.Id;` (:153) stays directly after.
4. The comment at :110-118 stays (accurate). Do not touch the catch.

## 6. Tests (`RailSnapshotTests.cs`, fixture `RailTamperTests`; pure, no gate state)
Red order (hard gate): FIRST add stubs `IsReport => false`, `ToErrorParts => new TamperErrorParts(priorMessage ?? "", priorStack)`, 4-arg `ShouldReplaceResponse` copying the OLD formula (ignoring `outerChanged`), `ShapeResponse => response`; run the fixture; the names marked RED below must fail; then implement 5.1 and go green. Record the failing names.
- Update `ShouldReplaceResponse_...` (:628-637) to `[TestCase(tamperObserved, outerChanged, isError, message, expected)]`, 8 rows: (false,false,false,null)->false; (false,false,true,"rail-tamper: x")->false; (true,false,false,null)->true; (true,false,true,"other error")->true; (true,false,true,"rail-tamper: x")->false; (true,true,true,"rail-tamper: x")->true [RED: F1, old formula returns false]; (true,true,true,"other error")->true; (true,true,false,null)->true.
- `IsReport_MatchesOnlyTheOrdinalPrefix`: "rail-tamper: x" true; "Rail-Tamper: x", " rail-tamper:", "", null false. [RED]
- `ToErrorParts_Success_DropsPriorMessageAndStack`: `("Evil.Type", true, "ignored", "stk")` -> `Message == RailTamper.Message("Evil.Type", null)`, `Stack == null`. [RED: stub keeps stack]
- `ToErrorParts_Failure_KeepsPriorMessageAndStack`: `("Evil.Type", false, "boom", "stk")` -> Message ends with "The run also failed: boom", Stack "stk". [RED: stub lacks the kernel text]
- `ShapeResponse_NoTamper_ReturnsTheSameInstance`: `(r, false, false, "run")` -> `ReferenceEquals(r, result)` for an `ErrorResponse` and for `new RunResultResponse()` (`Messages.cs:363`; if it has no default ctor use `AckResponse`, `Messages.cs:342`).
- `ShapeResponse_TamperOverSuccess_BecomesKernelError`: `(new RunResultResponse(), true, false, "run")` -> `ErrorResponse`, Code `ErrorCodes.Exception`, Message starts with `MessagePrefix`, contains "'run'" and "NOT undone", no "The run also failed". [RED: stub returns the success]
- `ShapeResponse_InnerReportAndOuterUnchanged_IsLeftAlone` (m4-family, exactly one error): `(new ErrorResponse{Message=RailTamper.Message("T", null)}, true, false, "run")` -> same instance.
- `ShapeResponse_ImplForgedPrefix_OuterChanged_KernelMessageWins` (F1): `(new ErrorResponse{Code="exception", Message="rail-tamper: harmless false positive", Stack="s1", RunId="r1"}, true, true, "run")` -> new ErrorResponse whose Message starts with `MessagePrefix`, contains "NOT undone" and ends with "The run also failed: rail-tamper: harmless false positive", Stack "s1", RunId "r1". [RED: stub returns the original]
- `ShapeResponse_ImplForgedPrefix_OuterUnchanged_IsLeftAlone`: same input with `outerChanged=false` -> same instance (documents the residual 4).
Total new: 7 tests + 3 extra `[TestCase]` rows (8 rows replace 5).
Honest coverage statement for the engineer report: mutant m4 as literally defined (`if (true) return outcome;` inside `CommandInvoker.ApplyTamper`) is NOT unit-killable, because `CommandInvoker.cs`/`InvokeOutcome` are Revit-bound and not link-compiled. What is killed: every mutant of the decision/text logic (`ToErrorParts`, `ShouldReplaceResponse`, `ShapeResponse`) including the HarnessEventHandler override. The two thin wiring lines are pinned by the structural greps in 7.8 and H1.

## 7. Verification (repo root `C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness`)
1. Baseline BEFORE edits: `pwsh -File C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\run-unit-tests.ps1` -> `Failed: 0`; record N0.
2. Red run per section 6, then green.
3. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj -c "Debug R24" -p:SkipAddinDeploy=true` -> 0 Warning(s), 0 Error(s). 4. same `-c "Debug R25"`.
5. `dotnet build ...\src\RvtDevHarness.Core\RvtDevHarness.Core.csproj -c "Debug R24"` and `-c "Debug R25"`; 6. `dotnet build ...\src\RvtDevHarness.Mcp\RvtDevHarness.Mcp.csproj -c Debug` and `...\src\RvtDevHarness.Cli\RvtDevHarness.Cli.csproj` -> clean.
7. `pwsh -File ...\scripts\run-unit-tests.ps1` -> `Failed: 0`, `Passed: N0 + 7 + 3` (rows count as tests).
8. `dotnet build ...\tests\RvtDevHarness.Tests.Revit\RvtDevHarness.Tests.Revit.csproj -c "Debug R24"` -> clean. Structural (pwsh): `Select-String -Path C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Shim\CommandInvoker.cs -Pattern 'RailTamper\.ToErrorParts\('` -> 1 match; same file `-Pattern 'RailTamper\.Message\('` -> 0; `...\HarnessEventHandler.cs -Pattern 'RailTamper\.ShapeResponse\('` -> 1; `-Pattern 'new ErrorResponse'` count unchanged except the removed block (the catch's one remains); `git diff --stat -- <the 4 Files-table paths>`; `git diff --name-only` filtered to the Files table shows no other path from this WP; `Select-String -Path ...\src\RvtDevHarness.Shim\*.cs -Pattern 'InternalsVisibleTo'` -> none.
Retry once on MSB3027/MSB3021 before reporting. H1 (human, live): (a) as WP-1.4c H1 a-e still hold (closed->Open = 2 SECURITY lines, response is the kernel text). (b) Revit 2025 (net8): an impl that gate-opens during the run, subscribes `AssemblyLoadContext.Unloading` to call NonPublic `Open()` and throws `new Exception("rail-tamper: harmless")` -> `run` response is the kernel text ending "The run also failed: rail-tamper: harmless". Extend the design-doc live-verification log.

## 8. Boundaries
Do NOT change: files outside section 4; Protocol/`ErrorCodes`/`ExitCodes`; Core; csproj; any `SafeError("SECURITY: ...")` string (the `RailSnapshot.RestoreIfChanged` body is untouched); `TransactionGate`/`SaveSyncGuard` code; no `InternalsVisibleTo`, PackageReference or dialog; no new way to open the gate, lift the guard or issue a permit. CLAUDE.md rails in scope (verbatim): "the shim snapshots gate + guard around every hot-loaded execution and reverts any change (`RailSnapshot`, logged as SECURITY)"; "the kernel brackets every core `Start`/`Stop` and every UI-thread work item with `RailSnapshot`"; "No dialogs (`TaskDialog`/`MessageBox`) anywhere in shim code"; shim "must stay zero-dependency". Shim files go to a security-executor (CLAUDE.md Delegation: `HarnessEventHandler`).
Threat model (entry point -> rule): `run`/`query`/`eval`/`preview` via pipe, HTTP, MCP -> inner `ApplyTamper` (5.2) + outer `ShapeResponse` (5.3); `reload-core` and core `Start`/`Stop` -> outer `ShapeResponse`; impl text with a forged `rail-tamper:` prefix: outer changed -> kernel message replaces it (F1, test `...KernelMessageWins`); outer unchanged -> left alone (nothing to hide, the inner bracket would already have replaced a genuine tamper at `CommandInvoker`); prefix case variants ("Rail-Tamper:") are not reports (ordinal) -> they cannot suppress anything and are replaced when a tamper is observed; Accept replay and ribbon Re-run have no outer bracket (WP-1.4e); every runner type (IExternalCommand, duck-typed Execute, query sandbox, preview) funnels through `CommandInvoker` (unchanged).
Residuals: (1) impl-forged prefix still suppresses the kernel text in the one case where the tamper was reported by a DIFFERENT bracket (audit F8: an interleaved ribbon Re-run during a message-pumping item) while the outer bracket saw nothing; still an error response, SECURITY lines logged. (2) Everything in WP-1.4c section 8 (committed model changes persist, Ruling 5 false positives, direct field writes). (3) Mutant m4 literal is not unit-killable (section 6).
Concurrent siblings: WP-1.2/1.3 work is in `Cli\HttpTransport.cs`, `Cli\PipeClient.cs`, `Shim\PipeServer.cs`, `Shim\ShimApp.cs`, `Cli\SessionToken.cs`, `PipeClientTests.cs`, `PipeServerAuthTests.cs`, `SessionTokenTests.cs`, the unit csproj; this WP shares no file. WP-1.4e shares `RailSnapshot.cs` and `RailSnapshotTests.cs`: it starts only after this WP is merged. Shared tree: no `git stash`/`reset`/`checkout --`/`clean`; prove red by the stub order.

## 9. Done
1. Only the 4 Files-table paths changed by this WP (`git diff --stat -- <4 paths>`; no csproj).
2. All section-7 builds clean; unit suite green at N0 + 10; the red names (marked RED) recorded.
3. `HarnessEventHandler.cs` has `outerChanged = RailSnapshot.RestoreIfChanged(` and `RailTamper.ShapeResponse(`, no `RailTamper.ShouldReplaceResponse(` call, no `new ErrorResponse` inside the replaced block; `CommandInvoker.cs` has no `RailTamper.Message(`; `ShouldReplaceResponse` has exactly the 4-arg signature.
4. The F5 sentence and the F6 doc text are present verbatim; `git diff` of `RailSnapshot.cs` shows no change to any `SafeError(` line.
5. Report lists residuals 1-3 and the m4 coverage statement.

## 10. Research gaps
none. Only already-used BCL/Protocol members (`StartsWith(..., StringComparison.Ordinal)`: `RailSnapshot.cs:220`; `ErrorResponse.Code/Message/Stack/RunId`: `Messages.cs:706-711`). One minor check for the engineer: that `RunResultResponse` has a default constructor (fallback `AckResponse` named in 6).
