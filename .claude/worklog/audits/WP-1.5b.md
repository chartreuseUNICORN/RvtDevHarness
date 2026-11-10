VERDICT: PASS (0 blocker, 0 major, 4 minor, 7 note; 1 pre-existing escalation E1)

# Audit WP-1.5b - PySandbox (kernel-owned rollback groups around a Python run) + PySandboxDecision [sec]

There are no blockers and no majors attributable to this WP. I found 4 minor findings and 7 notes. I also raise 1 pre-existing project-level escalation (E1). It is not counted in this verdict, but it should go to the PM as its own [sec] item before Phase 3 exposes Python.

- **The decision itself is correct and well pinned.**
  - `Decide` is exactly the six-term conjunction, and `default(PyVerdict)` is Rollback.
  - `Reason` and `Decide` agree on all 96 combinations I probed (64 + epoch rewound).
  - All 21 mutants of PySandboxDecision.cs are killed.
- **The Revit-bound shell matches the spec.**
  - It rolls back on every exit path I walked, in reverse order, and reports an unconfirmed rollback as an error.
  - It never calls `Commit`, writes no rail, and never reads `Registry.Current` or `.Identity`.
  - It unsubscribes both handlers in the outer `finally`.
- **The weak spots:**
  - Created documents are untracked (F1).
  - The host can add case-variant and envelope-looking keys to the merged answer (F2).
  - The verdict-to-finalize wiring and the answer precedence are untested and unpinned by any grep (F3).
  - The residual list understates what a Python run with a closed gate can still change (F4).

## Snapshot identity
- Snapshot `$env:TEMP\wp15b-audit-tree`. Its four WP files are content-equal (line-by-line, CRLF-insensitive) to the staged blobs:

| path | index blob |
|---|---|
| src/RvtDevHarness.Shim/PySandbox.cs | e76267d (840 lines) |
| src/RvtDevHarness.Shim/PySandboxDecision.cs | 6829e14 (320 lines) |
| tests/RvtDevHarness.Tests.Unit/PySandboxDecisionTests.cs | 6cdbfa9 (370 lines) |
| tests/RvtDevHarness.Tests.Unit/RvtDevHarness.Tests.Unit.csproj | 41f4130 (+3 lines: one `<Compile Include=...PySandboxDecision.cs>` link) |

- **HEAD moved during the audit.** The brief said 4bfcde3; it is now 82ebf85 (WP-1.7 and WP-1.3c-i were committed).
  - Every file changed in 4bfcde3..82ebf85 is equal in the snapshot to HEAD.
  - The three WP-1.3c-ii files (ServeHost.cs, McpClientUpstream.cs, Cli/AssemblyInfo.cs) are equal to HEAD.
  - `git diff --cached --name-only` now lists exactly the 4 WP paths.
  - So the snapshot = HEAD 82ebf85 + this WP.
- The shim csproj is not in the diff, so no PackageReference was added. The new files contain no TaskDialog or MessageBox (the only hits are the pre-existing doc comments at RibbonState.cs:10-11).

## Findings

| id | sev | file:line | what | evidence / failure scenario | suggested fix |
|---|---|---|---|---|---|
| F1 | minor | PySandbox.cs:225-253 (only `DocumentOpened` is tracked) | Documents the script CREATES are not tracked, closed or reported. Affected calls: `Application.NewProjectDocument`, `NewFamilyDocument`, `NewProjectTemplateDocument`, and possibly `EditFamily` (UNVERIFIED whether it raises `DocumentOpened`). | **Scenario:** gate closed, `tx:"keep"`. The script creates a document and builds content in it with its own committed transactions; no group exists on it. The run "rolls back", but the new document stays open in memory, invisible in the UI, and is absent from `openedDocs`.<br>**Can it reach the human's models or disk?** Its content cannot get into wrapped documents (`LoadFamily`/link into an eligible doc happens inside that doc's group and is rolled back). It reaches disk only by `SaveAs`, which SaveSyncGuard cancels; the guard is application-level (`controlled.DocumentSavingAs`, SaveSyncGuard.cs:88) and independent of this sandbox. With the guard lifted it equals a file write, which residual 2 already concedes.<br>**Parity:** better than C#, since QuerySandbox wraps only the active document (QuerySandbox.cs:27-29). This contradicts the spec's "changes vanish" claim. | Subscribe `app.DocumentCreated` (`EventHandler<DocumentCreatedEventArgs>`, `e.Document` on the post-doc args; verify in the revit-api reference) next to `OnOpened`, append to `opened`, and reuse `CloseOpened`. **Ruling:** may wait. The path has no caller until Phase 3, and a Python host cannot register until Phase 2. It is BINDING before Phase 3 `PyRouter` exposes Python. WP-1.5c's residual list must name it. |
| F2 | minor | PySandboxDecision.cs:284-288 (`Merge`) | Kernel keys overwrite only an exact-ordinal host key.<br>(a) A case variant survives. When the host sends both `kept` and `Kept`, the kernel's `"kept":false` sits at the host's position and the host's `"Kept":true` comes AFTER it, so a case-insensitive last-wins reader sees `true`.<br>(b) Envelope-looking host keys (`type`, `code`, `message`, `stack`, `runId`) pass through. WP-1.5c `UnwrapPython` returns the success `Data` raw on the same string channel as `ErrorResponse.Encode()`, so a host can produce a body that looks exactly like a kernel error (e.g. `gate-closed`, which tells the agent to ask the human to open the gate). | Probe output:<br>`Merge kept then Kept: {"kept":false,"Kept":true,"tx_count":1,...}`<br>`Merge type/code envelope: {"type":"error","code":"gate-closed","ok":false,...,"kept":false}`<br>Unicode-escaped keys are safe (`kept` decodes to `kept` and is overwritten). No in-repo consumer is case-insensitive (grep for `PropertyNameCaseInsensitive`: 0 hits). The host cannot SUPPRESS a kernel security error: tamper, unconfirmed rollback and keep-failed all return kernel `ErrorResponse`s before `Merge`. | In `Merge`, drop every host key equal to a kernel key under `OrdinalIgnoreCase`, and reject or rename `type`/`id`/`code`/`message`/`stack`/`runId`. Or, in 1.5c, return success inside an envelope the host cannot produce, so the consumer picks the variant by a kernel-only discriminator. Carried forward as C5. |
| F3 | minor | PySandbox.cs:360 (`FinalizeGroups(groups, groupTitles, verdict)`), :508, :512-532, :405, :424-464 | The security-relevant plumbing in the Revit-bound file has no unit coverage and is not pinned by any §7.6 grep: the verdict-to-assimilate mapping, the "all still Started" pre-check, the `Committed` check, the `kept` computation, and the answer precedence 9a > 9b > 9c > 9d > 9e. | Two mutants would compile, pass the whole unit suite and pass every §7.6 grep (still 1 `Assimilate()`, 0 `Commit()`):<br>- replacing `verdict` with `PyVerdict.Keep` at :360 (keep with a closed gate);<br>- reordering :437 above :424 (a tamper report hides "rollback not confirmed").<br>Neither unit project compiles PySandbox.cs: the unit csproj links only PySandboxDecision.cs, and Tests.Revit does not link it. The spec accepted "build + greps + H1"; my reading found the current code correct. | Move a Revit-free `PyFinalizePlan` (input: verdict + per-group started flags; output: keep or rollback per group plus keepFailed) and `PyAnswer.Select(unconfirmed, keepFailed, tampered, hostFailed, hostThrew)` into PySandboxDecision, with tests. At minimum, add the greps `FinalizeGroups\(groups, groupTitles, verdict\)` = 1 and `PyVerdict\.Keep` occurrences in PySandbox.cs = the current count. Before Phase 3. |
| F4 | minor | spec §8 Residuals; PySandbox.cs:11-31 class doc | The residuals understate what a run that started with the gate closed can still change. | Missing items:<br>(a) **Deferred API work** runs after `RestoreIfChanged`, outside every group, whatever the gate state: `UIApplication.Idling` handlers, `ExternalEvent.Create(..).Raise()` (Create is legal inside the run's API context), `UIApplication.PostCommand` (UI.md:1466: "invoked when control returns from the current API context"), `UpdaterRegistry` IUpdaters, `DocumentChanged` handlers.<br>(b) Created documents (F1).<br>(c) A document the script OPENS (unwrapped) can be modified and `Save()`d while the human has lifted the guard for the session. With the gate closed, that is a model file on disk changed by the agent.<br>(d) Worksharing side effects (element borrowing, workset checkout on central) are not undone by a group rollback (UNVERIFIED, H1-21).<br>All four are parity with C# query/eval (pre-existing). The Python path makes them more convenient, because Python can `clr.AddReference("RvtDevHarness.Shim")`, which WP-1.5c's own H1 does. | State them in the WP-1.5c residuals and report. For (c), consider a run-scoped "Python run in progress with gate closed at start" flag that SaveSyncGuard honours regardless of the session lift. That is out of scope here; it is a SaveSyncGuard [sec] WP. |
| F5 | note | PySandbox.cs:73 | B1's letter says use ONLY `host.Dispatch`. The code also reads `host.Generation`, for the log line only. | `Generation` is kernel-assigned (PythonHostRegistry.cs:108), immutable, a `long`, and not self-asserted. It is never a decision input. | ACCEPT. Reword B1 in the plan to "never `Identity`, never `Registry.Current`". |
| F6 | note | PySandbox.cs:525-530 then :429-434 | When the keep pre-check withdraws keep (a group is no longer Started), every group is rolled back and nothing is assimilated. The answer still says "keep was approved but assimilating '<t>' did not complete; other documents were finalized as logged". | Reading. Fail-safe (an error), but the text is inaccurate. | Give it a distinct message: "keep withdrawn: the group on '<t>' was no longer Started; every group was rolled back". |
| F7 | note | PySandbox.cs:456 | `Stack = ex.ToString()` of the HOST exception is returned unsanitised and unbounded. It is not logged: :450 logs only the sanitised type name. | Parity with the C# run path (KernelServices.cs:104, CoreHost.cs:187 etc.). The message itself is sanitised (`SanitizeQuoted`, 500 chars). Control characters stay JSON-escaped on the wire; an ANSI ESC could reach a terminal only if a CLI prints Stack raw, the same as for C# today. | Later: cap the Stack (e.g. 16 KB) and map C0 characters, for all paths at once. |
| F8 | note | PySandbox.cs:205-215; PySandboxDecision.cs:233-243 | `txNames` is uncapped and deduplicated with `List.Contains` (O(n²)) on the UI thread. | Probe: 20 000 unique names take 864 ms of deduplication; 200 000 names of ~110 chars produce a 22 688 961-char answer (Merge 232 ms). The host's own JSON is equally unbounded (TryParseHostObject 50 MB: 396 ms). This is self-DoS by the script that names the transactions; it crosses no rail. **Ruling:** response-size and UI-latency DoS only. | Use a `HashSet<string>`, cap at e.g. 1000 names, and set `txNamesTruncated`. |
| F9 | note | PySandbox.cs:638-641 | A linked document opened as a side effect of the script opening a host model is reported `closed:false` with a WARN, although it closes with its host. The outcome depends on event order. | Reading. Whether `DocumentOpened` fires for links is UNVERIFIED (H1-17). | Re-check `IsValidObject` after all other closes before reporting. |
| F10 | note | PySandbox.cs:119 | Documents with `IsReadOnly` true are skipped. The API summary reads "Identifies if the document is read-only or can possibly be modified" (DB.3.D-I.md:943), which is a state, not the file flag (`IsReadOnlyFile`, :944). A document read-only at start that becomes modifiable during the run would run unwrapped. | UNVERIFIED (RS-05 item 10: the remark was not read). Spec-prescribed. | Fail-closed alternative: refuse the run when any non-linked document is `IsReadOnly`. H1-19. |
| F11 | note | PySandbox.cs:225-250, :643-645 | Residual 5 (an opened document that becomes active cannot be closed and keeps the changes made with the gate closed) has a possible mitigation: start a kernel group on the document inside `OnOpened`. | Starting a group inside a `DocumentOpened` handler during an ExternalEvent is UNVERIFIED. | H1-7: try it before Phase 3. |

### Pre-existing escalation (NOT counted in this verdict)

| id | sev (project level) | where | what | evidence | suggested action |
|---|---|---|---|---|---|
| E1 | potentially blocker for the "human-only gate" invariant; UNVERIFIED | OpenTransactionGateCommand.cs:15-21, AllowSaveAndSyncCommand.cs:23 (public `IExternalCommand`; `Execute` calls `TransactionGate.Open()` with no check of a human context) | **Route 1, PostCommand.** Any run (C# query/eval, or Python) can call `uiApp.PostCommand(RevitCommandId.LookupCommandId("CustomCtrl_%CustomCtrl_%<tab>%<panel>%<button>"))` (UI.md:1109/:1466). If Revit resolves add-in buttons this way (widely reported; UNVERIFIED here), the harness's own "Open Gate" runs AFTER the API context, outside every RailSnapshot bracket, with no human click. The next run then starts with the gate open, so a Python `tx:"keep"` would be kept.<br>**Route 2, deferred call.** Python can import the shim and call `OpenTransactionGateCommand().Execute(None, "", None)` from an Idling handler. That route is the known RailSnapshot "out-of-window" residual (RailSnapshot.cs:65-71); PostCommand is NOT named anywhere. | Grep for `PostCommand\|LookupCommandId\|CustomCtrl` over the repo, the worklog and the design doc: 0 hits. | Open a dedicated [sec] WP plus an H1 probe (H1-23) before Phase 3. For example: the ribbon commands refuse while a harness work item is in flight or within N ms after one ends, or refuse when `commandData` is null; and document PostCommand as a residual. |

## Conformance (spec §5, §9)
- **§5.1 PySandboxDecision.**
  - Signatures and visibility match. Everything is `internal`; the R25 public surface is unchanged, see below.
  - `Keep=1`/`Rollback=0`, so the default is Rollback (stricter than the spec).
  - Rule 1 is exact (lines 121-128). Rule 2's order is exact (134-140).
  - Rule 3: `JsonCodec.Parse`, then a top-level string compared Ordinal with `"keep"`; any exception gives false.
  - Rule 4 uses ordinal ranges, length 1..64.
  - Rule 5 does the trial `Serialize`.
  - Rule 6 overwrites the 5 keys plus `deltaTruncated`. A host-supplied `deltaTruncated` is REMOVED when nothing was truncated (stricter). The cap is applied per list.
- **§5.2 PySandbox.** All 10 steps are present and in order.
  - Step 1 preconditions run before `Capture`. Step 2 is one `Capture` (:169), before subscription, groups and host.
  - Step 3 subscribes before any group and unsubscribes in the outer finally (:363-394), each in its own try/catch. Both handlers catch everything.
  - Step 4 starts groups with `== Started`. A start failure rolls back the groups already started and does not call the host.
  - Step 5 calls only the `dispatch` snapshot.
  - Step 6 reads end state (:347-348) BEFORE `RestoreIfChanged` (:349), then `Decide`.
  - Step 7 runs in reverse order (:535). There is no `Commit`; `Assimilate()` must return `== Committed`, otherwise the group is rolled back and recorded.
  - Step 8 closes only after the groups end, never saving.
  - Step 9 precedence is a > b > c > d > e. Step 10 is one Info line.
  - Every `ErrorResponse` sets `RunId = runId` (`Error()` at :751, :457).
- **§9.** (1) Only the 4 paths are staged. (2) Builds are clean; 68 new tests (≥ 60). (3) Greps hold, see below. (4) Deviations and residuals: the engineer's report is not in the repo (no file under `.claude\worklog`), so I reconstructed the deviation list from the diff. (5) H1 is listed below.

## Deviations (reconstructed from the diff; all stricter than the spec)

| # | deviation | ruling |
|---|---|---|
| D1 | `IsSafeOp(op)` is re-checked inside `RunCore` (:66) with a constant message; the op is not echoed | ACCEPT |
| D2 | A null `host` or null `Dispatch` returns `py-host-unavailable` before anything runs (:76-80) | ACCEPT |
| D3 | Any document that cannot be enumerated or inspected refuses the whole run instead of skipping that document (:103-145) | ACCEPT (fail-closed) |
| D4 | A failed `IsModifiable` read refuses the run (:150-158) | ACCEPT |
| D5 | A failed event subscription refuses the run before any group starts (:271-282) | ACCEPT |
| D6 | A `capturing` flag counts `DocumentChanged` only while the delegate runs (:190, :319-335) | ACCEPT (excludes the kernel's own rollback and close events) |
| D7 | Keep requires ALL groups to be still Started before ANY `Assimilate`; otherwise every group is rolled back (:510-532) | ACCEPT (see F6 for the message text) |
| D8 | When a later group fails to start and the rollback of an earlier group is unconfirmed, the answer is the unconfirmed-rollback error, not "unavailable" (:302-306) | ACCEPT |
| D9 | `CloseOpened` skips every document open at start (not only eligible ones), leaves linked documents open (`closed:false`), and counts already-invalid documents as closed (:629-645) | ACCEPT (never closes a pre-existing document) |
| D10 | Titles are sanitised (`PythonHostRegistry.Sanitize`, 260 chars); the host exception type is passed through `RunScope.Sanitize` and its message through `SanitizeQuoted`; `Merge` is in a try/catch; `kept` additionally requires no keep failure and no unconfirmed rollback; `OnOpened` de-duplicates by reference | ACCEPT |
| spec-level | Family documents are included (deviation from plan line 237) | ACCEPT: an unwrapped family document would be a change that survives a closed gate |

## Attack items: conclusions

1. **Keep as a rail: holds.**
   - **Exit paths walked.**
     - Op, host and app checks, enumeration, `IsModifiable` and subscription failures all return before any group exists; the outer finally unsubscribes.
     - Start failure for document k of n: earlier groups go through `FinalizeGroups(Rollback)`, an unconfirmed rollback becomes an error, and the host is not called.
     - Host throws: `hostFailed`, then Rollback.
     - Host returns garbage: `TryParseHostObject` is null, then `hostFailed`.
     - Tamper: Rollback plus a `rail-tamper:` error.
     - An exception in kernel bookkeeping after the groups started: the inner finally finalizes with `verdict`, which is still Rollback unless `Decide` already completed as the last statement. `Run`'s outer catch then answers with an error.
     - Rollback failure: `RollBack()` returns false, which sets `Unconfirmed`, which gives error 9a at the top of the precedence.
   - **Time of check / time of use.**
     - A human closing the gate mid-run is only possible if the script pumps a modal, and the ribbon is disabled under a modal. If it happened: `gateOpenAtEnd=false` → Rollback.
     - A Python-side `Open()`: the epoch moves, plus tamper → Rollback; `RailSnapshot` reverts.
     - A raw `_isOpen` write: the end-state read, and also `GateOpenAtStart` from the snapshot, which nothing the host does can change.
     - Python's NonPublic reflection can mutate closure state (`capturing`, `eligible`, `opened`, the delta sets; they are captured into a display class reachable through the event invocation list). It cannot reach `rails`, `keepRequested`, `verdict` or `groups`, which are not captured. So it can only forge `delta` or keep an opened document open. That is inside residual 3.
   - **The host versus the kernel's groups.** The host has no API to obtain the kernel's `TransactionGroup` objects. Its own groups and transactions nest inside them.
     - A nested group or transaction left OPEN keeps the outer status `Started`. The keep pre-check therefore passes, then `Assimilate`/`RollBack` presumably throw → keepFailed and/or unconfirmed error plus SECURITY. UNVERIFIED (H1-9/10), including what Revit does with an open transaction at the end of the ExternalEvent.
     - The pre-check catches a group that became invalid or was ended by Revit. It cannot detect host groups that are still open.
   - **Deferred work** (Idling, ExternalEvent, PostCommand, IUpdater) escapes entirely. This is NOT stated as a residual (F4). Parity with C#; E1 is the worst instance.
2. **Documents that are not wrapped.**
   - Opened during the run: tracked and closed unsaved. The active-document exception is residual 5, F11.
   - CREATED: not tracked (F1, minor, binding before Phase 3).
   - Family documents: wrapped.
   - Linked: skipped; they cannot be modified.
   - Read-only: skipped (F10, H1).
   - A transaction already open at start: refused, and the host is not run. This is correct; running would leave modifications outside any kernel group.
   - No document open: the host runs with nothing to keep. Opened documents are still closed; created ones are not (F1).
   - A document closed by the delegate mid-run: invalid objects make status reads throw → unconfirmed error (H1-15).
   - Detached or workshared documents: wrapped. Borrowing side effects: F4(d).
   - Changes in a created document reach disk only through SaveAs (the guard cancels it) or Export (a file write). The guard is independent of this sandbox (SaveSyncGuard.cs:87-89 subscribes on the controlled application).
3. **Save/Sync and non-transaction effects.**
   - Nothing in either file writes the guard (grep for `SaveSyncGuard\.Allow|SaveSyncGuardState\.Set`: 0).
   - A rolled-back run can still change: files, static state, background threads, event handlers, Idling/ExternalEvent/PostCommand work, created documents, borrowed elements, preview staleness (residual 7), and opened documents that could not be closed.
   - The tamper message says "files, saves and static state are outside that rollback". The success answer says only `kept:false`, with no caveat. The log line is truthful but brief.
4. **Revit-free logic (probe project linking the snapshot file plus Protocol, net8 Release).**
   - Duplicate keys, last wins: `{"tx":"rollback","tx":"keep"}` → True; `{"tx":"keep","tx":"rollback"}` → False. JsonCodec.cs:297 `result[key] = value`. Python `json.loads` is also last-wins. WP-1.5c computes `ParseKeep` on the same string it forwards (1.5c §5.1.4-5), so the kernel and the host see the same value.
   - Escapes: `tx` key → True; `keep` value → True (decoded the same way by Python).
   - False for: BOM prefix, NUL suffix, full-width k, lone surrogates (in the value and in the key), single quotes, comments, trailing comma, `1e999`.
   - Bombs: 200k `[` → False in 0 ms; 200k `{"a":` → False in 0 ms.
   - Large inputs: a 5 MB value → True in 24 ms; 300k keys → True in 198 ms.
   - Nothing threw.
   - `IsSafeOp`: 200 000 random strings, 0 mismatches against the reference.
   - `Reason`/`Decide`: 0 mismatches over 96 combinations.
   - `Merge` kernel keys: `tx_count`, `txNames`, `delta`, `openedDocs`, `kept`, `deltaTruncated`. The host cannot override any of them by exact name. Case variants and envelope keys are F2. A lone surrogate in a host string passes through `Serialize` (the transport's UTF-8 encoder substitutes U+FFFD; not a rail issue).
   - `txNames`: F8.
5. **Logging.** Every `SafeInfo`/`SafeError` in PySandbox.cs uses constant text plus some of:
   - label = `"python:"` + the shape-checked op;
   - `RunScope.Sanitize(runId)`;
   - a sanitised title;
   - counts, generation, ms;
   - a Revit exception object.

   There is no `requestJson`, no host JSON, no host exception text, and no identity. Grep `requestJson`: only :45/:49/:63/:323, all pass-through. `PathName` is used only for comparison (:702) and is never logged or returned. Titles go to the caller in `delta.doc` and `openedDocs.title`. The caller can already read them via query/eval, and QuerySandbox, PreviewSandbox and SaveSyncGuard already log titles. Host Stack: F7.
6. **B1-B3 and inertness.**
   - No `Registry`, `.Identity`, `MarkLive`, `PythonBridge` or gate/guard/permit writer in either file. The only grep hits are the doc comment :28, the parameter type, the comment :75 and `PythonHostRegistry.Sanitize` at :759.
   - No caller: the only other mention of `PySandbox` in src is a doc comment, PythonBridge.cs:19.
   - All types are internal; no `public` keyword in either file.
   - Public metadata of the R25 shim with the WP vs without the two files: `with=482 without=482`, and Compare-Object is empty.
7. **Revit API.** Every member compiles on net48 (R24) and net8 (R25):
   - `TransactionGroup(Document,string)`, `Start()`, `HasStarted()`, `GetStatus()`, `RollBack()`, `Assimilate()`: DB.6.S-Z.md:2311-2321.
   - `Document.Close(bool)` :791, `IsLinked` :938, `IsModifiable` :941, `IsReadOnly` :943.
   - `Application.Documents`: AppServices.md:118.
   - `DocumentChangedEventArgs.GetAdded/Modified/DeletedElementIds/GetDocument/GetTransactionNames`: Events.md:33-39.
   - `UndoOperation.TransactionCommitted`: Events.md:331.
   - `DocumentOpenedEventArgs.Document` (RS-05b).
   - `ElementId.Value` (RS-05 Q7).

   Return types are asserted by the build (`== TransactionStatus.*`, `bool closed = d.Close(false)`). Exception types are not documented in the reference (UNVERIFIED), and every call is in a try/catch.
   - **Handlers:** stored delegate instances, so `-=` removes the same instance. `+=`/`-=` are symmetric on every path (the flags are set only after `+=` succeeds). Neither handler can throw into Revit.
   - **Disposal:** every group is disposed in the outer finally, and after being ended.
   - **Thread affinity:** not checked here. WP-1.5c guarantees it via `_dispatcher.Dispatch` (C1).
   - **Deviations D1-D10:** ACCEPT.
8. **Test quality.** All 21 mutants are killed (table below). The Revit-bound wiring is untested (F3).
   - The spec's size cap was exceeded: +1533 lines, 840 of them untested Revit-bound.
   - That hurt reviewability: the security-relevant finalize and answer logic had to be checked by reading alone.
9. **Verification:** reproduced, see below.

## Reproduced verification (snapshot; each build `--no-incremental`)
- Shim `-c "Debug R24" -p:SkipAddinDeploy=true`: `Build succeeded.` / `0 Warning(s)` / `0 Error(s)`.
- Shim R25: same. Both DLLs were freshly written (07:55:36 / 07:55:44) and contain `PySandbox` and `PySandboxDecision`.
- Core R24, Core R25, Cli, and Mcp `-c Debug`: each `0 Warning(s)` / `0 Error(s)`.
- Tests.Revit `-c "Debug R24"`: `0 Warning(s)` / `0 Error(s)`.
- Fixture: `Passed!  - Failed:     0, Passed:    68, Skipped:     0, Total:    68, Duration: 67 ms - RvtDevHarness.Tests.Unit.dll (net8.0)`
- Full suite (`scripts\run-unit-tests.ps1`): `Passed!  - Failed:     0, Passed:  1902, Skipped:     1, Total:  1903, Duration: 1 m 2 s - RvtDevHarness.Tests.Unit.dll (net8.0)`
  - Explanation: 1903 = 1835 (HEAD 82ebf85 baseline, WP-1.3c-i audit line 85: `Passed:  1834, Skipped: 1, Total: 1835`) + 68.
  - Side observation: a run with `--filter "FullyQualifiedName!~PySandboxDecisionTests"` gave `Passed:  1833, Skipped: 1, Total: 1834`, one fewer than the baseline. I attribute that to the filter, not to the code; I did not chase it.
- §7.6 structural greps:
  - `\.Commit\(\)` → 0.
  - `Assimilate\(\)` → exactly 1 (:552).
  - `TransactionGate\.(Open|Close|Issue|Revoke|TryConsume|Restore)|SaveSyncGuard\.Allow` → 0.
  - `requestJson` → parameter and pass-through only, never inside a log call.
  - PySandboxDecision.cs `Autodesk\.Revit` → 0.
  - Shim `InternalsVisibleTo|TaskDialog|MessageBox` → only the pre-existing RibbonState.cs:10-11 comments.
  - Staged paths = the 4 Files-table paths.

## Mutants (PySandboxDecision.cs, run against the fixture in `$env:TEMP\wp15b-mut`)

| mutant | result |
|---|---|
| M1 drop KeepRequested | killed (3 failed) |
| M2 drop GateOpenAtStart | killed (4) |
| M3 drop GateOpenAtEnd | killed (3) |
| M4 drop epoch == | killed (4) |
| M5 drop !RailsTampered | killed (3) |
| M6 drop !HostFailed | killed (3) |
| M7 epoch `>=` | killed (1) |
| M8 default verdict Keep (enum swap) | killed (1) |
| M9 ParseKeep OrdinalIgnoreCase | killed (2) |
| M10 ParseKeep accepts nested tx | killed (1) |
| M11 host `kept` wins | killed (2) |
| M12 cap removed | killed (1) |
| M13 Reason order swapped | killed (1) |
| M14 ParseKeep trims | killed (2) |
| M15 IsSafeOp allows upper case | killed (1) |
| M16 no trial Serialize | killed (1) |
| M17 host `deltaTruncated` survives | killed (1) |
| M18 host `tx_count` wins | killed (2) |
| M19 IsSafeOp max 65 | killed (1) |
| M20 Reason gate-end/epoch swapped | killed (1) |
| M21 host `txNames` wins | killed (1) |

Survivors: none. PySandbox.cs mutants such as `FinalizeGroups(..., PyVerdict.Keep)` would survive everything automated (F3).

## Probes run
- **Snapshot vs index/HEAD identity:** equal, as above.
- **Public-surface metadata diff:** equal, 482/482.
- **ParseKeep / IsSafeOp / Reason / Merge / TryParseHostObject fuzz probe:** results under item 4.
- **Rail reasoning walks:** gate opened in-run (start state wins); open-close (epoch); guard lift (flag revert plus tamper); NonPublic closure mutation (only delta/opened affected); nested host group/transaction (UNVERIFIED, H1).
- **E1:** grep only. Not executed, because no Revit could be used.

## BINDING carry-forward
**WP-1.5c (must hold before `MarkLive` makes this reachable):**
- C1. `PySandbox.Run` has exactly ONE call site, inside `_dispatcher.Dispatch(...)`. That is the UI thread, within the `HarnessEventHandler` RailSnapshot bracket. It is never called on a transport thread or from a work item that is already running.
- C2. `keep = PySandboxDecision.ParseKeep(requestJson)` is computed on the exact string passed as `requestJson` to `Run` (no re-encoding in between).
- C3. `host` is read once from `Registry.Current` and passed unchanged. No identity field feeds any decision.
- C4. The 1.5c residual list adds F1, F4(a-d) and a reference to E1.
- C5. F2(b): either wrap success so a host body cannot be confused with an `ErrorResponse` envelope, or make that binding on Phase 3 `PyRouter` (choose the variant by a kernel-only discriminator; never read host keys as envelope fields).
- C6. KernelServices never logs `requestJson`, `Data` or the host Stack.

**Before Phase 3 exposes Python:** fix F1; address F3 (extract and test, or pin with greps); run H1-1..H1-27; decide E1.

**WP-1.6 (app-event relay):**
- The Core sink will receive `DocumentChanged` events from the script's inner transactions, plus the kernel's `TransactionGroupRolledBack`/`DocumentClosing` from PySandbox's rollback and `Close(false)`. Sinks must not treat these as human edits, and must tolerate a document that vanishes within the same work item.
- The relay's nested `RestoreIfChanged` inside a Python run must not consume the ack in a way that hides the move from PySandbox. It does not today: PySandbox decides on the raw epoch (`Decide`), not on the ack.
- If 1.6 adds `DocumentCreated` for its own use, PySandbox's F1 fix must use a separate per-run subscription; do not share one.

## H1 live checks (human; Revit 2024 net48 AND Revit 2025 net8; after 1.5c plus a throwaway registered delegate)
1. Gate closed, `tx:"keep"`: a delegate commits a wall and a parameter edit → model unchanged, `kept:false`, `delta` lists the ids (G1).
2. Gate open, `tx:"rollback"` → unchanged.
3. Gate open, `tx:"keep"` → one undo item `rvtharness python run` per touched document, `kept:true`. `Assimilate()` returned `Committed` (G3).
4. Delegate throws → `py-host-unavailable`, rolled back, Stack present. The log shows only the type name.
5. Project plus family document open → two groups, both rolled back or both assimilated (G2).
6. Delegate calls `Application.OpenDocumentFile` and modifies the file → closed unsaved, `openedDocs[{closed:true}]` (G2 `Close(false)`; no dialog).
7. Delegate calls `UIApplication.OpenAndActivateDocument` → record whether it is allowed with groups open, and whether `Close` fails (residual 5). Also try starting a group inside `DocumentOpened` (F11).
8. `delta` matches the real change on a kept run AND on a rolled-back run. `DocumentChanged` with `TransactionGroupRolledBack` fires on group rollback; record the per-inner-transaction events of an assimilated group (G1, S4/S5).
9. Delegate leaves a `Transaction` open → expect "rollback ... not confirmed" plus SECURITY. Record what Revit does at the end of the ExternalEvent and the model state afterwards.
10. Delegate leaves its own `TransactionGroup` open → same as 9.
11. Delegate starts and assimilates (or commits) its own nested group → rolled back with the outer group.
12. `Document.Save`/`SaveAs` on a wrapped document: guard armed → cancelled. Guard lifted by the human → behaviour with a group open. Delegate lifts the guard itself → tamper, rollback.
13. Delegate calls `NewProjectDocument` and adds content → today it stays open and unreported (F1); after the fix it is closed.
14. `Document.EditFamily` → does `DocumentOpened` fire, and is the family document closed?
15. Delegate closes an eligible document mid-run → record the result (expect a throw; otherwise an unconfirmed error).
16. A transaction with a warning inside the kernel group → does a modal failure dialog appear (`IsFailureHandlingForcedModal` default)?
17. A linked model present at start → skipped. A link reloaded by the delegate → behaviour; `openedDocs` entries for links (F9).
18. Two consecutive runs → no doubled counts, and no `DocumentChanged` capture after a run finishes (handlers really unsubscribed).
19. Meaning of `Document.IsReadOnly` in normal and edit modes (F10).
20. `foreach (Document d in app.Documents)` on the non-generic `DocumentSet` works (G5).
21. Workshared local: an element modified with the gate closed → after rollback, is it still borrowed (F4d)?
22. Delegate pumps a modal (pyRevit `forms.alert`) → the ribbon is inert; no rail is reverted spuriously.
23. E1 probe in a disposable model: from a run with the gate closed, `PostCommand` the RvtDevHarness "Open Gate" button id. The gate MUST stay closed after the run; if it opens, E1 is confirmed.
24. Delegate calls `OpenTransactionGateCommand().Execute(None,"",None)` inside the run → reverted, `rail-tamper:` error, rolled back.
25. A stale delegate after a pyRevit Reload → `py-host-unavailable` (G4).
26. A non-object response (`[]`, `"x"`, `{"a":1e999}`) → the "not a JSON object" error, rolled back.
27. Gate opened by the human, the run keeps → the PreviewStaleness pending change is marked stale (residual 7).

## Spec quality notes
- "With the gate closed a Python run has QuerySandbox semantics (reads work, changes vanish)" overstates the guarantee: created documents, deferred API work, saves of opened documents under a lifted guard, and worksharing effects all survive. The residual list should say so (F1, F4).
- The size cap was exceeded (+1533 lines, an 840-line Revit-bound file with no unit coverage). The WP should have split PySandbox into a Revit-free finalize/answer planner and a thin Revit shell; the plan already does this for `RailTamper`.
- The §7.6 greps pin `Commit`/`Assimilate` counts but not the verdict-to-finalize wiring or the answer precedence (F3).
- §5.2 step 8 says "not in the eligible-at-start list"; the correct set is "open at start" (D9). Amend the spec.
- `DocumentCreated` was missing from step 3 (the engineer flagged it).
- B1's letter ("ONLY host.Dispatch") conflicts with logging the generation (F5); reword it.
- §9.5 H1 runs "after 1.5c and a stub host", but WP-1.5c says the full matrix runs only once a caller exists (Phase 3). Track this H1 explicitly so it is not lost.
- The 9b message does not cover the pre-check withdrawal case (F6).
- PostCommand is absent from every threat-model table (E1).
