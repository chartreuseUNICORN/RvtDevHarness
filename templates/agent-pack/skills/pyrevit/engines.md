# pyRevit Python engines

Checked against pyRevit 7.1.0 (source read from `develop`). The 7.1.0 release was qualified on Revit
2023 to 2027 with IronPython 2.7.12, IronPython 3.4.2, CPython 3.12 and C#.

Contents
1. How each engine is selected
2. Feature x engine table
3. IronPython 2.7.12
4. IronPython 3.4.2
5. CPython 3.12 (pythonnet)
6. Interop recipes that differ by engine
7. Revit 2025+ (.NET 8 / .NET 10)
8. Detecting the engine in code
9. Open questions (UNVERIFIED)

## 1. How each engine is selected

| Engine | Selected by | Scope |
|---|---|---|
| IronPython 2.7.12 | default for a plain `.py` | per script |
| IronPython 3.4.2 | the human attaching the clone with that engine: `pyrevit attach <clone_name> 342 (<revit_year> \| --installed \| --attached)` | the whole clone; replaces 2.7.12 for every IronPython script |
| CPython 3.12 | first line of the script is `#! python3` | per script |

- A bundle cannot select an engine VERSION: engine identity is only `ironpython` or `cpython`.
  Only one IronPython engine is attached at a time; switching (Settings UI or `pyrevit attach`)
  rewrites the `.addin` manifest. That is the human's call, never the agent's.
- CPython selection is separate and does not touch the manifest. The human sets its version with
  `pyrevit configs cpyversion [<cpy_version>]`; `pyrevit env --json` shows the active CPython engine.
- Use the documented `#! python3` marker. A harvest note also mentions a `cpython` marker on the
  first line; that form is UNVERIFIED, so do not rely on it.
- `bundle.yaml` `engine:` options (`clean`, `full_frame`, `persistent`, `mainthread`) tune the engine
  object, not the language version. `engine: clean` on CPython gives a fresh engine object, not a
  fresh interpreter. The startup-script engine settings are fixed and ignore `bundle.yaml`.

## 2. Feature x engine table

| Feature | IronPython 2.7.12 | IronPython 3.4.2 | CPython 3.12 (pythonnet) |
|---|---|---|---|
| f-strings / py3 syntax | no (Python 2.7 syntax) | yes, except walrus, `async`/`await`, `match`, `1_000`, positional-only `/` | full |
| Variable annotations, keyword-only args, `*`/`**` in literals | no | yes | yes |
| `pyrevit.forms` dialogs (`alert`, `SelectFromList`, ...) | yes | yes | NO: raises `PyRevitCPythonNotSupported` |
| `wpf` module / WPF windows | yes | yes (`IronPython.Wpf`) | no |
| `rpw` | yes | yes | no ("RPW requires an IronPython Revit host") |
| Python class implementing a .NET interface (e.g. `IExternalEventHandler`) | yes | yes | yes once; cannot be redefined after a Reload |
| `List[T](python_list)` | yes | yes | NO: use `pyrevit.framework.to_clr_list` |
| `out`/`ref` arguments | `clr.Reference[T]()` then `.Value` | `clr.Reference`; some out-params get null (see 4) | returned as a tuple |
| `clr.AddReference` | yes | yes | yes (pythonnet); `AddReferenceToFileAndPath` is IronPython-only |
| Third-party packages | pure-Python libs bundled in pyRevit `site-packages\` (others UNVERIFIED) | same (UNVERIFIED) | UNVERIFIED: no documented pip story; `PYTHONPATH` is honoured |
| `pyrevit.compat` `requests` | `pyrevit.netrequests` | `pyrevit.netrequests` | real `requests` |
| Revit 2025+ (.NET 8) | yes (net8 loader per IronPython version) | yes | yes |
| Reload | engine evicted; module `reload()` works | engine evicted | interpreter persists; `sys.modules` survives |
| Interactive pyRevit shell | yes | yes | no |

## 3. IronPython 2.7.12

- The default. Python 2.7 syntax: no f-strings, no annotations, no `print x` in portable code (use
  `from __future__ import print_function`).
- `exec(code, ns)` is a statement here (the tuple form is parsed): `x = exec(...)` or passing `exec`
  as a value fails. It is a real builtin on IronPython 3.4 and CPython. Source: the ironpython2
  parser (`Src/IronPython/Compiler/Parser.cs`, `ParseExecStmt`) and `Src/IronPython/Modules/Builtin.cs`
  (no `exec` function); ironpython3 `src/core/IronPython/Modules/Builtin.cs` (`exec` builtin). Read
  at source level, not run.
- `json` cannot serialise a .NET long (`3L`); convert with `int()` first. Observed live.
- Builtin `reload` exists; the backport `importlib` has only `import_module`. Source: ironpython2
  `Src/IronPython/Modules/Builtin.cs` (`reload`) and `Src/StdLib/Lib/importlib/__init__.py`
  (`import_module` only). Read at source level, not run.
- `String.Equals` overload resolution and `str(DirectorySeparatorChar)` behaviour: UNVERIFIED; check
  live before trusting a result that depends on them.

## 4. IronPython 3.4.2

- Only reachable when the human attached engine `342` (section 1). Ask before writing 3.4-only code:
  the same `.py` runs on 2.7.12 on any machine that did not attach it.
- Syntax measured in Revit: f-strings, variable annotations, keyword-only args and `*`/`**`
  unpacking in literals work; walrus, `async`/`await`, `1_000` literals, positional-only `/` and
  `match` are SyntaxError.
- Out-parameter quirk: for some calls IronPython 3.4 passes null for an out parameter and Revit
  rejects null; pyRevit calls `NewFootPrintRoof` through reflection with a pre-filled argument array
  for this reason. If an out-param call fails only on 3.4, suspect this.
- No builtin `reload` (absent from ironpython3 `src/core/IronPython/Modules/Builtin.cs`); use
  `importlib.reload` / `importlib.invalidate_caches` (present in the CPython 3.4 stdlib baseline;
  UNVERIFIED against IronPython 3.4's own stdlib copy).
- `json.loads(bytes)` raising TypeError: UNVERIFIED for IronPython's own stdlib. Decode bytes first;
  that is safe on every engine.

## 5. CPython 3.12 (pythonnet)

- Opt in per script with `#! python3`. Full modern syntax, but the Revit API is reached through
  pythonnet and pyrevitlib features built for IronPython may be limited.
- `pyrevit.forms` is stubbed: every dialog (`WPFWindow, TemplateUserInputWindow, SelectFromList,
  CommandSwitchWindow, ProgressBar, ask_for_string, ask_for_unique_string, ask_for_one_item,
  ask_for_date, ask_for_number_slider, pick_file, pick_folder, show_balloon,
  activate_open_window`, and names like `alert`) raises `PyRevitCPythonNotSupported`. Use IronPython
  for scripts that need UI; report results in the output window.
- One process-wide interpreter, started on the first `#! python3` command and left running until
  Revit exits. Modules imported before a Reload stay in `sys.modules`. WHY it matters: an edited
  `lib\` module may not be re-imported after Reload; remove it from `sys.modules` deliberately or
  ask the human to restart Revit.
- A class that implements a .NET interface cannot be redefined after a Reload
  (`Duplicate type name within an assembly`). Edits to such classes need a Revit restart (the human's).
- Event handlers: attach with `pyrevit.revit.events.add_handler(event_name, handler_func)` (the
  handler is called with `(sender, args)`). WHY: CPython's `-=` only finds handlers added through
  the same wrapper, so a handler added with `+=` may never be removed.
- pythonnet does not convert a Python function into a delegate argument: wrap it in `System.Action`
  (or the matching delegate type).
- Before 7.1.0, a CPython command could leave the process locale changed and break Synchronize with
  Central for non-ASCII model names (fixed in 7.1.0). If the human reports that on an older pyRevit,
  this is the likely cause.
- How CPython finds packages: the engine rebuilds `sys.path` from the interpreter baseline plus the
  `PYTHONPATH` environment variable plus bundle search paths. Installing packages with pip for this
  engine is UNVERIFIED (no doc states it). Changing `PYTHONPATH` is machine configuration: the human's.
- Delegate marshalling from the CPython engine into a C# host was never run live in the pack
  authors' fixtures: UNVERIFIED.

## 6. Interop recipes that differ by engine

`out`/`ref` (pattern used by pyRevit itself):

```python
import clr
from pyrevit import DB
from pyrevit.compat import IRONPY
if IRONPY:
    ret_ref = clr.Reference[DB.Family]()
    loaded = doc.LoadFamily(path, handler, ret_ref)
    fam = ret_ref.Value
else:
    loaded, fam = doc.LoadFamily(path, handler, None)
```

A callback with a ref parameter returns a tuple under pythonnet, e.g. `return (True, overwrite)`.

Generic lists: `pyrevit.framework.to_clr_list(item_type, iterable)`, or create the list and `Add`.
`List[T](python_list)` works only on IronPython.

External events: never create an `ExternalEvent` with a Python handler at import time. pyRevit ships
`FuncAsEventHandler` (a Python class implementing `UI.IExternalEventHandler`) and a helper that queues
work in the API context through `ApiContextQueue.Schedule(Action(callback))`. Under CPython that class
cannot be redefined after a Reload (section 5).

Assembly references: `from pyrevit import DB, UI` for Revit; `pyrevit.framework` for .NET types.
When the target assembly may live in another load context (.NET 8), passing a live `Assembly` object
to `clr.AddReference` skips name resolution, while a by-name load may not find it and pythonnet's
`LoadFrom` can load a second copy. UNVERIFIED (partly inferred from resolution semantics).

Exceptions: .NET exceptions reach Python as `BaseException` subclasses, so `except BaseException:`
should match them. UNVERIFIED (inferred from conversion code). Prefer catching the specific type.

Frames/tracing: `sys._getframe` works by default on both IronPython versions; `sys.settrace` enables
tracing on demand. pyRevit turns on full frames/tracing only on its `full_frame` path, and a cached
engine keeps the flags it was created with. Sources (read at source level, not run): IronPython's
option defaults `Frames` true and `Tracing` false in `PythonOptions.cs` of
https://github.com/IronLanguages/ironpython2 (`Src/IronPython/Runtime/PythonOptions.cs`) and
https://github.com/IronLanguages/ironpython3 (`src/core/IronPython/Runtime/PythonOptions.cs`);
pyRevit's `if (ExecEngineConfigs.full_frame)` block in
`dev/pyRevitLabs.PyRevit.Runtime/IronPythonEngine.cs` (pyRevit `develop`).

## 7. Revit 2025+ (.NET 8 / .NET 10)

- pyRevit loaders: `net48` for Revit 2021-2024, `net8.0-windows` for 2025 and newer, each in both
  IronPython flavours.
- pyRevit's architecture doc reports that Revit 2025/2026 move from .NET 8 to .NET 10 with their
  2025.5/2026.5 updates and that Revit 2027 runs on .NET 10. Autodesk confirms both
  (https://blog.autodesk.io/autodesk-desktop-products-2025-2026-net-10-updates/). C# add-ins for
  2025/2026 still build as net8; see the `revit-csharp-addin` skill, `references\versions.md`.
- Branch version-specific code on `NETCORE` (from `pyrevit.compat`) or `HOST_APP.is_newer_than(2024)`.
- .NET-Framework-only APIs fail on 2025+; the pyRevit compat lint reports them as `DOTNET`.

## 8. Detecting the engine in code

From `pyrevit.compat`: `IRONPY` (`".net" in sys.version.lower()`), `IRONPY2`, `IRONPY3`,
`NETCORE` (`System.Environment.Version.Major >= 8`, Revit 2025 onwards). Branch on these flags, never
on a Revit version, for engine differences.

## 9. Open questions (UNVERIFIED)

- pip / third-party compiled packages on any engine; IronPython cannot import compiled C-extension
  packages is a general IronPython property not stated in pyRevit's docs.
- `importlib.reload` and `json.loads(bytes)` behaviour on IronPython 3.4's own stdlib.
- `clr.AddReference` with a live `Assembly` across load contexts on .NET 8.
- .NET exceptions matching `except BaseException:`.
- CPython delegate marshalling into a C# host; the `cpython` first-line marker.
- IronPython 2.7 `String.Equals` overload resolution and `str(DirectorySeparatorChar)`.
