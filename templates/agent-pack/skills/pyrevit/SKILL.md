---
name: pyrevit
description: Writes and debugs pyRevit extensions for Revit - extension/bundle layout, bundle.yaml, script.py conventions, the pyrevit API (revit, forms, script, revit.Transaction), hooks, the Reload dev loop, logging and stubs - and picks the Python engine (IronPython 2.7, IronPython 3.4, CPython 3) with its interop rules. Use for any Python that runs inside Revit, any *.extension / *.pushbutton folder, a `#! python3` script, a `from pyrevit import` line, or a pyRevit CLI command. Takes precedence over python-dev for Revit-hosted code.
---

# pyRevit

Facts here were checked against pyRevit 7.1.0 (source read from the `develop` branch, so details
may drift from the tag). Revit API facts belong to the `revit-api` skill; the live
harness loop belongs to `rvtharness`; generic CPython outside Revit belongs to `python-dev`.

Reference files (read when the cue applies):

- [engines.md](engines.md) - read BEFORE writing any script: engine selection, the feature x engine
  table, interop differences (`out`/`ref`, generics, .NET interfaces, events) and per-engine pitfalls.
- [api.md](api.md) - read when you call `revit`, `forms`, `script`, `HOST_APP`, `output` or config
  helpers and need the exact member names.
- [hooks.md](hooks.md) - read when you write a `hooks\` script or when someone mentions the pyRevit
  routes server or agent runtime.

## Safety rails (apply to every task)

- The human owns Revit. Never launch, kill or restart Revit, and never attach a debugger, dump or
  profiler to `Revit.exe`. WHY: a dump attached to a live Revit has hung it and Windows closed it.
- Never call `Save`, `SaveAs` or Synchronize with Central from code you write or run. WHY: saves are
  not undoable; the harness's Save/Sync guard cancels them, and the human decides when to save.
- Dialogs follow the `rvtharness` skill's dialog rule: no modal (`forms.alert`,
  `forms.SelectFromList`, Revit task dialogs) on any path an agent runs, which includes hooks and
  `startup.py`. Report through the output window instead (`print`, `script.get_output()`, `logger`).
  WHY: a modal blocks Revit's UI thread, so every harness request times out (exit 5) until the human
  closes it. A button only the human clicks may show one if the human asked for it; say this cost
  first.
- Harness exit 8 (gate closed): ask the human to open the gate on the RvtDevHarness ribbon (see the `rvtharness` skill); never retry and never rewrite
  the code as a "query" to get around it. Exit 10 (unauthorized): tell the human; never look for or
  pass the session token yourself. Full exit table: `rvtharness` skill.
- Commit only when asked, never on `main`; follow the `git-workflow` skill.
- Machine configuration is the human's: do not run `pyrevit extensions paths add|forget`,
  `pyrevit attach|detach|switch`, `pyrevit configs ...` (any setter), `pyrevit clone`,
  `pyrevit extend`, `pyrevit run` or `pyrevit launch`. Give the human the exact command instead.
  WHY: these rewrite the `.addin` manifest or pyRevit config for every Revit on the machine, and
  `run`/`launch` take a Revit year and model file (treat them as launching Revit).
- Never enable the pyRevit routes server or the agent runtime, and never change the routes `host`.
  WHY: routes has no authentication that anyone found and the runtime sends model data off-machine;
  see [hooks.md](hooks.md). Only the human decides that.

Read-only CLI calls are fine to run yourself: `pyrevit env --json` (add `--redact` before pasting it
anywhere), `pyrevit attached`, `pyrevit extensions paths` (list).

## Workflow

1. **Pick the engine first** (details: [engines.md](engines.md)).
   - Default: IronPython 2.7.12 (plain `.py`). Write portable code unless told otherwise.
   - CPython 3.12: first line of the script is exactly `#! python3`. No `pyrevit.forms`, no WPF.
   - IronPython 3.4.2: NOT selectable per bundle; it runs only when the human attached that engine
     (`pyrevit attach <clone> 342 ...`). Check with `pyrevit attached` / `pyrevit env --json`.
   - Done when you can name the engine each script runs on and have checked every feature you use
     in the engines.md table.
2. **Lay out the bundle** (below) and write the script (conventions below).
3. **Look up every Revit API member** in the `revit-api` skill before writing it; never from memory.
   Note the source in a header comment so a reviewer can re-check it.
4. **Load it:** a new extension folder needs the human to run
   `pyrevit extensions paths add <folder that contains *.extension>` and click **Reload**. After any
   later edit, ask the human to click **Reload** before testing. WHY: script engines are cached per
   session and a Reload clears that cache; under CPython, `sys.modules` survives even a Reload.
   There is no `reload` verb in the pyRevit CLI.
5. **Run:** ask the human to open a document, click the button and paste the pyRevit output window
   text. pyRevit refused the pack authors' fixture buttons on the Revit home screen (no document
   open); whether that holds for every button is UNVERIFIED, so set `context` (below) and ask for an
   open document.
6. **Check output and logs** (Debugging, below).
7. **Verify against the live model** with the `rvtharness` skill's read-only `revit_query` (MCP) /
   `rvtharness query` (CLI): read back the elements, parameters or counts the script should have
   changed. A clean output window is not evidence; the model state is. Then apply `verify-before-done`.

## Extension and bundle layout

```
<repo>\MyExtension.extension\
  extension.json              optional manifest; its `templates` block is substituted into every bundle.yaml
  startup.py                  optional; runs at load
  lib\                        shared modules (also allowed at tab, panel and bundle level)
  hooks\                      event scripts, see hooks.md
  MyTab.tab\
    MyPanel.panel\
      MyButton.pushbutton\
        bundle.yaml
        script.py
        icon.png              icon.dark.png for the dark theme
        lib\                  on sys.path for this bundle; modules next to script.py also import
```

- Bundle postfixes: `.pushbutton .smartbutton .pulldown .splitbutton .splitpushbutton .panelbutton
  .stack .linkbutton .invokebutton .nobutton .content .urlbutton .combobox`. Library extension: `.lib`.
- Other bundle files: `*config.py` (runs instead of `script.py` on Shift+click; falls back to
  `script.py` when absent), `on.png`/`off.png` (toggle), `tooltip.*`, `*help.*`, `bin\`, `hooks\`.
- Runner commands: `commands\*_command.py` inside the extension. They receive `__models__`,
  `__batchexec__`, `__logfile__`, `__inputs__` (JSON text).
- Whether a bundle with NO `bundle.yaml` loads is UNVERIFIED; always write one.

### bundle.yaml

```yaml
title: Renumber Rooms
tooltip: Renumbers rooms on the active level.
context: [doc-project, selection]
min_revit_version: 2024
```

Keys: `title`, `tooltip` (string or locale map), `author`/`authors`, `help_url`, `context`,
`min_revit_version`/`max_revit_version`, `is_beta`, `highlight` (`new`|`updated`), `collapsed`,
`engine` (`clean`, `full_frame`, `persistent`, `mainthread`), `layout` (`---` separator, `>>>`
slideout), panel-only `background`/`background_dark`; type-specific `modules`, `assembly`,
`command_class`, `availability_class`, `hyperlink`.

- Write `min_revit_version`/`max_revit_version` as 4-digit years. WHY: any other form makes the
  loader hide the component, with no error.
- Set `context` (flags include `doc-project, doc-family, doc-workshared, selection,
  active-plan-view, active-3d-view`) instead of checking inside the script. WHY: pyRevit then
  disables the button where it cannot work (for example on the home screen) instead of failing
  after the click.
- Prefer `bundle.yaml` over script metadata globals for title, tooltip and icon (pyRevit style guide).

## Script conventions

```python
# -*- coding: utf-8 -*-
"""Renumbers rooms on the active level.
Revit API members checked in revit-api: <file:line for each member>."""
from __future__ import print_function
from pyrevit import revit, DB, script
from roomtools import collect_rooms, renumber   # lib\roomtools.py: pure logic + API calls checked in revit-api

logger = script.get_logger()
output = script.get_output()

doc = revit.doc

rooms = collect_rooms(doc)
with revit.Transaction("Renumber rooms"):
    changed = renumber(rooms)
print("Renumbered %d rooms" % changed)
```

- Module-level `logger`, `output` and selection; add a `main()` only when the flow exceeds ~30 lines.
- Import Revit namespaces with `from pyrevit import DB, UI`, not `clr.AddReference("RevitAPI")`.
  Take .NET types from `pyrevit.framework`. WHY: it loads the right assemblies for .NET Framework vs
  .NET 8/10 and for the engine.
- Get the document with `revit.doc` (and `revit.uidoc`), not `__revit__.ActiveUIDocument.Document`.
  `__revit__` is a `UIApplication` (or `None` outside Revit); prefer `HOST_APP.uiapp` / `HOST_APP.app`.
- Element id as an integer across Revit versions: `get_elementid_value_func()(element.Id)` from
  `pyrevit.compat`, not `.Id.IntegerValue`.
- Portable code (runs on all three engines): `%` formatting, no f-strings,
  `from __future__ import print_function`, no `print x`, `iteritems()`, `xrange`, `basestring`,
  `unicode`; decode bytes before `json.loads`. `six` ships with pyRevit and imports on every engine.
- No `except: pass`. Log with `logger.exception("msg")` (error plus traceback) and re-raise or exit.
- Escape user-supplied text before `output.print_md` with `coreutils.escape_for_html`.
- Shift+click alternate mode in the same script: branch on `EXEC_PARAMS.config_mode` (bool); add
  ` ●` to the title yourself in that case.
- Script metadata globals pyRevit recognises: `__title__`, `__doc__`, `__author__`, `__authors__`,
  `__helpurl__`, `__context__`, `__min_revit_ver__`, `__max_revit_ver__`, `__shiftclick__`,
  `__beta__`, `__highlight__`, `__cleanengine__`, `__fullframeengine__`, `__persistentengine__`.
  The exact semantics of `__persistentengine__` are UNVERIFIED in pyRevit's docs (it has been used to
  keep a delegate alive after the click). The signature of `__selfinit__` (smart buttons) is UNVERIFIED.

## Transactions

Use `with revit.Transaction("Name"):`; never call Start/Commit by hand.

- Exception inside the block: the transaction is rolled back and the exception propagates (it is
  not swallowed). Commit failures are caught, rolled back and logged.
- If the document already has an open transaction (`doc.IsModifiable`), or you pass `nested=True`,
  `revit.Transaction` silently creates a `DB.SubTransaction` instead. WHY it matters: a sub-transaction
  commits nothing on its own; the outer owner decides. Code that "committed" inside someone else's
  transaction can still be rolled back by them (for example by a harness sandbox).
- Full signature, `TransactionGroup`, `DryTransaction`/`DryTransactionGroup` (always rolled back):
  [api.md](api.md).
- Keep transactions short. Long loops block Revit's UI thread (general Revit rule).

## Events, modeless UI and delegates

- Never create an `ExternalEvent` with a Python handler at import time. Use pyRevit's
  `FuncAsEventHandler` / its scheduling helper; details in [engines.md](engines.md).
- Modeless UI must go through an `ExternalEvent` to touch the Revit API (general Revit rule).
- Unsubscribe event handlers before a Reload. WHY: a handler left subscribed fires once more per
  Reload and keeps the old engine alive.
- pyRevit deletes a button script's module globals after the click returns. A delegate that outlives
  the click must snapshot them, e.g. `def handler(sender, args, _saved=dict(globals())):`, or every
  call fails with `name 'json' is not defined`. Observed live on Revit 2024 and 2025.
- Retain the wrapper from `script.get_output()` when writing from deferred or modeless callbacks.

## Debugging and logging

- Output window: `script.get_output()`; `print` is fine for one-liners. Element links:
  `output.linkify(element_ids)` (one id or a list).
- Log level (the human sets it): `pyrevit configs logs [(none | verbose | debug)]`; file logging is
  the `filelogging` config. Runner commands write to the run's log file (`__logfile__`).
- The pyRevit shell (interactive) is IronPython only.
- Error strings and what they mean:

| Error text | Cause |
|---|---|
| `PyRevitCPythonNotSupported` | a `pyrevit.forms` call in a `#! python3` script |
| ``TypeError: No method matches given arguments for List`1..ctor`` | `List[T](pylist)` under CPython; use `to_clr_list` |
| `Duplicate type name within an assembly` | CPython re-defining a .NET-interface class after Reload; human restarts Revit |
| `name 'json' is not defined` (from a callback) | module globals deleted after the click; snapshot them |

- Debugger attach is for C# only, and never on a live, human-owned session (Safety rails).

## Stubs and static checks

- Generated per-year `.pyi` stubs (for example from `revit-stubgen`, if the team uses it) give
  parameter names and types: point `python.analysis.stubPath` at ONE Revit year per workspace
  folder (the setting is single-valued); Revit 2025+ needs a .NET 8 runtime for `System.*` stubs.
- Such stubs cover `import Autodesk.Revit.DB as DB`, not pyRevit's `from pyrevit import DB`
  re-export. They model `out`/`ref` as an appended return tuple and do not model IronPython
  conveniences (list to `IList<T>`, kwargs on .NET calls) or generic-method type arguments.
- With a pyRevit source clone you can run its static checks (plain CPython 3.10+, no deps):
  `py dev\scripts\check_revit_api_compat.py <path>` (flags .NET-Framework-only APIs on 2025+ and
  IronPython-only modules such as `wpf` in `#! python3` scripts) and `dev\scripts\check_py3_compat.py`.
- Unit-test pure logic outside Revit: keep it in `lib\<package>` with no `pyrevit`/Revit imports and
  test it with CPython (see `python-dev`). Code under test must still use portable syntax.

## Working with the RvtDevHarness

- The harness does not run your Python inside Revit: no shipped CLI verb or MCP tool does, and
  registering a pyRevit host with the harness does not change that. The human clicks the button and
  pastes the output window. Exit 11 (`py-host-unavailable`) and why a consumer does not see it today:
  the `rvtharness` skill ("Exit 11 in full").
- After the human runs a button, verify the model with `revit_query` (read-only; it runs a C# query
  snippet, see `rvtharness`). Use C# `revit_eval` only for setup/teardown the human agreed to; it is
  gated.
- A pyRevit `forms.alert` (or any modal) left open makes the ribbon inert and harness calls time out
  (exit 5): ask the human to close it. Recorded as an expectation, live result UNVERIFIED.
- If the human has the pyRevit agent runtime or routes server enabled, do not route work through
  them; use the harness tools.

## Pitfalls checklist (run before saying done)

- [ ] Engine named for every script; every feature checked against the engines.md table.
- [ ] No f-strings or py3-only syntax in files without `#! python3` (unless the human confirmed
      IronPython 3.4 is attached and the code is never run elsewhere).
- [ ] No `pyrevit.forms`/`wpf`/`rpw` in `#! python3` scripts.
- [ ] `out`/`ref` calls and `List[T]` construction branch on the engine.
- [ ] All writes inside `with revit.Transaction(...)`; no Save/SaveAs/Sync; no modal dialogs.
- [ ] Every Revit API member checked in `revit-api`.
- [ ] `min/max_revit_version` are 4-digit years; `context` set.
- [ ] Event handlers unsubscribed; callbacks snapshot globals.
- [ ] Human clicked Reload, ran the button, pasted output; model state checked with `revit_query`.
