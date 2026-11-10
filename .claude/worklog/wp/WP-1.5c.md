# WP-1.5c - wire it: `KernelServices.InvokePython` / `PythonHost` and bridge liveness in `ShimApp` [sec]

Prerequisites (landing order): WP-1.5a and WP-1.5b committed; WP-1.7 committed (`WorkItem.RunId` capture via `RunScope`, so the dispatched Python item is log-tagged with the caller's run id for free); WP-1.8b committed (it edits `ShimApp.RouteRequest`; this WP edits `ShimApp.OnStartup`/`OnShutdown` only, but the file must not be in flight in two WPs). Anchors are quoted TEXT, never line numbers (line numbers are HEAD bbc43db and shift). Split note: see WP-1.5a.

## 1. Objective
Replace the two contract-v3 stubs in `KernelServices` with the real path (registry lookup -> the ONE dispatcher/ExternalEvent -> `PySandbox.Run` -> the host's merged JSON, or `py-host-unavailable`), and mark the bridge live only when the kernel is up.

## 2. Plan items covered
Phase 1 item 12 bullets "`InvokePython` marshals onto the one ExternalEvent and runs the delegate inside `PySandbox`" and "If no host is registered, or the host throws a stale-delegate error ... it returns `PyHostUnavailable`" (plan lines 234-235), item 6 "refuses everything if `IsLive` is false" (the setting half), plan line 190 (`IHarnessKernel.InvokePython`, already in the contract: `HarnessContract.cs:281`). WP-1.1 audit carry-forward (`InvokePython` never throws, never logs `requestJson`; real `SubscribeAppEvents` is WP-1.6, NOT here).

## 3. Analog
`KernelServices.InvokeHotLoaded` / `InvokePreview` (`KernelServices.cs:124-203`, `:226-404`): a kernel method that is called by Core from a transport thread, funnels through `_dispatcher.Dispatch` (`:87-92`), never throws, converts every failure to a protocol error, and logs through `SafeError`.

## 4. Files (2; no constructor or factory signature changes: `KernelServices(RequestDispatcher, string, int)` is unchanged, its one construction site is `ShimApp.cs` `_kernel = new KernelServices(_dispatcher, revitVersion, _pid);` and there is none in tests; no csproj, no tests file)
| Path | New/modify | What changes |
|---|---|---|
| `src\RvtDevHarness.Shim\KernelServices.cs` | modify | real `InvokePython`, real `PythonHost`, class-doc sentences |
| `src\RvtDevHarness.Shim\ShimApp.cs` | modify | `PythonBridge.MarkLive()` after the kernel is built; `PythonBridge.MarkStopped()` first in `OnShutdown` |
Not touched: `PythonBridge.cs`, `PySandbox.cs`, `HarnessEventHandler.cs`, `RequestDispatcher.cs`, `CoreHost.cs`, Protocol, Core, `SubscribeAppEvents` (still the no-op stub: WP-1.6).

## 5. Prescribed changes

### 5.1 `KernelServices.cs`
Hook: the block beginning `/// Contract v3 stub: no Python host can register yet, so every call answers` through `public PythonHostIdentity? PythonHost => null;` (`:549-563`, quoted at the top of this item). Replace the two stubs by:
```
public string InvokePython(string op, string requestJson, string? runId, long timeoutMs);
public PythonHostIdentity? PythonHost { get; }
private static string PyError(string code, string message, string? runId, string? stack = null);
private static string UnwrapPython(PipeResponse? response, string? runId);
```
Rules for `InvokePython` (whole body in try/catch; the catch calls `SafeError("KernelServices.InvokePython failed.", ex)` and returns `PyError(ErrorCodes.Exception, ex.Message, runId, ex.ToString())`; it never throws and NEVER logs `requestJson`, the response or the op text beyond the dispatcher's label):
1. `!PythonBridge.IsLive` -> `PyError(ErrorCodes.PyHostUnavailable, "the Python bridge is not live in this shim copy", runId)`.
2. `var host = PythonBridge.Registry.Current;` read ONCE; `null` -> `PyError(ErrorCodes.PyHostUnavailable, "no Python host is registered", runId)` (the exact existing stub message and code, `KernelServices.cs:557-558`).
3. `!PySandboxDecision.IsSafeOp(op)` -> `PyError(ErrorCodes.Exception, "invalid python op", runId)` (constant text; the client's op is not echoed).
4. `var keep = PySandboxDecision.ParseKeep(requestJson);` (null/garbage -> false -> rollback).
5. `var id = "py-" + Guid.NewGuid().ToString("N").Substring(0, 8);` and
   `var response = _dispatcher.Dispatch("py:" + op, id, timeoutMs, app => PySandbox.Run(app, host, op, requestJson ?? string.Empty, runId, keep), null);` (the `Func<UIApplication, PipeResponse>` overload, `RequestDispatcher.cs:63-68`). This is the ONE work-item slot and the ONE ExternalEvent; the work runs inside the `HarnessEventHandler.Execute` `RailSnapshot` bracket. `timeoutMs` is clamped by the dispatcher (`RequestDispatcher.cs:85`). `Busy`/`Timeout`/`Denied` (degraded startup) come back as `ErrorResponse`s and are returned unchanged in code.
6. `return UnwrapPython(response, runId);`
`UnwrapPython`: `CoreResultResponse r` -> `r.Data` (the host's merged JSON, a plain string); `ErrorResponse e` -> `if (string.IsNullOrEmpty(e.RunId)) e.RunId = runId; e.Id = string.Empty; return e.Encode();` (the outer tamper override already copies `RunId`, WP-1.4d `ShapeResponse`; this keeps it for dispatcher-made errors); null or any other type -> `PyError(ErrorCodes.Exception, "the Python run produced no usable response", runId)`. `PyError` = `new ErrorResponse { Code = code, Message = message, Stack = stack, RunId = runId }.Encode()`.
`PythonHost`: `var r = PythonBridge.Registry.Current; return r == null ? null : new PythonHostIdentity { ExtensionPath = r.Identity.ExtensionPath, Engine = r.Identity.Engine, RegisteredAtUtc = r.Identity.RegisteredAtUtc };` (a COPY: the public setters on `PythonHostIdentity` must not let Core mutate the registry's record).
Doc edits (comment only): in the class summary sentence "Every member is safe to call from a transport thread except <see cref=\"InvokeHotLoaded\"/>" add "`InvokePython` must also be called from a TRANSPORT thread, never from inside a `Dispatch` work item (the single slot is then occupied and it answers `busy`, it cannot deadlock); `InvokePreview` and `ClearPendingChange` keep the work-item rule"; add one sentence that the Python gate decision is `PySandbox`'s, made from kernel state, and that this class offers no way to open the gate or lift the guard for Python either.

### 5.2 `ShimApp.cs` (anchors by text)
1. Immediately after `_kernel = new KernelServices(_dispatcher, revitVersion, _pid);` add, with a comment "the bridge accepts registrations only from this live kernel (a second copy of the shim assembly never reaches this line)": `PythonBridge.MarkLive();`. It is inside the existing OnStartup try; `MarkLive` does not throw.
2. In `OnShutdown`, as the FIRST statement (before the `try { PreviewOptionsBar.Detach(); }` block that follows the comment "Change preview first, and before logging is torn down"): `try { PythonBridge.MarkStopped(); } catch (Exception ex) { ShimLog.Error("Failed to stop the Python bridge.", ex); }` (stops accepting registrations and drops the delegate: a registration must not outlive its session).

## 6. Tests
No new unit test is reachable: `KernelServices.cs` and `ShimApp.cs` are Revit-bound and not link-compiled; the pure parts are tested in 1.5a/1.5b. Say so in the report; do not claim unit coverage. Red proof = structural, before the edit: `Select-String -Path ...\KernelServices.cs -Pattern 'PythonBridge'` -> 0 hits and `-Pattern 'PythonHost => null'` -> 1 hit; after: `PythonHost => null` -> 0 and `PythonBridge` -> >= 2.

## 7. Verification (repo root `C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness`; no `git stash/reset/checkout --/clean`; retry once on MSB3027/MSB3021)
1. Baseline `pwsh -File C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\run-unit-tests.ps1` -> `Failed: 0` (N0); unchanged after.
2. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj -c "Debug R24" -p:SkipAddinDeploy=true` and `-c "Debug R25" -p:SkipAddinDeploy=true` -> 0 Warning(s), 0 Error(s).
3. `dotnet build ...\src\RvtDevHarness.Core\RvtDevHarness.Core.csproj -c "Debug R24"` / `-c "Debug R25"`; `...\src\RvtDevHarness.Mcp\RvtDevHarness.Mcp.csproj -c Debug`; `...\src\RvtDevHarness.Cli\RvtDevHarness.Cli.csproj`; `...\tests\RvtDevHarness.Tests.Revit\RvtDevHarness.Tests.Revit.csproj -c "Debug R24"` -> clean.
4. Structural (pwsh `Select-String`): `KernelServices.cs -Pattern 'PythonHost => null'` -> 0; `-Pattern '_dispatcher\.Dispatch\("py:"'` -> 1; `-Pattern 'PySandbox\.Run\('` -> 1; any `ShimLog`/`SafeError`/`SafeLog` call whose arguments mention `requestJson` -> 0 (read the matches); `ShimApp.cs -Pattern 'PythonBridge\.MarkLive\(\)'` -> 1 and `'PythonBridge\.MarkStopped\(\)'` -> 1; `Select-String -Path ...\src\RvtDevHarness.Shim\*.cs -Pattern 'InternalsVisibleTo|TaskDialog|MessageBox'` -> no new hit; `git diff` limited to the 2 Files-table paths shows nothing else.
5. Full-suite check after merge with the sibling WPs: `pwsh -File ...\scripts\run-unit-tests.ps1` -> `Failed: 0`.

## 8. Boundaries
Do NOT change: any file outside section 4; Protocol (`IHarnessKernel.InvokePython`/`PythonHost`, `ErrorCodes.PyHostUnavailable`, `ExitCodes.PyHostUnavailable = 11` already exist, `ContractVersion` stays 3); `SubscribeAppEvents`; no PackageReference, no dialog. CLAUDE.md rails in scope, verbatim: "the kernel brackets every core `Start`/`Stop` and every UI-thread work item with `RailSnapshot`" / "Put new request handling and features in Core, not the shim" (routing/shaping of `core.py.*` is Phase 3 `PyRouter`; this WP adds no op and no route) / "The decision is made on the loaded TYPE in `CommandInvoker.Invoke`, never on the request's op string" (for Python the decision is `PySandboxDecision.Decide` from kernel state; the op string is a label and is shape-checked, never read by the decision) / "No protocol path opens the gate".
Threat model (entry -> variant -> rule): entry = Core calling `IHarnessKernel.InvokePython` (a Core handler on a transport thread; the Core is inside the trust boundary, the Python it triggers is NOT). Variants: no host / not live (5.1.1-2, `py-host-unavailable`, exit 11); hostile op (`core.py.x`, spaces, 65 chars, upper case) -> `invalid python op`; hostile `requestJson` (`tx` odd, huge, deep) -> rollback default, `Parse` failure caught; called from inside a work item -> `busy`, no deadlock; concurrent second call -> `busy` (single slot); client timeout -> dispatcher `Abandoned` semantics (a started run is not cancelled, its response is lost: plan line 562); host replaced mid-call -> the call keeps the delegate it read; host throws/stale -> `PySandbox` rolls back and answers `py-host-unavailable`; tamper -> `rail-tamper:` error; run id/log-forging -> `RunScope.Sanitize` (WP-1.7) and no `requestJson` logging; `status` visibility = `PythonHost` copy (nothing on the wire yet: `PingResultResponse` is not changed; Phase 2/3 reads `IHarnessKernel.PythonHost` from Core).
Residuals: all of WP-1.5b section 8, plus: a second shim copy never gets live, so on such a machine Python simply sees "no Python host registered"; `InvokePython` has no caller until Phase 3, so the end-to-end path is unexercised live in Phase 1 (open question 1 in the report); the `identity` string convention `engine|extensionPath` (WP-1.5a 5.1.2) is binding on Phase 2.
Concurrent siblings: none in these 2 files if landed after 1.7/1.8b; an unexpected diff in `ShimApp.cs` outside the two anchors is a sibling's.

## 9. Done
1. `git diff --stat` over the 2 Files-table paths is the whole change.
2. Section-7 builds clean on both TFMs; unit suite `Failed: 0`; structural greps as stated.
3. `InvokePython` has the six rules of 5.1 in that order and no `requestJson` in any log call; `PythonHost` returns a copy.
4. Report states: no unit coverage possible here (structural + H1 only), the residual list, and the open questions.
5. H1 (human, Revit 2024 net48 + one Revit 2025; Phase-1-reachable part): after restart, from a pyRevit console `clr.AddReference("RvtDevHarness.Shim")` then `from RvtDevHarness.Shim import PythonBridge`: `PythonBridge.IsLive` is True (plan spike 1); `PythonBridge.GateIsOpen` False and `GuardIsArmed` True with the ribbon untouched; `PythonBridge.RegisterPythonHost(lambda op, req, run: "{}", "IronPython|C:\\test")` returns True and `rvtharness logs` shows the registration line; registering again logs a `SECURITY: Python host REPLACED` line with "same identity"; `rvtharness status` shows no new field (expected). The full matrix of WP-1.5b section 9.5 runs once a caller exists (Phase 3 `PyRouter` or a throwaway core build calling `kernel.InvokePython`). Extend the design-doc live-verification log.

## 10. Research gaps
none new beyond WP-1.5b G1-G5 and WP-1.5a's Phase 2 marshalling note. Only repo-used members: `RequestDispatcher.Dispatch` (`RequestDispatcher.cs:63`), `ErrorResponse.Encode/RunId/Id` (`KernelServices.cs:554-560`, `Messages.cs:706-711`), `CoreResultResponse.Data` (`Messages.cs:431`), `Guid.NewGuid().ToString("N")` (BCL).
