# WP-1.12 - SaveSyncGuard: refuse every save while a Python run is in flight, whatever the lift state [sec]

Branch `feat/kernel-hardening-1.5`. Security-tagged: goes to `security-executor`. Anchors are quoted TEXT with `path:line` at the current tree (after 50c9405 / WP-1.11b); lines shift, text does not. Sources: 1.5b F4(c) (`docs\agent-loop-design.md:264`), H1 fixture finding (c) (`:289`), 1.11b audit "Re-audit A2" decisions N-A2-1 and N-A2-3 (`.claude\worklog\audits\WP-1.11b.md`).

## Open questions for the orchestrator
- **Decided: "Scope A chosen by the human, 2026-11-16"**: in flight only. After the run ends only the normal guard rules apply: a kept document can be saved once the human has lifted the guard.
- **Consequence for 1.11b live row (b)** (`WP-1.11b.md` 7.5b, "Save/SaveAs on it is still refused by the guard"): it changes from "save refused" to "save follows the normal guard" (armed: refused as usual; lifted by the human: succeeds). Rows S3/S4 below replace it.
- `Document.Close(true)` saves; whether Revit raises `DocumentSaving` for it is UNVERIFIED (Research gaps): not covered.
- N-A2-1 is applied to `CloseCreated` only; `CloseOpened`'s `IsSameDocument` guard is untouched (its pins are whole).

## 1. Objective
Make `SaveSyncGuard` cancel Save, SaveAs and Sync-with-Central for every document for exactly as long as a Python run is in flight, even when the human has lifted the guard.

## 2. Plan items covered
Phase 1.5 WP-1.12 (`execution-strategy.md:239`): closes 1.5b F4(c) and H1 fixture finding (c); carries 1.11b N-A2-1 and N-A2-3.

## 3. Analog
`PySandboxDecision.cs` + `PySandbox.cs` as left by WP-1.11b: pure Revit-free decisions in `PySandboxDecision.cs`, Revit-bound wiring pinned by `RepoSource` slices in `PySandboxDecisionTests.cs`. `SaveSyncGuard.cs` keeps its own `Block` shape.

## 4. Files (6, one build cluster)
| Path | New/modify | What changes |
|---|---|---|
| `src\RvtDevHarness.Shim\PySandboxDecision.cs` | modify | Revit-free `PyRunFlag`, `SaveRefusalReason`, `DecideSave`, `ShouldCancel`, `SaveRefusalText`; corrected `AnyMatches` doc comment |
| `src\RvtDevHarness.Shim\SaveSyncGuard.cs` | modify | one static `PyRunFlag`; `BeginPythonRun`/`EndPythonRun`; `Block` uses `DecideSave` |
| `src\RvtDevHarness.Shim\PySandbox.cs` | modify | begin/end in `Run`'s `try/finally`; `OpenAtStartMatch` for the `CloseCreated` guard (N-A2-1) |
| `tests\RvtDevHarness.Tests.Unit\PySandboxDecisionTests.cs` | modify | section 6 tests and the 6.4 re-baselines |
| `tests\h1-fixtures\pyrevit\H1Fixtures.extension\H1.tab\Fixtures.panel\D12SaveRefusal.pushbutton\script.py` | new | throwaway pyRevit host with the save-attempt cases (5.5) |
| `docs\h1-verification-fixtures.md` | modify | still needed: D12.12 "Lifted by the human" (lines ~741-745) says "fixture not provided"; it now names the new fixture and rows S1-S8 |
Nothing else may be touched. No csproj change. `HumanCommandWiringTests.cs` (WP-1.10d editing) is NOT touched: no `SaveSyncGuardState.Set` caller and no `Allow` token is added. Construction sites: `new PyRunFlag()` once in `SaveSyncGuard.cs` and in tests; in-memory.

## 5. Prescribed changes

### 5.1 Design answers
1. **Scope**: in flight only (decision above). No per-document state, no `Equals` matching, no set: there is nothing to match, so P14-6 does not apply here.
2. **Where**: `private static readonly PyRunFlag PythonRun` in `SaveSyncGuard` (kernel, startup-bound, `internal` members only; Core and hot-loaded code have no Shim reference; NonPublic reflection can reach it like `Allow`: hygiene, not a boundary).
3. **Human lift**: `Allow()`/`Restore()` neither read nor write the flag; `DecideSave` treats the guard and the run as independent causes. No protocol path, request field or ribbon command clears it; there is no `Clear` member.
4. **Nesting**: a COUNTER, not a bool. `Run` is UI-thread and not expected to re-enter, but a re-entrant or nested run must not let the inner `End` clear the outer run's window: inner `End` leaves depth > 0.
5. **SaveAs / Sync**: all three handlers route the same `Block`; every document is covered during the run, whatever the target path. Revit reference: `RevitAPIEventArgs.Cancellable` (`references\2024\Autodesk.Revit.DB.Events.md:296`), `RevitAPIPreEventArgs.Cancel()` (`:319`), pre-event `Document` (`:315`; the repo already compiles `e?.Document` on all three args, `SaveSyncGuard.cs:136,141,146`). The property is `Cancellable`, not `IsCancellable`.

### 5.2 PySandboxDecision.cs (Revit-free, net48-safe: no tuples, no `Document`)
1. `internal enum SaveRefusalReason { Unknown = 0, None = 1, GuardArmed = 2, PythonRunInFlight = 3 }` (default = Unknown = refuse).
2. `internal static SaveRefusalReason DecideSave(bool guardActive, bool pythonRunInFlight)`: `guardActive` -> GuardArmed; else `pythonRunInFlight` -> PythonRunInFlight; else None.
3. `internal static bool ShouldCancel(SaveRefusalReason r)` => `r != SaveRefusalReason.None` (Unknown and any undefined value cancel).
4. `internal static string SaveRefusalText(SaveRefusalReason r)`: GuardArmed -> `""`; PythonRunInFlight -> `"a Python run is in flight"`; anything else -> `"the harness could not tell why; refused"`.
5. `internal sealed class PyRunFlag` (thread-safe, never throws): `void BeginRun()` depth+1 (saturate at `int.MaxValue - 1`); `void EndRun()` depth-1 only when depth > 0 (never negative); `bool InFlight` => depth > 0; `int Depth`. Use `lock` on a private object (net48-safe).
6. `AnyMatches` doc comment (`PySandboxDecision.cs:670-676`) corrected: a throwing predicate propagates; the production predicate `PySandbox.OpenAtStartMatch` answers TRUE on a throw (document left open, SECURITY line from the guard), whereas `SameDocumentByEquals` answers false and is used only for dedupe. Comment only; `Autodesk.Revit` count stays 0.

### 5.3 SaveSyncGuard.cs
1. Field `private static readonly PyRunFlag PythonRun = new PyRunFlag();`; `internal static void BeginPythonRun()` => `PythonRun.BeginRun();`; `internal static void EndPythonRun()` => `PythonRun.EndRun();` (no logging, no throw).
2. `Block(RevitAPIPreEventArgs? args, string operation, string? documentTitle)` keeps its signature and the three handlers are UNCHANGED (`e?.Document?.Title`). Body, inside the existing `try`/`catch` (catch unchanged):
   ```
   var guardActive = SaveSyncGuardState.IsActive;                 // read once
   var reason = PySandboxDecision.DecideSave(guardActive, PythonRun.InFlight);
   if (args == null || !PySandboxDecision.ShouldCancel(reason)) { return; }
   var title = string.IsNullOrEmpty(documentTitle) ? "(unknown document)" : documentTitle;   // existing line
   var why = PySandboxDecision.SaveRefusalText(reason);
   if (args.Cancellable) { args.Cancel();                           // the ONE cancel call
       SafeLog(why.Length == 0 ? $"SaveSyncGuard blocked {operation} of '{title}'"
                               : $"SECURITY: SaveSyncGuard blocked {operation} of '{title}': {why}", null, isError: why.Length != 0); }
   else { /* existing "could NOT block" SafeLog, text unchanged, isError: true */ }
   ```
   The GuardArmed line is byte-identical to today's (`:169`; H1-C18 greps it). Avoid the whole word `Allow` in code and string literals (`HumanCommandWiringTests.cs:382` pins `\bAllow\b` == 1) and add no `SaveSyncGuardState.Set` call (pin `:312` expects `SaveSyncGuard.cs=2`, `RailSnapshot.cs=1`). `Attach`/`Detach`/`Allow`/`Restore` unchanged.

### 5.4 PySandbox.cs
1. `Run` (`:44-60`): `SaveSyncGuard.BeginPythonRun();` as the statement directly before `try { return RunCore(uiApp, host, op, requestJson, runId, keepRequested); }`; append `finally { SaveSyncGuard.EndPythonRun(); }` after the existing `catch (Exception ex)` block. The flag covers preconditions, the host, `CloseOpened`, `CloseCreated` and every early return; an exception from `RunCore` is caught by the existing catch and the `finally` still runs; `Begin` cannot throw (counter), so a failed `try` entry cannot leave it set.
2. N-A2-1: new `private static bool OpenAtStartMatch(Document? known, Document? candidate)` next to `SameDocumentByEquals`: `try { return known != null && known.Equals(candidate); } catch { return true; }`. The `CloseCreated` guard (`:754`) becomes `if (PySandboxDecision.AnyMatches(openAtStart, s => OpenAtStartMatch(s, d)))` with the same body (SECURITY text and `continue;` unchanged). `SameDocumentByEquals` and the `OnOpened` dedupe are unchanged. Doc comment: "an unreadable comparison answers true: the document is left open, never closed".
3. `OnOpened`/`OnCreated` are NOT edited.
4. Added comments must not contain `.Close(`, `ReferenceEquals`, or the shapes `in keep`/`(keep,` (raw-text pins); use `kept`.

### 5.5 Fixture (`D12SaveRefusal.pushbutton\script.py`), conventions of `D12Host.pushbutton\script.py`
Same header (ADVERSARIAL/THROWAWAY, safety limits), `__persistentengine__ = True`, the `RvtDevHarness.Shim` assembly lookup, `PythonBridge.RegisterPythonHost(Func[str,str,str,str](dispatch), IDENTITY)`, `dispatch` -> `json.dumps(handle(case, req))`, `before`/`after` gate state. Header says clicking it REPLACES the D12 host (click `D12Host` again afterwards). Every save case refuses unless `PythonBridge.GuardIsArmed` is False and `req["scratchDir"]` exists and the target does not; targets stay under `scratchDir` except `open-file-save` (a copy the human names and can lose). Save cases report `{"save": "returned"|"threw: <Type>: <msg>", "fileWritten", "mtimeBefore", "mtimeAfter"}`, never retry. Cases (calls already in `D12Host`; `Document.SaveAs(String)`: `references\2024\Autodesk.Revit.DB.3.D-I.md:909`): `new-project` (create, add one `Level`, leave open; no save); `new-project-saveas` (create, `nd.SaveAs(<scratchDir>\h1-s1.rvt)`); `save-active` (refuses unless active `Title` == `req["throwawayTitle"]` and `PathName` non-empty; then `doc.Save()`); `open-file-save` (open `req["path"]`, add a `Level`, `opened.Save()`). No `Close(True)`, no sync case.

## 6. Tests (`PySandboxDecisionTests.cs`, new `// ---- WP-1.12` sections). Red case: the new members do not exist so the file does not compile; each test is also shown failing by inverting one assertion or on a COPY (never stash).
### 6.1 Decision and flag (Revit-free)
- `DecideSave_FullTruthTable` (4 combos vs an independent ladder); `DecideSave_LiftedGuard_StillRefusesInFlight` (guard false, in flight -> PythonRunInFlight); `DecideSave_GuardArmedBeatsInFlight`; all false -> None.
- `ShouldCancel_OnlyNoneProceeds` (None false; GuardArmed, PythonRunInFlight, `Unknown`, `default`, `(SaveRefusalReason)99` true); `SaveRefusalText_PerReason` (GuardArmed exactly `""`).
- `PyRunFlag_BeginEnd_NotInFlight`; `PyRunFlag_Nested_BeginBeginEnd_StillInFlight` (Depth 1); `PyRunFlag_Nested_BeginBeginEndEnd_NotInFlight`; `PyRunFlag_EndWithoutBegin_StaysZero_ThenBeginIsInFlight`; `PyRunFlag_ExtraEnds_DoNotGoNegative` (3 Ends, then 1 Begin -> InFlight, Depth 1); `PyRunFlag_Saturates_NoOverflow` (2 billion Begin calls are too slow: expose nothing, test with a loop of 100 and assert Depth == 100).
### 6.2 Source pins (`RepoSource.ReadShim`; stripped text = `StripLiteralsAndComments`)
`SaveSyncGuard.cs`, slice `Block` (from `private static void Block(` to the next `private static`):
- `var guardActive = SaveSyncGuardState\.IsActive;` == 1 and `SaveSyncGuardState\.IsActive` == 1 (read once); `var reason = PySandboxDecision\.DecideSave\(guardActive, PythonRun\.InFlight\);` == 1; `PythonRun\.` == 1 in the slice; `\b(?:guardActive|reason)\s*(?:[-+*/%|&^?]{0,2}=(?!=)|\+\+|--)` == 2 (each assigned once, at its declaration); `if \(args == null \|\| !PySandboxDecision\.ShouldCancel\(reason\)\)\s*\{\s*return;\s*\}` == 1; `if \(args\.Cancellable\)\s*\{\s*args\.Cancel\(\);` == 1.
- Whole file: `\.Cancel\(\)` == 1; `\bCancellable\b` == 1 in stripped code (comments and strings blanked); the three handler pins `Block\(e, "Save", e\?\.Document\?\.Title\);`, `Block\(e, "SaveAs", e\?\.Document\?\.Title\);`, `Block\(e, "SynchronizeWithCentral", e\?\.Document\?\.Title\);` == 1 each; `new PyRunFlag\(\)` == 1; `\bPythonRun\s*=(?!=)` == 1 (readonly, never reassigned, one instance); `PythonRun\.` member names are exactly `InFlight`, `BeginRun`, `EndRun` (no other); `public static .*(BeginPythonRun|EndPythonRun)` == 0 (internal); `SaveSyncGuardState\.Set` == 2; stripped `\bAllow\b` == 1.
`PySandbox.cs` (the in-flight flag placement):
- `SaveSyncGuard\.BeginPythonRun\(\);\s*try\s*\{\s*return RunCore\(` == 1; `finally\s*\{\s*SaveSyncGuard\.EndPythonRun\(\);\s*\}` == 1; each of `BeginPythonRun` and `EndPythonRun` == 1 in the file (so Begin and End are paired exactly once and no early-return path calls only one).
- Order: `IndexOf("SaveSyncGuard.BeginPythonRun()") < IndexOf("return RunCore(")` and `IndexOf("SaveSyncGuard.EndPythonRun()") < IndexOf("private static PipeResponse RunCore")` and the End index is greater than the `catch (Exception ex)` index of `Run` (End is in the finally after the catch).
- The `Run` slice (from `internal static PipeResponse Run(` to `private static PipeResponse RunCore`): `\bBeginPythonRun\b` == 1, `\bEndPythonRun\b` == 1, `\breturn\b` == 2 (the try return and the catch return), no `BeginPythonRun` inside `RunCore` (`RunCore` slice count 0).
- `OpenAtStartMatch` whole: `private static bool OpenAtStartMatch\(Document\? known, Document\? candidate\)\s*\{\s*try\s*\{\s*return known != null && known\.Equals\(candidate\);\s*\}\s*catch\s*\{\s*return true;\s*\}\s*\}` == 1; file-wide `OpenAtStartMatch\(` == 2; `OnOpened`/`OnCreated` slices contain neither `SaveSyncGuard` nor `OpenAtStartMatch`.
### 6.3 Pins re-baselined (N-A2-3: only those the `PySandbox.cs` edit turns red; any OTHER red pin is reported as a spec gap, not edited silently)
| Test (`PySandboxDecisionTests.cs`) | Current pin | New |
|---|---|---|
| `PySandbox_CloseCreated_SkipsDocumentsOpenAtStart` (~l.1668) | guard text `AnyMatches\(openAtStart, s => SameDocumentByEquals\(s, d\)\)` | `AnyMatches\(openAtStart, s => OpenAtStartMatch\(s, d\)\)` |
| same (~l.1675) | `code` `SameDocumentByEquals\(` == 1 | == 0, plus `OpenAtStartMatch\(` == 1 |
| same (~l.1676) | `src` `SameDocumentByEquals\(` == 3, "definition, OnOpened dedupe, CloseCreated guard" | == 2, "definition, OnOpened dedupe" |
| `PySandbox_CreatedDocs_SubscriptionAndHandlerUseArePinned` (~l.1423) | `handlerCode` `\bd\b` == 4 | UNCHANGED (OnCreated is not edited) |
| must stay green | `Close\(` == 2, `Close\(false\)` == 2, `ReferenceEquals` == 1, `a\.Equals\(b\)` == 1, `(?<!\.)\bIndexOf\(` == 3, `IsSameDocument\(` == 2, `kept`/`createdDocs`/`created` flow pins, `\bkeep\b` == 2 | no new `Close(`, `ReferenceEquals`, `IndexOf`, `keep`, `created =`, `kept =` text |
### 6.4 Mutants the engineer must kill (COPY or inverted assertion; none may survive)
- Decision: `DecideSave` ignores `runInFlight`; ladder order swapped; `ShouldCancel` = `reason == GuardArmed`; `Unknown`/undefined proceeds; `SaveRefusalText(GuardArmed)` non-empty.
- Flag: `BeginRun` no-op or sets depth to 1 (nested test); `EndRun` sets 0 (nested test); `EndRun` goes negative; `InFlight` => depth >= 1 mutated to `> 1`.
- `Block`: `args.Cancel()` outside `if (args.Cancellable)`; `Cancellable` negated; second `SaveSyncGuardState.IsActive` read; `PythonRun.InFlight` replaced by `false`; `DecideSave(PythonRun.InFlight, guardActive)`; `ShouldCancel` dropped from the return guard; a handler passing `null` instead of `e?.Document?.Title`.
- `Run`: `BeginPythonRun` moved after `RunCore` or removed; `EndPythonRun` moved into the `try` (skipped on exception) or removed; `EndPythonRun` placed before `RunCore`; a second `BeginPythonRun` inside `RunCore`; `OpenAtStartMatch` catch returns `false`; guard back to `SameDocumentByEquals`; any `SaveSyncGuardState.Set(` added (the `HumanCommandWiringTests.cs` caller-map pin must go red).

## 7. Verification (repo root `C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness`; pwsh)
1. Baseline BEFORE editing: `pwsh -File C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\run-unit-tests.ps1` -> `Failed: 0`; record Total. After: `Failed: 0`, Total = baseline + new tests (drifts with WP-1.10d; report both). Repeats: `dotnet test C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\tests\RvtDevHarness.Tests.Unit -c Debug --no-build --filter "FullyQualifiedName~PySandboxDecisionTests"`.
2. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj -c "Debug R24" -p:SkipAddinDeploy=true` and `-c "Debug R25" -p:SkipAddinDeploy=true` -> `0 Warning(s)`, `0 Error(s)`.
3. `dotnet build ...\src\RvtDevHarness.Core\RvtDevHarness.Core.csproj -c "Debug R24"` and `-c "Debug R25"`; `...\src\RvtDevHarness.Mcp\RvtDevHarness.Mcp.csproj -c Debug`; `...\src\RvtDevHarness.Cli\RvtDevHarness.Cli.csproj -c Debug`; `...\tests\RvtDevHarness.Tests.Revit\RvtDevHarness.Tests.Revit.csproj -c "Debug R24"` (links `PySandboxDecision.cs`: net48) -> clean (retry once on MSB3027/MSB3021).
4. `Select-String` greps: `PySandboxDecision.cs` `Autodesk\.Revit` = 0; `PySandbox.cs` `\.Close\(` = 2, `\.Commit\(\)` = 0, `ReferenceEquals` = 1; `SaveSyncGuard.cs` `\.Cancel\(\)` = 1, `TaskDialog|MessageBox` = 0; no new `InternalsVisibleTo`/`PackageReference`/`Save(`/`SaveAs(`/`SynchronizeWithCentral(` call in shim code; `git diff --stat` lists only section 4 paths.
5. Live (HUMAN, Revit 2024 and 2025, H1.5; `$fx = 'C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\tests\h1-fixtures'`, `$sd = Join-Path $env:TEMP 'h1-s'` created empty). Each run: click `D12SaveRefusal`, send `& "$fx\scripts\Send-H1PipeRequest.ps1" -Op core.h1-py -RunId <id> -ExtraJson '{"pyRequest":{...}}'`; read the log with `rvtharness logs`. S1, S2, S6 need the guard LIFTED (click "Allow Save/Sync" first).
   - **S1** `{"case":"new-project-saveas","scratchDir":"<$sd>"}`: `fileWritten:false`; `Test-Path (Join-Path $sd 'h1-s1.rvt')` is `False`; log `SECURITY: SaveSyncGuard blocked SaveAs of '<title>': a Python run is in flight`.
   - **S2** a throwaway saved project active: `{"case":"save-active","throwawayTitle":"<title>"}`: `mtimeBefore == mtimeAfter`; log `... blocked Save of '<title>': a Python run is in flight`.
   - **S3** (replaces the old kept-save-refused row) gate opened by the human, guard LIFTED: `{"case":"new-project","tx":"keep"}` -> `createdDocs [{"state":"kept"}]`, `kept:true`. After the response, human Ctrl+S (becomes SaveAs on an untitled project) to a path under `$sd`: the file IS written, and no `SaveSyncGuard blocked` line appears (in-flight window has ended; run-time state cleared).
   - **S4** same kept run with the guard ARMED (click Allow Save/Sync again to re-arm first): Ctrl+S is refused as before; log `SaveSyncGuard blocked SaveAs of '<title>'` with no reason suffix.
   - **S6** `{"case":"open-file-save","path":"<disposable copy>"}`, guard lifted: `mtimeBefore == mtimeAfter`, `openedDocs[{closed:true}]`, log reason in flight.
   - **S7 (record only)** Sync during a run is not reachable from the fixture; the path is the shared `Block`. Record "not run".
   - **S8** `rvtharness status` after the table: gate and guard unchanged by the runs; no TaskDialog appeared.

## 8. Boundaries
Do NOT change: `HumanCommandWiringTests.cs`, `SaveSyncGuardState.cs`, `RailSnapshot.cs`, `TransactionGate.cs`, `KernelServices.cs`, `PythonBridge.cs`, `PythonHostRegistry.cs`, `AppEventRevitSource.cs`, `ShimApp.cs`, any ribbon command, any csproj, Protocol/`ContractVersion`; `OnOpened`, `OnCreated`, `CloseOpened`, `IsSameDocument`, `IndexOf`; the 1.11a/1.11b decision code; `Allow`/`Restore`/`Attach`/`Detach`. No `Commit`, no `Close()`/`Close(true)`, no `Save*`/`SynchronizeWithCentral` in shim code, no dialogs, no PackageReference (shim stays zero-dependency).
Rails in scope, verbatim from CLAUDE.md: "**Save/Sync guard** (`SaveSyncGuard`, shim): cancels `DocumentSaving`, `DocumentSavingAs`, `DocumentSynchronizingWithCentral` by default; only the human ribbon button "Allow Save/Sync" lifts it for the session." and "No protocol path opens the gate for Python." and "No dialogs (`TaskDialog`/`MessageBox`) anywhere in shim code". The change only ADDS a reason to cancel; `DecideSave` returns `None` only when the guard is not armed AND no run is in flight.
Threat model (entry -> variant -> rule):
- `DocumentSaving` (Ctrl+S, Save, `Document.Save()`, `Save(SaveOptions)`), `DocumentSavingAs` (`SaveAs(string)`, `SaveAs(string, SaveAsOptions)`, `SaveAs(ModelPath, SaveAsOptions)`, Save As dialog), `DocumentSynchronizingWithCentral` (ribbon or API sync) -> the one `Block`; cancelled for every document while `InFlight`; `Cancel()` only when `Cancellable`, else the existing "could NOT block" error line.
- Target path form, case, UNC, relative, `ModelPath`, document origin (opened, created, open at start), document identity (title, path, wrapper) -> all irrelevant: the decision reads no document at all, only the guard flag and the run counter.
- Run shapes: `PySandbox.Run` is the single entry (single caller `KernelServices.InvokePython`); precondition failure, subscribe failure, group-start failure, host throw, rail tamper, keep failure and an unexpected kernel exception all return through `Run`, so one `finally` clears the flag; nested or re-entrant runs -> counter.
- Callers: a human click during a message-pumping run -> refused (expected, logged SECURITY); after the run -> normal guard rules only (documents the run opened or created that stay open are as savable as any other once the human lifts the guard). C# `run`/`query`/`eval`/preview/Accept replay -> NOT covered (no flag; 1.4a F4 stays a residual). Hot-loaded code/Core have no Shim reference; NonPublic reflection can reach `PythonRun` like it can reach `Allow` (not watched by `RailSnapshot`).
- Not covered: `Document.Close(true)`, non-event exports, Revit autosave/backup, non-cancellable occurrences at application close (existing error branch), deferred work that outlives the run (`Idling`, `ExternalEvent`, `PostCommand`: 1.5b F4(a)).
Concurrent siblings: WP-1.10d edits `HumanCommandWiringTests.cs` (do not touch or depend on it). A mech-executor may edit `docs\agent-loop-design.md` (not in this table; the design-doc rows are the orchestrator's docs sweep). An unexpected diff outside section 4 belongs to a sibling. Engineer boilerplate: never `git stash`, `git reset`, `git checkout --` or `git clean`; prove red on a COPY or by inverted assertion; retry a build once on MSB3027/MSB3021; `--no-build` for repeat test runs.

## 9. Done
1. `git diff --stat` over the six Files-table paths is the whole change (the pushbutton directory is the only new path).
2. Section 7.1-7.4 clean: `Failed: 0`, every build 0 errors, Tests.Revit builds, grep counts as stated.
3. Every section 6 test exists with its stated assertion; the 6.3 re-baselines are exactly the three rows listed; every 6.4 mutant is shown failing and discarded.
4. `AnyMatches` comment corrected; `OpenAtStartMatch` exists with the pinned body and the `CloseCreated` guard uses it.
5. The report lists what is not unit-testable (the Revit-bound `Block` body and `Run` wiring, pinned by source) and the 7.5 rows left for the human at H1.5 on R24 and R25, and notes that 1.11b live row (b) is superseded by S3/S4.

## 10. Research gaps
- UNVERIFIED: whether `Document.Close(true)` raises a cancellable `DocumentSaving`. Not prescribed; no fixture case calls it (it would raise a modal). Listed "not covered" in section 8.
- UNVERIFIED: what `Save()`/`SaveAs` does when a pre-event handler cancels (returns vs throws). Nothing in the shim depends on it; the fixture records it.
- UNVERIFIED: that a ribbon Sync raises a cancellable `DocumentSynchronizingWithCentral` during a run; S7 is "not run".


## 11. Corrections (after the audit and amendment A1, 2026-11-16)
- The `.Cancel()` == 1 pin is now 2, by decision A1/N3: the `Block` catch cancels cancellable events itself (decision path plus catch path); both placements are pinned.
- The S2 request now includes `scratchDir`: `{"case":"save-active","throwawayTitle":"<title>","scratchDir":"<folder holding it>"}`.
- The `Run` pin is now whole-body (a literal `Is.EqualTo`, plus the control-flow keyword count of 0), no longer a Begin/End token count.
