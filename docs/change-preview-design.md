# Suggested-change preview with human accept/reject (DirectContext3D)

Status: design, not started. Branch: `docs/change-preview-design`. Date: 2026-09-12.
Depends on: the query/eval verbs, HTTP transport and the two rails in the main design doc
(`C:\Users\mattycakes\.claude\docs\revit-hot-reload-design.md` §18), and the kernel/core split (§19) —
this feature's files land on one side or the other of that split (§6, §11 below). Section numbers
written as "design §N" below refer to that document.

## 1. Problem and goals

Coding agents show a proposed diff and wait for the human to accept it. The harness has no
equivalent. Today an agent either runs a `query` (always rolled back, so it can never show what a
change *would* do) or an `eval` while the global transaction gate is OPEN (so every change is live
the moment it runs, and the human consents to a *description* of the change, never to its outcome).

This feature adds a third mode, `preview`: the proposed change is executed for real against the
live document, its outcome is captured, the document is rolled back to exactly where it was, and
the outcome is drawn over the model as a colored overlay. The human then clicks **Accept** on the
ribbon (the shim replays the identical change and commits it) or **Reject** (the proposal is
discarded). The agent learns the result by polling status.

Goals, in priority order:

1. **Honest preview.** The overlay shows what Revit actually produced, including the cases where
   Revit refused. Nothing is approximated by re-implementing Revit's behavior.
2. **Nothing persists from a preview.** A preview is a query in the gate's eyes: it runs whether
   the gate is open or closed, and always rolls back.
3. **Consent is bound to the outcome.** Accept replays the exact bytes that were previewed, against
   the document state that was previewed. Anything else is refused as stale.
4. **Per-change consent, not session-wide.** Accept is its own one-shot permission. The global
   gate stays for interactive dev sessions and is not required for an accepted replay.
5. **Machine-readable diff.** The CLI receives the same added/modified/deleted summary the human
   sees, so an agent can check its own proposal before presenting it.
6. **No new never-reloadable dependencies.** The overlay lives in the shim, which stays
   Revit-API-only and dialog-free (repo `CLAUDE.md`).

Non-goals for v1: previews across multiple documents, selectable overlay geometry, previews of
`run` commands from `hotreload.json` (v1 previews snippets only), and any UI beyond two ribbon
buttons and the overlay itself.

## 2. The core loop: dry run, capture, roll back, render, accept

```
CLI                              Shim (UI thread, one ExternalEvent work item)
rvtharness preview "<C#>"  --->  POST /preview {assemblyPath, fullClassName}
                                 1. load type; require [RvtDevHarness.HarnessPreview] marker
                                 2. retain the loaded assembly bytes + SHA-256 (the change-set id)
                                 3. subscribe DocumentChanged; start shim-owned TransactionGroup
                                 4. run the snippet (its own Transaction commits inside the group)
                                 5. AFTER capture: geometry + parameters of added + modified ids
                                 6. roll the group back                      <- document unchanged
                                 7. BEFORE capture: geometry + parameters of modified + deleted ids
                                    (they exist again, with their original ids)
                                 8. store the pending change set; push meshes to the overlay;
                                    UpdateAllOpenViews
                           <---  result JSON: change-set id, diff summary, failures, stats
rvtharness status          --->  pendingChangeSet {id, state: awaiting-human, age}
        (human clicks Accept on the ribbon; no protocol path exists)
                                 9. check not stale; take a one-shot gate token
                                10. replay the retained bytes in a committed transaction
                                11. capture the real diff; compare to the preview; clear overlay
rvtharness status          --->  pendingChangeSet {id, state: accepted | accepted-diverged | ...}
```

Two details make the loop cheap and correct:

- **Capture "before" after the rollback.** There is no pre-scan of the model. The inner
  transaction's `DocumentChanged` event reports added, modified and deleted element ids. "After"
  geometry is captured while the group is open. Once the group is rolled back, modified and deleted
  elements are back in their original state under their original ids, so "before" geometry is
  captured then. Added elements lose their ids on rollback, which is why the divergence check in
  §7 compares geometry and counts, never ids.
- **Replay from retained bytes, not from disk.** The CLI's scratch project path is shared per
  Revit version, so the next `query` would overwrite the previewed DLL. The shim keeps the bytes it
  loaded (net8 already loads from a stream; net48 already temp-copies) and replays from those. The
  change-set id is the hash of those bytes plus the class name, so the human accepts exactly what
  ran.

## 3. Sandboxing: how preview relates to the existing rails

Preview reuses the trust argument that makes `query` safe with the gate closed (design §18,
`QuerySandbox`), with one structural difference.

| | `query` (`QuerySandbox`) | `preview` (`PreviewSandbox`, new) | `eval` |
|---|---|---|---|
| Marker on the loaded type | `[RvtDevHarness.HarnessQuery]` | `[RvtDevHarness.HarnessPreview]` | none |
| Shim-owned wrapper | `Transaction`, always rolled back | `TransactionGroup`, always rolled back | none |
| Snippet's own `Transaction` | fails (nested Start) | required; commits inside the group | required |
| Runs with gate CLOSED | yes | yes | no (exit 8) |
| Runs with gate OPEN | yes, sandbox skipped | yes, sandbox **never** skipped | yes |
| Persists anything | no | no | yes |

Rules carried over unchanged, and the reasons:

- **The decision is made on the loaded type, never on the op string** (`CommandInvoker`,
  `HarnessQueryDetection`). A new `HarnessPreviewDetection` matches the marker by name exactly as
  the query marker is matched. The URL path `/preview` only selects which wrapper the CLI generates.
- **A preview type is always rolled back, even with the gate open.** This is the one place preview
  differs from query. Query skips its sandbox when the gate is open because wrapping an eval-grade
  session in a rollback would discard work the human asked for. A preview has no such reading: its
  whole meaning is "do not persist". Skipping the sandbox would make `preview` a second `eval`.
- **`RailSnapshot` brackets the preview** exactly as it brackets every hot-loaded execution. Any
  gate or guard change during the preview is logged as SECURITY and additionally discards the pending
  change set. A change toward more permissive (gate opened, guard lifted, permit issued) is reverted; a
  change toward less permissive (gate closed, guard re-armed, permit revoked) is kept, because the rail
  never moves a rail toward more permissive (ribbon UI cleanup). A call to the gate opener during the
  preview with the gate open at the end also leaves the gate CLOSED, and a value a nested bracket kept is
  restored if it becomes more permissive again (audit A2). The ribbon is refreshed afterwards.
- **The Save/Sync guard is untouched.** An accepted replay is still in memory only until the human
  lifts the guard.
- **CLI preflight for `preview`** is the `eval` preflight (refuse `.Save(`, `.SaveAs(`,
  `SynchronizeWithCentral`) plus a refusal of `TransactionGroup`. The shim owns the group; a
  snippet that opens its own could assimilate or commit around the shim's rollback. Preflight
  remains defense-in-depth; the shim-side group is the control.

Snippet contract for `preview`: identical to `eval`. The same text, with the same `--transaction`
name, must produce the same DLL whether sent to `/eval` or `/preview`, apart from the marker
attribute the CLI stamps on the wrapper. This is what lets a human-accepted preview be replayed
without re-compiling anything.

## 4. Capture: what a diff is

The pending change set stores, per element id reported by `DocumentChanged` during the preview:

| Field | Added | Modified | Deleted |
|---|---|---|---|
| Identity: id, category, type name, element name, level (when it has one) | after | both | before |
| Geometry (triangles, see below) | after | before and after | before |
| Parameters (name → `AsValueString()`) | after | before and after, diffed | before |
| Bounding box | after | both | before |

Geometry capture walks `Element.get_Geometry(Options)` with references off and fine detail, applies
`GeometryInstance` transforms, and triangulates every `Solid` face with `Face.Triangulate()` into
flat vertex, normal and index arrays. Curves and points are captured as line and point primitives
(pipe centerlines are useful even when the solid is present). Budgets, all configurable in
`hotreload.json` with defaults:

- per-element triangle cap: above it the element is drawn as its bounding box and flagged
  `coarse: true` in the summary;
- total triangle cap for the change set: above it every element falls back to bounding boxes and
  the summary carries `overlay: "bbox-only"`;
- element count cap: above it the overlay is skipped entirely (`overlay: "skipped"`) and the
  textual summary is still returned. A change set that large is a code review, not a preview.

Also captured: every failure the snippet's transaction posted (see §5), the transaction names seen,
the active view id at preview time, the document's title and path, a `DocumentChanged` sequence
counter, and elapsed time.

Modified elements whose "before" and "after" geometry hash the same are reported as
parameter-only changes and are not drawn, so the overlay shows only geometry that moved.

## 5. Failures during a dry run

A dry run must never raise a Revit failure dialog: the shim is dialog-free by rule and a modal
would time out every request. The CLI-generated wrapper already owns the snippet's transaction
when `--transaction` is used. That wrapper sets `FailureHandlingOptions` with an
`IFailuresPreprocessor` that

- records every failure (severity, message, failing element ids) into the result,
- deletes warnings so the transaction proceeds,
- returns `ProceedWithRollBack` on errors, so the inner transaction rolls back silently and the
  preview reports "Revit refused" with the messages instead of blocking.

The same wrapper code runs on replay, so an accepted change set carries the same failure policy.
`SetClearAfterRollback(true)` is set on the shim's group and on the inner transaction so that the
intentional rollback in step 6 never surfaces leftover failures to the user.

A preview whose inner transaction rolled back is a valid, useful outcome (state
`previewed-refused`): nothing is drawn, the failures are returned, and Accept is not offered.

## 6. The overlay: a shim-owned DirectContext3D server

**Placement, as actually built.** Since the kernel/core split (design §19), "the shim" is two
components with different reload behavior. The plan that implemented this feature
(`crystalline-tinkering-spark.md`, "Architecture decisions") moved the dry-run sandbox and the
pending change set into the KERNEL, deviating from this section's original all-Core placement below —
here is why, and where things actually landed:

- **The dry-run sandbox and the pending change set live in the kernel, not the core.** "A
  preview-marked type is ALWAYS rolled back, even with the gate open" is a type-based decision, and
  the only place type-based decisions are enforced is `CommandInvoker` (kernel). Retained bytes plus
  the pending store must also outlive requests and be replayed by a ribbon command — both kernel-only
  lifetimes. What stays in Core, as originally designed: geometry/identity capture
  (`ChangeSetCapture`), op routing and response shaping. The core hands the kernel an `IPreviewCapturer`
  (a Protocol interface, Revit-free, `object` for `Document`) that the kernel calls at the two capture
  points; the kernel keeps only the Protocol-typed result (plain arrays: `PreviewCaptureResult`,
  `PreviewMesh`), never the core object, so nothing pins the core's load context.
- **Preview-marked types are refused on the ordinary invoke path.** `CommandInvoker.Invoke` (used by
  `/run`, `/query`, `/eval`, ribbon Re-run) returns `ErrorCodes.PreviewOnly` for a
  `[RvtDevHarness.HarnessPreview]` type regardless of gate state. Only `CommandInvoker.InvokePreview`
  (sandboxed, always rolled back) and `CommandInvoker.Replay` (ribbon Accept holding a one-shot permit)
  may run one. This is what makes "nothing persists from a preview" a kernel guarantee rather than a
  core convention.

| Piece | Side (as built) | Why |
|---|---|---|
| `PreviewSandbox.cs` (dry-run `TransactionGroup`, rollback, capture scoping) | Kernel | The type-based always-rolled-back decision belongs next to `CommandInvoker`; see above. |
| `PendingChangeStore.cs` (state machine, options, replace/append, prev/next) | Kernel | Outlives one request; replayed by a ribbon command; read by ping on transport threads. |
| Retained option bytes (`ImplLoader.LoadFromBytes`, `PendingOption.Bytes`/`PdbBytes`) | Kernel | The lifetime a human-accepted replay needs; never re-read from the CLI's shared scratch path. |
| `PreviewOverlayServer.cs` + `PreviewOverlayStore` (DirectContext3D forwarding server + mesh store, plain arrays) | Kernel | Registered once in `OnStartup` with `ExternalServiceRegistry`; a server object registered from hot-loaded code would dangle the moment that code's load context unloads (net8, every run) or pin every temp copy forever (net48) — the same reasoning §12/§19.2 already give for keeping the ExternalEvent kernel-side. |
| `PreviewStaleness.cs` (session-long `DocumentChanged`/`DocumentClosing` subscription) | Kernel | A subscription that must outlive one request, exactly like the never-hot-reloads list in design §11. |
| One-shot replay permit (`TransactionGate.IssueReplayPermit`/`TryConsumeReplayPermit`) | Kernel | `TransactionGate` itself is kernel (§19.2); the permit is part of its state, has no protocol path, and is armed only by the human-driven Accept command. |
| `PreviewOptionsBar.cs` + `PreviewOptionsBarModel.cs` (WPF strip injected once into Revit's ribbon root grid, in the slot Revit's own Options Bar uses) | Kernel (bar); model Revit-free and link-compiled into the unit tests | Injected into Revit's ribbon visual tree once; a human-only control surface, same as the existing gate/guard buttons. |
| `PreviewDecisionEvent.cs` (a second, kernel-private long-lived `ExternalEvent` + handler, created once in `ShimApp.OnStartup`) | Kernel | Hot-loaded code cannot own an `ExternalEvent` (§12/§19.2); a modeless WPF click handler cannot call the Revit API directly, so the bar's click raises this event and the handler runs the decision in valid API context. |
| `PreviewDecisions.cs` (shared Accept/Reject/Cycle bodies) | Kernel | The logic behind both the options bar's decision event and the fallback ribbon commands; never exposed through `KernelServices`/`IHarnessKernel`, no protocol path. |
| `AcceptChangeCommand.cs`, `RejectChangeCommand.cs`, `PrevOptionCommand.cs`, `NextOptionCommand.cs` + `RibbonState`'s four buttons | Kernel | Thin wrappers over `PreviewDecisions`; manifest-loaded ribbon buttons that remain ONLY as a fallback. Since the ribbon UI cleanup (2026-11-17) they are hidden by default (`RibbonItem.Visible = false` right after the ribbon is built) and shown only while a change is pending AND the options bar is not showing it (`PreviewOptionsBarModel.ShowFallbackButtons`), so a pending change is never stranded when Revit's UI tree could not be found (logged). |
| `CommandInvoker.Replay` | Kernel | `CommandInvoker` is kernel (§19.2); Accept replays through the same gated path everything else uses. |
| `PreviewHandler.cs` (`preview`/`preview-clear` op routing and response shaping) | Core | New request-shaped behavior — exactly the kind of churn the split moved out of the never-reloadable component (§19.1). |
| `ChangeSetCapture.cs` (`IPreviewCapturer`: geometry, identity, budgets), `PreviewCapturerFactory.cs` | Core | Same reasoning: iterates and evolves with the feature, no reason to force a shim reinstall per tweak. |
| `PreviewMeshBuilder.cs` | Core, but Revit-free (link-compiled into the unit tests, like `RailSnapshot`) | Pure float/int array + bounds math; no reason to touch Revit or the kernel. |
| Mesh push into the kernel's overlay store (`KernelServices.InvokePreview`) | Kernel service called by Core | The core computes the mesh via `IPreviewCapturer.Result`; `KernelServices` (the `IHarnessKernel` implementation) is what actually calls `PreviewOverlayState.Store.Set(...)`, so the store itself stays kernel-owned per the rows above. |
| `PendingChange` contribution to `ping` | Kernel | Unlike the original design, this is NOT routed through `IHarnessCore.DescribeStatus()`: `PendingChangeStore.Describe()` is copied directly into `PingResultResponse.PendingChange` by the kernel, because the store itself is kernel-owned (see above), not core state. |

`HttpRouting` stays an explicit allow-list (design §19.6): `/preview` and `/preview/clear` are each a
one-line addition there. Hot-loaded code (the snippet) never references a harness assembly (design
§12), so snippets do not push meshes themselves regardless of which side computes them. `RevitAPI.dll`
carries the DirectContext3D namespace, so the kernel's zero-dependency rule (repo `CLAUDE.md`) holds.

**Registration.** Once, in `ShimApp.OnStartup`, wrapped like everything else there so a failure
degrades to "no overlay" and never to a failed startup: get the built-in
`BuiltInExternalServices.DirectContext3DService` from `ExternalServiceRegistry`, add the shim's
server, activate it. The server implements `IDirectContext3DServer` (and through it
`IExternalServer`: name, description, vendor id, server id, service id).

**Server behavior.**

- `UsesHandles` returns false. Handles persist external geometry as document elements
  (coordination models); the overlay must leave the document untouched.
- `CanExecute(view)` returns true for 3D views, plans (`ViewPlan`: floor, ceiling, area, structural)
  and sections (`ViewSection`: sections, elevations, details, callouts): `view is View3D || view is
  ViewPlan || view is ViewSection` (ribbon UI cleanup, 2026-11-17; v1 was 3D only). Never `=> true`:
  sheets, drafting views and schedules are untested and stay excluded. Whether the geometry actually
  draws in the projected views, and how view range, crop and far clip treat it, is still assumption A1
  in §12, open until the "UI cleanup live checks" in §13 pass.
- `UseInTransparentPass(view)` returns true. Ghosted "before" and "deleted" geometry is drawn in
  the transparent pass; "added" and "modified-after" geometry in the opaque pass.
  `DrawContext.IsTransparentPass()` selects which batches to submit.
- `GetBoundingBox(view)` returns the union of the batches, so Revit culls correctly and zoom-to-fit
  behaves.
- `RenderScene(view, displayStyle)` rebuilds `VertexBuffer` / `IndexBuffer` pairs when the store's
  version counter has changed since the last frame and otherwise resubmits the cached buffers with
  `DrawContext.FlushBuffer`. Vertex format: position, normal, color. One effect instance per
  batch kind. Buffers are created inside `RenderScene`, never from the request thread.
- After the store changes, the shim calls `UIDocument.UpdateAllOpenViews()` (was `RefreshActiveView()`
  until the ribbon UI cleanup, 2026-11-17) from the ExternalEvent handler (already on the UI thread) so
  every open view of the active document, including a plan tiled next to a 3D view, is redrawn without
  waiting for user input.

**Batch kinds and colors, as actually built (v1 deviation from the table originally proposed here).**
The user asked for a single colour rather than the four-way added/modified/deleted palette below: v1
draws ONLY the proposed ("pre-commit") geometry — added elements plus the *after* state of modified
ones — as one uniform light blue, RGB (173, 216, 230), at 80% transparency, always in the transparent
pass (`PreviewOverlayServer.OverlayRed/Green/Blue` = 173/216/230, `OverlayTransparency` = 0.8,
`OverlayVertexAlpha` = 51). Deleted elements and the "before" state of modified elements are not drawn
at all in v1; they appear only in the textual summary (`ChangeSetCapture.CaptureBefore`, identity
only, no geometry). `PreviewOverlayServer.cs` documents two of these constants as unverified pending
the live check in §13:

- `EffectInstance.SetTransparency`'s accepted range/direction is not recorded in the local API index;
  `OverlayTransparency = 0.8` assumes 0..1 with 0 = opaque. If the overlay reads nearly invisible
  instead, the fix is 0.2; if opaque, the API wants a 0..100 range.
- `ColorWithTransparency`'s fourth (alpha) argument direction is also unclear from the index (its
  matching getter is `GetTransparency()`, which suggests 0 = opaque, 255 = invisible — the opposite of
  the assumption baked into `OverlayVertexAlpha = 51`, i.e. `255 * (1 - 0.8)`). If that reading is
  right, the correct value is 204, not 51. `EffectInstance.SetTransparency` governs the drawn result
  for `PositionNormalColored` geometry, so this vertex alpha is belt-and-braces; §13 records which
  reading is correct once observed live.

The original four-kind (added/modified-after/modified-before/deleted, opaque + transparent passes)
palette below is kept for reference as the phase-D direction, not what v1 draws:

| Kind | Pass | Original v2+ default (not built in v1) |
|---|---|---|
| added | opaque | green |
| modified-after | opaque | amber |
| modified-before | transparent | grey, 70% transparent |
| deleted | transparent | red, 50% transparent |
| coarse (bbox fallback) | transparent | kind's color as a wire box |

**Lifetime.** The overlay is cleared when the change set leaves the `awaiting-human` state for any
reason (accept, reject, clear, stale, tamper), when the document closes, and at shim shutdown. The
store never holds Revit API objects, only arrays and ids, so it is safe across document switches.

**Not in v1.** Overlay geometry is not selectable. Inspecting a previewed element means reading
the textual summary or the ribbon tooltip (§8). Wireframe and hidden-line display styles get the
same triangles; if that reads badly, v2 adds an edge batch per element.

## 7. Accept, reject, staleness, divergence

**Pending change set, as built (`PendingChangeStore`, kernel — see §6 placement table).** The store
holds one or more `PendingOption`s (multi-option, below), matching the single work-item slot of
`HarnessEventHandler`. A new preview `Replace`s a pending set (the agent's latest proposal wins,
logged) unless the request set `append`, in which case it is added to the awaiting-human set instead
(`Append` on a set that is NOT awaiting-human behaves exactly like `Replace`). States, exactly as
`PendingChangeStates` declares them and `PendingChangeStore` transitions them:

```
awaiting-human -> accepted | accepted-diverged | rejected | cleared | stale | discarded-tamper
previewed-refused | previewed-empty   (terminal on arrival: nothing to accept, nothing registered)
```

`previewed-refused` (Revit refused the change; `SnippetWrapper.RefusedPrefix` matched) and
`previewed-empty` (the snippet ran but touched nothing) are both decided in
`KernelServices.InvokePreview` before an option is ever constructed, so neither registers an option
and the overlay is left exactly as it was — there is nothing pending to accept or reject. A replay
that fails outright has no dedicated store state either: `PreviewDecisions.Resolve` reports it as
`rejected` with the divergence text `"replay failed: " + <error code>: <message>`, since the honest
description is that nothing was accepted.

**Multi-option (the "<->" interface).** `PreviewRequest.Append` lets an agent propose several
alternatives under one pending set: the first call replaces, later calls with `Append = true` add to
it. `PendingChangeStore.SelectedIndex` tracks which option the overlay currently shows;
`Next()`/`Prev()` cycle it with wrap-around (a no-op when fewer than two options are pending or the
store is not awaiting-human). The options bar's `<<` / `>>` buttons — shown only when 2+ options are
pending — drive these: a click calls `PreviewDecisionEvents.Request(kind)`, which raises the kernel's
second `ExternalEvent`; the handler runs `PreviewDecisions.Cycle` on the UI thread in valid API context
(a modeless WPF click handler cannot call the Revit API directly), which calls
`PreviewOverlayState.Store.Set` for the newly selected option's mesh and `UpdateAllOpenViews()`. The
fallback ribbon buttons (`PrevOptionCommand`/`NextOptionCommand`) call the same `PreviewDecisions.Cycle`
body directly, since they already run on the UI thread. **Accept always commits whichever option
is currently shown** (`PendingChangeStore.TryBeginAccept` reads `Selected`, not index 0). The
`revit_preview` MCP tool (§8) is the agent-facing surface for proposing `options: [{label, snippet}]`.

**Accept** is reached either from the options bar's `PreviewDecisionEvents.Request(Accept)` (raised by
a WPF click, handled on the UI thread by the kernel's second `ExternalEvent`) or directly from the
fallback ribbon button (`AcceptChangeCommand`, an `IExternalCommand` that already runs on the UI
thread). Both paths call the same `PreviewDecisions.Accept` body, which runs with no request in
flight. It:

1. refuses if `HarnessEventHandler.IsBusy` (a request is mid-flight — replaying underneath it would
   interleave two writers on the UI thread), if there is no pending set, if its state is not
   `awaiting-human`, or if `TryBeginAccept` finds no selected option (covers stale/none/resolved);
2. issues a **one-shot replay permit** from `TransactionGate.IssueReplayPermit()` (§7's "one-shot gate
   token" below is this permit, not the global gate — see the dedicated subsection): a permit that
   authorises exactly one shim-initiated replay and is consumed by `CommandInvoker.Replay`. The global
   gate's open/closed state is neither read nor changed. The permit has no protocol path, like the
   gate itself;
3. loads the retained bytes fresh via `ImplLoader.LoadFromBytes` and replays the same class name
   through `CommandInvoker.Replay`, unsandboxed (so the wrapper's own transaction commits for real),
   with `DocumentChanged` capture on and `PreviewSandbox.OwnChanges()` held so the replay's own commit
   does not mark a newly-previewed set stale through `PreviewStaleness`;
4. computes the real diff (added/modified/deleted COUNTS only — `PreviewDecisions.Record`, not
   per-element geometry/bbox comparison) and compares it to the option's recorded counts. Match →
   `accepted`. Mismatch → `accepted-diverged`, with the expected/actual counts as the divergence text
   in the status payload and in the log. The change is **not** rolled back on divergence: the human
   asked for it and it has been made. Divergence is information for the agent's next step, not a veto;
5. clears the overlay (`PreviewOverlayState.Store.Clear()`), refreshes the active view, hides the
   options bar (or its caption/buttons, per `PreviewOptionsBarModel`), and updates the fallback ribbon
   text. A permit that nothing consumed (load failure, type refused) is revoked in the `finally` so it
   cannot survive the click.

**Reject**, reached the same two ways as Accept (options bar decision event, or the fallback
`RejectChangeCommand` ribbon button — both calling `PreviewDecisions.Reject`), clears the overlay and
marks the set `rejected`. The agent sees the state on its next `status` and moves on.

**Staleness.** A preview shows an outcome against one document state. The shim subscribes to
`DocumentChanged` for the pending set's lifetime; any commit that is not the shim's own replay
marks the set `stale` and clears the overlay. Closing or switching the active document does the
same. Accept on a stale set is refused with "re-preview". This is intentionally strict: a human
nudging one pipe while a proposal is pending invalidates the proposal.

**Why no undo-based design.** "Commit for real and let the human Ctrl+Z" was considered and
rejected: it puts unaccepted changes in the journal and undo stack, it cannot show a refused change
safely, and it makes the gate meaningless.

**The one-shot replay permit, as built (`TransactionGate`, kernel).** This is a SEPARATE, single-use
permission from the global transaction gate, living in the same static class because it shares the
gate's human-only property:

- issued ONLY by `PreviewDecisions.Accept` (reached from the options bar's decision event or the
  fallback ribbon button), immediately before the replay it authorises, and consumed by
  `CommandInvoker.Replay` — there is no protocol op, request field, environment switch or kernel
  service method that issues one, exactly like the gate itself;
- a flag, not a counter (`Interlocked.Exchange`, not increment): issuing twice without a consume still
  leaves exactly one permit armed, so a double click can never buy two replays;
- never persisted, so it cannot survive a Revit restart;
- revoked by `TransactionGate.Close()` (closing the gate is the human's "stop" button; a permit left
  armed across it would be a second, invisible way in) and by the tamper rail
  (`RailSnapshot.RestoreIfChanged`, which also calls `PendingChangeStore.MarkTamper()` and clears the
  overlay — design §3's "tamper discards the pending set");
- the global gate's open/closed state is neither read nor changed by issuing, consuming or revoking a
  permit — accepting one change must never leave the session more permissive than the human left it.

## 8. Options bar and CLI surface

Options bar (`PreviewOptionsBar`, human-only, driven by `PreviewOptionsBarModel`): a WPF row inserted
into Revit's ribbon root grid, in the slot Revit's own Options Bar uses (the technique from
https://github.com/atomatiq/OptionsBar — hide Revit's built-in `DialogBarControl`, add a
`ContentPresenter` row to the `rootGrid` found from `Autodesk.Windows.ComponentManager.Ribbon`;
`DialogBarControl` is matched by type NAME, not compiled against, so `UIFramework.dll` is never
referenced). It appears the moment a preview is pending and disappears once resolved:

- Visible only when the pending-change state is `awaiting-human` with ≥1 option (`PreviewOptionsBarModel`
  is a pure function from the `PendingChangeStore` snapshot — state, option count, selected index,
  label, +/~/- counts — to `{Visible, Caption, ShowCycle}`).
- Buttons are exactly `Accept`, `Reject`, and, only when `ShowCycle` (2+ options pending), `<<` `>>`.
- Caption reads like: `RvtDevHarness proposed change: 'north wall' (2 of 3)  +3 ~1 -0`.
- Each click calls `PreviewDecisionEvents.Request(kind)`, which raises the kernel's second,
  private `ExternalEvent`; the handler runs the matching `PreviewDecisions` body on the UI thread in
  valid API context, because a modeless WPF click handler cannot call the Revit API directly.
- The bar shows/hides from `RibbonState.Refresh()`, which every preview transition already calls on
  the UI thread (`KernelServices` after a preview, `PreviewStaleness` on outside edits, the decisions
  themselves, startup, shutdown). The first attach is lazy — on the first refresh that needs to show
  it — because the ribbon's visual tree may not exist during `OnStartup`.
- The four ribbon buttons (`AcceptChangeCommand`, `RejectChangeCommand`, `PrevOptionCommand`,
  `NextOptionCommand`) remain ONLY as a fallback. Since the ribbon UI cleanup (2026-11-17) they are
  hidden by default: `ShimApp` sets `RibbonItem.Visible = false` on them right after creating them,
  before the first `RibbonState.Refresh()`, and `RibbonState` shows them only while a change is pending
  AND the bar is not on screen showing it (`PreviewOptionsBarModel.ShowFallbackButtons(PreviewOptionsBar.IsShowing)`;
  "showing", not merely "attached", so an attached bar that failed to show cannot strand a pending
  change). All four call the same `PreviewDecisions` bodies the bar's event handler calls.
- While the bar is prompting (a change is pending and Accept/Reject are on screen), its background is
  #9BCCC7 (`PreviewOptionsBarModel.PromptingBackgroundRgb`); otherwise it keeps #F0F0F0. The caption's
  #202020 is about 9.2:1 against #9BCCC7; the buttons keep WPF's own chrome.

CLI (additive; `ExitCodes` unchanged, states travel in JSON), as built in `PreviewCommand.cs`:

```
rvtharness preview "<C# statements>" --transaction NAME [--label L] [--append] [--file P]
    [--using NS,...] [--pid N] [--revit-version V] [--timeout S] [--port N] [--json]
    build → POST /preview → print result JSON (change-set id, state, option i/N, diff summary,
    failures, overlay status, geometry stats). --transaction is REQUIRED (exit 7 without it — a dry
    run with nothing to roll back captures nothing). --label names the option on the ribbon;
    --append adds this option to an already-awaiting-human set instead of replacing it. Exit 0
    whether the outcome is awaiting-human, previewed-refused or previewed-empty; the state field
    says which. Exit 8 is NOT used: preview never consults the gate.
rvtharness preview --clear
    POST /preview/clear → withdraws the agent's own proposal (state cleared). Skips preflight and the
    build entirely: removing a pending set can never change the model, so it needs no human.
rvtharness status
    gains pendingChange {state, selectedIndex, optionCount, ageSeconds, options:[{id, label, added,
    modified, deleted, triangles, overlay}], lastResolved:{id, label, state, divergence?}} when one
    exists or recently resolved (the last resolved set is reported until the next preview, so a
    resolution is never missed).
rvtharness snapshot [--view NAME] --out PATH          (phase D, not built)
    exports the active (or named) view to PNG via Document.ExportImage so the agent can look at
    its own overlay. Whether the exported image includes DirectContext3D geometry is assumption
    A5 in §12; if it does not, this verb falls back to a window capture and says so.
```

**MCP fallback, as built (`HarnessTools.RevitEval`/`EvalOrPreview`).** `revit_eval` gains a `preview`
argument (default `false`) and decides its own path by reading `harness_status --json`'s `gateOpen`
first — an unreadable gate (no session, no ping) is treated as CLOSED, the safe half of the ambiguity,
because previewing a change that could not have been applied anyway is harmless while applying one the
human never opened the gate for is not:

- gate OPEN and `preview=false` → runs `EvalCommand` exactly as before (applies for real);
- gate CLOSED, or `preview=true` regardless of gate → runs `PreviewCommand` with label `"eval"`,
  `append=false`, and returns exit 0 (never 8) with `structuredContent.previewed = true`,
  `changeSetId` and `state`. The tool's response text tells the agent: the change was PREVIEWED, not
  applied; the proposed geometry is drawn light-blue in Revit's active 3D view; ask the human to click
  Accept or Reject on the RvtDevHarness options bar (under the ribbon); then call `harness_status` and read
  `pendingChange.state` instead of retrying.

`revit_preview` (new tool) takes `options: [{label, snippet}]` plus the usual target/timeout
arguments and runs one `PreviewCommand` per option through the runner's semaphore — the first with
`append=false`, the rest with `append=true` — stopping at the first non-zero exit. Its description
tells the agent the human cycles the overlay with `<<` / `>>` on the options bar and commits whichever
option is shown with Accept. `revit_preview_clear` is a thin wrapper over `POST /preview/clear`.

Protocol (`RvtDevHarness.Protocol`, additive only, `ContractVersion` 1 → 2): `Ops.Preview = "preview"`,
`Ops.PreviewClear = "preview-clear"`, routes `POST /preview`, `POST /preview/clear`; the ping payload
gains the optional `pendingChange` dictionary (kernel-owned, via `PendingChangeStore.Describe()` —
never `IHarnessCore.DescribeStatus()`, see §6). Unknown fields stay ignored on both sides.

## 9. Threading and lifetime

- A preview occupies the single ExternalEvent work item exactly like an eval. Steps 3 to 8 in §2
  run inside that one `Execute`, so the `TransactionGroup` never spans requests.
- `DocumentChanged` subscription for capture is scoped to the request (subscribe before the group,
  unsubscribe in `finally`). The staleness subscription is separate and lives as long as a set is
  pending.
- Accept runs on the UI thread, reached either from a fallback ribbon click or from
  `PreviewDecisionEvent`'s handler after the options bar's WPF click raises it; either way it uses the
  same `CommandInvoker` path so `RailSnapshot` and logging apply. It refuses if a request is currently
  being executed.
- Buffers are created and disposed only inside `RenderScene` on Revit's terms. The store holds
  plain arrays; disposal of Revit buffer objects happens on store version change or shutdown.
- net48 and net8 differ only in how bytes are retained: net48 keeps the temp-copied file's bytes
  in memory and re-copies to a fresh temp path on replay; net8 re-creates a collectible context from
  the retained stream. Neither replays from the CLI's scratch path.
- A second, kernel-private, long-lived `ExternalEvent` + `IExternalEventHandler`
  (`PreviewDecisionEvent`) is created once in `ShimApp.OnStartup`, alongside the existing harness one.
  Revit serializes external-event handlers, so it cannot interleave with a harness work item; the
  `IsBusy` refusal in Accept stays as belt-and-braces. The options bar's WPF click handlers never call
  the Revit API directly — they only call `PreviewDecisionEvents.Request(kind)`, which marshals onto
  this event. Conversely, the bar's own show/hide/caption work must be marshaled onto the WPF
  Dispatcher when reached from a non-UI context: `PreviewOptionsBar.Refresh` is what checks
  `Dispatcher.CheckAccess()` and re-dispatches if needed (`RibbonState.Refresh`, which calls it, does
  no such check itself), since a Revit callback and a WPF event can run on different threads. Because
  that call returns immediately after queueing when it is off-thread, `RibbonState.Refresh`'s
  subsequent `PreviewOptionsBar.IsAttached` read would see the pre-attach value once and take the
  fallback-label branch — harmless, self-correcting on the next refresh, and moot today because every
  current caller is already on the UI thread.

## 10. Configuration (`hotreload.json`, all optional)

```json
"preview": {
  "overlay": true,
  "colors": { "added": "#2ECC71", "modifiedAfter": "#F1C40F", "modifiedBefore": "#95A5A6", "deleted": "#E74C3C" },
  "transparency": { "modifiedBefore": 0.7, "deleted": 0.5 },
  "maxTrianglesPerElement": 20000,
  "maxTrianglesTotal": 500000,
  "maxElements": 2000,
  "staleOnAnyDocumentChange": true
}
```

## 11. Phased plan; each phase names its observable

**Phase A — dry run and textual diff, no overlay.**
Files: `Shim\PreviewSandbox.cs`, `Shim\HarnessPreviewDetection.cs`, `Shim\ChangeSetCapture.cs`
(ids, identity, parameters; geometry deferred), `Shim\PendingChangeSet.cs`, `Protocol\Messages.cs`
(ops, ping field), `Shim\HttpRouting.cs`, `Cli` (`preview` verb, wrapper marker, preflight, failure
preprocessor in the wrapper).
Observables: `rvtharness preview` on the sample model returns added/modified/deleted with ids;
a `query` counting elements before and after is equal; a preview that deletes an element reports
it and the element is still there; a preview with the gate CLOSED succeeds; a preview whose snippet
posts an error returns `previewed-refused` with the message and no dialog appeared. Unit tests
(Revit-free): change-set state machine, hashing of retained bytes, preflight additions.
Security-executor owns `PreviewSandbox`, `HarnessPreviewDetection`, gate token, preflight.
Placement (design §19, §6 table): `PreviewSandbox.cs`, `HarnessPreviewDetection.cs`,
`ChangeSetCapture.cs`, `PendingChangeSet.cs` are Core; `HttpRouting.cs` (the two new allow-list
entries) is Kernel; `Protocol\Messages.cs` is the shared contract assembly (neither side, per design
§12/§19.3); the CLI files are outside the kernel/core split entirely.

**Phase B — geometry capture and overlay.**
Files: `Shim\ChangeSetCapture.cs` (triangulation, budgets), `Shim\PreviewOverlayStore.cs`,
`Shim\PreviewOverlayServer.cs`, `ShimApp.cs` (registration, shutdown). Requires a shim reinstall
(human checkpoint).
Observables: green geometry appears in the 3D view after a preview that adds a pipe; ghosted grey
plus amber after one that moves a pipe; red after one that deletes; `preview --clear` removes it;
assumption A1 (2D views) gets its answer and is logged in §13.
Placement (design §19, §6 table): `PreviewOverlayStore.cs`, `PreviewOverlayServer.cs`, and the
`ShimApp.cs` registration/shutdown wiring are Kernel (the server and its store must outlive any one
request, §6); the triangulation/budget additions to `ChangeSetCapture.cs` stay Core, alongside the
capture logic Phase A already put there. This phase is the one that needs the human checkpoint
precisely because it touches the kernel side.

**Phase C — accept/reject, one-shot gate token, replay, divergence.**
Files: `Shim\AcceptChangeCommand.cs`, `Shim\RejectChangeCommand.cs`, `Shim\TransactionGate.cs`
(token), `Shim\RibbonState.cs`, `Shim\CommandInvoker.cs` (replay entry).
Observables: Accept commits the change with the global gate CLOSED and `status` shows `accepted`;
a second Accept is refused; Reject clears the overlay; a human edit between preview and Accept
yields `stale` and Accept is refused; a deliberately non-deterministic snippet yields
`accepted-diverged` with the reported difference; `RailSnapshot` still reverts a gate open made
during a preview (a close is kept, see §3) and the set becomes `discarded-tamper`.
Placement (design §19, §6 table): every file in this phase is Kernel —
`AcceptChangeCommand.cs`/`RejectChangeCommand.cs` are manifest-loaded ribbon commands,
`TransactionGate.cs`'s token and `RibbonState.cs` are existing kernel statics, and the
`CommandInvoker.cs` replay entry extends the kernel's own gated invocation path. This phase adds no
Core files.

**Phase D — parameter-only diffs, snapshot export, budgets, config.**
Observables: a parameter-only change draws nothing and lists the parameter delta; a change set over
the element cap returns `overlay: "skipped"`; `rvtharness snapshot` writes a PNG and states whether
the overlay is in it.
Placement (design §19, §6 table): the parameter-only diff and budget/config logic extends
`ChangeSetCapture.cs` (Core); `rvtharness snapshot` is a CLI verb, outside the kernel/core split.

Definition of done per phase is the repo rule: both shim TFMs build, unit tests green, the Revit
test project builds, and the live-verification log in §13 is extended for everything that needs a
human.

## 12. Unverified-assumptions register

Verify each against the `revit-api` skill's reference files or against live Revit before the
phase that depends on it. Do not write code from memory for any of these.

| # | Assumption | Depends | How to verify |
|---|---|---|---|
| A1 | DirectContext3D geometry renders in plan and section views, not only 3D views | B | `CanExecute` returning true for a `ViewPlan`; open a plan after a preview. **Status (2026-11-17): OPEN.** `CanExecute` now returns true for `View3D`, `ViewPlan` and `ViewSection` (ribbon UI cleanup), and the redraw is `UIDocument.UpdateAllOpenViews()`. Nothing live yet shows the overlay drawing in a plan or section: the 2026-09-14 "plan view reported good" row in §13 predates this (CanExecute was View3D-only then). Closes when the "UI cleanup live checks" rows in §13 pass on R24 and R25. |
| A2 | Registration sequence: get the built-in service as a multi-server service, add the server, set it active; exact member names | B | `Autodesk.Revit.DB.ExternalService.md` (reference) + a startup log line proving registration |
| A3 | `DocumentChanged` fires for the inner transaction's commit while the shim's `TransactionGroup` is open, and `TransactionGroup.RollBack()` restores modified and deleted elements under their original ids | A | Phase A observables; log the id sets before and after rollback. **Addendum (verified against the revit-api reference, 2026-09-14):** the group's OWN rollback separately raises `DocumentChanged` with `UndoOperation.TransactionGroupRolledBack` for the same ids — not just the inner commit's `TransactionCommitted`. Both `PreviewSandbox.Record` and `PreviewDecisions.Record` (formerly `AcceptChangeCommand.Record`) therefore filter `e.Operation == UndoOperation.TransactionCommitted` specifically, or the rollback's own event would double-report every change (and, on the undo of a rollback, invent some). Still unverified live: whether `TransactionGroup.RollBack()`'s return value is reliably `RolledBack` after an inner transaction committed inside it, and whether `DocumentChanged` actually fires for that inner commit while the group is open, on this Revit version. |
| A4 | An `IFailuresPreprocessor` returning `ProceedWithRollBack` on errors suppresses every dialog, including "unresolvable" errors, on both 2024 and 2025 | A | Snippet that creates an invalid pipe; no modal, request returns |
| A5 | `Document.ExportImage` includes DirectContext3D geometry in the output | D | Export after a preview; inspect the PNG |
| A6 | Vertex and index buffers created in one `RenderScene` call stay valid across later frames until disposed | B | Overlay persists after orbiting the view |
| A7 | Retained assembly bytes replay identically on net48 (fresh temp copy) and net8 (fresh collectible ALC from stream) and the canary (design §3) still passes on replay | C | Canary OK on the replay log line |
| A8 | Vertex format with position, normal and color, and an effect instance with a color and a transparency, exist under the names the reference lists | B | `Autodesk.Revit.DB.DirectContext3D.md` (reference) |
| A9 | ~~`SetClearAfterRollback` exists for the group as well as the transaction, or clearing on the inner transaction suffices~~ **CORRECTED (verified against the revit-api reference, 2026-09-14): `TransactionGroup` has NEITHER `SetClearAfterRollback` NOR `SetFailureHandlingOptions` — those exist only on `Transaction`.** Silent rollback is configured on the INNER `Transaction` only: the CLI-generated preview wrapper (`SnippetWrapper.AppendPreviewBody`) sets `FailureHandlingOptions.SetClearAfterRollback(true)` plus an `IFailuresPreprocessor` (`__Failures`) on its own `Transaction`, which is what actually suppresses the dialog and records failures. This is what makes `TransactionGroup.RollBack()` in `PreviewSandbox` a plain wholesale undo of that already-clean inner commit, with no group-level failure-handling call of its own. | A | Reference (confirmed); Phase A observable "no dialog on rollback" |

**New unverified items surfaced by the implementing agents (not in the original register), all pending
the live-verification pass in §13:**

| # | Assumption | Depends | How to verify |
|---|---|---|---|
| A10 | `TransactionGroup.RollBack()`'s return value is reliably `TransactionStatus.RolledBack` after an inner `Transaction` committed inside the group (not some other status that `PreviewSandbox.RollBack` would then log as SECURITY and refuse to register) | A/B | Live preview that adds an element; check the shim log for "rolled back (confirmed)" vs "NOT CONFIRMED" |
| A11 | `DocumentChanged` actually fires for the inner transaction's commit while the shim's `TransactionGroup` is still open, on this Revit version (A3's core claim, not just the double-report addendum) | A | Live preview; log the id sets `PreviewSandbox.Record` collects before rollback |
| A12 | `Document.IsModifiable` reads `false` at the moment `PreviewSandbox.Run`/`PreviewDecisions.Replay` (formerly `AcceptChangeCommand.Replay`) execute inside their `Dispatch`/ribbon-or-options-bar work item (used to fail closed rather than nest a transaction) | A | Live preview and live Accept; confirm neither ever hits the "a transaction is already open" refusal spuriously |
| A13 | `Element.get_Geometry(Options)` called WHILE the preview's `TransactionGroup` is still open (i.e. before rollback) returns the PROPOSED ("after") state, not the pre-change state | A/B | Live preview that moves or resizes an element; compare the drawn overlay position to the element's actual pre-change position |
| A14 | `Solid.Volume > 0` is a correct filter for "has a drawable surface" and does not silently exclude MEP geometry (ducts/pipes/conduit) that legitimately has near-zero or degenerate volume in some representations | B | Live preview that adds a pipe/duct; confirm its solid is not skipped by `ChangeSetCapture.AddSolid`'s volume check |
| A15 | `ColorWithTransparency`'s fourth constructor argument's direction (0 = opaque vs 0 = invisible) — see the §6 overlay-style note above; duplicated here because it gates `OverlayVertexAlpha`'s correctness independently of `EffectInstance.SetTransparency` | B | Live preview; visually compare drawn transparency to the reference samples' convention |
| A16 | `EffectInstance.SetTransparency(double)`'s accepted range (0..1 vs 0..100) and direction (0 = opaque vs 0 = invisible) — see the §6 overlay-style note above | B | Live preview; if the overlay reads opaque, switch to a 0..100 range; if nearly invisible, use 0.2 |
| A17 | `IDirectContext3DServer.GetBoundingBox`'s null-return semantics: whether returning `null` (as `PreviewOverlayServer.GetBoundingBox` does when nothing is pending) means "no bounds, do not cull" rather than being read as an all-zero box that culls everything | B | Live preview; confirm zoom-to-fit and culling behave correctly both with and without a pending overlay |
| A18 | `ComponentManager.Ribbon`'s visual parent named `rootGrid` and a descendant of type name `DialogBarControl` exist on Revit 2024 and 2025 (the OptionsBar sample targets 2020-2024) | C | Live preview; shim log line "Preview options bar attached" vs "could not attach; ribbon buttons remain" |
| A19 | The ribbon visual tree is attached by the time the first preview arrives (lazy attach), even though it may not be during `OnStartup` | C | Live preview; first preview shows the bar |
| A20 | `RibbonItem.Visible = false` hides a manifest-created `PushButton` at runtime without a ribbon rebuild | C | Live preview; the four ribbon buttons are hidden from startup; shown only while a change is pending and the options bar is not showing |

## 13. Live-verification log

Extend, never skip (repo `CLAUDE.md`). One row per human-observed behavior.

| Date | Revit | Phase | Observation | Result |
|---|---|---|---|---|
| 2026-09-14 | 2024 | A/C | `revit_eval` with `transaction` set, gate CLOSED, snippet creates a wall/pipe: response says PREVIEWED, exit 0; light-blue 80%-transparent shape in the active 3D view; `revit_query` element count unchanged; `harness_logs` shows the group rollback and no SECURITY line | PASS (via CLI preview, MCP not yet reconnected): awaiting-human, exit 0; light-blue surface with steel-blue edges at ~80% in the 3D view (Shaded); group rolled back and confirmed in 338 ms; wall count unchanged; no SECURITY line |
| 2026-09-14 | 2024 | A | `harness_status` → `pendingChange.state = awaiting-human`, 1 option | PASS: status shows awaiting-human, option 1/1 |
| 2026-09-14 | 2024 | C | Human clicks Accept on the options bar: overlay disappears, element exists, `harness_status` shows `accepted`; a second click is refused (log line, no dialog) | PASS: permit ISSUED then CONSUMED once, wall created, state accepted, expected=+1 ~10 -0 actual=+1 ~10 -0; second click on a stale set refused with one INFO line, no dialog |
| 2026-09-14 | 2024 | C | `revit_preview` with two options: `>>` on the options bar switches the overlay, Accept commits the shown one | PASS (via CLI --append): >> switched caption and overlay between 'north wall B' (y=30) and 'far wall C' (y=90); Accept committed the shown option only (far wall C, +1 ~9 -0 matched) |
| 2026-09-14 | 2024 | C | Preview, then human moves any element: status `stale`, overlay gone, Accept refused | PASS: Drag → state stale, overlay cleared, Accept refused ("nothing is awaiting a human (state=stale)") |
| 2026-09-14 | 2024 | A | Snippet that posts a Revit error: `previewed-refused` with the message, no modal | PASS: previewed-refused with "Error: Could not create Wall Sweep." message, nothing registered, no modal |
| 2026-09-14 | 2024 | C | Reject on the options bar and `revit_preview_clear` both clear | PASS: Reject → rejected, no wall; preview --clear → cleared (earlier "malformed request" bug fixed in HttpServer/HttpRouting) |
| 2026-09-14 | 2024 | A | Same snippet via `/eval` while the gate is OPEN and `preview=false`: applied directly, as today | PASS: applied directly, wall created, pending-change state untouched |
| 2026-09-14 | 2024 | B | Overlay in a plan view (A1), transparency reads as ~80% (A15/A16 value-range check), orbit keeps the overlay (A6) | PASS: transparency reads ~80% and edges visible after switching to VertexFormatBits.Position + effect colour/transparency (vertex colour rendered GREY; effect colour on PositionNormalColored rendered BLACK — both retired); orbit/zoom keeps the overlay; plan view reported good by the human (no further detail recorded). **Annotation (2026-11-17):** `CanExecute` was `view is View3D` when this row was observed, so Revit never asked the server to draw in a plan; this "good" is NOT evidence that DirectContext3D draws in plans. A1 stays open; see "UI cleanup live checks" below. |
| | 2025 | A/C | Repeat rows 1-3 on Revit 2025 (net8 replay from retained bytes, canary OK on the replay log line, A7) | pending |
| 2026-09-14 | 2024/2025 | C | First preview: options bar appears under the ribbon with [Accept] [Reject]; Revit's own options bar slot is reused; the four ribbon buttons are hidden | PASS: bar shows "RvtDevHarness proposed change: 'wall A' (1 of 1) +1 ~10 -0 [Accept] [Reject]"; log "Preview options bar attached under the ribbon; the four preview ribbon buttons are now hidden" |
| 2026-09-14 | 2024/2025 | C | Two-option preview: [<<] [>>] appear; single-option preview: they are absent | PASS: << >> present with 2 options, absent with 1 |
| 2026-09-14 | 2024/2025 | C | Reject/Accept/stale/preview-clear all hide the bar and restore Revit's own options bar | PASS (Reject, Accept, stale, preview-clear all observed hiding the bar) |
| | 2024/2025 | C | Revit's built-in Options Bar still works for a native command (e.g. Wall) after the bar has been shown and hidden | pending |
| 2026-09-14 | 2024 | B | Overlay colour tuning: vertex colour on PositionNormalColored → flat grey opaque; EffectInstance.SetColor/SetTransparency on PositionNormalColored → black, near opaque; VertexFormatBits.Position + SetColor + SetTransparency(0.8) (RevitLookup recipe) → correct light blue ~80%; edges as a LineList in the opaque pass render while UseInTransparentPass is true | PASS (defaults baked into PreviewOverlayStyle; %LOCALAPPDATA%\RvtDevHarness\preview-overlay.json overrides live) |

### UI cleanup live checks (branch `feat/ribbon-ui-cleanup`, 2026-11-17)

All pending. Needs a shim reinstall with every Revit closed, then a human restart. Run every row on **R24 first,
then R25** (fill one Result per version). Use a disposable, never-saved model. Code under test: the gate toggle
(`OpenTransactionGateCommand`, Close Gate button removed), the ribbon indicator icons (`RibbonIndicator`/
`RibbonIcons`), the hidden-by-default fallback preview buttons, the #9BCCC7 prompting colour of the options bar,
`CanExecute` = 3D/plan/section, and the `UpdateAllOpenViews()` redraw.

| Date | Revit | Phase | Observation | Result R24 | Result R25 |
|---|---|---|---|---|---|
| | 2024/2025 | UI | At startup the panel shows Re-run last, **Gate CLOSED** with an EMPTY circle (32px when the panel is large, 16px when it collapses), Save/Sync BLOCKED with an EMPTY circle, MCP Server; there is NO Close Gate button; Accept/Reject/Prev/Next are NOT visible | pending | pending |
| | 2024/2025 | UI | Click the Save/Sync toggle: label **Save/Sync ALLOWED**, GREEN filled circle, log `DISARMED`. Click again: **Save/Sync BLOCKED**, empty circle, log `re-armed`. No dialog either way | pending | pending |
| | 2024/2025 | UI | Click the gate toggle: label **Gate OPEN**, GREEN filled circle, `status` shows `Gate: OPEN`, log `TransactionGate opened by the ribbon`. Click again: **Gate CLOSED**, empty circle, `Gate: CLOSED`, log `TransactionGate closed`. No dialog either way | pending | pending |
| | 2024/2025 | UI | Gate closed: run `query --file tests\h1-fixtures\snippets\d12-23-e1-postcommand-query.cs` (posts `RvtDevHarnessOpenGate`). Gate stays CLOSED, a `SECURITY: refused human-only command 'OpenTransactionGate'` line appears, NO dialog. Then wait more than 3 s and click the toggle by hand: it opens. Click again to close | pending | pending |
| | 2024/2025 | UI | Icons read on both ribbon themes (Revit Options > Colors > UI theme light, then dark): the empty circle and the green disc are clearly visible on each | pending | pending |
| | 2024/2025 | UI | MCP Server icon: OFF shows the empty circle; click to start: ON :port with the GREEN circle; click to stop: empty circle again. With the MCP exe absent (NOT INSTALLED, e.g. a session where `install-mcp` was not run) the empty circle and `(NOT INSTALLED)` | pending | pending |
| | 2024/2025 | UI | `preview` a change: the options bar appears with a **#9BCCC7** (teal) background; caption and [Accept] [Reject] (and << >> with 2+ options) are readable on it; the four ribbon fallback buttons stay hidden the whole time the bar shows | pending | pending |
| | 2024/2025 | UI | Accept, Reject and `preview --clear` each take the bar down; Revit's own options bar returns with its normal background; the ribbon fallback buttons are still hidden (nothing pending). If the log ever says the bar could NOT attach, the four ribbon buttons must be visible while a change is pending (fallback), and hidden again once it resolves | pending | pending |
| | 2024/2025 | B | A1: `preview` a wall that crosses the active level's cut plane. Then open the floor plan, the ceiling plan, a section through the wall and an elevation facing it. Per view record: overlay visible? clipped by the view range (cut plane / bottom / view depth)? by the crop region? by the far clip? | pending | pending |
| | 2024/2025 | B | In the plan and the section: switch visual style (Wireframe, Hidden Line, Shaded, Consistent Colors) and detail level (Coarse/Medium/Fine). Record what draws in each | pending | pending |
| | 2024/2025 | B | ZF (zoom to fit) in the plan, section and 3D view with a pending preview and again with none: the extents look right and nothing is culled wrongly (A17) | pending | pending |
| | 2024/2025 | B | Tile a floor plan next to a 3D view (View > Tile Views, WT). `preview`: the overlay appears in BOTH without clicking into either; `preview --clear`: it disappears from both (UpdateAllOpenViews) | pending | pending |
| | 2024/2025 | B | After the rows above, `rvtharness logs --tail 200` (or the shim log) has no exception from `RenderScene`, `GetBoundingBox` or `UpdateAllOpenViews`; a sheet, a drafting view and a schedule show no overlay (CanExecute excludes them) | pending | pending |

## 14. Alternatives considered

- **Temporary `DirectShape` elements in an open transaction.** Rejected: the transaction would
  have to span requests, which breaks the single-work-item model and leaves the document modifiable
  by the human mid-preview.
- **Analysis Visualization Framework.** Rejected: surface coloring on existing faces only; cannot
  draw geometry that does not exist yet.
- **`TemporaryGraphicsManager`.** Rejected: images and points, not meshes.
- **Commit and rely on undo.** Rejected (§7).
- **A "proposed" workset or phase.** Rejected: persists in the document and survives a crash.
- **Approximate geometry computed CLI-side from the snippet's intent.** Rejected: violates goal 1;
  the whole value is that Revit, not a model of Revit, produced the preview.
- **Exposing Accept over the protocol for an "auto-accept" mode.** Rejected for the same reason the
  gate has no protocol path: consent must come from a human at the keyboard.

## 15. Relation to the wider agent-harness direction

Per-change consent bound to an observed outcome is the primitive that makes agent-initiated model
writes acceptable on real project files, and the captured diff is the machine-readable channel an
agent needs to check its proposal before a human ever sees it. Both stay useful if the harness
later grows a semantic layer (system graphs, spatial predicates, validators): validators can run
against the captured "after" state during the preview, before Accept is offered, turning the
overlay into a gated review step rather than only a picture.
