# Audit WP-1.4a - internal gate/guard openers, gate open-epoch, RailSnapshot epoch [sec]

VERDICT: PASS

No blocker or major. 2 minor, 5 notes. Every prescribed change in spec 5.1-5.3 (with Amendment A1 applied) is present as written. The diff is exactly the 5 table files. No `InternalsVisibleTo`, no csproj change, no PackageReference and no dialog was added. All builds are clean, and the unit suite is green at 1074 (+13). The 4-red claim for a disabled epoch compare reproduces exactly. A 32-case reflection probe matrix shows that restore never leaves the gate more open than at capture, never bumps the epoch, and never issues a permit. The main finding is F1. The epoch detects calls to the opener only. An impl that already reflects NonPublic (the stated threat) can rewind `_epoch`, or flip `_isOpen` true then false, and stay invisible. The new doc comments call the epoch "the control", which overstates it. The practical gain from that evasion is small (see F1), so it is minor, not major.

## Findings

| id | sev | file:line | what | evidence / failure scenario | suggested fix |
|---|---|---|---|---|---|
| F1 | minor | src/RvtDevHarness.Shim/TransactionGate.cs:42-43, :30-31, :64-71; src/RvtDevHarness.Shim/SaveSyncGuard.cs:35-36; spec 8 threat-model row 1 | The epoch is not a control against an attacker who can reflect NonPublic, which is the threat the WP names. `_epoch` is a writable private static (`IsInitOnly=False`), so it can be rewound. `_isOpen` can be written directly, and the new `RestoreGateState(true)` is an epoch-free opener, which gives the same capability as that field write. The doc text "Not a security boundary against reflection - RailSnapshot's epoch check is the control" (and the Allow() twin "flag compare is the control") overstates it. Persistent opens are still caught by the flag compare. | Probe (separate assembly reflecting into the link-compiled types; same capability as a hot-loaded impl, which can enumerate the already-loaded shim via AppDomain/ALC without the resolver): **P3** closed, `_isOpen=true` then `false` -> `changed=False`. **P5** closed, `Open()`, write `_epoch` back to E, `Close()` -> `changed=False`. **P7** open, `Open()`, rewind -> `changed=False`. Still caught: **P4** `_isOpen=true` left -> `changed=True`, final closed. **P6** `Open()` + rewind, left open -> `changed=True`, final closed. **P8** `_epoch` pushed forward without an open -> `changed=True` (fail-safe). Impact is bounded. The gate decision is taken once, at `CommandInvoker` entry (CommandInvoker.cs:107 "the same reading drives every decision below"). A gate-closed run executes only inside `QuerySandbox`/`PreviewSandbox`, which always roll back, so a transient in-run open buys no committed model change. Only the detection (log + MarkTamper) is lost. | Docs only, no code: reword TransactionGate.cs:42-43 to "internal is hygiene. RailSnapshot detects calls to the opener (epoch) and any open left behind (flag). A reflecting impl that writes `_isOpen`/`_epoch` directly is the residual described at RailSnapshot.cs:58-64." Same for SaveSyncGuard.cs:35-36. Correct the spec's threat-model row 1 the same way. |
| F2 | minor | src/RvtDevHarness.Shim/HarnessEventHandler.cs:113-115 (outside this WP's files); interacts with RailSnapshot.cs:107-125 | The nested-bracket invariant changed and the comment in a security file is now false. It reads "the inner one restores first, the outer one then sees no change". Because the epoch is never rewound, the outer `HarnessEventHandler` bracket now ALSO reports every opener tamper that the inner `CommandInvoker` bracket already handled. The same applies to `CoreHost.Reload` (outer) around `core:start` (inner). Fail-safe, but the logs get noisy and are misattributed. The outer line reads `SECURITY: hot-loaded 'run' called the gate opener ...` (the OpLabel, not the type). A closed->Open tamper now yields 3 SECURITY lines (inner flag + inner epoch + outer epoch). MarkTamper/overlay Clear run twice; both are idempotent (PendingChangeStore.cs:462, PreviewOverlayStore.cs:91). | Probe **P9**: outer Capture, inner Capture, `Open()`, inner Restore, outer Restore -> `inner changed=True outer changed=True`. **P9b** (same nesting, flag-only tamper = pre-WP behaviour) -> `inner changed=True outer changed=False`. | Not fixable inside this WP's file table. In WP-1.4c (it touches the bracket's result handling), update the HarnessEventHandler comment. Either accept the duplicate outer line and document it, or have the outer bracket log at lower severity when an inner bracket already reported. A shim-internal "tamper already reported for epoch N" marker is one way. Do not rewind the epoch to achieve this. |
| F3 | note | src/RvtDevHarness.Shim/TransactionGate.cs:78-81; RailSnapshot.cs:154-165 | Gate closed + permit pending at capture, and the impl calls `Open()`. The restore goes through `Close()`, which revokes the legitimate pending permit. The permit block then logs "the replay permit armed before ... was consumed during its execution", which is misleading because the rail itself revoked it. | Probe row `P2[closed+permit] Open`: capture `permit=True` -> final `permit=False`. Pre-existing: the old code also called `Close()`. Spec 5.1 rule 4 prescribes it. Fail-safe, never grants. Rarely reachable, because the Accept path consumes its permit before capture. | Optional: in the permit block, distinguish "revoked by gate restore" from "consumed". |
| F4 | note (carry-forward, pre-existing, out of scope) | src/RvtDevHarness.Shim/SaveSyncGuard.cs:144-151; RailSnapshot.cs:132-139 | The spec's threat-model row says the "save flag compare" covers Allow() reflection. It does not cover lift -> `Document.Save()` -> re-arm inside one run. `Block` reads only the flag at the moment of the save, and the flag compare sees equal at the end. Unlike a transient gate open, that save is irreversible. Spec 5.2 deliberately scoped the epoch to the gate, so this is not a finding against the engineer. | Reasoned from code, not live-probed (needs Revit): `if (!SaveSyncGuardState.IsActive \|\| args == null) return;` (SaveSyncGuard.cs:148). Reachable on a gate-open `run` impl (its own transaction already committed) via NonPublic reflection on `SaveSyncGuardState.Set` (internal, SaveSyncGuardState.cs:28) or `SaveSyncGuard.Allow`. | Follow-up WP (security): make `Block` cancel whenever a hot-loaded bracket is active, whatever the flag says (a shim-internal bracket-depth counter maintained by Capture/RestoreIfChanged callers). Add a lift-epoch for detection, as for the gate. |
| F5 | note | RailSnapshot.cs:110-125 | A single closed->Open tamper logs two SECURITY lines from one `RestoreIfChanged` (flag line + epoch line). This is what spec 5.3 rule 3 prescribes, not a defect. Listed so H1 log reading expects it (3 lines with F2). | Code as quoted. | None. |
| F6 | note | tests (none) | No unit test asserts that `SaveSyncGuard.Allow` is non-public. `SaveSyncGuard.cs` is linked nowhere, so only the verification-9 grep pins it. | Grep returned nothing (see verification). | Optional: in WP-1.4b/H1, a MetadataLoadContext check of the built shim dll, or keep the grep in CI. |
| F7 | note | spec "Human click during a run" | The G3 false positive now also covers a human re-click of "Open Gate" while the gate is already open during a message-pumping run. That is an epoch-only change: logged SECURITY, the pending preview is discarded, and the gate stays open. The spec states this is fail-safe: "it would be reverted and logged as SECURITY - a fail-safe false positive, identical to today's gate-flag behaviour, not a bypass". Conforms; it widens slightly. | Ribbon Open runs on the UI thread (OpenTransactionGateCommand.cs:21), the same thread as the brackets. | None. |

## Conformance (checks 1, 6)

- `git diff --stat`: `5 files changed, 261 insertions(+), 21 deletions(-)`, which is exactly the A1 table. `git diff --stat HEAD -- '*.csproj'` is empty. `git status` shows only those 5 tracked files as ` M`. The untracked `.claude/worklog/wp/WP-1.2a.md`, `WP-1.2b.md` and `WP-1.4b.md` belong to the sibling agent.
- 5.1: `_epoch` + `public static long Epoch => Interlocked.Read(ref _epoch)` (TransactionGate.cs:31,39). `Open()` is internal, increments BEFORE the flag set (:45-50). `Close()` is untouched and still public (:57-62). `RestoreGateState(bool)` is internal; it sets the flag on open and calls `Close()` on closed, and never touches `_epoch` (:71-82). The doc comment is present (wording: see F1).
- 5.2: `Allow()` is internal and the summary is updated (SaveSyncGuard.cs:34-42). Nothing else changed.
- 5.3: a single 4-arg `RailState` ctor plus `GateEpoch` (RailSnapshot.cs:11-20). The 2/3-arg ctors are deleted. Probe P1c: `Void .ctor(Boolean, Boolean, Boolean, Int64)` only. `Capture` reads the epoch (:87). The gate block matches the prescribed openChanged/epochChanged logic, text and ordering, inside the existing try (:104-130). It reads `Epoch` once into `currentEpoch`, which is harmless and avoids a second read. RailSnapshot no longer calls `Open()`. The permit block and the `if (changed)` tail are unchanged. The class summary is updated.
- A1: `Select-String ... -Pattern 'InternalsVisibleTo'` over Shim *.cs + csproj returned nothing. 5.4 is absent.
- Verification 9: `Select-String ... 'public static void (Open|Allow)\('` returned nothing.
- No `TaskDialog`/`MessageBox` was added. The only hits are the pre-existing prohibition comment, RibbonState.cs:10-11.
- No new public member opens the gate or lifts the guard. `Epoch` is get-only; `RestoreGateState` is internal.
- Callers (grep over src, tests, samples, templates for `TransactionGate.(Open|RestoreGateState|Epoch|Close)`, `SaveSyncGuard.(Allow|Restore)`, `_epoch`, `_isOpen`):
  - `Open`: OpenTransactionGateCommand.cs:21 (ribbon, same assembly), DogfoodTests.cs:48 (its own link-compiled copy, Tests.Revit.csproj:66), and unit tests.
  - `RestoreGateState`: RailSnapshot.cs:114 and test 12 only.
  - `Epoch`: RailSnapshot.cs:87,107 and tests.
  - `Allow`: AllowSaveAndSyncCommand.cs:23 only.
  - Nothing in Core, Cli, Mcp, samples or templates. No protocol path (pipe/HTTP/MCP/Core) reaches any of them. A hot-loaded impl reaches them only by NonPublic reflection over the already-loaded shim (F1).
- Legitimate human paths: ribbon Open/Allow are in the same assembly. The shim builds on R24/R25 and Tests.Revit builds. PreviewDecisions/options bar/Accept never call `Open`/`Allow` (grep). Nothing is broken.

## Reproduced verification (check 5; run sequentially by the auditor, `--no-incremental` so warnings could not be hidden by an up-to-date skip)

```
=== shim Debug R24 -p:SkipAddinDeploy=true --no-incremental ===
Build succeeded.
    0 Warning(s)
    0 Error(s)
=== shim Debug R25 -p:SkipAddinDeploy=true --no-incremental ===
  RvtDevHarness.Shim -> ...\src\RvtDevHarness.Shim\bin\Debug R25\net8.0-windows\RvtDevHarness.Shim.dll
Build succeeded.
    0 Warning(s)
    0 Error(s)
=== Core Debug R24 ===
    0 Warning(s)
    0 Error(s)
=== Core Debug R25 ===
    0 Warning(s)
    0 Error(s)
=== Mcp -c Debug ===
    0 Warning(s)
    0 Error(s)
=== Cli ===
    0 Warning(s)
    0 Error(s)
=== pwsh -File scripts\run-unit-tests.ps1 ===
Passed!  - Failed:     0, Passed:  1074, Skipped:     0, Total:  1074, Duration: 56 s - RvtDevHarness.Tests.Unit.dll (net8.0)
=== Tests.Revit Debug R24 (build only) ===
Build succeeded.
    0 Warning(s)
    0 Error(s)
```
No MSB3027/MSB3021. 1074 = 1061 + 13, matching A1. The engineer's claims are confirmed.

## Probes (checks 1, 2)

Probe console `%TEMP%\wp14a-audit-probe` (net8). It loads a COPY of the built `RvtDevHarness.Tests.Unit.dll` and reflects (Public|NonPublic) into its link-compiled `TransactionGate`/`RailSnapshot`/`SaveSyncGuardState`. That is the same position as a hot-loaded impl reflecting into the shim. `ShimLog` is uninitialised, so nothing was written to `%LOCALAPPDATA%`.

- P1: `GetMethod("Open", Public|Static)` = null; NonPublic = `Void Open()`. `RestoreGateState` Public = null. `_epoch`/`_isOpen` are both writable (`readonly=False`).
- P2 matrix: gate {closed, open} x permit {no, yes} x inside-run {nothing, Open, Close, Open+Close, Close+Open, RestoreGateState(true), RestoreGateState(false), guard lifted + Open}. All 32 rows hold the following:
  - The final gate state equals the captured state. It is never more open.
  - The final epoch equals the post-run epoch, so the restore added 0.
  - A permit is never created. `changed=False` only where nothing observable moved: nothing / closed-Close / closed-RestoreGateState(false) / open-RestoreGateState(true).
  - Every Open, Open+Close and Close+Open row returns `changed=True`, including open-while-open (`P2[open] Open: epoch 10->11, changed=True`).
  - Permit rows: `closed+permit Open` -> the legitimate permit is revoked by the Close-restore (F3). `open+permit Close+Open` -> the permit is lost and not reissued (correct: never grant). `open+permit Open` -> the permit is kept (correct).
- P3/P5/P7 undetected and P4/P6/P8 detected: see F1.
- P9/P9b nested brackets: see F2.
- Thread safety: every writer (`Open`, `Close`, `RestoreGateState`) runs on the Revit UI thread (ribbon, brackets). `Epoch` uses `Interlocked.Read`, so there is no torn 64-bit read on net48 x86. `_isOpen` is volatile. Increment-before-flag means a reader that sees `IsOpen==true` from an `Open()` also sees the bumped epoch. The read pair in RestoreIfChanged is not atomic, but no writer can interleave on the UI thread except a pumped click (G3/F7, fail-safe). The unbracketed core on transport threads never writes either field (grep).
- Human click during a bracket: per spec "Human click during a run", a pumped click is reverted and logged (fail-safe false positive). This conforms; see F7.

## Test quality (check 4)

- Count: 8 in RailSnapshotTests and 5 in TransactionGateTests, matching spec 6 one-to-one by name and intent.
- Red proven in a scratch copy (`%TEMP%\wp14a-audit-scratch` = `git archive HEAD` + the 5 working-tree files, hashes verified). The filtered baseline is `Passed: 41`.
  - M1 (`epochChanged = false`): `Failed: 4` = OpenThenClose, CloseThenOpen, OpenWhileAlreadyOpen, EpochOnlyTamper (this reproduces the engineer's claim).
  - M2 (`RestoreGateState(true)` calls `Open()`): `Failed: 2` = RevertToOpen_DoesNotBumpTheEpoch, RestoreGateState_NeverChangesTheEpoch.
  - M3 (`Close()` increments the epoch): `Failed: 6` = CloseThenOpen, OpenThenClose, RestoreDoesNotBump..., Epoch_IsNotChangedByClose, Epoch_NeverDecrements..., RestoreGateState_NeverChangesTheEpoch.
  - M4 (`Open()` public): `Failed: 1` = OpenIsNotPublic_AndRestoreGateStateIsNotPublic.
  - By reasoning: test 1 and test 8 fail to compile without `GateEpoch`/`Epoch`. Test 8 also fails if Capture drops the permit. Test 9 fails if Open stops counting while already open.
- Static state: every epoch assertion is a delta (`snapshot.GateEpoch + 1`, `e + 1`, `e + 2`, `GreaterThan(before)`), never an absolute, so the tests do not depend on run order. The unit assembly sets no `[Parallelizable]` (grep). Only these two fixtures call `Open()`/`IssueReplayPermit()`, and both reset in SetUp/TearDown.
- No test writes outside temp. `ShimLog.Init` is never called from tests (ShimLogTests.cs:12 states this), so `SafeLog`/`SafeError` are no-ops.
- Gap: Allow()'s visibility is only grep-pinned (F6). No test covers nested brackets (F2).

## Carry-forward

- **WP-1.4c (tamper -> error response in CommandInvoker):**
  - `RestoreIfChanged` now returns true for epoch-only tampers. The new error path will fire on open-then-close and open-while-open, and on a human pumped re-click (F7). Word the error as "tamper detected", not as a gate-state claim.
  - Fix the HarnessEventHandler.cs:113-115 comment and decide the outer-bracket duplicate (F2). The outer bracket's bool is ignored today; keep it ignored, or the outer bracket will double-report.
  - Do not rewind the epoch to dedupe.
- **WP-1.4b (loader reserved-name rule):** it does not change F1. The shim is reachable by enumerating loaded assemblies, not only through resolve. Its value is refusing name-spoofed impl loads. No IVT friend exists anymore (A1), so there is no friend name to protect.
- **WP-1.5 (Python/sandbox):** expose `Epoch` read-only if needed. Python/IronPython private-field access defeats the epoch exactly as in F1 (`_epoch` rewind, `_isOpen` write), so the sandbox must deny reflection into `RvtDevHarness.*`, not rely on the epoch. Consider F4's bracket-active save cancel there or in its own security WP.
- **H1 live check (spec 9):** `revit_eval` with NonPublic `Open` and open-then-close -> expect 2-3 SECURITY lines (F2/F5). Confirm the ribbon "Open Gate" and "Allow Save/Sync" still work after the visibility change.

## Spec quality notes

- SQ1: the threat-model row 1 and the prescribed doc text (5.1 rule 5) call the epoch "the control" against reflection. The same row concedes "`BindingFlags.NonPublic` reflection still works". Under that premise the attacker can also write `_epoch`/`_isOpen`, so the residual is understated (F1). The spec should say that the epoch detects opener calls, not field writes.
- SQ2: the spec missed the nested-bracket consequence. HarnessEventHandler.cs:113-115's invariant ("outer sees no change") breaks once a compared value is never restored (F2). A spec that adds a non-restorable compared field to RailSnapshot should sweep every nested Capture/RestoreIfChanged pair.
- SQ3: the threat-model row says the save flag compare covers `Allow` reflection. It does not cover lift-save-rearm in one run (F4). The spec scoped the epoch to the gate, which is defensible, but the residual should have been named.
- SQ4: the body still describes 6 files, IVT, 5.4 and the "must not ship without 1.4b" rule. A1 overrides them correctly, but a reader of the body alone would be misled. Fold A1 into the body when the spec is archived.