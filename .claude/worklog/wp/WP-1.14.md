# WP-1.14 - Dispatch refuses the Revit UI thread; Protocol doc comment for InvokePython [sec]

Branch `feat/kernel-hardening-1.5`. Security-tagged: `RequestDispatcher` is on the CLAUDE.md `security-executor` list. Anchors are quoted TEXT with `path:line` at the current tree. Audit source: `.claude\worklog\audits\WP-1.6b.md` F1 (the `Dispatch` half; the `InvokePython` half landed in WP-1.9b); design `docs\agent-loop-design.md` §8.2 (line 367).

## 1. Objective
Make `RequestDispatcher.Dispatch` refuse immediately with `busy` when called on the recorded Revit UI thread (so a Phase 3 app-event sink cannot freeze Revit for the clamped timeout), and correct the Protocol doc comment on `InvokePython`.

## 2. Plan items covered
Phase 1.5 WP-1.14 (`execution-strategy.md`): 1.6b F1 (`Dispatch` half), design §8.2 (comment only; `ContractVersion` stays 3, no member changes).

## 3. Analog
`src\RvtDevHarness.Shim\PythonBridge.cs` `PlanInvoke` (UI-thread rule) with its tests `tests\RvtDevHarness.Tests.Unit\PythonBridgeTests.cs` (`MarkLive` on a dedicated thread, real-thread assertions at `:575-617`): the refusal reuses exactly that detection (`PythonBridge.UiThreadId`, recorded by `MarkLive` on the thread that runs `ShimApp.OnStartup`), compared against `Environment.CurrentManagedThreadId`.

Existing refusal to reuse (quoted):
- `PythonBridge.cs:325-328`: `if (currentThreadId == UiThreadId) { return InvokePlan.Error(ErrorCodes.Busy, "InvokePython must not be called on the Revit UI thread"); }`
- `KernelServices.cs:620` (call site): `var plan = PythonBridge.PlanInvoke(Environment.CurrentManagedThreadId, () => PythonBridge.Registry.Current, op, requestJson);`
- `PythonBridge.cs:116`: `internal static int UiThreadId => _uiThreadId;` (0 when not live; managed ids are >= 1, so 0 never matches).

## 4. Files
| Path | New/modify | What changes |
|---|---|---|
| `src\RvtDevHarness.Shim\RequestDispatcher.cs` | modify | `Dispatch` refuses on the UI thread before claiming the slot |
| `src\RvtDevHarness.Shim\PythonBridge.cs` | modify | ADDED to the orchestrator's set: one Revit-free `internal static` helper + one `internal const`, so the refusal is unit-testable (`RequestDispatcher.cs` uses `UIApplication`/`ExternalEvent` and cannot be link-compiled into the unit project). Disjoint from WP-1.11a and WP-1.13 |
| `src\RvtDevHarness.Protocol\HarnessContract.cs` | modify | doc comment only, `IHarnessKernel.InvokePython` (`:277-280`) |
| `tests\RvtDevHarness.Tests.Unit\RequestDispatcherUiThreadTests.cs` | new | tests in section 6 (no `RequestDispatcher` test class exists; the SDK-style unit csproj globs new `.cs` files, so no csproj edit; the engineer confirms by the Total increasing) |
Nothing else may be touched. Construction sites: `new RequestDispatcher(` only `ShimApp.cs:149` (signature unchanged, untouched). No constructor/factory is added; nothing resolves to a user location.

## 5. Prescribed changes

### 5.1 PythonBridge.cs (hook: after `PlanInvoke`'s region, before `private static void SafeError(string message)`)
Add (both `internal`, Revit-free, no logging, no new field):
- `internal const string DispatchUiThreadRefusal = "Dispatch must not be called on the Revit UI thread";`
- `internal static ErrorResponse? RefuseDispatchOnUiThread(int currentThreadId, string? requestId)`:
  1. `currentThreadId == UiThreadId` (read once into a local) -> return `new ErrorResponse { Id = requestId, Code = ErrorCodes.Busy, Message = DispatchUiThreadRefusal }` (same `ErrorResponse` fields `RequestDispatcher` already sets; `Id` is the string the dispatcher passes today).
  2. Otherwise `null` (not live => `UiThreadId` is 0 => never matches; no liveness check needed or wanted: `PlanInvoke` rule 1 is about the Python host, not the dispatcher).
  3. Never throws; message constant, never echoes input. `using RvtDevHarness.Protocol;` is already present. Public surface unchanged (the existing `PublicSurface_IsExactlyTheFiveMembers` test stays green: all additions are `internal`).

### 5.2 RequestDispatcher.cs
Hook: directly after the null-work guard (`if (work == null) { throw new ArgumentNullException(nameof(work)); }`, `RequestDispatcher.cs:70-73`) and BEFORE `if (_eventHandler == null || _externalEvent == null)` (`:75`) insert:
```
var uiRefusal = PythonBridge.RefuseDispatchOnUiThread(Environment.CurrentManagedThreadId, requestId);
if (uiRefusal != null)
{
    return uiRefusal;
}
```
Rules: (1) this runs on every `Dispatch` entry, before `new WorkItem(`, before `_eventHandler.TryClaim(`, before `_externalEvent.Raise()`, so nothing is claimed and nothing can wait; (2) the first argument is literally `Environment.CurrentManagedThreadId` (NOT `PythonBridge.UiThreadId`, which would refuse every caller); (3) the response carries `requestId` and `ErrorCodes.Busy`, the same shape as the slot-occupied refusal (`Code = ErrorCodes.Busy`, `Id = requestId`); (4) `onQueued` is not invoked; (5) add one sentence to the class summary "Threading" paragraph and to the `Dispatch` `<summary>`: "Called on the Revit UI thread (recorded by `PythonBridge.MarkLive`) it is refused with `busy` at once: a blocking wait there would hold the thread the ExternalEvent needs, for the whole clamped timeout." No other change in the file; the wait, abandonment and slot-release logic is untouched.
Behavioural note (verified by reading, listed callers): `Dispatch` has three callers, all on transport threads: `KernelServices.cs:98` (`kernel.Dispatch`, from Core `RunHandler`/`PreviewHandler`), `KernelServices.cs:632` (`InvokePython`, already refused earlier on the UI thread by `PlanInvoke`) and `ShimApp.cs:725` (`core-reload`). A work item running on the UI thread that calls `kernel.Dispatch` already got `busy` from the occupied slot; it now gets the same code with a UI-thread message. No legitimate caller changes.

### 5.3 HarnessContract.cs (comment only)
Replace the summary at `HarnessContract.cs:277-280`:
```
/// Forwards a request to the registered Python host and returns the host's RESPONSE JSON. Never
/// throws: any failure (including no host registered) comes back as an <see cref="ErrorResponse"/> JSON.
```
with
```
/// Forwards a request to the registered Python host and returns JSON that is either an
/// <see cref="ErrorResponse"/> or a <see cref="CoreResultResponse"/> (the host's keys sit under the result's
/// <c>Data</c>). Never throws: any failure (including no host registered, or a call on the Revit UI thread,
/// which is refused with <c>busy</c>) comes back as an <see cref="ErrorResponse"/> JSON.
```
Only comment lines change: the member line `string InvokePython(string op, string requestJson, string? runId, long timeoutMs);` (`:281`), `ContractVersion` (stays 3) and every other line are byte-identical.

## 6. Tests (`RequestDispatcherUiThreadTests.cs`, NUnit, namespace `RvtDevHarness.Tests.Unit`, `[TestFixture]`; SetUp and TearDown call `PythonBridge.ResetForTests()` as `PythonBridgeTests` does)
Red case for the file: before the change `RefuseDispatchOnUiThread` does not exist (does not compile); the engineer also shows each test failing by inverting its assertion (or against a copy of the old code; never stash).
- `Refuse_OnTheRecordedUiThread_IsBusy_ConstantMessage_CarriesId`: start a dedicated thread that calls `PythonBridge.MarkLive()` and then `RefuseDispatchOnUiThread(Environment.CurrentManagedThreadId, "req-1")` (signal/wait with `ManualResetEventSlim` and a 30 s timeout, exactly the pattern at `PythonBridgeTests.cs:575-617`): result is non-null, `Code == ErrorCodes.Busy`, `Message == PythonBridge.DispatchUiThreadRefusal`, `Id == "req-1"`.
- `Refuse_OnTheTestThread_WhenAnotherThreadIsTheUiThread_ReturnsNull` (kills "compare to the wrong id" and "always refuse"): after the UI thread above marked live, the test thread (and a third `Thread`) get `null`.
- `Refuse_NotLive_ReturnsNull_ForAnyThread`: after `ResetForTests()`, `RefuseDispatchOnUiThread(Environment.CurrentManagedThreadId, "r")` and `(0, "r")` and `(1, "r")` are `null` (`UiThreadId` is 0 and never matches a real id; also asserts the helper never refuses a not-live copy, e.g. the Tests.Revit copy).
- `Refuse_AfterMarkStopped_ReturnsNull`: `MarkLive()` on the test thread -> refused; `MarkStopped()` -> `null`.
- `Refuse_NullRequestId_StillRefuses_NoThrow`.
- Source pins (use `RepoSource.ReadShim("RequestDispatcher.cs")`; `RepoSource` is in `ImplUnloadHostSlotTests.cs`): `PythonBridge\.RefuseDispatchOnUiThread\(Environment\.CurrentManagedThreadId, requestId\)` count == 1; `PythonBridge\.UiThreadId` count == 0 in `RequestDispatcher.cs` (kills "pass the recorded id: always busy"); the call's index is lower than the index of `new WorkItem(`, `TryClaim(`, `.Raise()` and `.Wait(` (kills "refusal after the claim/wait"); `\.Wait\(` count == 1 and `onQueued\?\.Invoke\(\)` count == 1 (unchanged).
- `HarnessContract_InvokePythonDoc_NamesBothResponseTypes`: read `Path.Combine(RepoSource.ShimDir, "..", "RvtDevHarness.Protocol", "HarnessContract.cs")`; contains `an <see cref="ErrorResponse"/> or a <see cref="CoreResultResponse"/>` ... split over the two comment lines, so assert with the regex `either an\s*///\s*<see cref="ErrorResponse"/> or a <see cref="CoreResultResponse"/>`... exact form: the engineer writes the pin against the text of 5.3 (count == 1) and asserts `returns the host's RESPONSE JSON` count == 0, `ContractVersion = 3` still matches `ContractVersion\s*=\s*3` count == 1, and `string InvokePython\(string op, string requestJson, string\? runId, long timeoutMs\);` count == 1.
- Existing `PythonBridgeTests` (incl. `PublicSurface_IsExactlyTheFiveMembers`) and all `PlanInvoke_*` tests stay green and unedited.
Not unit-testable (Revit-bound; listed for the human, H1 row b1/b2 of the 1.9b audit plus new b4): a work item or an `Idling` handler calling `kernel.Dispatch` gets an instant `busy` with the message `Dispatch must not be called on the Revit UI thread`, no freeze; a transport-thread caller is NOT refused.

## 7. Verification (repo root `C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness`; pwsh)
1. Baseline BEFORE editing: `pwsh -File C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\run-unit-tests.ps1` -> `Failed: 0`; record Total. After: `Failed: 0`, Total = baseline + the new tests. Repeat runs: `dotnet test C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\tests\RvtDevHarness.Tests.Unit -c Debug --no-build --filter "FullyQualifiedName~RequestDispatcherUiThreadTests|FullyQualifiedName~PythonBridgeTests"`.
2. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj -c "Debug R24" -p:SkipAddinDeploy=true` and `-c "Debug R25" -p:SkipAddinDeploy=true` -> `0 Warning(s)`, `0 Error(s)`.
3. `dotnet build ...\src\RvtDevHarness.Core\RvtDevHarness.Core.csproj -c "Debug R24"` and `-c "Debug R25"` (Core references Protocol); `dotnet build ...\src\RvtDevHarness.Mcp\RvtDevHarness.Mcp.csproj -c Debug`; `dotnet build ...\src\RvtDevHarness.Cli\RvtDevHarness.Cli.csproj -c Debug`; `dotnet build ...\tests\RvtDevHarness.Tests.Revit\RvtDevHarness.Tests.Revit.csproj -c "Debug R24"` -> clean (it links `PythonBridge.cs`).
4. Greps (`Select-String`, counts): `RequestDispatcher.cs` `RefuseDispatchOnUiThread\(Environment\.CurrentManagedThreadId, requestId\)` = 1, `PythonBridge\.UiThreadId` = 0; `PythonBridge.cs` `RefuseDispatchOnUiThread` = 1 (definition), `DispatchUiThreadRefusal` = 2, `Autodesk\.Revit` = 0; `HarnessContract.cs` `ContractVersion` line unchanged (`git diff` of that file shows only `///` lines changed); shim `*.cs` `TaskDialog|MessageBox|InternalsVisibleTo` no new hit.
Engineer boilerplate: never `git stash`, `git reset`, `git checkout --` or `git clean` (siblings share the tree); retry a build once on MSB3027/MSB3021 (file in use) before reporting; use `--no-build` for repeat test runs.

## 8. Boundaries
Do NOT change: `ContractVersion` (3) or any Protocol member, `ErrorCodes`, `HarnessEventHandler.cs`, `KernelServices.cs`, `PlanInvoke` (its message and rules stay), `ShimApp.cs`, `AppEventRevitSource.cs`, `SaveSyncGuard.cs`, the ribbon commands, any csproj, `PythonBridge`'s public surface (five members) or `MarkLive`/`MarkStopped` bodies. The refusal is not a permission input and opens nothing.
Rails in scope, verbatim from CLAUDE.md: "The decision is made on the loaded TYPE in `CommandInvoker.Invoke`, never on the request's op string." / "There is no protocol path to open it." / "Loopback only: the shim's HTTP listener binds `http://127.0.0.1:<port>/` and nothing else." / "**Trust boundary (design §19.4):** ... By design, core code runs **unbracketed** on transport threads (`HandleRequest`, `DescribeStatus`)". `RequestDispatcher.Dispatch` stays "the ONE dispatch path from a transport thread onto the Revit UI thread": no second queue or raise path is added. Also "Protocol ... Additive changes only ... never renumber `ExitCodes`": this edit is comment-only.
Threat model (entry -> variant -> rule):
- `RequestDispatcher.Dispatch`, every caller: Core `kernel.Dispatch` from `HandleRequest` (transport thread) -> allowed; `InvokePython` -> `PlanInvoke` UI rule first, then this rule on the same thread id; `core-reload` (`ShimApp.cs:725`) -> allowed; a work item already on the UI thread (hot-loaded impl, Core `Start`, `ShimApp.OnStartup` autoload) -> refused `busy` (before it was an occupied-slot `busy` or, with a free slot and a nested raise, a UI-thread wait); an `Idling`/`DocumentChanged` sink in Core calling `kernel.Dispatch` -> refused instantly; a ribbon command click (UI thread) calling it -> refused (none do today; the ribbon commands use `PreviewDecisionEvent`, not `Dispatch`).
- Pipe and HTTP transports (`PipeServer`, `HttpServer`) -> run on their own threads, never the recorded id; unchanged. A second shim copy (`Tests.Revit` link, `clr.AddReference`) -> `UiThreadId` 0 -> never refuses; it has no `RequestDispatcher` instance anyway.
- Detection source: `MarkLive` records the thread of `ShimApp.OnStartup` (unverified equal to the thread Idling/ExternalEvent callbacks run on: carried from 1.9b audit F2; failure mode is fail-open to today's behaviour, never a rail bypass). Op label/request id are never inputs; the message is a constant.
Concurrent siblings (disjoint): WP-1.11a (`PySandboxDecision.cs`, `PySandbox.cs`, `PySandboxDecisionTests.cs`) and WP-1.13 (`PythonHostRegistry.cs`, `PythonHostRegistryTests.cs`). An unexpected diff or build failure in those is a sibling mid-edit: wait and rebuild, do not edit it. WP-1.10 (`HarnessEventHandler.cs`, ribbon commands) and WP-1.15 (`AppEventRelay`, `CoreHost`) are later and not concurrent.

## 9. Done
1. `git diff --stat` over the four Files-table paths is the whole change; `HarnessContract.cs` diff contains only `///` lines.
2. Section 7.1-7.3 clean (`Failed: 0`; builds 0 errors; Tests.Revit builds).
3. Section 7.4 greps hold; every section-6 test exists and each was shown red against the old code (or by inverted assertion).
4. The report states: the `Dispatch` wiring is pinned by grep and source pins only (Revit-bound), the added `PythonBridge.cs` file and why, and the H1 rows for the human (instant `busy` from a work item and from `Idling`; transport thread not refused).
5. Design-doc live-verification log is extended by the human after H1 (WP-1.16 owns the doc text).

## 10. Research gaps
none new. Carried and UNVERIFIED (from 1.9b audit F2, not blocking): that the thread of `IExternalApplication.OnStartup` is the thread on which `Idling`/`ExternalEvent.Execute` callbacks run; resolved by the H1 rows b1/b2, and a wrong id only fails open to today's behaviour.
