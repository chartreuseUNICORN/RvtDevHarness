# WP-1.6b - Revit event source for the app-event relay, Core sink subscription, startup/shutdown wiring [sec]

PREREQUISITE: WP-1.6a committed (it creates `AppEventRelay`/`AppEventRelayState` and the `CoreHost` owner lifecycle), which itself follows WP-1.4e, WP-1.7, WP-1.5. Source of truth: HEAD bbc43db + those WPs. Anchors are quoted TEXT; line numbers are orientation only. Protocol is frozen (Version 2 / ContractVersion 3); no Protocol change here.

## 1. Objective
At startup the kernel subscribes once to `DocumentOpened`, `DocumentClosing`, `DocumentChanged` and `Idling` and forwards each into the 1.6a relay, and the Core subscribes its sink during `Start` and disposes the registration in `Stop`, with every Revit-facing handler fully guarded and never able to cancel an event.

## 2. Plan items covered
Phase 1 item 8 sentence 1 ("The kernel subscribes once at startup to `Idling`, `DocumentOpened`, `DocumentClosing` and `DocumentChanged`, and forwards each event to the Core sink.") and the Core half of "Wired through ... `CoreHost`" (the Core must hold and dispose its registration; `CoreHost` already revokes it as a backstop, 1.6a). Strategy table row 1.6 lists `HarnessCore.cs (sink forward)`: delivered here. The Core sink stays the existing no-op (`HarnessCore.cs:111-130`): no consumer exists until Phase 3, so no feature logic is added.

## 3. Analog
`src\RvtDevHarness.Shim\PreviewStaleness.cs`: session-long `ControlledApplication` event subscription attached from `OnStartup` (`Attach` :48-84), detached from `OnShutdown` (`Detach` :87-110), `Gate` lock, idempotent, every handler body in try/catch with a `SafeLog`. The new file copies that shape; it adds the `UIControlledApplication.Idling` event, which `PreviewStaleness` does not need.

## 4. Files (5)
| Path | New/modify | What changes |
|---|---|---|
| `src\RvtDevHarness.Shim\AppEventRevitSource.cs` | new | `AppEventRevitSource.Attach(UIControlledApplication)` / `Detach()`; four guarded handlers that call `AppEventRelayState.Relay.Raise*` |
| `src\RvtDevHarness.Shim\ShimApp.cs` | modify | one Attach block in `OnStartup`, one Detach block in `OnShutdown` |
| `src\RvtDevHarness.Core\HarnessCore.cs` | modify | `Start` subscribes `AppEventSink`; `Stop` disposes the registration; doc comments |
| `tests\RvtDevHarness.Tests.Unit\TestFakes.cs` | modify | `FakeHarnessKernel.SubscribeAppEvents` returns a counting registration and can be told to throw |
| `tests\RvtDevHarness.Tests.Unit\MessagesTests.cs` | modify | 4 `HarnessCore` lifecycle tests next to `HarnessCore_AppEventSink_IsNoOp` (:862) |
No csproj change: `AppEventRevitSource.cs` is Revit-bound and is NOT link-compiled (like `PreviewStaleness.cs`); `HarnessCore.cs` is already compiled by both Core TFMs. Construction sites: no constructor or factory is added (static class; `new FakeHarnessKernel(` sites keep compiling because the new member has no required parameter). CLAUDE.md additions are in section 8; the orchestrator applies them after audit, they are not engineer files.

## 5. Prescribed changes

### 5.1 `AppEventRevitSource.cs` (new; `using System; Autodesk.Revit.ApplicationServices; Autodesk.Revit.DB.Events; Autodesk.Revit.UI; Autodesk.Revit.UI.Events;` namespace `RvtDevHarness.Shim`; `internal static class`)
Header comment: "Wired up in ShimApp.OnStartup (Attach, after PreviewStaleness) and OnShutdown (Detach, before the core is stopped)." Members:
```
private static readonly object Gate = new object();
private static ControlledApplication? _controlled; private static UIControlledApplication? _ui;
private static bool _opened, _closing, _changed, _idling;          // which subscriptions actually attached
internal static bool IsAttached { get { lock (Gate) { return _controlled != null || _ui != null; } } }
internal static void Attach(UIControlledApplication application);   // idempotent, never throws
internal static void Detach();                                       // idempotent, never throws
```
`Attach` (mirror `PreviewStaleness.Attach` :48-84): null application -> `ShimLog.Error("AppEventRevitSource.Attach called with a null UIControlledApplication; app events NOT relayed.")`, return; inside `lock (Gate)`: already attached -> log Info, return; `var controlled = application.ControlledApplication;` (`PreviewStaleness.cs:66`; RS-05b:86); null -> log, return. Then FOUR independent subscriptions, each in its own `try { ... _flag = true; } catch (Exception ex) { ShimLog.Error("... NOT relayed", ex); }` so one failure does not cost the others:
1. `controlled.DocumentOpened += OnDocumentOpened;` (`EventHandler<DocumentOpenedEventArgs>`, RS-05b:198)
2. `controlled.DocumentClosing += OnDocumentClosing;` (`EventHandler<DocumentClosingEventArgs>`, RS-05b:200)
3. `controlled.DocumentChanged += OnDocumentChanged;` (`EventHandler<DocumentChangedEventArgs>`, RS-05b:203)
4. `application.Idling += OnIdling;` (`UIControlledApplication.Idling`, `EventHandler<IdlingEventArgs>`, RS-05b:79; remark RS-05:122)
then store `_controlled = controlled; _ui = application;` and log Info `"AppEventRevitSource attached: opened=<b> closing=<b> changed=<b> idling=<b>."`.
`Detach`: under `lock (Gate)`, for each flag that is true, `-=` the same handler in its own try/catch (`PreviewStaleness.Detach` :87-110 shape), clear flags and both references, log Info. Never throws.

Handlers (all `private static void`, parameter `(object? sender, <Args> e)`; the WHOLE body of each is `try { ... } catch (Exception ex) { SafeLog("AppEventRevitSource: the <Event> handler failed.", ex); }`, nothing escapes into Revit; `SafeLog` is `PreviewStaleness.SafeLog` :190-207 copied):
- `OnDocumentOpened`: `AppEventRelayState.Relay.RaiseDocumentOpened(e.Document);` (`Document` on `RevitAPIPostDocEventArgs`, RS-05b:221). Forwarded even when the open failed (RS-05:113: the event "is raised even when document opening failed"); the relay drops a null document. `Status` is NOT read (type/values unverified, section 10).
- `OnDocumentClosing`: `AppEventRelayState.Relay.RaiseDocumentClosing(e.Document);` (`Document` on `RevitAPIPreDocEventArgs`, RS-05b:229). Never touch `e.Cancel()`/`Cancellable` (no cancellation on behalf of hot-loaded code; the sink receives only the document object). During this event the document may not be modified (RS-05:118,135); sinks are told by the Protocol doc.
- `OnDocumentChanged`: `AppEventRelayState.Relay.RaiseDocumentChanged(e.GetDocument(), e);` (`GetDocument()`, RS-05b:239). The args object is passed through; the Protocol contract forbids retaining it.
- `OnIdling`: `AppEventRelayState.Relay.RaiseIdle();` Do NOT call `e.SetRaiseWithoutDelay()` and do NOT touch `Cancel` (the relay must not change Revit's idle cadence; Revit's own remark asks handlers to stay short, RS-05b:267). The sender (a `UIApplication`) is deliberately not forwarded: a sink gets no Revit application object.

### 5.2 `ShimApp.cs`
1. `OnStartup`: immediately AFTER the block whose catch message is `"Failed to attach the preview staleness subscription; a pending preview will NOT be marked stale by outside edits."` (:291-300) and BEFORE `TryBuildRibbon(application);` (:302) add
```
try { AppEventRevitSource.Attach(application); }
catch (Exception ex) { ShimLog.Error("Failed to attach the app-event relay source; the harness core will receive NO Revit application events.", ex); }
```
Order rationale: the core was autoloaded earlier (`_coreHost.AutoLoad(...)`, :175) and its sink is already registered in the relay; events cannot fire before `OnStartup` returns, so attaching late loses nothing, and a failure here leaves transports, gate and guard unaffected.
2. `OnShutdown`: immediately AFTER the block whose catch message is `"Failed to detach the preview staleness subscription."` (:363-370) add the symmetric `try { AppEventRevitSource.Detach(); } catch (Exception ex) { ShimLog.Error("Failed to detach the app-event relay source.", ex); }`. It therefore runs before `_coreHost?.Shutdown()` (:431), so no event reaches a core that is being stopped.

### 5.3 `HarnessCore.cs`
1. Add field beside `_kernel` (:31): `private IDisposable? _appEvents;` (written on the UI thread in `Start`/`Stop`; use `Interlocked.Exchange` in `Stop` so a second `Stop` disposes nothing).
2. `Start` (:46-59): after `_router = new CoreRouter(kernel, _status);` (:55) add
```
try { _appEvents = kernel.SubscribeAppEvents(AppEventSink); }
catch (Exception ex) { _appEvents = null; SafeLog(kernel, "ERROR", "app-event subscription failed: " + ex.Message); }
```
(`Start` must still succeed if the subscription fails; the kernel contract says `SubscribeAppEvents` never throws, this is defence in depth. `Start` runs inside the kernel's start scope on the UI thread, which is what makes the registration honoured, 1.6a 5.1.2.)
3. `Stop` (:66-73): before `_router = null;` (:69) add `var events = Interlocked.Exchange(ref _appEvents, null); try { events?.Dispose(); } catch (Exception) { }` and add `using System.Threading;`. Rewrite the doc comment (:61-65): remove "There is nothing subscribed to unsubscribe from yet - a later core that subscribes ..." and say "Disposes the app-event registration (the kernel also revokes it after this returns, so a core that forgets cannot pin its load context), drops the router and the kernel reference. Returns immediately."
4. Update the `AppEventSink` summary (:33-34): "the sink subscribed in Start; a no-op until a Phase 3 feature supplies a real one." Do not change the sink's behaviour: `WantsIdle` stays false.

### 5.4 Tests support
`TestFakes.cs` (`FakeHarnessKernel`, :290-299, :320-325): add `public List<CountingRegistration> Registrations { get; } = new List<CountingRegistration>();` and `public Exception? SubscribeThrows { get; set; }`; `SubscribeAppEvents` becomes: `if (SubscribeThrows != null) throw SubscribeThrows; Subscribed.Add(sink); var r = new CountingRegistration(); Registrations.Add(r); return r;`. Replace the private `NoOpDisposable` (:320-325) by `public sealed class CountingRegistration : IDisposable { public int DisposeCalls { get; private set; } public void Dispose() { DisposeCalls++; } }` (nested, same class). No other user of `NoOpDisposable` exists (grep: one).

## 6. Tests (`MessagesTests.cs`, same fixture as `HarnessCore_AppEventSink_IsNoOp`; a fresh `FakeHarnessKernel` per test)
Red order: add the `TestFakes` members first, add the 4 tests, run them BEFORE editing `HarnessCore.cs`; names marked RED must fail (Subscribed is empty at HEAD), then edit and go green.
- `HarnessCore_Start_SubscribesItsOwnSinkOnce` [RED]: after `Start(kernel)`, `kernel.Subscribed` has exactly one element and it is `ReferenceEquals` to `core.AppEventSink`.
- `HarnessCore_Stop_DisposesTheRegistration` [RED]: `Registrations[0].DisposeCalls == 1` after `Stop()`; a second `Stop()` leaves it at 1.
- `HarnessCore_Start_SubscribeThrows_StillStarts` [RED at HEAD? no - passes at HEAD; regression guard]: `SubscribeThrows` set; `Start` does not throw and `HandleRequest` still routes (not the `NoCore` error).
- `HarnessCore_Restart_SubscribesAgain` [RED]: Start, Stop, Start on one core instance -> two registrations, the second not disposed.
`AppEventRevitSource` (Revit-bound) has no unit test and is pinned by greps plus H1; say so in the report; do not claim coverage. Net new: 4 tests.

## 7. Verification (repo root `C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness`; retry once on MSB3027/MSB3021)
1. Baseline before edits: `pwsh -File C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\run-unit-tests.ps1` -> `Failed: 0`; record N0.
2. Red then green per section 6.
3. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj -c "Debug R24" -p:SkipAddinDeploy=true` and `-c "Debug R25" -p:SkipAddinDeploy=true` -> 0 Warning(s), 0 Error(s) (proves the event/args types and `Idling` compile on net48 and net8).
4. `...\src\RvtDevHarness.Core\RvtDevHarness.Core.csproj -c "Debug R24"` and `-c "Debug R25"`; `...\src\RvtDevHarness.Mcp\RvtDevHarness.Mcp.csproj -c Debug`; `...\src\RvtDevHarness.Cli\RvtDevHarness.Cli.csproj` -> clean.
5. `pwsh -File ...\scripts\run-unit-tests.ps1` -> `Failed: 0`, `Passed: N0 + 4`.
6. `dotnet build ...\tests\RvtDevHarness.Tests.Revit\RvtDevHarness.Tests.Revit.csproj -c "Debug R24"` -> clean.
7. Structural (`Select-String`): `AppEventRevitSource.cs` pattern `\.Cancel\(|SetRaiseWithoutDelay|TaskDialog|MessageBox` -> 0 hits; pattern `\+= On` -> 4, `-= On` -> 4; every handler body inside `try`: pattern `private static void On(DocumentOpened|DocumentClosing|DocumentChanged|Idling)` -> 4 and `catch \(Exception ex\)` count >= 8 (4 handlers + 4 subscribe/unsubscribe pairs); `ShimApp.cs` pattern `AppEventRevitSource\.(Attach|Detach)\(` -> 2; `HarnessCore.cs` pattern `SubscribeAppEvents\(AppEventSink\)` -> 1 and `Interlocked.Exchange\(ref _appEvents` -> 1; `git diff --name-only` limited to the Files table = 5 paths; no `InternalsVisibleTo|PackageReference` in the diff.

## 8. Boundaries
Do NOT change: files outside section 4; Protocol; `AppEventRelay.cs`/`CoreHost.cs`/`KernelServices.cs` (1.6a); `PreviewStaleness.cs` (keep its own subscriptions; the two are independent and both stay); gate/guard/rail code; shim csproj. Shim stays zero-dependency. No dialog. No cancellation of any Revit event, no `SetRaiseWithoutDelay`, no `UIApplication` or `Document` handed beyond the `object` the sink contract specifies.
CLAUDE.md rails in scope, verbatim: "No dialogs (`TaskDialog`/`MessageBox`) anywhere in shim code"; "the kernel brackets every core `Start`/`Stop` and every UI-thread work item with `RailSnapshot`"; "By design, core code runs **unbracketed** on transport threads" (the sink callbacks are NOT transport-thread code: they run on the UI thread, which is why the relay brackets each delivery, 1.6a); "no protocol path opens the gate or lifts the guard"; "It must stay **zero-dependency**".
Threat model (entry point -> rule): a Core sink callback throws or hangs inside a Revit event (isolated, budget-logged, revoked, 1.6a; handlers here also catch, 5.1); a sink tampers with gate/guard/permit (bracket, 1.6a); a sink tries to cancel `DocumentClosing` (it never receives the args object for Closing, only the document; the source never calls `Cancel`); a sink retains event args (Protocol contract; residual, Core code is trusted); a stale delegate into an unloaded ALC (Revit's events hold only kernel-assembly delegates; sinks live only in the relay and are revoked, 1.6a); `Idling` flood (relay checks `WantsIdle` before any bracket; Core sink says false); event raised before `Attach` or after `Detach` (not delivered, by design); `PreviewStaleness` and the Save/Sync guard events unaffected (separate delegates on the same `ControlledApplication`; Revit multicast). Path/case/launcher variants do not apply: no op string or path is consulted.
Residuals: (1) the relay forwards the harness's own `DocumentChanged` events (dry run, rollback, Accept replay); sinks filter on `Operation`. (2) `DocumentOpened` is forwarded even for a failed open. (3) A sink may modify documents inside `OnIdle`/`OnDocumentOpened` (Revit permits it, RS-05:134,136); the bracket reverts rail changes only, and a gate-closed sink edit would be a model change outside the type-based gate decision: Phase 3 consumers must not do so (open question 2). (4) Handlers assume the UI thread, as `PreviewStaleness` and `SaveSyncGuard` already do (section 10).
CLAUDE.md text for the orchestrator to apply after audit (not an engineer file): (a) in the Layout `Shim` bullet, after the sentence ending "`docs\change-preview-design.md` §6/§11.", insert: "The application-event relay is kernel for the same reasons: `AppEventRelay` (Revit-free: sink registry, per-delivery `RailSnapshot` bracket, exception isolation, over-budget logging; link-compiled into the unit tests) and `AppEventRevitSource` (the one session-long `DocumentOpened`/`DocumentClosing`/`DocumentChanged`/`Idling` subscription). A Core sink registers only during its `Start`, and `CoreHost` revokes a core's sinks on swap, failed start and shutdown, so no delegate into an unloaded load context survives." (b) in the Delegation list, add `AppEventRelay` and `AppEventRevitSource` after `PreviewStaleness`.
Concurrent siblings: none by design (solo). An unexpected diff outside section 4 is a sibling's. Shared tree: no `git stash`/`reset`/`checkout --`/`clean`.

## 9. Done
1. `git diff --stat` over the 5 Files-table paths (plus the new `AppEventRevitSource.cs`) is the whole change.
2. Section 7 builds clean (Shim R24/R25, Core R24/R25, Mcp, Cli, Tests.Revit R24); unit suite green at N0 + 4 with red names recorded.
3. 7.7 greps give the stated counts; no `Cancel(`/`SetRaiseWithoutDelay` in the new file.
4. Startup order is: `PreviewStaleness.Attach` -> `AppEventRevitSource.Attach` -> `TryBuildRibbon`; shutdown: `PreviewStaleness.Detach` -> `AppEventRevitSource.Detach` -> ... -> `_coreHost?.Shutdown()` (auditor reads `ShimApp.cs`).
5. The report lists residuals 1-4, the missing unit coverage of `AppEventRevitSource`, and the H1 checks.
H1 live checks (human, after the single restart; extend the design-doc live-verification log): (a) `shim.log` after startup contains `AppEventRevitSource attached: opened=True closing=True changed=True idling=True.` on Revit 2024 AND 2025 (any False is a defect to report, not to work around). (b) Open, then close a document: no error lines from the relay; Revit behaves normally; close the application with a document open (non-cancellable `DocumentClosing`): no exception in the log. (c) `rvtharness reload-core` twice: the log shows the new core's Start, no "SubscribeAppEvents ignored" line, and `coreAlcLeaks` stays 0 on net8 (2025). (d) Nothing is delivered to a sink yet (no-op sink): behaviour of preview staleness, the save/sync guard and all existing verbs is unchanged. (e) Optional: a throwaway test core whose sink opens the gate in `OnDocumentChanged` -> gate re-closed, SECURITY lines, sink revoked, log line; whoever runs it needs a built throwaway core, so mark it not-run if skipped.

## 10. Research gaps (none BLOCKING)
- UNVERIFIED (non-blocking): `UIControlledApplication.Idling += handler` called from the add-in's `OnStartup`. The fact sheets confirm the event exists with `EventHandler<IdlingEventArgs>` (RS-05b:79) but RS-05:140 found no remark on subscribe context. Mitigation: its own try/catch, the attach summary logs `idling=<bool>`, H1 (a). If it throws, the relay still works for the three document events.
- UNVERIFIED (non-blocking): thread affinity of the four events. The Protocol sink doc and `PreviewStaleness`/`SaveSyncGuard` assume the UI thread; no fact sheet states it. The relay's rail statics are `Interlocked`-safe but a bracket on a non-UI thread could race a ribbon click (the CLAUDE.md "unbracketed on transport threads" reasoning). A researcher can confirm with a one-line `Environment.CurrentManagedThreadId` log in a spike; not needed to ship.
- UNVERIFIED (non-blocking): `DocumentOpenedEventArgs.Status` (`RevitAPIEventStatus`) values and whether `Document` can be null on a failed open (RS-05:193 item 7; RS-05b:222 gives the type only). Mitigation: `Status` not read; null document dropped by the relay.
- UNVERIFIED (non-blocking): whether `DocumentChanged` fires for a `TransactionGroup` rollback or once per inner transaction of an assimilated group (RS-05 Unverified 1-2, spikes S4/S5). Affects only which events a future sink sees.
- UNVERIFIED (non-blocking): `Idling` cadence when no document is open or under a modal dialog. Affects only how often a future `WantsIdle` sink is ticked.
Open questions for the orchestrator: (1) see 1.6a (revoke after N overruns?). (2) Should a future sink be barred from model edits while the gate is closed? The relay cannot enforce it; a Phase 3 sink running a Python/C# callback must go through `CommandInvoker`/`PySandbox`, not edit directly. (3) Landing order: 1.4e -> 1.7 -> 1.5 -> 1.6a -> 1.6b (1.6a/1.6b share no file; 1.6a edits `KernelServices.cs`, which WP-1.5 also edits, so it must come after 1.5; 1.6b edits `ShimApp.cs`, also touched by WP-1.2b, committed already).
