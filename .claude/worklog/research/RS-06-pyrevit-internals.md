# RS-06 — pyRevit internals (bridge-extension prerequisites)

Date: 2026-11-06. Source: `pyrevitlabs/pyRevit`, branch `develop`, pulled raw via curl (22 fetches).
Consumers: WP-2.x (bridge extension), WP-5.x (headless). Line numbers are approximate ("approx") unless a
quoted snippet is shown.

## Q1. How an extension's `startup.py` is discovered and run

- `ParsedExtension.StartupScript` (lazy, cached by `_startupScriptInitialized`) finds the script by checking
  the extension directory for `startup.py`, then `startup.cs`, `startup.vb`, `startup.rb` (`FindStartupScript()`).
  — https://raw.githubusercontent.com/pyrevitlabs/pyRevit/develop/dev/pyRevitLoader/pyRevitExtensionParser/ParsedExtension.cs#L239 and #L487 (approx)
- The property is evaluated once per session load (initial load or pyRevit Reload), not per command.
- **Persistent engine:** startup scripts run once per session load from the C# loader
  (`PyRevitLoaderApplication.LoadSession`), so module-level state persists for the session when cached
  engines are on. The exact Python entry point that executes the script was NOT located (see Unverified).

## Q2. pyRevit CLI: add an extension search path

- Syntax: `pyrevit extensions paths add <extensions_path>`.
  ```csharp
  else if (all("paths")) {
      if (IsHelpMode) PyRevitCLIAppHelps.PrintHelp(PyRevitCLICommandType.ExtensionsPaths);
      else if (all("add"))
          PyRevitCLIExtensionCmds.AddExtensionPath(searchPath: TryGetValue("<extensions_path>"));
  ```
  — https://raw.githubusercontent.com/pyrevitlabs/pyRevit/develop/dev/pyRevitLabs/pyRevitCLI/PyRevitCLI.cs#L465 (approx)
- `AddExtensionPath()` calls `PyRevitExtensions.RegisterExtensionSearchPath(searchPath)` (writes config).
  — https://raw.githubusercontent.com/pyrevitlabs/pyRevit/develop/dev/pyRevitLabs/pyRevitCLI/PyRevitCLIExtensionCmds.cs#L184 (approx)
- Registered paths are read back through `PyRevitExtensions.GetRegisteredExtensionSearchPaths()`.
  — same file #L49 (approx)
- Removal counterpart exists under the same `paths` subcommand (`paths forget`/`remove`) — **UNVERIFIED**, re-check
  the `all("...")` branches in `PyRevitCLI.cs` near L465 before writing `uninstall-pyrevit`.

## Q3. Engines

- Shipped loaders: `dev/pyRevitLoader/pyRevitLoader.2712PR` (IronPython 2.7.12) and `pyRevitLoader.342`
  (IronPython 3.4.2). — https://api.github.com/repos/pyrevitlabs/pyRevit/contents/dev/pyRevitLoader?ref=develop
- Engine choice is per attachment: `PyRevitCLICloneCmds.AttachClone()` resolves `clone.GetConfiguredEngine(engineId)`
  and attaches that engine version to a Revit year.
  ```csharp
  var engine = clone.GetConfiguredEngine(engineId);
  AttachClone(clone, engine.Version, revitYear, installed, attached, allUsers);
  ```
  — https://raw.githubusercontent.com/pyrevitlabs/pyRevit/develop/dev/pyRevitLabs/pyRevitCLI/PyRevitCLICloneCmds.cs#L282 (approx)
- `clone.GetConfiguredEngines()` enumerates the available engines. — same file #L233 (approx)

## Q4. `pyrevit.script`, `pyrevit.forms`, `EXEC_PARAMS`

- `pyrevitlib/pyrevit/script.py`: `def get_output(): return output.get_output()` (#L154 approx);
  `def exit(): sys.exit()` (#L520 approx). So `script.exit()` raises `SystemExit` — the headless recorder must
  treat `SystemExit` as a normal exit (plan Phase 5, `outputrec.py`).
- `pyrevitlib/pyrevit/forms/__init__.py` is a dispatcher; the IronPython implementation is `forms/_ipy.py`.
  - `alert(msg, title=None, sub_msg=None, expanded=None, footer="", ok=True, cancel=False, yes=False, no=False, retry=False, warn_icon=True, icon="", ...)` — `_ipy.py#L3838` (approx)
  - `ask_for_string(default=None, prompt=None, title=None, **kwargs)` — `_ipy.py#L4465` (approx)
  - Because `forms/__init__.py` dispatches to `_ipy.py`, the Phase 5 `formsstub.py` must replace
    `sys.modules["pyrevit.forms"]` AND be verified against the dispatcher import path on both engines (spike 11).
- `EXEC_PARAMS = _ExecutorParams()` at `pyrevitlib/pyrevit/__init__.py#L908` (approx). Builtins it reads
  (defined #L606–900 approx): `__execid__`, `__timestamp__`, `__cachedengineid__`, `__cachedengine__`,
  `__sessionfirstload__`, `__commandpath__`, `__commandname__`, `__commandbundle__`, `__commandextension__`,
  `__commanduniqueid__`, `__commandcontrolid__`, `__uibutton__`. Phase 5 `builtins.py` must set and restore
  these (plus `__revit__`, `__shiftclick__`, `__forceddebugmode__` — **UNVERIFIED** names, confirm in the same range).

## Q5. Routes server (research only; the harness never uses Routes)

- `router.py` `_cast_value(cast, val)` runs `eval("%s(%s)" % (cast, val))` for `int|float|double|bool` segments.
  — https://raw.githubusercontent.com/pyrevitlabs/pyRevit/develop/pyrevitlib/pyrevit/routes/server/router.py#L61
- `server.py` sets `allow_reuse_address = True` on the threading HTTP server.
  — https://raw.githubusercontent.com/pyrevitlabs/pyRevit/develop/pyrevitlib/pyrevit/routes/server/server.py#L303
- Confirms the plan's reason for routing Python through the shim's own transport.

## Q6. Headless command execution

- `pyrevitlib/pyrevit/loader/sessionmgr.py`:
  ```python
  def execute_command_cls(extcmd_type, arguments=None, config_mode=False, exec_from_ui=True):
      command_instance = extcmd_type()
      if arguments:
          command_instance.ScriptRuntimeConfigs.Arguments = framework.to_clr_list(str, arguments)
      command_instance.ExecConfigs.MimicExecFromUI = exec_from_ui
      command_instance.ExecConfigs.UseConfigScript = config_mode
      re = command_instance.Execute(create_tmp_commanddata(), "", DB.ElementSet())
      command_instance = None
      return re
  ```
  — #L553 (approx)
- `execute_command(pyrevitcmd_unique_id)` resolves via `find_pyrevitcmd(...)` then calls `execute_command_cls`.
  — #L578 (approx)
- This is the "native" mode for `py_run_command` (plan Phase 5 item 2). It suits bundles that never prompt.

## Version notes

- IronPython 2.7.12 vs 3.4.2 are both shipped; CPython engine support was not examined in this sheet (see RS-07).

## Unverified / could not find

1. The Python-side entry that executes `startup.py` (the C# locator was found; the executor was not). Affects
   nothing in Phase 2 except the claim "re-run on every Reload", which spike 3 verifies live.
2. Whether a Reload re-indexes a newly added search path without a Revit restart (spike 14, no Revit needed:
   run the CLI command, then inspect the pyRevit config file and ask the human for one Reload).
3. The `paths` removal subcommand name (`forget` vs `remove`).
4. The full `EXEC_PARAMS` builtin name list beyond those quoted (needed by Phase 5 `builtins.py`).
