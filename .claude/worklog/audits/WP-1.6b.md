VERDICT: PASS (0 blocker, 0 major, 2 minor, 6 note)

# Audit WP-1.6b - Revit event source for the app-event relay, Core sink subscription, startup/shutdown wiring [sec]

Auditor: independent, fresh context, 2026-11-10. I fixed nothing. Every claim below comes from a command I ran or a file:line I read.

## Scope and provenance
- I built and tested only in the snapshot `$env:TEMP\wp16b-audit-tree`. For red runs, mutants and probes I used a second scratch copy, `$env:TEMP\wp16b-mut`.
- Snapshot fidelity: `git hash-object --path` of each staged file in the snapshot equals its index blob. That covers the 5 WP files, the 5 WP-1.6a files, and the 4 sibling CLI files, which equal HEAD in the snapshot, so the sibling edits were removed.
- `git diff --cached --name-only` over `src/RvtDevHarness.Protocol`, `RvtDevHarness.Shim.csproj` and `RvtDevHarness.Core.csproj` gives 0 paths.
- Diff: `git diff --cached --stat` lists 10 files.
  - WP-1.6b: `AppEventRevitSource.cs` (+280, new), `ShimApp.cs` (+11), `HarnessCore.cs` (26), `TestFakes.cs` (21), `MessagesTests.cs` (+60). That is exactly the spec's Files table.
  - WP-1.6a (`AppEventRelay.cs`, `CoreHost.cs`, `KernelServices.cs`, unit csproj, `AppEventRelayTests.cs`) is under its own audit and is not judged here.
- No engineer report was given to me. I checked against the spec and the code only.

## Findings
| id | severity | file:line | what is wrong | concrete failure scenario | minimal fix (described diff) |
|---|---|---|---|---|---|
| F1 | minor (binding carry-forward, partial) | HarnessCore.cs:38-44 (doc only); KernelServices `InvokePython` (not in this WP) | WP-1.5c F3/carry-forward asked to "prefer to land the F3 UI-thread refusal before any sink exists". A sink now exists and is subscribed for the whole session. The only guard against a sink calling `InvokePython`/`Dispatch` is the new doc comment. | Today the sink is a no-op, so nothing happens. A Phase 3 edit that adds `kernel.InvokePython(...)` to `OnIdle` or `OnDocumentChanged` makes Revit freeze on the UI thread for the full clamped timeout (up to 600 s) on the first idle tick. No rail is bypassed. | Before any Phase 3 sink has a body: in a [sec] WP, record the UI thread's managed id in `ShimApp.OnStartup`. Have `InvokePython` and `Dispatch` refuse (`busy`) when they are called on that thread outside a work item. Add a unit test. |
| F2 | minor | spec 7.7; AppEventRevitSource.cs:208-259 | The source has no unit coverage. The spec's grep pins are too loose to catch two mutants. (a) Removing ONE handler's try/catch leaves `catch \(Exception ex\)` at 13, which still passes the spec's `>= 8`. (b) Forwarding the `Idling` sender (a `UIApplication`) or the Closing args to the relay has no grep at all. | A later edit drops the try in `OnDocumentClosing`. The relay itself never throws, so nothing escapes today. But a future change to `RaiseDocumentClosing` that throws would then propagate into Revit's close pipeline, and the spec greps stay green. | Tighten the pin to an exact count (`catch \(Exception ex\)` == 14). Add a per-handler pattern (`private static void On\w+\([^)]*\)\s*\{\s*try`, multiline, == 4). Add `RaiseIdle\(\)` == 1 and `Raise\w+\([^)]*sender` == 0. For coverage, an `IAppEventSurface` seam (add/remove four delegates) would make Attach/Detach idempotence unit-testable. The analog `PreviewStaleness` has none either, so this is optional. |
| N1 | note | AppEventRelay.cs:263-299 (1.6a) vs spec 8 threat model | The spec says the relay "checks `WantsIdle` before any bracket". It does not: the getter runs inside `RailSnapshot.Capture`/`RestoreIfChanged`, as 1.6a's own doc states. So every idle tick pays for one bracket. | Measured cost (net8 Release, my scratch test, 2,000,000 `RaiseIdle` calls with one registered no-op sink): **138.2 ns/tick**, 40 bytes allocated in total (noise), 0 logs, 0 tamper. With no sink: 3.1 ns/tick. That is negligible next to Revit's own event marshalling. | None for the code. Correct the spec/threat-model wording (see Spec quality notes). |
| N2 | note | AppEventRevitSource.cs:147-197 | `Detach` clears `_controlled`/`_ui` and every flag even when an individual `-=` threw. A delegate that is still live in Revit is then no longer recorded. | Detach runs only at OnShutdown, the relay is emptied right after (`CoreHost.Shutdown` revokes), and the session ends, so there is no practical effect. A future mid-session Detach/Attach cycle would double-subscribe. | If Detach is ever used mid-session, keep each flag set when its `-=` throws. |
| N3 | note | AppEventRevitSource.cs:118-124 | `Attach` records itself as attached even when 0 of 4 subscriptions succeeded, so a later Attach is ignored (no retry). This matches the spec and `PreviewStaleness`, and the summary line shows which events are False. | Covered by H1 (a). | None. |
| N4 | note | HarnessCore.cs:68 | A second `Start` without a `Stop` on the same instance overwrites `_appEvents`, and the first registration leaks until `CoreHost` revokes the owner. `CoreHost` activates a new instance per load, so this does not happen in production. | n/a | None. |
| N5 | note (Phase 3) | spec residual 3 | Residual 3 extended: `DocumentOpened` fires INSIDE a work item when a C# eval or a Python script opens a document under `QuerySandbox`/`PySandbox`. A sink that edits that new document does so outside the sandbox's group, which belongs to the other document, and outside the type-based gate decision. Today the sink is a no-op. | A Phase 3 sink "initialises" every opened document with a transaction while the gate is closed. The edit survives the sandbox rollback. | Phase 3 rule: sinks never start transactions. Route edits through `CommandInvoker`/`PySandbox`. Answer spec open question 2 with "barred". |
| N6 | note | probe P2 below | When a sink tampers while it is nested inside an impl's bracket, the inner relay bracket reverts the change, logs SECURITY and revokes the sink. The outer impl bracket then reports `changed=false` (epoch ack), so the impl's response is not replaced. The attribution is correct (the sink did it), and the impl cannot use this to hide its own tamper (probes P1, P4). | n/a | Document it for Phase 3 sink authors. |

## Spec conformance (section 5 / Done)
- 5.1: every prescribed member is present (`Gate`, `_controlled`, `_ui`, four flags, `IsAttached`, `Attach`, `Detach`). The four subscriptions each have their own try/catch (AppEventRevitSource.cs:78-116), and the summary line format matches H1 (a).
- 5.1, beyond the spec:
  - an extra outer try/catch in Attach and in Detach;
  - the null-application path logs through `SafeLog(..., isError:true)`, which calls `ShimLog.Error`, instead of calling `ShimLog.Error` directly.
  Both are equivalent or stricter, and both match the analog.
- 5.1 handlers, each body is entirely inside a try/catch:
  - `OnDocumentOpened` forwards `e.Document` only (:213);
  - `OnDocumentClosing` forwards `e.Document` only (:226);
  - `OnDocumentChanged` forwards `e.GetDocument(), e` (:239);
  - `OnIdling` calls `RaiseIdle()` only (:253).
  No sender is forwarded, and nothing reads `Cancel`/`Cancellable`/`Status`/`SetRaiseWithoutDelay`. A grep for those hits comments only (:22, :25, :238, :251).
- Revit members are checked against RS-05b 6b/6c and Q2, and the skill `references\2024\Autodesk.Revit.UI.md:1498`:
  - `ControlledApplication.DocumentOpened/DocumentClosing/DocumentChanged` are `EventHandler<T>`;
  - `UIControlledApplication.Idling` is `EventHandler<IdlingEventArgs>`;
  - `Document` is on `RevitAPIPostDocEventArgs` and `RevitAPIPreDocEventArgs`;
  - `GetDocument()` is on `DocumentChangedEventArgs`.
  All four compile on net48 and net8 with 0 warnings, so the `object? sender` nullability matches.
- 5.2: in ShimApp.cs:322-340 the startup order is `PreviewStaleness.Attach` -> `AppEventRevitSource.Attach` -> `TryBuildRibbon`. In :384-477 the shutdown order is `PythonBridge.MarkStopped()` (still the first statement) -> `PreviewOptionsBar.Detach` -> `PreviewStaleness.Detach` -> `AppEventRevitSource.Detach` -> ... -> `_coreHost?.Shutdown()`. The WP-1.5c `MarkLive` stage (:163-182) is untouched: the diff adds exactly two blocks.
- 5.3:
  - the `_appEvents` field;
  - Start subscribes after `_router` is published, inside a try/catch that nulls the field and logs ERROR;
  - Stop runs `Interlocked.Exchange(ref _appEvents, null)` and then a guarded Dispose;
  - `using System.Threading;` is added;
  - both doc comments are rewritten as prescribed;
  - the sink is unchanged (`WantsIdle => false`).
  Core usings are still only `Autodesk.Revit.DB`, `RvtDevHarness.Protocol` and BCL, and the Core csproj is unchanged.
- 5.4: `Registrations`, `SubscribeThrows` and the nested public `CountingRegistration` are added, and `NoOpDisposable` is removed. No other test asserts on `Subscribed`/`Registrations`, so the meaning of the existing tests is unchanged.
- Additions the spec did not ask for: HarnessCore's `AppEventSink` summary also lists the binding sink rules (no `InvokePython`/`Dispatch`, no request scope, tolerate harness events). These satisfy carry-forwards from 1.5b, 1.5c and 1.7. Accepted.

## Carry-forward map
| source | carry-forward | status |
|---|---|---|
| WP-1.4e | Relay-side teardown of hot-loaded code goes through `DisposeBracketed` | Met: Core `Stop` disposes a kernel `Registration` (no hot-loaded code runs in it), and `CoreHost` brackets `Stop`. |
| WP-1.4e | Relayed impl text is quoted through `SanitizeQuoted` | n/a for 1.6b: the only new log text is a kernel exception message in a trusted Core. |
| WP-1.5b | The sink gets the harness's own DocumentChanged/Closing (PySandbox rollback, `Close(false)`) and must tolerate them | Met as a documented contract (HarnessCore.cs:38-43; AppEventRevitSource.cs:25-27). The no-op sink tolerates them trivially. |
| WP-1.7 | `AppEventRelay` forwarders must NOT enter a scope | Met: there is no `RunScope` in AppEventRevitSource.cs or in HarnessCore's sink. |
| WP-1.5c | 1.6b's Detach stays after `PreviewStaleness.Detach`; `MarkStopped` is first | Met (ShimApp.cs:388, :407, :416). |
| WP-1.5c F3 | No sink may call `InvokePython`/`Dispatch`; prefer the UI-thread refusal first | Partial: met by behaviour and doc. The refusal has not landed (F1). |

## Reproduced verification (snapshot)
- Shim `Debug R24`, `--no-incremental -p:SkipAddinDeploy=true`: exit 0, `0 Warning(s)`, `0 Error(s)`.
- Shim `Debug R25`: exit 0, `0 Warning(s)`, `0 Error(s)`.
- Core `Debug R24`: exit 0, `0 Warning(s)`, `0 Error(s)`.
- Core `Debug R25`: exit 0, `0 Warning(s)`, `0 Error(s)`.
- `tests\RvtDevHarness.Tests.Revit` `Debug R24`: exit 0, `0 Warning(s)`, `0 Error(s)`.
- Mcp `-c Debug`: exit 0, `0 Warning(s)`, `0 Error(s)`.
- Cli `-c Debug`: exit 0, `0 Warning(s)`, `0 Error(s)`.
- `scripts\run-unit-tests.ps1` exit 0, last line, verbatim:
  `Passed!  - Failed:     0, Passed:  2363, Skipped:     1, Total:  2364, Duration: 1 m 3 s - RvtDevHarness.Tests.Unit.dll (net8.0)`
  - This equals the implementer's 2364/0/1.
  - N0 + 4 = 2360 + 4.
- Red run: HEAD `HarnessCore.cs` in the scratch copy, filter `HarnessCore`, verbatim:
  `Failed!  - Failed:     3, Passed:     3, Skipped:     0, Total:     6`
  - Failing: `HarnessCore_Restart_SubscribesAgain`, `HarnessCore_Start_SubscribesItsOwnSinkOnce`, `HarnessCore_Stop_DisposesTheRegistration`. That is exactly the three the spec marks RED.
  - `SubscribeThrows_StillStarts` passes at HEAD. The spec calls it a regression guard; mutant M5 kills it.
- Spec 7.7 greps:

  | pattern | count |
  |---|---|
  | `\.Cancel\(\|SetRaiseWithoutDelay\|TaskDialog\|MessageBox` | 0 |
  | `\+= On` | 4 |
  | `-= On` | 4 |
  | handler signatures | 4 |
  | `catch \(Exception ex\)` | 14 |
  | ShimApp `AppEventRevitSource\.(Attach\|Detach)\(` | 2 |
  | `SubscribeAppEvents\(AppEventSink\)` | 1 |
  | `Interlocked.Exchange\(ref _appEvents` | 1 |
  | `InternalsVisibleTo\|PackageReference` in the WP diff | 0 |
  | `TaskDialog.\|MessageBox.` over all shim `.cs` | 0 |

## Mutant table
HarnessCore.cs mutants were run against the `FullyQualifiedName~HarnessCore` unit tests (6 tests). AppEventRevitSource.cs is not link-compiled, so its mutants are judged against the spec greps.

| id | mutant | result |
|---|---|---|
| M0 | HEAD HarnessCore.cs (no subscription) | killed (3 fail) |
| M1 | `_appEvents = null` instead of subscribing | killed (3) |
| M2 | subscribe `new NoOpAppEventSink()`, not `AppEventSink` | killed (2) |
| M3 | Stop reads `_appEvents` without Exchange (double Stop double-disposes) | killed (1) |
| M4 | Stop never disposes | killed (2) |
| M5 | Start's catch rethrows | killed (1) |
| M6 | subscribe twice in Start | killed (3) |
| M7 | extra unguarded subscribe before the router | killed (4) |
| M8 | `WantsIdle => true` | killed (1, the existing `HarnessCore_AppEventSink_IsNoOp`) |
| M9 | Stop no longer nulls `_router` (pre-existing behaviour, not this WP) | SURVIVED in the filtered run. Out of scope; noted only. |
| G1 | add `e.Cancel()` to OnDocumentClosing | killed by the grep (1 hit) |
| G2 | `SetRaiseWithoutDelay()` in OnIdling | killed by the grep |
| G3 | one Detach `-=` turned into `+=` | killed by the grep (`-= On` = 3) |
| G4 | remove the try/catch in one handler | SURVIVES (14 -> 13, still `>= 8`); see F2 |
| G5 | pass the Closing args `e` (or `sender`) instead of `e.Document` to `RaiseDocumentClosing(object?)` | SURVIVES: it compiles and no grep pins it (for Idling it cannot compile, `RaiseIdle()` takes no argument); see F2 |

## Rail probes
These ran in the scratch copy as throwaway NUnit tests, deleted afterwards. They used the link-compiled `AppEventRelay` and `RailSnapshot`, with the same SetUp/TearDown rail restore as `AppEventRelayTests`.

| probe | setup | result | meaning |
|---|---|---|---|
| P1 | outer impl bracket; the impl opens the gate; its commit raises DocumentChanged to the no-op core sink | inner SECURITY lines 0; outer `changed=True`; gate closed; sink kept | A nested delivery hides nothing from the outer bracket and adds no false line. |
| P2 | outer impl bracket; the core sink opens the gate inside DocumentChanged | inner SECURITY lines 2; outer `changed=False`; gate closed; registrations 0 (revoked) | Correct attribution to the sink (N6). |
| P3 | human-opened gate plus a pending replay permit (the Accept window); all four events delivered | SECURITY lines 0; gate still open; permit still pending; sink kept | No false SECURITY line and no revert of a human decision. |
| P4 | impl opens and closes the gate around a nested delivery | outer `changed=True` (epoch) | The epoch move is still detected and is not absorbed by the inner bracket's ack. |
| P5 | idle cost | 138.2 ns/tick with a no-op sink, about 0 allocation; 3.1 ns/tick with no sink | A permanent `Idling` subscription costs nothing measurable in the relay. |

Reasoned probes (no executable seam):
- **Cancel.** The source never calls `Cancel()`. The sink receives only the `Document` for Closing (`object`), and `Document` has no cancel member, so a sink cannot cancel a close.
- **Hot-loaded impl reaching `Document`/args or the sink.** No new path:
  - `AppEventRevitSource` and `AppEventRelayState` are `internal` in `RvtDevHarness.Shim`, which both loaders refuse to resolve.
  - pythonnet exposes public members only.
  - NonPublic reflection is the existing RailSnapshot residual. Through it, `Subscribe` outside a start scope is inert, and an impl could already subscribe to the same Revit events directly with the Revit API.
- **Forging a token or op string.** Not applicable: no protocol path, op string or token is consulted anywhere in this WP. No ribbon/human-only control is reachable from the source or the sink.
- **Spoofing the name of a hot-loaded type.** Not applicable: nothing in this WP decides by type name.
- **Startup window.** The relay is a static-initialized singleton (it exists before OnStartup). The core is autoloaded at ShimApp.cs:206, before Attach at :337. Revit raises none of these events while OnStartup runs.
- **Shutdown window.** Detach (:416) runs before `_coreHost?.Shutdown()` (:477). An in-flight `reload-core` cannot run during OnShutdown, because the UI thread is busy, so it cannot deliver to a stopping core.
- **Degraded startup.** Attach still runs when the ExternalEvent failed. That is correct: the relay does not depend on it. If an earlier stage throws out of the outer try, Attach is skipped and Detach is a no-op.
- **Shim dependencies.** The shim csproj is unchanged (no PackageReference) and no dialog was added. The Protocol is untouched.

Unit coverage: `AppEventRevitSource` has 0 unit tests. That is acceptable for this WP because it matches the analog and the spec says so openly. It is pinned by the greps (weak, F2) and by H1 (a)-(c).

## Spec quality notes
1. Section 8 threat model: "relay checks `WantsIdle` before any bracket" is wrong for the 1.6a code (N1). The bracket wraps the getter. Correct it to "each idle tick costs one rail bracket per registered sink (~140 ns measured); `WantsIdle` false skips `OnIdle` and the budget timing".
2. 7.7 `catch \(Exception ex\)` `>= 8` is too loose to protect "every handler body is fully guarded" (F2). Use an exact count or a per-handler multiline pattern. There is also no pin for "the sender/args are not forwarded".
3. Section 4/5 line anchors are stale against the current ShimApp.cs. For example, the staleness catch is at :328-330, not :291-300, and `_coreHost?.Shutdown()` is at :477, not :431. The quoted-text anchors were sufficient.
4. Residual 3 should name the work-item case for `DocumentOpened` (N5), not only `OnIdle`/`OnDocumentOpened` in general.
5. 1.5c's "prefer to land F3 before any sink exists" was not mentioned in the spec, so the engineer could not act on it (F1). The PM should schedule it explicitly.

## H1 live checks (human; after the single shim reinstall plus restart)
| # | Revit 2024 (net48) | Revit 2025 (net8) |
|---|---|---|
| a | `shim.log` contains `AppEventRevitSource attached: opened=True closing=True changed=True idling=True.`; any False is a defect | same |
| b | Open and then close a document: no relay error lines. Close Revit with a document open (non-cancellable Closing): no exception and no `AppEventRevitSource:` error line. Log line `AppEventRevitSource detached.` at shutdown. | same |
| c | `rvtharness reload-core` twice: the new core's `core started` lines; no `SubscribeAppEvents ignored`; no `app-event subscription failed` | same, plus `coreAlcLeaks` stays 0 |
| d | Preview staleness, the save/sync guard, `run`/`query`/`eval`/`preview` unchanged; no idle slowdown in normal use | same |
| e | (optional) a throwaway core whose sink opens the gate in `OnDocumentChanged` -> gate re-closed, SECURITY lines, sink revoked; mark not-run if skipped | same |
| f | (new, optional) one-line `Environment.CurrentManagedThreadId` spike in a throwaway core sink, to confirm UI-thread delivery for all four events (spec 10, UNVERIFIED) | same |

## Carry-forwards for Phase 2/3
- **F1.** Land the UI-thread refusal for `InvokePython`/`Dispatch` before any sink gets a body.
- **N5 / open question 2.** Sinks never start transactions; model edits go through `CommandInvoker`/`PySandbox`.
- **N6.** Phase 3 sink authors: a tamper inside a nested delivery is reported against the sink, not against the surrounding impl.
- **F2.** Tighten the source's grep pins in the next WP that touches `AppEventRevitSource.cs`.
- **Still UNVERIFIED from spec 10.** Thread affinity; `Idling` cadence; `DocumentOpened.Status`/null document; DocumentChanged for `TransactionGroup` rollback and assimilate.
- **CLAUDE.md additions in spec 8 (a)/(b).** The orchestrator applies them after this audit.