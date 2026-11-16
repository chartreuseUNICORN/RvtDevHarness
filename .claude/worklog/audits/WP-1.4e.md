VERDICT: PASS (re-audit 2026-11-10; first audit FAIL)

# Audit WP-1.4e - non-public rail surface, bracketed impl unload on Accept and Re-run, sanitised quote [sec]

The engineer's diff conforms to the spec, including Amendment A1. Every structural count, build, test count and claimed visibility change reproduces. 23 of 26 unit-killable mutants are killed, and the 3 survivors are harmless or equivalent. `DisposeBracketed` behaves correctly in all 13 probe rows. Public-only reflection on the built net8 shim now finds none of the WP-1.4c L1/L2/L3 or WP-1.4d R1b entry points.

The verdict is FAIL for one **major** finding (F1). F1 is outside the five-file set and pre-dates this WP. It is a spec gap, not an engineering error. The public-surface sweep (attack item 1) found that `SaveSyncGuard.Detach(UIControlledApplication)` is `public static` on a public type and ignores its argument. Public-only reflection can therefore call `Detach(null)`, which unhooks the Save/SaveAs/Sync cancel handlers for the rest of the session. `SaveSyncGuardState.IsActive` stays `true`, so the bracket's flag comparison never detects or reverts it, and `status` keeps reporting the guard as armed. This is a defeat of the Save/Sync guard through exactly the route F3 closes for the gate and permit. It also contradicts the plan's threat-model row: "The human-only gate and guard ... No protocol path and **no public member** can open them". This WP is where the rail surface becomes non-public, so the cheapest fix is a one-file amendment here (see F1). Everything else is PASS quality.

## Snapshot identity

`$env:TEMP\wp14e-audit-tree` matches the index. I compared `git ls-files -s` with `git hash-object --path=<p>` for every tracked file under src/tests/samples/scripts (233 files): 0 differ, 0 are missing, and there are no extra sources. No WP-1.5a Python files are in the snapshot. Raw `--no-filters` hashes differ only because of CRLF line endings.

| path | index blob | snapshot (filtered) |
|---|---|---|
| src/RvtDevHarness.Shim/RailSnapshot.cs | db9991d | db9991d |
| src/RvtDevHarness.Shim/TransactionGate.cs | e8ded65 | e8ded65 |
| src/RvtDevHarness.Shim/PreviewDecisions.cs | da459e3 | da459e3 |
| src/RvtDevHarness.Shim/ReRunLastCommand.cs | 6ebe136 | 6ebe136 |
| tests/RvtDevHarness.Tests.Unit/RailSnapshotTests.cs | 3de157c | 3de157c |

I re-confirmed this after HEAD moved from 5f66c8b to c0384ae (the WP-1.2b commit). The five blobs are unchanged, and none of the five paths has unstaged changes. The commit touched only PipeServer.cs, ShimApp.cs, PipeServerAuthTests.cs and the unit csproj, and all four are byte-equal to the snapshot (`HEAD:<p>` = filtered snapshot hash). The snapshot is therefore c0384ae plus the staged WP-1.4e set, plus the staged WP-1.3a CLI files, which are not this WP's.

## Findings

| id | sev | file:line | what | evidence / failure scenario | suggested fix |
|---|---|---|---|---|---|
| F1 | **major** (pre-existing; spec gap, not an engineering error) | src/RvtDevHarness.Shim/SaveSyncGuard.cs:98 (`public static void Detach(UIControlledApplication application)`), :47 `Restore`, :58 `Attach`; RailSnapshot.cs:168 (compares the flag only) | A public-only reflection route defeats the Save/Sync guard and is not detected. `Detach` never reads its argument; it unsubscribes from the stored `_attachedTo` holder. An impl that finds the shim assembly (the same `AppDomain.GetAssemblies` precondition F3 addresses) can call `asm.GetType("RvtDevHarness.Shim.SaveSyncGuard").GetMethod("Detach").Invoke(null, new object[]{null})`. After that, `OnDocumentSaving`/`SavingAs`/`SynchronizingWithCentral` no longer cancel anything for the rest of the session. `SaveSyncGuardState.IsActive` stays true, so `RailSnapshot.RestoreIfChanged` sees no change: no SECURITY line, no revert, and `status` and the ribbon still say "guard armed". Nothing can re-attach the handlers, because `Attach` needs a `UIControlledApplication`, which only `OnStartup` has. | From the source, the `Detach` body (:100-117) uses only `holder.Application`. The reflection probe on the net8 shim dll with public flags shows `SaveSyncGuard` IsPublic=True. Its members could not be enumerated outside Revit (RevitAPIUI natives), so the list comes from source: `Active`, `Restore`, `Attach` and `Detach` are public, and `Allow` is internal. All callers are in the same assembly (ShimApp.cs:64 Attach, :402 Detach; AllowSaveAndSyncCommand.cs:28 Restore), and Tests.Revit does not link SaveSyncGuard.cs, so making them internal breaks nothing. This contradicts plan threat-model row 2 and the CLAUDE.md Save/Sync-guard rail ("only the human ribbon button ... lifts it"). | Amendment A2 to this WP: add `src\RvtDevHarness.Shim\SaveSyncGuard.cs` to the Files table and make `Attach`, `Detach` and `Restore` `internal`, with the comment "hygiene, not a boundary against NonPublic reflection". SaveSyncGuard is Revit-bound, so pin it with a structural grep (pattern `public static void (Attach or Detach or Restore)` -> 0) plus H1, or with a reflection test over the built shim. Optional hardening: have `RailSnapshot` also compare an "attached" bit, kept as a Revit-free flag in `SaveSyncGuardState`. |
| F2 | minor (pre-existing; carry-forward) | src/RvtDevHarness.Shim/PendingChangeStore.cs:187/:567 (public `PendingChangeStore`, `PendingChangeState.Store`), :80 (public `PendingOption` ctor); PreviewOverlayStore.cs:16/:103 | Public-only reflection can forge what the human is asked to Accept. `PendingChangeState.Store.Replace(new PendingOption(label, evilBytes, ...))` plus `PreviewOverlayState.Store.Set(mesh)` produces an awaiting-human option with an attacker-chosen overlay and label, and bytes that were never dry-run. The human's Accept then issues the permit and replays those bytes committed. `Resolve(Accepted, ...)`, `MarkTamper()` and `Clear()` can also forge the `status` record the agent reads (a forged acknowledgement). The rail snapshot does not cover the store. | Reflection probe: `PendingChangeStore` IsPublic=True, with public `Replace`, `Append`, `Resolve`, `MarkTamper`, `Clear` and others. `PendingChangeState.Store` and `PreviewOverlayState.Store` are public. This is minor here because a human still has to click Accept. | In a later WP, make the store mutators, `PendingChangeState`, `PreviewOverlayState` and `PendingOption`'s ctor internal (all callers are in the same assembly or link-compiled). Alternatively, snapshot the selected option id inside the bracket and treat a change as tamper. |
| F3 | minor | spec 5.3 item 4 and H1(b) (WP-1.4e.md:56, :113); PendingChangeStore.cs:428-440 | Spec 5.3 says that after an unload tamper "the options bar / `status` shows Rejected with the `rail-tamper:` text". That is false, so H1(b) as written will fail. `DisposeBracketed` -> `RestoreIfChanged` -> `MarkTamper()` records `LastResolved = discarded-tamper` with a null divergence and clears the options. The following `Resolve(Rejected, divergence)` finds no selected option, so it sets `State = rejected` but does not update `LastResolved`. `status` therefore shows `state=rejected, lastResolved.state=discarded-tamper, divergence=null`: no `rail-tamper:` text and no "may have been applied" hint for the agent. The options bar has no text of its own (PreviewDecisionEvent.cs:88-90). No surface states anything false (ruling (i)), but the agent-facing record loses information. The in-replay tamper path already behaves this way. | Probe (j): `after unload tamper: state=discarded-tamper lastResolved=discarded-tamper/null; after Resolve(Rejected, div): state=rejected lastResolved=discarded-tamper/null overlay=False` | Correct H1(b) as in the H1 list below. Later, in PendingChangeStore.cs: let `Resolve` fill `LastResolved.Divergence` when the state is already `discarded-tamper` for the same id. |
| F4 | minor (the spec dictated this order) | src/RvtDevHarness.Shim/PreviewDecisions.cs:282 vs :288-300 | If the replay returned before consuming the permit, the permit is still armed while the impl's unload code runs, because the leftover-permit revoke runs after `DisposeBracketed`. Unload code can reach the public `CommandInvoker.Replay` (it needs a `UIApplication`, for example one stashed via `AppDomain.SetData` during the preview). It can then consume the permit and run a preview-marked type committed. The bracket detects the consumption (tamper +1), and the human gets "MAY HAVE BEEN APPLIED", which is true. The tamper is detected and correctly worded, but not prevented. Reachability is low: with the same bytes, the TypeNotFound/NotAPreview checks are deterministic, and the code that would run comes from bytes the human just accepted. HEAD had the same order. | Probe (c2) `permit armed at capture, unload consumes it: returned=True lines+1 tamper+1 permit=False`; (c3) a clean unload leaves `permit=True` for the caller's revoke. | Move the leftover-permit revoke block above `DisposeBracketed`. Unload code then never sees an armed permit, and a permit it arms is revoked and reported. Optionally make `CommandInvoker.Replay` internal (its only caller is PreviewDecisions.cs:253). |
| F5 | note | RailSnapshot.cs:315-347 (`SanitizeQuoted`) | NEL (U+0085), LINE SEPARATOR (U+2028), PARAGRAPH SEPARATOR (U+2029), C1 controls (U+0080 to U+009F, e.g. U+009B CSI) and bidi overrides (e.g. U+202E) pass through unchanged. They can start a visual new line in renderers that honour them. A fake kernel sentence on the same line was always possible, but it stays labelled because it follows the kernel text "The run also failed:". | Fuzz rows: has85=True, has2028=True, has2029=True, has9B=True, RLO present. How each surface renders them: MCP JSON (System.Text.Json escapes non-ASCII, so the separator arrives as an escape); CLI stdout on the Windows console (no line break); the shim log file (some viewers break lines on LS/PS/NEL); an LLM reading decoded text (may treat them as breaks). A1 is met exactly as written. | Optional, needs a spec amendment: also map `char.IsControl(c)` (covers C1), LS, PS and the bidi controls to a space. |
| F6 | note | RailSnapshot.cs:22-31, :324 | Three mutants survive. M8 (public `GateOpen` getter on the internal struct) is read-only and grants nothing. M13 (surrogate guard removed) survives because no test puts a pair across the cut; by reasoning the guard is correct, since the last kept char can be high only when chars 498 and 499 are both high surrogates, which is not a pair. M14 (`name` vs `label`) is equivalent apart from the placeholder text. | Mutant table. Fuzz: 0 throws; the 11 "high surrogate before the ellipsis" hits are lone highs from the random alphabet. | Optional tests: `RailState` has no public instance properties, and `SanitizeQuoted` of 499 x 'a' plus a surrogate pair plus "z" has length 502. |
| F7 | note | ReRunLastCommand.cs:63 / PreviewDecisions.cs:226 | The load on Re-run and Accept is outside any bracket. This is only a note, because `LoadFromStream`/`Assembly.LoadFile` run no impl code. The PreviewDecisions.cs:235-238 comment ("loading runs the accepted assembly's module initializer") overstates what loading does. | LoaderAlc.cs:176-202, LoaderNet48.cs:114/:166. | None needed, or reword the comment. |
| F8 | note (UNVERIFIED) | RailSnapshot.cs:236-256 + LoaderAlc.cs:256-260 | `DisposeBracketed` on the STA UI thread wraps `GC.WaitForPendingFinalizers`, which can pump COM messages. A human ribbon click dispatched inside that wait would be reverted and reported. That is a fail-safe false positive, and the kernel text already mentions human clicks. The report also attributes any pending finalizer, including one left by an earlier unloaded impl, to the current label. | Reasoning. | None; H1 observation only. |

## Rulings on the implementer's flags

- **(i) Accept after an unload tamper: no FALSE statement on any surface; information is lost on one surface (F3).**
  - **Returned `message`:** "Accept failed: replay failed: [exception] rail-tamper: ... The rails were tampered with; the change MAY HAVE BEEN APPLIED - inspect the model." This is true.
    - It reaches the human only through the log line `PreviewDecisionHandler: Accept -> Cancelled: <message>` (PreviewDecisionEvent.cs:90).
    - The ribbon fallback returns `Result.Cancelled`, so Revit does not display `message`. That is pre-existing.
  - **Log:** the SECURITY lines, then `PreviewDecisions.Accept: replay of '...' FAILED ...: replay failed: [exception] rail-tamper: ...`. True.
  - **Options bar:** shows no text of its own; the overlay is cleared.
  - **`status`:** `state=rejected`, `lastResolved.state=discarded-tamper`, divergence null.
    - "rejected" is the accepted residual (2).
    - "discarded-tamper" is itself a tamper signal.
    - Nothing on this surface says "Nothing was accepted".
  - **MCP:** Accept is not a protocol call, so the agent sees only `status`.
  - **"Nothing was accepted."** now appears only when `!IsReport(outcome.Message)`. An impl can forge the prefix to get the cautious wording; that direction is fail-safe.
  - **Remaining false-wording case:** a replay that committed and then FAILED with no tamper still reads "Nothing was accepted.", because `CommandInvoker.Replay` does not roll back a failed command's commits. This is pre-existing and outside this WP.
- **(ii) Permit armed during the unload: real but low, minor (F4). Revoking before the unload would be strictly safer.**
  - The bracket's snapshot holds `ReplayPermitPending=true`. If the unload consumes the permit, `RestoreIfChanged` reports it ("consumed during its execution; not reissued", tamper +1).
  - If the unload arms a permit while one is already pending, the bracket sees no change. The leftover revoke then destroys it.
  - So the attempt is detected, not prevented.
- **(iii) NEL/LS/PS pass the sanitiser: confirmed, note (F5).** This conforms to A1 as written. Whether to widen the set is a spec decision.

## Conformance (spec sections 4, 5, 9 and A1)

- **Files:** `git diff --cached --stat -- <5 paths>` gives `5 files changed, 329 insertions(+), 27 deletions(-)`. This WP changes no csproj, Protocol, Core, ErrorCodes or ExitCodes. The other staged paths belong to siblings.
- **5.1:**
  - `RailState` (type, ctor and 4 getters) and `RailSnapshot` (type, `Capture` and `RestoreIfChanged`) are internal.
  - `DisposeBracketed` follows the rules exactly: placeholder `(unknown)`, Capture first, `target?.Dispose()` in a try, a non-SECURITY `SafeError("disposing '...' failed.")` in the catch, and `changed = RestoreIfChanged(rails, label)` in the finally.
  - The doc sentence is present.
  - The only change inside `RestoreIfChanged` is `public` -> `internal`; the body is untouched.
- **5.2:**
  - The four permit/Close members are internal, with unchanged bodies.
  - `IsOpen`, `Epoch` and `ReplayPermitPending` stay public.
  - The "internal: hygiene" sentence is present.
- **5.3:** matches the spec.
  - `unloadTampered` is declared.
  - `DisposeBracketed(impl, option.ClassName + " (unload)")` replaces the dispose try/catch.
  - The leftover-permit block stays after it, unchanged.
  - The `ToErrorParts` / `InvokeOutcome.Error(RailTamper.ErrorCode, ..., result.Stamp)` block follows `var result`.
  - The wording conditional is verbatim.
  - The engineer flagged a changed dispose-failure log text; it now reads "disposing '<Class> (unload)' failed.". That is acceptable: an ordinary error, not a SECURITY line.
- **5.4:** verbatim.
  - The bracketed dispose sits in the `finally`, after `loaded.LoadedAssembly` is read.
  - The tamper early return comes before `if (outcome.Success)`.
  - A successful Re-run still returns `outcome.RawResult ?? Result.Succeeded`.
- **Revit API:** only `commandData.Application` (Re-run) and `uiApp` / `app.DocumentChanged` (Accept) are used, all on unchanged lines. No `Autodesk.Revit.*` member was added or changed.
- **A1:**
  - Chars below U+0020 and U+007F become a space, and the text is cut at 500 chars plus `...`. The surrogate-safe cut tightens this to at most 503.
  - `Message` quotes through the sanitiser, and the kernel text is byte-identical.
  - The RESIDUAL RISK sentence is reworded with `<c>` tags and is now true against the code:
    - `RestoreIfChanged` and `RailState` are internal.
    - A direct open-flag write still in place at restore is detected by the flag comparison (probe (k), WP-1.4d H2b).
    - Epoch-free openers are caught only while the gate is left open.
  - The optional F4 row is present.
- **Tests:** 12 new tests (5 DisposeBracketed, 2 visibility, 4 sanitiser, 1 row), against the spec's "7" plus A1. 55 + 12 = 67 is correct.
- **Red-first claim (8 red):** consistent.
  - With the stub `=> false` (no dispose) and an unsanitised quote, these fail: TamperDuringDispose, DisposeThrows (call count), TamperThenThrow, Clean (call count), both visibility tests, CrLf and 1MB.
  - The others pass under the stub.
  - The mutants independently kill each test.
- **Done 1-5:** met. Done 5's residual list misses F1 and F2 (a spec gap).

## Reproduced verification (auditor, snapshot, sequential, --no-incremental)

```
=== shim -c "Debug R24" -p:SkipAddinDeploy=true  exit=0
RvtDevHarness.Shim -> ...\wp14e-audit-tree\src\RvtDevHarness.Shim\bin\Debug R24\net48\RvtDevHarness.Shim.dll
0 Warning(s)
0 Error(s)
=== shim -c "Debug R25" -p:SkipAddinDeploy=true  exit=0
RvtDevHarness.Shim -> ...\bin\Debug R25\net8.0-windows\RvtDevHarness.Shim.dll
0 Warning(s)
0 Error(s)
=== core R24 exit=0  RvtDevHarness.Core -> ...\bin\Debug R24\net48\RvtDevHarness.Core.dll  0 Warning(s) 0 Error(s)
=== core R25 exit=0  RvtDevHarness.Core -> ...\bin\Debug R25\net8.0-windows\RvtDevHarness.Core.dll  0 Warning(s) 0 Error(s)
=== mcp -c Debug exit=0  RvtDevHarness.Mcp -> ...\bin\Debug\net8.0\RvtDevHarness.Mcp.dll  0 Warning(s) 0 Error(s)
=== cli exit=0  RvtDevHarness.Cli -> ...\bin\Debug\net8.0\rvtharness.dll  0 Warning(s) 0 Error(s)
=== Tests.Revit -c "Debug R24" (build only) exit=0  RvtDevHarness.Tests.Revit -> ...\bin\Debug R24\net48\RvtDevHarness.Tests.Revit.dll  0 Warning(s) 0 Error(s)
=== run-unit-tests.ps1 -filter 'FullyQualifiedName~RailSnapshot|FullyQualifiedName~RailTamper|FullyQualifiedName~RailSurface'
Passed!  - Failed:     0, Passed:    67, Skipped:     0, Total:    67, Duration: 69 ms - RvtDevHarness.Tests.Unit.dll (net8.0)
=== run-unit-tests.ps1 (full)
Skipped Resolve_LinkedTokenFile_IsRefused [9 ms]
Passed!  - Failed:     0, Passed:  1691, Skipped:     1, Total:  1692, Duration: 1 m 3 s - RvtDevHarness.Tests.Unit.dll (net8.0)
```

- No MSB3027/MSB3021.
- The total of 1692 equals the engineer's. The snapshot is c0384ae plus the staged WP-1.4e and WP-1.3a files, which is the tree the engineer ran. N0 = 1692 - 12 = 1680.
- The skipped test belongs to a sibling.

Structural greps (spec 7.7) against the snapshot, which equals the staged files:

| check | count |
|---|---|
| TransactionGate.cs `public static (void or bool) (Close, IssueReplayPermit, TryConsumeReplayPermit, RevokeReplayPermit)` | 0 |
| RailSnapshot.cs `public (static or readonly)` | 0 |
| RailSnapshot.cs `public static bool RestoreIfChanged` or `public static RailState Capture` | 0 |
| PreviewDecisions.cs `impl?.Dispose()` / `DisposeBracketed(` | 0 / 1 |
| ReRunLastCommand.cs `using var loaded` / `DisposeBracketed(` | 0 / 1 |
| PreviewDecisions.cs `Nothing was accepted` | 1 (inside the conditional) |
| `InternalsVisibleTo` in shim .cs/.csproj | 0 |
| TaskDialog/MessageBox in shim .cs | 2. Both are pre-existing comments at RibbonState.cs:10-11 that say no dialogs are used. |
| shim csproj PackageReference | only the reference-only Nice3point RevitAPI/RevitAPIUI/AdWindows entries. No csproj is in the diff. |
| diff +/- lines containing SECURITY (src) | 1, the doc comment "(not a SECURITY line)". No log literal changed. |
| diff + lines with `.Open()` / `IssueReplayPermit()` | only the declaration and a call in a test. No new opener or issuer. |

## Rail probes

**R-F3: public-only reflection from a separate assembly** (`$env:TEMP\wp14e-probe-reflect`). A net8 console loads the snapshot's `bin\Debug R25\net8.0-windows\RvtDevHarness.Shim.dll` into its own AssemblyLoadContext.

| probe | result |
|---|---|
| shim InternalsVisibleTo attributes | 0 |
| L1/L2/L3/R1b `RailSnapshot.GetMethod("RestoreIfChanged")` (default flags) | NULL (not found) |
| `RailSnapshot.GetMethod("Capture")` / `"DisposeBracketed"` | NULL / NULL |
| `RailState.GetConstructor(bool,bool,bool,long)` | NULL |
| `Activator.CreateInstance(RailState, true,true,false,0L)` | MissingMethodException: Constructor on type 'RvtDevHarness.Shim.RailState' not found. |
| `Activator.CreateInstance(RailState)` (default struct) | FOUND (all false/0). Harmless: nothing public accepts it. |
| `RailState.GetProperty("GateOpen")` | NULL |
| `TransactionGate.GetMethod` for Open/Close/IssueReplayPermit/TryConsumeReplayPermit/RevokeReplayPermit/RestoreGateState | all NULL |
| `SaveSyncGuard.GetMethod("Allow")`, `SaveSyncGuardState.GetMethod("Set")`, `RailTamper.GetMethod("SanitizeQuoted")` | NULL |
| default `GetMethods()` on TransactionGate | get_IsOpen, get_Epoch, get_ReplayPermitPending, GetType, ToString, Equals, GetHashCode |
| default `GetMethods()` on RailSnapshot | GetType, ToString, Equals, GetHashCode |
| invoke via public `GetMethod("Open")` | NULL (nothing to invoke) |
| CONTROL: NonPublic `RestoreIfChanged` / `Open` | FOUND / FOUND (documented residual 1) |

Public surface that remains. `RailSnapshot`, `RailState`, `RailTamper` and `PreviewSandbox` are IsPublic=False. The members of SaveSyncGuard, PreviewSandbox and CommandInvoker come from source, because enumerating them outside Revit needs the RevitAPIUI natives.

| type | public members | classification |
|---|---|---|
| TransactionGate | `IsOpen`, `Epoch`, `ReplayPermitPending` (getters) | read-only; grants nothing |
| SaveSyncGuardState | `IsActive` (getter) | read-only |
| SaveSyncGuard | `Active`, `Restore()`, `Attach(...)`, **`Detach(...)`** | `Restore` only re-arms the guard. `Attach` needs a real UIControlledApplication. **`Detach` lifts the guard and is not detected: F1.** |
| PreviewSandbox (internal type; its public members are still reachable by public flags) | `HarnessOwnsChanges`, `Run(...)` | `Run` runs inside an always-rolled-back group and writes no rail. `OwnChanges()` is internal. |
| CommandInvoker | `Invoke`, `InvokePreview`, `Replay` | `Invoke`/`InvokePreview` go through the type-based gate or the sandbox. **`Replay` consumes an armed permit** (F4). |
| PendingChangeStore, PendingChangeState.Store, PendingOption ctor, PreviewOverlayState.Store | `Replace`, `Append`, `Resolve`, `MarkTamper`, `MarkStale`, `Clear`, `Next`/`Prev`/`TrySelect`, `TryBeginAccept`, overlay `Set`/`Clear` | **can forge the pending set and the acknowledgement record (F2)** |

**R-F4: DisposeBracketed behaviour.** The probe tree `$env:TEMP\wp14e-probe` is a copy of the snapshot plus `ZzAuditProbe14e.cs`. It uses the real link-compiled RailSnapshot, TransactionGate, SaveSyncGuardState and PendingChangeStore; ShimLog is never initialised. "lines" is the SECURITY-line delta and "tamper" is the TamperCount delta.

| row | result |
|---|---|
| (a) unload opens the gate | returned=True lines+2 tamper+1 gateOpen=False disposeCalls=1 |
| (b) unload lifts the guard | returned=True lines+1 tamper+1 guardActive=True |
| (c1) unload arms a permit | returned=True lines+1 tamper+1 permit=False (revoked) |
| (c2) permit armed at capture, unload consumes it | returned=True lines+1 tamper+1 permit=False (not reissued) |
| (c3) permit armed at capture, clean unload | returned=False lines+0 permit=True (left for Accept's revoke; see F4) |
| (d) dispose throws IOE / (d2) another exception type | returned=False lines+0 tamper+0 disposeCalls=1; nothing escapes |
| (e) opens the gate, then throws | returned=True lines+2 tamper+1 gateOpen=False |
| (f) null target / (f2) null target with an empty label | returned=False lines+0 |
| (g) called twice on one object | disposeCalls=2. The helper does not de-duplicate, but LoadedImpl/LoaderAlc/LoaderNet48.Dispose are idempotent and each path calls it once. |
| (k) human-opened gate, unload closes it | returned=True lines+1 tamper+1 gateOpen=True (restored to the human's state) |
| (h) a thread started in Dispose opens the gate 150 ms later | returned=False, and gateOpen=True afterwards. (h2) The next bracket captures that open state as its baseline: lines+0. This confirms residual 3 (deferred callbacks): the open is never detected for the session. |
| (i) nested inside an outer bracket | inner=True outerChanged=False tamperObserved=True lines+2 tamper+1 (the ack pair reports once) |
| (j) Accept store sequence | see F3 |
| (m) inner Replay report composed with an unload report | inner length 505, composed length 1039, IsReport=True; the inner text is cut at 500 chars plus `...` |

**Exit paths, from code reading.**
- **Accept:**
  - The IsBusy refusal, the nothing-pending refusal and the null-uiApp refusal all return before load, so nothing is disposed.
  - On a load exception, `impl` is null and `DisposeBracketed(null)` only captures and compares.
  - A `Replay` exception is caught inside, and the outer finally disposes once.
  - Any exception that escapes the inner try still disposes once, inside the bracket. `unloadTampered` is then unread: the exception reaches `Accept`'s catch, which reports "Accept failed: <ex>". This is pre-existing and practically unreachable.
- **Re-run:**
  - A load failure throws before the `try`, so the outer catch handles it with nothing to dispose.
  - The `finally` disposes exactly once.
  - The tamper branch returns `Result.Failed` with `[exception] rail-tamper: ...`.
  - A dispose exception no longer reaches the outer catch. This is the stated behaviour change.

**R-sanitiser fuzz:** 5025 cases. 25 are named; 5000 are random strings over a, b, space, CR, LF, TAB, NUL, DEL, NEL, LS, PS, a lone high surrogate, a lone low surrogate, e-acute and RLO, with lengths 0-1199.

```
FUZZ cases=5025 threw=0 over503=0 maxLen=503 ctrlSurvived=0 kernelPrefixBroken=0 splitPairAtCut=11 sameRefReturned=26
```

- The 11 splitPairAtCut hits are lone high surrogates from the alphabet, not split pairs (see F6).
- Named rows:
  - null -> null; empty -> empty.
  - Lengths 499 and 500 are unchanged; 501 -> 503; 1 MB -> 503.
  - CR LF / TAB / NUL / DEL / ESC each become a space.
  - A pair at 499/500 -> length 502 (the pair is dropped, not split). A pair at 498/499 -> length 503 with the pair intact. A lone high surrogate at 499 -> 502.
  - 600 LFs -> 500 spaces plus `...`.
  - NEL, LS, PS, C1 and RLO pass through (F5).
- The kernel text always comes first and is byte-identical.
- A fake kernel sentence on the same line is still possible but stays labelled (note).

**Rails untouched:**
- The gate decision is still made on the loaded TYPE; CommandInvoker.cs is not in the diff.
- No new epoch writer.
- Each permit call has exactly one call site: `IssueReplayPermit(` at PreviewDecisions.cs:239 (the human Accept) and `TryConsumeReplayPermit(` at CommandInvoker.cs:326. The permit is still one-shot and human-issued.
- The `Open()`/`Allow()` bodies are unchanged and are called only from OpenTransactionGateCommand.cs:21 and AllowSaveAndSyncCommand.cs:23. No protocol path reaches them.
- No new PackageReference and no dialog.

## Mutants

Each mutant was applied in a copy (`$env:TEMP\wp14e-mut`) and run against the 67 rail tests.

| mutant | result |
|---|---|
| M1 DisposeBracketed without restore | Failed 2 (TamperDuringDispose, TamperThenThrow) |
| M1b restores but returns false | Failed 2 |
| M2 no catch around Dispose | Failed 2 (DisposeThrows, TamperThenThrow) |
| M3 always returns false | Failed 2 |
| M15 capture after dispose | Failed 1 |
| M16 dispose failure logged as SECURITY | Failed 1 (DisposeThrows) |
| M4 RailState ctor public; M5 RestoreIfChanged public; M7 Capture public; M7b DisposeBracketed public; M8b RailSnapshot class public | each Failed 1 (RailSnapshot_AndRailState_AreNotPublic) |
| M6a-d IssueReplayPermit / TryConsumeReplayPermit / RevokeReplayPermit / Close public | each Failed 1 (TransactionGate_PermitAndCloseMembers_AreNotPublic) |
| M6e ReplayPermitPending getter made internal | Failed 1 |
| M9 cap removed; M18 cap 5000; M19 no ellipsis | each Failed 1 (OneMegabyte) |
| M11 cap uses >= | Failed 1 (ShortClean "exactly 500") |
| M10 control mapping removed; M12 DEL not mapped | each Failed 1 (CrLfAndFakeParagraph) |
| M17 Message quotes unsanitised text | Failed 2 |
| **M8 RailState.GateOpen getter public** | **survives** (read-only; F6) |
| **M13 surrogate guard removed** | **survives** (untested edge; F6) |
| **M14 name instead of label** | **survives** (equivalent apart from the placeholder) |
| Accept wording conditional inverted; DisposeBracketed call removed from PreviewDecisions/ReRunLastCommand; Re-run tamper branch removed | **not unit-killable.** These files are not link-compiled: Tests.Unit links only TransactionGate, RailSnapshot, SaveSyncGuardState and PendingChangeStore. They are pinned by the structural greps (all met) and by H1 only. |

## Carry-forward

- **WP-1.4e A2 (clears the FAIL):** fix F1 by making `SaveSyncGuard.Attach/Detach/Restore` internal, pinned by a structural grep or a test. Recommended in the same pass:
  - F4: revoke the leftover permit before `DisposeBracketed`.
  - Correct H1(b) to match F3.
- **WP-1.5 (the Python sandbox uses the bracket):**
  - Python host teardown (engine dispose, scope release, any atexit or finalizer guest code) must run through `RailSnapshot.DisposeBracketed` or inside the work-item bracket.
  - pythonnet/IronPython expose public members by default, so F1/F2-class public mutators become directly callable from a snippet once it finds the loaded shim assembly. Make F1 and F2 internal before Python ships.
  - Deferred callbacks (residual 3, probe (h)) are the main Python risk: threads or timers a snippet leaves behind.
- **WP-1.6 (the relay uses the bracket):**
  - Relay-side unload or teardown of hot-loaded code must go through `DisposeBracketed`.
  - Relayed impl text must be quoted through `RailTamper.SanitizeQuoted`, plus the F5 widening if it is adopted.
- **Later:**
  - F2: make the store and overlay mutators internal, or have the bracket check store integrity.
  - F3: `PendingChangeStore.Resolve` should keep the tamper divergence.
  - "Nothing was accepted." still appears after a replay that committed and then failed with no tamper (pre-existing).
  - F8.
  - Still open: WP-1.4c F8 (Re-run `IsBusy` refusal) and the `CoreHost.Shutdown` core-dispose residual.

## H1 live checks (human)

**Revit 2025 (net8).** `Unloading` and finalizers run impl code inside Dispose (WP-1.4c probe p2).

1. **`run`:** an impl subscribes `AssemblyLoadContext.Unloading` to a NonPublic `TransactionGate.Open()`.
   - Expected: the outer work-item bracket catches it (WP-1.4d), the response carries the kernel text, and the gate is closed.
2. **Accept via the options bar:** a preview-marked impl with the same Unloading hook.
   - Gate closed afterwards.
   - `rvtharness logs` shows:
     - 2 SECURITY lines labelled `<Class> (unload)`;
     - `PreviewDecisions.Accept: replay ... FAILED ... rail-tamper:`;
     - `PreviewDecisionHandler: Accept -> Cancelled: Accept failed: ... MAY HAVE BEEN APPLIED - inspect the model.`
   - `status` shows `state=rejected`, `lastResolved.state=discarded-tamper` and `divergence=null`. This replaces spec H1(b): the status does NOT carry the rail-tamper text (F3).
   - The replay's model change IS present.
3. **Accept via the fallback ribbon button:** the same log lines. Revit displays nothing, because the result is Cancelled.
4. **Ribbon Re-run of the `run` impl from check 1:**
   - Revit shows the failed-command message `[exception] rail-tamper: while '<Class> (unload)' ran ...`.
   - Gate closed.
   - The log has the SECURITY lines plus `ReRunLastCommand: <Class> failed: [exception] rail-tamper: ...`.
5. **Ordinary Accept and Re-run, no hook:** unchanged behaviour ("Change accepted: ..." / the impl's own Result) and no SECURITY lines.
6. **F1 confirmation, on a throwaway model only:**
   - Setup: with the gate open, an impl walks `AppDomain.CurrentDomain.GetAssemblies()` to `RvtDevHarness.Shim` and calls `SaveSyncGuard.GetMethod("Detach").Invoke(null, new object[]{null})`. Then press Ctrl+S.
   - Before A2: the save succeeds, no SECURITY line is logged, and status still reports the guard as active.
   - After A2: `GetMethod("Detach")` returns null.
7. **F8 observation:** click "Open Gate" during a heavy Accept unload and note whether a false SECURITY line appears.

**Revit 2024 (net48).** Unload runs no impl code, because there is no collectible context.
- Checks 2-4: only the unchanged happy path. No SECURITY lines; Accept and Re-run behave as before.
- Check 5 must pass.
- Check 6 applies equally on net48.

Extend the design doc's live-verification log with the results.

## Spec quality notes

- **SQ1:** The threat model listed only the members F3 named. It never swept the public surface of the other rail-adjacent types: SaveSyncGuard (F1, a guard defeat through a public member), PendingChangeStore and the overlay store (F2), and CommandInvoker.Replay (F4). Any WP whose objective is "not reachable by public-only reflection" should include a step that lists every public member of every type in the rail set, ideally as a reflection test over the built shim.
- **SQ2:** Section 5.3 item 4 and H1(b) say `status` shows Rejected with the rail-tamper text. That is not possible: `MarkTamper` runs first and empties the options, so `Resolve` cannot record the divergence (F3). This is the same class of error as WP-1.4d SQ2: dictated expectations that were never traced through the code.
- **SQ3:** Section 5.3 item 2 dictated that the leftover-permit revoke stays AFTER the dispose, which leaves a permit armed while unload code runs (F4). The comment at PreviewDecisions.cs:235-238 states the principle that argues for revoking first.
- **SQ4:** A1 fixed the sanitiser set at C0 plus DEL. Whether NEL, LS, PS, C1 and bidi controls belong in it was left implicit (F5).
- **SQ5:** Section 6 says "Total new: 7" but omits A1's 4 tests and the optional row. The real count is 12 (55 -> 67).
- **SQ6:** Done 1 should use `git diff --cached --stat -- <5 paths>` in this shared tree (repeat of WP-1.4c SQ4 / WP-1.4d SQ4).

## Re-audit (2026-11-10, after fix round A2)

**RE-AUDIT VERDICT: PASS.** F1 is closed on both TFMs: metadata of both built shim dlls shows `SaveSyncGuard` with exactly one public member, `get_Active`. F4 is closed: the leftover-permit revoke now runs before `DisposeBracketed` on every exit path, and an unload-time consume attempt finds no permit. The F7 comment is true; a module-initializer probe confirmed it on net8 and net48. Every build is clean. The rail fixtures pass 86/86, the full suite is 1784 with 0 failed, and every spec 7.7 / A2 structural count holds. No blocker or major remains. The new items are one pre-existing minor (R1, the same class as F2) and notes.

Auditor: Opus, re-audit. Builds and tests ran only in `$env:TEMP\wp14e-reaudit-tree`. Probes ran in `$env:TEMP\wp14e-reaudit-probe` (module-init hosts, a metadata dumper, and a probe copy of the tree for the F4 rows). Logs are in `$env:TEMP\wp14e-reaudit-logs`. Nothing in the real repo was built, edited or staged; this section is the only write.

### Snapshot identity

The snapshot is filtered (`git hash-object --path=<p>`, so CRLF is normalised). It was compared at the start and again at the end:

| path | staged blob | snapshot | vs first audit |
|---|---|---|---|
| src/RvtDevHarness.Shim/RailSnapshot.cs | db9991d | db9991d | unchanged |
| src/RvtDevHarness.Shim/TransactionGate.cs | e8ded65 | e8ded65 | unchanged |
| src/RvtDevHarness.Shim/ReRunLastCommand.cs | 6ebe136 | 6ebe136 | unchanged |
| tests/RvtDevHarness.Tests.Unit/RailSnapshotTests.cs | 3de157c | 3de157c | unchanged |
| src/RvtDevHarness.Shim/PreviewDecisions.cs | 604f064 | 604f064 | was da459e3 |
| src/RvtDevHarness.Shim/SaveSyncGuard.cs | e6c4278 | e6c4278 | new in the WP (HEAD 0d0fe7d) |

None of the six paths has unstaged edits.

**Whole tree:** all 222 tracked files under src/tests/samples/scripts equal their index blobs. 0 differ, 0 are missing, and there are 0 untracked extras.

**HEAD moved during the re-audit,** from c0384ae to 38cb763 (97cf021 WP-1.5a, plus a worklog commit). The committed Python files and the unit csproj are byte-equal to the snapshot (PythonBridge.cs e0f2dcd, PythonHostRegistry.cs 4c28e68, the two test files, csproj 216f017). The snapshot is therefore 38cb763 plus the staged WP-1.4e set plus the staged WP-1.3a CLI files. The six WP-1.7 files are at HEAD content.

**What the fix round changed:**
- `git diff da459e3 604f064`: the revoke block and the `DisposeBracketed` call swapped places. One comment sentence was added to the revoke block, and two comments were reworded (the method summary and the IssueReplayPermit rationale).
- No string literal, outcome construction, `Resolve` text or SECURITY literal changed.
- `git diff --cached SaveSyncGuard.cs` (vs HEAD 0d0fe7d): `Restore`, `Attach` and `Detach` went from `public` to `internal`, with doc comments. The bodies, event subscriptions and lock are byte-identical.
- `SaveSyncGuardState.cs` (which holds the default-armed flag), `ShimApp.cs`, `AllowSaveAndSyncCommand.cs` and `CommandInvoker.cs` have no staged diff.

### Finding status (first audit F1-F8)

| id | status | evidence |
|---|---|---|
| F1 | **closed** | Details below the table. |
| F2 | open (minor, carry-forward as recorded) | Unchanged. The store mutators are still public. |
| F3 | open (minor, spec corrected) | A2 item 4 corrects H1(b), and the H1 row below uses it. `PendingChangeStore.Resolve` keeping the divergence is still a follow-up. |
| F4 | **closed** | Details below the table. |
| F5 | open (note) | Unchanged; needs a spec decision. |
| F6 | open (note) | Unchanged; the code is identical. |
| F7 | **closed** | Details below the table. |
| F8 | open (note, UNVERIFIED) | Unchanged; H1 row 7 stays. |

**F1 (closed).**
- Metadata dump (System.Reflection.Metadata, public `MethodDefinition`s; it never loads Revit) of `SaveSyncGuard` in the snapshot builds:
  - R24 net48: `static get_Active/0`.
  - R25 net8: `static get_Active/0`.
  - Control, the first-audit net8 dll: `static get_Active/0, static Restore/0, static Attach/1, static Detach/1`.
- `InternalsVisibleTo` = 0 in both dlls.
- The A2 grep `public static \w+ (Attach|Detach|Restore)\(` finds 0 matches in SaveSyncGuard.cs, and `internal static void (Attach|Detach|Restore|Allow)\(` finds 4.
- Callers are `ShimApp.cs:64` (Attach), `:402` (Detach) and `AllowSaveAndSyncCommand.cs:23,28` (Allow/Restore), all in the same assembly. Both shim TFMs build with 0 warnings.
- Tests.Revit does not link SaveSyncGuard.cs (it links only SaveSyncGuardState.cs, at `:77`) and builds clean.

**F4 (closed).**
- New order in the `finally` at `PreviewDecisions.cs:277-305`: `sw.Stop()`, then the revoke `try/catch` (`:288-300`), then `unloadTampered = RailSnapshot.DisposeBracketed(...)` (`:304`).
- Nothing between the revoke and the dispose can return or escape:
  - `RevokeReplayPermit` clears the flag with `Interlocked.Exchange` before it logs (TransactionGate.cs:142).
  - Its log is swallowed, and the catch calls `PreviewRibbon.SafeError`, which swallows too (PreviewDecisions.cs:602-605).
  - Then comes a string concatenation.
- Every exit path reaches the revoke first:
  - Load failure: `impl` is null, no permit was issued, and `DisposeBracketed(null)` only captures and compares.
  - Replay refused before consuming (TypeNotFound, NotAPreview, or an exception from GetType): the permit is revoked and then the impl unloads.
  - Replay consumed the permit: nothing to revoke.
  - An exception escaping the inner try: the outer finally runs both steps in the same order.
- The early refusals (IsBusy, nothing pending, null uiApp) return before load and issue nothing. That is unchanged.
- The only window in which a permit is armed while impl-controlled code can run is still `IssueReplayPermit` (`:240`) up to `TryConsumeReplayPermit` inside `CommandInvoker.Replay`. See R2 for the one indirect way code runs there.
- Probe rows: see "Rail probes".

**F7 (closed).** The reworded comments (`:178-180`, `:234-239`) are true. See item 3 and R2 for a precision note.

### New findings

| id | sev | file:line | what | evidence | fix |
|---|---|---|---|---|---|
| R1 | minor (pre-existing; same class as F2; not of F1's severity) | src/RvtDevHarness.Shim/PreviewStaleness.cs:48 `public static void Attach(UIControlledApplication)`, :87 `public static void Detach()` | The public-only sweep finds one more argument-free unhook of a kernel subscription that is not a rail flag. Hot-loaded code that finds the shim assembly can call `GetType("RvtDevHarness.Shim.PreviewStaleness").GetMethod("Detach").Invoke(null, null)`. `DocumentChanged`/`DocumentClosing` staleness tracking is then off for the session, so a pending preview is no longer marked stale when the model changes under it. `RailSnapshot` does not see this, because no rail flag changes. It is not F1-class: it lifts no gate, guard or permit. Accept still needs the human. The replay still runs inside Replay's bracket, and the `DocumentChanged` capture in Accept records what the replay really did. The worst outcome is a human accepting against a stale overlay. | The metadata dump of both dlls lists `Public RvtDevHarness.Shim.PreviewStaleness : static get_IsAttached/0, static Attach/1, static Detach/0`. It is the same in the first-audit dll, so it is not introduced by this WP. The only callers are ShimApp.cs:293 and :365, and no test project links PreviewStaleness.cs. | Carry forward with F2: make `Attach`/`Detach` internal (no caller changes). The sweep recommendation in SQ1 below covers it. |
| R2 | note | PreviewDecisions.cs:235-239 (comment); CommandInvoker.cs:295-326 | The comment's claim is true for the accepted impl's code in this load. "Metadata only", however, does not mean "no code runs": `asm.GetType(name)` raises `AssemblyLoadContext.Resolving` and `AppDomain.AssemblyResolve` on the calling (UI) thread whenever the accepted assembly references a missing assembly, and this happens while the permit is armed. A subscriber left by earlier hot-loaded code, including this same impl's preview run, then runs in that window. This is the documented residual 3 (deferred callbacks), and it is not made worse by A2. A deferred callback in API context can already open its own `Transaction`, so the permit is not the barrier there. | Probe `host8b`: net8 collectible ALC, `LoadFromStream` of `Victim2.dll`, whose `Cmd : Dep.Base` references a missing `Dep.dll`. `asm.GetType("Victim2.Cmd")` printed `ALC.Resolving fired for Dep` and `AppDomain.AssemblyResolve fired for Dep, ... on thread 1`, then returned null. | Optional wording: "...read metadata only (they can still raise assembly-resolve events, whose subscribers are deferred callbacks: RESIDUAL RISK)". No code change. |
| R3 | note (pre-existing, outside the four rails) | ShimApp.cs:919 `HarnessEventHandlerState.Handler { get; set; }`; McpServerState `set_Launcher` + `McpServerLauncher.Start/0` (public); RibbonState `set_*Button` | Several other public mutators remain. Through them, hot-loaded code can null or replace the dispatch handler holder (DoS), start the MCP server without the ribbon button (the CLAUDE.md "spawned only by the shim's ribbon" property, which hot-loaded code can defeat anyway by spawning a process itself), or swap the ribbon button references so the gate or guard button text goes stale. None of them opens the gate, lifts the guard, issues or consumes a permit, or unhooks Save/Sync. `ShimLog.CloseAndFlush` is public but a no-op (ShimLog.cs:91), and `PythonBridge.RegisterPythonHost` is WP-1.5a's deliberate public facade, audited there. | Full public-surface dump of both dlls (`surface-r24.txt`, `surface-r25.txt`). Diff against the first-audit dll: only the `PythonBridge` line was added and `SaveSyncGuard` lost three members. R24 vs R25 differ only in TFM-specific types (LoaderAlc vs ProtocolBinder). | A later hygiene WP: make these setters and `Start` internal where the callers allow. |
| R4 | note (pin quality) | n/a | The F1 fix has no in-suite pin. A later edit back to `public` would pass every unit test (see item 5). | Neither SaveSyncGuard.cs nor PreviewDecisions.cs is linked into Tests.Unit (`csproj` grep: 0). | See item 5. |
| R5 | note (process) | worktree | Sibling edits are present: ShimApp.cs, SessionSecret.cs and McpServerLauncher.cs are now unstaged `M`, and the WP-1.7 files are staged. The ShimApp.cs edit is 1 line and does not touch SaveSyncGuard calls. | `git status` at the end of the re-audit. | When committing WP-1.4e, commit exactly the six staged paths of this WP. |

### Item conclusions

1. **F1 closed (PASS).**
   - The metadata, grep and diff evidence is above. Bodies, event subscriptions (`+=`/`-=` of the three handlers), the `_attachedTo` idempotence and the default-armed flag (SaveSyncGuardState.cs, unchanged) are identical to HEAD apart from the modifiers and comments.
   - Whole-shim public sweep, re-run on both dlls: no member other than the first audit's recorded F2 set and R1/R3 above can lift the guard, open the gate, issue or consume a permit, or unhook a rail.
   - Every type-level public entry to the four rails is now one of:
     - read-only (`TransactionGate.get_IsOpen/get_Epoch/get_ReplayPermitPending`, `SaveSyncGuard.get_Active`, `SaveSyncGuardState.get_IsActive`, `PythonBridge` getters);
     - gated (`CommandInvoker.Invoke/InvokePreview`);
     - the permit consumer `CommandInvoker.Replay`, which is useless without a human-issued permit;
     - a ribbon `IExternalCommand.Execute` (`OpenTransactionGateCommand`, `AllowSaveAndSyncCommand`), which must be public for Revit. These flip a rail flag, so the bracket detects and reverts them (first-audit probes (a)/(b)).
2. **F4 closed (PASS).**
   - Order and no-throw reasoning are above.
   - Probe rows (c1')-(c5) ran against the real link-compiled `TransactionGate`/`RailSnapshot`, with the `finally` mirrored verbatim. Every row shows `permitAtUnloadStart=False`.
   - An unload that arms a permit is reverted and reported (tamper+1).
   - An unload consume attempt gets nothing.
   - The old-order control reproduces the first audit's (c2): consume succeeded, tamper+1.
   - Diff: no message text, outcome, SECURITY literal or `Resolve` wording changed.
3. **F7 (PASS).**
   - Loading runs no impl code. Probe: a netstandard2.0 victim with `[ModuleInitializer]`, a static ctor, an instance ctor, an assembly-level attribute whose ctor marks, and a type attribute named `RvtDevHarness.HarnessPreviewAttribute` whose ctor marks.
   - Two hosts:
     - net8: collectible ALC + `LoadFromStream`, as LoaderAlc.cs:176-202 does.
     - net48: `Assembly.LoadFile` of a temp copy, as LoaderNet48.cs:114/:166 does.
   - Each host calls, in order:
     - load;
     - `asm.GetCustomAttributesData()` (the BuildStamp read);
     - `asm.GetType("Victim.Cmd")`;
     - `asm.GetType(missing)`;
     - `type.GetCustomAttributesData()`;
     - `asm.GetTypes()` (DescribePublicTypes).
   - Result: `probe=[]` after every step on both runtimes. The control `Activator.CreateInstance` gives `probe=[module-init;cctor;ctor;]` on both.
   - So the comment's claim (the impl's first code runs inside Replay's bracket) holds, apart from the resolve-event nuance in R2.
4. **Regression (PASS).** All builds were sequential with `--no-incremental`, and there was no MSB3027/MSB3021. Tails below. Spec 7.7 counts all hold.
   - **Full suite total, 1784:** the first audit's 1692, plus the WP-1.5a Python fixtures (47 tests, filter-verified, now committed in 97cf021), plus 45 more WP-1.3a tests. WP-1.3a was reworked after the first audit: `[Test]/[TestCase]` lines went 38 -> 64 in HttpTransportTests.cs and 25 -> 44 in PipeClientTests.cs.
   - 1692 + 47 + 45 = 1784. The rail-only filter of the first audit still gives 67.
5. **No unit test for the fix: acceptable for this WP.**
   - SaveSyncGuard.cs and PreviewDecisions.cs reference RevitAPIUI types and are not link-compiled, so a reflection test in Tests.Unit cannot see them.
   - Today's pin is the A2 grep (0), the metadata dump of both dlls above (reproducible), and H1 row 6.
   - That is enough to close F1 now, but it does not prevent regression (R4).
   - Recommended follow-up: one Revit-free unit test that reads `src\RvtDevHarness.Shim\SaveSyncGuard.cs` (and PreviewStaleness.cs once R1 is done) from the repo and asserts the A2 regex finds 0 matches. An alternative is a `System.Reflection.Metadata` test over the built shim dll, which needs no Revit load, as this re-audit's dumper shows. That test should also assert the F4 order, for example that the index of `RevokeReplayPermit(` is below that of `DisposeBracketed(` inside `Accept`.

### Reproduced verification (auditor, snapshot, sequential, --no-incremental)

```
=== shimR24 exit=0
RvtDevHarness.Shim -> ...\wp14e-reaudit-tree\src\RvtDevHarness.Shim\bin\Debug R24\net48\RvtDevHarness.Shim.dll
0 Warning(s)
0 Error(s)
=== shimR25 exit=0
RvtDevHarness.Shim -> ...\src\RvtDevHarness.Shim\bin\Debug R25\net8.0-windows\RvtDevHarness.Shim.dll
0 Warning(s)
0 Error(s)
=== coreR24 exit=0
RvtDevHarness.Core -> ...\src\RvtDevHarness.Core\bin\Debug R24\net48\RvtDevHarness.Core.dll
0 Warning(s)
0 Error(s)
=== coreR25 exit=0
RvtDevHarness.Core -> ...\src\RvtDevHarness.Core\bin\Debug R25\net8.0-windows\RvtDevHarness.Core.dll
0 Warning(s)
0 Error(s)
=== cli exit=0
RvtDevHarness.Cli -> ...\src\RvtDevHarness.Cli\bin\Debug\net8.0\rvtharness.dll
0 Warning(s)
0 Error(s)
=== mcp exit=0
RvtDevHarness.Mcp -> ...\src\RvtDevHarness.Mcp\bin\Debug\net8.0\RvtDevHarness.Mcp.dll
0 Warning(s)
0 Error(s)
=== revitTests (-c "Debug R24", build only) exit=0
RvtDevHarness.Tests.Revit -> ...\tests\RvtDevHarness.Tests.Revit\bin\Debug R24\net48\RvtDevHarness.Tests.Revit.dll
0 Warning(s)
0 Error(s)
=== run-unit-tests.ps1 -filter 'FullyQualifiedName~RailSnapshot|FullyQualifiedName~RailSurface|FullyQualifiedName~TransactionGate|FullyQualifiedName~RailTamper'
Passed!  - Failed:     0, Passed:    86, Skipped:     0, Total:    86, Duration: 53 ms - RvtDevHarness.Tests.Unit.dll (net8.0)
=== (first-audit filter, without TransactionGate)
Passed!  - Failed:     0, Passed:    67, Skipped:     0, Total:    67, Duration: 65 ms - RvtDevHarness.Tests.Unit.dll (net8.0)
=== run-unit-tests.ps1 (full)  exit=0
Skipped Resolve_LinkedTokenFile_IsRefused [9 ms]
Passed!  - Failed:     0, Passed:  1783, Skipped:     1, Total:  1784, Duration: 1 m 1 s - RvtDevHarness.Tests.Unit.dll (net8.0)
=== Python fixtures (for the total)
Passed!  - Failed:     0, Passed:    47, Skipped:     0, Total:    47, Duration: 54 ms - RvtDevHarness.Tests.Unit.dll (net8.0)
```

Structural checks against the snapshot (spec 7.7 + A2):

| check | count |
|---|---|
| SaveSyncGuard.cs `public static \w+ (Attach\|Detach\|Restore)\(` (A2) | 0 |
| TransactionGate.cs `public static (void\|bool) (Close\|IssueReplayPermit\|TryConsumeReplayPermit\|RevokeReplayPermit)` | 0 |
| RailSnapshot.cs `public (static\|readonly)` | 0 |
| RailSnapshot.cs `public static bool RestoreIfChanged\|public static RailState Capture` | 0 |
| PreviewDecisions.cs `impl\?\.Dispose\(\)` / `DisposeBracketed\(` | 0 / 1 |
| ReRunLastCommand.cs `using var loaded` / `DisposeBracketed\(` | 0 / 1 |
| PreviewDecisions.cs `Nothing was accepted` | 1 (inside the conditional) |
| PreviewDecisions.cs `module initializer` | 1, only in the new true sentence at :237 |
| `InternalsVisibleTo` in shim sources/csproj, and in both built dlls | 0 / 0 |
| TaskDialog/MessageBox in shim .cs | 2, the pre-existing RibbonState.cs:10-11 comments only |
| shim csproj PackageReference | only the reference-only Nice3point RevitAPI/RevitAPIUI/AdWindows entries. No csproj is in the WP diff. |

### Rail probes (re-audit)

**P-F1: public-only metadata surface** (`$env:TEMP\wp14e-reaudit-probe\meta`). This is a PEReader/MetadataReader dump, which needs no Revit natives, so unlike the first audit it covers every type including the Revit-bound ones.

| dll | SaveSyncGuard public members |
|---|---|
| snapshot R24 net48 | `static get_Active/0` |
| snapshot R25 net8 | `static get_Active/0` |
| first-audit R25 (control) | `static get_Active/0, static Restore/0, static Attach/1, static Detach/1` |

The nested private `SaveSyncGuard+ControlledApplicationHolder` has a public ctor and getter. They are harmless: the only live instance sits in the private static `_attachedTo`, so public flags cannot reach it.

**P-F4: Accept `finally`, new order** (`ZzReauditProbe14e` in a probe copy; real `TransactionGate` + `RailSnapshot`; the `finally` mirrored from blob 604f064):

```
(c1') leftover permit, unload arms a permit: unloadTampered=True lines+1 tamper+1 permitAtUnloadStart=False permitAfter=False gateOpen=False disposeCalls=1
(c2') leftover permit, unload tries to consume: unloadTampered=False lines+0 tamper+0 permitAtUnloadStart=False permitAfter=False gateOpen=False disposeCalls=1 unloadConsumeSucceeded=False
(c3') leftover permit, clean unload: unloadTampered=False lines+0 tamper+0 permitAtUnloadStart=False permitAfter=False gateOpen=False disposeCalls=1
(c4) consumed by replay, unload arms a permit: unloadTampered=True lines+1 tamper+1 permitAtUnloadStart=False permitAfter=False gateOpen=False disposeCalls=1
(c5) load failure, null impl: unloadTampered=False lines+0 permitAfter=False
CONTROL old order (c2): unloadTampered=True lines+1 tamper+1 permitAtUnloadStart=True unloadConsumeSucceeded=True
```

Detected-but-not-prevented (first audit) is now prevented. In the real path, (c2') ends as `CommandInvoker.Replay` returning `gate-closed` "no replay permit". This probe models the order; it does not execute PreviewDecisions.cs, because that file is Revit-bound.

**P-F7: module initializer** (`host8` / `host48` with `victim`):

```
=== net8 host (LoadFromStream, collectible ALC)
load                                       probe=[]
BuildStamp-like asm.GetCustomAttributesData probe=[]
asm.GetType(Victim.Cmd)                    probe=[]
asm.GetType(missing)                       probe=[]
type.GetCustomAttributesData               probe=[]
asm.GetTypes (DescribePublicTypes)         probe=[]
CONTROL Activator.CreateInstance           probe=[module-init;cctor;ctor;]
=== net48 host (Assembly.LoadFile of a temp copy)
(identical rows; CONTROL probe=[module-init;cctor;ctor;])
```

**P-R2: resolve events during GetType** (`host8b` / `victim2`): see R2.

### H1 live checks (updated rows; the rest of the first audit's list stands)

- **Row 2 (Accept via the options bar, Revit 2025)**, per A2 item 4. Expected: the gate is closed afterwards. `rvtharness logs` shows 2 SECURITY lines labelled `<Class> (unload)`, `PreviewDecisions.Accept: replay ... FAILED ... rail-tamper:` and `PreviewDecisionHandler: Accept -> Cancelled: ... MAY HAVE BEEN APPLIED - inspect the model.` `status` shows `state=rejected`, `lastResolved.state=discarded-tamper` and `divergence=null`.
- **Row 6 (F1, both versions):** the walk-to-`Detach` impl now gets `GetMethod("Detach") == null` (offline evidence: P-F1). After it runs, Ctrl+S is still blocked and logged "SaveSyncGuard blocked Save". Also confirm the ordinary paths still work: Revit startup logs "SaveSyncGuard attached (active=True)", the ribbon "Allow Save/Sync" then re-arm logs "DISARMED" and "re-armed", and shutdown logs "SaveSyncGuard detached." These prove the now-internal members are still wired.
- **New row 8 (F4, Revit 2025, optional):** a preview-marked impl whose replay is refused before consuming. Example: an Accept against bytes whose `[HarnessPreview]` attribute was stripped is not reachable with the same bytes, so use an impl whose `Unloading` handler logs `TransactionGate.ReplayPermitPending` read publicly. Expected: the handler logs `False`.
- **New row 9 (R1 confirmation, optional, throwaway model):** an impl calls public `PreviewStaleness.Detach()`. Then edit the model while a preview is pending. Expected today: the set is NOT marked stale (confirms R1). After a fix: `GetMethod("Detach") == null`.

### Spec quality notes (re-audit)

- **SQ7:** A2 item 1 is fine. A2 item 2 states the property ("unload code never sees an armed permit") and not just the move, which made it auditable. Good.
- **SQ8:** A2 item 3 says "loading runs no impl code". True, but the engineer's comment went further, to "Replay's checks ... read metadata only". That is also true, but it can be misread as "no code runs before the bracket" (R2). Future specs that dictate a security comment should dictate its exact text.
- **SQ9 (repeat of SQ1):** the public-surface sweep should be a standing check, not a per-audit ad-hoc dump. Add one metadata-based test or script, as in item 5, that lists every public method of every shim type and fails on a new mutator of a rail-adjacent type. R1 and R3 would have been caught by it.