# WP-1.4e - close WP-1.4c audit F3, F4 (+ residual 8 wording): non-public rail surface, impl unload inside the rail bracket on Accept and Re-run [sec]

Runs AFTER WP-1.4d is merged (see WP-1.4d "Split note"): it uses `RailTamper.ToErrorParts` and `RailTamper.IsReport`, and edits the same `RailSnapshot.cs` / `RailSnapshotTests.cs`. Source of truth: HEAD bbc43db plus WP-1.4d.

## 1. Objective
Hot-loaded code can no longer reach the rail-restore and replay-permit members through public-only reflection, and a rail change made while an impl is unloaded (`AssemblyLoadContext.Unloading`, finalizers) on the Accept and ribbon Re-run paths is reverted, logged as SECURITY, and reported.

## 2. Plan items covered
Phase 1 items 7 and 11 (rails not reachable/defeatable by hot-loaded code); WP-1.4c audit F3 (priority carry-forward), F4, F7-second-half and spec residual 8 (the false "Nothing was accepted." text), F8 not addressed.

## 3. Analog
`src\RvtDevHarness.Shim\TransactionGate.cs:47` `internal static void Open()` and `SaveSyncGuardState.Set` (`SaveSyncGuardState.cs:28`): rail members already `internal` because the unit/Revit test projects link-compile the sources (no InternalsVisibleTo). Bracket shape: `CommandInvoker.Replay` try/finally (`CommandInvoker.cs:337-353`).

## 4. Files (5; no csproj; no new constructor or factory, so no `new Type(` sites)
| Path | New/modify | What changes |
|---|---|---|
| `src\RvtDevHarness.Shim\RailSnapshot.cs` | modify | `RailState`, `RailSnapshot` and their members `internal`; new `internal static bool DisposeBracketed(IDisposable?, string)`; doc sentence |
| `src\RvtDevHarness.Shim\TransactionGate.cs` | modify | `Close`, `IssueReplayPermit`, `TryConsumeReplayPermit`, `RevokeReplayPermit` -> `internal` |
| `src\RvtDevHarness.Shim\PreviewDecisions.cs` | modify | Accept: unload inside the bracket; `Resolve` wording at :338 |
| `src\RvtDevHarness.Shim\ReRunLastCommand.cs` | modify | Re-run: replace `using var` by a bracketed unload |
| `tests\RvtDevHarness.Tests.Unit\RailSnapshotTests.cs` | modify | visibility tests + `DisposeBracketed` tests |
Callers that must still compile (all verified by grep at HEAD; all are same-assembly or link-compiled, so NO edit is needed): `CommandInvoker.cs:107,166,248,269,329,337,352`; `HarnessEventHandler.cs:119,120,135,143`; `CoreHost.cs:472,479,491,571,584`; `PreviewDecisions.cs:238,294,296`; `CloseTransactionGateCommand.cs:20` (`TransactionGate.Close()`); `RailSnapshot.cs:182` (`RevokeReplayPermit`), `TransactionGate.cs:62`; tests: `RailSnapshotTests.cs` (25 uses), `TransactionGateTests.cs` (29 uses, link-compiled `Tests.Unit.csproj:112`), Tests.Revit `DogfoodTests.cs:51` (`TransactionGate.Close()`, `Tests.Revit.csproj:66,75` link-compile). Both shim TFMs, Tests.Unit and Tests.Revit therefore see the members as same-assembly `internal`. No public signature mentions `RailState` (grep), so no inconsistent-accessibility error.

## 5. Prescribed changes

### 5.1 `RailSnapshot.cs` (visibility, F3)
- `:11` `public readonly struct RailState` -> `internal readonly struct RailState`; `:13` ctor `public` -> `internal`; the four property getters (`GateEpoch :22, GateOpen :25, SaveGuardActive :28, ReplayPermitPending :31`) `public` -> `internal`.
- `:87` `public static class RailSnapshot` -> `internal static class RailSnapshot`; `Capture` (`:103`) and `RestoreIfChanged` (`:117`) `public` -> `internal`. `TamperCount`/`SecurityLineCount` are already internal.
- WHY the members change too, not just the types: reflection ignores type visibility. `asm.GetType("RvtDevHarness.Shim.RailSnapshot")` finds an internal type by name, and a `public` method on it is found by default (public-only) binding flags and can be invoked. Only an `internal` member hides it from public-only lookups.
- Doc: append to the F5 sentence added by WP-1.4d (RESIDUAL RISK paragraph): " `RailSnapshot`, `RailState` and the replay-permit members are `internal`, which removes the public-reflection route only; NonPublic reflection can still reach them."
- Add inside `RailSnapshot` (placement: after `RestoreIfChanged`, before `SafeError`):
```
/// Disposes (unloads) a hot-loaded impl INSIDE a rail bracket. Impl code can run during the unload
/// (AssemblyLoadContext.Unloading on net8, finalizers after GC.WaitForPendingFinalizers) after the invoke
/// bracket has already restored the rails. Never throws. Returns true when a rail change was reverted.
internal static bool DisposeBracketed(IDisposable? target, string label)
```
Rules: (1) `var rails = Capture();` (2) `var changed = false;` `try { target?.Dispose(); } catch (Exception ex) { SafeError("disposing '" + name + "' failed.", ex); } finally { changed = RestoreIfChanged(rails, label); }` where `name = string.IsNullOrEmpty(label) ? "(unknown)" : label`. (3) return `changed`. The message passed to `SafeError` must NOT start with "SECURITY:" (it is an ordinary failure, not counted). `RestoreIfChanged` never throws, so the method never throws. A null target captures/compares and returns false.

### 5.2 `TransactionGate.cs`
`:59` `public static void Close()`, `:116` `public static void IssueReplayPermit()`, `:126` `public static bool TryConsumeReplayPermit()`, `:139` `public static void RevokeReplayPermit(string reason)`: change `public` -> `internal`; bodies untouched. Keep public: `IsOpen` (:28), `Epoch` (:39), `ReplayPermitPending` (:109) (read-only diagnostics, grant nothing) and the class itself. Update the `Close` summary (:54-58) by adding "internal: hygiene, not a boundary against NonPublic reflection." (comment only otherwise).

### 5.3 `PreviewDecisions.cs` - Accept (F4) and wording
Hook lines: declarations `:216-219` (`InvokeOutcome? outcome = null; LoadedImpl? impl = null; var permitIssued = false;`), dispose `:279-286`, result `:307`, wording `:338`.
1. After `:218` add `var unloadTampered = false;`.
2. Replace the dispose `try` (`:279-286`, `impl?.Dispose();` and its catch) by `unloadTampered = RailSnapshot.DisposeBracketed(impl, option.ClassName + " (unload)");` (no try/catch needed: it never throws). The leftover-permit block (`:288-304`) stays AFTER it, unchanged.
3. Replace `:307` `var result = outcome ?? InvokeOutcome.Error(ErrorCodes.Exception, "the replay produced no outcome");` by that line followed by:
```
if (unloadTampered)
{
    var parts = RailTamper.ToErrorParts(option.ClassName, result.Success, result.Message, result.Stack);
    result = InvokeOutcome.Error(RailTamper.ErrorCode, parts.Message, parts.Stack, result.Stamp);
}
```
(`result` is declared `var`; it must stay assignable - it is.) A tampered unload therefore turns even a successful replay into the `exception`/`rail-tamper:` outcome.
4. What the human sees: `Resolve` (:331-342) already maps `!succeeded` to `PendingChangeStates.Rejected` with `divergence = "replay failed: " + Describe(outcome)` and logs via `PreviewRibbon.SafeError`; the options bar / `status` shows Rejected with the `rail-tamper:` text, `rvtharness logs` has the SECURITY lines from `RestoreIfChanged`. No dialog.
5. Wording (`:338`): replace `message = "Accept failed: " + divergence + " Nothing was accepted.";` by
```
message = "Accept failed: " + divergence + (RailTamper.IsReport(outcome.Message)
    ? " The rails were tampered with; the change MAY HAVE BEEN APPLIED - inspect the model."
    : " Nothing was accepted.");
```
`IsReport` is prefix-based and an impl can forge it, but the only effect is the more cautious wording, a fail-safe direction. This also fixes the same false text for a tamper inside `Replay` (WP-1.4c path 6). The store state stays `Rejected` (no new state; Protocol untouched), stated as a residual.

### 5.4 `ReRunLastCommand.cs` (:60-72)
Hook: `using var loaded = ImplLoader.Load(assemblyPath, (m, ex) => ShimLog.Error(m, ex));` (:60) and `var outcome = CommandInvoker.Invoke(...)` (:61). `using var` disposes at scope end, i.e. after the `return` expressions, outside any bracket. Replace :60-61 by:
```
var loaded = ImplLoader.Load(assemblyPath, (m, ex) => ShimLog.Error(m, ex));
InvokeOutcome outcome;
bool unloadTampered;
try
{
    outcome = CommandInvoker.Invoke(loaded.LoadedAssembly, fullClassName, commandData.Application, commandData);
}
finally
{
    unloadTampered = RailSnapshot.DisposeBracketed(loaded, fullClassName + " (unload)");
}
```
(`loaded.LoadedAssembly` is read before the dispose clears it, as today; `Invoke` never throws, and if it did the finally still disposes.) Then, immediately before `if (outcome.Success)` (:63) add:
```
if (unloadTampered)
{
    var parts = RailTamper.ToErrorParts(fullClassName, outcome.Success, outcome.Message, outcome.Stack);
    message = "[" + RailTamper.ErrorCode + "] " + parts.Message;
    ShimLog.Error($"ReRunLastCommand: {fullClassName} failed: {message}");
    return Result.Failed;
}
```
Human sees: Revit's own failed-command surface with that message (existing behaviour for a failed Re-run, no shim dialog) plus the SECURITY lines and this log line. Behaviour change to note: a dispose exception used to propagate to the outer catch (:74); it is now logged by `DisposeBracketed` and the Re-run result stands.

## 6. Tests (`RailSnapshotTests.cs`; add `using System.Reflection;`; counters as DELTAS; SetUp/TearDown defaults of `RailSnapshotTests`)
Red order (hard gate): first add `DisposeBracketed` as a stub `=> false` that does not dispose; run; the names marked RED fail (visibility tests fail at HEAD because the members are public); then implement and go green.
Fixture `RailSnapshotTests` (+5), helper `private sealed class ActionDisposable : IDisposable` (runs an `Action` in `Dispose`):
- `DisposeBracketed_TamperDuringDispose_IsRevertedAndReported`: gate closed; dispose action calls `TransactionGate.Open()`; returns true, gate closed afterwards, `TamperCount` +1, `SecurityLineCount` +2. [RED]
- `DisposeBracketed_Clean_ReturnsFalseAndDisposesOnce`: counts dispose calls == 1, returns false, line delta 0.
- `DisposeBracketed_DisposeThrows_DoesNotThrowAndReturnsFalse`: dispose throws `InvalidOperationException`; no exception escapes; false. [RED: stub never disposes so the call-count assertion fails]
- `DisposeBracketed_TamperThenThrow_StillReports`: action opens the gate then throws; returns true, gate closed. [RED]
- `DisposeBracketed_NullTarget_ReturnsFalse`.
Fixture `RailSurfaceVisibilityTests` (new, pure; `BindingFlags.Public | Static | Instance | DeclaredOnly` unless stated):
- `RailSnapshot_AndRailState_AreNotPublic`: `typeof(RailSnapshot).IsPublic` and `typeof(RailState).IsPublic` false; `typeof(RailSnapshot).GetMethods(public flags)` has no method named `Capture` or `RestoreIfChanged` or `DisposeBracketed`; `typeof(RailState).GetConstructors(BindingFlags.Public | BindingFlags.Instance)` empty. [RED]
- `TransactionGate_PermitAndCloseMembers_AreNotPublic`: `typeof(TransactionGate).GetMethod(n, Public|Static)` is null for `Close`, `IssueReplayPermit`, `TryConsumeReplayPermit`, `RevokeReplayPermit`, `Open`, `RestoreGateState`; and non-null (still public) for the getters `get_IsOpen`, `get_Epoch`, `get_ReplayPermitPending`. [RED]
Total new: 7 tests. The wiring in `PreviewDecisions.cs`/`ReRunLastCommand.cs` is Revit-bound and not unit-testable; pinned by the structural greps in section 7 and H1; say so in the report.

## 7. Verification (repo root `C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness`)
1. Baseline before edits (after WP-1.4d): `pwsh -File C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\run-unit-tests.ps1` -> `Failed: 0`; record N0.
2. Red run, then green (section 6).
3. `dotnet build ...\src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj -c "Debug R24" -p:SkipAddinDeploy=true` and `-c "Debug R25"` -> 0 Warning(s), 0 Error(s) (this proves every caller compiles on both TFMs).
4. `dotnet build ...\src\RvtDevHarness.Core\RvtDevHarness.Core.csproj -c "Debug R24"`, `-c "Debug R25"`; `...\src\RvtDevHarness.Mcp\RvtDevHarness.Mcp.csproj -c Debug`; `...\src\RvtDevHarness.Cli\RvtDevHarness.Cli.csproj` -> clean.
5. `pwsh -File ...\scripts\run-unit-tests.ps1` -> `Failed: 0`, `Passed: N0 + 7`.
6. `dotnet build ...\tests\RvtDevHarness.Tests.Revit\RvtDevHarness.Tests.Revit.csproj -c "Debug R24"` -> clean (links `TransactionGate` + `RailSnapshot`; `DogfoodTests.cs:51`).
7. Structural (pwsh `Select-String`): in `src\RvtDevHarness.Shim\TransactionGate.cs` pattern `public static (void|bool) (Close|IssueReplayPermit|TryConsumeReplayPermit|RevokeReplayPermit)` -> 0; in `RailSnapshot.cs` pattern `public (static|readonly)` -> 0 for `RailState`/`RailSnapshot` declarations and `public static bool RestoreIfChanged|public static RailState Capture` -> 0; `PreviewDecisions.cs` pattern `impl\?\.Dispose\(\)` -> 0 and `DisposeBracketed\(` -> 1; `ReRunLastCommand.cs` pattern `using var loaded` -> 0 and `DisposeBracketed\(` -> 1; `PreviewDecisions.cs` pattern `Nothing was accepted` -> 1 (inside the conditional); `git diff --name-only` limited to the Files table shows exactly the 5 paths; no `InternalsVisibleTo|TaskDialog|MessageBox|PackageReference` added.
Retry once on MSB3027/MSB3021. H1 (human, Revit 2025 net8): an impl subscribes `AssemblyLoadContext.Unloading` to call NonPublic `TransactionGate.Open()`: (a) via `run` it is caught by the existing outer bracket (WP-1.4d); (b) via the human Accept of a preview-marked impl: the gate is closed afterwards, `rvtharness logs` shows 2 SECURITY lines, status shows Rejected with `rail-tamper:` and the "MAY HAVE BEEN APPLIED" text; (c) via ribbon Re-run: Revit shows the failed command with `[exception] rail-tamper: ...`, gate closed. (d) Ordinary Accept/Re-run unchanged. On Revit 2024 (net48) unload runs no impl code: (b)/(c) show only the unchanged happy path. Extend the design-doc live-verification log.

## 8. Boundaries
Do NOT change: files outside section 4; Protocol/`ErrorCodes`/`ExitCodes`/`PendingChangeStates`; Core; csproj; any SECURITY log literal (`RestoreIfChanged` body untouched); no `InternalsVisibleTo`, PackageReference, dialog; no new way to open the gate, lift the guard or issue a permit (this WP only REMOVES public entry points). CLAUDE.md rails in scope (verbatim): "No protocol path issues a permit or opens the gate for a replay."; "only a human's **Accept** ... one-shot replay permit, issued only by that human decision, consumed by `CommandInvoker.Replay`"; "the `RvtDevHarness.Shim` assembly stays unresolvable from hot-loaded code"; "No dialogs (`TaskDialog`/`MessageBox`) anywhere in shim code"; zero-dependency shim. Security-executor files: `PreviewDecisions`, `TransactionGate`, `RailSnapshot` area.
What F3 does and does NOT stop: stops public-only reflection (`GetMethod(name)`, `GetMethods()`, `GetConstructors()` with default flags) and any compile-time reference from another assembly, including an epoch-free gate opener/guard lifter via a forged public `RestoreIfChanged`, and public permit issue/consume/revoke. Does NOT stop reflection with `BindingFlags.NonPublic`, which still reaches `TransactionGate.Open()`, `RestoreGateState(true)`, `SaveSyncGuardState.Set`, `SaveSyncGuard.Allow()`, the internal `RailSnapshot.RestoreIfChanged` with a forged `RailState`, and private fields. The real barrier to that is that both loaders refuse to resolve `RvtDevHarness.Shim` for hot-loaded code; code that finds the loaded assembly via `AppDomain.GetAssemblies` is the residual.
Threat model (entry point -> rule): public-only reflection on `RailSnapshot`/`RailState`/permit members -> 5.1/5.2, tests `...AreNotPublic`; NonPublic reflection -> residual above; Accept replay unload (impl `Unloading`/finalizers) -> 5.3; ribbon Re-run unload -> 5.4; `run`/`query`/`eval`/`preview` unload -> already inside `HarnessEventHandler` outer bracket (`KernelServices.cs:165,290` dispose within the work item); core impl dispose at `CoreHost.Shutdown` (`CoreHost.cs:320`) and `DisposeQuietly` (`:651-655`) -> NOT covered (trusted core, shutdown/swap; stated residual). Path/case variants do not apply (no path input); type-name variants unchanged (decision on resolved type).
Residuals: (1) NonPublic reflection (above). (2) A `Rejected` store state for a replay that may have committed (no new state without a Protocol change). (3) A tamper from a finalizer that runs AFTER `DisposeBracketed` returns (GC is not synchronised after `WaitForPendingFinalizers`) is undetected: the class doc's RESIDUAL RISK already names deferred callbacks. (4) F8 (Re-run has no `IsBusy` refusal) not changed.
Concurrent siblings: WP-1.2/1.3 files (`Cli\HttpTransport.cs`, `Cli\PipeClient.cs`, `Shim\PipeServer.cs`, `Shim\ShimApp.cs`, `Cli\SessionToken.cs`, unit csproj, `PipeClientTests.cs`, `PipeServerAuthTests.cs`, `SessionTokenTests.cs`) are not shared; WP-1.4d must already be merged. No `git stash`/`reset`/`checkout --`/`clean`.

## 9. Done
1. Only the 5 Files-table paths changed by this WP (`git diff --stat -- <5 paths>`).
2. All builds in 7.3-7.6 clean; unit suite green at N0 + 7; red names recorded.
3. All 7.7 structural checks give the stated counts.
4. The `RailSnapshotTests` visibility tests exist and pass; `DisposeBracketed` tests pass.
5. The report states the "does and does not stop" paragraph and residuals 1-4 verbatim in substance.

## 10. Research gaps
none. `AssemblyLoadContext.Unloading` timing is probe-evidenced in the WP-1.4c audit (probe p2), not prescribed code. `BindingFlags` members in the tests are plain BCL reflection (`System.Reflection`); the engineer must confirm `using System.Reflection;` compiles in the net8 unit project (no exotic API).
Open questions for the orchestrator: none blocking. Optional: cover `CoreHost.Shutdown` core dispose and give Re-run the `IsBusy` refusal (F8) in a later WP.

> **Amendment A1 (orchestrator, 2026-11-09, from the WP-1.4d audit, findings F2 and F3) - adds to the text above; same file set.**
> - F2: in `RailTamper` (`RailSnapshot.cs`) the impl-supplied prior message quoted after `The run also failed:` is sanitised before quoting: every char below U+0020 (CR and LF included) and U+007F becomes one space, and the result is cut to at most 500 chars with `...` appended when cut. The kernel's own text is unchanged. Add a private/internal pure helper for it and unit tests: a CRLF + fake-paragraph input comes out on one line; a 1 MB input is cut to 503 chars; null and empty are unchanged; a short clean message is unchanged byte for byte.
> - F3: reword the RESIDUAL RISK sentence added by WP-1.4d so it is true after this WP: `RestoreIfChanged`/`RailState` are non-public from this WP on (reachable only by NonPublic reflection), and a direct write to the gate's open flag IS detected by the bracket (state compare) while an epoch-free opener is what the epoch alone would miss. Use `<c>` tags, not backticks.
> - Optional test row from F4: `ShouldReplaceResponse(true, false, false, "rail-tamper: x")` is true.

## Amendment A2 (orchestrator, 2026-11-10, from audit WP-1.4e F1/F4/F7)

The audit failed this WP on F1: `SaveSyncGuard.Attach`, `Detach` and `Restore` are `public static` on a
public type, and `Detach` ignores its argument, so public-only reflection can unhook the Save/Sync cancel
handlers without `SaveSyncGuardState.IsActive` changing (undetected by `RailSnapshot`).

1. Files table gains `src\RvtDevHarness.Shim\SaveSyncGuard.cs`: make `Attach`, `Detach` and `Restore`
   `internal` (all callers are in the shim assembly: `ShimApp.cs`, `AllowSaveAndSyncCommand.cs`). Comment:
   hygiene, not a boundary against NonPublic reflection. No behaviour change. Structural check: the regex
   `public static \w+ (Attach|Detach|Restore)\(` has 0 matches in `SaveSyncGuard.cs`.
2. F4: in `PreviewDecisions.cs` the leftover-replay-permit revoke runs BEFORE `RailSnapshot.DisposeBracketed`
   of the loaded impl, so unload code never sees an armed permit. Wording and outcomes otherwise unchanged.
3. F7: reword the `PreviewDecisions.cs` comment that says loading runs the module initializer; loading
   (`LoadFromStream`/`LoadFile`) runs no impl code.
4. H1(b) correction (F3): after an unload tamper `status` shows `state=rejected`,
   `lastResolved.state=discarded-tamper`, divergence null; the `rail-tamper:` text is in the shim log only.
   Keeping the divergence in `PendingChangeStore.Resolve` is a follow-up, not this WP.
