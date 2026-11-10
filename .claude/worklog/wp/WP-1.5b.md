# WP-1.5b - PySandbox: kernel-owned rollback groups around a Python run + the pure keep/rollback decision [sec]

Prerequisites: WP-1.5a committed (registry type), WP-1.4d and WP-1.4e committed (`RailTamper.ToErrorParts/Message`, `RailSnapshot`/`RailState` internal, `DisposeBracketed`). Split note: see WP-1.5a. This WP adds code that nothing calls yet (`PySandbox.Run` is wired by WP-1.5c), so it is inert until 1.5c lands. Source of truth: HEAD bbc43db plus the named specs.

## 1. Objective
Run a registered Python host delegate inside one `TransactionGroup` per open document, keep the changes only when the pure decision says the human-opened gate, the request, the epoch and the rail snapshot all agree, and otherwise roll everything back, closing documents the run opened.

## 2. Plan items covered
Phase 1 item 12 `PySandbox` (plan lines 236-249: the three steps, the four keep conditions, close-opened-docs, the merged `{tx_count, txNames, delta, openedDocs, kept}`, "the request can only lower privilege"), item 13 `PySandboxDecisionTests` (line 257). Audit carry-forwards: WP-1.4a/1.4c/1.4b ("the Python path must not rely on the epoch or on name unresolvability to deny reflection"), WP-1.4c F10 (copy `RunId`).

## 3. Analog
`src\RvtDevHarness.Shim\PreviewSandbox.cs` (always-rolled-back `TransactionGroup`, `DocumentChanged` capture, `RollBack` helper with SECURITY on an unconfirmed rollback, `Unavailable` fail-closed errors); the pure-logic split follows `RailSnapshot.cs`'s `RailTamper` (Revit-free helpers next to the bracket, link-compiled, tested in Tests.Unit).

## 4. Files (4; no constructor or factory with a default is added: both types are static)
| Path | New/modify | What changes |
|---|---|---|
| `src\RvtDevHarness.Shim\PySandboxDecision.cs` | new | Revit-free: verdict function, request parsing, op check, host-response merge |
| `src\RvtDevHarness.Shim\PySandbox.cs` | new | Revit-bound `internal static class PySandbox` (`Run`) |
| `tests\RvtDevHarness.Tests.Unit\RvtDevHarness.Tests.Unit.csproj` | modify | one link entry for `PySandboxDecision.cs` |
| `tests\RvtDevHarness.Tests.Unit\PySandboxDecisionTests.cs` | new | decision / parse / merge tests |
`PySandbox.cs` is Revit-bound and is NOT link-compiled; the Shim R24/R25 builds are its compile proof (Tests.Revit links `CommandInvoker`/`RailSnapshot` only, `Tests.Revit.csproj:75`).

## 5. Prescribed changes

### 5.1 `PySandboxDecision.cs` (namespace `RvtDevHarness.Shim`; Revit-free; `using RvtDevHarness.Protocol;`)
```
internal enum PyVerdict { Keep, Rollback }
internal readonly struct PyDecisionInput {
    bool KeepRequested; bool GateOpenAtStart; bool GateOpenAtEnd;
    long EpochAtStart; long EpochAtEnd; bool RailsTampered; bool HostFailed; }   // ctor sets all 7
internal sealed class PyDocDelta  { string Title; long[] Added; long[] Modified; long[] Deleted; }
internal sealed class PyOpenedDoc { string Title; bool Closed; }
internal static class PySandboxDecision {
    internal const int MaxIdsPerList = 10000;
    internal static PyVerdict Decide(PyDecisionInput i);
    internal static string Reason(PyDecisionInput i);
    internal static bool ParseKeep(string? requestJson);
    internal static bool IsSafeOp(string? op);
    internal static Dictionary<string, object?>? TryParseHostObject(string? json);
    internal static string Merge(Dictionary<string, object?> host, int txCount, IList<string> txNames,
                                 IList<PyDocDelta> delta, IList<PyOpenedDoc> openedDocs, bool kept);
}
```
Rules (this is the whole gate decision for Python; no Revit type, no op string, no host-supplied value feeds it except `HostFailed`):
1. `Decide` = Keep iff ALL of: `KeepRequested && GateOpenAtStart && GateOpenAtEnd && EpochAtStart == EpochAtEnd && !RailsTampered && !HostFailed`; otherwise Rollback. Plan lines 240-244 conditions 1-4, plus `HostFailed` (a host that threw or returned an unparseable response): this only LOWERS privilege (line 249). `GateOpenAtStart` is read by `PySandbox` before the host runs; nothing the host does can make a closed-at-start gate a Keep.
2. `Reason` returns the first failing condition in this fixed order: `"tx-not-requested"`, `"gate-closed-at-start"`, `"gate-closed-at-end"`, `"epoch-changed"`, `"rails-tampered"`, `"host-failed"`; `"keep"` when none. (Log text only.)
3. `ParseKeep`: `JsonCodec.Parse` (`JsonCodec.cs:28`); true iff the result is a `Dictionary<string, object?>` whose `"tx"` member is a `string` EQUAL (ordinal, case-sensitive, no trim) to `"keep"`. Missing key, any other value or type, `null`/empty/non-object/deeper-than-64/malformed input, or ANY exception -> false (rollback is the default; plan line 128 `tx:"rollback"`). The wire value `"keep"` is the only spelling.
4. `IsSafeOp`: length 1..64 and every char in `a-z 0-9 . -` (ordinal range compares; no Regex, no culture). The op reaches the Python host and the logs, so it is shape-checked; it is never a permission input.
5. `TryParseHostObject`: `JsonCodec.Parse`, require `Dictionary<string, object?>`, then `JsonCodec.Serialize(dict)` (result discarded; net8 parses `1e999` to Infinity and Serialize throws `FormatException`, `JsonCodec.cs:88-91`); any exception or non-object -> null.
6. `Merge`: sets on `host` (overwriting any same-named host key, so a host cannot forge `kept`): `tx_count` (int), `txNames` (string array), `delta` (array of `{doc, added, modified, deleted}` objects, each id list capped at `MaxIdsPerList`; when any list was cut also set `deltaTruncated=true`), `openedDocs` (array of `{title, closed}`), `kept` (bool). Ids are `long` (RS-05 Q7: `ElementId.Value`). Returns `JsonCodec.Serialize(host)`; kernel values are plain strings/longs/bools so this cannot throw after step 5 validated the host part.

### 5.2 `PySandbox.cs` (namespace `RvtDevHarness.Shim`; `using Autodesk.Revit.DB; using Autodesk.Revit.DB.Events; using Autodesk.Revit.UI; using RvtDevHarness.Protocol;`)
```
internal static class PySandbox
{
    private const string GroupName = "rvtharness python run";
    internal static PipeResponse Run(UIApplication uiApp, PythonHostRegistry.Registration host,
                                     string op, string requestJson, string? runId, bool keepRequested);
}
```
`Run` MUST be called on the UI thread from a `RequestDispatcher.Dispatch` work item (WP-1.5c). It never throws. Every `ErrorResponse` it builds sets `RunId = runId` (WP-1.4c F10). Steps, in order (quote the analog at each hook: `PreviewSandbox.cs:119-158` precondition block, `:170-233` subscribe/group/finally, `:258-291` `RollBack`):
1. **Preconditions (fail closed, host NOT called).** `app = uiApp?.Application`; null -> `ErrorResponse{exception, "python sandbox unavailable: the Revit Application could not be read"}`. Enumerate `foreach (Document d in app.Documents)` (non-generic `DocumentSet`, RS-05 Q2; each document read in its own try/catch). A document is ELIGIBLE iff `d.IsValidObject && !d.IsLinked && !d.IsReadOnly`. Deviation from plan line 237 (flagged for the orchestrator): family documents are INCLUDED, not skipped, because an unwrapped open family document would be a model change that survives a closed gate; linked documents and read-only documents cannot be modified and are skipped. If any eligible document has `IsModifiable == true` (a transaction already open, `PreviewSandbox.cs:153-158`) -> `ErrorResponse{exception, "python sandbox unavailable: a transaction is already open on '<title>'"}`. Zero eligible documents is allowed (the host still runs; there is nothing to keep).
2. **Capture start state once.** `var rails = RailSnapshot.Capture();` (`RailSnapshot.cs:104`); `gateOpenAtStart = rails.GateOpen`, `epochAtStart = rails.GateEpoch`. Nothing later re-reads the start state.
3. **Subscribe** (before any group starts, unsubscribe in the outer `finally`, each in its own try/catch like `PreviewSandbox.cs:223-233`): `app.DocumentChanged += OnChanged` and `app.DocumentOpened += OnOpened` (RS-05 Q4, `EventHandler<DocumentChangedEventArgs>` / `EventHandler<DocumentOpenedEventArgs>`, RS-05b 6b). `OnChanged` ignores events whose `e.Operation != UndoOperation.TransactionCommitted` and events for a document that is not an eligible one (copy `PreviewSandbox.IsSameDocument`, `:367-388`), then adds `e.GetAddedElementIds()/GetModifiedElementIds()/GetDeletedElementIds()` `.Value` into per-document `HashSet<long>`s, adds `e.GetTransactionNames()` (distinct) and increments `txCount`. `OnOpened` appends `e.Document` (RS-05b 6c: `Document` on `RevitAPIPostDocEventArgs`; skip null / `!IsValidObject`) to `opened`. Both handlers catch everything and log (never throw into Revit's event pipeline, `PreviewSandbox.cs:301-341`).
4. **Open one group per eligible document** (`new TransactionGroup(doc, GroupName)`, `group.Start() == TransactionStatus.Started`, `PreviewSandbox.cs:180-196`). If any group fails to start, roll back the groups already started (step 7 helper) and return `ErrorResponse{exception, "python sandbox unavailable: the transaction group could not be started on '<title>'"}`; the host is not called.
5. **Run the host.** `string? hostJson = null; var hostFailed = false; Exception? hostEx = null;` `try { hostJson = host.Dispatch(op, requestJson, runId); } catch (Exception ex) { hostFailed = true; hostEx = ex; }` then, if not failed, `var hostObj = PySandboxDecision.TryParseHostObject(hostJson)`; `hostObj == null` -> `hostFailed = true` (non-object response). The delegate was snapshotted by the caller (`host`), so a re-registration during the run cannot swap it mid-run.
6. **Rail check BEFORE the verdict.** `gateOpenAtEnd = TransactionGate.IsOpen; epochAtEnd = TransactionGate.Epoch;` (read first), then `railsTampered = RailSnapshot.RestoreIfChanged(rails, "python:" + op);` (nested inside the `HarnessEventHandler` outer bracket: the WP-1.4c acknowledgement dedupes the epoch line; the outer bracket will also see `TamperCount` move). `verdict = PySandboxDecision.Decide(new PyDecisionInput(keepRequested, gateOpenAtStart, gateOpenAtEnd, epochAtStart, epochAtEnd, railsTampered, hostFailed))`.
7. **Finalize every group, in REVERSE start order.** Rollback verdict: `RollBack(group,title)` = copy of `PreviewSandbox.cs:258-291` (private there; duplicate it, do not edit `PreviewSandbox`): not started -> false; `GetStatus() != Started` -> SECURITY, false; `RollBack()` must return `TransactionStatus.RolledBack`, else SECURITY, false; exception -> SECURITY, false. Keep verdict: `group.Assimilate()` (RS-05 Q1: "After a successful assimilation the transaction group is committed"), success iff the returned status equals `TransactionStatus.Committed` (repo use in generated code: `Cli\Snippets\SnippetWrapper.cs:210`); anything else or an exception -> attempt `RollBack` of that group and record `keepFailed = title`. Never call `Commit`. The group is ended on every path (RS-05: the group must be explicitly ended).
8. **Close documents the run opened** (after the groups ended, so no group is open on them): for each `opened` document not in the eligible-at-start list, `closed = doc.Close(false)` in try/catch (`Document.Close(bool saveModified)`, RS-05 Q2; returns false for the active document or a cancelled close; a `false` is recorded, not retried, and logged WARN). Documents opened during the run are never saved by the harness.
9. **Build the answer.**
   a. Any rollback unconfirmed -> `ErrorResponse{exception, "python sandbox: the rollback of '<title>' was not confirmed; its changes may still be in the document (SECURITY logged)"}`.
   b. `keepFailed != null` -> `ErrorResponse{exception, "python sandbox: keep was approved but assimilating '<title>' did not complete; other documents were finalized as logged - inspect the model"}`.
   c. `railsTampered` -> `ErrorResponse{RailTamper.ErrorCode, RailTamper.Message("python:" + op, null) + " For this Python run the document transaction groups were rolled back; files, saves and static state are outside that rollback."}`.
   d. `hostFailed` with an exception -> `ErrorResponse{ErrorCodes.PyHostUnavailable, "the Python host failed (" + ex.GetType().Name + ": " + ex.Message + "); the run was rolled back. If pyRevit was just reloaded, retry once it finished.", Stack = ex.ToString()}`; non-object response -> `ErrorResponse{exception, "the Python host returned a response that is not a JSON object; the run was rolled back"}`. (This is the plan's "stale delegate -> PyHostUnavailable" rule, line 235: ANY exception escaping the delegate is treated as a host failure because a healthy host catches `BaseException` itself, plan line 283.)
   e. Otherwise `new CoreResultResponse { Op = Ops.CorePrefix + "py", Ok = true, Data = PySandboxDecision.Merge(hostObj, txCount, txNames, deltas, openedDocs, kept: verdict == Keep) }` (a carrier only; WP-1.5c unwraps `.Data`; `Id` is set by the dispatcher).
10. Log one `ShimLog.Info` line: op, runId, `Reason`, group count, `txCount`, opened-doc count. NEVER log `requestJson`, the host response, or the identity unsanitised (WP-1.1 audit carry-forward: `InvokePython` must not log `requestJson`).

## 6. Tests (`PySandboxDecisionTests.cs`; pure; red first: add `Decide => PyVerdict.Keep`, `ParseKeep => true`, `IsSafeOp => true`, `TryParseHostObject => null`, `Merge => ""` stubs, run, record the failing names, implement)
- `Decide_AllConditionsHold_Keeps`; `Decide_EachSingleFailure_Rollbacks` (6 cases: not requested, closed at start, closed at end, epoch +1, tampered, host failed).
- `Decide_ExhaustiveTruthTable_KeepsOnlyWhenAllGood`: loop all 2^6 boolean combos (epoch equal/unequal as the sixth) and assert Keep iff all good (64 cases, one test).
- `Decide_GateClosedAtStart_OpenedDuringRun_NeverKeeps` (start false, end true, epoch +1 and equal both) - the host cannot upgrade itself.
- `Reason_PrecedenceOrder_AndKeep` (all failing -> `"tx-not-requested"`; each lower one in turn; none -> `"keep"`).
- `ParseKeep` `[TestCase]`: true only for `{"tx":"keep"}`; false for `"Keep"`, `"KEEP"`, `" keep"`, `"keep "`, `true`, `["keep"]`, `"rollback"`, `{}`, `[]`, `"null"`, `""`, `null`, `{bad`, 65-deep nesting, a 1 MB string value.
- `IsSafeOp` `[TestCase]`: true `py.eval`, `py.run-tests`, `a`, 64 x `a`; false `null`, `""`, 65 x `a`, `Py.eval`, `py eval`, `py_eval`, `py.eval\n`, `é`.
- `TryParseHostObject`: object -> dict; `[]`, `"s"`, `null`, `{bad`, `{"a":1e999}` -> null.
- `Merge_KernelKeysOverwriteHostKeys` (host `{"kept":true,"tx_count":99,"x":1}` -> `kept` false per argument, `tx_count` the argument, `x` preserved); `Merge_ContainsExactlyTheFiveKeysPlusHostKeys`; `Merge_Output_RoundTripsThroughJsonCodecParse`; `Merge_DeltaListCappedAt10000_SetsDeltaTruncated` (10001 ids); `Merge_NoTruncation_OmitsDeltaTruncated`.
Honest coverage statement for the report: `PySandbox.Run` itself (groups, events, close) is Revit-bound and NOT unit-tested; it is covered by the build, the structural greps and the H1 checks. Net new unit cases >= 60.

## 7. Verification (repo root `C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness`; no `git stash/reset/checkout --/clean`; retry once on MSB3027/MSB3021)
1. Baseline `pwsh -File C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\run-unit-tests.ps1` -> `Failed: 0`; record N0. Red run, then green.
2. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj -c "Debug R24" -p:SkipAddinDeploy=true` and `-c "Debug R25" -p:SkipAddinDeploy=true` -> 0 Warning(s), 0 Error(s) (compiles `PySandbox.cs` on both TFMs: `ElementId.Value`, `Document.Close(bool)`, `TransactionGroup.Assimilate` must resolve).
3. `dotnet build ...\src\RvtDevHarness.Core\RvtDevHarness.Core.csproj -c "Debug R24"` / `-c "Debug R25"`; `...\src\RvtDevHarness.Mcp\RvtDevHarness.Mcp.csproj -c Debug`; `...\src\RvtDevHarness.Cli\RvtDevHarness.Cli.csproj` -> clean.
4. `pwsh -File ...\scripts\run-unit-tests.ps1` -> `Failed: 0`, `Passed: N0 + N`, N >= 60.
5. `dotnet build ...\tests\RvtDevHarness.Tests.Revit\RvtDevHarness.Tests.Revit.csproj -c "Debug R24"` -> clean.
6. pwsh structural: `Select-String -Path ...\src\RvtDevHarness.Shim\PySandbox.cs -Pattern '\.Commit\(\)'` -> none; `-Pattern 'Assimilate\(\)'` -> exactly 1; `-Pattern 'TransactionGate\.(Open|Close|Issue|Revoke|TryConsume|Restore)|SaveSyncGuard\.Allow'` -> none; `-Pattern 'requestJson'` appears only as a parameter/pass-through, never inside a `ShimLog.` call (read the matches); `...\PySandboxDecision.cs -Pattern 'Autodesk\.Revit'` -> none; `Select-String -Path ...\src\RvtDevHarness.Shim\*.cs -Pattern 'InternalsVisibleTo|TaskDialog|MessageBox'` -> no new hit; `git diff` limited to the Files table = the 4 paths.

## 8. Boundaries
Do NOT change: `PreviewSandbox.cs`, `QuerySandbox.cs`, `CommandInvoker.cs`, `RailSnapshot.cs`, `TransactionGate.cs`, `KernelServices.cs`, `ShimApp.cs`, Protocol, Core; no PackageReference, no dialog. CLAUDE.md rails in scope, verbatim: "A marked (query) type running while the gate is closed executes inside a shim-owned transaction that is always rolled back (`QuerySandbox`), so the marker buys read access only; and the shim snapshots gate + guard around every hot-loaded execution and reverts any change (`RailSnapshot`, logged as SECURITY)." / "There is no protocol path to open it." / "No dialogs (`TaskDialog`/`MessageBox`) anywhere in shim code - a modal blocks the UI thread".
How the C# rails map to Python (the answer to "what plays the role of the loaded type"): there is NO type and NO read-only marker for Python; the kernel never trusts a caller's "this is read-only". Every run is wrapped; with the gate closed at start the verdict is Rollback whatever the request says, so a Python run has QuerySandbox semantics (reads work, changes vanish); with the gate open at start AND end, an unchanged epoch, no tamper and `tx:"keep"`, the changes are assimilated (one undo item). The request only lowers privilege.
Threat model (entry -> variant -> rule): `PySandbox.Run` is reached only from `KernelServices.InvokePython` (1.5c) via the one dispatcher -> `HarnessEventHandler` outer `RailSnapshot` bracket. Variants: Python commits its own transaction with the gate closed (group rolls it back, step 7); Python opens/closes/aborts its own `TransactionGroup` (nested inside ours, rolled back with it); Python leaves a transaction open (our `RollBack` throws -> unconfirmed -> SECURITY + error, step 7/9a); Python flips the gate open during a run that started closed (Decide: start state wins, rollback); Python opens and closes the gate (epoch moves -> rollback + `RailSnapshot` SECURITY); Python lifts the guard and leaves it lifted (flag compare -> reverted, tamper, rollback); Python writes `_isOpen`/`_epoch` or calls `Open()` by NonPublic reflection: public-only reflection is already denied (WP-1.4e), NonPublic reflection is NOT stopped and the epoch is NOT relied on - the start-state read plus the end-state read decide, and a flag left changed is reverted; Python opens another document (tracked by `DocumentOpened`, closed `Close(false)`, never saved); Python opens a document and modifies it while the gate is open (not wrapped: no group existed at start; closed without saving, step 8); Python saves (SaveSyncGuard cancels); Python returns hostile JSON (non-object, `1e999`, key `kept`): step 5/`Merge`; the host throws or is stale (step 9d); `tx` missing/odd (rollback default); op string hostile (`IsSafeOp`, checked by 1.5c); two documents open (one group each).
Residuals (state in the report): (1) guard lift -> Save -> re-arm inside one run is invisible (WP-1.4c F4) and a save carries the in-group changes to disk; (2) files, shared-parameter path, static state, background threads or Revit event handlers the script registers are outside the document undo scope (plan line 104); (3) NonPublic reflection can still reach every rail member; (4) partial results across several documents if one assimilate fails (9b); (5) a document opened by the script that is the active document cannot be closed (`Close` returns false) and keeps any changes made in it; (6) a long run blocks the Revit UI and a CLI timeout does not cancel it (plan line 562); (7) a Python run marks a pending previewed change stale via `PreviewStaleness` (it is not wrapped in `OwnChanges`): fail-safe; (8) the inner-group/`DocumentChanged` behaviours below are UNVERIFIED until the H1 live checks.
Concurrent siblings: none in these 4 files; the unit csproj is shared with every WP that links a source (edit by anchor). WP-1.5c (KernelServices, ShimApp) lands after this one.

## 9. Done
1. Only the 4 Files-table paths changed (`git diff --stat` / status).
2. All section-7 builds clean; unit suite green with count up by >= 60; red names recorded.
3. Structural greps in 7.6 give the stated results; `Decide` has exactly the six-term conjunction of 5.1.1.
4. The report states the deviations (family documents included, host-failure condition) and residuals 1-8.
5. H1 (human, Revit 2024 + 2025, AFTER WP-1.5c and a stub host; run via a throwaway registered delegate): gate closed + `tx:"keep"` -> a delegate that commits a wall/parameter edit leaves the model unchanged; gate open + `tx:"rollback"` -> unchanged; gate open + `tx:"keep"` -> one undo item named `rvtharness python run`; a delegate that throws -> rolled back, `py-host-unavailable`; two open documents -> both groups; a delegate that opens a second file -> closed afterwards; the reported `delta` matches the real change on a kept run AND on a rolled-back run (spike S4/S5: `DocumentChanged` on group rollback and per-inner-transaction events are UNVERIFIED in RS-05).

## 10. Research gaps
- G1 (non-blocking for coding, BLOCKING for relying on `delta`/`openedDocs` in Phase 3): RS-05 "Unverified" 1-2: whether `DocumentChanged` fires on group rollback and per inner transaction of an assimilated group; the `TransactionCommitted` filter is the repo's own claim (`PreviewSandbox.cs:294-300`). Spike S4/S5.
- G2 (non-blocking for coding; BLOCKING before Phase 2): RS-05 "Unverified" 3-4: several simultaneous `TransactionGroup`s on different documents, and `Document.Close(false)` behaviour. Fail-closed here (start failure -> error, close failure -> logged).
- G3 `UNVERIFIED:` that `TransactionGroup.Assimilate()` returns `TransactionStatus.Committed` on success (RS-05 quotes the signature and "the transaction group is committed" but not the returned member). Fail-closed: any other value -> rollback + error. H1 keep check proves it.
- G4 `UNVERIFIED:` the exception type a stale IronPython/pyRevit delegate throws after a pyRevit Reload (no fact sheet). Not needed: every escaping exception maps to `py-host-unavailable`.
- G5 `UNVERIFIED:` `foreach (Document d in app.Documents)` on the non-generic `DocumentSet` (RS-05 Q2 is an inference from the signature, not a remark).
