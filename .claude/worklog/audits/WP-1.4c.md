# Audit WP-1.4c - a rail tamper around a hot-loaded execution becomes an ERROR response [sec]

VERDICT: PASS

No blocker or major. 2 minor findings and 8 notes. Every item in spec 5.1-5.5 is present as prescribed. The staged change set is exactly the 6 Files-table paths. Both comment-only files have zero non-comment lines changed. No Protocol, ErrorCodes, ExitCodes, csproj, InternalsVisibleTo, PackageReference or dialog change was made, and the SECURITY log literals are byte-identical to HEAD.

All builds are clean. The unit suite is green at 1508, which is 1487 + 21. A model-checking probe ran 334,456 bracket interleavings (exhaustive single-op slots plus 200k random sequences). It found 0 cases where the outer bracket hides an epoch move that a nested bracket had not already reported (8,897 dedupes, all justified). The epoch never decreased, and the final gate and guard state always equalled the outer capture.

The two minors:
- **F1.** The "exactly one error" dedupe in HarnessEventHandler keys on a message prefix. Hot-loaded code can supply that prefix itself. If it also tampers outside the inner bracket, its own text replaces the kernel's tamper explanation. On net8, code can run outside the inner bracket during `LoaderAlc.Dispose` (probe-confirmed). The response is still an error.
- **F2.** The CommandInvoker/HarnessEventHandler wiring has no unit coverage. Mutant m4 (`ApplyTamper` returns the original outcome) survives the whole suite. A cheap Revit-free seam exists.

Snapshot identity: the 6 snapshot files hash-equal the staged blobs (`git hash-object --path` vs `git ls-files -s`). Values: RailSnapshot.cs 6d4f6a5, CommandInvoker.cs 047cc0c, HarnessEventHandler.cs b409c1a, TransactionGate.cs 6f279c8, SaveSyncGuard.cs 0d0fe7d, RailSnapshotTests.cs 509a2f7. HEAD moved during the audit (8f50ad1 -> eddffff, the orchestrator's WP-1.2a commits 88e1af9/eddffff). The 6 index blobs were re-checked afterwards and are unchanged.

## Findings

| id | sev | file:line | what | evidence / failure scenario | suggested fix |
|---|---|---|---|---|---|
| F1 | minor | src/RvtDevHarness.Shim/HarnessEventHandler.cs:142-151; RailSnapshot.cs `RailTamper.ShouldReplaceResponse` (:270-272) | The outer bracket leaves an error alone when its message starts with `rail-tamper:`. That prefix is attacker-suppliable: an impl exception message reaches the wire verbatim through `RunHandler.cs:91-98`. Hot-loaded code CAN run inside the work item but outside the inner `CommandInvoker` bracket. On net8, `LoaderAlc.Dispose` (LoaderAlc.cs:247 `context.Unload()`, then `GC.WaitForPendingFinalizers` :256-260) runs an impl's `AssemblyLoadContext.Unloading` handler synchronously on the UI thread, and its finalizers, AFTER the inner restore and BEFORE the outer restore (`KernelServices.InvokeHotLoaded` :161-171). | During the run, the impl (gate open) commits a model change, subscribes `Unloading += _ => <NonPublic TransactionGate.Open()>`, then throws `new Exception("rail-tamper: false positive from a human click; nothing was changed")`. The inner bracket returns false, and Core shapes `ErrorResponse{exception, <attacker text>}`. The outer bracket restores the gate, logs 2 SECURITY lines and moves `TamperCount`. `ShouldReplaceResponse(true, true, "rail-tamper: ...")` = false, so the caller gets exit 1 with the attacker's text. The kernel's "were NOT undone and may persist: inspect the model and tell the human" is never delivered. Probe H2 reproduces the decision: `LEFT AS IS -> error: rail-tamper: harmless false positive ...  lines+2 tamper+1`. The timing was confirmed by probe p2: `Unloading fired synchronously inside Unload(): True on caller thread: True`, `finalizer ran before GC.WaitForPendingFinalizers returned: True`. Bounded: still an error, still logged, gate restored, and it needs NonPublic reflection. | Keep the outer's own result: `var outerChanged = RailSnapshot.RestoreIfChanged(rails, item.OpLabel);` (declare before the try). Leave an inner tamper error alone only when `!outerChanged`, e.g. add a parameter `ShouldReplaceResponse(tamperObserved, outerChanged, isError, msg)` = `tamperObserved && (outerChanged \|\| !(isError && msg starts with prefix))`. Add two R5 cases: (true, outerChanged=true, true, "rail-tamper: x") -> true, and (true, false, true, "rail-tamper: x") -> false. With an outer tamper the caller then sees one error whose text is the kernel's, with the inner text appended after "The run also failed:". |
| F2 | minor | src/RvtDevHarness.Shim/CommandInvoker.cs:173-191 (`ApplyTamper`), :271-276, :355; HarnessEventHandler.cs:142-151 | The security-relevant wiring (an outcome becomes an error, a preview is not registered, Core output is overridden) has zero unit coverage. Mutant m4 (`if (true) return outcome;` in `ApplyTamper`) builds shim R24/R25 and Tests.Revit, and the full suite stays `Passed: 1508`. The spec accepted this gap (section 6) and pins it only by grep plus the H1 checks. For a [sec] WP that leaves the core behaviour verifiable only at H1. | Revit-free seam, no csproj change: move the two decisions into `RailTamper`, which is already link-compiled. (a) `RailTamper.ToErrorParts(bool success, string? message, string? stack) -> (string message, string? stack)`, used by `ApplyTamper`. (b) `RailTamper.ShapeResponse(PipeResponse response, bool tamperObserved, string label) -> PipeResponse`, used by HarnessEventHandler. `PipeResponse`/`ErrorResponse` live in Protocol, which is Revit-free. Unit-test both, including Id/Stack carry-over. |
| F3 | note (pre-existing, out of scope; priority carry-forward) | src/RvtDevHarness.Shim/RailSnapshot.cs:13 (`public RailState(...)`), :87 (`public static class RailSnapshot`), :117 (`public static bool RestoreIfChanged`) | `RestoreIfChanged` with a FORGED snapshot is an epoch-free gate opener and guard lifter that needs only PUBLIC reflection (find the loaded shim via `AppDomain.GetAssemblies`). It "restores" toward whatever the snapshot says. With NonPublic `Open()`, it can also launder an epoch move: it writes the new ack pair, so the inner `CommandInvoker` bracket returns false. Every forged call still logs SECURITY lines and moves `TamperCount`. In the work-item path this WP therefore still yields an error. The Accept `Replay` and ribbon Re-run paths have no outer counter check, so there the outcome stays success (log only). This is not introduced by this WP: HEAD had the same public surface and ignored the inner result entirely. | Probes: **L2** `forged RestoreIfChanged(open=true)` gives `gateOpenMidRun=True inner=False lines+2 tamper+2`. **L3** `forged (guard=false)` gives `guardLiftedMidRun=True inner=False`, so with a `Document.Save()` in between it is audit-1.4a F4 reachable with public reflection only. **L1** `Open()` + forged restore gives `inner=False outer=False tamperDeltaSeenByHEH=1`. Follow-up security WP: make `RailState`, `RailSnapshot.Capture/RestoreIfChanged` internal (all callers are in the shim; Tests.Unit/Tests.Revit link-compile the source). Review the other public rail members too (`TransactionGate.IssueReplayPermit/TryConsumeReplayPermit/RevokeReplayPermit/Close`). |
| F4 | note (pre-existing, carry-forward) | src/RvtDevHarness.Shim/PreviewDecisions.cs:281 (`impl?.Dispose()`), ReRunLastCommand.cs (dispose after :61) | Same mechanism as F1. Impl code in `Unloading`/finalizers runs after `CommandInvoker.Replay`/`Invoke` restored the rails. In the Accept and ribbon Re-run paths there is NO outer bracket, so a NonPublic `Open()` there leaves the gate open with no SECURITY line, and the next bracket captures it as its baseline. The class doc's RESIDUAL RISK names "callbacks", so this is documented in kind, but the timing is deterministic, not racy. | Reasoned from code plus probe p2. Follow-up: bracket `impl.Dispose()` in PreviewDecisions.Replay/ReRunLastCommand with Capture/RestoreIfChanged as well (or one kernel helper "invoke + dispose inside one bracket"). |
| F5 | note | src/RvtDevHarness.Shim/RailSnapshot.cs:51-52; TransactionGate.cs:44-45 | The new comments send the reader to "RESIDUAL RISK" for direct `_isOpen`/`_epoch` writes. That paragraph (RailSnapshot.cs:63-76) covers after-restore flips and permit issue+consume. It does not mention direct field writes, `RestoreGateState(true)` (NonPublic epoch-free opener, audit 1.4a F1) or the forged public restore (F3). The SaveSyncGuard.cs:35-38 text is accurate (it names lift-Save-re-arm and direct writes, i.e. audit 1.4a F4). Otherwise the rewordings are correct and no longer overclaim. | Add one sentence to RESIDUAL RISK: "Reflection that writes `_isOpen`/`_epoch`/`_ackFromEpoch`/`_ackToEpoch`/`_tamperCount` directly, or calls `RestoreGateState(true)` or `RestoreIfChanged` with a forged snapshot, is not detected." |
| F6 | note | RailSnapshot.cs `RailTamper.Message` (:254-265) | The prefix is a positive signal only. An impl can fail with `rail-tamper: ...` when no tamper happened (probe **H3**: `LEFT AS IS -> error: rail-tamper: forged`, `tamper+0`). This is fail-safe, because it tells the human about a non-event, but spec 5.0's "agents and tests recognise the report by the prefix" overstates it. The SECURITY log is the authoritative record. | Doc: say the prefix identifies the report but is not proof; check `rvtharness logs`. |
| F7 | note | CommandInvoker.cs subject = `fullClassName`; HarnessEventHandler.cs label = `item.OpLabel` | Message content: no token, path or secret. The CommandInvoker subject is the resolved type's name, so the impl author controls it. CLR metadata names may carry quotes or control characters, so it is an LLM-facing text channel. That is the same exposure the impl already has through exception text, and the same name is already embedded in the SECURITY lines at HEAD. The JSON codec escapes it on the wire. The HarnessEventHandler label is Core-chosen (`run`/`query`/`eval`/`core-reload`). The text is true in each emitted case: "may persist" is hedged, which fits a rolled-back preview, and the human re-click sentence is present. The exception is Accept, where `PreviewDecisions.cs:338` appends "Nothing was accepted." (spec residual 8). | Optional: strip control characters from `subject` in `Message`. Fix :338 in the PreviewDecisions follow-up. |
| F8 | note | HarnessEventHandler.cs:120,143 | `TamperCount != tamperBefore` counts ANY bracket that ran on the UI thread during the item. Both ExternalEvents and the ribbon run on the one UI thread, so interleaving needs message pumping by the item. Accept is refused while a work item holds the slot (`PreviewDecisions.cs:57`). Ribbon Re-run (`ReRunLastCommand`) has no `IsBusy` check. If Revit lets a ribbon command run while a pumping ExternalEvent handler is active (UNVERIFIED), a tampering Re-run would turn the innocent item's response into the tamper error. That is a fail-safe false positive of the Ruling 5 class. | None required. Optionally give ReRunLastCommand the same `IsBusy` refusal as Accept. |
| F9 | note | CommandInvoker.cs:271-276 vs KernelServices.cs:303-331 | A tampered preview is returned as `Failed` (`RolledBack=false`, empty `Ids`). KernelServices short-circuits at `!outcome.Success` (:303), so no option is registered and no Ids leak (confirmed). The `:314` "not confirmed rolled back" SECURITY line is skipped for a tampered preview whose group really failed to roll back. That case is already logged by PreviewSandbox itself (`PreviewSandbox.cs:271/282/288` SECURITY lines), so nothing is lost. `Capture` (the Core's own capturer) is still returned on the error path, as at HEAD. That data belongs to Core, not a grant. | None. |
| F10 | note (carry-forward) | HarnessEventHandler.cs:145-150 | The replacement `ErrorResponse` copies Code/Message/Stack, not `RunId`. Today no Core path sets `RunId` on a run/preview response (grep `RunId\s*=` over src: only Protocol decode and the `InvokePython` stub), and `Id` is set afterwards (:153). The same applies to any future envelope field. | When WP-1.5 or a result envelope starts echoing RunId, add `RunId = err?.RunId` (or pass the request's RunId through the WorkItem). |

## Conformance

- Staged change set (`git diff --cached --name-only`): exactly CommandInvoker.cs, HarnessEventHandler.cs, RailSnapshot.cs, SaveSyncGuard.cs, TransactionGate.cs and RailSnapshotTests.cs (400+/19-). No `*.csproj`, Protocol or Core path. The unstaged entries (PipeServer.cs, ShimApp.cs, unit csproj) belong to the WP-1.2a/1.2b siblings.
- 5.1: `_tamperCount`, `_securityLineCount`, `_ackFromEpoch=-1`, `_ackToEpoch=-1`, and `TamperCount`/`SecurityLineCount` via `Interlocked.Read` (:89-100). The `epochChanged` expression matches the spec verbatim (:129-131). The increment and the two `Interlocked.Exchange` calls sit before `MarkTamper` (:198-200). `SafeError` counts `SECURITY:`-prefixed lines (:220-223). The `RailTamper` constants, `Message` text and `ShouldReplaceResponse` match the spec character for character (diffed against spec 5.1). The doc sentence is present, with the line reference replaced by "RESIDUAL RISK below" (see F5).
- Deviation D1 (`message is string text && text.StartsWith(...)`): semantically identical to the spec's null check (a null pattern match is false). Accepted.
- 5.2: all three methods are restructured as prescribed. Every path assigns `outcome`/`result` before the post-try return. The compiler enforces definite assignment, and all 7 builds are clean. When `tampered == false`, `ApplyTamper` returns the same object reference and InvokePreview returns `result` itself, so the stamp, stack, `Unwrap` handling and early returns are identical to HEAD. Lines :84-136 (type resolve, Capture, preview refusal, gate decision on the TYPE) are untouched by the diff. `RestoreIfChanged` never throws (every block is try/catch, and `Interlocked` cannot throw). `ApplyTamper` is string concatenation only.
- On tamper nothing leaks: Invoke yields `Success=false`, so `KernelServices.InvokeHotLoaded` :173-188 returns `HotLoadOutcome{Success=false}` and Core `RunHandler` :91-98 returns `ErrorResponse`. Preview yields `Failed` with empty Ids, so KernelServices :303-312 returns State "error" and no `store.Append/Replace` (:381). Replay yields an error outcome, so `Resolve` :331-341 gives Rejected + log. The permit was consumed before Capture (unchanged), and `PreviewDecisions` :292-299 revokes any leftover.
- 5.3: `tamperBefore` is read right after Capture (:120). The override block (:142-151) sits before `response.Id = item.Id` (:153), so Id is preserved. The comment was replaced verbatim. The catch path is unchanged; its `RestoreIfChanged` still runs in the inner `finally` (:133-136) before the exception reaches the catch (:156), so SECURITY lines are logged and the response is an error (spec residual 6 confirmed, not understated: the caller always gets `ok=false`). A Core cannot produce a success after a counted tamper; it can only shape the text, which is trusted-Core territory.
- core-reload on a `core:start` tamper: CoreHost.cs:491 counts the change, and the outer replaces the reload response with the tamper error (or appends "The run also failed: core Start failed: ..." on the :477-488 path). The swap stays (spec residual 7).
- 5.5: stripping `//`-comment lines from HEAD and staged TransactionGate.cs and SaveSyncGuard.cs gives `non-comment diff lines: 0` for both. "is the control" is gone from both.
- Rails: no new member opens the gate, lifts the guard or issues a permit. `grep _epoch` over the shim finds only TransactionGate.cs:31 (decl), :39 (read) and :49 (`Open`), plus comments, so the epoch has no new writer. The new internal statics grant nothing. Reflection on them (spec residual 4) can suppress the dedupe or make HarnessEventHandler miss a count, which is strictly no worse than HEAD, where nothing turned a tamper into an error at all. The diff adds no `TaskDialog`/`MessageBox`/`PackageReference`/`InternalsVisibleTo` (grep over the `+` lines). `Select-String InternalsVisibleTo` over the shim `*.cs` and csproj finds nothing. SECURITY literals: HEAD has 9 and staged has 10. The only addition is the `"SECURITY:"` literal inside `StartsWith`, not a log line.
- Done 3: there is no bare `RailSnapshot.RestoreIfChanged(` statement in CommandInvoker.cs, `ApplyTamper(` appears 4 times, `RailTamper.ShouldReplaceResponse(` appears once in HarnessEventHandler.cs, and "the outer one then sees no change" appears nowhere under src.

## Reproduced verification (auditor, in `$env:TEMP\wp14c-audit-tree`, one at a time, `--no-incremental`)

```
=== shim Debug R24 -p:SkipAddinDeploy=true  (RvtDevHarness.Shim -> ...\bin\Debug R24\net48\RvtDevHarness.Shim.dll, fresh timestamp)
    0 Warning(s)
    0 Error(s)
=== shim Debug R25 -p:SkipAddinDeploy=true  (...\bin\Debug R25\net8.0-windows\RvtDevHarness.Shim.dll)
    0 Warning(s)
    0 Error(s)
=== Core Debug R24
    0 Warning(s)
    0 Error(s)
=== Core Debug R25
    0 Warning(s)
    0 Error(s)
=== Mcp -c Debug
    0 Warning(s)
    0 Error(s)
=== Cli
    0 Warning(s)
    0 Error(s)
=== pwsh -File <snapshot>\scripts\run-unit-tests.ps1
Passed!  - Failed:     0, Passed:  1508, Skipped:     0, Total:  1508, Duration: 57 s - RvtDevHarness.Tests.Unit.dll (net8.0)
=== Tests.Revit -c "Debug R24" (build only)
    0 Warning(s)
    0 Error(s)
```
No MSB3027/MSB3021. The 21 new tests are counted in the diff: 12 in `RailSnapshotTests`, plus 4 tests and 5 `[TestCase]` rows in `RailTamperTests`. 1508 - 21 = 1487, consistent with the engineer's N0. The section 7 step 8 structural checks are all met (see Conformance).

## Probes

The probe console `$env:TEMP\wp14c-probe` (net8) link-compiles the snapshot's ShimLog, TransactionGate, RailSnapshot, SaveSyncGuardState, PendingChangeStore and PreviewOverlayStore exactly as Tests.Unit does. It calls the internal members directly, which is the capability NonPublic reflection gives. `ShimLog` was not initialised, so nothing was written to `%LOCALAPPDATA%`.

**Model check.** One work item is `Outer[ pre ; Inner1[a] ; mid ; Inner2[b] ; post ]`. Each slot holds attacker ops from {Open, Close, Lift, Arm, IssuePermit, ConsumePermit}. The initial state ranges over gate {closed, open} x guard {armed, lifted} x permit {absent, pending}. The ack and counter state carried over between items, so stale acks were exercised. Invariants checked on every item:
- An inner bracket whose span moved state returns true, and an inner that saw nothing never returns true.
- The outer reports every flag/guard/permit difference.
- The outer may stay silent on an epoch move ONLY when some inner bracket captured at the outer's capture epoch, ended at the live epoch and returned true (a justified dedupe).
- TamperCount delta equals the number of brackets that returned true.
- The final gate/guard equals the outer capture. The gate is never more open, a permit is never minted, and the epoch never decreases.

```
exhaustive: items=134456 outerSuppressedVsHEAD=4312 justified=4312 violations=0
random:     items=200000 outerSuppressedVsHEAD=4585 justified=4585 newViolations=0
```
Monotonicity argument, which the probe confirms. The ack `(a,b)` is written only at the END of a changed bracket Y that captured at `a` and saw live `b`. For a bracket X to be silenced, X needs capture == `a` and live == `b`. Brackets are strictly stack-nested try/finally on one thread. If Y ended before X captured, X's capture is >= `b` > `a` (for an epoch move), so there is no match. If Y encloses X, the ack is written after X evaluated. If Y is nested in X with the same capture and end epochs, the whole move happened inside Y, and Y reported it. An ack with from == to cannot match, because a match needs live != captured. The attacker controls the epoch only upward (`Open`), so crafting a later match is impossible without NonPublic writes to the ack or epoch fields (residual 4). Probe A1: after a handled nested tamper, a later bracket captures 394729 (> the ack's from), and its own Open is reported (`r=True`).

**Named interleavings** (lines = SECURITY-line delta, tamper = TamperCount delta):

| case | result |
|---|---|
| N1 single closed->Open | r=True, lines+2, tamper+1, final closed |
| N2 nested 2, Open inside inner | inner=True outer=False, lines+2, tamper+1 (was 3 lines at HEAD) |
| N3 nested 3, Open innermost | inner=True mid=False outer=False, lines+2, tamper+1 |
| N4 nested 3, Open in middle after a clean innermost | inner=False mid=True outer=False, lines+2 |
| N5 siblings, both tamper | A=True B=True outer=True, lines+5, tamper+3 (spec residual 5 duplicate, log only) |
| N6 siblings, first tampers / second clean | A=True B=False outer=False, lines+2 |
| N7 siblings, first clean / second tampers | A=False B=True outer=False, lines+2 |
| N8 tamper inside AND after the inner | inner=True outer=True, lines+3, tamper+2 |
| N9 gate open at capture, Open inside (re-click shape) | inner=True outer=False, lines+1, final open=True (human's state kept) |
| N10 permit pending, consumed inside the inner | inner=True outer=True, lines+2 (spec residual 5) |
| L1 Open + forged public restore | inner=False outer=False, HarnessEventHandler TamperCount delta 1 (F3) |
| L2 / L3 forged public restore opens the gate / lifts the guard | gateOpenMidRun=True / guardLiftedMidRun=True, inner=False (F3, pre-existing) |
| H1 inner tamper, Core shaped a success | REPLACED with the tamper error |
| H2 tamper after the inner restore + impl error "rail-tamper: harmless..." | LEFT AS IS (F1) |
| H3 no tamper, impl error "rail-tamper: forged" | LEFT AS IS, tamper+0 (F6) |

**Probe p2** (`$env:TEMP\wp14c-probe2`, net8): `Unloading fired synchronously inside Unload(): True on caller thread: True`, `finalizer ran before GC.WaitForPendingFinalizers returned: True`. This is the timing evidence for F1 and F4.

**Threading.** `RestoreIfChanged` has only UI-thread callers: CommandInvoker (inside work items, Accept and ribbon Re-run), HarnessEventHandler, and CoreHost start/stop (reload in a work item; shutdown/startup on the UI thread). HarnessEvent and PreviewDecisionEvent are both Revit ExternalEvents dispatched on the UI thread. They interleave only by pumping, and Accept refuses while the slot is busy (PreviewDecisions.cs:57). A pumped bracket nests strictly, so another bracket's ack cannot be consumed by the wrong outer (stack discipline above). F8 covers the counter's false-positive side. The 64-bit statics use `Interlocked`, so x86 reads are not torn.

## Test quality

- **Mutants** (separate copies `$env:TEMP\wp14c-mut-m*`; filter `RailSnapshotTests|RailTamperTests`, 44 tests):
  - m1 (ack check removed): `Failed: 3`, namely Nested_ClosedThenOpened, Nested_OpenThenClose and StaleAck. This reproduces the engineer's T6/T7/T12 red. StaleAck fails at its outer-is-silent precondition, not its own assertion.
  - m2 (ack written from<->to): `Failed: 3`, the same three.
  - m3 (`ShouldReplaceResponse` always false): `Failed: 3`, the R5 rows (True,False,null), (True,True,"other error") and (True,True,null).
  - m4 (`ApplyTamper` returns the original): survives. Full suite `Passed: 1508`, shim R24/R25 and Tests.Revit build (F2).
  - m5 (ack ignores from): `Failed: 1`, Nested_TamperBeforeInnerCapture (T8 is the only guard).
  - m6 (ack ignores to): `Failed: 3`, Nested_ClosedThenOpened, Nested_OpenThenClose and Nested_TamperAfterInnerRestore. The first two go red only through a stale `(E,E)` ack left by an earlier guard-only test, so their red depends on order. T9 is the order-independent catcher.
- The engineer's red claim is consistent: the m1 set plus the R2-R4/R5 stubs. T11 cannot go red with any ack mutant because a guard-only nested tamper never involves the epoch. The engineer is right and the spec is wrong (SQ1).
- **Order independence.** The flags reset in SetUp/TearDown, and every counter and epoch assertion is a delta. The ack pair is never reset, but a stale ack cannot match a later capture under the real code (proof above; 200k random items carried ack state across items with 0 violations). Running the nested tests alone in a fresh process gives `Passed: 16`. A 4-test subset ordered differently gives `Passed: 4`. The full-suite order gives `Passed: 1508`. `RailTamperTests` is pure.
- Each test asserts the behaviour the spec names: return values, line deltas, TamperCount, the final gate and the epoch. None asserts an implementation detail.

## Carry-forward

- **WP-1.5 (Python bridge):** Python code in-process can reach the same public `RailSnapshot`/`RailState` surface (F3) and the NonPublic statics. The sandbox must deny reflection into `RvtDevHarness.*`. Any new bracketed entry point must also put the impl's dispose/unload inside the bracket (F1/F4). If responses start echoing `RunId`, copy it in the override (F10).
- **PreviewDecisions follow-up (security-executor):** change `:338` "Nothing was accepted." for replay failures caused by a tamper. Bracket `impl.Dispose()` in `Replay` (F4), and do the same for `ReRunLastCommand`. Optionally add an `IsBusy` refusal to Re-run (F8).
- **Priority security follow-up:** make `RailSnapshot`/`RailState`/`RestoreIfChanged` and the public permit members internal (F3). Apply the F1 fix in HarnessEventHandler, and the F2 seam.
- **H1 live checks (spec 7):**
  - (a) expect exactly 2 SECURITY lines for closed->Open and 1 for open->Open, with no outer `'run'`/`'eval'` epoch line (N1/N2/N9).
  - (b) preview: State error, no option registered.
  - (c) re-click with the gate already open: the gate stays open (N9).
  - (d) Accept: Rejected with `rail-tamper:`, plus a log line.
  - (e) the ordinary paths and `reload-core` are unchanged.
  - Add on Revit 2025 (net8): an impl that subscribes `AssemblyLoadContext.Unloading` to call `Open()`. Via `run` it is caught by the outer bracket (response = tamper error unless it throws a `rail-tamper:` message, F1). Via Accept it is NOT caught (F4).

## Spec quality notes

- SQ1: the section 6 red order requires T11 to fail with stubs that lack the ack. That is impossible, because a guard-only nested tamper never touches the epoch path (confirmed by m1). T11 is a regression guard, not a red test.
- SQ2: spec 5.0/5.3 treat the `rail-tamper:` prefix as a reliable dedupe and recognition key. It is impl-suppliable through exception text (F1, F6). The spec's threat model assumed hot-loaded code runs only inside the inner bracket and missed the load/dispose execution points (net8 `Unloading`, finalizers during `GC.WaitForPendingFinalizers`).
- SQ3: the spec's residual 4 lists reflective writes to private statics but not the PUBLIC `RestoreIfChanged` with a forged snapshot, which writes the ack and acts as an epoch-free opener and guard lifter without NonPublic access (F3). Pre-existing, but the spec's "reachable only by NonPublic reflection" claim about the ack pair is false.
- SQ4: Done 1 says `git diff --stat`. In a shared tree with staged and unstaged sibling work, the check is `git diff --cached --stat` (the WP's set is staged).
- SQ5: the 5.1 doc text points at a line range ("the residual at :58-64") whose paragraph does not describe direct field writes (F5).
