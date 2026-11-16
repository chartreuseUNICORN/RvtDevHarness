# WP-1.11a - PySandbox decision hardening: case-insensitive Merge, host Stack cap, txNames cap, finalize/answer seam [sec]

Branch `feat/kernel-hardening-1.5`. Security-tagged: goes to `security-executor`. Anchors are quoted TEXT with `path:line` at the current tree; lines shift, text does not. Audit source: `.claude\worklog\audits\WP-1.5b.md` (F2, F3, F7, F8; design decision 8.13, `docs\agent-loop-design.md` §8.3 row 8.13).

## 1. Objective
Make the Python run's merged answer unforgeable by case variants, bound and sanitise the host-controlled `Stack` and `txNames`, and move the verdict-to-finalize and answer-precedence logic into Revit-free members that unit tests (plus source pins) pin against the two surviving 1.5b mutants.

## 2. Plan items covered
Phase 1.5 WP-1.11a (`execution-strategy.md` Phase 1.5 table): closes 1.5b F2 (`Merge` case variants), F3 (finalize/answer wiring untested), F7 (`Stack` unbounded/unsanitised), F8 (`txNames` O(n^2) and uncapped), decision 8.13.

The two surviving mutants (audit F3 and "Mutants" section):
- **M-A**: `FinalizeGroups(groups, groupTitles, verdict)` replaced by `FinalizeGroups(groups, groupTitles, PyVerdict.Keep)` (keep with a closed gate).
- **M-B**: the `if (railsTampered)` block moved above the `if (finalized.Unconfirmed != null)` block (a tamper report hides an unconfirmed rollback).

## 3. Analog
`src\RvtDevHarness.Shim\RailSnapshot.cs` `RailTamper` (`SanitizeQuoted`, `MaxQuotedLength`, `TamperErrorParts`): a Revit-free decision/shaping helper split out next to a Revit-bound shell, with a cut that never splits a surrogate pair. Test style: `tests\RvtDevHarness.Tests.Unit\PySandboxDecisionTests.cs` plus the `RepoSource` source-pin helper used in `ImplUnloadHostSlotTests.cs` (`RepoSource.ReadShim`, `RepoSource.Count`).

## 4. Files
| Path | New/modify | What changes |
|---|---|---|
| `src\RvtDevHarness.Shim\PySandboxDecision.cs` | modify | `Merge` case-insensitive overwrite + `txNamesTruncated`; new `PyTxNameSet`, `PyFinalizePlan`, `PyAnswer`, `PlanFinalize`, `SelectAnswer`, `IsKept`, `SanitizeStack`, `MaxStackLength`, `MaxTxNames` |
| `src\RvtDevHarness.Shim\PySandbox.cs` | modify | handler uses `PyTxNameSet`; `FinalizeGroups` uses `PlanFinalize`; `kept` uses `IsKept`; answer uses `SelectAnswer`; `Stack` uses `SanitizeStack` |
| `tests\RvtDevHarness.Tests.Unit\PySandboxDecisionTests.cs` | modify | tests in section 6 |
Nothing else may be touched. No csproj change: `PySandboxDecision.cs` is already link-compiled in the unit project (`Linked\PySandboxDecision.cs`) and in `tests\RvtDevHarness.Tests.Revit` (`Link="Shim\PySandboxDecision.cs"`), and no new file is created, so both stay valid; the new types must stay Revit-free and net48-compatible (no tuples, no `System.ValueTuple`). Construction sites: `new PyDocDelta(`/`new PyOpenedDoc(` unchanged (only `PySandbox.cs`, tests). No type added here has a constructor or factory resolving to a user location (all in-memory).

## 5. Prescribed changes

### 5.1 PySandboxDecision.cs (namespace `RvtDevHarness.Shim`, all `internal`)
Constants (next to `internal const int MaxIdsPerList = 10000;`):
- `internal const int MaxStackLength = 8192;` `internal const int MaxTxNames = 1000;`

New types and members (signatures exact):
1. `internal sealed class PyTxNameSet` : `internal bool Add(string? name)`, `internal IList<string> Names { get; }`, `internal bool Truncated { get; }`. Backing `List<string>` + `HashSet<string>(StringComparer.Ordinal)`. Rules: null/empty ignored (false); already present -> false (O(1), no growth); `Names.Count >= MaxTxNames` and name is new -> `Truncated = true`, false; else add to both, true. Never throws.
2. `internal readonly struct PyFinalizePlan` : ctor `(bool keep, int keepFailedIndex)`; `internal bool Keep { get; }` (assimilate every group); `internal int KeepFailedIndex { get; }` (-1 none; else the first group no longer Started).
3. `internal static PyFinalizePlan PlanFinalize(PyVerdict verdict, int groupCount, Func<int, bool> isStillStarted)` - mirrors `FinalizeGroups`' pre-check (`PySandbox.cs`: `var keep = verdict == PyVerdict.Keep;` ... `keepFailed = titles[i]; keep = false; break;`):
   1. `verdict != PyVerdict.Keep` -> `(false, -1)`; `isStillStarted` is NOT called.
   2. Keep: for `i = 0 .. groupCount-1` in order, call `isStillStarted(i)`; the first false (or the predicate throwing, or a null predicate) -> `(false, i)` and stop (predicate not called for later indices).
   3. All true, or `groupCount <= 0` -> `(true, -1)`.
4. `internal enum PyAnswer { Success = 0, Unconfirmed, KeepFailed, RailTamper, HostThrew, HostNotObject }`.
5. `internal static PyAnswer SelectAnswer(bool unconfirmed, bool keepFailed, bool railsTampered, bool hostFailed, bool hostThrew)` - the precedence of `PySandbox.RunCore` steps 9a-e, first match wins: `unconfirmed` -> Unconfirmed; `keepFailed` -> KeepFailed; `railsTampered` -> RailTamper; `hostFailed && hostThrew` -> HostThrew; `hostFailed` -> HostNotObject; else Success. (`hostThrew` alone without `hostFailed` is Success, as `if (hostFailed) { if (hostEx != null) ...` today.)
6. `internal static bool IsKept(PyVerdict verdict, bool keepFailed, bool unconfirmed)` => `verdict == PyVerdict.Keep && !keepFailed && !unconfirmed` (same expression as `var kept = verdict == PyVerdict.Keep && finalized.KeepFailed == null && finalized.Unconfirmed == null;`).
7. `internal static string? SanitizeStack(string? text)` - pattern of `RailTamper.SanitizeQuoted` (`RailSnapshot.cs`: cut at the cap, `if (cut && char.IsHighSurrogate(text[length - 1])) length--;`, "..." appended when cut), differing in: cap `MaxStackLength`; `\t`, `\n`, `\r` are kept (a stack trace is multi-line); every other char below U+0020, U+007F-U+009F, U+2028 and U+2029 becomes one space. Null/empty come back unchanged. Pure, never throws.

`Merge` (hook `internal static string Merge(Dictionary<string, object?> host, int txCount, IList<string> txNames, IList<PyDocDelta> delta, IList<PyOpenedDoc> openedDocs, bool kept)`): add a LAST optional parameter `bool txNamesTruncated = false` (existing 6-argument callers and tests keep compiling). Behaviour:
1. `private static readonly HashSet<string> KernelKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "tx_count", "txNames", "delta", "openedDocs", "kept", "deltaTruncated", "txNamesTruncated" };`
2. Before writing any kernel key, remove every host key `k` with `KernelKeys.Contains(k)` (iterate a `new List<string>(target.Keys)` copy). This REPLACES `target.Remove("deltaTruncated")` in the else branch (that case-exact removal is subsumed). `Kept`, `KEPT`, `TX_COUNT`, `txnames`, `DeltaTruncated` all disappear; non-kernel keys (`type`, `code`, `a`) are untouched (envelope keys stay out of scope, see section 8).
3. `names`: built from `txNames` through a fresh `PyTxNameSet` (so the cap and ordinal dedupe hold even for a caller that did not use one); `truncated flag = txNamesTruncated || set.Truncated`. Null list or null item treated as empty/skipped (as today).
4. `target["txNamesTruncated"] = true` only when that flag is set; otherwise the key is absent (it is a kernel key, so a host-supplied one is removed by rule 2).
5. Existing keys, per-list id cap, `deltaTruncated` logic and `JsonCodec.Serialize(target)` unchanged.

### 5.2 PySandbox.cs (Revit-bound; edit only the quoted regions)
1. `var txNames = new List<string>();` -> `var txNames = new PyTxNameSet();`. In `OnChanged`, replace the `foreach (var name in names) { if (!string.IsNullOrEmpty(name) && !txNames.Contains(name)) { txNames.Add(name); } }` body with `txNames.Add(name);` (null check on `names` stays).
2. `FinalizeGroups`: replace `var keep = verdict == PyVerdict.Keep;` and the whole `if (keep) { for ... stillStarted ... }` pre-check block with:
   `var plan = PySandboxDecision.PlanFinalize(verdict, groups.Count, i => GroupStillStarted(groups[i], titles[i]));`
   `var keep = plan.Keep; if (plan.KeepFailedIndex >= 0) { SafeError("python sandbox: the group on '" + titles[plan.KeepFailedIndex] + "' is no longer Started; keep is withdrawn and every group is rolled back."); keepFailed = titles[plan.KeepFailedIndex]; }`
   and add `private static bool GroupStillStarted(TransactionGroup group, string title)` holding the existing try block verbatim (`groups[i].HasStarted() && groups[i].GetStatus() == TransactionStatus.Started`, catch logs `"python sandbox: could not read the status of the group on '" + title + "'."` and returns false). The rollback/assimilate loop below it is unchanged (`Assimilate()` count stays 1, `Commit()` count 0).
3. `var kept = verdict == PyVerdict.Keep && ...` -> `var kept = PySandboxDecision.IsKept(verdict, finalized.KeepFailed != null, finalized.Unconfirmed != null);`
4. Replace the four answer blocks (`if (finalized.Unconfirmed != null)` ... `if (hostFailed) { ... }`) with
   `switch (PySandboxDecision.SelectAnswer(finalized.Unconfirmed != null, finalized.KeepFailed != null, railsTampered, hostFailed, hostEx != null))`
   whose cases `return` the same four existing expressions byte-for-byte (messages, codes, `RunId = runId`, the `SafeError` type-name line); `PyAnswer.Unconfirmed` passes `finalized.Unconfirmed!`; `PyAnswer.Success: break;`; a `default:` returning `Error(ErrorCodes.Exception, "python sandbox: unexpected answer state", runId)`. The F6 message wording for a withdrawn keep is NOT changed here.
5. `Stack = SafeToString(hostEx),` -> `Stack = PySandboxDecision.SanitizeStack(SafeToString(hostEx)),`.
6. The `Merge` call -> `PySandboxDecision.Merge(hostObj!, txCount, txNames.Names, deltas, openedDocs, kept, txNames.Truncated)`.
No other line changes: no rail read/write, no `Commit`, no new Revit API call (everything used is already in the file). The verdict is still produced only by `PySandboxDecision.Decide`.

Error paths: `PlanFinalize` and `SanitizeStack` never throw (predicate exceptions fail closed to "not started" = rollback); `Merge` keeps its existing try/catch call site (`PySandbox.cs` "Unreachable after TryParseHostObject validated").

## 6. Tests (`PySandboxDecisionTests.cs`, NUnit; append in new `// ---- WP-1.11a` sections)
Red case for the whole file: before the change none of the new members exist, so the file does not compile; the engineer also shows each test below failing by temporarily inverting its assertion (or against a copy of the old code; never stash).
Merge:
- `Merge_CaseVariantsOfEveryKernelKey_AreRemoved` (TestCase per key and variant: `Kept`, `KEPT`, `Tx_Count`, `TXNAMES`, `Delta`, `OPENEDDOCS`, `deltaTruncated`, `DELTATRUNCATED`, `TxNamesTruncated`): host `{"<variant>":true,"a":1}`; merged has exactly one key equal to the kernel spelling under `OrdinalIgnoreCase` (use `merged.Keys.Count(k => string.Equals(k, kernel, OrdinalIgnoreCase)) == 1` and that key is the kernel spelling), `merged["kept"] == false`. Red: today `Kept` survives (audit probe `{"kept":false,"Kept":true,...}`).
- `Merge_NonKernelHostKeys_Survive`: `a`, `type`, `code` kept (pins that only kernel keys are removed).
- `Merge_TxNames_DedupedAndCapped_SetsTxNamesTruncated`: 1,500 distinct names + duplicates -> `txNames` count `PySandboxDecision.MaxTxNames` (1000), first-seen order, `txNamesTruncated == true`; exactly 1000 distinct -> key absent; duplicates alone -> absent.
- `Merge_TxNamesTruncatedParameter_SetsKey`: 3 names + `txNamesTruncated: true` -> key present true; host-supplied `txNamesTruncated:true` with parameter false -> key absent.
- Existing `Merge_*` tests must stay green unchanged (6-argument calls).
`PyTxNameSet`: `Add_DuplicateIsIgnored_AndNullEmptyIgnored`; `Add_StopsAtMaxTxNames_SetsTruncatedOnlyOnTheNewName`; `Add_TwentyThousandUniqueNames_FinishesQuickly` (assert Names.Count == 1000 and the loop's `Stopwatch` < 2 s; the old `List.Contains` path took 864 ms for 20k and unbounded growth: F8).
`PlanFinalize` (kills M-A at the logic level):
- `PlanFinalize_Rollback_NeverCallsPredicate_KeepFalse` (counter == 0).
- `PlanFinalize_Keep_AllStarted_KeepsEveryGroup`; `PlanFinalize_Keep_ZeroGroups_Keeps`.
- `PlanFinalize_Keep_FirstNotStarted_WithdrawsAndStops` (groups 3, index 1 false -> `(false, 1)`, predicate calls == 2).
- `PlanFinalize_Keep_PredicateThrows_FailsClosed`; `PlanFinalize_Keep_NullPredicate_FailsClosed`.
- `PlanFinalize_DefaultVerdict_IsRollback`: `PlanFinalize(default(PyVerdict), 2, _ => true).Keep` is false.
`SelectAnswer` (kills M-B): `SelectAnswer_Precedence_FullTruthTable` loops all 32 input combinations against an independent reference ladder written in the test; plus named cases `Unconfirmed_BeatsRailTamper` (exactly M-B: unconfirmed+tampered -> Unconfirmed), `KeepFailed_BeatsRailTamper`, `RailTamper_BeatsHostThrew`, `HostThrew_OnlyWhenHostFailed`, `HostFailedNoThrow_IsHostNotObject`, `AllFalse_IsSuccess`.
`IsKept`: `IsKept_TruthTable` (8 combos with verdict Keep/Rollback); `IsKept_RollbackNeverKept`.
`SanitizeStack`: `SanitizeStack_NullEmpty_Unchanged`; `SanitizeStack_KeepsTabLfCr_MapsOtherControls` (`"a\tb\r\nc\u001bd\u0085e\u2028f\u007fg"` -> `"a\tb\r\nc d e f g"`); `SanitizeStack_CutsAtMaxStackLength_AppendsEllipsis` (length `MaxStackLength + 3`, ends `...`); `SanitizeStack_ExactlyCap_Unchanged`; `SanitizeStack_NeverSplitsSurrogatePair` (cap-1 `a`s + U+1F600 -> no lone high surrogate before `...`).
Source pins (use `RepoSource.ReadShim("PySandbox.cs")`; kills M-A and M-B at the call site, where unit logic cannot see): `PySandbox_FinalizeWiring_IsPinned` asserts `RepoSource.Count` of: `FinalizeGroups\(groups, groupTitles, verdict\)` == 1; `FinalizeGroups\(groups, groupTitles, PyVerdict\.Rollback\)` == 1; `FinalizeGroups\(` == 3 (two calls and the definition); `PyVerdict\.Keep` == 1 (only the log expression `verdict == PyVerdict.Keep ? "KEEP FAILED"`); `PySandboxDecision\.PlanFinalize\(verdict, groups\.Count,` == 1; `PySandboxDecision\.IsKept\(verdict, finalized\.KeepFailed != null, finalized\.Unconfirmed != null\)` == 1; `PySandboxDecision\.SelectAnswer\(finalized\.Unconfirmed != null, finalized\.KeepFailed != null, railsTampered, hostFailed, hostEx != null\)` == 1; `PySandboxDecision\.SanitizeStack\(SafeToString\(hostEx\)\)` == 1; `\.Assimilate\(\)` == 1; `\.Commit\(\)` == 0; `txNames\.Contains` == 0. Red: M-A changes the first three counts, M-B (blocks reordered back) removes the `SelectAnswer` call text.

## 7. Verification (repo root `C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness`; pwsh)
1. Baseline BEFORE editing: `pwsh -File C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\run-unit-tests.ps1` -> `Failed: 0`; record Total. After: `Failed: 0`, Total = baseline + the new tests. Repeat runs: `dotnet test C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\tests\RvtDevHarness.Tests.Unit -c Debug --no-build --filter "FullyQualifiedName~PySandboxDecisionTests"`.
2. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj -c "Debug R24" -p:SkipAddinDeploy=true` and `-c "Debug R25" -p:SkipAddinDeploy=true` -> `0 Warning(s)`, `0 Error(s)`.
3. `dotnet build ...\src\RvtDevHarness.Core\RvtDevHarness.Core.csproj -c "Debug R24"` and `-c "Debug R25"`; `dotnet build ...\src\RvtDevHarness.Mcp\RvtDevHarness.Mcp.csproj -c Debug`; `dotnet build ...\src\RvtDevHarness.Cli\RvtDevHarness.Cli.csproj -c Debug`; `dotnet build ...\tests\RvtDevHarness.Tests.Revit\RvtDevHarness.Tests.Revit.csproj -c "Debug R24"` (links `PySandboxDecision.cs`: must still compile on net48) -> clean.
4. Greps (`Select-String`, counts): `PySandbox.cs` counts exactly as the section-6 source pin; `PySandboxDecision.cs` `Autodesk\.Revit` = 0; shim `*.cs` `TaskDialog|MessageBox|InternalsVisibleTo` no new hit.
Engineer boilerplate: never `git stash`, `git reset`, `git checkout --` or `git clean` (siblings share the tree); retry a build once on MSB3027/MSB3021 (file in use) before reporting; use `--no-build` for repeat test runs.

## 8. Boundaries
Do NOT change: `ContractVersion`/Protocol, any csproj, `HarnessEventHandler.cs`, `SaveSyncGuard*.cs`, `AppEventRevitSource.cs`, the ribbon commands, `RailSnapshot.cs`, `TransactionGate.cs`, `KernelServices.cs`, `PythonBridge.cs`, `PythonHostRegistry.cs`; nothing in `PySandbox.cs` outside the quoted regions (no `DocumentCreated` handling = WP-1.11b, no save refusal = WP-1.12, no F6 message change, no envelope-key (`type`/`code`/`message`/`stack`/`runId`) filtering: the `core.py` success envelope already nests host keys under `Data`). `Decide`/`Reason` untouched.
Rails in scope, verbatim from CLAUDE.md: "**Python runs** (`PySandbox`/`PySandboxDecision`, `PythonBridge`/`PythonHostRegistry`, shim): a Python run executes only through `PySandbox` on the UI thread, inside one kernel-owned rollback group per open document. Its changes are kept only when the request asked to keep, the human-opened gate was open at the start and at the end of the run, the gate epoch did not change, the rails were untouched and the host did not fail; otherwise everything is rolled back. No protocol path opens the gate for Python." And: "The decision is made on the loaded TYPE in `CommandInvoker.Invoke`, never on the request's op string." and "It must stay **zero-dependency**" (no PackageReference; no dialogs).
Threat model (entry -> variant -> rule):
- Host response JSON (the only host-controlled data in `Merge`): key `kept` in any case (`Kept`, `KEPT`), `tx_count`/`txNames`/`delta`/`openedDocs`/`deltaTruncated`/`txNamesTruncated` in any case, Unicode-escaped spellings (decoded by `JsonCodec.Parse` before `Merge`, so same rule) -> 5.1 rule 2 removes them under `OrdinalIgnoreCase`; `kept` can only be written by the kernel from `IsKept`.
- Host exception `Stack` (thrown host; the host cannot reach it any other way) -> `SanitizeStack`, capped 8192 + "...", controls mapped.
- Host-named transactions via `DocumentChanged` (script's own commits) -> `PyTxNameSet`, ordinal dedupe, cap 1000, `txNamesTruncated`; element-id lists keep the existing 10000 cap.
- Verdict path: every group-ending decision flows through `Decide` -> `PlanFinalize`; a host that fails, tampers, or leaves a group not Started can only lower to Rollback; the predicate reading the group status is kernel-only.
- Entry points guarded: `PySandbox.Run` (single call site `KernelServices.InvokePython`, via /core/py and Core `InvokePython`); no transport, runner type or path form feeds these members other than through that call.
Concurrent siblings: WP-1.13 (`PythonHostRegistry.cs`, `PythonHostRegistryTests.cs`) and WP-1.14 (`RequestDispatcher.cs`, `PythonBridge.cs`, `HarnessContract.cs`, `RequestDispatcherUiThreadTests.cs`) run in parallel; their files are disjoint from this table. WP-1.10 (`HarnessEventHandler.cs`, ribbon commands, `HumanCommandContext.cs`), later WP-1.11b/1.12 (`PySandbox.cs`) are not concurrent; an unexpected diff outside the Files table is a sibling's, not this WP's. If the unit build fails inside `PythonHostRegistry.cs`/`PythonBridge.cs`, that is a sibling mid-edit: wait and rebuild, do not edit them.

## 9. Done
1. `git diff --stat` over the three Files-table paths is the whole change; no untracked file.
2. Section 7.1-7.3 clean (`Failed: 0`, all builds 0 errors, Tests.Revit builds).
3. Section 7.4 grep counts and the `PySandbox_FinalizeWiring_IsPinned` pins hold; M-A and M-B demonstrated red (each mutant applied to a COPY or inverted assertion, shown failing, then removed).
4. Every section-6 test exists with its stated assertion; the `Merge` case-variant test is red against the old `Merge`.
5. Report lists: not unit-testable = the `GroupStillStarted` lambda body and the `switch` bodies (Revit-bound, pinned by grep and H1-5/H1-9..11 of the 1.5b audit), and the added 1.5b-audit F6/envelope-key/F1 items as untouched.

## 10. Research gaps
none (every Revit call used already exists in `PySandbox.cs`; the new code is BCL: `HashSet<string>`, `StringComparer`, `Func<int,bool>`, `char.IsHighSurrogate`, already used in the repo).
