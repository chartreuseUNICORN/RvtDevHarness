# WP-1.6a - app-event relay model, owner-scoped registrations, CoreHost lifecycle (no Revit events yet) [sec]

Split of plan Phase 1 item 8 (`AppEventRelay.cs`); 1.6b adds the Revit event source and the Core sink. Reason for the split: the full item touches 9 files (cap 6). 1.6a ends with a relay that holds sinks, brackets and isolates delivery and revokes a core's sinks on every swap/stop path; nothing feeds it until 1.6b, so there is no behaviour change in a live session. Source of truth: HEAD bbc43db + WP-1.4e (RailSnapshot internal), WP-1.7, WP-1.5 landed first. All anchors are quoted TEXT; line numbers are orientation only. Protocol is frozen (Version 2 / ContractVersion 3): `IHarnessAppEventSink` and `IHarnessKernel.SubscribeAppEvents` already exist (`HarnessContract.cs:186-202,275`); no Protocol change is needed or allowed.

## 1. Objective
A hot-loaded Core can register an `IHarnessAppEventSink` with the kernel only while its `Start` runs, every delivery to it is rail-bracketed, exception-isolated, budget-timed and revocable, and the kernel revokes all of a core's sinks whenever that core is swapped out, fails to start, or is shut down, so no delegate into an unloaded AssemblyLoadContext can remain.

## 2. Plan items covered
Phase 1 item 8 sentences 2-4 ("Each forward runs inside `RailSnapshot.Capture()` / `RestoreIfChanged` with a try/catch, and logs any tick that runs over budget." / "`CoreHost.Stop` and `Reload` dispose the registration, so the old core's ALC is never pinned." / "Wired through `KernelServices`, `CoreHost` and `CoreHostLogic`."). Deviation: `CoreHostLogic` is NOT edited; the pure logic lives in the new Revit-free `AppEventRelay.cs` (link-compiled), which is what `CoreHostLogic` would otherwise hold. Carry-forwards bound: WP-1.4c audit F4 (code outside a rail bracket) and WP-1.1 audit line 142 (real `SubscribeAppEvents` must have idempotent Dispose and not keep the sink reachable).

## 3. Analog
`src\RvtDevHarness.Shim\PendingChangeStore.cs` + `PendingChangeState` (Revit-free kernel state class with a static holder, link-compiled at `Tests.Unit.csproj:176`) for shape; `RailSnapshot.cs` for the bracket; `PreviewStaleness.cs:130-142` for the "handler body fully guarded, never throws" convention.

## 4. Files (5)
| Path | New/modify | What changes |
|---|---|---|
| `src\RvtDevHarness.Shim\AppEventRelay.cs` | new | `AppEventRelay` (registrations, owner scope, bracketed delivery) + `AppEventRelayState` static holder. Revit-free |
| `src\RvtDevHarness.Shim\KernelServices.cs` | modify | `SubscribeAppEvents` calls the relay instead of the no-op stub |
| `src\RvtDevHarness.Shim\CoreHost.cs` | modify | owner id per core: scope around `Start`, revoke on failed start, swap and shutdown |
| `tests\RvtDevHarness.Tests.Unit\RvtDevHarness.Tests.Unit.csproj` | modify | one `Compile Include ... AppEventRelay.cs` link after the `RailSnapshot.cs` item (:126-128) |
| `tests\RvtDevHarness.Tests.Unit\AppEventRelayTests.cs` | new | 16 tests (section 6) |
Construction sites (grep `new AppEventRelay(`): exactly two, `AppEventRelayState` (src) and the tests. The constructor has NO default that resolves to a real location: the log sink is a required `Action<string, Exception?>`; tests pass a capturing list, so no test touches `ShimLog`/`%LOCALAPPDATA%`. `new CoreHost(` / `new KernelServices(` sites (ShimApp.cs:152,154) are unchanged (no signature change). The Tests.Revit csproj does not link CoreHost/KernelServices, so it needs no edit; it must still build.

## 5. Prescribed changes

### 5.1 `AppEventRelay.cs` (new, namespace `RvtDevHarness.Shim`, `using RvtDevHarness.Protocol; System.Diagnostics; System.Threading;`)
```
internal sealed class AppEventRelay
{
    internal const int MaxSinks = 8, MaxOverrunLogsPerSink = 20, MaxDepth = 3;
    internal AppEventRelay(Action<string, Exception?> log, int eventBudgetMs, int idleBudgetMs);   // log required; null -> ArgumentNullException
    internal long NewOwner();                         // Interlocked.Increment; first value 1, never 0
    internal IDisposable EnterStart(long owner);      // sets [ThreadStatic] startOwner=owner, Dispose restores the PREVIOUS value (nests; idempotent)
    internal IDisposable Subscribe(IHarnessAppEventSink? sink);   // never throws
    internal int RevokeOwner(long owner);             // owner 0 -> 0 and no-op; returns how many revoked; never throws
    internal int Count { get; }
    internal void RaiseDocumentOpened(object? document);
    internal void RaiseDocumentClosing(object? document);
    internal void RaiseDocumentChanged(object? document, object? eventArgs);
    internal void RaiseIdle();
}
internal static class AppEventRelayState { internal static AppEventRelay Relay { get; } = new AppEventRelay(LogToShim, 50, 25); }
```
`LogToShim(string m, Exception? ex)` = `try { ShimLog.Error(m, ex); } catch { }` (`ShimLog.Error(string, Exception? = null)`, `ShimLog.cs:85`). Budgets: 50 ms per non-idle event, 25 ms per idle tick (Revit's own guidance, RS-05b:267, is to keep Idling handlers short and split work across ticks).

`Subscribe` rules (state under one `lock`; the delivery list is a copy-on-write `Registration[]` held in a `volatile` field so `Raise*` never takes the lock):
1. `sink == null` -> return the shared inert registration (empty `Dispose`), no log.
2. No start scope on this thread (`startOwner == 0`) -> inert + `log("SubscribeAppEvents ignored: a sink may be registered only while the core's Start runs.", null)`. This is what makes a stale or abandoned old core unable to re-attach after its swap.
3. `Count >= MaxSinks` -> inert + log.
4. Otherwise create `Registration(relay, sink, owner = startOwner)`, publish a new array, return it.
`Registration : IDisposable`: fields `sink` (volatile), `owner`, `overrunLogs`. `Dispose()` is idempotent: under the relay lock it removes itself from the array, then sets `sink = null`. It holds the relay (kernel type) but, once disposed, NO reference to the sink or anything in the core's context (audit WP-1.1 line 142).
`RevokeOwner(owner)`: dispose every registration whose owner matches.

Delivery (one private `Deliver(AppEventKind kind, object? a, object? b)`; an `enum AppEventKind { Opened, Closing, Changed, Idle }` instead of delegates, because Idle runs on every Revit idle tick and must not allocate):
1. `var snap = _regs; if (snap.Length == 0) return;`. Depth guard: `[ThreadStatic] _depth`; if `_depth >= MaxDepth` drop the event and log once per relay ("app-event delivery nested too deep; dropped"); else `_depth++` in `try/finally`.
2. For each registration `r` in `snap`: `var sink = r.Sink; if (sink == null) continue;`
3. Idle only: `bool wants; try { wants = sink.WantsIdle; } catch (Exception ex) { revoke r, log, continue; } if (!wants) continue;` (no bracket, no stopwatch for a sink that does not want idle; this is the hot path).
4. `var rails = RailSnapshot.Capture(); var sw = Stopwatch.StartNew(); var failed = false;`
5. `try { switch (kind) { Opened: sink.OnDocumentOpened(a!); Closing: sink.OnDocumentClosing(a!); Changed: sink.OnDocumentChanged(a!, b!); Idle: sink.OnIdle(idleBudgetMs); } } catch (Exception ex) { failed = true; log("app-event sink threw from <kind>; its registration is revoked.", ex); } finally { sw.Stop(); changed = RailSnapshot.RestoreIfChanged(rails, "app-event:" + kind); }` (declare `changed` before the `try`).
6. `if (changed) { log("SECURITY: an app-event sink changed the gate/guard/permit during <kind>; reverted and its registration is revoked.", null); r.Dispose(); } else if (failed) { r.Dispose(); } else if (sw.ElapsedMilliseconds > budget && r.overrunLogs++ < MaxOverrunLogsPerSink) { log("app-event sink took <ms>ms in <kind> (budget <budget>ms).", null); }`. A slow sink is logged, NOT revoked (plan: "logs any tick that runs over budget"); the cap stops a per-idle-tick log flood. Open question 1 asks whether to also revoke after N overruns.
7. `Raise*(null ...)` for the document arguments: `RaiseDocumentOpened/Closing(null)` and `RaiseDocumentChanged(null, _)`/`(_, null)` return without delivering (the Protocol sink contract has non-null objects).
`RestoreIfChanged` already logs SECURITY, counts into `TamperCount` and reverts; the relay adds no rail logic of its own. Nested inside a `CommandInvoker`/`HarnessEventHandler` bracket (a run's commit raises `DocumentChanged` on the UI thread) the existing ack logic dedupes (WP-1.4c 5.1); a tampering sink therefore also turns that run's response into the `rail-tamper:` error, fail-safe and intended.

### 5.2 `KernelServices.cs`
Replace the stub at "`/// Contract v3 stub: no event source is wired yet ...`" through `public IDisposable SubscribeAppEvents(IHarnessAppEventSink sink) => NoOpRegistration.Instance;` (:543-547) by:
```
/// Registers sink with the kernel's AppEventRelay. Honoured only while a core's Start runs (CoreHost opens the scope); otherwise an inert registration. Never throws.
public IDisposable SubscribeAppEvents(IHarnessAppEventSink sink)
{
    try { return AppEventRelayState.Relay.Subscribe(sink); }
    catch (Exception ex) { SafeError("KernelServices.SubscribeAppEvents failed.", ex); return NoOpRegistration.Instance; }
}
```
`NoOpRegistration` (:565-572) and `SafeError` stay. Nothing else in the file changes (WP-1.5 owns `InvokePython`).

### 5.3 `CoreHost.cs` (all edits anchored by quoted text)
1. After the field `private LoadedImpl? _currentImpl;` (:48) add `private long _currentOwner; // relay owner of _current, 0 = none; guarded by _gate`.
2. Replace `var startRails = RailSnapshot.Capture();` / `try { newCore.Start(_kernel); }` (:472-476) by: `var owner = AppEventRelayState.Relay.NewOwner(); var startRails = RailSnapshot.Capture(); try { using (AppEventRelayState.Relay.EnterStart(owner)) { newCore.Start(_kernel); } }`. In the existing `catch (Exception ex)` (:477) add as FIRST statement `AppEventRelayState.Relay.RevokeOwner(owner);` (a core that registered and then threw from Start leaves nothing behind; `RestoreIfChanged(startRails, "core:start")` stays).
3. Swap block (`lock (_gate) { oldCore = _current; ... _contractVersion = newContractVersion; }`, :495-505): declare `long oldOwner;` before the `lock`; inside it add `oldOwner = _currentOwner; _currentOwner = owner;`. Immediately after `var stopMs = StopCore(oldCore, "swap");` (:508) add `AppEventRelayState.Relay.RevokeOwner(oldOwner);` so the old core's sinks are gone BEFORE `DisposeQuietly(oldImpl, "previous core")` unloads its context, even when its `Stop` forgot to dispose them.
4. `Shutdown()` (:294-328): in the first `lock (_gate)` block add `owner = _currentOwner; _currentOwner = 0;` (declare `long owner = 0;` beside `IHarnessCore? core;`); right after `StopCore(core, "shutdown");` (:315) add `AppEventRelayState.Relay.RevokeOwner(owner);`.
5. Rejected-core paths before `Start` (type-not-found, uninstantiable, contract mismatch) never obtain an owner and are untouched.
Reload semantics (answer to "what happens to handlers on a swap"): the NEW core registers during its own `Start` (owner N+1), the swap publishes `_currentOwner`, the OLD core's `Stop` runs, then owner N is revoked wholesale. Events raised in between reach both sinks once; none reaches a sink after its core's context can unload. A failed reload leaves the previous core and its registrations untouched (the new owner was revoked).

## 6. Tests (`AppEventRelayTests.cs`; fixture SetUp/TearDown copy `RailSnapshotTests.RestoreDefaults` (:27-37); the relay under test is `new AppEventRelay(captureList.Add-adapter, 50, 25)` per test; start scopes are `using` blocks; counters asserted as deltas)
Red order (hard gate): create `AppEventRelay` as a stub (`Subscribe` returns the inert object, `Raise*` empty, `RevokeOwner` returns 0, `EnterStart` returns an inert disposable), run, record the failing names, then implement. Must be red on the stub: T3, T5-T13, T15.
- T1 `Subscribe_OutsideStartScope_IsInertAndLogs`: `Count==0`, one log line mentioning "Start".
- T2 `Subscribe_NullSink_IsInert`.
- T3 `Subscribe_InsideStartScope_DeliversAllFourEvents`: argument identity (`ReferenceEquals`) for opened/closing/changed; `OnIdle` receives 25 only when `WantsIdle==true`, and is not called when false.
- T4 `NullDocument_IsNotForwarded`.
- T5 `Dispose_IsIdempotent_AndStopsDelivery`: second `Dispose` no throw, `Count` 0, no further calls.
- T6 `Dispose_DoesNotKeepSinkReachable`: `[MethodImpl(NoInlining)]` helper registers a sink, returns the (disposed) registration plus a `WeakReference` to the sink; after `GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();` the target is dead while the registration is alive.
- T7 `RevokeOwner_RemovesOnlyThatOwner`: owners A and B, revoke A -> only B's sink still receives; return value 1; `RevokeOwner(0)` returns 0.
- T8 `StartScope_NestsAndRestores_EvenAfterThrow`: inner scope owner is used inside, outer owner restored after (also after an exception thrown inside the scope).
- T9 `SinkThrows_IsIsolated_RevokedAndLogged`: second sink still gets the event; first is gone (`Count==1`); log has the exception.
- T10 `WantsIdleThrows_RevokesSink`.
- T11 `SinkOpensGate_RestoredAndRevoked`: sink calls `TransactionGate.Open()`; afterwards `TransactionGate.IsOpen` false, `RailSnapshot.TamperCount` delta 1, `SecurityLineCount` delta 2, `Count==0`, a log line starting "SECURITY:".
- T12 `SinkLiftsGuard_RestoredAndRevoked`: `SaveSyncGuardState.Set(false)` inside the sink; guard re-armed after.
- T13 `SlowSink_IsLoggedUpToCap_NotRevoked`: relay with `eventBudgetMs: 1`, sink `Thread.Sleep(5)`; 25 raises -> exactly `MaxOverrunLogsPerSink` (20) overrun lines, `Count==1`.
- T14 `Reentrancy_IsBoundedAtMaxDepth`: sink re-raises the same event from inside `OnDocumentChanged`; delivered exactly `MaxDepth` (3) times, no stack overflow, one "too deep" log line.
- T15 `MaxSinks_Exceeded_IsInert`: 9th subscribe returns inert, `Count==8`.
- T16 `NewOwner_IsMonotonicAndNonZero`.
`KernelServices`/`CoreHost` wiring is Revit-bound and not unit-testable; it is pinned by the greps in section 7 and by H1 (1.6b). Say so in the report; do not claim unit coverage of it.

## 7. Verification (repo root `C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness`; retry once on MSB3027/MSB3021)
1. Baseline before edits: `pwsh -File C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\run-unit-tests.ps1` -> `Failed: 0`; record N0.
2. Red run per section 6, then green.
3. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj -c "Debug R24" -p:SkipAddinDeploy=true` and `-c "Debug R25" -p:SkipAddinDeploy=true` -> 0 Warning(s), 0 Error(s).
4. Same pattern for `...\src\RvtDevHarness.Core\RvtDevHarness.Core.csproj` (`-c "Debug R24"`, `-c "Debug R25"`), `...\src\RvtDevHarness.Mcp\RvtDevHarness.Mcp.csproj -c Debug`, `...\src\RvtDevHarness.Cli\RvtDevHarness.Cli.csproj` -> clean.
5. `pwsh -File ...\scripts\run-unit-tests.ps1` -> `Failed: 0`, `Passed: N0 + 16`.
6. `dotnet build ...\tests\RvtDevHarness.Tests.Revit\RvtDevHarness.Tests.Revit.csproj -c "Debug R24"` -> clean.
7. Structural (`Select-String`): `KernelServices.cs` pattern `NoOpRegistration.Instance;` still present only inside the catch (1 hit in `SubscribeAppEvents` + the class itself); `CoreHost.cs` pattern `AppEventRelayState\.Relay\.RevokeOwner\(` -> 3 hits, `EnterStart\(` -> 1, `NewOwner\(` -> 1; `AppEventRelay.cs` pattern `using Autodesk|Revit` (excluding comments) -> 0; `src\RvtDevHarness.Shim\*.cs` pattern `new AppEventRelay\(` -> exactly 1 (in `AppEventRelayState`); `git diff --name-only` limited to the Files table = 5 paths; none of `InternalsVisibleTo|TaskDialog|MessageBox|PackageReference` in the diff.

## 8. Boundaries
Do NOT change: files outside section 4; Protocol (frozen), `ErrorCodes`, `ExitCodes`; Core (1.6b); `ShimApp.cs` (1.6b); `RailSnapshot`/`TransactionGate`/`SaveSyncGuard` code; the shim csproj (no PackageReference, no InternalsVisibleTo); no dialog. Shim stays zero-dependency: only BCL (`Stopwatch`, `Interlocked`, `[ThreadStatic]`, `GC`) which the shim already uses (`CoreHost.cs` Stopwatch, `TransactionGate` Interlocked).
CLAUDE.md rails in scope, verbatim: "the kernel brackets every core `Start`/`Stop` and every UI-thread work item with `RailSnapshot`"; "no protocol path opens the gate or lifts the guard; impls the core invokes still go through `CommandInvoker`"; "the `RvtDevHarness.Shim` assembly stays unresolvable from hot-loaded code"; "No dialogs (`TaskDialog`/`MessageBox`) anywhere in shim code"; "It must stay **zero-dependency**". The relay gives a sink no capability: no `UIApplication`, no kernel reference, no way to cancel an event (the relay never touches `Cancel()`), nothing to open the gate, lift the guard or issue a permit.
Threat model (entry point -> rule): core `Start` registers (honoured, owner-tagged, 5.1.4); a core registers later from a request/transport thread or a stale abandoned work item (no start scope -> inert, 5.1.2); a core registers a flood (MaxSinks, 5.1.3); a sink throws from any of the four callbacks or from `WantsIdle` (isolated + revoked, 5.1.5-6); a sink flips gate/guard/permit inside a callback (restored, SECURITY, revoked, T11/T12); a sink is slow (logged, capped, T13); a sink re-enters by committing in its handler (depth bound, T14); a new core fails `Start` after registering (revoked, 5.3.2); swap with an old core that never disposes its registration (revoked wholesale, 5.3.3); shutdown (5.3.4); the registration object itself outliving the core (holds no sink after Dispose, T6); AutoLoad at startup and `reload-core` take the same `LoadCoreUnderReloadFlag` path, so both are covered. Path/case/launcher variants do not apply (no path or op-string input; the decision is lifecycle-based).
Residuals: (1) a core can hold the `Registration` and never dispose it until swap; harmless, revoked at swap. (2) Sink code is Core code inside the trust boundary; the bracket reverts rail changes but cannot undo model edits a sink makes during `OnIdle`/`OnDocumentOpened` (Revit permits them, RS-05:134,136). (3) Delivery includes the harness's own `DocumentChanged` events (dry-run commit, rollback with `UndoOperation.TransactionGroupRolledBack`, Accept replay); sinks must filter on `Operation` themselves (`PreviewStaleness` uses `PreviewSandbox.HarnessOwnsChanges`, which is Revit-bound and not used here). (4) A tampering sink during a `run` turns that run's response into the tamper error (WP-1.4c TamperCount), fail-safe.
Concurrent siblings: none by design (solo, after 1.5). If a diff appears outside section 4 it is a sibling's. Shared tree: no `git stash`/`reset`/`checkout --`/`clean`.

## 9. Done
1. `git diff --stat` over the 5 Files-table paths is the whole change (plus the one new test file and the new source file untracked).
2. Section 7 builds clean (Shim R24/R25, Core R24/R25, Mcp, Cli, Tests.Revit R24); unit suite green at N0 + 16 with the red names recorded.
3. 7.7 greps give the stated counts; `AppEventRelay.cs` references no `Autodesk.*` type.
4. `Subscribe` outside a start scope registers nothing (T1) and `RevokeOwner` is called on failed start, swap and shutdown (grep).
5. The report states residuals 1-4 and that the CoreHost/KernelServices wiring has no unit coverage.

## 10. Research gaps
none for 1.6a (no Revit API is called). Open questions for the orchestrator: (1) revoke a sink after N consecutive over-budget ticks, or log only as the plan says (spec: log only)? (2) Core-side `HarnessCore.Start` subscription is in 1.6b; until it lands the relay is empty in a live session by design.
