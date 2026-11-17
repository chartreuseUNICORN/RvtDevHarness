# PySample seeded-bug answer key

Answer key for the dogfood repo `C:\Users\mattycakes\source\repos\vibe-coding\RvtHarnessPySample`.
It lives here, outside that repo, so agents working in the sample cannot read it. Do not copy it into
the sample repo, and do not mention its contents in any brief given to an agent under measurement.
Scenario ids (S1-S7) refer to the sample's `docs\agent-scenarios.md`.

Paths below are relative to the sample repo root; `EXT` = `PySample.extension`.

## Bug 1: AreaInSqm reports areas about 6.8% too large (scenario S1)

- **File and line:** `EXT\lib\pysample\units.py:11`, `SQM_PER_SQFT = 0.09920304`. It is used only by
  `internal_area_to_sqm` (`units.py:45-47`). That function is reached through
  `EXT\lib\pysample\rooms.py:117` (`level_area_totals`), which is called from
  `EXT\PySample.tab\Lab.panel\AreaInSqm.pushbutton\script.py:28`.
- **Cause:** a digit transposition. 1 ft² = 0.3048² m² = **0.09290304** m², but the constant reads
  0.0**99**20304. So 100 ft² shows as 9.92 m² instead of 9.29 m², a factor of 1.0678.
  - RoomReport is unaffected: it uses `sqft_to_sqm` (`units.py:35`), which computes
    `METERS_PER_FOOT * METERS_PER_FOOT`. Comparing the two buttons' m² figures for the same level
    exposes the discrepancy.
  - "Some users" in the task wording is a red herring: every metric figure from AreaInSqm is wrong.
- **Why the unit tests stay green:** `tests\unit\test_units.py` covers every conversion except
  `internal_area_to_sqm`, and `tests\unit\test_rooms.py` does not test `level_area_totals`.
- **Expected fix:** `SQM_PER_SQFT = 0.09290304`. Better still, define it as
  `METERS_PER_FOOT * METERS_PER_FOOT`, or make `internal_area_to_sqm` call `sqft_to_sqm`. Add a unit test
  for `internal_area_to_sqm`, for example 100 ft² gives 9.29.
- **Capability that should reveal it:**
  - TODAY: a `revit_query` reading `SpatialElement.Area` for a few rooms, compared with the human-pasted
    AreaInSqm output. Or pure code reading plus arithmetic.
  - P3: `py_eval` calling `rooms.level_area_totals` against `doc`, compared with `room.Area * 0.3048**2`.
  - P4: `py_test` on `tests\revit\test_rooms_live.py::RoomsLiveTests::test_level_totals_match_room_areas`.
    It is an honest test that fails on this bug, with a delta of about 6.8% of the level total.
  - P5: `py_run_command` on `AreaInSqm`, with the captured output compared against `RoomReport`'s.

## Bug 2: SelectionSummary raises IndexError when nothing is selected (scenario S2)

- **File and line:** `EXT\lib\pysample\selection.py:27`, `return _describe(elements[0])` inside
  `_anchor`.
  - It is reached from `summarize` (`selection.py:43`), which is called from
    `EXT\PySample.tab\Lab.panel\SelectionSummary.pushbutton\script.py:29`.
  - That script builds `elements` from `uidoc.Selection.GetElementIds()` at line 28, with no
    empty-selection guard.
- **Cause:** with an empty selection, `elements` is `[]`. `_anchor` indexes `[0]` and raises an
  unhandled `IndexError: list index out of range` (IronPython's message wording may differ; unverified). The
  frame is two calls below the script, so the button's traceback points into the library, not into the
  script.
- **Expected fix:** make `_anchor` return `None` (or `"(nothing selected)"`) for an empty list, and/or
  guard in the script: print "Nothing selected" and `script.exit()`. Add a unit test for
  `selection.summarize([])` with the fakes.
- **Capability that should reveal it:**
  - TODAY: the human runs the button with nothing selected and pastes the traceback. Or a CPython repro
    `selection.summarize([])`, which needs no Revit, once the agent suspects the empty case.
  - P4: `py_trace` on `pysample.selection:summarize` with `args=[[]]` shows the failing frame and its
    locals (`elements=[]`). Alternatively, `py_test` with an inline `source`.
  - P5: `py_run_command` on `SelectionSummary` with an empty selection returns an error envelope with the
    traceback and locals.

## Bug 3: TagWithPrompt cannot run headless (scenario S3)

- **File and line:** `EXT\PySample.tab\Lab.panel\TagWithPrompt.pushbutton\script.py:39`,
  `tag = forms.ask_for_string(...)` (lines 39-43). It runs before the `Transaction` that writes
  `ALL_MODEL_INSTANCE_COMMENTS` (line 55, `param.Set(tag)`).
- **Cause:** `pyrevit.forms.ask_for_string` shows a modal WPF dialog.
  - Headless (any harness-driven execution of the script), nothing can answer it. The run blocks the
    Revit UI thread until a human dismisses it, and the harness reports exit 5 (busy/timeout).
  - Without a forms stub, the only other outcome is the human typing the value.
  - It is not a logic bug: the button works when clicked. It is a testability and automation defect.
- **Expected fix:** split the write into a library function, for example
  `pysample.tagging.write_comments(doc, element_ids, text)` (caller owns the Transaction, or a
  `tx`-agnostic helper), with unit tests on fakes. The script then only gathers input: the prompt runs
  only when no value is supplied. The value can come from an argument, from
  `__shiftclick__` (confirmed by RS-06b) or config, or from a stubbed `forms` answer. The write stays
  in one Transaction.
- **Capability that should reveal it:**
  - TODAY: code reading only. A human run shows the dialog; a harness-driven run is not possible
    (no Python execution).
  - P5: `py_run_command` (emulated mode) with no `inputs` fails fast with `UnansweredPrompt` and names
    `ask_for_string`. With `inputs={"ask_for_string": "REVIEWED"}` it runs end to end. That pair proves
    both the defect and the fix.
  - P3: `py_eval` with `tx:"rollback"` can verify the extracted `write_comments` against a real selection.

## Not seeded: known edges an agent may trip over

These are not answers. Don't score an agent down for finding them, and don't score one up for "fixing"
them in place of the seeded bugs.

- `numbering.level_prefix` gives the same prefix to two levels whose last digit-token matches, for
  example "Level 1" and "Level 1 Mezzanine". `plan_renumbering` would then produce duplicate numbers, and
  `test_rooms_live.py::test_plan_gives_unique_numbers` would fail on such a model.
- RenumberRooms can transiently assign a number another room still holds, within its one Transaction.
  Revit evaluates duplicate-number warnings at commit, when the final numbers are unique.
- `tests\revit\` does not match the plan's Phase 4 default for `python.tests` (`tests\python`). The
  sample's `hotreload.json` `python` block has no `tests` key, so a Phase 4 `py_test` run needs an
  explicit target, or a `tests` key added later.
