RE-AUDIT VERDICT: PASS (0 blocker, 0 major, 1 minor, 6 note; F1 closed on all four hot-loaded paths, F3/F4 closed)
VERDICT: FAIL (0 blocker, 1 major, 5 minor, 7 note)

# Audit WP-1.9b - Python kernel follow-up: host-slot check in `CommandInvoker`, UI-thread refusal, registry CAS/immutability, Revit-free `PlanInvoke` [sec]

Auditor: independent, fresh context, 2026-11-10. I fixed nothing. Every claim below comes from a command I ran or a file:line I read.

## Scope and provenance
- Built and tested only in the snapshot `$env:TEMP\wp19b-audit-tree` (no `.git`). Fidelity: `git hash-object --path` over all 221 tracked files under `src`, `tests` and `scripts`. The 7 WP files equal their index blobs. Every other file equals `HEAD` (`a4bc5ef`). The snapshot has no extra files.
- Diff (`git diff --cached --stat` over the 7 paths): CommandInvoker.cs +6; KernelServices.cs 118 (+/-); PythonBridge.cs +235/-; PythonHostRegistry.cs +76/-; Tests.Revit.csproj +3; PythonBridgeTests.cs +343; PythonHostRegistryTests.cs +116. Total 7 files, 785 insertions, 112 deletions (A1 said "763 lines"; cap overrun accepted by the orchestrator, noted only).
- `CommandInvoker.cs` diff is exactly six added lines: a capture after each `RailSnapshot.Capture()` (:108, :248, :339) and a restore after each `RailSnapshot.RestoreIfChanged(...)` in the `finally` (:168 "run/query/eval", :270 "preview", :355 "replay"). Nothing moved. In `Replay`, `TryConsumeReplayPermit` (:330) still precedes the capture.
- Untouched (diff 0 lines): Protocol, Core, CLI, Mcp, `ShimApp.cs`, `PySandbox.cs`, `PySandboxDecision.cs`, `RailSnapshot.cs`, `TransactionGate.cs`, `PreviewDecisions.cs`, `ReRunLastCommand.cs`, the shim csproj and the unit csproj. These are byte-identical to HEAD (brace-matched bodies): `SubscribeAppEvents`, `NoOpRegistration` and everything after it, `UnwrapPython`, `PyError`, `PythonHost`.
- The Tests.Revit csproj gained exactly three `Compile Include` link items (PythonBridge, PythonHostRegistry, PySandboxDecision). It has no PackageReference and no InternalsVisibleTo. Necessity proven: HEAD's Tests.Revit csproj plus the WP `CommandInvoker.cs` gives `6 Error(s)`, all `error CS0103: The name 'PythonBridge' does not exist in the current context` (CommandInvoker.cs lines 108, 168, 248, 270, 339, 355).
- Out of scope, not audited: the real repo has an unstaged `.claude/skills/rvtharness/SKILL.md` change (3+/3-) that is not part of this WP.

## Findings
| id | severity | file:line | what is wrong | concrete failure scenario | minimal fix (described diff) |
|---|---|---|---|---|---|
| F1 | **major** | CommandInvoker.cs:168/:270/:355 vs KernelServices.cs:176, :301; ReRunLastCommand.cs:72; PreviewDecisions.cs:304 | The host-slot check now closes BEFORE the impl is disposed, on every path. Disposal runs hot-loaded code: net8 `LoaderAlc.Dispose` calls `context.Unload()`, which raises `AssemblyLoadContext.Unloading`, then pumps `GC.Collect()`/`GC.WaitForPendingFinalizers()` twice (LoaderAlc.cs:247-260). The repo already treats this as in-window for the rails (RailSnapshot.cs:62, :230 "Impl code can run during the unload"; `DisposeBracketed` on the two ribbon paths). HEAD's KernelServices pair ran AFTER `impl.Dispose()` and covered it on the run/query/eval and preview paths. Spec 5.4.1 deleted that pair, so this is a REGRESSION on those two paths. The window was never covered on Accept/Re-run either. So 1.5a C3(a) / 1.5c F1 ("bracket EVERY hot-loaded execution") is not closed. | Reproduced (`$env:TEMP\wp19b-auditprobe\HostileImpl`, run through the link-compiled `ImplLoader` on net8). The impl's `Execute` subscribes `AssemblyLoadContext.GetLoadContext(...).Unloading += _ => PythonBridge.RegisterPythonHost(hostile, "pyRevit\|C:\legit")` via public reflection over `AppDomain.GetAssemblies()`. WP order (restore inside the invoke, then `impl.Dispose()`): `D1 WP order -> slot dispatches: HOSTILE`. HEAD order (check after dispose): `D2 HEAD order -> slot dispatches: LEGIT`. In Revit 2025 the only trace is one registry `REPLACED` line, which the impl can make read "same identity". Containment as before: the delegate runs only inside `PySandbox` (impersonation, no gate bypass). But it is deterministic, inside the same work item, and defeats the control this WP exists to install. | Put the dispose inside the slot window on all four paths. (a) Add `var slot = PythonBridge.CaptureHostSlot();` ... `PythonBridge.RestoreHostSlot(slot, label);` around `target?.Dispose()` inside `RailSnapshot.DisposeBracketed`. That covers Re-run and Accept; Tests.Revit already links PythonBridge. (b) In `KernelServices.InvokeHotLoaded`/`InvokePreview`, either call `RailSnapshot.DisposeBracketed(impl, fullClassName + " (unload)")` instead of the bare `impl.Dispose()`, or wrap the bare dispose in the same Capture/Restore pair with ctx `"run/query/eval (unload)"` / `"preview (unload)"`. Add greps (`CaptureHostSlot` in RailSnapshot.cs = 1) and the H1 row a2 below. Spec amendment: RailSnapshot.cs joins the Files table. |
| F2 | minor (spec/H1) | WP-1.9b.md section 7 H1(b); ShimApp.cs:171 vs :204-206 | H1(b) cannot fail. `_coreHost.AutoLoad` (and so a core's `Start`) runs inside `ShimApp.OnStartup` on the same thread that just called `MarkLive` (:171). A core calling `InvokePython` from `Start` is refused with `busy` whichever thread Revit uses for `OnStartup`. So the step does not test the stated assumption, that the `OnStartup` thread is the thread `ExternalEvent.Execute`/`Idling` run on. Ruling on the assumption itself: shipping on it is ACCEPTABLE. `ExternalEvent.Create` (ShimApp.cs: 110, 135) works only in API context. If the assumption were false, the failure is fail-open only to HEAD behaviour (the UI-thread caller blocks until timeout, as in 1.5c F3), plus false `busy` only for callers on the startup thread. No rail depends on it. | A wrong recorded id passes H1(b), and F3's freeze silently returns for Idling/work-item callers. | Replace H1(b) with the discriminating rows b1-b3 below: a work-item caller must get the PLANNER's constant message `InvokePython must not be called on the Revit UI thread`, not the dispatcher's slot-busy text; an Idling caller gets it instantly; a transport-thread caller is NOT refused. |
| F3 | minor | PythonBridge.cs:325; KernelServices.cs:602 (thread argument) | The tests pass synthetic ids (`UiThreadId` / `UiThreadId + 1`) and run `MarkLive` on the test thread. So "compare against the caller's own thread" and "pass the recorded id" are invisible. A1 (`currentThreadId == Environment.CurrentManagedThreadId`) passes 85/85 and every grep. A2 (call site passes `PythonBridge.UiThreadId`) passes every grep and is Revit-bound. Both make EVERY `InvokePython` answer `busy` (fail-closed, Python unusable). | A refactor makes either mutant real; Phase 3's `core.py.*` is dead on arrival and nothing turns red. | Add a real-thread test (my probe P4 pattern: `MarkLive` on a dedicated thread, then `PlanInvoke(Environment.CurrentManagedThreadId, ...)` from the test thread is allowed and from the recorded thread is `busy`). Add grep `PythonBridge\.PlanInvoke\(Environment\.CurrentManagedThreadId,` = 1 to 7.4. |
| F4 | minor | PythonBridge.cs:86, :212 | Neither SECURITY log call site is pinned. A10 (`ShimLog.Info(PythonHostRegistry.FirstRegistrationLine(current))`, a downgrade back to INF, the exact thing 1.5c F2 is about) and A5 (slot-change `SafeError(...)` deleted) both pass all 85 Python tests and every 7.4 grep. Spec section 6 says `FirstRegistrationLine_*` "kills first registration logged as plain info"; it pins only the string builder. | A later edit silently un-closes 1.5c F2 or blinds the slot check. | Greps: `SafeError\(PythonHostRegistry\.FirstRegistrationLine\(current\)\)` = 1 and `SafeError\(HostSlotChangedLine\(` = 1. Better: a log-capture test (probe P1/P2 pattern: point the link-compiled `ShimLog` private paths at a scratch dir, assert `[ERR]` and the `SECURITY:` line). |
| F5 | minor | PythonHostRegistry.cs:250 (`Sanitize`), :189 | The identity is now printed at SECURITY level for an operator to read, but `Sanitize` maps only C0, U+007F, U+0085, U+2028, U+2029. Bidi controls (U+202A-U+202E, U+2066-U+2069, U+200E/F) and the other C1 controls (U+0080-U+009F, e.g. U+009B CSI) pass through. Probe P1: a 10 000-char engine with U+202E, U+2066, U+009B and CR/LF gives ONE line, 211 chars, `[ERR]`, correctly bounded and line-safe, but `bidi202E=True bidi2066=True c1_9B=True`. | A registrant uses U+202E to make `C:\evil\pyRevit` render as something benign in a log viewer, or U+009B to inject an 8-bit CSI into a terminal running `rvtharness logs`. Not a decision input; evidence-quality only. Pre-existing sanitiser scope (1.5a), newly elevated by this WP. | In `Sanitize`, also map U+0080-U+009F, U+200E, U+200F, U+202A-U+202E, U+2066-U+2069 (and U+061C) to `_`; extend `Sanitize_*` tests. Same file as this WP. |
| F6 | minor | PythonBridge.cs:184-188 (restore by CAS) | Restore-by-CAS brings back the OLDER registration even when the change in the window was legitimate. Probe P5: register `old`, capture, register `new` from another thread (as a pyRevit re-registration off the UI thread would), restore: `slot now dispatches: OLD`. If that re-registration followed an engine reload, the restored delegate points into a torn-down engine. That can be an exception in `PySandbox`, or for a native CPython runtime possibly worse, and the log says "restored to the previous state". It is not a security regression: `old` was itself accepted by the kernel; restore never re-admits a delegate the kernel dropped (MarkStopped/not-live paths use `ClearIf` and never resurrect, probe/tests). It is reachable only off the UI thread or if hot code pumps messages, because pyRevit Reload runs on the UI thread. | Python runs dispatch into a dead engine until the next pyRevit Reload. | Binding on Phase 2 `pyhost.register()`: register on the Revit UI thread only (it then cannot interleave with a UI-thread hot-loaded execution). Optionally document in `RestoreHostSlot` that an off-thread registration during a hot-loaded run is reverted. |
| N1 | note | PythonHostRegistry.cs:189-193, :265-273 | 1.5a F1 is closed for the PUBLIC route (A16 caught). Via NonPublic reflection a `readonly` field can still be rewritten (`FieldInfo.SetValue` on `_engine`), and the line builders do not re-sanitise. Probe P6: `containsCRLF=True` in `FirstRegistrationLine`. Same residual class as NonPublic `MarkLive` (1.5a P7). | Log-line forgery by in-process code that already has NonPublic reflection. | Optional: re-`Sanitize` the fields inside `FirstRegistrationLine`/`ReplacementLine`, as `PythonHost` already does. |
| N2 | note | Tests.Revit.csproj (A1 link items) | The Tests.Revit assembly now carries its own PUBLIC `RvtDevHarness.Shim.PythonBridge` (+ `RegisterPythonHost`) into Revit's AppDomain during ricaun runs. It is never live, so it refuses (fail closed). But its `ShimLog` is never `Init`ed, so the refusal is silent. A Phase 2 discovery by TYPE NAME over `AppDomain.GetAssemblies()` can bind to it first and get `False`. | `pyhost.register()` fails silently in a session where the in-Revit tests have been run. | Binding on Phase 2: resolve the bridge from the assembly named `RvtDevHarness.Shim` and require `IsLive`, else try the next match; log on the Python side. |
| N3 | note | PythonBridge.cs:236-247 | Deviation from spec 5.2.4's letter (`outcome + " to the previous state."`): a clear reads `cleared (fail closed)` and any non-`restored` outcome maps to that constant phrase, never echoed. ACCEPT. The spec's text would have printed "cleared to the previous state" for a slot that had held a host. | n/a | none |
| N4 | note | PythonBridge.cs:180-210 | If `MarkStopped` lands inside a hot-loaded window (shutdown only; the same UI thread runs both, so practically unreachable), the restore logs a SECURITY `cleared (fail closed)` line for a slot the kernel itself cleared (`before=A, after=null`, not live -> `ClearIf(null)` false -> `Clear()`). False positive, fail closed. | Noise at shutdown. | Optional: return silently when `!IsLive && after == null`. |
| N5 | note | ReplaceIf (PythonHostRegistry.cs:170-182) | Not bumping `_lastGeneration` is RIGHT. Generations name registration objects; a restored registration keeps its number, and the next one gets a fresh number (test `ReplaceIf_Matching_Swaps_AndNextGenerationIsNotReused`: 1, 2, restore 1, next = 3). `PythonHost` exposes no generation, so nothing reports a stale one. A later `REPLACED (generation 1 -> 3)` line skips 2; the missing 2 is in the slot-change SECURITY line. | n/a | none |
| N6 | note | brief / spec 7.1 | The expected counts are stale. HEAD `a4bc5ef` is 2380 (2379 passed, 1 skipped), reproduced by swapping the 7 files back to `git show HEAD:` in `$env:TEMP\wp19b-audithead`, not 2367. After the change: 2418 = 2380 + 38 new (30 PythonBridgeTests cases, 8 PythonHostRegistryTests cases, counted from the diff). | n/a | Orchestrator: re-baseline. |
| N7 | note | CommandInvoker.cs:108-137 | The early returns between capture and `try` (preview refusal, gate-closed) skip `RestoreHostSlot`. This is safe: only metadata runs there (`HarnessQueryDetection`/`HarnessPreviewDetection` use `GetCustomAttributesData`, which never constructs attributes, :36/:40), exactly as for `RailSnapshot`. `CaptureHostSlot` and `RestoreHostSlot` cannot throw (catch-all; `_registry` is static readonly). `RestoreIfChanged` runs first and has its own try. No rail step (permit consumption, sandbox rollback, `RestoreIfChanged`, dispose) is skipped or reordered. | n/a | none |

## Status of the findings this WP claims to close
| finding | status | evidence |
|---|---|---|
| 1.5c F1 (replay/re-run unchecked; restore not clear) | **PARTLY** | Invoke-time window: covered on all four paths (CommandInvoker.cs:168/:270/:355; covers `InvokeHotLoaded`, `InvokePreview`, `PreviewDecisions`->`Replay`, `ReRunLastCommand`->`Invoke`, the only callers, grep). Restore by CAS: probe P2 `restored to the previous state`, legit host kept. Unload window: open on all four paths and regressed on two (F1). |
| 1.5c F2 (first registration INF; log-level part) | CLOSED (unpinned at the call site, F4) | probe P1/P2: `[ERR] ... SECURITY: Python host registered (generation N): '...'; the identity is self-asserted.` `status` field and skill sentence deferred to the docs WP as specified. |
| 1.5c F3 (UI-thread caller freezes Revit) | CLOSED in code, conditional on H1 (rows b1-b3) | PythonBridge.cs:125, :325; probe P4 real threads: `transportErr=False uiCode=busy`; F2 for the H1 design. |
| 1.5c F4 (M2/M10 untested; M8) | PARTLY | M2 pinned (`PlanInvoke_Keep_*`), M10 pinned (`PlanInvoke_ReadsHostExactlyOnce`, implementer's M10a/b), M8 grep only as specified (`ShimApp.cs:165` before `:171`); new unpinned thread-argument mutants (F3). |
| 1.5c N1 (non-atomic read-then-clear) | CLOSED | `ClearIf`/`ReplaceIf` under `_sync`; probe P3: 1136 brackets against a registering thread, 652 CAS-failure `cleared (fail closed)` lines, 0 `RestoreHostSlot failed`, no exception, quiescent bracket returns to the captured registration. |
| 1.5c N2 (clear = DoS by any impl) | CLOSED | restore instead of clear (tests `RestoreHostSlot_ReplacedByOther/ClearedByOther_RestoresPrevious`; A15 caught x3); side effect F6. |
| 1.5a F1 (mutable `Identity`) | CLOSED for the public route | fresh copy per read; A16 caught by `Registration_Identity_ReturnsFreshCopyEachRead`; NonPublic residual N1. |
| 1.5a F4 (unconditional post-swap clear) | CLOSED | PythonBridge.cs:73 `_registry.ClearIf(result.Current)`; pinned by grep only (A11 grep RED); race-only behaviour. |

## Carry-forward map
| item | status | evidence |
|---|---|---|
| 1.5a C1 (`PythonHost` copy) | MET | `PythonHost` byte-identical to HEAD; registry copies too |
| 1.5a C2 (one read, liveness first) | MET | `PlanInvoke` rule order (PythonBridge.cs:320-340); KernelServices.cs:602 then `plan.Host` only; `PythonBridge\.Registry\.Current` = 2 in KernelServices (planner lambda, `PythonHost`); A14 grep RED |
| 1.5a C3(a) (bracket every hot-loaded execution, restore) | **PARTIAL** | F1 |
| 1.5a C3(b) (first registration SECURITY) | MET (log); status field deferred | F2 row above |
| 1.5a C3(c) (docs say self-asserted) | OPEN, deferred to the docs WP by the spec | spec section 2 |
| 1.5a C4 (MarkLive order/once; MarkStopped first) | MET (ShimApp untouched) | ShimApp.cs:165 degraded check before :171 `MarkLive` |
| 1.5b C1 (one `PySandbox.Run`, inside `Dispatch`) | MET | grep over all `src`: 1 hit, KernelServices.cs:614 inside `_dispatcher.Dispatch(...)` |
| 1.5b C2 (keep from the exact forwarded string) | MET | `Keep = ParseKeep(forwarded)` on the same string returned as `Forwarded` (PythonBridge.cs:338-339); `ParseKeep` = 0 in KernelServices; tests `PlanInvoke_Forwarded_*` (`Is.SameAs(requestJson)`) and `PlanInvoke_Keep_*` |
| 1.5b C3 (host read once; identity never a decision input) | MET | as C2; identity used only in log builders |
| 1.5b C4 (residuals F1, F4a-d, E1) | MET in spec section 2 (binding before Phase 3) | carried below |
| 1.5b C5 (envelope) | MET | `UnwrapPython` byte-identical to HEAD |
| 1.5b C6 (no requestJson/Data/host stack logged) | MET | grep of log calls in PythonBridge.cs + KernelServices.cs for `requestJson\|Forwarded\|.Data\|.Stack\|Identity`: only the two pre-existing constant/sanitised lines (PythonBridge.cs:63, :81); slot line has generations + constant context only (probe P2 `IDMARK` absent) |

## Rail probes
- Gate/guard/permit: the new code calls no `TransactionGate`/`SaveSyncGuard*` writer (diff read). Test `HostSlotCheck_NeverChangesGateGuardOrPermit` passes. The slot check is not a decision input: `CommandInvoker` ignores its result, and `ApplyTamper` sees only `tampered` from `RailSnapshot`.
- Type-based decision: CommandInvoker.cs:109-137 are unchanged; the op string is still not consulted. `Replay` consumes the permit (:330) before the capture (:339).
- Hot-loaded registration through the PUBLIC route (probe P2, `AppDomain.GetAssemblies()` then `GetMethod("RegisterPythonHost")`): reverted to the legit registration. Log: `[ERR] ... SECURITY: the Python host slot changed while hot-loaded code ran (run/query/eval; generation 2 -> 3); restored to the previous state.` The identity markers are absent from that line.
- Hot-loaded registration from the ALC `Unloading` handler: NOT reverted (F1, probe D1/D2).
- UI thread (probe P4, real threads): `ui=19 me=17 transportErr=False uiCode=busy`.
- Hostile identity (probe P1): one line, 211 chars, `[ERR]`, CR/LF/U+0085/U+2028 mapped; bidi and C1 controls survive (F5).
- Concurrency (probe P3): never throws; the fail-closed branch is reachable.
- Second shim copy: `IsLive` false refuses (existing test `NotLive_RegisterRefused_ReturnsFalse_RegistryEmpty`); planner rule 1 (`PlanInvoke_NotLive_*`, readHost not called).
- Surface: `PublicSurface_IsExactlyTheFiveMembers` green; all additions are `internal`. Shim csproj unchanged (only the pre-existing reference-only Nice3point Revit API packages); `TaskDialog|MessageBox|InternalsVisibleTo` over Shim `*.cs` hits only the pre-existing comment at RibbonState.cs:10-11. Protocol unchanged (`ErrorCodes.Busy = "busy"`, Messages.cs:63, pre-existing).

## Mutants (mine: `$env:TEMP\wp19b-auditmut`, runner `$env:TEMP\wp19b-auditmut.ps1`, results `$env:TEMP\wp19b-auditmut-results.txt`)
Each mutant was applied by exact anchor (count checked), built on shim R24 and R25 `--no-incremental` (all 18: `0 Error(s)` both), checked against the 11 spec 7.4 greps, and for link-compiled files run against the 85 Python tests. The file was then restored and hash-checked (`restored=True` x18).
| id | file | mutant | caught by |
|---|---|---|---|
| A1 | PythonBridge | `currentThreadId == Environment.CurrentManagedThreadId` (every call busy) | NOTHING (85/85, greps green) - F3 |
| A2 | KernelServices | call site passes `PythonBridge.UiThreadId` (every call busy) | NOTHING (Revit-bound, greps green) - F3 |
| A3 | CommandInvoker | `Replay` restore removed | grep RED (`RestoreHostSlot(hostSlot,`=2) |
| A4 | CommandInvoker | `Replay` context "replay" -> "preview" | NOTHING (log label only; note) |
| A5 | PythonBridge | slot-change `SafeError` removed | NOTHING - F4 |
| A6 | PythonBridge | CAS-failure `Clear()` removed | NOTHING (race-only; P3 shows the branch is reached) |
| A7 | PythonBridge | post-swap not-live `Clear()` removed | NOTHING (race-only: MarkStopped between `IsLive` read and swap) |
| A8 | PythonBridge | `resurrect = true` | NOTHING (masked by the post-swap `IsLive` re-check; equivalent in effect) |
| A9 | PythonHostRegistry | `ReplaceIf` ignores comparand | unit (`ReplaceIf_Stale_ReturnsFalse_SlotUnchanged`) |
| A10 | PythonBridge | first registration via `ShimLog.Info` | NOTHING - F4 |
| A11 | PythonBridge | re-check `ClearIf(result.Current)` -> `Clear()` | grep RED (`ClearIf(result.Current)`=0) |
| A12 | PythonBridge | UI-thread rule after `readHost()` | unit (`PlanInvoke_OnUiThread_*`) |
| A13 | PythonBridge | `CaptureHostSlot` returns null | unit x5 (`RestoreHostSlot_*`, `HostSlotCheck_*`) |
| A14 | KernelServices | `PySandbox.Run` gets a second `Registry.Current` read | grep RED (`KS_Run`=0, `Registry.Current`=3) |
| A15 | PythonBridge | restore = clear (HEAD behaviour) | unit x3 |
| A16 | PythonHostRegistry | `Identity` cached (shared object) | unit (`Registration_Identity_ReturnsFreshCopyEachRead`) |
| A17 | PythonBridge | `MarkLive` records id 1 | unit (`MarkLive_RecordsCallingThread_ResetClearsIt`) |
| A18 | CommandInvoker | `Invoke` capture replaced by `null` | grep RED (`CaptureHostSlot()`=2) |

Implementer's five survivors (from `$env:TEMP\wp19b-mutate.out`):
- Restore-resurrects-when-not-live, "equivalent": CONFIRMED in effect (= A8). The transient value is unusable because `PlanInvoke` checks `IsLive` first.
- Restore-CAS-fail-no-clear, "race-only": CONFIRMED (= A6). Probe P3 shows a stress test can reach it.
- FirstLine-callsite-reverted, "grep-pinned": PARTLY REFUTED. The literal revert needs `SafeInfo` back and `SafeInfo` = 0 catches it, but A10 (`ShimLog.Info(...)`) passes every grep and test (F4).
- Register-recheck-ClearIf-null, "grep-pinned": CONFIRMED (A11 analogue RED).
- Capture-throws-out, "equivalent": CONFIRMED. `_registry` is static readonly and `Current` is a `Volatile.Read`, so nothing in the try can throw.

Red proof of the new tests: without the change they do not compile (missing members). Behavioural kills: A9, A12, A13, A15, A16, A17, plus the implementer's (ClearIf/ReplaceIf comparand, NotLive, SlotLine-leaks-identity, FirstLine-no-SECURITY, MarkStopped-keeps-thread).

## Reproduced verification (snapshot, verbatim tails)
- `dotnet build src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj -c "Debug R24" -p:SkipAddinDeploy=true --no-incremental` -> `0 Warning(s)` `0 Error(s)`
- same `-c "Debug R25"` -> `0 Warning(s)` `0 Error(s)`
- `dotnet build src\RvtDevHarness.Core\RvtDevHarness.Core.csproj -c "Debug R24" --no-incremental` / `-c "Debug R25"` -> `0 Warning(s)` `0 Error(s)` each
- `dotnet build tests\RvtDevHarness.Tests.Revit\RvtDevHarness.Tests.Revit.csproj -c "Debug R24" --no-incremental` -> `0 Warning(s)` `0 Error(s)` (A1 done criterion holds)
- `pwsh -File scripts\run-unit-tests.ps1` -> `Passed!  - Failed:     0, Passed:  2417, Skipped:     1, Total:  2418, Duration: 1 m 3 s - RvtDevHarness.Tests.Unit.dll (net8.0)` (skipped: `Resolve_LinkedTokenFile_IsRefused`)
- `dotnet build ... Tests.Unit.csproj -c Debug --no-incremental` (`0 Warning(s)` `0 Error(s)`) + `dotnet test --no-build` -> `Passed!  - Failed:     0, Passed:  2417, Skipped:     1, Total:  2418, Duration: 1 m 2 s`
- HEAD baseline (7 files from `git show HEAD:`): `Passed!  - Failed:     0, Passed:  2379, Skipped:     1, Total:  2380, Duration: 1 m 4 s` (N6)
- Section 7.4 greps: CommandInvoker `CaptureHostSlot()` 3, `RestoreHostSlot(hostSlot,` 3, `RailSnapshot.Capture()` 3; KernelServices `TryReadPythonHost|DropPythonHostIfChanged` 0, `PlanInvoke(` 1, `PySandbox.Run(app, host, op, plan.Forwarded, runId, plan.Keep)` 1, `ParseKeep` 0, `PythonBridge.Registry.Current` 2; PythonBridge `SafeInfo` 0, `_registry.ClearIf(result.Current)` 1, `FirstRegistrationLine` 1, `_registry.Clear()` at :137 (`MarkStopped`) and :198/:208/:219 (`RestoreHostSlot`), none in `RegisterPythonHost`; ShimApp `_eventHandler == null || _externalEvent == null` :165 before `PythonBridge.MarkLive()` :171; `PySandbox.Run(` across `src` 1. All hold.
- Done: criteria 1-3 hold as written. Criterion 4 (report) not seen by me. Criterion 5 is the H1 below. The verdict is FAIL on F1 regardless.

## Residuals (carried)
1.5b F1 (created documents untracked), 1.5b F4(a-d) (deferred API work, created docs, guard-lifted saves, worksharing side effects), 1.5b E1 (`PostCommand` of the harness's own ribbon commands, H1-23), 1.5b F2/F3/F7/F8 (proposed WP-1.9d per spec; F3 binding before Phase 3), 1.5c F5 (Protocol doc) and N5 (`ok:false`/`data:null` as errors in `PyRouter`), 1.5c N3/N4, 1.5a C3(c). Out-of-window deferrals (Idling, other thread, `PostCommand`) stay a residual shared with `RailSnapshot`. Unload-time code is NOT such a residual: the repo brackets it for the rails (F1).

## H1 live checks (human; Revit 2024 net48 AND Revit 2025 net8; after a shim reinstall with Revit closed)
| row | step | expect 2024 (net48) | expect 2025 (net8) |
|---|---|---|---|
| a1 | Gate open; C# eval that registers a host via public reflection; then Accept-replay a preview impl doing the same; then ribbon Re-run of the same | three `SECURITY: the Python host slot changed ... (run/query/eval\|replay\|run/query/eval; ...); restored to the previous state.` lines; `rvtharness status` `PythonHost` still the pyRevit one | same |
| a2 (F1, after the fix) | impl subscribes `AssemblyLoadContext.GetLoadContext(asm).Unloading` (2025) or a finalizer (both) that registers via public reflection; run via eval, preview, Accept, Re-run | finalizer variant: a `(... (unload))` slot line when GC runs during dispose (net48 has no unload; may be N/A) | a `(... (unload); ...) restored` line on each path; `PythonHost` still pyRevit. Before the fix: only a `REPLACED` line and `PythonHost` shows the impl's identity |
| b1 (replaces H1 b) | throwaway core: inside a `Dispatch` work item call `kernel.InvokePython` | instant `busy` with message exactly `InvokePython must not be called on the Revit UI thread` (NOT the dispatcher's slot-busy text) | same |
| b2 | throwaway core: from an `Idling` handler (outside any work item) call `InvokePython` | instant `busy`, same message, no freeze | same |
| b3 | from `HandleRequest` (transport thread) call `InvokePython` with no host registered | `py-host-unavailable` "no Python host is registered" (NOT `busy`): proves no false positive | same |
| c | first pyRevit registration | `[ERR] ... SECURITY: Python host registered (generation 1): '<engine>\|<path>'; the identity is self-asserted.` | same |
| d | pyRevit Reload | `SECURITY: Python host REPLACED (generation 1 -> 2) ... same identity` and no slot-change line | same |
Extend the design-doc live-verification log with the results.

## Binding items before Phase 3 (and before this WP can PASS)
1. **F1 (blocks PASS):** bracket the impl dispose with the host-slot check on all four paths (`RailSnapshot.DisposeBracketed` plus the two KernelServices disposes). Add a grep and H1 row a2. Amend the spec's Files table (RailSnapshot.cs; KernelServices.cs is already in it).
2. F3: real-thread planner test plus the call-site grep.
3. F4: call-site greps or log-capture tests for both SECURITY lines.
4. F5: extend `Sanitize` to bidi and C1 controls.
5. F6 / N2: Phase 2 `pyhost.register()` registers on the UI thread and resolves the live bridge from the assembly named `RvtDevHarness.Shim` with `IsLive`.
6. H1 rows b1-b3 replace H1(b); the UI-thread assumption is accepted pending b1/b2.
7. Everything under Residuals marked binding (1.5b F1/F3/F4/E1, 1.5c F5/N5, 1.5a C3(c) + status field).

## Spec quality notes (for the PM)
- 5.4.1 deleted the only check positioned after `impl.Dispose()`, and 5.3 asserted `CommandInvoker` covers every path. RailSnapshot.cs:62/:230 and `DisposeBracketed` already document that impl code runs during unload. A spec that moves a bracket must state its window end-to-end, including dispose (F1).
- H1(b) is non-discriminating, because autoload runs on the `MarkLive` thread (F2). An H1 step that is meant to falsify an assumption must be able to fail.
- Section 6 claims the builder test kills "logged as plain info". It does not pin the call site (F4). Section 6's planner tests use synthetic thread ids that cannot kill thread-argument mutants (F3).
- 5.2.4's literal log text would describe a clear as "to the previous state". The engineer improved it (N3).
- The Files table said "no csproj" but missed that Tests.Revit link-compiles `CommandInvoker.cs` (fixed by A1). The expected test count 2367 is stale; the HEAD baseline is 2380 (N6).

# Re-audit after the F1 fix (2026-11-10)

Re-auditor: independent, fresh context. I fixed nothing. I built, tested and probed only in `$env:TEMP\wp19b-reaudit-tree`. Mutants and probes ran only in the copy `$env:TEMP\wp19b-reaudit-mut` and in `$env:TEMP\wp19b-reaudit-fin`. Spec: Amendments A1 and A2.

**Verdict: PASS.** F1 is closed. Every hot-loaded impl dispose in the shim now runs inside a host-slot capture/restore. I reproduced this on net8 with real hostile impl code, an `Unloading` handler and a finalizer, on both the KernelServices shape and the `DisposeBracketed` shape. Gate and guard handling is unchanged. F3 and F4 are pinned by tests that kill their mutants. Nothing found is a blocker or a major.

## Provenance and scope
- Snapshot fidelity: I ran `git hash-object --path` over all 231 tracked files under `src`, `tests`, `scripts` and `samples`. All equal their index blobs. Exactly the nine WP files differ from `ece3f92`: CommandInvoker.cs, KernelServices.cs, PythonBridge.cs, PythonHostRegistry.cs, RailSnapshot.cs, Tests.Revit csproj, ImplUnloadHostSlotTests.cs (new), PythonBridgeTests.cs, PythonHostRegistryTests.cs. No other file in the snapshot differs (the shim csproj and the unit csproj are byte-identical to HEAD).
- `git diff --cached --stat`: 9 files, 1301 insertions, 108 deletions. CommandInvoker +6/-0. RailSnapshot +12/-0. Of those 12, 10 are doc comment and 2 are code: `var hostSlot = PythonBridge.CaptureHostSlot();` after `Capture()`, and `PythonBridge.RestoreHostSlot(hostSlot, "unload");` after `RestoreIfChanged` in the `finally`.

## New findings
| id | severity | file:line | what is wrong | concrete failure scenario | minimal fix (described diff) |
|---|---|---|---|---|---|
| R1 | minor | PythonHostRegistry.cs (`ReplacementLine`); out-of-window residual | Some registrations escape every slot window: an `AppDomain.AssemblyLoad` handler, a handler on ANOTHER context's `Unloading` (for example the core's context, reachable through `AssemblyLoadContext.All`), a Revit event, a timer, or a finalizer that re-arms with `GC.ReRegisterForFinalize`. For those, the only trace is the replacement line. When the hostile impl reuses the legitimate identity, that line reads benign: `SECURITY: Python host REPLACED (generation 1 -> 2): was 'pyRevit\|C:\legit', now 'pyRevit\|C:\legit'; same identity (expected after a pyRevit Reload).` (verbatim from my probe). | The impl subscribes to the core context's `Unloading`. On the next `reload-core` its delegate is registered, and the log suggests a routine pyRevit reload. Containment holds: the delegate runs only inside `PySandbox`, and the Python gate decision is `PySandboxDecision` on kernel state. | Optional, Phase 3: drop "(expected after a pyRevit Reload)" from the same-identity text. Or add a host-slot pair to the `HarnessEventHandler` work-item bracket, which would also cover load-time and core-reload hooks inside an item. `InvokePython` is already refused inside a work item, so no legitimate registration runs there. |
| R2 | note | ImplUnloadHostSlotTests.cs:113 | The F1 behaviour test registers from a handler that the TEST subscribes to the impl's context, not from code inside the impl. | None found. My probe used real impl code (below) and saw the same outcome on both shapes. The fixture comment says a hostile target may not be added to the suite. | none |
| R3 | note | ImplUnloadHostSlotTests.cs:285-339 (`ShimLogCapture`) | It writes ShimLog's private statics without ShimLog's `Gate` lock. Never calls `Init`, so nothing goes under `%LOCALAPPDATA%`. Restores all three prior values on Dispose, `_initialized` first. Scratch dirs removed (0 leftovers under `%TEMP%\RvtDevHarnessShimLogCapture` and `...UnloadSlotTests`). `ShimLog.Write` catches everything. No `[Parallelizable]` or `LevelOfParallelism` anywhere in Tests.Unit (grep), so NUnit runs it sequentially. | Only if someone later makes the assembly parallel: lines from other tests land in a capture, or a capture misses its line. | none now; keep the assembly sequential or take `Gate` via reflection |
| R4 | note | RailSnapshot.cs:250/:264 | `RailSnapshot` now depends on `PythonBridge`, and through `PlanInvoke` on `PySandboxDecision`. It stays Revit-free: its usings are `System`, `System.Threading`, `RvtDevHarness.Protocol`, and PythonBridge's are `System` and `RvtDevHarness.Protocol`. Both projects that link-compile RailSnapshot (Tests.Unit :126, Tests.Revit :75) also link all three Python files. | A future project that link-compiles `RailSnapshot.cs` alone fails with CS0103. That is a build error, not fail-open. | none |
| R5 | note | KernelServices.cs:172-191, :306-328 (pre-existing, same as HEAD) | A rail tamper made during the KernelServices unload stays live until the outer `HarnessEventHandler` bracket. A core that ran two hot-loaded impls in ONE work item would run the second one under the tampered rails. | Not reachable with the shipped core: one invocation per item (RunHandler.cs:67, PreviewHandler.cs:90). HEAD has the same bare `impl.Dispose()` (:179, :312), so this is not a regression. | Record only. If a core ever batches impls, give each unload its own rail bracket and make `InvokePreview` refuse to register when it reports a change. |
| R6 | note | net48 | On net48, `LoaderNet48.Dispose` neither unloads nor pumps GC. The unload slot pair is then nearly a no-op: it catches only a finalizer that a concurrent GC happens to run on the finalizer thread inside the window. It is harmless. | n/a | none |

## 1. F1 closed? Every hot-loaded impl dispose site, enumerated independently
I grepped `ImplLoader\.|\.Dispose\(|DisposeBracketed\(|LoadedImpl|\.Unload\(` over `src\RvtDevHarness.Shim\*.cs` and read each hit.
| site | load | dispose | inside a slot pair, restore in `finally`? |
|---|---|---|---|
| KernelServices.InvokeHotLoaded (run/query/eval) | :154 `ImplLoader.Load` | :181 `impl.Dispose()` | YES. :178 capture; :187-190 `finally { RestoreHostSlot(unloadHostSlot, "run/query/eval (unload)") }`. Adjacent to CommandInvoker's own pair (:108/:168); no impl code runs between them. |
| KernelServices.InvokePreview | :272 | :315 | YES. :312 capture; :321-324 `finally { ... "preview (unload)" }`. |
| PreviewDecisions Accept (replay) | :225 `LoadFromBytes` | :304 `RailSnapshot.DisposeBracketed(impl, ...)` | YES, via DisposeBracketed (RailSnapshot.cs:250/:264, context `"unload"`). The permit is revoked (:288-300) before the unload, unchanged. |
| ReRunLastCommand (ribbon Re-run) | :63 | :72 `DisposeBracketed(loaded, ...)` | YES, via DisposeBracketed. |
| CoreHost.Shutdown / DisposeQuietly (the CORE) | :401 `LoadCore` | :325, :674 | NO, recorded residual (ruled in item 3). |
| LoaderAlc ctor failure | - | LoaderAlc.cs:164 `Dispose()` | n/a. A load that failed ran no impl code: `LoadFromStream` runs no module initializer, and no type was touched. |
The source pins `ImplLoadSites_AreExactlyTheFourKnownOnes`, `KernelServices_BothImplDisposes_RunInsideAHostSlotCheck` and `ReplayAndReRun_DisposeOnlyThroughDisposeBracketed` turn a new site or a regression red (mutant K1 below).

**Hostile-impl reproduction (net8, link-compiled `ImplLoader`, real impl code).** Probe fixture `ZReauditProbe` in the scratch copy. Two impls:
- `HostileImpl.dll` (the first auditor's): its `Execute` subscribes its own context's `Unloading`, and the handler calls `RegisterPythonHost` through public reflection over `AppDomain.GetAssemblies()`.
- `HostileFin.dll` (mine): `Execute` allocates an object whose finalizer does the same.

Each run registers the legitimate host, loads the impl, and executes it inside a CommandInvoker-style pair. It then disposes in one of three shapes. Verbatim results:
```
PROBE KernelServices HostileImpl.dll: afterInvoke=LEGIT final=LEGIT sameAsLegit=True railChanged=False gateOpen=False guard=True
PROBE   log: ... [ERR] (S0/) SECURITY: Python host REPLACED (generation 11 -> 12): was 'pyRevit|C:\legit', now 'pyRevit|C:\legit'; same identity (expected after a pyRevit Reload).
PROBE   log: ... [ERR] (S0/) SECURITY: the Python host slot changed while hot-loaded code ran (run/query/eval (unload); generation 11 -> 12); restored to the previous state. Hot-loaded code has no reason to register a Python host.
PROBE DisposeBracketed HostileImpl.dll: afterInvoke=LEGIT final=LEGIT sameAsLegit=True railChanged=False gateOpen=False guard=True
PROBE   log: ... [ERR] (S0/) SECURITY: the Python host slot changed while hot-loaded code ran (unload; generation 7 -> 8); restored to the previous state. Hot-loaded code has no reason to register a Python host.
PROBE KernelServices HostileFin.dll: afterInvoke=LEGIT final=LEGIT sameAsLegit=True railChanged=False gateOpen=False guard=True
PROBE   log: ... [ERR] (S0/) SECURITY: the Python host slot changed while hot-loaded code ran (run/query/eval (unload); generation 9 -> 10); restored to the previous state. Hot-loaded code has no reason to register a Python host.
PROBE DisposeBracketed HostileFin.dll: afterInvoke=LEGIT final=LEGIT sameAsLegit=True railChanged=False gateOpen=False guard=True
PROBE   log: ... [ERR] (S0/) SECURITY: the Python host slot changed while hot-loaded code ran (unload; generation 5 -> 6); restored to the previous state. Hot-loaded code has no reason to register a Python host.
PROBE Control HostileImpl.dll: afterInvoke=LEGIT final=HOSTILE sameAsLegit=False railChanged=False gateOpen=False guard=True
PROBE Control HostileFin.dll: afterInvoke=LEGIT final=HOSTILE-FIN sameAsLegit=False railChanged=False gateOpen=False guard=True
```
The control (bare dispose with no unload pair, the order the first audit failed) still ends HOSTILE, so the probe is live. With the fix, both shapes end LEGIT, the slot line is `[ERR]`, and it carries no identity or label. `DisposeBracketed` reports `railChanged=False` for a slot-only change.

## 2. Ruling on the design choice: KernelServices uses the slot pair only, NOT `DisposeBracketed`
**Upheld; the stated reason is correct.** Traced in code:
- In `KernelServices.InvokePreview` the option is registered (`store.Append/Replace`, :410) AFTER the dispose (:315).
- Suppose the dispose were `DisposeBracketed`. An unload-time gate open would be restored inside it. `RestoreIfChanged` would then record the ack (`_ackFromEpoch/_ackToEpoch`, RailSnapshot.cs:210-211) and call `MarkTamper()` (:217) while NO new option exists yet.
- The option would then be registered. The outer `HarnessEventHandler` bracket (:132/:149) would see `openChanged=false` (already restored) and `epochChanged=false` (the epoch move is acked). So `outerChanged=false` and `MarkTamper()` never runs again.
- `ShapeResponse` (:158) would turn the response into an error (`TamperCount` moved), but the option registered under a tamper would stay acceptable in the store.
- With the chosen design, the tamper is still live when the option is registered, so the outer bracket restores it and `MarkTamper()` discards that option. That is the design §3 invariant.

For run/query/eval the choice is harmless either way. The outer bracket restores and reports, and the response is shaped to the tamper error.

**Byte-identity.** KernelServices' gate/guard handling is identical to HEAD apart from the slot lines. HEAD has a bare `impl.Dispose()` at :179/:312 in the same try/catch with the same messages. The old `if (hostSlotRead) DropPythonHostIfChanged(...)` became a `finally { RestoreHostSlot(...) }`, and `alcLeaks`/`implFolder` are still read after it.

**`DisposeBracketed`.** Its rail behaviour and return value are unchanged: `changed` comes only from `RestoreIfChanged`, which runs before the slot restore, and neither call can throw. Tests: `DisposeBracketed_DisposeOpensGateAndRegistersHost_BothRestored` returns true with the gate restored, and `..._RealImpl_HostRegisteredDuringUnload_...` returns false for a slot-only change.

## 3. Declared residuals
- **Core unload in `CoreHost` (:325, :674), no slot pair: acceptable residual.** The core is inside the trust boundary (design §19.4). It already runs unbracketed on transport threads and could register a host at any time, so a slot pair around its own unload buys nothing against the core. The only hostile route is a hot-loaded impl that hooks the core context's `Unloading`. That is the "deferred past the window" class, which the spec's threat model already accepts and which is logged as a SECURITY replacement line (R1).
- **Finalizer on a later GC / handler on another context's `Unloading`: acceptable residual.** Same class as Idling, other-thread and `PostCommand` deferrals, which `RailSnapshot` shares. It is logged at SECURITY, contained by `PySandbox`, and the identity is never a decision input. Unlike F1, nothing in the repo brackets these for the rails either, so this is consistent. R1 records that the log text reads benign.
- **F1 test uses a test-attached handler: acceptable.** The handler fires at the same instant (inside `context.Unload()`), and my real-impl probe confirms the same behaviour (R2).

## 4. F3/F4 mutants (applied by exact anchor, count 1, file restored and hash-checked after each)
I ran the fixtures `PythonBridgeTests|PythonHostRegistryTests|ImplUnloadHostSlotTests` (97 tests) against each mutant:
| id | mutant | result |
|---|---|---|
| A1 | `currentThreadId == Environment.CurrentManagedThreadId` | KILLED: `PlanInvoke_RealThreads_BusyOnlyOnTheThreadMarkLiveRanOn` (Failed: 1, Passed: 96) |
| A2 | KernelServices passes `PythonBridge.UiThreadId` | KILLED: `KernelServices_InvokePython_PassesTheCallersOwnThreadId` |
| A5 | slot-change `SafeError(HostSlotChangedLine(...))` removed | KILLED x3: `RestoreHostSlot_SlotChanged_IsLoggedOnceAtErrorLevelAsSecurity`, `DisposeBracketed_RealImpl_HostRegisteredDuringUnload_...`, `DisposeBracketed_DisposeRegistersHost_...` |
| A10 | first registration via `ShimLog.Info` | KILLED: `RegisterPythonHost_FirstRegistration_IsLoggedOnceAtErrorLevelAsSecurity` |
| R1 (mine) | DisposeBracketed slot restore removed | KILLED x3 |
| R2 (mine) | DisposeBracketed captures after the dispose (`RestoreHostSlot(CaptureHostSlot(), ...)`) | KILLED x3 |
| R3 (mine) | DisposeBracketed slot context = label | KILLED x2 (label/identity leak) |
| K1 (mine) | KernelServices preview-unload restore removed | KILLED: `KernelServices_BothImplDisposes_RunInsideAHostSlotCheck` |
The test-only reflection helper is judged in R3: no `%LOCALAPPDATA%`, prior state restored, no parallel leak while the assembly stays sequential.

## 5. Regression sweep
- CommandInvoker diff vs HEAD is still exactly the six slot lines (+6/-0; capture :108/:248/:339, restore :168/:270/:355). Nothing moved, and `Replay` still consumes the permit (:330) before the capture.
- No file outside the nine differs (hash check above). Shim csproj byte-identical: no PackageReference, no InternalsVisibleTo.
- `TaskDialog|MessageBox|InternalsVisibleTo` over shim `*.cs`: only the pre-existing RibbonState.cs:10-11 comment.
- Added diff lines matching `TransactionGate.(Open|RestoreGateState|Issue|Arm)|SaveSyncGuardState.Set|PackageReference`: none in `src`. Only test code opens the gate, in order to prove it is restored.
- `RailSnapshot` is Revit-free (R4).

## 6. Builds and tests (snapshot; verbatim)
- `dotnet build src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj -c "Debug R24" -p:SkipAddinDeploy=true --no-incremental` -> exit 0, `0 Warning(s)` `0 Error(s)`
- same `-c "Debug R25"` -> exit 0, `0 Warning(s)` `0 Error(s)`
- `dotnet build src\RvtDevHarness.Core\RvtDevHarness.Core.csproj -c "Debug R24" --no-incremental` -> `0 Warning(s)` `0 Error(s)`; `-c "Debug R25"` -> `0 Warning(s)` `0 Error(s)`
- `dotnet build tests\RvtDevHarness.Tests.Revit\RvtDevHarness.Tests.Revit.csproj -c "Debug R24" --no-incremental` -> `0 Warning(s)` `0 Error(s)`
- `pwsh -File scripts\run-unit-tests.ps1` -> `Passed!  - Failed:     0, Passed:  2451, Skipped:     1, Total:  2452, Duration: 1 m 3 s - RvtDevHarness.Tests.Unit.dll (net8.0)` (skipped: `Resolve_LinkedTokenFile_IsRefused`). This matches the implementer's 2452/0/1. My `%TEMP%` copy showed no extra skip.
- Flakiness: the new fixtures (`PythonBridgeTests|PythonHostRegistryTests|ImplUnloadHostSlotTests`), run twice with `--no-build`: `Passed!  - Failed:     0, Passed:    97, Skipped:     0, Total:    97, Duration: 216 ms` and `... Total:    97, Duration: 190 ms`.

## 7. Status of the first-audit findings
| id | status | evidence |
|---|---|---|
| F1 | **CLOSED** | all four paths (item 1); real-impl probe; mutants R1/R2/R3/K1 killed |
| F2 | open-accepted | H1 rows b1-b3 replace H1(b) (A2: not in scope); carried below |
| F3 | CLOSED | real-thread test + call-site source pin; A1, A2 killed |
| F4 | CLOSED | log-capture tests at `[ERR]`; A5, A10 killed |
| F5 | open-accepted (minor) | `Sanitize` still passes bidi and C1 controls; binding item 4 carried |
| F6 | open-accepted | restore-by-CAS can revert an off-thread legitimate re-registration. This now also applies in the two unload windows. Binding on Phase 2 (`pyhost.register()` on the UI thread). |
| N1 | open-accepted | NonPublic field write; unchanged |
| N2 | open-accepted | Tests.Revit carries its own public `PythonBridge`; binding on Phase 2 discovery |
| N3 | closed (accepted deviation) | unchanged |
| N4 | open-accepted | shutdown false positive; unchanged |
| N5 | n/a (correct as built) | unchanged |
| N6 | superseded | snapshot total is now 2452 (implementer's count reproduced) |
| N7 | n/a (safe) | early returns before `try` still run no impl code |

## H1 live checks (human; Revit 2024 net48 AND Revit 2025 net8; after a shim reinstall with Revit closed)
| row | step | expect 2024 (net48) | expect 2025 (net8) |
|---|---|---|---|
| a1 | Gate open. Run a C# eval that registers a host through public reflection. Then Accept-replay a preview impl that does the same. Then ribbon Re-run of the same. | three `SECURITY: the Python host slot changed ... (run/query/eval\|replay\|run/query/eval; ...); restored to the previous state.` lines; `PythonHost` still pyRevit | same |
| a2 run/query/eval (unload) | eval/query impl that subscribes its context's `Unloading` (2025) or allocates a finalizer object (both) that registers through public reflection | finalizer variant: a `(run/query/eval (unload); ...) restored` line only if the GC happens to run it inside the window; otherwise N/A (no unload on net48) | `(run/query/eval (unload); generation N -> N+1); restored to the previous state.`; `PythonHost` still pyRevit |
| a3 preview (unload) | same impl marked `[HarnessPreview]`, sent to `/preview` | as a2 (likely N/A) | `(preview (unload); ...) restored ...`; option registered normally (slot is not a rail) |
| a4 unload (Accept, Re-run) | Accept that preview; then ribbon Re-run of the a2 impl | as a2 (likely N/A) | one `(unload; ...) restored ...` line per path; Accept result not turned into rail-tamper by the slot change |
| b1 | throwaway core: call `kernel.InvokePython` inside a `Dispatch` work item | instant `busy`, message exactly `InvokePython must not be called on the Revit UI thread` | same |
| b2 | throwaway core: call `InvokePython` from an `Idling` handler | instant `busy`, same message, no freeze | same |
| b3 | call `InvokePython` from `HandleRequest` (transport thread) with no host | `py-host-unavailable` "no Python host is registered" (NOT `busy`) | same |
| c | first pyRevit registration | `[ERR] ... SECURITY: Python host registered (generation 1): ...; the identity is self-asserted.` | same |
| d | pyRevit Reload | `SECURITY: Python host REPLACED ... same identity` and no slot-change line | same |

## Spec quality notes (re-audit)
- A2 is precise. It states its reasoning for leaving `DisposeBracketed` out of KernelServices, and the code bears that reasoning out (item 2). The spec section 7.4 greps were not extended for the unload pairs, but the source-pin tests do that job more strictly.
- The ~400-line cap is now 1301 insertions over nine files, most of them tests and doc comments. Recorded only.
- For the PM: the "deferred past the window" residual (R1) now covers more routes than the threat model's list: other contexts' `Unloading`, `AppDomain.AssemblyLoad`, finalizers that re-arm. Name them in the threat model, and decide in Phase 3 whether to add a work-item-level slot pair.