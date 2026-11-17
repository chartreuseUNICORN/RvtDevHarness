# Audit WP-1.10a: human-only command context, decision class and "harness activity ended" stamps [sec]

VERDICT: PASS (0 blocker, 0 major, 2 minor, 7 note)

- **Auditor:** independent, fresh context, 2026-11-16.
- **Fixes:** none.
- **Saved by:** the orchestrator, from the auditor's returned text. The auditor had no file-write tool.
- **Mutation testing:** run in the scratch copy `...\scratchpad\audit-1.10a\repo`. The runner is `mut.sh`. Mutated files were restored from `pristine\`.

## Scope

The WP diff:
- `CommandInvoker.cs` +3.
- `HarnessEventHandler.cs` +1.
- `Tests.Revit` csproj +1. This was orchestrator override 2: `CommandInvoker.cs` is linked into Tests.Revit at line 59.
- `Tests.Unit` csproj +5.
- New files: `HumanCommandContext.cs` (268 lines) and `HumanCommandContextTests.cs` (25 tests).

Static checks on the change:
- The shim csproj diff is empty.
- `HumanCommandContext.cs` contains:
  - `Autodesk.Revit`: 0
  - `TaskDialog|MessageBox`: 0
  - `DllImport`: 2 (user32 and kernel32, per override 1)

**No behaviour change.** `TryAllow` has no caller anywhere in `src`. `MarkHarnessActivity` has exactly 4 call sites:
- `CommandInvoker.cs:168`, `:271` and `:357`
- `HarnessEventHandler.cs:184`

Its body is fully wrapped in a try/catch, so it cannot throw and skip `Release` or `RestoreHostSlot`.

## Stamp coverage

| UI-thread path running untrusted code | Stamped after it? | Notes |
|---|---|---|
| run, query, eval, eval-python, core reload | yes | Method-level `finally` in `HarnessEventHandler`, before `Release`. Covers the Abandoned and catch paths. Only the `item == null` return skips it, and no work ran there. |
| Python run | yes | `KernelServices.cs:632` dispatches through the handler. WP-1.14 refuses UI-thread dispatch. |
| `/preview` | yes | `InvokePreview` stamps at `:271`, and the handler stamps again. |
| Ribbon Re-run | Invoke yes; **the unload afterwards, no** | `ReRunLastCommand.cs:72` (F1) |
| Accept replay (ribbon or options bar) | Replay yes; **the unload afterwards, no** | `PreviewDecisions.cs:304` (F1) |
| Prev/Next | not needed | `Cycle` runs no impl code (N1) |
| Idling | core sinks only | Inside the trust boundary; not stamped, by spec. |

Stamps are absent where they must be: `RailSnapshot` 0, `AppEventRelay` 0 (both pinned), `AppEventRevitSource` 0 (not pinned; see F2).

## Findings

### F1 (minor; spec gap, affects 1.10b): unload after Re-run and Accept is not stamped

**Where:** `ReRunLastCommand.cs:72`, `PreviewDecisions.cs:304`.

**Problem:** on R25, `RailSnapshot.DisposeBracketed` → `LoaderAlc.Dispose` → `context.Unload()` raises the impl's
`Unloading` event synchronously. The auditor checked this against the dotnet/runtime release/8.0
`AssemblyLoadContext.cs` source. That event fires after the stamps at `:168` and `:357`.

**Failure scenario:** after 1.10b, on R25:
1. The human clicks Re-run, or Accepts a preview.
2. The impl's `Unloading` handler sleeps 3100 ms, then calls `PostCommand` with the Open Gate id.
3. The 3000 ms window rule passes.
4. The input rule passes if the human moved the mouse during the freeze.
5. The gate opens with no SECURITY line.

R24 has no ALC unload, so it is not affected.

**Fix:** add `HumanCommandContext.MarkHarnessActivity();` directly after `DisposeBracketed` at `ReRunLastCommand.cs:72`
and at `PreviewDecisions.cs:304`. Then pin 6 call sites.

### F2 (minor): stamp pins check presence, not placement

**Where:** `HumanCommandContextTests.cs:391-418`.

**Problem:** the pins check that the calls exist and how they are spelled. They do not check that the handler's stamp
sits in the `finally`, and they do not forbid stamps elsewhere. Two mutants survive and pass 25/25:
- **B1:** the stamp and `Release` are moved out of the `finally`.
- **B2:** a stamp is added in `AppEventRevitSource.OnIdling`.

**Failure scenarios:**
- B1: an abandoned or throwing item ends without a stamp, and without a `Release`.
- B2: the stamp fires on every Idling tick, so Open Gate, Allow and Accept are refused for the whole session.

**Fix:**
- Pin `finally\s*\{\s*HumanCommandContext\.MarkHarnessActivity\(\);\s*Release\(item\);\s*\}` == 1.
- Add a shim-wide pin: across all shim `.cs` files except `HumanCommandContext.cs`, `MarkHarnessActivity\(` == 4. That becomes 6 after F1.

### Notes

| Id | Where | Note | Suggested fix |
|---|---|---|---|
| N1 | spec, `PreviewDecisions.cs:124-174` | Spec error: Prev/Next do not run impl code. The `InvokePreview` stamp is redundant with the handler's. | Correct the spec text. |
| N2 | `HumanCommandContext.cs:149-153`, `:173` | `age < 0 \|\|` is redundant; mutant A-M05 is an equivalent mutant. After more than 24.9 days with no harness activity, the age wraps negative and the window refuses until any harness request restamps. | Optional: switch to `GetTickCount64`. |
| N3 | `HumanCommandContext.cs:43-59` | The seams are mutable statics. Reflection from hot-loaded code could replace them for the session. This is the same class as the existing RailSnapshot residual and adds no new capability. | Optional: snapshot the seams. |
| N4 | `HumanCommandContext.cs:93-94`, `:140`, `:155` | The two stamp fields can tear, but every writer runs on the UI thread. | None. |
| N5 | `HumanCommandContextTests.cs:351-356` | `dwTime <= GetTickCount` can flake: per RS-15 Q4, SendInput may supply its own tick count. | Relax the assertion. |
| N6 | `HumanCommandContext.cs` | Additions beyond the spec (`InputClockSource`, `ErrorLog`/`InfoLog`, reason constants) are internal and reset in tests. Accepted. The spec's `user32` = 1 count ignored comments. | Correct the spec counts. |
| N7 | `Tests.Unit` | Tests.Unit is net8-only, so the net48 runtime path is never executed by a test. Live row L6 is the only proof. | None. |

## Clocks and fail-open

- **Window clock:** `Environment.TickCount` as uint. Only modular differences of that one source are used, so it is self-consistent on both TFMs.
- **Input rule clock:** `dwTime` against a `kernel32!GetTickCount` stamp taken in the same Mark call. Both share one documented base. Mutants A-M12 and S04 were killed.

Only the input rule fails open:
- A null or throwing `LastInputSource`, or a null or throwing `InputClockSource` when marking, skips the rule and logs INFO once.
- A throwing `TickSource` inside `Decide` refuses with "internal error" (S02 killed).
- The busy rule and the null-`commandData` rule run first (B7 and B11 killed).

## Reproduced verification

- Unit suite: 2603 passed, 1 skipped, 2604 total, 0 failed.
- `~HumanCommand` filter: 25/25.
- These builds each finished with 0 warnings and 0 errors:
  - Shim R24 and R25
  - Core R24 and R25
  - Mcp
  - Cli
  - Tests.Revit R24
- Shim csproj diff: 0 lines.

## Mutants

19 were run:
- **Killed (16):** A-M07, A-M08, A-M12, A-M18, A-S02, A-S04, A-S04b, B3, B4, B5, B6, B7, B8, B9, B11, B13.
- **Equivalent (1):** A-M05.
- **Survived (2):** B1, B2 (F2).

## Rail probes

- No protocol path reaches the class.
- The seams are `internal`, reachable only by reflection (N3).
- The stamps run after impl code, so they overwrite any reset made during an impl run.
- The shim stays zero-dependency, and no dialogs were added.
- Lock-out risk: no stamp exists today in RailSnapshot, AppEventRelay or AppEventRevitSource. AppEventRevitSource is not pinned (F2).

## Orchestrator decisions (2026-11-16)

- WP-1.10a is ACCEPTED and committed.
- These are carried into WP-1.10b as amendments:
  - F1: add the stamp after `DisposeBracketed` in `ReRunLastCommand.cs` and `PreviewDecisions.cs`, and add `ReRunLastCommand.cs` to the 1.10b file list.
  - F2: add the `finally` pin and the shim-wide count pin, which becomes 6 after F1.
  - N5: relax the assertion.
- These are recorded as residuals, with no code change:
  - N3 (the same class as the RailSnapshot reflection residual)
  - N2 (24.9-day wrap)
  - N4 (UI-thread-only writers)
  - N7 (net48 proof only through live row L6)
- N1 and N6 are spec-text corrections for WP-1.16.
