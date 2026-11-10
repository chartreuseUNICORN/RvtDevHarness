# WP-1.9b - Python kernel follow-up: host-slot check at every hot-loaded execution, UI-thread refusal, registry hardening, Revit-free invoke planner [sec]

Landing order: WP-1.6a, then WP-1.6b, both committed, THEN this WP. All anchors are quoted TEXT (never line numbers; HEAD 93f3d12 numbers shift). Regions WP-1.6a/1.6b change and this WP must not touch: `KernelServices.SubscribeAppEvents`, `NoOpRegistration`, the doc comment `Contract v3 stub: no event source is wired yet`, everything in `ShimApp.cs` (this WP does not edit `ShimApp.cs`, `CoreHost.cs`, `AppEventRelay.cs`, `HarnessCore.cs`, the unit csproj, `TestFakes.cs`). Security-tagged: goes to `security-executor`.

## 1. Objective
Close the open 1.5a/1.5c Python-kernel findings: bracket EVERY hot-loaded execution (run/query/eval, preview, Accept replay, ribbon Re-run) with a restore-or-clear host-slot check at the one common point (`CommandInvoker`), refuse `InvokePython` on the Revit UI thread, make registry records immutable and compare-and-swap, make the first Python host registration a SECURITY line, and pin the `InvokePython` pre-dispatch decisions with unit tests.

## 2. Plan items covered
Phase 1 item 6 (bridge) and item 12 (`InvokePython`), plan lines ~190-235; binding carry-forwards 1.5a C3(a)(b), 1.5c F1-F4, 1.5a F1/F4.

Findings map (audit id -> change -> test):
| Finding | Change | Test (mutant killed) |
|---|---|---|
| 1.5c F1 (replay and re-run unchecked) | `CaptureHostSlot`/`RestoreHostSlot` in `CommandInvoker.Invoke`, `.InvokePreview`, `.Replay`; KernelServices' own pair deleted | `RestoreHostSlot_*` (logic); wiring by grep 7.4 |
| 1.5c F2 (first registration INF) | `FirstRegistrationLine`, logged via `SafeError` | `FirstRegistrationLine_*` |
| 1.5c F3 (UI-thread caller freezes Revit) | `MarkLive` records the calling managed thread id; `PlanInvoke` refuses that id with `busy` | `PlanInvoke_OnUiThread_*`, `MarkLive_RecordsCallingThread` |
| 1.5c F4 M2 `keep = true` | `PlanInvoke` computes `Keep` | `PlanInvoke_Keep_*` |
| 1.5c F4 M10 second registry read | `PlanInvoke` takes a `readHost` func, calls it once; call site passes `plan.Host` | `PlanInvoke_ReadsHostExactlyOnce`; grep 7.4 |
| 1.5c F4 M8 (`MarkLive` on degraded startup) | NOT unit-testable without editing `ShimApp.cs` (7th file, and in flight): pinned by grep 7.4 only | grep |
| 1.5a F1 (mutable `Identity`) | `Registration` stores strings, `Identity` returns a fresh copy | `Registration_Identity_ReturnsFreshCopyEachRead` |
| 1.5a F4 / 1.5c N1/N2 (`ClearIf`, atomic restore) | `PythonHostRegistry.ClearIf`, `ReplaceIf`; post-swap re-check uses `ClearIf(result.Current)` | `ClearIf_*`, `ReplaceIf_*` |

Deferred, with reason:
- 1.5b F2 (`Merge` case-variant/envelope keys), F3 (verdict/finalize planner), F7 (host `Stack` cap), F8 (`txNames` cap): all live in `PySandboxDecision.cs`/`PySandbox.cs`/`PySandboxDecisionTests.cs` (disjoint from this set); adding them here exceeds the 6-file / ~400-line cap. Propose `WP-1.9d` with exactly those three files. 1.5b F2 is already neutralised on the wire by the `core.py` envelope (host keys nest under `data`), so it is not urgent; F3 is BINDING before Phase 3.
- 1.5c F5 (Protocol doc), N5 (`ok:false`/`data:null` from `core.py` as errors; Phase 3 `PyRouter`), N3 (`ShimLog.IsInitialized`), N4 (internal ctors): Protocol frozen / not this surface. 1.5c F2's `status` field and skill sentence: wrap-up docs WP.
- Binding before Phase 3, NOT this WP: 1.5b F1 (`DocumentCreated` tracking), 1.5b F4 residuals (a-d), and E1 (`PostCommand` reaching the harness's own ribbon commands; needs research and a human live probe H1-23).

## 3. Analog
`src\RvtDevHarness.Shim\RailSnapshot.cs` bracket usage in `CommandInvoker.Invoke` (`var rails = RailSnapshot.Capture();` ... `finally { tampered = RailSnapshot.RestoreIfChanged(rails, fullClassName); }`): capture once before hot-loaded code, restore in `finally`, never throw, SECURITY log. The host-slot check becomes a sibling of that bracket. Unit-test style: the existing `PythonBridgeTests` / `PythonHostRegistryTests` (reset in SetUp/TearDown).

## 4. Files (6)
| Path | New/modify | What changes |
|---|---|---|
| `src\RvtDevHarness.Shim\PythonHostRegistry.cs` | modify | immutable `Registration`; `ClearIf`; `ReplaceIf`; `FirstRegistrationLine` |
| `src\RvtDevHarness.Shim\PythonBridge.cs` | modify | first registration SECURITY; `ClearIf` in re-check; `UiThreadId`; `CaptureHostSlot`/`RestoreHostSlot`/`HostSlotChangedLine`; `PlanInvoke` + nested `InvokePlan` |
| `src\RvtDevHarness.Shim\CommandInvoker.cs` | modify | capture+restore host slot in `Invoke`, `InvokePreview`, `Replay` |
| `src\RvtDevHarness.Shim\KernelServices.cs` | modify | `InvokePython` uses `PlanInvoke`; delete `TryReadPythonHost`/`DropPythonHostIfChanged` and their 2 call-site pairs; doc sentence |
| `tests\RvtDevHarness.Tests.Unit\PythonHostRegistryTests.cs` | modify | registry tests (section 6) |
| `tests\RvtDevHarness.Tests.Unit\PythonBridgeTests.cs` | modify | bridge/planner/slot tests (section 6) |
Nothing else may be touched (no csproj: `PythonBridge.cs`, `PythonHostRegistry.cs`, `PySandboxDecision.cs` are already link-compiled). Construction sites: `new PythonHostRegistry(` only `PythonBridge.cs` (`private static readonly PythonHostRegistry _registry = new PythonHostRegistry();`) and `PythonHostRegistryTests.cs`; `new Registration(` only `PythonHostRegistry.Register`; `new KernelServices(` only `ShimApp.cs`. No constructor/factory signature changes and none resolves to a user location.

## 5. Prescribed changes

### 5.1 PythonHostRegistry.cs
1. `Registration` (hook: `/// <summary>One accepted registration. Immutable once built.</summary>`): ctor signature unchanged `internal Registration(Func<string,string,string,string> dispatch, PythonHostIdentity identity, long generation)`. Copy at construction: `_engine = identity.Engine ?? ""`, `_extensionPath = identity.ExtensionPath ?? ""`, `_registeredAtUtc = identity.RegisteredAtUtc` (private readonly fields). Replace the auto-property `internal PythonHostIdentity Identity { get; }` by `internal PythonHostIdentity Identity => new PythonHostIdentity { Engine = _engine, ExtensionPath = _extensionPath, RegisteredAtUtc = _registeredAtUtc };` (fresh object per read). Fix the comment: "Identity returns a fresh copy; mutating it changes nothing stored."
2. `internal bool ClearIf(Registration? expected)`: `lock (_sync) { if (expected == null || !ReferenceEquals(_current, expected)) return false; Interlocked.Exchange(ref _current, null); return true; }`.
3. `internal bool ReplaceIf(Registration? expected, Registration? replacement)`: `lock (_sync) { if (!ReferenceEquals(_current, expected)) return false; Interlocked.Exchange(ref _current, replacement); return true; }`. Does NOT touch `_lastGeneration` (generations stay unique and never reused).
4. `internal static string FirstRegistrationLine(Registration current)` returns `"SECURITY: Python host registered (generation " + current.Generation + "): '" + current.Identity.Engine + "|" + current.Identity.ExtensionPath + "'; the identity is self-asserted."` (fields already sanitised, so one physical line).

### 5.2 PythonBridge.cs
1. Hook `SafeInfo("Python host registered: '" + current.Identity.Engine + ...` -> `SafeError(PythonHostRegistry.FirstRegistrationLine(current));`. Delete the now-unused private `SafeInfo`.
2. Hook `_registry.Clear();` in `RegisterPythonHost` (inside `if (!IsLive)` after "A registration must not outlive its session") -> `_registry.ClearIf(result.Current);`. `MarkStopped`'s `_registry.Clear()` stays (grep 7.4).
3. UI thread (F3). Add `private static volatile int _uiThreadId;` and `internal static int UiThreadId => _uiThreadId;`. `MarkLive()` becomes `_uiThreadId = Environment.CurrentManagedThreadId; _live = true;` (the only caller, `ShimApp.OnStartup`, runs on Revit's main thread: it creates the `ExternalEvent` there, which Revit allows only in the API context; H1 confirms). `MarkStopped()` sets `_uiThreadId = 0` before `_live = false`. Signatures of `MarkLive()`/`MarkStopped()` unchanged (all test call sites keep compiling). Managed ids are >= 1, so 0 never matches. Update both doc comments.
4. Host-slot guard (all `internal static`, none throws):
   - `PythonHostRegistry.Registration? CaptureHostSlot()` : `try { return _registry.Current; } catch { return null; }` (null on failure = fail-closed direction).
   - `void RestoreHostSlot(PythonHostRegistry.Registration? before, string context)`:
     1. `after = _registry.Current`; `ReferenceEquals(before, after)` -> return (the normal case, silent).
     2. If `IsLive`: `restored = _registry.ReplaceIf(after, before)` (before null = clear). If `!IsLive`: `restored = _registry.ClearIf(after)` and never resurrect.
     3. If `restored` and `IsLive` is now false (MarkStopped raced): `_registry.Clear()` (same pattern as `RegisterPythonHost`).
     4. If the compare-and-swap failed (slot moved again concurrently): `_registry.Clear()` unconditionally, fail closed (availability only; a pyRevit Reload re-registers).
     5. `SafeError(HostSlotChangedLine(before, after, context, outcome))` where `outcome` is a constant word `"restored"`, `"cleared"`.
   - `string HostSlotChangedLine(PythonHostRegistry.Registration? before, PythonHostRegistry.Registration? after, string context, string outcome)` returns `"SECURITY: the Python host slot changed while hot-loaded code ran (" + context + "; generation " + G(before) + " -> " + G(after) + "); " + outcome + " to the previous state. Hot-loaded code has no reason to register a Python host."` with `G` = generation or `"none"` (InvariantCulture). Kernel values only, NEVER the identity.
   - try/catch around the whole of `RestoreHostSlot`; on exception `SafeError("RestoreHostSlot failed.")` and `_registry.Clear()`.
5. Planner (F4). Add nested `internal readonly struct InvokePlan { bool IsError; string? ErrorCode; string? ErrorMessage; PythonHostRegistry.Registration? Host; string Forwarded; bool Keep; }` and
   `internal static InvokePlan PlanInvoke(int currentThreadId, Func<PythonHostRegistry.Registration?> readHost, string? op, string? requestJson)`; rules in this order, first match wins, never throws (catch -> `IsError`, code `ErrorCodes.Exception`, message `"InvokePython planning failed"`):
   1. `!IsLive` -> `ErrorCodes.PyHostUnavailable`, `"the Python bridge is not live in this shim copy"`; `readHost` NOT called.
   2. `currentThreadId == UiThreadId` -> `ErrorCodes.Busy`, `"InvokePython must not be called on the Revit UI thread"`; `readHost` NOT called.
   3. `host = readHost()` ONCE; null -> `ErrorCodes.PyHostUnavailable`, `"no Python host is registered"`.
   4. `!PySandboxDecision.IsSafeOp(op)` -> `ErrorCodes.Exception`, `"invalid python op"` (op never echoed).
   5. `Forwarded = requestJson ?? string.Empty`; `Keep = PySandboxDecision.ParseKeep(Forwarded)`; `Host = host`.

### 5.3 CommandInvoker.cs (three identical-looking lines: locate by enclosing method)
In each of `Invoke`, `InvokePreview`, `Replay`: immediately after that method's `var rails = RailSnapshot.Capture();` add `var hostSlot = PythonBridge.CaptureHostSlot();`; immediately after that method's `tampered = RailSnapshot.RestoreIfChanged(rails, fullClassName);` inside the `finally`, add `PythonBridge.RestoreHostSlot(hostSlot, "<ctx>");` with ctx `"run/query/eval"`, `"preview"`, `"replay"`. Hooks: `Invoke`: comment "Both safety rails are read ONCE here"; `InvokePreview`: "Captured before anything from the hot-loaded assembly is constructed"; `Replay`: after `if (!TransactionGate.TryConsumeReplayPermit())` block (the permit is still consumed BEFORE the capture; do not move it). No other change; the type-based gate decision, preview refusal and tamper handling are untouched. This covers `KernelServices.InvokeHotLoaded`, `InvokePreview`, `PreviewDecisions` (Accept -> `CommandInvoker.Replay`) and `ReRunLastCommand` (`CommandInvoker.Invoke`) without editing the last two.

### 5.4 KernelServices.cs
1. Delete the call-site pairs: in `InvokeHotLoaded` the comment `// WP-1.5a carry-forward C3: hot-loaded code reaches PythonBridge.RegisterPythonHost with` + `var hostSlotRead = TryReadPythonHost(out var hostBefore);` and the `if (hostSlotRead) { DropPythonHostIfChanged(hostBefore, "run/query/eval"); }` block; in `InvokePreview` the comment `// WP-1.5a carry-forward C3, as in InvokeHotLoaded` + its `TryReadPythonHost` line and the `DropPythonHostIfChanged(hostBefore, "preview")` block. Keep `impl.Dispose()` handling and `alcLeaks = impl.AlcLeaksAfterDispose;` untouched.
2. Delete the two private methods from the doc comment `Reads the Python host slot before hot-loaded code runs` through the closing brace of `DropPythonHostIfChanged` (ends right before `private sealed class NoOpRegistration`; do not touch that class or anything after it).
3. `InvokePython` body (hook `public string InvokePython(string op, string requestJson, string? runId, long timeoutMs)`): replace rules 1-4 (the `PythonBridge.IsLive` check through `var keep = ...ParseKeep(forwarded);`) with
   `var plan = PythonBridge.PlanInvoke(Environment.CurrentManagedThreadId, () => PythonBridge.Registry.Current, op, requestJson); if (plan.IsError) { return PyError(plan.ErrorCode!, plan.ErrorMessage!, runId); } var host = plan.Host!;`
   keep `var id = "py-" + ...;` and change the Dispatch lambda to `app => PySandbox.Run(app, host, op, plan.Forwarded, runId, plan.Keep)`. `UnwrapPython`, `PyError`, the catch, `PythonHost` stay as they are (`PythonHost` already re-sanitises; harmless over the fresh copy).
4. Docs: in the class summary replace `(the single slot is then occupied and it answers <c>busy</c>; it` / `cannot deadlock)` with `(the single slot is then occupied and it answers <c>busy</c>); from the Revit UI thread outside a work item it is REFUSED with <c>busy</c> (a blocking wait there would freeze Revit for the whole timeout)`; same fix in the `InvokePython` summary sentence `the answer is <c>busy</c> (no deadlock).`

Error paths: `PlanInvoke`/`RestoreHostSlot`/`CaptureHostSlot` never throw; any failure is fail-closed (slot cleared, request refused).

## 6. Tests (NUnit, Revit-free, SetUp/TearDown reset as existing)
`PythonHostRegistryTests.cs` (use the existing `_registry` field):
- `Registration_Identity_ReturnsFreshCopyEachRead`: mutate `Identity.Engine`/`ExtensionPath`; a second read and `ReplacementLine` show the original. Red today: mutation sticks. (1.5a F1)
- `ClearIf_Matching_Clears_ReturnsTrue`; `ClearIf_OtherRegistration_LeavesSlot_ReturnsFalse`; `ClearIf_Null_ReturnsFalse`. (F4)
- `ReplaceIf_Matching_Swaps_AndNextGenerationIsNotReused`: register a(1), b(2); `ReplaceIf(b, a)` true, `Current` is `a`; next `Register` gets Generation 3.
- `ReplaceIf_Stale_ReturnsFalse_SlotUnchanged`; `ReplaceIf_NullReplacement_Clears`.
- `FirstRegistrationLine_IsSecurityPrefixed_OneLine`: hostile identity with CR/LF/U+2028 -> starts with `SECURITY:`, contains no `\r`, `\n`, U+2028, U+0085. (Kills "first registration logged as plain info".)
`PythonBridgeTests.cs`:
- `MarkLive_RecordsCallingThread_ResetClearsIt`: `UiThreadId == Environment.CurrentManagedThreadId` after `MarkLive()`; `0` after `ResetForTests()`.
- `PlanInvoke_NotLive_HostUnavailable_ReadHostNotCalled` (counter delegate = 0).
- `PlanInvoke_OnUiThread_RefusedBusy_ConstantMessage_ReadHostNotCalled`: pass `UiThreadId`; code `ErrorCodes.Busy`; message exactly the constant. (F3)
- `PlanInvoke_OtherThread_Allowed`: pass `UiThreadId + 1`.
- `PlanInvoke_NoHost_HostUnavailable`; `PlanInvoke_ReadsHostExactlyOnce_AndReturnsThatInstance` (counter = 1, `plan.Host` same instance). (M10)
- `PlanInvoke_BadOp_ConstantMessage_NoEcho`: op `"core.py.X\nopmark"`, `"A"`, 65 chars, null -> message `invalid python op`, does not contain `opmark`.
- `PlanInvoke_Keep_TrueOnlyForTxKeep`: `{"tx":"keep"}` true; `{}`, null, `""`, `garbage`, `{"tx":"KEEP"}`, `{"tx":1}` false. (M2)
- `PlanInvoke_Forwarded_IsExactRequest_NullBecomesEmpty`.
- `RestoreHostSlot_Unchanged_NoOp` (same object stays, nothing cleared).
- `RestoreHostSlot_ReplacedByOther_RestoresPrevious`: live, register A, capture, register B directly via `PythonBridge.Registry.Register(...)`, `RestoreHostSlot(captured,"t")` -> `Current` is A (same instance).
- `RestoreHostSlot_FirstRegistrationByOther_ClearsSlot` (before null).
- `RestoreHostSlot_NotLive_NeverResurrects`: capture A, `MarkStopped`, `RestoreHostSlot(A,"t")` -> `Current` null.
- `HostSlotChangedLine_SecurityPrefixed_KernelValuesOnly`: starts `SECURITY:`, contains `generation 1 -> 2`, `none` for null, contains neither engine nor path of a registration with marker text.
- Existing `PublicSurface_IsExactlyTheFiveMembers` must stay green (all additions internal).
Red proof: before the change the new tests do not compile (missing members); the engineer must also show `Registration_Identity_ReturnsFreshCopyEachRead` failing against a copy of the old getter (invert the assertion, no stash).
Not unit-testable (listed for the human): the three `CommandInvoker` brackets and the `KernelServices` call site -> grep 7.4 plus H1.

## 7. Verification (repo root `C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness`)
1. Baseline then after: `pwsh -File C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\run-unit-tests.ps1` -> `Failed: 0`; after = baseline + the new tests.
2. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj -c "Debug R24" -p:SkipAddinDeploy=true` and `-c "Debug R25" -p:SkipAddinDeploy=true` -> 0 Warning(s), 0 Error(s).
3. `dotnet build ...\src\RvtDevHarness.Core\RvtDevHarness.Core.csproj -c "Debug R24"` / `-c "Debug R25"`; `...\tests\RvtDevHarness.Tests.Revit\RvtDevHarness.Tests.Revit.csproj -c "Debug R24"` -> clean.
4. Greps (pwsh `Select-String`, counts): `CommandInvoker.cs`: `PythonBridge\.CaptureHostSlot\(\)` = 3, `PythonBridge\.RestoreHostSlot\(hostSlot,` = 3, `RailSnapshot\.Capture\(\)` unchanged = 3. `KernelServices.cs`: `TryReadPythonHost|DropPythonHostIfChanged` = 0; `PythonBridge\.PlanInvoke\(` = 1; `PySandbox\.Run\(app, host, op, plan\.Forwarded, runId, plan\.Keep\)` = 1; `ParseKeep` = 0; `PythonBridge\.Registry\.Current` = 2 (the planner lambda and `PythonHost`). `PythonBridge.cs`: `SafeInfo` = 0; `_registry\.Clear\(\)` = 1 inside `MarkStopped` plus the ones in `RestoreHostSlot` (read: none in `RegisterPythonHost`); `_registry\.ClearIf\(result\.Current\)` = 1; `FirstRegistrationLine` = 1. `ShimApp.cs` (read-only check of M8): `_eventHandler == null \|\| _externalEvent == null` = 1 and `PythonBridge\.MarkLive\(\)` = 1, the first before the second. `git diff --stat` limited to the 6 Files-table paths is the whole change; `Select-String` for `InternalsVisibleTo|TaskDialog|MessageBox` over `src\RvtDevHarness.Shim\*.cs` shows no new hit.
5. After WP-1.6a/1.6b merge: full unit suite `Failed: 0`.
H1 (human, Revit 2024 net48 and 2025 net8, after shim reinstall with Revit closed): (a) with the gate open, run a C# eval that registers a host via public reflection, then Accept-replay a preview impl that does the same, then Re-run last of the same: each yields `SECURITY: the Python host slot changed ... restored` and `PythonHost` still the pyRevit one; (b) a throwaway core calling `kernel.InvokePython` from `Start` (autoload) returns `busy` instantly and Revit does not freeze (proves `UiThreadId` is the UI thread; if it is not, the refusal never fires and this WP is not accepted); (c) first pyRevit registration shows a `SECURITY: Python host registered` line.

## 8. Boundaries
Do NOT change: Protocol (Version 2, ContractVersion 3 frozen); shim csproj (no PackageReference, no `InternalsVisibleTo`); no dialog; `PySandbox.cs`, `PySandboxDecision.cs`, `RailSnapshot.cs`, `TransactionGate.cs`, `SaveSyncGuard*.cs`, `HarnessEventHandler.cs`, `RequestDispatcher.cs`, `ShimApp.cs`, `PreviewDecisions.cs`, `ReRunLastCommand.cs`. `PySandbox.Run` keeps exactly one call site (`KernelServices.InvokePython`); the Python gate decision stays in `PySandboxDecision.Decide`; nothing here opens the gate, lifts the guard or issues a permit; the slot check is not a decision input for any rail. CLAUDE.md rails, verbatim: "The decision is made on the loaded TYPE in `CommandInvoker.Invoke`, never on the request's op string." / "No protocol path to open it." / "only the human ribbon button \"Allow Save/Sync\" lifts it for the session" / "the kernel brackets every core `Start`/`Stop` and every UI-thread work item with `RailSnapshot`" / "Loopback only" (untouched) / "Preview sandbox + replay permit ... No protocol path issues a permit or opens the gate for a replay." The Accept permit is still consumed before the capture in `Replay`.
Threat model (entry -> variant -> rule):
- Hot-loaded impl registers/clears a host through PUBLIC reflection (`AppDomain.GetAssemblies()` -> `PythonBridge.RegisterPythonHost`), via: /run, /query, /eval (`Invoke`, incl. `QuerySandbox`), /preview (`InvokePreview`), human Accept (`Replay`), human ribbon Re-run (`Invoke`) -> 5.3 restore-or-clear + SECURITY line. Via NonPublic reflection (`Registry.Register`) -> same check (it compares the slot, not the route).
- Impl defers the registration past the window (Idling, other thread, `PostCommand`) -> out of window, logged as a registration (`SECURITY:` first/replacement line), residual shared with `RailSnapshot`.
- Same-identity replacement ("self-asserted") -> still logged SECURITY; identity is never a decision input.
- Registration racing `MarkStopped`/restore -> `ClearIf`/`ReplaceIf` are CAS under `_sync`, `IsLive` re-checked after; no resurrection.
- `InvokePython` caller on the UI thread, inside or outside a work item -> `busy`, no wait. Caller from a transport thread -> unchanged. Second shim copy -> `IsLive` false, refused.
- Hostile op / request JSON -> `invalid python op` constant; `keep` only from the exact forwarded string.
Concurrent siblings: WP-1.6a/1.6b files (listed in the header) are committed before this starts; an unexpected diff there is not this WP's. No `git stash/reset/checkout --/clean`; retry once on MSB3027/MSB3021.

## 9. Done
1. `git diff --stat` over the 6 Files-table paths is the whole change; section 7.2-7.3 clean; 7.1 `Failed: 0` with the section-6 tests present and passing.
2. Section 7.4 grep counts hold exactly (the text prescribed in 5.x satisfies each).
3. Every row of the findings map has its test or grep; deferrals are as in section 2.
4. Report states: CommandInvoker/KernelServices wiring is grep+H1 only; H1 steps (a)-(c) for the human; the open question that `MarkLive` runs on Revit's UI thread (H1 b).
5. Design-doc live-verification log extended by the human after H1.

## 10. Research gaps
UNVERIFIED: that `IExternalApplication.OnStartup` (hence `PythonBridge.MarkLive`) runs on the same managed thread as later UI-thread callbacks (Idling, `ExternalEvent.Execute`). Repo evidence only: `ShimApp.OnStartup` calls `ExternalEvent.Create`, which needs the API context. Confirm by H1 (b); a researcher can send a one-line Revit note first. All other members are BCL (`Environment.CurrentManagedThreadId`, `volatile`, `lock`, `Interlocked`) already used in the repo.

## Amendment A1 (orchestrator, 2026-11-10): seventh file, Tests.Revit link-compile items

The engineer found that `tests\RvtDevHarness.Tests.Revit\RvtDevHarness.Tests.Revit.csproj` link-compiles
`CommandInvoker.cs` but not its new dependencies, so the prescribed `CommandInvoker.cs` change breaks that build
(`error CS0103: The name 'PythonBridge' does not exist in the current context`, 6 sites). The file table gains a
seventh file:

| `tests\RvtDevHarness.Tests.Revit\RvtDevHarness.Tests.Revit.csproj` | modify | three `Compile Include` link items after the `PendingChangeStore.cs` link |

```xml
<Compile Include="..\..\src\RvtDevHarness.Shim\PythonBridge.cs" Link="Shim\PythonBridge.cs" />
<Compile Include="..\..\src\RvtDevHarness.Shim\PythonHostRegistry.cs" Link="Shim\PythonHostRegistry.cs" />
<Compile Include="..\..\src\RvtDevHarness.Shim\PySandboxDecision.cs" Link="Shim\PySandboxDecision.cs" />
```

This follows the csproj's existing "CommandInvoker's dependencies come along" convention. No PackageReference and
no InternalsVisibleTo. The `partial`-hook alternative is rejected: a missing implementation would compile the slot
check away (fail open). The ~400-line cap is exceeded (763 lines, mostly tests and doc comments); accepted.
Done criterion added: Tests.Revit `Debug R24` builds with 0 warnings and 0 errors.


## Amendment A2 (orchestrator, 2026-11-10): audit F1 fix, unload inside the host-slot check

The first audit failed on F1: the host-slot check closed before the hot-loaded impl was disposed, and on net8 the
unload runs impl code (`Unloading`, finalizers). Fix, by `security-executor`:

- Files table gains `src\RvtDevHarness.Shim\RailSnapshot.cs` (two slot lines in `DisposeBracketed`, context
  `"unload"`) and the new `tests\RvtDevHarness.Tests.Unit\ImplUnloadHostSlotTests.cs`. Nine files in total.
- `KernelServices` wraps its two impl disposes in the host-slot pair only (contexts `"run/query/eval (unload)"`
  and `"preview (unload)"`), NOT in `DisposeBracketed`: an inner rail bracket there would restore and acknowledge
  an unload-time rail tamper before the outer `HarnessEventHandler` bracket sees it, so
  `PendingChangeState.Store.MarkTamper()` would never run for a preview. The re-audit must judge this choice.
- Accept replay and ribbon Re-run already dispose through `DisposeBracketed`; unchanged files.
- F3 and F4 are pinned by new tests (real-thread `busy` test, call-site source pin, SECURITY-level log tests via a
  test-only reflection helper on `ShimLog`'s private fields; no production seam).
- Not in scope: F2 (H1 rows b1-b3 replace H1 (b)), F5, F6, N1-N7; the core's own unload (`CoreHost`) has no
  host-slot pair and is recorded as a residual.
- Done: five builds 0 errors; unit suite 0 failed (implementer: 2452 total in-tree).