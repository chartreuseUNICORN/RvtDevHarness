# WP-1.6a audit - app-event relay, owner-scoped registrations, CoreHost lifecycle [sec]

**Verdict: PASS** (0 blocker, 0 major, 3 minor, 7 notes)

Auditor: independent opus pass, 2026-11-10. Audited tree: `%TEMP%\wp16a-audit-tree` (HEAD 93f3d12 + this WP; sibling CLI edits removed). Each of the five WP files in the snapshot is byte-identical to the staged blob in the real repo (`git show :<path>` compare, all 5 True). Untouched rails are identical to HEAD: `RvtDevHarness.Shim.csproj`, `HarnessContract.cs`, `RailSnapshot.cs`, `TransactionGate.cs`, `ShimApp.cs`, `HarnessCore.cs` (all True). Probes and mutants ran in a separate copy (`%TEMP%\wp16a-aud-mut`). Nothing was changed in the real repo apart from this file.

## 1. Spec conformance

| Spec item | Status | Evidence |
|---|---|---|
| 5.1 signatures, consts (8 / 20 / 3), required log (ArgumentNullException) | OK | AppEventRelay.cs:41, :62-67 |
| NewOwner Interlocked, first 1 | OK | :81; T16 |
| EnterStart nests, restores previous, idempotent | OK | :88-93, StartScope :446-463; T8 |
| Subscribe rules 1-4, never throws, MaxSinks check under the lock | OK | :99-137 |
| Copy-on-write `volatile Registration[]`; Raise* take no lock | OK | :58, :225-261. The lock is taken only on the revoke path (`r.Dispose()` after a throw or tamper), never around sink code |
| Registration: volatile sink, owner, overrun counter; Dispose idempotent, clears the sink under the lock | OK | :411-444, Remove :339-369; T5, T6 |
| RevokeOwner: owner 0 -> 0, returns the count, never throws | OK (D4) | :143-196; T7 |
| Deliver: depth guard logged once per relay, enum dispatch, allocation-free hot path | OK | :225-261 |
| Bracket: Capture before, RestoreIfChanged in finally; tamper -> SECURITY log + revoke; throw -> log + revoke; slow -> capped log, kept | OK (D2, D3) | :263-337; T9-T13 |
| Null document / args not forwarded | OK | :198-220; T4 |
| AppEventRelayState(LogToShim, 50, 25), LogToShim guarded | OK | :476-492 |
| 5.2 KernelServices: try/catch -> NoOpRegistration; nothing else changed | OK | `Compare-Object` of HEAD vs snapshot: only the SubscribeAppEvents doc and body differ. The WP-1.5c Python code is byte-identical. |
| 5.3.1 `_currentOwner` field | OK | CoreHost.cs:49 |
| 5.3.2 NewOwner before the start rails; Start inside the scope; RevokeOwner first in the catch | OK | CoreHost.cs:479-491 |
| 5.3.3 swap publishes the owner under `_gate`; RevokeOwner(old) right after StopCore, before DisposeQuietly | OK | CoreHost.cs:508-527 |
| 5.3.4 Shutdown takes and zeroes the owner under `_gate`; revokes after StopCore | OK | CoreHost.cs:298-320 |
| 5.3.5 rejected-core paths obtain no owner | OK | NewOwner comes after CheckContract |
| AutoLoad / last-core.json path | OK | AutoLoad -> LoadCore -> LoadCoreUnderReloadFlag (CoreHost.cs:267, :276), the same lifecycle |
| Files: exactly 5 | OK | `git diff --cached --stat`: 5 files, 1036 insertions(+), 4 deletions(-). Untracked/unstaged edits in the real tree (`Cli\*`, `HarnessCore.cs`, `WP-1.6b..1.9d` specs) belong to siblings, not this WP |
| Tests: 16 spec tests + 1 extra (T17, D1) | OK | AppEventRelayTests.cs; spec counted N0+16, the actual delta is +17 (note N9) |

Section 7.7 greps (run by me in the snapshot): `NoOpRegistration\.Instance;` in KernelServices -> 1 hit (:584, inside the catch); CoreHost `AppEventRelayState\.Relay\.RevokeOwner\(` -> 3, `EnterStart\(` -> 1, `NewOwner\(` -> 1; AppEventRelay.cs `Autodesk|Revit` outside comments and outside the `RvtDevHarness` namespace/using -> 0; `new AppEventRelay\(` in `src\RvtDevHarness.Shim\*.cs` -> 1 (AppEventRelay.cs:479); `InternalsVisibleTo|TaskDialog|MessageBox|PackageReference` in the staged diff -> 0; `RunScope|InvokePython|.Dispatch(` in the relay outside doc comments -> 0.

## 2. Findings

| id | severity | file:line | what is wrong | concrete failure scenario | minimal fix (described diff) |
|---|---|---|---|---|---|
| F1 | minor | AppEventRelay.cs:181 (RevokeOwner `r.ClearSink()`); AppEventRelayTests.cs (no revoke-path test) | D4 made revocation a separate code path from `Dispose`. T6 only proves `Dispose` drops the sink. No test pins that `RevokeOwner` drops the sink reference, or that a registration revoked mid-delivery is skipped in the same pass. Mutant A2 (delete `r.ClearSink();` in RevokeOwner) passes all 17 relay tests and the whole unit suite. It is killed only by my probes P04 and P06. | A refactor drops the ClearSink. The core holds its Registration in a field, and the Registration still references the sink. The kernel itself does not pin the context. But a delivery already in progress (an old core's sink calls into code that triggers a revoke) keeps delivering to a revoked sink in that pass, and the WP-1.1 line-142 guarantee ("not keep the sink reachable") is silently lost on the revoke path. Nothing turns red. | Add two tests to AppEventRelayTests: (a) a T6 twin using a `[NoInlining]` helper that registers, `RevokeOwner(owner)` and returns the registration; after GC the WeakReference is dead. (b) sink A's hook calls `RevokeOwner(ownerB)`; in the same raise, B receives 0 calls (my P04/P06 verbatim). |
| F2 | minor | AppEventRelay.cs:118 (`current.Length < MaxSinks`) and CoreHost.cs:519-527 (old owner revoked only after the swap) | `MaxSinks` is a global cap across owners. During a reload the old core's sinks are still registered while the new core's `Start` subscribes, so old + new must fit in 8. | An old core holds 5 sinks; the new core subscribes 4 in Start. 3 are honoured, the 4th is inert with one ERROR line, and after the swap the new core silently runs with 3 of 4 sinks (probe P08: "new core honoured 3 of 4"). With 8 sinks held, the next reload gets 0. Not a rail break (the core is trusted, fail-closed), but a functional trap that the spec did not state. | Either count per owner under the lock (`count(r => r.Owner == owner) < MaxSinks`; mutant A11 shows the suite would not notice either way), or document "a core may hold at most MaxSinks/2 = 4 sinks so a reload fits" in the AppEventRelay doc and in the 1.6b carry-forward (the Core registers exactly one). |
| F3 | minor | AppEventRelay.cs:331 (idle budget selection); AppEventRelayTests.cs T13 | The idle overrun path has no test: T13 uses `eventBudgetMs: 1` with DocumentChanged only. Mutant A8 (`budget = _eventBudgetMs` always) survives the suite and my probes. | A regression measures idle ticks against 50 ms instead of 25 ms. A sink that hogs every idle tick for 40 ms is never logged, and the plan's "logs any tick that runs over budget" is lost for exactly the hot path it was written for. | Add `SlowIdleSink_IsLoggedAgainstIdleBudget`: relay(eventBudgetMs: 1000, idleBudgetMs: 1), sink `WantsIdle = true`, OnIdle sleeps 5 ms, 3x RaiseIdle -> 3 lines containing "(budget 1ms)". |
| N1 | note | AppEventRelay.cs:446-463 | StartScope restores the value captured at Enter. Disposing out of order (outer before inner) leaves the inner's PREVIOUS owner permanently on the thread, and no API can reset it (probe P07: after `outer.Dispose(); inner.Dispose();` a later Subscribe is honoured under owner A). Unreachable in production: the only caller is CoreHost's `using`. I first saw it leak across my own probes on the NUnit thread. | n/a in production | Optional hardening: in Dispose, restore only when `_startOwner == ownerOfThisScope`, else log. |
| N2 | note | CoreHost.cs:523-527 | Spec-prescribed order: the old core's sinks stay registered during its own `Stop`. An event that `Stop` raises synchronously (e.g. it commits a transaction) is delivered to the core that is stopping. Same UI thread, so no other window exists between StopCore and RevokeOwner. | A Phase-3 sink assumes "no events after Stop begins" and touches torn-down state; the exception is caught and the sink revoked, so no rail impact. | 1.6b carry-forward C3 (Core disposes its registration FIRST in Stop). |
| N3 | note | AppEventRelay.cs:314 | The relay's own "SECURITY: an app-event sink changed ..." line goes straight to ShimLog. It is not counted in `RailSnapshot.SecurityLineCount`, which counts only RailSnapshot's own lines (T11 asserts delta 2 = RailSnapshot's lines). The log therefore holds more "SECURITY:" lines than the counter. Spec-prescribed text. | Anyone reconciling the counter against `rvtharness logs` sees one extra SECURITY line per relay tamper. | Optional: reword to "app-event sink revoked after a rail change (see the SECURITY line above)" or route it through a counted helper. |
| N4 | note | AppEventRelay.cs:305 -> ShimLog.cs:190 | The sink's exception object reaches the TEXT log as raw `Environment.NewLine + ex`, so a sink exception message containing CR/LF can forge text-log lines. The CLEF line is JSON-escaped (`BuildClefLine`). This is identical to how CoreHost already logs a core's Start/Stop exceptions and how impl exceptions are logged. The WP-1.4e sanitiser carry-forward covers impl text quoted into RESPONSES; the relay quotes nothing into a response. Not a new channel; sink code is Core code inside the trust boundary. | n/a | None for 1.6a. If text-log forging is ever in scope, sanitise in `BuildTextLine` for all callers. |
| N5 | note | AppEventRelay.cs:265-269 | Mutant A4 (delete the null-sink guard) is near-equivalent: a revoked sink in an in-flight snapshot throws an NRE that is caught, logged as "sink threw" and "revoked" again. Its only observable effect is a spurious log line. | n/a | None. |
| N6 | note (residual) | AppEventRelay.cs (whole) | On net48 a hot-loaded impl can find the Shim assembly via `AppDomain.GetAssemblies()` and, with NonPublic reflection, call `AppEventRelayState.Relay.EnterStart(anyOwner)` + `Subscribe` to plant a bracketed sink under an owner that is never revoked. This adds no capability: the same impl can subscribe to `UIControlledApplication.Idling` / `DocumentChanged` directly through the public Revit API, UNbracketed. It belongs to the existing RailSnapshot "RESIDUAL RISK" class. | n/a | Record under residuals; no change. |
| N7 | note | AppEventRelay.cs:271-310 (D2) | With D2 the idle hot path costs one Capture + RestoreIfChanged per registered sink per idle tick, even for sinks that do not want idle (five interlocked/volatile reads, no allocation). Negligible at MaxSinks = 8; it is the price of closing the unbracketed-getter hole. | n/a | None. |
| N8 | note | CoreHost.cs:493 (pre-existing) | A core that tampers inside a SUCCESSFUL Start is reverted by the `core:start` bracket, but it is still swapped in with its sinks registered. This is pre-existing policy (the core is trusted) and is unchanged by this WP. | n/a | None. |
| N9 | note | spec section 7.5 | The suite delta is +17 (2343 -> 2360 total), not the +16 the spec states: the extra test is D1's T17. | n/a | None. |

## 3. Deviation rulings

| id | ruling | reason |
|---|---|---|
| D1 (Deliver zeroes the thread start-owner for the sink callback, restores it in finally) | **ACCEPT** | It closes a real hole the spec missed. During a new core's Start on the UI thread, a synchronously raised event would otherwise let an OLD core's sink subscribe under the NEW owner and survive its own core's revocation, pinning the old ALC. Killed by A1 (T17 + my P16). Nested raises restore correctly (P16). |
| D2 (WantsIdle getter inside the bracket) | **ACCEPT** | The spec's unbracketed getter would have been sink code outside a rail bracket, contradicting WP-1.4c F4 and the "every UI-thread work item bracketed" rail. P11 shows a getter that opens the gate and returns false is reverted and revoked. A throwing getter is caught by the same catch and revoked (T10). |
| D3 (GetTimestamp; check before increment; enum + constant labels) | **ACCEPT** | Same counts as the spec's post-increment form, no increment past the cap, allocation-free labels (no sink text in the RailSnapshot label). |
| D4 (RevokeOwner in one pass under the lock) | **ACCEPT, with F1** | Behaviour is equivalent and atomic (one array publish), but it created a path the Dispose tests do not cover (mutant A2 survives). |
| D5 (one log line at MaxSinks) | **ACCEPT** | The spec itself requires "inert + log" at rule 3; D5 is conformance, not a deviation. |

## 4. Reproduced verification (run by me in the snapshot)

```
src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj [Debug R24]: Build succeeded. |     0 Warning(s) |     0 Error(s)
src\RvtDevHarness.Core\RvtDevHarness.Core.csproj [Debug R24]: Build succeeded. |     0 Warning(s) |     0 Error(s)
src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj [Debug R25]: Build succeeded. |     0 Warning(s) |     0 Error(s)
src\RvtDevHarness.Core\RvtDevHarness.Core.csproj [Debug R25]: Build succeeded. |     0 Warning(s) |     0 Error(s)
(all four with --no-incremental -p:SkipAddinDeploy=true)
Tests.Revit: Build succeeded. |     0 Warning(s) |     0 Error(s)
Mcp: Build succeeded. |     0 Warning(s) |     0 Error(s)
Cli: Build succeeded. |     0 Warning(s) |     0 Error(s)
scripts\run-unit-tests.ps1:
  Skipped Resolve_LinkedTokenFile_IsRefused [8 ms]
Passed!  - Failed:     0, Passed:  2359, Skipped:     1, Total:  2360, Duration: 1 m 5 s - RvtDevHarness.Tests.Unit.dll (net8.0)
```

Flakiness (AppEventRelayTests + my 16 probes, 33 tests, own copy):
- Debug x10, after a forced `--no-incremental` rebuild: 10/10 `Passed!  - Failed:     0, Passed:    33`.
- Release x5 with TieredPGO=1: 5/5 passed. Release with `DOTNET_TieredCompilation=0`: passed.

The GC test T6 is robust. The sink is created and dropped inside a `[MethodImpl(NoInlining)]` helper, so neither Debug lifetime extension nor tiered or optimized JIT keeps it rooted in the test frame. T13 (Sleep 5 ms vs a 1 ms budget) can only err towards "over budget", so it cannot flake. The fixture is not `[Parallelizable]` (no attribute in the assembly). Rails are reset in SetUp/TearDown, and the thread-static start scope is balanced by `using` in every test.

(Process note: one interim 10x Debug run showed `Reentrancy_IsBoundedAtMaxDepth` failing. The cause was a STALE mutant binary: `Copy-Item` preserved the pristine file's old timestamp, so MSBuild skipped the rebuild. A forced rebuild fixed it. The implementer's `wp16a-mutants.ps1` restores with the same `Copy-Item` pattern, so the scratch build it leaves behind can hold the last mutant.)

## 5. Rail probes (auditor-written tests, `AuditProbeTests.cs` in my scratch copy; all 16 pass on the pristine relay)

| probe | attack | result |
|---|---|---|
| P01 | new Thread started inside a start scope subscribes | inert, Count 0 |
| P02 | `Task.Run` inside a start scope subscribes | inert, Count 0 |
| P03 | Dispose (twice) of a registration after its owner was revoked; another owner present | no throw; other owner intact and delivered |
| P04 | sink A revokes owner B during the same delivery | B gets 0 calls in that pass; Count 1 |
| P05 | sink disposes its own registration inside its callback | no throw, no log, Count 0 |
| P06 | RevokeOwner then GC | sink collected while the registration is alive |
| P07 | out-of-order scope dispose (own thread) | stale owner left on the thread (N1); unreachable via CoreHost |
| P08 | 5 old + 4 new sinks across a swap | new core gets 3 of 4 (F2) |
| P09 | sink issues a replay permit during Idle | permit destroyed, SECURITY logged, revoked |
| P10 | sink consumes a human-armed permit | detected, revoked, NOT reissued (fail-safe) |
| P11 | WantsIdle getter opens the gate, returns false | gate restored closed, revoked, OnIdle not called |
| P12 | throwing log delegate + throwing sink + out-of-scope subscribe | nothing reaches the raiser; sink revoked |
| P13 | relay tamper nested in an outer bracket | inner reverts; outer `RestoreIfChanged` = False (ack), TamperCount delta 1 -> CommandInvoker still sees tamperObserved (WP-1.4c design) |
| P14 | human opens the gate BETWEEN deliveries | not undone; sink kept |
| P15 | 2000 subscribe/dispose/revoke cycles on one thread while another thread raises continuously | no exception, Count 0 at end |
| P16 | old core's Idle sink re-raises and subscribes during a new core's Start | inert; the new core's own subscribe after the delivery is honoured under the new owner |

Reasoned probes (no harness possible):
- **Can a bracket restore undo a HUMAN change?** Gate/guard/permit are changed by humans only on the UI thread (ribbon, the options bar via `PreviewDecisionEvent`). Reload, AutoLoad and Shutdown all run on the UI thread (ShimApp.cs:206, :466, :718 work item). The relay window spans only the sink call, so a human change can fall inside it only if the sink pumps messages (a modal or `Dispatcher.PushFrame`). That residual is shared with every existing bracket; `RailTamper.Message` already names it. There is no cross-thread restore race, because no other thread runs a restoring bracket concurrently.
- **Protocol path to the relay:** `SubscribeAppEvents` exists only on the `IHarnessKernel` handed to the core; no op routes to it. EnterStart / RevokeOwner / Raise* are internal to the shim and are called only from CoreHost (and, in 1.6b, the Revit source).
- **Shim zero-dependency:** the shim csproj is byte-identical to HEAD; no PackageReference, no InternalsVisibleTo, no dialog in the diff; the relay uses only BCL types the shim already uses.
- **net48 vs net8:** `[ThreadStatic]` long/int, volatile array reference, and Interlocked on int/long behave the same on both. `Registration.Owner` is immutable. net48 never unloads, so revocation there only stops delivery (expected).
- **Pinning:** after revoke or dispose, a Registration holds only the relay. An in-flight delivery holds a local `sink` until that callback returns (a collectible ALC unload is cooperative, so this only delays the unload). `[ThreadStatic]` holds only longs/ints. The copy-on-write snapshot holds Registrations, not sinks.

## 6. Carry-forward map (binding items on this WP)

| source | item | status |
|---|---|---|
| WP-1.1 line 142 | idempotent Dispose; no sink reachable after Dispose | MET (T5, T6; revoke path P06 only, see F1) |
| WP-1.4c F4 | no code outside a rail bracket | MET, and tightened by D2 |
| WP-1.4e "WP-1.6 uses the bracket" | relay-side teardown through `DisposeBracketed`; relayed impl text through `SanitizeQuoted` | N/A for 1.6a: the relay neither unloads anything nor quotes text into a response. The core unload is still `DisposeQuietly` inside StopCore's sequence (pre-existing, unchanged). Re-check in 1.6b. |
| WP-1.5b "WP-1.6" | the nested RestoreIfChanged must not hide a move from PySandbox | MET: PySandbox decides on the raw epoch; the relay only writes the ack pair (P13) |
| WP-1.5b "WP-1.6" | sinks see harness-own DocumentChanged/Closing | -> 1.6b / Phase 3 (no sink logic yet) |
| WP-1.7 | no `RunScope.Enter` in the relay | MET (grep 0) |
| WP-1.5c F3 / "WP-1.6a/1.6b" | no relay path to InvokePython/Dispatch | MET for the relay (grep 0). The Core sink in 1.6b holds the kernel: binding there |

## 7. Mutants

Implementer's 16 (M1-M16) were not re-run; their scratch script is not trusted (see the process note). Mine, each on a freshly written file (new timestamp, real rebuild), against `AppEventRelayTests` (17 tests) and then my probes:

| id | mutation | relay suite | my probes |
|---|---|---|---|
| A1 | Deliver finally sets owner 0 instead of restoring the prior owner | KILLED (T17) | killed (P16) |
| A2 | RevokeOwner drops the registration but keeps its sink (no ClearSink) | **SURVIVED** | killed (P04, P06) -> F1 |
| A4 | DeliverOne null-sink guard removed | **SURVIVED** | survived (near-equivalent, N5) |
| A5 | tamper logged but sink not revoked | KILLED (T11, T12) | killed (P09-P11) |
| A6 | depth counter never decremented | KILLED (9 tests) | killed |
| A7 | OnIdle receives the event budget | KILLED (T3) | survived |
| A8 | idle overrun measured against the event budget | **SURVIVED** | survived -> F3 |
| A10 | EnterStart captures 0 instead of the previous owner | KILLED (T8) | survived |
| A11 | MaxSinks counted per owner instead of globally | **SURVIVED** | killed (P08) -> F2 (design question, not a defect) |
| A12 | "too deep" logged every time | KILLED (T14) | survived |

Survivors relevant to the spec: A2 (F1) and A8 (F3). Red-on-stub (spec section 6) was not re-run; the kill table above shows that every spec-named behaviour except the revoke-path sink drop and the idle budget is pinned.

CoreHost/KernelServices wiring has NO unit coverage (Revit-bound, spec-acknowledged). It is pinned only by the section-7.7 greps (reproduced above) and by H1.

## 8. H1 live-check rows (human, after WP-1.6b lands; Revit 2024 and 2025)

| # | action | expect |
|---|---|---|
| H1-a | Start Revit with a last-core record (autoload) | `rvtharness logs`: no "SubscribeAppEvents ignored" line; 1.6b's "AppEventRevitSource attached: opened=True closing=True changed=True idling=True" |
| H1-b | `rvtharness reload-core` twice | each OK with `alcLeaks: 0` (R25); no "SubscribeAppEvents ignored" and no "kernel already holds 8" line (old sink revoked after each swap) |
| H1-c | leave Revit idle for 1 minute; open, edit, close a document | no "app-event sink threw", no "app-event sink took", no SECURITY line; the gate stays closed (`status`) |
| H1-d | open the gate, perform an edit, close the gate | gate state follows the human's clicks exactly (no revert by the relay); no SECURITY line |
| H1-e | close Revit | clean exit; no log error after "core stopped and unloaded at shutdown" |
| H1-f (optional, needs a throwing test core) | reload a core whose Start subscribes and then throws | previous core keeps serving; "the new core threw from Start" logged; no deliveries reach the rejected core |

## 9. Binding carry-forwards for WP-1.6b

- **C1** The Core registers exactly ONE sink in `Start`. A core with more than 4 starves its successor on reload (F2).
- **C2** No sink callback (`OnIdle`, `OnDocument*`) may call `IHarnessKernel.InvokePython` or `Dispatch`: from the UI thread it freezes Revit for the full timeout (WP-1.5c F3). Land the F3 UI-thread refusal before any non-no-op sink exists.
- **C3** `HarnessCore.Stop` disposes its registration FIRST, before any teardown that could raise a Revit event. CoreHost revokes only after Stop returns (N2).
- **C4** Detach the Revit source BEFORE `_coreHost?.Shutdown()` (already in the 1.6b spec). AutoLoad (ShimApp.cs:206) runs before Attach, so the autoloaded core's Start sees no event. Keep that order.
- **C5** The handlers must never call `EnterStart`, never touch `Cancel()`/`SetRaiseWithoutDelay`, and never forward the `UIApplication` sender (already in the 1.6b spec).
- **C6** Sinks will receive the harness's own DocumentChanged/Closing (PySandbox rollback, dry-run commit, Accept replay) and must filter on the operation (WP-1.5b).
- **C7** Before 1.6b, consider adding the F1 and F3 tests, so the revoke path and the idle budget are pinned before a live source feeds the relay.
- **C8** Re-check the WP-1.4e item: any relay-side teardown of hot-loaded code goes through `DisposeBracketed`; any sink-supplied text that reaches a response goes through `RailTamper.SanitizeQuoted`.

## 10. Spec quality notes (for the PM)

- 5.1 step 3 put the `WantsIdle` getter OUTSIDE the bracket, which contradicts the WP-1.4c F4 carry-forward the spec itself binds. The engineer's D2 is the correct reading.
- The spec missed the "old core's sink subscribes during a new core's Start" path (D1). The threat-model row "stale abandoned work item -> no start scope" did not consider sink code running ON the start thread.
- `MaxSinks` semantics across a swap (global vs per owner) were unstated (F2).
- T6 covered `Dispose` only; the spec's own `RevokeOwner` = "dispose every registration" invites an implementation that diverges from Dispose without a test (F1). T13 covered only the event budget (F3).
- Section 7.5 said N0+16, but D1 legitimately adds a 17th test. Section 7.7's "1 hit in SubscribeAppEvents + the class itself" for `NoOpRegistration.Instance;` is ambiguous: the class declaration does not match that pattern, and the real count is 1.
- The KernelServices line anchors (:543-547, :565-572) were stale, as WP-1.5c had already flagged. The text anchors worked.