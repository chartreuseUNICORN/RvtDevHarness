# WP-1.10 - Human-only ribbon commands refuse a run-posted invocation [sec]  (split: 1.10a then 1.10b)

Branch `feat/kernel-hardening-1.5`. Security-tagged: `HarnessEventHandler`, `PreviewDecisions`, `CommandInvoker`-adjacent code is on the CLAUDE.md `security-executor` list. Anchors are quoted TEXT with `path:line` at the current tree. Sources: design `docs\agent-loop-design.md` §8.1 E1; live D12.23 (2026-11-16, R24 + R25); `.claude\worklog\research\RS-14-revit-api-phase15.md` §2-§3.

Why split: the full set is 9 files (HumanCommandContext, HarnessEventHandler, CommandInvoker, unit csproj, 2 test files, Open, Allow, PreviewDecisions), over the 6-file rule. Boundary: **1.10a = the Revit-free decision + the "harness activity ended" stamps (no behaviour change, nothing refuses yet; builds and tests green on its own). 1.10b = the three refusing call sites + pins; needs 1.10a merged first (sequential, not concurrent).**

## 1. Objective
A human-only ribbon command that raises privilege (Open Gate, Allow Save/Sync, Accept) refuses, with a SECURITY log line and no state change, when it was posted by a run (harness activity ended < 3000 ms ago, a harness request is queued, no real user input since the last harness activity, or `commandData` is null).

## 2. Plan items covered
Phase 1.5 WP-1.10 (`execution-strategy.md:236`): §8.1 E1, fixture finding (b), P14-4 (null `commandData`, not observable by test, enforced by rule 1).

## 3. Analog
`src\RvtDevHarness.Shim\PythonBridge.cs` (Revit-free kernel static with `internal` test seams, `ResetForTests()`, and its `tests\RvtDevHarness.Tests.Unit\PythonBridgeTests.cs`); WP-1.14 (`.claude\worklog\wp\WP-1.14.md`) is the precedent for a Revit-free helper that makes a Revit-bound call site unit-testable plus source pins on the call site. SECURITY wording follows `RailSnapshot.cs:150` (`SafeError("SECURITY: ...")`).

## Design decisions (binding on the engineer; reasoning kept short)
- **What distinguishes a post from a click.** Nothing in `ExternalCommandData` or the journal (live fact, RS-14 §3). So the guard uses harness-side facts: (1) a stamp of when harness-run code last finished, (2) the single work-item slot, (3) real user input via Win32 `GetLastInputInfo`.
- **"In flight" collapses to two facts.** A Revit command cannot execute while a UI-thread work item runs (one UI thread), so a command can only see (a) a queued item (`HarnessEventHandlerState.Handler?.IsBusy`, `HarnessEventHandler.cs:93`) or (b) a recently ended one. No in-flight depth counter (a missed decrement would lock the human out of the gate). Only END stamps are recorded.
- **Where to stamp (not RailSnapshot).** `RailSnapshot.Capture/RestoreIfChanged` also run for every Idling delivery per registered sink (`AppEventRelay.cs:271,309`, including `called=false` idle ticks); stamping there would keep the window open forever and lock the human out. Stamp only where untrusted (hot-loaded or Python) code finishes: `HarnessEventHandler.Execute`'s `finally` (every run/query/eval/preview/Python/core-reload work item) and the three `CommandInvoker` brackets (`Invoke` `:167`, `InvokePreview` `:269`, `Replay` `:354`), which also cover Accept replay, ribbon Re-run and ribbon Prev/Next (they do not pass through the handler). Core `Start/Stop` and core app-event sinks are harness code inside the trust boundary (CLAUDE.md "Trust boundary") and are not stamped; the residual is stated in section 8.
- **N = 3000 ms.** Measured post-to-run delay was 37 ms (R25) and 89 ms (R24): 33x margin over the worst, so a busy UI loop still lands inside. Cost: a human click within 3 s of a run's end is refused (SECURITY line says why; click again). Humans act on exit-8 / preview output in well over 3 s. A constant, not a setting.
- **Input rule (included).** A posted command runs from the idle loop with no preceding input. Rule: the last system input tick must be strictly AFTER the last harness-activity tick. It catches a delayed post that outlives the 3 s window (e.g. an impl-owned `Idling` handler) whenever the user is idle. It is NOT a boundary: in-process code can synthesise input (`SendInput`) or post while the user is moving the mouse. It is defence in depth, fail-open when unavailable (P/Invoke failure -> skip the rule, log INFO once). Zero-dependency rule: `user32.dll` via `DllImport` is OS, not a PackageReference or a copied assembly; the shim csproj is untouched. Cost: journal playback / UIA-driven clicks (no hardware input) are refused; none exist in the harness tests.
- **Refusal result = `Result.Cancelled`** (`...\revit-api\references\2024\Autodesk.Revit.UI.md:1092`; repo uses it for refusals: `AcceptChangeCommand.cs:38`, `PreviewDecisions.cs:61`). `Result.Failed` (`:1093`) would make Revit show its own error dialog with `message`; `ToggleMcpServerCommand.cs:21-23` documents the same reason for returning Succeeded. No `TaskDialog`/`MessageBox`.
- **Which commands refuse** (from `ShimApp.cs:842-866`): REFUSE Open Gate (raises privilege), Allow Save/Sync in the Allow direction only (`SaveSyncGuard.Active == true` at entry; re-arm lowers privilege and stays unguarded), Accept (issues the replay permit; guarded in `PreviewDecisions.Accept` so the ribbon button AND the options bar share one guard). DO NOT guard: Close Gate and Reject (only lower privilege: worst case a nuisance, never a rail opening), Prev/Next (run the option class in the always-rolled-back `PreviewSandbox`; no privilege), Re-run (goes through `CommandInvoker.Invoke`: same type-based gate and `QuerySandbox` as `run`, so it grants nothing a `run` does not), MCP Server toggle (its class doc, `ToggleMcpServerCommand.cs:15-17`: starting it grants no authority).
- **Options bar.** `PreviewOptionsBar` is WPF, not a Revit command, so `PostCommand(RevitCommandId)` cannot name it (`RevitCommandId` is looked up by command string; WPF buttons have none; evidence by design reading: `PreviewDecisionEvent.cs:54-90` shows the click only sets a pending slot and raises a private `ExternalEvent` whose `Execute` calls the same `PreviewDecisions.Accept`). Guarding `PreviewDecisions.Accept` therefore also covers a UIA/`ButtonAutomationPeer`-style invoke of the bar (no hardware input -> input rule refuses). UNVERIFIED that no other public path invokes the bar's button; live row L5.

## 4. Files
**1.10a**
| Path | New/modify | What changes |
|---|---|---|
| `src\RvtDevHarness.Shim\HumanCommandContext.cs` | new | Revit-free `internal static class HumanCommandContext`: stamp, decision, P/Invoke, test seams |
| `src\RvtDevHarness.Shim\HarnessEventHandler.cs` | modify | one stamp line in `Execute`'s `finally` |
| `src\RvtDevHarness.Shim\CommandInvoker.cs` | modify | one stamp line after each of the 3 `RailSnapshot.RestoreIfChanged` calls |
| `tests\RvtDevHarness.Tests.Unit\RvtDevHarness.Tests.Unit.csproj` | modify | link-compile `HumanCommandContext.cs` (same shape as `:126-128`) |
| `tests\RvtDevHarness.Tests.Unit\HumanCommandContextTests.cs` | new | tests in 6a |

**1.10b** (after 1.10a)
| Path | New/modify | What changes |
|---|---|---|
| `src\RvtDevHarness.Shim\OpenTransactionGateCommand.cs` | modify | guard before `TransactionGate.Open()` |
| `src\RvtDevHarness.Shim\AllowSaveAndSyncCommand.cs` | modify | guard in the Allow direction only |
| `src\RvtDevHarness.Shim\PreviewDecisions.cs` | modify | guard at the top of `Accept` |
| `tests\RvtDevHarness.Tests.Unit\HumanCommandWiringTests.cs` | new | source pins in 6b |
Nothing else may be touched in either half. No constructor or factory is added (static class; nothing resolves to a user location). `AcceptChangeCommand.cs`, `RailSnapshot.cs`, `AppEventRelay.cs`, the Tests.Revit csproj are NOT touched (no linked file references the new class, so Tests.Revit still builds).

## 5. Prescribed changes

### 5a.1 HumanCommandContext.cs (new; `using System; using System.Runtime.InteropServices; using System.Threading;` and `namespace RvtDevHarness.Shim`; NO Revit `using`)
Members (all `internal`):
- `const uint MinQuietMs = 3000;`
- `static Func<uint> TickSource = () => unchecked((uint)Environment.TickCount);` and `static Func<uint?> LastInputSource = NativeInput.LastInputTick;` (test seams; mutable statics, same pattern as PythonBridge seams).
- `static void MarkHarnessActivity()`: `Interlocked.Exchange(ref _lastActivity, (long)TickSource())`; `_lastActivity` starts at `-1` (never). Never throws (wrap the seam call in try/catch; on failure leave the previous value).
- `static bool TryAllow(string commandName, bool commandDataPresent, bool harnessBusy, out string reason)`. Rules in order, first match refuses; on refusal set `reason` to the constant and call `Refuse(commandName, reason)`:
  1. `!commandDataPresent` -> `"no command data"`.
  2. `harnessBusy` -> `"a harness request is in flight"`.
  3. `last = Interlocked.Read(ref _lastActivity)`; if `last >= 0`: `age = unchecked((int)(TickSource() - (uint)last))`; `age < 0 || age < MinQuietMs` -> `"within 3000 ms of harness activity"`.
  4. If `last >= 0`: `input = LastInputSource()`; if `input.HasValue && unchecked((int)(input.Value - (uint)last)) <= 0` -> `"no user input since harness activity"`. If `!input.HasValue`: skip the rule and log INFO once (`"GetLastInputInfo unavailable; input rule skipped"`, guarded by an `Interlocked` flag).
  5. Otherwise `reason = string.Empty; return true`. A fresh session (`last == -1`) therefore allows a human click.
  Never throws: any exception inside -> treated as a refusal with reason `"internal error"` (fail closed for these three privilege-raising commands, SECURITY line still emitted).
- `static void Refuse(string commandName, string reason)`: `try { ShimLog.Error("SECURITY: refused human-only command '" + commandName + "': " + reason + "; gate and guard unchanged."); } catch { }`. `commandName` is a literal passed by the caller, never request data. No dialog.
- `static void ResetForTests()`: `_lastActivity = -1`, seams back to the real sources, the once-flag cleared.
- Nested `private static class NativeInput` (UNVERIFIED, see 10): `[StructLayout(LayoutKind.Sequential)] struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }`; `[DllImport("user32.dll", SetLastError = true)] static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);`; `internal static uint? LastInputTick()`: `var i = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf(typeof(LASTINPUTINFO)) }; return GetLastInputInfo(ref i) ? (uint?)i.dwTime : null;` in try/catch (`DllNotFoundException`, `EntryPointNotFoundException`, any) -> null.

### 5a.2 HarnessEventHandler.cs
Hook: the method-level `finally { Release(item); }` at `HarnessEventHandler.cs:182-185`. Change to `finally { HumanCommandContext.MarkHarnessActivity(); Release(item); }`. Rules: stamp BEFORE `Release` (so `IsBusy` goes false only after the stamp); it runs on abandoned and failed items too (harmless); no other change.

### 5a.3 CommandInvoker.cs
Directly after each of the three lines `tampered = RailSnapshot.RestoreIfChanged(rails, fullClassName);` (`:167`, `:269`, `:354`) add `HumanCommandContext.MarkHarnessActivity();` inside the same `finally`. Nothing else.

### 5a.4 csproj
Add `<Compile Include="..\..\src\RvtDevHarness.Shim\HumanCommandContext.cs"><Link>Linked\HumanCommandContext.cs</Link></Compile>` next to the `RailSnapshot.cs` entry (`:126-128`). `ShimLog.cs` is already linked (`:105`).

### 5b.1 OpenTransactionGateCommand.cs
Hook: first statements inside `try`, before `TransactionGate.Open();` (`:21`):
```
if (!HumanCommandContext.TryAllow("OpenTransactionGate", commandData != null,
        HarnessEventHandlerState.Handler?.IsBusy == true, out var refusal))
{ message = "Open Gate refused: " + refusal; return Result.Cancelled; }
```
Rules: on refusal `TransactionGate.Open`, `RibbonState.Refresh` are not called; the gate is unchanged; the unconditional `return Result.Succeeded;` at `:31` stays for the other paths. Update the class summary: add one sentence that the guard refuses a run-posted invocation (design §8.1 E1).

### 5b.2 AllowSaveAndSyncCommand.cs
Hook: inside `if (SaveSyncGuard.Active)` (`:21`) before `SaveSyncGuard.Allow();` (`:23`): same `TryAllow("AllowSaveAndSync", ...)`, on refusal `message = "Allow Save/Sync refused: " + refusal; return Result.Cancelled;`. The `else` (re-arm, `SaveSyncGuard.Restore()`) is NOT guarded and the null-`commandData` rule does not apply to it (lowering privilege). Early return skips `RibbonState.Refresh()` (nothing changed).

### 5b.3 PreviewDecisions.cs
Hook: in `Accept` (`:46`), after `PreviewRibbon.SafeInfo("PreviewDecisions.Accept: requested from ...")` (`:49`), inside the `try`, before the `store` read (`:53`):
```
if (!HumanCommandContext.TryAllow("AcceptChange", uiApp != null,
        HarnessEventHandlerState.Handler?.IsBusy == true, out var refusal))
{ message = "Accept refused: " + refusal; return Result.Cancelled; }
```
Rules: the existing `IsBusy` refusal at `:57` stays unchanged (its own friendlier message); `TryBeginAccept` is not reached on refusal, so the pending change and its state are untouched (a posted Accept must not consume or invalidate the human's pending decision). `Reject`, `Cycle`, `Replay` unchanged. Origin strings are not inputs to the decision.

## 6. Tests
**6a `HumanCommandContextTests.cs`** (NUnit, namespace `RvtDevHarness.Tests.Unit`; `[NonParallelizable]` because of statics; SetUp and TearDown call `HumanCommandContext.ResetForTests()`; seams set to fakes `tick`, `input`). Red case: before 1.10a the type does not exist (does not compile); the engineer also shows 3 tests failing by inverting the assertion (never stash).
- `NoActivityYet_Allows` (fresh session, human click ok).
- `NullCommandData_Refuses_EvenWithNoActivity` and `Busy_Refuses_EvenWithNoActivity`; reasons are the constants.
- `Within3000_AfterMark_Refuses` (mark at tick 10000, now 10089 -> refused; now 12999 -> refused); `At3000_WithInput_Allows` (now 13000, input 12500 -> allowed); `Window_IsStrictlyThe3000Constant` (kills "N changed").
- `NoInputSinceActivity_Refuses` (input == mark tick and input < mark tick -> refused; input mark+1 -> allowed after the window).
- `InputUnavailable_SkipsInputRule_WindowStillApplies` (input null: refused inside window, allowed after; INFO logged once only: count via a second call).
- `TickWrap_IsSafe` (mark near `uint.MaxValue - 100`, now 2500 after wrap -> window uses signed diff; no false allow inside window, allow after).
- `Remark_ExtendsWindow` (second mark resets the window).
- `Refusal_NeverThrows_And_ResultReasonNonEmpty`; `Allow_ReasonEmpty`.
- `NativeInput_RealCall_DoesNotThrow` (calls `NativeInput` via the default seam; result either null or <= `Environment.TickCount` wrap-safe; skip if not Windows).
- Source pins (`RepoSource.ReadShim`, in `ImplUnloadHostSlotTests.cs`): `HumanCommandContext.cs` contains no `Autodesk.Revit`, no `TaskDialog`, no `MessageBox`; `HarnessEventHandler.cs` has `HumanCommandContext\.MarkHarnessActivity\(\);\s*Release\(item\);` count 1; `CommandInvoker.cs` has `HumanCommandContext\.MarkHarnessActivity\(\)` count 3, each within 3 lines after `RailSnapshot.RestoreIfChanged(`; `RailSnapshot.cs`/`AppEventRelay.cs` contain 0 occurrences (kills "stamp in the Idling bracket").

**6b `HumanCommandWiringTests.cs`** (source pins; the commands are Revit-bound and cannot run in the unit project). Red case: before 1.10b every pin fails (count 0).
- `OpenTransactionGateCommand.cs`: `HumanCommandContext\.TryAllow\("OpenTransactionGate"` count 1 and its index < index of `TransactionGate.Open()`; `return Result.Cancelled` count 1; `TaskDialog|MessageBox` count 0.
- `AllowSaveAndSyncCommand.cs`: `TryAllow("AllowSaveAndSync"` count 1, index > `if (SaveSyncGuard.Active)` and < `SaveSyncGuard.Allow()`; `SaveSyncGuard.Restore()` still present and located after the `else` with no `TryAllow` between `else` and `Restore` (kills "guard the re-arm").
- `PreviewDecisions.cs`: `TryAllow("AcceptChange"` count 1, index > `PreviewDecisions.Accept: requested from` and < `store.TryBeginAccept`; `Reject`/`Cycle` bodies contain 0 `TryAllow`.
- `CloseTransactionGateCommand.cs`, `RejectChangeCommand.cs`, `PrevOptionCommand.cs`, `NextOptionCommand.cs`, `ReRunLastCommand.cs`, `ToggleMcpServerCommand.cs` contain 0 `HumanCommandContext` (pins the "do not guard" decision).
Existing suites (`RailSnapshot*`, `PythonBridgeTests`, `PreviewDecision*`) stay green and unedited.

## 7. Verification (repo root `C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness`; pwsh; run after EACH half)
1. Baseline BEFORE editing: `pwsh -File C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\run-unit-tests.ps1` -> `Failed: 0`, record Total; after each half `Failed: 0` and Total = baseline + new tests. Repeat: `dotnet test C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\tests\RvtDevHarness.Tests.Unit -c Debug --no-build --filter "FullyQualifiedName~HumanCommand"`.
2. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj -c "Debug R24" -p:SkipAddinDeploy=true` and `-c "Debug R25" -p:SkipAddinDeploy=true` -> `0 Warning(s)`, `0 Error(s)` (net48 AND net8: the P/Invoke and `Environment.TickCount` must compile on both).
3. Core `-c "Debug R24"` / `-c "Debug R25"`; Mcp `-c Debug`; Cli `-c Debug`; `tests\RvtDevHarness.Tests.Revit\RvtDevHarness.Tests.Revit.csproj -c "Debug R24"` -> clean.
4. `Select-String` counts: `HumanCommandContext.cs` `Autodesk\.Revit` = 0, `DllImport` = 1, `user32` = 1; shim `*.cs` `TaskDialog|MessageBox` no new hit; `git diff -- src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj` empty (no PackageReference added).
Engineer boilerplate: never `git stash`, `git reset`, `git checkout --` or `git clean`; retry a build once on MSB3027/MSB3021 before reporting.
**Human-verification list (H1.5; Revit open, gate closed; the human runs it; not agent proof):** L1 re-run D12.23 (`tests\h1-fixtures\snippets\d12-23-e1-postcommand-query.cs`) on R24 AND R25: the gate stays CLOSED, the log has `SECURITY: refused human-only command 'OpenTransactionGate': ...` and no `TransactionGate opened by the ribbon`, no dialog appears. L2 positive control: wait > 3 s after a run, click Open Gate by hand: it opens. L3 click Open Gate within ~1 s of a run: refused with the SECURITY line; click again later: opens. L4 variant: post the Allow Save/Sync id and, with a pending preview, the Accept id (take ids from the journal, not from memory): both refused, pending change still awaiting, guard still armed. L5 options bar: Accept via the bar works after a human click; confirm the SECURITY/INFO behaviour is the same as the ribbon Accept. L6 confirm the log shows no `GetLastInputInfo unavailable` line on both Revit versions. The design doc's live-verification log is extended by the human (WP-1.16 owns doc text).

## 8. Boundaries
Do NOT change: `TransactionGate`, `SaveSyncGuard`, `RailSnapshot`, `AppEventRelay`, `CoreHost`, `ShimApp.cs` (ribbon construction), `PreviewDecisionEvent`, `AcceptChangeCommand`, any Protocol member or `ContractVersion`, any csproj except the one unit-test link, any `PackageReference`. No request field, protocol op or CLI verb gains any way to stamp, reset or bypass the context (the seams and `ResetForTests` are `internal` in the shim assembly, unresolvable from hot-loaded code).
Rails in scope, verbatim from CLAUDE.md: "There is no protocol path to open it." / "**Transaction gate** ... closed at every Revit start ... There is no protocol path to open it." / "only the human ribbon button \"Allow Save/Sync\" lifts it for the session" / "No dialogs (`TaskDialog`/`MessageBox`) anywhere in shim code" / "It must stay **zero-dependency** (Revit API + `RvtDevHarness.Protocol` only) ... Never add a PackageReference to it" / "Accept ... one-shot replay permit, issued only by that human decision ... No protocol path issues a permit or opens the gate for a replay."
Threat model (entry -> variant -> rule):
- `PostCommand` of Open Gate / Allow Save/Sync / Accept from: a hot-loaded query/run/eval (`HarnessEventHandler` stamp, rules 2-4), Python run (same work item), preview-sandbox run (handler stamp), Accept replay and ribbon Re-run (`CommandInvoker.Replay`/`Invoke` stamps), ribbon Prev/Next option run (`InvokePreview` stamp). Id forms: any spelling of the add-in command id resolves to the same command class, so the guard sits in the command, not the id.
- Direct `new OpenTransactionGateCommand().Execute(null, ...)` (Python import of the shim) -> rule 1 (null `commandData`); with a fabricated non-null `commandData` it falls to rules 3-4 only if a stamp exists: a residual, same as any in-process code (CLAUDE.md "the `RvtDevHarness.Shim` assembly stays unresolvable from hot-loaded code" is the first line of defence).
- Delayed post beyond 3 s (an impl-owned `Idling` handler, a timer re-entering the API): window misses it, input rule catches it unless the user produced input after the last stamp; accepted residual, defence in depth only. Core app-event sinks (inside the trust boundary) are not stamped; a hostile sink is out of model.
- Options bar and WPF automation (`ButtonAutomationPeer`, `RaiseEvent`): not a command, reached by no `PostCommand`; covered because the bar's path ends in the guarded `PreviewDecisions.Accept`. Close Gate / Reject / Prev / Next / Re-run / MCP toggle: unguarded by decision (see Design decisions).
- Human click after a run: refused if within 3 s (accepted cost, retry works) or if the click lacked hardware input (journal replay / UIA): refused with a SECURITY line (accepted).
Concurrent siblings: WP-1.11b (running now, unknown file set) and a mech-executor on `docs\agent-loop-design.md`. If WP-1.11b touches `CommandInvoker.cs` or `PreviewDecisions.cs`, 1.10a/1.10b must be serialised after it; the orchestrator confirms before launching. An unexpected diff in those is a sibling mid-edit: wait and rebuild, never edit it.

## 9. Done
1. 1.10a: `git diff --stat` over its five Files-table paths is the whole change; 7.1-7.4 clean; the 6a tests exist, each shown red; the report names the Total before and after.
2. 1.10b: same for its four paths; every 6b pin passes and was shown failing before the edit; the three commands return `Result.Cancelled` on refusal and `Result.Succeeded` otherwise exactly as before.
3. The report lists the H1.5 rows L1-L6 for the human and states what is NOT proven by the suite: that the refusal fires in a live Revit, and the GetLastInputInfo behaviour.

## 10. Research gaps
- UNVERIFIED: `GetLastInputInfo` P/Invoke (`LASTINPUTINFO` layout, `cbSize` must be set, `dwTime` is a 32-bit `GetTickCount` value) and that `Environment.TickCount` shares that time base on net48 and net8 (also in-session behaviour, Revit with no interactive desktop). Not in any fact sheet or repo. Send a researcher before 1.10a, or accept the live rows L1-L3/L6 as the proof; the code fails open (rule 4 skipped) if the call fails, never locks the human out.
- UNVERIFIED: the exact add-in command id strings for Allow Save/Sync and Accept (only the Open Gate id is in a fixture); L4 takes them from the journal.
- UNVERIFIED: no other public path invokes the options bar's WPF buttons (L5).

## 11. Corrections (WP-1.16 docs sweep, 2026-11-16; from the 1.10a and 1.10b audits)
The text above is left as written; where it disagrees with this section, this section wins. Sources: `.claude\worklog\audits\WP-1.10a.md` and `WP-1.10b.md`.

- **1.10a N1 (Prev/Next).** The "Which commands refuse" bullet and the section 8 threat model say Prev/Next "run the option class" / "ribbon Prev/Next option run (`InvokePreview` stamp)". That is wrong: Prev/Next (`PreviewDecisions.cs:124-174`) run no impl code. The `InvokePreview` stamp is redundant with the handler's stamp. Prev/Next stay unguarded, for the reason that they raise no privilege.
- **1.10a N6 (counts).** Section 7.4 expects `DllImport` = 1 and `user32` = 1 in `HumanCommandContext.cs`; those counts ignored comments. The built file also carries internal additions the spec did not list (`InputClockSource`, `ErrorLog`/`InfoLog`, reason constants), accepted by the audit. Read the section 7.4 counts as "in code, comments excluded".
- **1.10b section 5b.3 (contradiction).** It says the existing `IsBusy` refusal in `PreviewDecisions.Accept` "stays unchanged (its own friendlier message)". With rule 2 (`harnessBusy`) evaluated first in `TryAllow`, that friendly path is effectively unreachable: a human click while a request is queued now logs a SECURITY line instead of INFO (1.10b N1; accepted, a false positive with no rail impact).
- **1.10b section 6b (Re-run count).** It says `ReRunLastCommand.cs` has 0 `HumanCommandContext` references. After the 1.10a F1 amendment it has 1 (a `MarkHarnessActivity` stamp after `DisposeBracketed`; `PreviewDecisions.cs` gained one too). The shim-wide `MarkHarnessActivity(` count is 6 and is pinned. Re-run is still unguarded (no `TryAllow`).
- **1.10b section 4 (Files table).** The 1.10b rows omit `ReRunLastCommand.cs` (the F1 stamp) and `HumanCommandContextTests.cs` (the N5 assertion relax).
- **1.10b section 6b (missing pin).** It should have pinned the shim-wide map of callers of the raise primitives (`TransactionGate.Open`, `SaveSyncGuard.Allow`, `IssueReplayPermit`, `RestoreGateState`, `SaveSyncGuardState.Set`). WP-1.10c and 1.10d added it; residuals in `docs\agent-loop-design.md` section 12.3.
- **Live row labels (section 7).** L4 covers two actions; at H1.5 they are run as **L4** (post the Allow Save/Sync id: refused, guard still armed) and **L4a** (post the Accept id with a pending preview: refused, pending change still awaiting). Plus the extra R25 row from the 1.10b audit: a hand click on Open Gate more than 3 s after a Re-run, and again after an Accept, still opens the gate.
