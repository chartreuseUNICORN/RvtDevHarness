# WP-1.4a - internal gate/guard openers, gate open-epoch, RailSnapshot epoch [sec]

SPLIT NOTICE: the brief's scope (gate/guard/epoch/snapshot + loader name rule) sweeps to 12 files (see "Files" and "Research gaps" G1). This spec is the FIRST half. The SECOND half, **WP-1.4b** (loader reserved-name rule), owns `ImplLoader.cs`, `LoaderNet48.cs`, `LoaderAlc.cs`, `CoreHost.cs` (the `:396` Core load must switch to a Core-only entry that is exempt), tests `LoaderNet48Tests.cs`, `LoaderAlcTests.cs`; refusal code = existing `ErrorCodes.LoadFailed = "load-failed"` (`Messages.cs:66`, already what `CoreHost.cs:404` and `KernelServices.cs:147,256` return on a load throw). 1.4b must land before H1; it is disjoint from 1.4a and may run beside it.

> **Amendment A1 (orchestrator, 2026-11-09) - overrides the text below wherever they differ.**
> No `InternalsVisibleTo` is added in this WP, by any mechanism. Reason: the sweep in section 4 shows no existing
> code needs it (`Tests.Revit` and the unit tests link-compile `TransactionGate.cs`; nothing links
> `SaveSyncGuard.cs`), and research sheet RS-10 shows the plan's companion loader rule (refuse impl names starting
> with `RvtDevHarness.`) would refuse the repo's own sample add-in `RvtDevHarness.SampleAddin`. With no friend
> assembly there is no friend name to spoof.
> - `src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj` is REMOVED from the file table: do not edit it. The WP is 5 files.
> - Section 5.4 is deleted, including its fallback (`[assembly: InternalsVisibleTo]` in `SaveSyncGuard.cs` is forbidden).
> - Verification step 7 becomes: `Select-String -Path C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Shim\*.cs,C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj -Pattern 'InternalsVisibleTo'` returns nothing.
> - Research gap G2 is closed (not applicable). Any sentence saying 1.4a "must not reach a live install without 1.4b" no longer applies.
> - Expected unit total: 1061 + 13 = 1074.

## 1. Objective

Make `TransactionGate.Open()` and `SaveSyncGuard.Allow()` `internal`, add a monotonic read-only `TransactionGate.Epoch`, and have `RailSnapshot` capture and compare it so an open-then-close or close-then-open inside one hot-loaded run is a detected, logged, reverted tamper.

## 2. Plan items covered

Phase 1 item 7 (internal `Open`/`Allow`, `InternalsVisibleTo`; the loader rule goes to 1.4b), item 11 (open-epoch; replay permit stays in the snapshot), the RailSnapshot/TransactionGate part of item 13. Threat-model rows 2 and 4. Group D (concurrent with WP-1.2).

## 3. Analog

`src\RvtDevHarness.Shim\TransactionGate.cs` itself - the replay-permit region (`:49-109`) is the precedent for a human-only, Interlocked, Revit-free, `SafeLog`-ging rail member; tests follow `RailSnapshotTests.cs` (flip rails directly, restore defaults in SetUp/TearDown).

## 4. Files

| Path | New/modify | What changes |
|---|---|---|
| `src\RvtDevHarness.Shim\TransactionGate.cs` | modify | `Open()` -> `internal`; `_epoch` + `public static long Epoch`; `internal static void RestoreGateState(bool open)` |
| `src\RvtDevHarness.Shim\SaveSyncGuard.cs` | modify | `Allow()` -> `internal` (`:35`) |
| `src\RvtDevHarness.Shim\RailSnapshot.cs` | modify | `RailState.GateEpoch`; one 4-arg ctor; `Capture` reads epoch; `RestoreIfChanged` compares epoch, restores via `RestoreGateState` |
| `src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj` | modify | `InternalsVisibleTo` item for `RvtDevHarness.Tests.Revit` |
| `tests\RvtDevHarness.Tests.Unit\RailSnapshotTests.cs` | modify | 8 new tests |
| `tests\RvtDevHarness.Tests.Unit\TransactionGateTests.cs` | modify | 5 new tests |

6 files. NO change to `RvtDevHarness.Tests.Unit.csproj` (so no collision with WP-1.2's csproj additions): `TransactionGate.cs` and `RailSnapshot.cs` are already link-compiled there (`Tests.Unit.csproj:109,123`) and Tests.Revit (`Tests.Revit.csproj:66,75`).

Sweep (grep `\.Open\(\)|\.Allow\(\)|TransactionGate\.Close|SaveSyncGuard\.(Allow|Restore)|new RailSnapshot|RailSnapshot\.|new RailState\(` over src, tests, samples, templates):
- `TransactionGate.Open`: `OpenTransactionGateCommand.cs:21` (ribbon, same assembly - UNAFFECTED, stays compiling); `RailSnapshot.cs:107` (CHANGED, table); `RailSnapshotTests.cs`, `TransactionGateTests.cs` (link-compiled, same compilation as the source, so `internal` is visible with NO `InternalsVisibleTo` - UNAFFECTED, new tests added); `tests\RvtDevHarness.Tests.Revit\DogfoodTests.cs:48` (calls its OWN link-compiled copy of `TransactionGate.cs`, `Tests.Revit.csproj:66` - same compilation, UNAFFECTED). No hit in samples\, templates\, Core, Cli, Mcp.
- `TransactionGate.Close`: `CloseTransactionGateCommand.cs:20`, `RailSnapshot.cs:111` (replaced by `RestoreGateState(false)`), `DogfoodTests.cs:51`, unit tests. `Close()` stays `public`: it only tightens.
- `SaveSyncGuard.Allow`: only `AllowSaveAndSyncCommand.cs:23` (ribbon, same assembly - UNAFFECTED). `SaveSyncGuard.Restore()` (`SaveSyncGuard.cs:42`, re-arm, called `AllowSaveAndSyncCommand.cs:28`) stays public: it only tightens. `SaveSyncGuard.cs` is not link-compiled anywhere.
- `RailSnapshot.Capture`/`RestoreIfChanged` callers: `CommandInvoker.cs:107,162,221,240,302,315`, `CoreHost.cs:472,479,491,571,584`, `HarnessEventHandler.cs:116,131` - UNAFFECTED (signatures unchanged). `new RailState(` has no caller outside `RailSnapshot.Capture` (`RailSnapshot.cs:83`) and none in tests.
- `InternalsVisibleTo` link-compile rule: `internal` is visible to the unit tests and to Tests.Revit's linked copies because the sources are compiled INTO those assemblies. Nothing links `SaveSyncGuard.cs`, so IVT matters for no existing code; it is added because the plan pins it. The ONLY friend is `RvtDevHarness.Tests.Revit` (that project sets no `AssemblyName`, so it is the csproj file name, `Tests.Revit.csproj`). Do NOT add `RvtDevHarness.Tests.Unit` or `RvtDevHarness.Core` as friends. The shim is not strong-named (`Shim.csproj` has no `SignAssembly`/`AssemblyOriginatorKeyFile`), so a simple name suffices.

## 5. Prescribed changes

### 5.1 `TransactionGate.cs`
1. Add after `_isOpen` (`:25`): `private static long _epoch;` and
   `public static long Epoch => Interlocked.Read(ref _epoch);` (`Interlocked.Read` because a `long` read is not atomic on net48 x86; `using System.Threading` exists at `:2`).
2. `Open()` (`:31`) becomes `internal static void Open()`; body: `Interlocked.Increment(ref _epoch); _isOpen = true; SafeLog(<existing text>);`. Increment BEFORE the flag set. Every call increments, INCLUDING an `Open()` while already open: the epoch counts calls to the human-only opener, so a re-open inside a hot-loaded run is detected too (a reflection tamper that "opens an open gate" must not be invisible); a human re-click between runs only moves the epoch between snapshots and is harmless.
3. `Close()` (`:42`) is unchanged and NEVER touches `_epoch` (not decremented, not reset, not incremented).
4. New `internal static void RestoreGateState(bool open)`: if `open` -> `_isOpen = true; SafeLog("TransactionGate: gate state RESTORED to open by the tamper rail.")`; else -> `Close()` (keeps the permit revocation at `:45`). It never changes `_epoch`. This is the ONLY restore path; `RailSnapshot` must not call `Open()`.
5. Doc comment on `Open`: "internal: reachable only from the human ribbon command and tests. Not a security boundary against reflection - RailSnapshot's epoch check is the control."

### 5.2 `SaveSyncGuard.cs`
`Allow()` (`:35`) -> `internal static void Allow()`. Update the `<summary>` at `:34`. Nothing else. (The save guard has no epoch; its flag compare stays in `RailSnapshot.cs:124-129`. Scope pinned by the brief to the gate.)

### 5.3 `RailSnapshot.cs`
1. `RailState`: delete the 2-arg (`:11`) and 3-arg (`:16`) ctors; single ctor `public RailState(bool gateOpen, bool saveGuardActive, bool replayPermitPending, long gateEpoch)`; add `public long GateEpoch { get; }`. (Keeping the old ctors would yield epoch 0 and a false mismatch.)
2. `Capture()` (`:81-84`): `new RailState(TransactionGate.IsOpen, SaveSyncGuardState.IsActive, TransactionGate.ReplayPermitPending, TransactionGate.Epoch)`.
3. `RestoreIfChanged` gate block (`:100-120`) becomes, inside the existing try/catch:
   - `var openChanged = TransactionGate.IsOpen != snapshot.GateOpen; var epochChanged = TransactionGate.Epoch != snapshot.GateEpoch;`
   - if `openChanged`: `changed = true; TransactionGate.RestoreGateState(snapshot.GateOpen);` then the existing `SafeError("SECURITY: hot-loaded '" + name + "' changed gate during execution; reverted.")` (text unchanged).
   - if `epochChanged`: `changed = true;` `SafeError("SECURITY: hot-loaded '" + name + "' called the gate opener during execution (open-epoch " + snapshot.GateEpoch + " -> " + TransactionGate.Epoch + "); " + (openChanged ? "gate state reverted." : "gate state is as before but an open happened inside the run."))`.
   - The epoch is NEVER rewound or rewritten. After a detected tamper it holds the post-tamper value `E+k`; the next `Capture` reads `E+k`, so the next bracket compares clean (restore is not misreported and the comparison stays meaningful). `RestoreGateState` adds 0 to the epoch.
4. The `if (changed)` tail (`:163-176`: `PendingChangeState.Store.MarkTamper(); PreviewOverlayState.Store.Clear();`) is unchanged and now also fires on an epoch-only change. Permit block (`:136-161`) unchanged: the permit stays captured and compared (`ReplayPermitPending`).
5. Update the class summary: mention the epoch, and the replay-permit sentence at `:61-67` stays true.

### 5.4 `RvtDevHarness.Shim.csproj`
Add a new `ItemGroup` after the ProjectReference group (`:106-108`): `<ItemGroup><InternalsVisibleTo Include="RvtDevHarness.Tests.Revit" /></ItemGroup>`. UNVERIFIED (G2): that the SDK `InternalsVisibleTo` MSBuild item is honoured by the installed SDK; engineer proves it by reading the generated `obj\...\RvtDevHarness.Shim.AssemblyInfo.cs` for the attribute (verification step 7). Fallback if absent: add `[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("RvtDevHarness.Tests.Revit")]` at the top of `SaveSyncGuard.cs` (the one shim file linked nowhere, so the attribute cannot leak into a test assembly); do NOT put it in `TransactionGate.cs` or `RailSnapshot.cs` (they are link-compiled into test assemblies).

### What an epoch change does to the outcome (delivered vs deferred)
Quoted existing path: every bracket ignores `RestoreIfChanged`'s bool return - `CommandInvoker.cs:162`, `:240`, `:315` (`RailSnapshot.RestoreIfChanged(rails, fullClassName);` in a `finally`), `HarnessEventHandler.cs:131`, `CoreHost.cs:479,491,584`. So today a tamper changes NEITHER the response/error code NOR the transaction: the response is the `return` computed inside the `try` (`CommandInvoker.cs:146-151`). The shim owns a transaction only in `QuerySandbox` (gate closed + query type: always rolled back, `CommandInvoker.cs:144-149`) and `PreviewSandbox` (always rolled back); on the gate-open path the impl's own CLI-generated transaction has already committed before the `finally` runs. DELIVERED here: SECURITY log (`rvtharness logs`), gate state reverted, pending previewed change discarded (`MarkTamper`), overlay cleared. NOT delivered: "the run's commit fails" - see G1. No new error code, no change to `InvokeOutcome`.

### Human click during a run
`RailSnapshot` brackets run on the Revit UI thread: `HarnessEventHandler.Execute` (`HarnessEventHandler.cs:116-132`, "THE rail bracket for every unit of UI-thread work") and `CommandInvoker` before/after the impl. The ribbon `Open` runs on the same UI thread via `OpenTransactionGateCommand.Execute` (`:17-21`), so it cannot interleave with a synchronous impl run. The CLAUDE.md "unbracketed transport threads" exception (`RailSnapshot.cs:69-76`, `HandleRequest`/`DescribeStatus`) never calls the opener and is not bracketed, so it neither bumps nor compares the epoch. Residual (G3): an impl that pumps messages (modal dialog, `DoEvents`) could let a real click land mid-run; it would be reverted and logged as SECURITY - a fail-safe false positive, identical to today's gate-flag behaviour, not a bypass.

## 6. Tests (net8 NUnit; all link-compiled sources; helper `RestoreDefaults()` in SetUp/TearDown unchanged)

`RailSnapshotTests.cs` (8 new):
1. `Capture_ReadsTheGateEpoch` - `Open()`; `Capture().GateEpoch == TransactionGate.Epoch`. Red: `GateEpoch` does not exist (compile fail).
2. `RestoreIfChanged_OpenThenCloseInsideRun_IsDetectedEvenThoughGateStateIsEqual` - closed snapshot; `Open(); Close();` ; `Assert changed == true`; `IsOpen == false`; `Epoch == snapshot.GateEpoch + 1`. Red: before the change `IsOpen` equal -> returns false.
3. `RestoreIfChanged_CloseThenOpenInsideRun_IsDetected` - `Open()`; snapshot; `Close(); Open();`; changed true; `IsOpen == true`; `Epoch == snapshot.GateEpoch + 1` (the `Open()` before the snapshot is already counted in it; exactly one `Open()` happens after). Red: before the change `IsOpen` is equal -> returns false.
4. `RestoreIfChanged_OpenWhileAlreadyOpenInsideRun_IsDetected` - `Open()`; snapshot; `Open()`; changed true, `IsOpen` still true.
5. `RestoreIfChanged_RestoreDoesNotBumpTheEpoch_AndTheNextBracketIsClean` - closed snapshot; `Open()` (epoch E+1); restore -> true; assert `IsOpen == false`, `Epoch == E+1` (restore added 0); then a NEW `Capture()` + `RestoreIfChanged` -> false.
6. `RestoreIfChanged_RevertToOpen_DoesNotBumpTheEpoch` - `Open()`; snapshot; `Close()`; `var e = Epoch`; restore -> true; `IsOpen == true`; `Epoch == e`.
7. `RestoreIfChanged_EpochOnlyTamper_AlsoDiscardsThePendingChangeAndOverlay` - `ArmPendingChange()`; closed snapshot; `Open(); Close();` restore -> true; `PendingChangeState.Store.State == DiscardedTamper`; `PreviewOverlayState.Store.HasMesh == false`.
8. `Capture_ReadsEpochAndReplayPermitTogether` - `IssueReplayPermit(); Open()` ; snapshot has `ReplayPermitPending == true` and `GateEpoch == Epoch`; `RestoreIfChanged` with no further change -> false (permit capture not regressed).

`TransactionGateTests.cs` (5 new):
9. `Epoch_IncrementsOnEveryOpen_IncludingWhileAlreadyOpen` - `e = Epoch; Open(); Epoch == e+1; Open(); Epoch == e+2`. Red: `Epoch` missing.
10. `Epoch_IsNotChangedByClose` - `Open(); e = Epoch; Close(); Close(); Epoch == e`.
11. `Epoch_NeverDecrements_AcrossOpenCloseCycles` - 5 cycles, each `Epoch` strictly greater after `Open`, equal after `Close`.
12. `RestoreGateState_NeverChangesTheEpoch` - `e = Epoch; RestoreGateState(true)` -> `IsOpen` true, `Epoch == e`; `RestoreGateState(false)` -> `IsOpen` false, `Epoch == e`.
13. `OpenIsNotPublic_AndRestoreGateStateIsNotPublic` - `typeof(TransactionGate).GetMethod("Open", BindingFlags.Public|BindingFlags.Static)` is null and the `NonPublic|Static` lookup is non-null; same for `RestoreGateState`. Red: `Open` is public today.

Expected count: 1061 (after WP-1.1) + 13 = 1074 unit tests (1.4b adds its own). Existing tests are not edited; `Open_IsIdempotent` (`TransactionGateTests.cs:44-50`) still holds (IsOpen true).

## 7. Verification (absolute paths; repo `C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness`)
1. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj -c "Debug R24" -p:SkipAddinDeploy=true` - 0 errors, 0 warnings new.
2. Same with `-c "Debug R25"`.
3. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Core\RvtDevHarness.Core.csproj -c "Debug R24"` and `-c "Debug R25"` - clean.
4. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Mcp\RvtDevHarness.Mcp.csproj -c Debug`; `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Cli\RvtDevHarness.Cli.csproj` - clean.
5. `pwsh -File C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\run-unit-tests.ps1` - `Failed: 0`, total 1061 + 13 = 1074 (if WP-1.1's count differs, the delta must still be exactly +13).
6. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\tests\RvtDevHarness.Tests.Revit\RvtDevHarness.Tests.Revit.csproj -c "Debug R24"` builds (it link-compiles the changed `TransactionGate.cs`/`RailSnapshot.cs`; DogfoodTests `:48` still compiles). Do NOT `dotnet test` it.
7. Prove IVT: `Get-ChildItem -Recurse -Filter 'RvtDevHarness.Shim.AssemblyInfo.cs' C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Shim\obj | Select-String 'InternalsVisibleTo'` shows exactly `RvtDevHarness.Tests.Revit` (or the fallback line exists in `SaveSyncGuard.cs`).
8. Red proof without git: invert assertion 2 (`changed` to `Is.False`) and confirm it fails in a scratch copy; never `git stash/reset/checkout --/clean`.
9. Grep: `Select-String -Path C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Shim\TransactionGate.cs,C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Shim\SaveSyncGuard.cs -Pattern 'public static void (Open|Allow)\('` returns nothing.

## 8. Boundaries

Do not touch any file outside the table, incl. the unit csproj (WP-1.2 may add link-compiled files there). Siblings concurrent: WP-1.2 owns `SessionSecret.cs`, `HttpRouting.cs`, `HttpServer.cs`, `PipeServer.cs`, `ShimApp.cs`, `HttpRoutingTests`, `SessionSecretTests`; WP-1.1 (landing) owns Protocol `Messages.cs`/`ExitCodes.cs`/`HarnessContract.cs`, Core `HarnessCore.cs`, `KernelServices.cs`, `TestFakes.cs`, `MessagesTests.cs`. An unexpected diff there is theirs. No `git stash`, `reset`, `checkout --`, `clean`; retry once on MSB3027/MSB3021.

Rails in scope, quoted from CLAUDE.md (do not weaken):
- "**Transaction gate** (`TransactionGate`, shim): closed at every Revit start. ... There is no protocol path to open it. ... the shim snapshots gate + guard around every hot-loaded execution and reverts any change (`RailSnapshot`, logged as SECURITY)."
- "**Save/Sync guard** (`SaveSyncGuard`, shim): ... only the human ribbon button "Allow Save/Sync" lifts it for the session."
- "**Preview sandbox + replay permit** ... No protocol path issues a permit or opens the gate for a replay." `IssueReplayPermit`/`TryConsumeReplayPermit`/`RevokeReplayPermit` and the permit compare are unchanged; restore never issues a permit.
- "**Trust boundary (design §19.4):** ... the kernel brackets every core `Start`/`Stop` and every UI-thread work item with `RailSnapshot`; ... By design, core code runs **unbracketed** on transport threads."
- Shim stays zero-dependency: no PackageReference added; `InternalsVisibleTo` is an MSBuild item, not a package. No dialogs. No new public member that opens the gate or lifts the guard (`RestoreGateState` is `internal`; `Epoch` is read-only).

Threat model (entry point -> variant -> covering rule):
- Reflection call to `TransactionGate.Open` / `SaveSyncGuard.Allow` from hot-loaded C# (`revit_run`/`query`/`eval`, preview impl, replay): public-binding `GetMethod("Open")` now returns null (5.1 rule 2, test 13); `BindingFlags.NonPublic` reflection still works (`internal` is hygiene, not a boundary) -> caught by the bracket: gate flag compare + epoch compare (5.3), save flag compare unchanged. Brackets: `CommandInvoker.Invoke/InvokePreview/Replay`, `HarnessEventHandler`, `CoreHost` Start/Stop.
- Open-then-close, close-then-open, open-while-open inside one run: epoch compare (tests 2-4).
- Python/pyRevit in-process callers: public reflection now fails; non-public/IronPython private access is WP-1.5's sandbox plus this bracket (epoch exposed read-only for it).
- Tamper OUTSIDE any bracket (background thread/Idling callback after the finally, core on transport threads): out of scope, residual risk documented at `RailSnapshot.cs:54-76`; unchanged.
- Protocol/transport paths (pipe, HTTP, MCP, CLI): none reach the opener; no new op or field added.
- Replay permit: still captured/compared/revoked (5.3 rule 4, test 8).
- Assembly-name spoof of the IVT friend `RvtDevHarness.Tests.Revit` by a hot-loaded impl: covered by WP-1.4b (reserved-name refusal); until 1.4b lands the friend name is spoofable, so 1.4a must not ship to a live install without 1.4b.

## 9. Done
- `TransactionGate.Open` and `SaveSyncGuard.Allow` are `internal` (verification 9 empty; test 13 green).
- `TransactionGate.Epoch` is `public static long`, read-only, incremented by every `Open()`, untouched by `Close()` and `RestoreGateState` (tests 9-12).
- `RailSnapshot` captures `GateEpoch`; open-then-close, close-then-open, open-while-open each return `true`, log SECURITY, leave the gate as the snapshot had it, and the next bracket is clean (tests 2-6).
- Replay permit still captured (test 8, existing permit tests green); `MarkTamper` fires on epoch-only change (test 7).
- Shim builds clean on R24 and R25; Core R24/R25, Mcp, Cli, Tests.Revit build; `run-unit-tests.ps1` `Failed: 0`, 1061 + 13 = 1074.
- Shim csproj (or the documented fallback) makes `RvtDevHarness.Tests.Revit` the only friend (verification 7); no `Tests.Unit`/`Core` friend.
- Diff limited to the six paths in the table.
- Deferred to H1 live check (spike S2): C# reflection tamper via `revit_eval` (NonPublic `Open`, and open-then-close) -> SECURITY line in `rvtharness logs`, gate unchanged afterwards; ribbon "Open Gate" still works after the visibility change.

## 10. Research gaps
- G1 (needs a decision, not a researcher): "the run's commit fails" cannot be delivered in this WP's files - the bracket ignores the restore result (`CommandInvoker.cs:162,240,315`) and on the gate-open path the impl's own transaction has already committed. Proposal: (a) cheap, in `CommandInvoker.cs` (a security file, own WP): capture the `bool` from `RestoreIfChanged` and, when true, replace the returned outcome with `InvokeOutcome.Error(ErrorCodes.Exception, "tamper detected: rails restored; treat any model change from this run as untrusted", stamp: stamp)` - message only, cannot undo the commit; (b) true commit failure needs a shim-owned `TransactionGroup` around gate-open runs rolled back on tamper, a new mechanism needing Revit API research (`TransactionGroup` nesting is already RS-05's topic). Recommend (a) as WP-1.4c after 1.4a/1.4b, (b) as a Phase 3 candidate. Orchestrator to choose.
- G2 UNVERIFIED: the SDK `<InternalsVisibleTo Include="..."/>` MSBuild item is not used anywhere in the repo (repo precedent is `[assembly: InternalsVisibleTo]` in `Cli\AssemblyInfo.cs:3`, `Protocol\AssemblyInfo.cs:3`); verification step 7 proves it, fallback given in 5.4.
- G3 UNVERIFIED (non-blocking): that Revit cannot dispatch a ribbon click while a synchronous `ExternalEvent` handler runs, except if the handler pumps messages; fail-safe either way.
- 1.4b pre-notes (decisions already pinned, evidence): name read from metadata not file name (`AssemblyName.GetAssemblyName` on net48's temp copy `LoaderNet48.cs:103` / bytes path `:147-148`, before `LoadFile` `:114,166`; ALC post-`LoadFromStream` check then `Dispose()` unload `LoaderAlc.cs:101,160`) - `GetAssemblyName(string)` UNVERIFIED in repo, needs researcher; ordinal-IgnoreCase `RvtDevHarness.` prefix (Windows file systems and the CLR compare assembly names case-insensitively, mirroring `LoaderNet48.IsExcluded` `:212-225`); dependencies are not checked (they are already excluded/resolved by `ExclusionPrefixes` and only reachable via the impl); Core exempt via a Core-only entry called from `CoreHost.cs:396` (which has a `last-core.json` SHA-256 verify, `CoreHostLogic`), never from `KernelServices.cs:143,252`, `PreviewDecisions.cs:225`, `ReRunLastCommand.cs:60`; all of those must refuse. Snippet assemblies' names are generated by the CLI - 1.4b must quote them before deciding.
