# In-model visualization tools

Common visual steps are direct tool calls, so that an agent does not write Revit code for them. They act on the
active view. Nothing they show is a model element, with one exception: the display style of an analysis (§4).

## 1. Tools

| MCP tool | Actions | CLI | Gate |
|---|---|---|---|
| `revit_show` | `isolate`, `hide`, `color`, `reset` | `viz <action>` | open |
| `revit_show` | `select`, `zoom` | `viz <action>` | not needed |
| `revit_overlay` | `show` | `viz overlay` | open |
| `revit_overlay` | `list`, `clear` | `viz overlay-list`, `viz overlay-clear` | not needed |
| `revit_analysis` | `show`, `clear` | `viz analysis`, `viz analysis-clear` | open |

The arguments travel as one JSON object, `spec`, in the pipe op `core.viz.<action>`. `VizRequest` checks every field; a
field that the action would ignore is refused. `VizRequest.Fields` lists what each action takes. From the command line:

```powershell
rvtharness viz isolate --spec '{"categories":["Walls"]}'
rvtharness viz color   --spec '{"categories":["Walls"],"parameter":"Length","model":"Claude Opus"}'
rvtharness viz overlay --file shapes.json
```

- **Elements** are named by `ids` or `categories` (the name Revit shows, or `OST_...`).
- **Data** is `values` (one number or text per element) or `parameter` (read from the element, else from its type, in
  project units). Numbers get a stepped palette, text gets distinct colors, and the result carries the legend.
- **Shapes** are points, lines, boxes and triangles at model coordinates, in `length_unit`.
- **Samples** are points with a value or a vector, for `revit_analysis`.

## 2. The frame

Anything beyond isolate, hide, select and zoom happens inside a frame on the view: Revit's Temporary View Properties
mode, titled `RvtDevHarness - {model}`, with border color `#71EDA9`. `{model}` is the AI model doing the work. The
server cannot know that name, so the tool requires it.

- Closing the frame in Revit, or `revit_show reset`, removes the colors and stops the overlays from drawing. Analysis
  results are the exception: Revit gives no event that could edit the view when a person closes the frame, so they
  stay until `reset` or `revit_analysis clear`.
- An overlay draws only in the view it was made for, and only while that view shows a harness frame. When a frame is
  opened anew, layers left from an earlier one in that view are dropped first.
- A Temporary View Properties mode that someone else turned on is never taken over (`frame-in-use`).

## 3. Placement

| Piece | Where | Why |
|---|---|---|
| `DataOverlayServer`, `DataOverlayStore` | kernel | A DirectContext3D server is registered once and must outlive core reloads. Separate from the preview overlay, so neither can replace or clear the other |
| `IHarnessKernel.SetOverlayLayer`, `ClearOverlayLayers`, `DescribeOverlayLayers` | Protocol | `ContractVersion` 3 to 4 |
| `Core\Viz\*` | core | Parsing, palettes, geometry, the ops, and the Revit calls (`RevitVizSession`) |

The contract change means that this needs a shim reinstall and a Revit restart once. Later changes to the tools only
need `reload-core`.

Limits: 16 layers and about 400,000 triangles in all; 5,000 elements and 300,000 triangles per overlay; 2,000 elements
per analysis; 5,000 shapes; 5,000 samples.

## 4. Safety

- **Gate.** Isolate, hide, color, reset, overlay show and both analysis actions edit the view in transactions, so they
  need the human-opened gate, checked in the work item. This is the strict reading: temporary view changes could be let
  through a closed gate, and that would be a change to `VizOps.Ungated`.
- **Transactions.** Each is the harness's own and handles failures without a dialog. Opening the frame and working in it
  are one group, rolled back when the work is refused or fails. In a workshared model, Revit can refuse to edit a view
  that someone else owns (`revit-refused` or an error); nothing here works around that.
- **Undo and "modified".** The edits appear in Revit's undo list and can mark the model as modified. Nothing is saved.
- **Pending previews.** Even an edit that is rolled back counts. The edits raise `DocumentChanged`, so a change waiting for Accept goes stale. Show first, then
  preview.
- **Analysis style.** Revit needs a display style element. The harness keeps at most one per view, named
  `RvtDevHarness <style> (view <id>)`, and deletes it on clear. It never touches results or styles of other tools.

## 5. Refusals

Exit 1, `error.code`:

| Code | Meaning |
|---|---|
| `bad-arguments` | The message names the argument |
| `no-document` | No document is open |
| `view-unsupported` | The active view cannot show this, or no graphical view is active |
| `nothing-matched` | No element, value or surface was found |
| `frame-in-use` | Temporary View Properties is on and is not the harness's |
| `analysis-in-use` | Another tool's analysis results are in the view |
| `overlay-refused` | Too many layers or triangles |
| `revit-refused` | Revit did not keep the change; the message says why |

A closed gate is exit 8, as everywhere.

## 6. Verification

**Unit tests (no Revit):** `VizOpsTests` (gate per action, arguments, frame, legend, overlay store) and
`VizCommandTests` (command line, tool arguments, audit log).

**Live checks (human at Revit, 2024 and 2025):**

| # | Check | Expected |
|---|---|---|
| Z1 | Each gated action with the gate closed | `gate-closed`; the view does not change |
| Z2 | Isolate walls, then doors, then `reset`; hide some elements | Each isolate replaces the last; reset restores the view |
| Z3 | `color` rooms or walls by a parameter in a plan and in 3D | Frame titled `RvtDevHarness - {model}` in `#71EDA9`; colors match the legend |
| Z4 | `color` twice, without and with `add` | Without: the first colors go. With: they stay. The frame survives both |
| Z5 | `overlay` with each shape type and with elements, in 3D, plan and section | Right place, color and transparency; hidden behind nothing unexpected; no flicker, also on a mirrored door |
| Z6 | Close the frame by hand while an overlay shows, then open a new one | The overlay disappears at once, and does not come back |
| Z7 | Switch views, close the document, reopen it | The overlay draws only in its own view; none is left after reopening |
| Z8 | `analysis` with each style, values and samples, explicit `min` and `max` wider than the data | Colors follow the given range; legend, unit and text are right; arrows have a readable length |
| Z9 | `analysis` on family instances (furniture, doors) | Painted where the elements are, not at the origin |
| Z10 | `analysis` twice, then `clear`; look at the project's display styles | One harness style while shown, none after |
| Z11 | `analysis` in a view with another tool's results, and `color` in a view with Temporary View Properties on | `analysis-in-use`; `frame-in-use`; nothing changes |
| Z12 | A view with a template, a sheet and a schedule | Works or a clear refusal; no dialog |
| Z13 | `zoom` and `select` in a plan and in 3D, gate closed | Works; the model is not marked as modified |
| Z14 | Preview a change, then `color` | The pending change shows as stale and Accept refuses it |
| Z15 | A large overlay (about 100,000 triangles), then orbit | Stays smooth enough to use |
| Z16 | Isolate, then `color`, then `reset` | Nothing stays hidden |
| Z17 | `analysis`, then close the frame by hand | Record whether the results stay; `reset` removes them |
| Z18 | `color` rooms in a plan | Record whether anything shows (room fill is off by default) |

**Log**

- 2026-12-27: built for 2023 to 2027 and unit-tested on Linux. No live check has been run.
