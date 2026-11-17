# Audit WP-1.11b: PySandbox tracks, closes and reports the documents a Python run creates [sec]

VERDICT: FAIL (0 blocker, 1 major, 4 minor, 9 note)

Auditor: independent, fresh context, 2026-11-16. Nothing was fixed. (Saved by the orchestrator from the auditor's
returned text; the auditor's tools could not write report files.)

- Mutants ran in a scratch copy (`git archive HEAD` + the three WP files):
  `...\scratchpad\audit-1.11b\repo`, runner `...\audit-1.11b\mutate.ps1`, definitions `muts.json`, `muts2.json`.
- The real tree was untouched: `PySandbox.cs` md5 B88FEB7017E043254D5570AEFC3EA4DA before and after.
- The source pins read the scratch copy. Pin-only mutants O2, S5, L1 and L3 were killed there.

## Scope and provenance

- The WP diff is the three Files-table paths: `PySandbox.cs` (+186), `PySandboxDecision.cs` (+250) and
  `PySandboxDecisionTests.cs` (+418).
- Sibling changes are not under audit:
  - WP-1.10a: `CommandInvoker.cs`, `HarnessEventHandler.cs`, `HumanCommandContext*.cs`, and the `HumanCommandContext.cs` link line in both csproj files.
  - WP-1.15: `CoreHost*.cs`, `ImplLoader.cs`, `LoaderAlc.cs` and their tests.
- `AppEventRevitSource.cs` has no diff.
- Guard greps:
  - `PySandboxDecision.cs`: `Autodesk.Revit` 0.
  - `PySandbox.cs`: `.Close(` 2, `.Commit()` 0, `PyVerdict.Keep` 1.
  - No new `TaskDialog`, `MessageBox`, `InternalsVisibleTo`, `ValueTuple`, `PackageReference`, `Save(`, `SaveAs` or `Synchronize`.
  - The only new `keep` is doc-comment prose, which blanking strips, so the stripped `\bkeep\b == 2` pin stays green.

## Orchestrator additions

- **OnOpened dedupe:** uses `SameDocumentByEquals(known, d)`, which calls `a.Equals(b)` (`PySandbox.cs:236`, `:837`).
  Pinned by `PySandbox_OpenedDedupe_UsesEquals_NotReferenceEquals`. ACCEPT; the pin is weak, see F4.
- **No new fixture cases:** none were added.
- **N-A2 from the WP-1.11a audit:** implemented.
  - The raw pins `\b(?:out|ref|in)\s+keep\b == 0` and `\(\s*keep\s*,` == 0 are in.
  - Char literals are blanked before strings.
  - Mutant M-R (`'"'` with `out keep`) is KILLED; mutant `(keep, _) = (true, 0)` is KILLED.
- **The one remaining `ReferenceEquals`** (`PySandbox.cs:855`) is the fast path
  `ReferenceEquals(candidate, sandboxed) || candidate.Equals(sandboxed)`. It cannot produce a false negative, so it is legitimate.

## Engineer additions beyond the spec

- **`PyCreatedDocSet.Add` hash-throw fallback: ACCEPT.** A probe test, `Add_HashThrows_StillTracked_NoThrow`, does not throw, records the document twice and leaves `Incomplete` false. That fails safe: on the second pass the document is invalid, so it gets `AlreadyGone` and is reported `closed`. No repo test covers it (N8).
- **`CloseCreated(UIApplication? uiApp, ...)`** (`PySandbox.cs:721`): ACCEPT. A null `uiApp` sets `activeOrUnknown = true`, so the document is never closed (fail closed).

## Findings

### F1 (major): the CloseCreated pins check call text, not how results are used

**Where:**
- `PySandboxDecisionTests.cs`: `PySandbox_CreatedDocs_WiringIsPinned` and `PySandbox_CloseCreated_CloseIsGatedByTheDecision`.
- `PySandbox.cs`: lines 734, 738, 749, 756, 760, 775 and 789.

**Problem:** the pins count call text only. Spec §6 requires pinning how the results are used. Each of these
mutants passes all 148 tests:

| Id | Mutant |
|---|---|
| A1 | `action = PyCreatedAction.Close;` added after `DecideCreated` |
| A2 | `switch (PyCreatedAction.Close)` |
| A3 | `active == null ? false : ...` |
| A4 | `!active.Equals(d)` |
| A5 | `knownInvalid = true \|\| !d.IsValidObject` |
| A6 | `stillValid = false && ...` |
| A7 | `new PyCreatedDoc(title, PyCreatedState.Closed)` |
| A8 | `kept = true;` at the top of `CloseCreated` |
| A9 | `kept = false;` at the top of `CloseCreated` |
| A10 | `knownInvalid = true;` in the catch |

**Failure scenarios:**
- A1/A2: a kept run that the human approved has its documents closed and its unsaved work lost, and the active document is closed too.
- A5/A7: a rollback run leaves the documents open but reports them `"closed"` and logs no SECURITY line, which is a false all-clear.
- A8: a rollback run leaves the documents open and reports them `"kept"`.

**Fix (test-only):** pins on the `CloseCreated` slice:

| Pin | Count |
|---|---|
| `switch \(action\)` | 1 |
| `\baction\s*[\|&^+-]?=(?!=)` | 1 |
| `knownInvalid = !d\.IsValidObject;` | 1 |
| `\bknownInvalid\s*=(?!=)` | 2 |
| `activeOrUnknown = active == null \? true : active\.Equals\(d\);` (see the orchestrator decision on N3) | 1 |
| `stillValid = d\.IsValidObject;` | 1 |
| `\bstillValid\s*=(?!=)` | 3 |
| `\bcloseReturned\s*=(?!=)` | 2 |
| `result\.Add\(new PyCreatedDoc\(title, state\)\);` | 1 |
| `new PyCreatedDoc\(` (the second occurrence is `PyCreatedState.LeftOpen`) | 2 |
| `\bkept\s*[\|&^]?=(?!=)` | 0 |

### F2 (minor): the subscription, handler and order pins are text-only

**Where:** `PySandboxDecisionTests.cs` `PySandbox_CreatedDocs_WiringIsPinned`; `PySandbox.cs` lines 263, 274, 300, 414 and 444.

**Surviving mutants:**

| Id | Mutant | Effect |
|---|---|---|
| S1 | `createdSubscribed = true;` removed | the handler leaks |
| S2 | `if (d.IsFamilyDocument) return;` added | family documents are never tracked |
| S3 | `(o, e) => { }` as the handler | nothing is tracked |
| S4 | `MarkIncomplete` removed from the catch | an incomplete set is not flagged |
| O1 | an extra `CloseCreated(uiApp, created, false)` before `FinalizeGroups` | documents are closed before groups end |

**Failure scenario (S2/S3):** with the gate closed, a host calls `EditFamily` and the family document is left open,
modified and unreported, with no `Incomplete` flag.

**Fix (test-only):**

| Pin | Count |
|---|---|
| `app\.DocumentCreated \+= createdHandler;\s*createdSubscribed = true;` (multiline) | 1 |
| `if \(createdSubscribed\)` | 1 |
| `new EventHandler<DocumentCreatedEventArgs>\(OnCreated\)` | 1 |
| `\bCloseCreated\(` | 2 |
| `created\.MarkIncomplete\(\)` | 2 |
| `return;` in the `OnCreated` slice | 1 |

### F3 (minor, spec gap): createdDocs is reported only on the success answer

**Where:** `PySandbox.cs:478-519` versus `:524`.

**Problem:** `createdDocs` appears only on the success answer. On HostThrew, HostNotObject, RailTamper, KeepFailed
and Unconfirmed, a `leftOpen` document shows up only in the SECURITY log.

**Failure scenario:** the host creates a document, makes it impossible to close, then raises. The caller gets
`PyHostUnavailable` with no hint that a document is still open.

**Fix:** append a count of still-open documents to the error messages.

### F4 (minor): the OnOpened pin checks text only

**Where:** `PySandboxDecisionTests.cs` `PySandbox_OpenedDedupe_UsesEquals_NotReferenceEquals`; `PySandbox.cs:837`.

**Surviving mutants:**
- E1: `... && a.Equals(b) && a == null`
- E2: `(object)a == (object)b && a.Equals(b)`

**Impact:** harmless. A document can be listed twice in `openedDocs`.

**Fix:** pin the exact line `return a != null && b != null && a\.Equals\(b\);` == 1.

### Notes

| Id | Where | Note | Suggested action |
|---|---|---|---|
| N1 | `PySandbox.cs:721-808` vs `:683` | `CloseCreated` has no `openAtStart` guard, unlike `CloseOpened`. It is not reachable per P14-1. If it ever became reachable, `Close(false)` would silently discard the human's work. | Skip a document that is in `openAtStart`. |
| N2 | `PySandbox.cs:361-384`, `47-59` | A throw between the host's return and line 444 skips `CloseCreated`. This is the pre-existing shape `CloseOpened` already has. | Optional: close from the outer `finally` when not finalized. |
| N3 | `PySandbox.cs:748-749` | With no active document (Revit home screen), every created document is `leftOpen`, although P14-1 says it would be safe to close them. | Spec decision: treat "no active document" differently from "unreadable". |
| N4 | `PySandboxDecision.cs` Merge | "Non-closed first" ranks Kept and LeftOpen equally, so 150 Kept plus 1 LeftOpen drops the stuck document from the report. | Order LeftOpen, then Kept, then Closed. |
| N5 | `PySandboxDecision.cs` KernelKeys | Forgery probes held. The lookalike key `createdDocſ` survives next to the real key (the same class as 1.11a N5). | Document that keys are matched ordinally. |
| N6 | `PySandbox.cs:414-424` | If `-=` throws, the closure leaks for the session. Memory only. | None. |
| N7 | design | Documents created outside the subscription window (Idling, ExternalEvent, idle-time PostCommand) are not tracked. | Record as a §9 residual. |
| N8 | `PySandboxDecisionTests.cs` | No test covers the `Add` hash-throw fallback. | Add an Unhashable FakeDoc test. |
| N9 | `PySandbox.cs:25`, `:42` | Stale doc text: "Inert until WP-1.5c", and the class summary's key list omits `createdDocs`. | Docs sweep. |

## Mutant results

Baseline: 148/148.

**Survived:**
- A1-A10 (F1)
- O1, S1-S4 (F2)
- E1, E2 (F4)

**Killed:**
- L1 (Close before the switch)
- L2 (Close in `default:`)
- L3 (catch sets `activeOrUnknown = false`)
- O2
- S5
- K1-K6
- D1-D3
- N-A2a, N-A2b

## Reproduced verification

- Real tree, unit suite: 2583 passed, 1 skipped, 2584 total, 0 failed. The count includes in-flight WP-1.10a tests.
- WP test delta: the test-attribute count went from 111 to 148 (+37), which matches the engineer's report.
- `PySandboxDecisionTests` filter: 148/148, in both the real tree and the scratch copy.
- Builds, all with 0 warnings and 0 errors:
  - Real tree: Shim R24 and R25.
  - Scratch copy: Core R24/R25, Mcp, Cli, Shim R24/R25, Unit, and Tests.Revit R24 (HEAD plus the WP files).
- Real-tree Tests.Revit R24 failed with CS0103 `HumanCommandContext`. That was WP-1.10a's missing link line, which has since been added.

## Live rows (HUMAN, H1.5, not run)

Spec §7.5 (a)-(c), on R24 and R25:
- new-project rollback gives `closed`;
- new-project keep gives `kept`, and a save is refused;
- edit-family rollback gives `closed` with the `.rfa` title.

## Carry-forwards

1. F1 and F2 pins, then a re-audit against the A*, O1 and S* mutants.
2. The F4 exact-line pin.
3. F3 and N3 need spec decisions.
4. N1, N2, N4 and N8 are optional hardening; N9 goes to the docs sweep.

## Orchestrator decisions (2026-11-16, amendment A1, routed to security-executor per the first-FAIL rule)

| Finding | Decision |
|---|---|
| F1, F2, F4 | Add all the listed pins. Every listed surviving mutant must then die. |
| F3 | When any created document ends `leftOpen`, every error answer's message gains: ` N document(s) this run created are still open and unsaved; see the shim log.` Build the text with a Revit-free helper in `PySandboxDecision`, and pin it. |
| N3 | Distinguish the two cases. If the active-document read succeeds and returns null, there is no active document, so the created document is not active: `activeOrUnknown = false`. If the read throws, the state is unknown: `activeOrUnknown = true`. This changes the F1 `activeOrUnknown` pin accordingly. |
| N1 | Add the `openAtStart` guard. Skip a document that was open at start: do not close it and do not report it. |
| N4 | Order LeftOpen, then Kept, then Closed. |
| N8 | Add the Unhashable test. |
| N2, N5, N6, N7, N9 | Recorded as residuals or docs items for WP-1.16. No code change. |

---

# Re-audit A1 (2026-11-16): FAIL (0 blocker, 3 major in the summary, 1 minor, 5 note)

The auditor was independent, with fresh context. The orchestrator saved this record from the returned text. Mutant definitions and results are in `...\scratchpad\audit-1.11b\muts-ra{1..4}.json` and `results-ra{1..4}.txt`.

**Verdict.** The amendment's behaviour is correct:
- **N3:** a null `uiApp` or a throwing read fails closed. Only a successful null read counts as "not active". `uiApp\?\.` == 0 is pinned.
- **F3:** the note appears on all 7 error exits. Its text is a constant and an invariant integer.
- **N1:** an over-match errs toward leaving the document open, but that skip goes unreported (see N-R1).
- **Regression:** the 1.11a `keep` pins and the decision-table mutants are still killed. A sample of the engineer's 51 mutants re-killed.

The FAIL is about new pin gaps.

**Skipped 8: not reproduced.** The real tree gives 2630 passed, 1 skipped, 2631 total. The one skip is the pre-existing symlink-privilege `Assert.Ignore` at `SessionTokenTests.cs:449`. The 8 matches a concurrent-run transient in the port-probe and pipe-squatter tests. No security test is newly skipped.

| Id | Sev | Where | Surviving mutant(s) | Scenario | Fix |
|---|---|---|---|---|---|
| F1 | major | `PySandbox.cs:731`, the `CloseCreated` loop header | R2 `k = 1`, R3 `Count - 1`, R4 `k += 2` | A created document is never visited, closed or reported, and the answer is a clean rollback. | Pin `for \(var k = 0; k < created\.Count; k\+\+\)` == 1 and the `k` assignment count == 2. |
| F2 | major | `PySandboxDecision.cs:785`, `if (created.Count > 0)` | R9 `> 1` | A success run with a single `leftOpen` document returns no `createdDocs`. | Add the test `Merge_CreatedDocs_SingleEntry_IsReported`. |
| F3 | major | `PySandbox.cs:444-528`, the `createdDocs` flow | R1 `.Clear()`, R6 `RemoveAll(LeftOpen)`, R13 reassignment | `leftOpen` documents vanish from both the answer and the note. | Pin, on comment-stripped text: `\bcreatedDocs\s*=(?!=)` == 1, `\bcreatedDocs\.(?!Count\b)` == 0, and the total code-use count. |
| F4 | major | `PySandbox.cs:869-890`, `IsSameDocument`, used by the N1 guard | R5 `&&`→`\|\|`, R22 Title only, R14 `return true` | Any unsaved document open at start makes every created document match, so each is skipped silently. | Pin the whole helper expression. |
| F5 | minor | `PySandbox.cs:255`, `OnCreated` | R7b `d = null;` | Nothing is tracked. This is loud: `Incomplete` is set and the error is logged. | Pin `var d = e\?\.Document;` == 1 and the `d` assignment count == 1. |
| N-R1 | note | `:752-756` | n/a | An open-at-start skip is logged WARNING, not SECURITY, and is not reported. | Log it as SECURITY, or use an Equals-only match. |
| N-R2 | note | `:505-506` | n/a | Host exception text can imitate the note, which only produces a false alarm. | None. |
| N-R3 | note | `PySandboxDecision.cs:628` | n/a | Error answers do not mention `created.Incomplete`. | Spec decision. |
| N-R4 | note | log versus note count | n/a | They differ only for an undefined enum value. | None. |
| N-R5 | note | test totals | n/a | Totals drift with the sibling WP-1.10b. | None. |

**Live rows, H1.5, on R24 and R25:**
- §7.5 (a) to (c).
- A new-project rollback started from the Revit home screen, with no document open, gives `closed`.

## Orchestrator decisions, amendment A2 (2026-11-16)

| Finding | Decision |
|---|---|
| F1, F2, F3, F5 | Add the pins and tests exactly as listed. R1-R4, R6, R9, R13 and R7b must die. |
| F4 | **Code change.** `CloseCreated`'s open-at-start guard matches with `SameDocumentByEquals` only, never `IndexOf`/`IsSameDocument`. P14-6 shows `Equals` is reliable across wrappers. Pin the call, and pin `IndexOf\(` == 0 inside `CloseCreated`. Also pin `IsSameDocument`'s full expression, because `CloseOpened` still depends on it, so that R5, R14 and R22 die. |
| N-R1 | A skip of an open-at-start document is logged as SECURITY. It is still not reported in the answer, because the document is the human's own. |
| N-R3 | When `created.Incomplete` is set, every error answer after `CloseCreated` gets an extra suffix: ` A document this run created may not have been tracked; see the shim log.` It comes from a Revit-free helper and is pinned on the same 7 exits. |
| N-R2, N-R4, N-R5 | No change. |

---

# Re-audit A2 (2026-11-16): PASS (0 blocker, 0 major, 0 minor, 4 note)

- **Auditor:** independent, fresh context; fixed nothing. The orchestrator saved this text, which the auditor returned.
- **Scratch copy:** `...\scratchpad\audit-1.11b-ra2\repo`. The real-tree md5s were the same before and after the run.

## A2 items

| Item | Holds | Evidence |
|---|---|---|
| F1 loop pins | yes | R2, R3, R4 KILLED |
| F2 single-entry | yes | R9 KILLED |
| F3 flow pins | yes | R1, R6, R13 KILLED |
| F5 handler `d` | yes | R7b KILLED |
| F4 Equals-only guard | yes | `PySandbox.cs:754` `AnyMatches(openAtStart, s => SameDocumentByEquals(s, d))`. Pinned whole; `IndexOf\(`/`IsSameDocument` == 0 in the slice; `IsSameDocument`/`IndexOf` pinned whole for CloseOpened (R5, R14, R22 KILLED) |
| N-R1 SECURITY skip | yes | `:756`; `WARNING` == 0 in the slice |
| N-R3 incomplete note | yes | Computed once at `:448`; appended on all 7 error exits (`:485`, `:490`, `:496`, `:507`, `:515`, `:522`, `:536`) |

## Findings

| Id | Sev | Where | What | Scenario | Fix |
|---|---|---|---|---|---|
| N-A2-1 | note | `PySandboxDecision.cs:670-676`; `PySandbox.cs:858-868` | `SameDocumentByEquals` catches and answers false. A throw inside the guard therefore means "not open at start", which leans toward closing. The AnyMatches comment claims the opposite: fail-closed. | This needs two events that P14-1 and P14-6 rule out. If it did happen: a non-active document in a rolled-back run would get `Close(false)`. The human's unsaved edits would be lost; nothing is ever saved. | Optional: in the guard only, a throw counts as a match. |
| N-A2-2 | note | engineer report | The claim of "144 mutants, 0 survived" is inaccurate. | The csv holds 142 rows: 128 KILLED and 14 SKIPPED(anchor). 13 of the skips were re-run as `@A2` and KILLED; R7 was replaced by R7b, which was KILLED. | Record the true count. |
| N-A2-3 | note | `PySandboxDecisionTests.cs:1469-1485`, `:1676`, `:1746` | Token-count pins span the whole file. | Legitimate edits in WP-1.12 will turn them red. That is loud, not a false green, and none of them locks in wrong behaviour. | The WP-1.12 spec re-baselines them. |
| N-A2-4 | note | totals | Totals drift with sibling WPs. | The real tree has 2654 passed and 1 skipped (symlink). | None. |

## Behaviour

- **`Close(false)` never saves.** The revit-api reference shows this at `2024\...D-I.md:791`, and P14-5 showed it live. `.Close(` == 2, both `false`; `.Commit(` == 0. SaveSyncGuard is the second layer.
- **The Equals-only guard is safe in practice**, given P14-1 and P14-6. The worst case is a discard, never a save.
- **AnyMatches propagates a throw** to the per-document catch, which leaves the document open and logs SECURITY. The production predicate itself never throws (see N-A2-1).
- **Unknown active document:** a null uiApp or a throwing active read is treated as unknown, and the document is never closed.

## Reproduced verification

- **Scratch fixture:** 169/169.
- **Real tree:** `run-unit-tests.ps1` gives `Passed! - Failed: 0, Passed: 2654, Skipped: 1, Total: 2655`.
- **Builds:** each finished with 0 warnings and 0 errors: Shim R24/R25, Core R24/R25, Tests.Revit R24. Tests.Revit R24 link-compiles `PySandboxDecision.cs`, so the file is net48-safe.

## Rail probes

- No change to the csproj, props or targets.
- No dialogs, no Save, no Commit.
- `PySandboxDecision.cs` has 0 `Autodesk.Revit` references.
- The 1.11a keep pins are intact.
- The KernelKeys are OrdinalIgnoreCase.

## Mutants

- **Required:** 11/11 KILLED (R1-R6, R9, R13, R14, R22, R7b).
- **Fresh sweep:** 22/22 KILLED: X1-X3, X5, X7-X12, X16, X21, X22, X24, X25, X27-X33.
- **Engineer's A2 sample:** 12/12 KILLED.
- **Survived:** none.

## Live rows (H1.5, R24 and R25)

1. §7.5 (a): new-project rollback gives `closed`, `kept:false`, and the document is gone.
2. §7.5 (b): gate open plus `keep` gives `kept`. The document stays open and unsaved, and a Save is refused.
3. §7.5 (c): edit-family rollback gives `closed`, with the `.rfa` title.
4. Home-screen new-project rollback gives `closed`.
5. Optional: no false "open before it" SECURITY line appears after a creating run.

## Orchestrator decisions (2026-11-16)

- WP-1.11b (original, A1 and A2) is ACCEPTED and committed.
- **N-A2-1** goes into **WP-1.12**, which edits `PySandbox.cs` anyway. The open-at-start guard gets its own predicate that treats an `Equals` throw as a match, so the human's document is left open, with a SECURITY line. The dedupe keeps `SameDocumentByEquals`. The AnyMatches comment is corrected.
- **N-A2-3:** the WP-1.12 spec says to re-baseline the file-wide counts.
- **N-A2-2** and **N-A2-4** are recorded here; no action.
