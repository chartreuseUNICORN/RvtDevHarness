# WP-1.15 - CoreHost leak count and error cover core contexts only [sec]

Branch `feat/kernel-hardening-1.5`. Security-tagged: `CoreHost` is on the CLAUDE.md `security-executor` list. Anchors are quoted TEXT with `path:line` at the current tree. SCOPE CHANGE from the plan's "release the held reference on swap": live E3-X1 (2026-11-16) exonerated the harness (a no-subscribe core was still pinned after Ctrl+N; an idle variant was collected; a Revit-free relay repro was clean), so there is nothing to release. Record: `docs\agent-loop-design.md` §7.3 H1-E3 entry and the E3-X1/X2 block (line 243-254), §9.8. This WP only stops the over-reporting.

## 1. Objective
Make `CoreHost`'s post-swap leak count and its "pinned old core" error cover CORE contexts only, with an accurate message (retained memory, not stale code; points at H1-E3), by tagging core contexts in `LoaderAlc`.

## 2. Plan items covered
Phase 1.5 WP-1.15 (rescoped by the orchestrator, 2026-11-16). H1-E3 follow-up. `ContractVersion` stays 3; no Protocol member added or changed.

## 3. Analog
`src\RvtDevHarness.Shim\CoreHostLogic.cs` (Revit-free, `#if`-free decisions lifted out of `CoreHost` and link-compiled into the unit project, tested in `tests\RvtDevHarness.Tests.Unit\CoreHostLogicTests.cs`; e.g. `CheckContract` returns the operator-facing message as a string that `CoreHost` logs). The new message builder follows it. The registry change follows `LoaderAlc`'s existing `RegistryGate` + `WeakReference` pattern (`LoaderAlc.cs:38-39`, `:211-218`, `:262-265`).

## 4. Files
Six files, one build cluster (Shim only; Core/Cli/Mcp/Protocol untouched).
| Path | New/modify | What changes |
|---|---|---|
| `src\RvtDevHarness.Shim\LoaderAlc.cs` | modify | second registry for core contexts; `isCore` ctor parameter; `CountAliveUnloadedCoreContexts()`; total count unchanged |
| `src\RvtDevHarness.Shim\ImplLoader.cs` | modify | `LoadChecked` passes `coreEntry` as `isCore` and gives a core-flavoured `LoadedImpl` the core counter |
| `src\RvtDevHarness.Shim\CoreHostLogic.cs` | modify | `internal`... NO: `public static string? CorePinnedMessage(int aliveCoreContexts)` |
| `src\RvtDevHarness.Shim\CoreHost.cs` | modify | count via the core-only counter; error text from `CoreHostLogic.CorePinnedMessage` |
| `tests\RvtDevHarness.Tests.Unit\LoaderAlcTests.cs` | modify | registry-split tests (real ALCs) |
| `tests\RvtDevHarness.Tests.Unit\CoreHostLogicTests.cs` | modify | message tests + source pins on how `CoreHost` uses the count |
Nothing else may be touched. NOT edited here (listed so nobody adds them): `RvtDevHarness.Tests.Unit.csproj` (already links `LoaderAlc.cs`, `ImplLoader.cs`, `CoreHostLogic.cs` at `:40-64`; so NO overlap with WP-1.10a's csproj edit), `StatusCommand.cs`, `Messages.cs`, `HarnessContract.cs`, `ShimApp.cs`, `.claude\skills\rvtharness\SKILL.md`, `docs\*` (WP-1.16 owns doc text; see 5.5). Construction sites of `new LoaderAlc(`: src `ImplLoader.cs:153` (path ctor, edited) and `:181` (bytes ctor, unchanged signature); tests: none (grep `new LoaderAlc(` in `tests\` is empty; engineer re-greps). No constructor default resolves to a user location.

## 5. Prescribed changes

### 5.1 LoaderAlc.cs (whole body is `#if NET`; net48 sees an empty file, so `LoaderNet48` is unaffected and needs no edit)
Hooks: `private static readonly List<WeakReference> UnloadedContexts = new List<WeakReference>();` (`:39`), path ctor `public LoaderAlc(string targetDllPath, Action<string, Exception?>? log = null)` (`:73`), `CountAliveUnloadedContexts` (`:211-218`), `Dispose` registration `lock (RegistryGate) { UnloadedContexts.Add(weak); }` (`:262-265`).
1. Add `private static readonly List<WeakReference> UnloadedCoreContexts = new List<WeakReference>();` (same `RegistryGate`). Core contexts live ONLY here; `UnloadedContexts` keeps snippet/impl/replay contexts only.
2. Add `private readonly bool _isCore;`. Path ctor becomes `public LoaderAlc(string targetDllPath, Action<string, Exception?>? log, bool isCore)` (REQUIRED parameter, no default, so a future caller cannot silently under-report; sets `_isCore = isCore`). The bytes ctor (`:120`) leaves `_isCore` false (replay is never a core; `ImplLoader.LoadFromBytes` passes `coreEntry:false` to `CheckBytes`).
3. `Dispose`: replace the registration with `lock (RegistryGate) { (_isCore ? UnloadedCoreContexts : UnloadedContexts).Add(weak); }`. Everything else in `Dispose` (unload, clearing refs, 2 GC passes, the "still alive after GC" log line) is unchanged.
4. `CountAliveUnloadedContexts()` keeps its name, signature and meaning: ALL unloaded contexts (core + other), pruned. Implementation: inside the lock, `RemoveAll(w => !w.IsAlive)` on BOTH lists, return `UnloadedContexts.Count + UnloadedCoreContexts.Count`. (Existing consumers: `ImplLoader.cs:156,182` impl runs' `alcLeaks`, `LoaderAlcTests.cs:102`; their behaviour is byte-for-byte what it was.)
5. Add `public static int CountAliveUnloadedCoreContexts()`: same lock, prune both lists (pruning only one would leave the other growing), return `UnloadedCoreContexts.Count`.
6. Update the class summary paragraph at `:25-29` ("...a pinned OLD core is stale harness code, not merely retained memory") to the accurate statement: requests route only to the current core, so a pinned old core is retained memory; `CountAliveUnloadedCoreContexts` is the core-only figure. Update the `CountAliveUnloadedContexts` summary (`:205-210`) to say it covers core + snippet + impl contexts together and is informational.

### 5.2 ImplLoader.cs
Hook `LoadChecked` (`:149-161`). In the `#if NET` branch:
```
var alc = new LoaderAlc(dllPath, log, coreEntry);
return new LoadedImpl(alc.LoadedAssembly, alc.ImplDir, alc,
    coreEntry ? (Func<int>)LoaderAlc.CountAliveUnloadedCoreContexts : LoaderAlc.CountAliveUnloadedContexts,
    () => { }, alc.DllBytes, alc.PdbBytes);
```
`#else` branch, `LoadFromBytes` and `Load` untouched. Rule: `coreEntry` is true only via `LoadCore` (`:144-147`), whose sole caller is `CoreHost.cs:401`; the tag is chosen by which static method the kernel calls, never by a name, path or op string.

### 5.3 CoreHostLogic.cs (add after `CheckContract`; both TFMs, no `#if`, no Revit)
`public static string? CorePinnedMessage(int aliveCoreContexts)`:
1. `aliveCoreContexts <= 0` -> `null`.
2. Otherwise return exactly (n = the count): `"CoreHost: " + n + " unloaded CORE load context(s) still alive after the core swap. Requests route only to the current core, so a pinned old core is retained memory, not stale code. Snippet and impl contexts are not counted here. Known open item H1-E3 (docs\agent-loop-design.md): Revit itself, or another add-in, can hold the startup core after a document event; the harness has no reference to release."`
3. Pure: no I/O, no throw, ASCII only, no input beyond the int.

### 5.4 CoreHost.cs
Hooks: `var alcLeaks = CountAliveUnloadedContexts();` (`:536`), the `if (alcLeaks > 0) { SafeError("CoreHost: " + alcLeaks + " unloaded load context(s) ... stale code risk ..." }` block (`:542-548`), private `CountAliveUnloadedContexts` (`:645-660`).
1. Rename the private helper to `CountAliveUnloadedCoreContexts` and make its `#if NET` body call `LoaderAlc.CountAliveUnloadedCoreContexts()` (try/catch -> 0 and the net48 `return 0` branch unchanged). Update its call at `:536`. After the edit `LoaderAlc.CountAliveUnloadedContexts` must not appear in `CoreHost.cs`.
2. Replace the `if (alcLeaks > 0)` block with `var pinned = CoreHostLogic.CorePinnedMessage(alcLeaks); if (pinned != null) { SafeError(pinned, null); }`. Keep it logged at the same level (`SafeError`): a pinned core is still worth surfacing, just worded correctly. Nothing else in `Swap` moves (the order Stop -> RevokeOwner -> `DisposeQuietly(oldImpl)` -> count stays; the count must still come AFTER the dispose).
3. `_alcLeaks`, `AlcLeaks` (`:53`, `:95`), the summary key `["alcLeaks"] = (long)alcLeaks` (`:559`) and `RunResultResponse.AlcLeaks` (`:574`) keep their names and now carry the core-only count.

### 5.5 `alcLeaks` decision (consumers checked)
DECISION: keep the field names, change the meaning of the CoreHost-sourced values to "alive unloaded CORE contexts". Not split: a new field is a Protocol change (`Messages.cs` has `AlcLeaks` at `:375`/`:565` and `CoreAlcLeaks` at `:674`) and nothing needs the "other" number (the per-run impl `alcLeaks` already reports the cumulative total unchanged). Consumers: `ShimApp.cs:585` (`CoreAlcLeaks = _coreHost?.AlcLeaks ?? 0`) -> ping, now core-only; `StatusCommand.cs:242` (`alcLeaks {CoreAlcLeaks}` on the `Core:` line) and `:303` (`coreAlcLeaks`) are pass-through, unchanged; `ReloadCoreCommand` prints the summary JSON `alcLeaks` (core-only now); `scripts\h1\Invoke-H1Closeout.ps1:172,334` parse that number (a lower value only, never a parse change); Core `CoreStatus`/`RunHandler.cs:112`/`PreviewHandler.cs:167` pass `outcome.AlcLeaks` through (those are impl-run values from `KernelServices`, unaffected). The unit tests that set `CoreAlcLeaks = 2` (`StatusCommandTests.cs:190`, `MessagesTests.cs:355`) are serializer pass-throughs and stay unedited. No Protocol edit, no `ContractVersion` change, no shim/core contract skew. Doc text left for WP-1.16 to reconcile (flag in the report, do not edit): `.claude\skills\rvtharness\SKILL.md:270` (Core line `alcLeaks`) should say "core contexts only"; `docs\h1-verification-guide.md:1265-1270` and `docs\agent-loop-design.md:582` (H1-E3 row: expect `coreAlcLeaks` <= 1 on R25).

## 6. Tests
Red case for the file set: before the change `LoaderAlc.CountAliveUnloadedCoreContexts` and `CoreHostLogic.CorePinnedMessage` do not exist (does not compile); the engineer also shows each test failing by inverting its assertion or building a copy of the old code. Never `git stash`.

### 6.1 LoaderAlcTests.cs (real ALCs; registries are process-static, so every assertion is a DELTA against a baseline taken in the same test)
Helper pattern: a `[MethodImpl(MethodImplOptions.NoInlining)]` method that loads via `ImplLoader.LoadCore(_scratchDll, null)` (core) or `ImplLoader.Load(_scratchDll, null)` (other), keeps the `Assembly` in a returned holder object (strong ref, so the unloaded context stays alive: the pinned case), and disposes the `LoadedImpl`. Releasing = drop the holder, then up to 20 `GC.Collect(); GC.WaitForPendingFinalizers();` passes as `:97-107` does.
- `PinnedCoreContext_CountsInCoreAndTotal`: baseline `core0`/`all0`; after a pinned core load+dispose, `CountAliveUnloadedCoreContexts() == core0 + 1` and `CountAliveUnloadedContexts() == all0 + 1`. Kills "core not tagged" and "core counter returns total".
- `PinnedOtherContext_CountsInTotalNotCore`: pinned `ImplLoader.Load` -> core delta 0, total delta +1. Kills "everything goes to the core registry" (the over-report this WP fixes).
- `PinnedReplayContext_CountsInTotalNotCore`: pinned `ImplLoader.LoadFromBytes(bytes, null, _scratchDll, null)` -> core delta 0, total delta +1 (the bytes ctor is never core).
- `Mixed_CoreCountIgnoresOthers`: one pinned core + two pinned other -> core delta +1, total delta +3.
- `ReleasedCoreContext_LeavesBothCounts`: after releasing the holder, within 20 GC passes core and total return to baseline (pruning covers the core list; kills "prune only one list").
- `LoadedImpl_FromLoadCore_MeasuresCoreCount`: the `LoadedImpl.AlcLeaksAfterDispose` of a pinned `LoadCore` load equals the core-only count read right after (kills "ImplLoader still passes the total counter for the core entry"); a pinned `Load` run reports the total.
Existing `Dispose_UnloadsCollectibleContext_NoLiveContextsAfterGc` stays green and unedited (it asserts the TOTAL reaches 0).

### 6.2 CoreHostLogicTests.cs
- `CorePinnedMessage_ZeroOrNegative_IsNull` (0, -1).
- `CorePinnedMessage_Positive_NamesCoreOnly_AndIsNotStaleCodeClaim`: for 1 and 7, text contains the count, `CORE`, `retained memory`, `H1-E3`; does NOT contain `stale code risk` or `stale harness code`; DOES contain `not stale code`.
- Source pins (`RepoSource.ReadShim`, `ImplUnloadHostSlotTests.cs:342`; each asserts on how the count is USED):
  - `CoreHost.cs`: `LoaderAlc\.CountAliveUnloadedCoreContexts\(\)` count == 1; `LoaderAlc\.CountAliveUnloadedContexts` count == 0 (kills "swap back to the total"); `CoreHostLogic\.CorePinnedMessage\(alcLeaks\)` count == 1; `stale code risk` count == 0; `unloaded load context\(s\)` count == 0.
  - Ordering: in `CoreHost.cs` the index of `DisposeQuietly(oldImpl, "previous core")` < the index of `CountAliveUnloadedCoreContexts()` call < the index of `CorePinnedMessage(` (kills "count before the dispose").
  - The result of the message is what is logged: regex `var pinned = CoreHostLogic\.CorePinnedMessage\(alcLeaks\);\s*if \(pinned != null\)\s*\{\s*SafeError\(pinned, null\);` count == 1.
  - `ImplLoader.cs`: `new LoaderAlc\(dllPath, log, coreEntry\)` count == 1 and `coreEntry \? \(Func<int>\)LoaderAlc\.CountAliveUnloadedCoreContexts` count == 1; `new LoaderAlc\(dllBytes, pdbBytes, originalDllPath, log\)` count == 1 (replay never tagged core).
  - `LoaderAlc.cs`: `_isCore \? UnloadedCoreContexts : UnloadedContexts` count == 1 (the single tagging point).
  - Protocol untouched: `HarnessContract.cs` matches `ContractVersion\s*=\s*3` count == 1.
Not unit-testable (listed for the human, section 7.5): the live R25 behaviour.

## 7. Verification (repo root `C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness`; pwsh)
1. Baseline BEFORE editing: `pwsh -File C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\run-unit-tests.ps1` -> `Failed: 0`; record Total. After: `Failed: 0`, Total = baseline + the new tests. Repeat: `dotnet test C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\tests\RvtDevHarness.Tests.Unit -c Debug --no-build --filter "FullyQualifiedName~LoaderAlcTests|FullyQualifiedName~CoreHostLogicTests|FullyQualifiedName~ImplUnloadHostSlotTests|FullyQualifiedName~ImplLoaderReservedNameTests"`.
2. Both shim TFMs: `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj -c "Debug R24" -p:SkipAddinDeploy=true` (net48: `LoaderAlc.cs` is empty, `CoreHost.cs` takes the `#else return 0`) and `-c "Debug R25" -p:SkipAddinDeploy=true` -> `0 Warning(s)`, `0 Error(s)`.
3. `dotnet build ...\src\RvtDevHarness.Core\RvtDevHarness.Core.csproj -c "Debug R24"` and `-c "Debug R25"`; `dotnet build ...\tests\RvtDevHarness.Tests.Revit\RvtDevHarness.Tests.Revit.csproj -c "Debug R24"` (it links `LoaderAlc.cs`, `ImplLoader.cs`) -> clean.
4. Greps (`Select-String`, counts): `CoreHost.cs` `LoaderAlc\.CountAliveUnloadedContexts` = 0, `stale code risk` = 0; `LoaderAlc.cs` `UnloadedCoreContexts` >= 4; `Messages.cs` and `HarnessContract.cs` absent from `git diff --stat`; no `TaskDialog|MessageBox` added to any shim file.
5. Human, H1.5 on Revit 2025 (Revit launched by the human; record in the design doc's live-verification log via WP-1.16): start Revit, open a model, run a few snippets (`run`/`query`/`eval`), then `rvtharness reload-core` twice; read `rvtharness status` `Core:` line. Expect `alcLeaks` (core-only) <= 1 (the startup core may still be pinned by Revit); the log's pinned line, if present, is the new text and names core contexts only; snippet contexts that log "still alive after GC" no longer add to it or to the error. Per-run `alcLeaks` in snippet results still reads the cumulative total (unchanged by design). R24: `alcLeaks` stays 0 or 1 as before.
Engineer boilerplate: never `git stash`, `git reset`, `git checkout --` or `git clean` (siblings share the tree); retry a build once on MSB3027/MSB3021 before reporting; use `--no-build` for repeat test runs.

## 8. Boundaries
Do NOT change: `ContractVersion` (3) or any Protocol member; `ErrorCodes`; the order and bracketing of `Swap` (Start under `EnterStart`, `RailSnapshot` around Start/Stop, `RevokeOwner`, hash-verified `last-core.json` autoload); `LoaderNet48` and the net48 path; `CommandInvoker`, `KernelServices`, `ShimApp`, `HarnessEventHandler`; the ImplAlc `Load` override / reserved-name checks (`ImplLoader.ReservedNameViolation`, `CoreEntryReserved`); the per-run impl `alcLeaks` behaviour (still the cumulative total); any csproj. No `PackageReference`, no dialogs, shim stays zero-dependency. Behaviour change is observable only in the count value and the log text; nothing here is a permission input.
Rails in scope, verbatim from CLAUDE.md: "**Trust boundary (design §19.4):** the core is harness code INSIDE the trust boundary ... the kernel brackets every core `Start`/`Stop` and every UI-thread work item with `RailSnapshot`; `last-core.json` autoload is hash-verified before use; the `RvtDevHarness.Shim` assembly stays unresolvable from hot-loaded code." / "Protocol ... Additive changes only (new ops/fields with defaults); never renumber `ExitCodes`." / "It must stay **zero-dependency**". This WP weakens none: it only narrows what a diagnostic counts. Honesty note: the warning is a diagnostic, not a rail, but the new text must not claim more than E3-X1 proved (it says "Revit itself, or another add-in, can hold", sourced to H1-E3, not "never our fault").
Threat model (entry -> variant -> rule):
- Core load entry: `CoreHost.cs:401` `ImplLoader.LoadCore` (via `reload-core` op, `core-reload` from `ShimApp.cs:725`, and `last-core.json` autoload at `OnStartup`) -> all three reach `Swap`/`LoadCore` -> tagged core (5.2); path forms and case do not matter (the tag is the static method, not the path).
- Impl entries: `ImplLoader.Load` from `KernelServices.cs:154,272` (run/query/eval/preview), `ReRunLastCommand.cs:63` (ribbon Re-run) -> `coreEntry:false`, "other" registry. `ImplLoader.LoadFromBytes` from `PreviewDecisions.cs:225` (Accept replay) and the `KernelServices` replay -> bytes ctor, "other".
- Mis-tag risk: an impl cannot reach `LoadCore` (`internal`, sole caller `CoreHost`); a hot-loaded type named like the core is refused by `ReservedNameViolation` for the impl entry. A mis-tag can only hide or inflate a diagnostic count, never open a gate (the count feeds no decision; it is read by `CoreHost`, `ShimApp` ping and the CLI display).
- net48: no unload, count 0 both ways; `LoaderAlc.cs` compiles empty; `CoreHost` `#else` returns 0 (unchanged).
- Status/ping readers (CLI `status`, MCP, H1 script): shape unchanged, value lower or equal.
Concurrent siblings (disjoint from this file set): WP-1.11b (`PySandbox.cs`, `PySandboxDecision.cs`, `PySandboxDecisionTests.cs`) and WP-1.10a (`HumanCommandContext.cs`, `HarnessEventHandler.cs`, `CommandInvoker.cs`, `RvtDevHarness.Tests.Unit.csproj`, `HumanCommandContextTests.cs`). There is NO overlap: this WP needs no csproj edit (all three shim sources are already linked there). Sharing risk only: WP-1.10a's csproj and test edits change the test project build; an unexpected compile failure in files outside the Files table is a sibling mid-edit: wait and rebuild, do not edit it. `ImplUnloadHostSlotTests.cs:238` pins `ImplLoader\.(Load|LoadFromBytes)\(` call counts per shim file: this WP adds no such call (it edits `LoadChecked` internals only), so it stays green; WP-1.10a's `CommandInvoker.cs` edit must not add one either (their concern).

## 9. Done
1. `git diff --stat` over the six Files-table paths is the whole change; `Messages.cs`, `HarnessContract.cs`, the unit csproj, `SKILL.md` and `docs\` are absent from this WP's diff.
2. Section 7.1-7.3 clean (`Failed: 0`, both shim TFMs and both Core TFMs `0 Error(s)`, Tests.Revit builds).
3. Section 7.4 greps hold; every section-6 test exists and each was shown red (inverted assertion or old-code copy), including the three registry-split deltas and the ordering/usage pins.
4. The report states: `alcLeaks`/`coreAlcLeaks` now mean core contexts only (no Protocol change, no shim reinstall skew: this IS a shim change, so it needs `install-shim` with Revit closed plus a human restart before the H1.5 check); the doc lines left for WP-1.16 (5.5); the human row 7.5.

## 10. Research gaps
none. (All APIs used are already in `LoaderAlc.cs`: `WeakReference`, `List.RemoveAll`, `AssemblyLoadContext.Unload`, `GC.Collect`.)
