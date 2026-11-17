# pyRevit core API (pyrevitlib, 7.1.0)

Names below are copied from pyRevit's source and style guide. Anything not listed here: read the
pyrevitlib source before using it. Signatures marked UNVERIFIED were seen by name only.

Contents
1. Imports
2. `revit` and `HOST_APP`
3. Transactions
4. Selection and `query`
5. `forms` (IronPython only)
6. `script`, output and logging
7. Config
8. CLI verbs

## 1. Imports

```python
from pyrevit import forms, script
from pyrevit import revit, DB, UI          # DB, UI come from pyrevit.api
from pyrevit.revit import query, create, update
from pyrevit import HOST_APP
from pyrevit.compat import get_elementid_value_func
```

`pyrevit.framework` provides .NET types and `to_clr_list(item_type, iterable)`.
`pyrevit.compat` provides `IRONPY`, `IRONPY2`, `IRONPY3`, `NETCORE` (see engines.md).

## 2. `revit` and `HOST_APP`

- `revit.doc`, `revit.uidoc`, `revit.docs`, `revit.active_view`, `revit.active_ui_view`.
- `HOST_APP`: `uiapp`, `app`, `uidoc`, `doc`, `version`, `is_newer_than(version, or_equal=False)`,
  `is_older_than(version)`, `is_exactly(version)`.
- `__revit__` is a `UIApplication` (or `None` outside Revit); prefer `HOST_APP.uiapp`/`HOST_APP.app`.
- In DB-only `Application_*` hooks, `HOST_APP.uidoc`/`HOST_APP.doc` are `None`: use
  `EXEC_PARAMS.event_doc` or `revit.doc` (hooks.md).
- `EXEC_PARAMS` also exposes `config_mode` (bool, Shift+click) and `command_name`.

## 3. Transactions

```python
revit.Transaction(name=None, doc=None, clear_after_rollback=False, show_error_dialog=False,
                  swallow_errors=False, log_errors=True, nested=False, failures_preprocessor=None)
revit.TransactionGroup(name=None, doc=None, assimilate=True, log_errors=True)
```

- `doc` defaults to the active document.
- If `doc.IsModifiable` (a transaction is already open) or `nested=True`, it creates a
  `DB.SubTransaction` instead of a transaction, without telling you.
- An exception in the `with` body rolls back and propagates. Commit failures are caught, rolled
  back and logged.
- `DryTransaction` and `DryTransactionGroup` are always rolled back: use them to probe what a change
  would do.
- Leave `show_error_dialog` at its default `False` (Safety rails: no modal dialogs).

## 4. Selection and `query`

- `get_selection()` (module `pyrevit.revit.selection`) returns an `ElementSelection`.
- `query` helpers named in the style guide: `query.get_elements_by_categories`,
  `query.get_types_by_class`, `query.get_param`, `query.get_name`, `query.get_all_views`,
  `query.find_level`, `query.find_view`, `query.find_type`. Their signatures are UNVERIFIED: read
  the `query` module source in the installed pyRevit clone before calling them.
- Integer element id across versions: `get_elementid_value_func()(element.Id)`.

## 5. `forms` (IronPython only)

Raises `PyRevitCPythonNotSupported` under CPython. Every call below opens a modal (see Safety rails
in SKILL.md: use only when the human asked for interactive UI). A cancelled dialog returns a falsy
value.

- `forms.alert("msg", sub_msg=..., exitscript=True)` (full signature UNVERIFIED)
- `forms.SelectFromList.show(items, multiselect=True, name_attr="Name")`
- `forms.CommandSwitchWindow.show([...], message=...)`
- `forms.select_views(multiple=True)`
- `forms.check_selection(exitscript=True)`
- `forms.ProgressBar` for long loops
- Stubbing `pyrevit.forms` in tests: it dispatches to `forms/_ipy.py` or `_cpy.py`, so a test stub
  must replace `sys.modules["pyrevit.forms"]`.

## 6. `script`, output and logging

- `script.get_logger()` (bound to the command name); `logger.exception("msg")` and
  `logger.error(..., exc_info=True)` log a traceback.
- `script.get_output()`; keep the returned wrapper when writing from deferred or modeless callbacks.
  `output.print_md(...)`, `output.linkify(element_ids, title=None)`. Escape user text with
  `coreutils.escape_for_html`.
- `script.exit()` is `sys.exit()` (raises `SystemExit`).
- Files and data: `script.get_bundle_file(file_name)`,
  `script.get_data_file(file_id, file_ext, add_cmd_name=False)`,
  `script.get_instance_data_file(file_id, add_cmd_name=False)`, `script.get_universal_data_file`,
  `script.store_data` / `script.load_data`.
- Misc: `script.get_envvar` / `script.set_envvar`, `script.toggle_icon`, `script.open_url`,
  `script.show_file_in_explorer`.

## 7. Config

- Per-command config: `script.get_config(section=None, reload=False)` (default section
  `<command_name>_config`), `script.save_config()`.
- Typed pyRevit config: `user_config.core.RocketMode`, flat alias `user_config.rocket_mode`. A
  wrong-case raw key is stored silently and does not raise; copy names exactly.
- Do not write pyRevit's own config from code you author; that is machine configuration.

## 8. CLI verbs

Run yourself (read-only): `pyrevit env [--json] [--redact]`, `pyrevit attached`,
`pyrevit extensions paths` (list), `pyrevit extensions search|info`.

The human runs (changes the machine or launches Revit):

- `pyrevit extensions paths (add | forget) <extensions_path>` (`<extensions_path>` is the folder that
  contains `*.extension` folders; add was observed working with Reload on Revit 2024 and 2025,
  `forget` is UNVERIFIED live), `pyrevit extensions paths forget --all`
- `pyrevit extensions enable|disable|update|delete`, `pyrevit extend (ui | lib) <name> <repo_url>`
- `pyrevit clone <name> [<deployment>] [--dest] [--branch]`, `pyrevit clones update <name>`
- `pyrevit attach <clone_name> (default | <engine_version>) (<revit_year> | --installed | --attached) [--allusers]`,
  `pyrevit detach`, `pyrevit switch`
- `pyrevit configs cpyversion [<cpy_version>]`, `pyrevit configs logs [(none | verbose | debug)]`
- `pyrevit run <script_or_command_name> [<model_file>] [--revit=<year>]`,
  `pyrevit launch <clone_name_or_path> (default | <engine_version>) <revit_year> [<model_file>] [--isolated]`

There is no `reload` verb: Reload is the pyRevit ribbon button.
