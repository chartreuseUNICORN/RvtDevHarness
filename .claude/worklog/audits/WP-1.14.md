VERDICT: PASS (0 blocker, 0 major, 1 minor, 6 note)

# Audit WP-1.14 - Dispatch refuses the Revit UI thread; Protocol doc comment for InvokePython [sec]

Auditor: independent, fresh context, 2026-11-16. I fixed nothing. Every claim below comes from a command I ran or a file:line I read.

## Scope and provenance
- In-tree audit on `feat/kernel-hardening-1.5`, HEAD `0a674c8`, uncommitted. Siblings WP-1.11a (`PySandbox*`) and WP-1.13 (`PythonHostRegistry*`) share the tree; their diffs are excluded below.
- WP diff (`git diff HEAD`): `RequestDispatcher.cs` +12/-2 (refusal block at :79-83, two summary sentences at :22-24 and :53-55), `PythonBridge.cs` +29 (one hunk `@@ -349,0 +350,29`: `DispatchUiThreadRefusal` const + `RefuseDispatchOnUiThread`), `HarnessContract.cs` +4/-2, `///` lines only. New untracked `tests\RvtDevHarness.Tests.Unit\RequestDispatcherUiThreadTests.cs` (9 tests).
- Zero-line diff on the boundary files: every `*.csproj`, `KernelServices.cs`, `ShimApp.cs`, `HarnessEventHandler.cs`, `Messages.cs`. `ContractVersion = 3` is unchanged at `Messages.cs:17`. `PlanInvoke`, `MarkLive`, `MarkStopped` and the public surface of `PythonBridge` are untouched (the hunk is purely additive and both new members are `internal`).

## Findings
| id | severity | file:line | what is wrong | concrete failure scenario | minimal fix (described diff) |
|---|---|---|---|---|---|
| F1 | minor | ShimApp.cs:388 vs :477 (and the comment at :473-474); PythonBridge.cs:135 | The refusal keys on `PythonBridge.UiThreadId`, which `MarkStopped` sets to 0. `OnShutdown` calls `MarkStopped` first, then later calls `_coreHost?.Shutdown()` on the UI thread. That runs `core.Stop()` (CoreHost.cs:594). So during teardown the refusal is off, which is the exact window the comment at :473-474 invites ("a core that dispatches from Stop still has a live path out"). Pre-existing behaviour, fails open, no rail bypass. It lies outside this WP's file set (ShimApp is a boundary file). | A Phase 3 core (or an app-event sink that fires during teardown) calls `kernel.Dispatch(..., timeoutMs: 600000, ...)` from `Stop()`. `UiThreadId` is 0, so there is no refusal. `TryClaim` succeeds, `Raise` returns Accepted, and `Task.Wait` blocks the UI thread, which is the thread the ExternalEvent needs. Revit hangs on close for up to 10 min. The comment at :473-474 is also wrong for UI-thread callers. | Give `RequestDispatcher` its own UI-thread id, captured in its constructor (constructed at ShimApp.cs:149 on the startup thread) and never cleared. Or add a separate kernel `UiThreadId` that `MarkStopped` does not reset. Then fix the :473-474 comment to say a dispatch from `Stop()` is refused with `busy`. Route this to WP-1.15 (owns CoreHost/AppEventRelay) or to a Phase 3 binding item. Do not reorder `MarkStopped`, because the bridge-first rationale at :386-387 stands. |
| N1 | note | PythonBridge.cs:366 | Deviation (a), `uiThreadId == 0 ||`. The spec's own test needs it: spec 6 asserts `RefuseDispatchOnUiThread(0, "r")` is null when not live, and 0 == 0 would refuse. Spec 5.1.2 ("0 never matches") holds only for real managed ids. My mutant M4 (guard removed) turns `Refuse_NotLive_ReturnsNull_ForAnyThread` red. In production `Environment.CurrentManagedThreadId >= 1`, so the guard never changes an outcome. | No window: `MarkLive`/`MarkStopped` and every UI-thread reader run on the same thread, so a UI-thread caller always sees its own write. Transport threads never equal the UI id, whatever value they read. | none |
| N2 | note | PythonBridge.cs:373 | Deviation (b), `Id = requestId ?? string.Empty`. The other `Dispatch` branches set `Id = requestId` verbatim, so a null id becomes `""` here but stays null there. Only `RouteCoreReload` (ShimApp.cs:726, `request.Id`) can pass null, and it always runs on a transport thread, so it never reaches this branch. | Cosmetic only. | none (or drop the `??` for symmetry) |
| N3 | note | RequestDispatcher.cs:79-83; Cli PipeClient.cs:372 | `busy` maps to exit 5 (BusyOrTimeout). That matches `PlanInvoke`'s UI-thread refusal (PythonBridge.cs:327) and the occupied-slot refusal. The CLI can never receive this response, because every CLI request arrives on a pipe or HTTP worker thread. `busy` implies "retry". For an in-process UI-thread caller, a retry loop is itself a freeze, but the constant message names the cause. | A Phase 3 sink that retries on `busy` in a loop on the UI thread would spin. | Phase 3 sink guidance: never retry `Dispatch` on the UI thread. No code change here. |
| N4 | note | RequestDispatcherUiThreadTests.cs:214-215 | Deviation (c). `ContractVersion` lives at `Messages.cs:17`, not in `HarnessContract.cs`, so the pin reads Messages.cs. Correct. | - | none |
| N5 | note | process | My first M3 run reported 9/9 green. A sibling's `testhost` held `bin\...\RvtDevHarness.Tests.Unit.dll` (MSB3027/MSB3021), `dotnet test` built nothing, and it ran the stale binary. A retry-build loop showed M3 red. This is the same stale-binary trap the engineer hit. | A mutant reported "survived" when it was killed (or the reverse). | Mutant scripts must check the build exit code before trusting the test result. |
| N6 | note | PythonBridge.cs:125, ShimApp.cs:171 | Still UNVERIFIED, carried from 1.9b F2: is the `OnStartup` thread the thread that runs `Idling`/`ExternalEvent.Execute`? Revit runs all of these on its single main thread, but nobody has observed it here. If the ids differ, the result fails open to today's freeze, never to a rail bypass. | - | H1 rows b1/b2/b4 below |

## Spec conformance
- 5.1: const text exact; signature `internal static ErrorResponse? RefuseDispatchOnUiThread(int currentThreadId, string? requestId)` exact; `UiThreadId` read once into a local; constant message, nothing echoed but the id; no logging, no new field, no `Autodesk.Revit` (grep 0). Deviations (a) and (b) are N1/N2.
- 5.2: the block is verbatim, placed after the null-work guard (:74-77) and before the degraded check (:85), `new WorkItem(` (:97), `TryClaim(` (:98), `.Raise()` (:111), `.Wait(` (:134) and `onQueued?.Invoke()` (:129). Nothing is claimed, so nothing can leak or wait. The first argument is `Environment.CurrentManagedThreadId`; `PythonBridge.UiThreadId` appears 0 times in the file. Both summary sentences are present. No other code changed.
- 5.3: the four `///` lines are verbatim and the member line is unchanged. The doc's claim is correct: `InvokePython` returns `PyError` (an ErrorResponse, KernelServices.cs:680) or `UnwrapPython`'s `CoreResultResponse` (:712).
- Section 6: all 9 tests are present and assert the named behaviour. `Refuse_OnTheTestThread_*` keeps the UI thread alive while the other callers run, so a dead thread's reused id cannot fake a pass.

## Dispatch callers traced (who can reach the refusal)
| caller | thread | outcome |
|---|---|---|
| KernelServices.cs:98 `kernel.Dispatch` (Core RunHandler.cs:63, PreviewHandler.cs:83/:96) from `RouteRequest` | HttpServer `ThreadPool.QueueUserWorkItem` (HttpServer.cs:184) or the PipeServer thread (PipeServer.cs:130) | never refused (no `await`/SyncContext capture anywhere in the shim, so a continuation cannot hop onto the UI thread) |
| KernelServices.cs:632 `InvokePython` | transport thread; on the UI thread `PlanInvoke` refuses first (PythonBridge.cs:325) | unchanged |
| ShimApp.cs:725 `RouteCoreReload` via `RouteRequest` :655 | transport thread | never refused |
| any work item / core `Start` / Reload's old-core `Stop` while live | UI thread | refused `busy` at once (before: occupied-slot `busy`, or a free-slot freeze) |
| `OnShutdown` -> `CoreHost.Shutdown` -> `core.Stop()` | UI thread, after `MarkStopped` | NOT refused -> F1 |
| degraded startup (no ExternalEvent) | `MarkLive` is skipped (ShimApp.cs:165-168), so the id is 0 | not refused, but it falls to `denied` with no wait, so it is harmless |

A UI-thread `Dispatch` was never legitimate: with a free slot, Raise -> Accepted -> `Wait` on the UI thread always ran to the full clamped timeout. No working caller is broken.

## Rail probes
| probe | result |
|---|---|
| Can the refusal open anything? | No. It returns an ErrorResponse before any claim. It is not a permission input. The gate, the guard, `CommandInvoker`, `QuerySandbox`, `RailSnapshot` and the permit are untouched (diff 0 lines). |
| Op string or request id as input | The op label is not passed to the helper; the request id is copied only into `Id`; the message is a constant. Forging an id changes nothing. |
| A second dispatch or raise path | None added. `RequestDispatcher` is still the only `Raise` site for the work-item event. |
| Spoof the UI-thread id from hot-loaded code | `MarkLive` is `internal`, and the shim stays unresolvable from hot-loaded code. The worst a re-marked id could do is refuse (fail closed) or not refuse (today's behaviour). `MarkLive` runs at most once per process (ShimApp.cs:169). |
| Shim dependencies or dialogs | No csproj diff and no PackageReference. `TaskDialog|MessageBox|InternalsVisibleTo` in shim `*.cs` matches only the pre-existing comment at RibbonState.cs:10-11, with no new hit. |
| Protocol additive rule | `HarnessContract.cs` diff is `///` only. `ContractVersion = 3` count 1 (Messages.cs:17). `ExitCodes` and `ErrorCodes` are untouched. |
| Transports / loopback | Untouched. |

## Mutants (in place, file text captured -> mutated -> restored -> MD5 compared -> mtime touched)
| id | mutation | result |
|---|---|---|
| M2 | refusal block moved after `TryClaim` (before `ExternalEventRequest raise;`) in RequestDispatcher.cs | RED: `RequestDispatcher_Refusal_PrecedesTheClaimTheRaiseAndTheWait` (Failed 1 / 9) |
| M3 | helper condition `uiThreadId == 0 || currentThreadId != uiThreadId` -> `uiThreadId == 0` (refuse every thread while live) | RED: `Refuse_OnTheTestThread_WhenAnotherThreadIsTheUiThread_ReturnsNull` (Failed 1 / 31 incl. PlanInvoke). The first attempt ran a stale binary, see N5. |
| M4 | drop the `uiThreadId == 0 ||` guard (the literal spec text) | RED: `Refuse_NotLive_ReturnsNull_ForAnyThread` (Failed 1 / 9) |

Restore: `restored P=True D=True` after M2/M4, `restored=True` after M3. Final rebuild and rerun: `Passed! - Failed: 0, Passed: 9, Skipped: 0, Total: 9`.

## Reproduced verification (verbatim tails)
- Shim R24: `0 Warning(s)` `0 Error(s)`; Shim R25: `0 Warning(s)` `0 Error(s)`
- Core R24 / R25: `0 Warning(s)` `0 Error(s)` each
- Cli Debug, Mcp Debug: `0 Warning(s)` `0 Error(s)` each
- Tests.Revit Debug R24: `0 Warning(s)` `0 Error(s)`
- `scripts\run-unit-tests.ps1`: `Passed!  - Failed:     0, Passed:  2521, Skipped:     1, Total:  2522` (matches the engineer)
- Filter `RequestDispatcherUiThreadTests|PythonBridgeTests`: `Failed: 0, Passed: 57, Total: 57`; `RequestDispatcherUiThreadTests` alone: `Passed: 9, Total: 9`
- Greps: RequestDispatcher.cs call=1, `PythonBridge\.UiThreadId`=0; PythonBridge.cs `RefuseDispatchOnUiThread`=1, `DispatchUiThreadRefusal`=2, `Autodesk\.Revit`=0.

## H1 live checks (human; Revit 2024 net48 AND Revit 2025 net8; after a shim reinstall with Revit closed)
| row | action | expected |
|---|---|---|
| b1 | A hot-loaded impl (gate open) whose `Execute` calls into a core path that runs `kernel.Dispatch` on the UI thread (or a test core with a `core.*` op whose work item re-dispatches) | Instant `busy` with `Dispatch must not be called on the Revit UI thread`. No freeze, and the next request succeeds (the slot was not leaked). |
| b2 | A test core subscribing `Idling` (or `DocumentChanged`) that calls `kernel.Dispatch` once | Instant `busy`, same message, Revit stays responsive. This also confirms that the `OnStartup` thread id equals the event thread (closes N6). |
| b4 | `rvtharness run`/`query` over pipe AND over HTTP while live | Not refused (normal result), proving transport threads pass. |
| b5 (F1 probe, optional) | A test core whose `Stop()` calls `kernel.Dispatch` with a short timeoutMs, then close Revit | Today: Revit's close stalls for that timeout. This documents F1 and needs no fix in this WP. |

## Spec quality notes (for the PM)
- 5.1.2 says "UiThreadId is 0 => never matches", but section 6 tests `RefuseDispatchOnUiThread(0, "r")`, which would match 0 == 0. The spec contradicts itself, and the engineer's guard (a) is the correct resolution. In future specs, write the rule as "never refuse when not live".
- 6 told the pin to look for `ContractVersion` in `HarnessContract.cs`. It lives in `Messages.cs:17` (deviation c).
- The threat model in section 8 lists the entry points but leaves out shutdown: `MarkStopped` runs before `CoreHost.Shutdown`, so the refusal does not cover a core `Stop()` (F1). The ShimApp.cs:473-474 comment encourages exactly that pattern.
- Verification 7.1 should require mutant/red runs to check the build exit code, because sibling `testhost` locks give stale-binary false greens (N5).
