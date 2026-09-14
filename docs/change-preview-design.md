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
                                    RefreshActiveView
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
  gate or guard change during the preview is reverted, logged as SECURITY, and additionally
  discards the pending change set.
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

**Placement.** Since the kernel/core split (design §19), "the shim" is two components with different
reload behavior, and this feature's pieces land on whichever side each one's lifetime requires:

| Piece | Side | Why |
|---|---|---|
| DirectContext3D forwarding server + mesh store (plain arrays) | Kernel | Registered once in `OnStartup` with `ExternalServiceRegistry`; a server object registered from hot-loaded code would dangle the moment that code's load context unloads (net8, every run) or pin every temp copy forever (net48) — the same reasoning §12/§19.2 already give for keeping the ExternalEvent kernel-side. |
| Pending change set + staleness `DocumentChanged` subscription | Kernel | A subscription that must outlive one request, exactly like the never-hot-reloads list in design §11. |
| One-shot gate replay token (`TransactionGate`) | Kernel | `TransactionGate` itself is kernel (§19.2); the token is part of its state, has no protocol path, and is flipped only by the human-driven Accept command. |
| Accept/Reject ribbon commands + `RibbonState` | Kernel | Manifest-loaded ribbon buttons are established at startup (design §11) and are a human-only control surface, same as the existing gate/guard buttons. |
| Replay entry in `CommandInvoker` | Kernel | `CommandInvoker` is kernel (§19.2); Accept replays through the same gated path everything else uses. |
| `preview`/`preview-clear` op handling, `PreviewSandbox` orchestration | Core | New request-shaped behavior — exactly the kind of churn the split moved out of the never-reloadable component (§19.1). |
| `ChangeSetCapture` (geometry, parameters, budgets) | Core | Same reasoning: iterates and evolves with the feature, no reason to force a shim reinstall per tweak. |
| Mesh push into the kernel's overlay store | Core, via a kernel service | The core computes the mesh; it hands the result to a kernel-owned service (an addition to `IHarnessKernel`, or a narrower service the kernel exposes) rather than touching the store directly, so the store itself stays kernel-owned per the row above. |
| `DescribeStatus` contribution of `pendingChangeSet` | Core | `IHarnessCore.DescribeStatus()` is the core's own status bag (design §19.3); the pending-change-set summary is core state, copied by the kernel into `ping` like any other `coreStatus` entry (§19.6). |

`HttpRouting` stays an explicit allow-list (design §19.6): `/preview` and `/preview/clear` are each a
one-line addition there — a kernel change, but a trivial and mechanical one, not a sign the feature
itself lives in the kernel. Hot-loaded code (the snippet) never references a harness assembly (design
§12), so snippets do not push meshes themselves regardless of which side ends up computing them.
`RevitAPI.dll` carries the DirectContext3D namespace, so the kernel's zero-dependency rule (repo
`CLAUDE.md`) holds either way.

**Registration.** Once, in `ShimApp.OnStartup`, wrapped like everything else there so a failure
degrades to "no overlay" and never to a failed startup: get the built-in
`BuiltInExternalServices.DirectContext3DService` from `ExternalServiceRegistry`, add the shim's
server, activate it. The server implements `IDirectContext3DServer` (and through it
`IExternalServer`: name, description, vendor id, server id, service id).

**Server behavior.**

- `UsesHandles` returns false. Handles persist external geometry as document elements
  (coordination models); the overlay must leave the document untouched.
- `CanExecute(view)` returns true for 3D views and, once assumption A1 in §12 is verified, for
  plan and section views. Until then, 3D only.
- `UseInTransparentPass(view)` returns true. Ghosted "before" and "deleted" geometry is drawn in
  the transparent pass; "added" and "modified-after" geometry in the opaque pass.
  `DrawContext.IsTransparentPass()` selects which batches to submit.
- `GetBoundingBox(view)` returns the union of the batches, so Revit culls correctly and zoom-to-fit
  behaves.
- `RenderScene(view, displayStyle)` rebuilds `VertexBuffer` / `IndexBuffer` pairs when the store's
  version counter has changed since the last frame and otherwise resubmits the cached buffers with
  `DrawContext.FlushBuffer`. Vertex format: position, normal, color. One effect instance per
  batch kind. Buffers are created inside `RenderScene`, never from the request thread.
- After the store changes, the shim calls `UIDocument.RefreshActiveView()` from the ExternalEvent
  handler (already on the UI thread) so the frame is redrawn without waiting for user input.

**Batch kinds and colors** (defaults, overridable in `hotreload.json`):

| Kind | Pass | Default |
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

**Pending change set.** The shim holds at most one, matching the single work-item slot of
`HarnessEventHandler`. A new preview replaces a pending one (the agent's latest proposal wins) and
the replacement is logged. States:

```
awaiting-human -> accepted | accepted-diverged | rejected | cleared | stale | discarded-tamper
previewed-refused  (terminal on arrival: Revit refused the change; nothing to accept)
```

**Accept** is an `IExternalCommand` behind a ribbon button, so it runs on the UI thread with no
request in flight. It:

1. refuses if there is no pending set, if its state is not `awaiting-human`, or if it is stale;
2. takes a **one-shot gate token** from `TransactionGate`: a token that permits exactly one
   shim-initiated replay and is consumed by it. The global gate's open/closed state is not read and
   not changed. The token has no protocol path, like the gate itself;
3. replays the retained bytes with the same class name through `CommandInvoker` on a fresh
   `ImplLoader` load, in a committed transaction, with `DocumentChanged` capture on;
4. computes the real diff and compares it to the preview: per category, counts of added, modified
   and deleted; per element, triangle count and bounding box within a tolerance; the failure list.
   Match → `accepted`. Mismatch → `accepted-diverged`, with the differences in the status payload
   and in the log. The change is **not** rolled back on divergence: the human asked for it and it
   has been made. Divergence is information for the agent's next step, not a veto;
5. clears the overlay and updates the ribbon text.

**Reject** clears the overlay and marks the set `rejected`. The agent sees the state on its next
`status` and moves on.

**Staleness.** A preview shows an outcome against one document state. The shim subscribes to
`DocumentChanged` for the pending set's lifetime; any commit that is not the shim's own replay
marks the set `stale` and clears the overlay. Closing or switching the active document does the
same. Accept on a stale set is refused with "re-preview". This is intentionally strict: a human
nudging one pipe while a proposal is pending invalidates the proposal.

**Why no undo-based design.** "Commit for real and let the human Ctrl+Z" was considered and
rejected: it puts unaccepted changes in the journal and undo stack, it cannot show a refused change
safely, and it makes the gate meaningless.

## 8. Ribbon and CLI surface

Ribbon (shim panel, human-only, alongside the gate and guard buttons):

- **Accept Change** — enabled only in `awaiting-human`. Tooltip: change-set id (short), counts,
  age, snippet's transaction name.
- **Reject Change** — enabled in `awaiting-human`; also clears a `stale` overlay if one lingered.

CLI (additive; `ExitCodes` unchanged, states travel in JSON):

```
rvtharness preview "<C# statements>" [--transaction NAME] [--file P] [--using NS,...]
    build → POST /preview → print result JSON (change-set id, state, diff summary, failures,
    overlay status, geometry stats). Exit 0 whether the outcome is awaiting-human or
    previewed-refused; the state field says which. Exit 8 is NOT used: preview never needs the gate.
rvtharness preview --clear
    POST /preview/clear → withdraws the agent's own proposal (state cleared). Safe: it only ever
    removes a pending set, so it needs no human.
rvtharness status
    gains pendingChangeSet {id, state, age, counts, divergence?} when one exists or recently resolved
    (the last resolved set is reported until the next preview, so a resolution is never missed).
rvtharness snapshot [--view NAME] --out PATH          (phase D)
    exports the active (or named) view to PNG via Document.ExportImage so the agent can look at
    its own overlay. Whether the exported image includes DirectContext3D geometry is assumption
    A5 in §12; if it does not, this verb falls back to a window capture and says so.
```

Protocol (`RvtDevHarness.Protocol`, additive only): `Ops.Preview = "preview"`,
`Ops.PreviewClear = "preview-clear"`, routes `POST /preview`, `POST /preview/clear`; the ping
payload gains the optional `pendingChangeSet` object. Unknown fields stay ignored on both sides.

## 9. Threading and lifetime

- A preview occupies the single ExternalEvent work item exactly like an eval. Steps 3 to 8 in §2
  run inside that one `Execute`, so the `TransactionGroup` never spans requests.
- `DocumentChanged` subscription for capture is scoped to the request (subscribe before the group,
  unsubscribe in `finally`). The staleness subscription is separate and lives as long as a set is
  pending.
- Accept runs on the UI thread from a ribbon click; it uses the same `CommandInvoker` path so
  `RailSnapshot` and logging apply. It refuses if a request is currently being executed.
- Buffers are created and disposed only inside `RenderScene` on Revit's terms. The store holds
  plain arrays; disposal of Revit buffer objects happens on store version change or shutdown.
- net48 and net8 differ only in how bytes are retained: net48 keeps the temp-copied file's bytes
  in memory and re-copies to a fresh temp path on replay; net8 re-creates a collectible context from
  the retained stream. Neither replays from the CLI's scratch path.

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
`accepted-diverged` with the reported difference; `RailSnapshot` still reverts a gate change made
during a preview and the set becomes `discarded-tamper`.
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
| A1 | DirectContext3D geometry renders in plan and section views, not only 3D views | B | `CanExecute` returning true for a `ViewPlan`; open a plan after a preview |
| A2 | Registration sequence: get the built-in service as a multi-server service, add the server, set it active; exact member names | B | `Autodesk.Revit.DB.ExternalService.md` (reference) + a startup log line proving registration |
| A3 | `DocumentChanged` fires for the inner transaction's commit while the shim's `TransactionGroup` is open, and `TransactionGroup.RollBack()` restores modified and deleted elements under their original ids | A | Phase A observables; log the id sets before and after rollback |
| A4 | An `IFailuresPreprocessor` returning `ProceedWithRollBack` on errors suppresses every dialog, including "unresolvable" errors, on both 2024 and 2025 | A | Snippet that creates an invalid pipe; no modal, request returns |
| A5 | `Document.ExportImage` includes DirectContext3D geometry in the output | D | Export after a preview; inspect the PNG |
| A6 | Vertex and index buffers created in one `RenderScene` call stay valid across later frames until disposed | B | Overlay persists after orbiting the view |
| A7 | Retained assembly bytes replay identically on net48 (fresh temp copy) and net8 (fresh collectible ALC from stream) and the canary (design §3) still passes on replay | C | Canary OK on the replay log line |
| A8 | Vertex format with position, normal and color, and an effect instance with a color and a transparency, exist under the names the reference lists | B | `Autodesk.Revit.DB.DirectContext3D.md` (reference) |
| A9 | `SetClearAfterRollback` exists for the group as well as the transaction, or clearing on the inner transaction suffices | A | Reference; Phase A observable "no dialog on rollback" |

## 13. Live-verification log

Extend, never skip (repo `CLAUDE.md`). One row per human-observed behavior.

| Date | Revit | Phase | Observation | Result |
|---|---|---|---|---|
| | | | | |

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
