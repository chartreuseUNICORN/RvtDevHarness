# RS-06b — pyRevit internals: closing the four RS-06 unverified items

Date: 2026-11-16. Follows `RS-06-pyrevit-internals.md` (lines 94-101 list the open items; this sheet answers them).
Source: `pyrevitlabs/pyRevit`, branch `develop`, head commit `099e793f54e4f1f01149b5016809e30815ecbc74` (2026-11-15T19:52:01Z,
per `https://api.github.com/repos/pyrevitlabs/pyRevit/commits/develop`). Pulled raw via `curl -sL` on
`raw.githubusercontent.com/pyrevitlabs/pyRevit/develop/<path>` and the git tree listing
`api.github.com/repos/pyrevitlabs/pyRevit/git/trees/develop?recursive=1`. Line numbers are exact unless marked "approx".
`master` was NOT consulted. No Revit, pyRevit CLI or local config was touched.

Questions asked:
1. Which C#/Python path executes an extension's `startup.py` on load; which thread; which engine.
2. Is `startup.py` re-run on every pyRevit Reload?
3. Does Reload re-read extension search paths from config (no Revit restart)?
4. CLI verb to remove a search path; config file location; config key.
5. Full `EXEC_PARAMS` builtin name list (`pyrevitlib/pyrevit/__init__.py`).

Shorthand used below (all under `dev/` unless stated; raw base `https://raw.githubusercontent.com/pyrevitlabs/pyRevit/develop/`):
- SM = `dev/pyRevitLoader/pyRevitAssemblyBuilder/UIManager/SessionManagerService.cs`
- LA = `dev/pyRevitLoader/Source/PyRevitLoaderApplication.cs`
- RSE = `dev/pyRevitLabs.PyRevit.Runtime/ScriptExecutor.cs`
- RSR = `dev/pyRevitLabs.PyRevit.Runtime/scriptruntime.cs`
- RSB = `dev/pyRevitLabs.PyRevit.Runtime/ScriptBuiltins.cs`
- RIP = `dev/pyRevitLabs.PyRevit.Runtime/IronPythonEngine.cs`
- PXP = `dev/pyRevitLoader/pyRevitExtensionParser/ParsedExtension.cs`
- EMS = `dev/pyRevitLoader/pyRevitAssemblyBuilder/SessionManager/ExtensionManagerService.cs`
- EPX = `dev/pyRevitLoader/pyRevitExtensionParser/ExtensionParser.cs`
- PRC = `dev/pyRevitLoader/pyRevitExtensionParser/PyRevitConfig.cs`
- PRE = `dev/pyRevitLabs/pyRevitLabs.PyRevit/PyRevitExtensions.cs`
- PCO = `dev/pyRevitLabs/pyRevitLabs.Common/Consts.cs`
- PIS = `dev/pyRevitLabs/pyRevitLabs.Common/PyRevitInstallScope.cs`
- PCP = `dev/pyRevitLabs/pyRevitLabs.Configurations.Ini/PyRevitConfigPaths.cs`
- CSC = `dev/pyRevitLabs/pyRevitLabs.Configurations/Sections/CoreSection.cs`
- ICF = `dev/pyRevitLabs/pyRevitLabs.Configurations.Ini/IniConfiguration.cs`
- CLI = `dev/pyRevitLabs/pyRevitCLI/PyRevitCLI.cs`
- CLX = `dev/pyRevitLabs/pyRevitCLI/PyRevitCLIExtensionCmds.cs`
- CLH = `dev/pyRevitLabs/pyRevitCLI/PyRevitCLIAppHelps.cs`
- USG = `dev/pyRevitLabs/pyRevitCLI/Resources/UsagePatterns.txt`
- PYI = `pyrevitlib/pyrevit/__init__.py`
- PYS = `pyrevitlib/pyrevit/loader/sessionmgr.py`

---

## Q1. What executes `startup.py`, on which thread, with which engine

- Discovery (already in RS-06): `FindStartupScript()` checks `startup.py`, `startup.cs`, `startup.vb`, `startup.rb` in that order
  — `PXP#L506-521` (approx for the `#L506` start; list at `#L516-521`).
- The call site is the C# session manager, not a Python executor. In pass 2 of the load:
  `// ── PASS 2: Run ALL startup scripts ──` then `if (!string.IsNullOrEmpty(ext.StartupScript))` ... `ExecuteExtensionStartupScript(ext, libraryExtensions);`
  — `SM#L205-215`. There is no `firstLoad` guard around this loop.
- `ExecuteExtensionStartupScript` calls the runtime through reflection, `_executeScriptMethod.Invoke(null, new[] { scriptData, scriptRuntimeConfigs, null });`
  — `SM#L778` (method) and `SM#L810` (approx for the invoke line). The method is cached from
  `_scriptExecutorType.GetMethod("ExecuteScript", ...)` — `SM#L660-668` (approx).
- Thread: `ScriptExecutor.ExecuteScript` runs inline when the caller is the registered main thread:
  `if (Thread.CurrentThread.ManagedThreadId == mainThreadId) return ExecuteScriptNow(...); else return RequestExecuteScript(...);`
  — `RSE#L224-233`. `mainThreadId` is set in `Initialize()`: `mainThreadId = Thread.CurrentThread.ManagedThreadId;` — `RSE#L207`.
  `Initialize()` is called from `InitializeScriptExecutor()` (`SM#L150`, body `SM#L636-647`), which runs inside `LoadSessionSteps`, i.e. inside OnStartup.
  The repo's own comment: "both call sites run on the Revit main thread during init" — `RSE#L203-204` (approx).
  So the startup script runs synchronously on the same thread that runs `OnStartup`. That this is Revit's UI thread rests on the
  comment above plus the Revit API convention for `IExternalApplication.OnStartup`; the Revit-side guarantee was not read from the repo.
  Relative order of startup scripts vs. the ribbon UI build was NOT fully traced (see Unverified).
- Engine selection (the decision is in `ScriptRuntime.EngineType`, not in `bundle.yaml`):
  - `GetEngineTypeFromConfigs()` reads a `"type"` key from `EngineConfigs` JSON; the startup path passes no `"type"`, so it returns null — `RSR#L250-262` (approx).
  - Otherwise for a Python file: `if (firstLine != null && (firstLine.Contains("python3") || firstLine.Contains("cpython"))) return ScriptEngineType.CPython; else return ScriptEngineType.IronPython;`
    — `RSR#L196-205` (approx). Default is IronPython; CPython only when the first line of `startup.py` contains `python3` or `cpython`.
  - The startup engine JSON is fixed in `CreateScriptRuntimeConfigs`: `"{\"clean\": true, \"full_frame\": true, \"persistent\": true}"` for a per-run engine, or `clean: false` when `sharedSessionEngine` — `SM#L1071-1073`. The extension's `bundle.yaml` engine settings are not passed here (the method takes only `searchPaths` and `sharedSessionEngine`; signature `SM#L1036-1040` approx).
  - `sharedSessionEngine = (_uiManager?.RocketMode ?? false) && extension.RocketModeCompatible;` — `SM#L794` (approx). Rocket Mode plus `RocketModeCompatible` gives a shared session engine.
- Python-side: `pyrevitlib/pyrevit/loader/sessionmgr.py` contains no executor for `startup.py`; its only `startup` hits are logging/output-window text
  (`PYS#L203-222`, approx). The Python side only drives reload (see Q2).
- Engine/IronPython version: the IronPython version string comes from `EnvDict.PyRevitIPYVersion` for `ScriptEngineType.IronPython` and `PyRevitCPYVersion` for CPython — `RSR#L293-296` (approx).

## Q2. Is `startup.py` re-run on every Reload?

- Yes, by code path. Pass 2 has no `firstLoad` check: `SM#L205-215` (quoted in Q1). Every `LoadSession` call runs it for every UI extension whose `StartupScript` is non-empty.
- Reload entry, Python side: `load_session()` docstring: "This is the entry used for reloads; the initial Revit startup invokes the C# orchestrator directly." — `PYS#L307-325` (approx for the docstring; `def load_session():` at `PYS#L307`).
  `_invoke_csharp_loadsession()` calls `_LOAD_SESSION_METHOD.Invoke(None, None)` — `PYS#L277-279` (approx).
- C# entry: `public static Result LoadSession() => LoadSessionInternal(firstLoad: false, startTimestamp: Stopwatch.GetTimestamp());` — `LA#L140`.
  The comment above it: "Reload entry invoked by the Python session manager via reflection (GetMethod("LoadSession"))" — `LA#L137-138`.
  Startup itself: `LoadSessionInternal(firstLoad: true, ...)` from `OnStartup` (`LA#L93`).
- `LoadSessionInternal` calls `sessionManager.LoadSession(firstLoad);` (`LA`, approx L~170) and `SM.LoadSession(bool firstLoad)` calls `LoadSessionSteps` — `SM#L104-120`.
  `firstLoad` is only used for Preload/Postload and similar once-per-process work, not for pass 2.
- Not verified: which UI or CLI verb calls the Python `reload_pyrevit()` (`PYS#L327`). Grep of `dev/pyRevitLabs/pyRevitCLI/PyRevitCLI.cs` found no `reload` verb.

## Q3. Does Reload re-read search paths from config?

- Yes, by code path. Reload runs `ClearParserCaches()` before anything else in the load: `SM#L139-141`
  (`step = timeline.StartSpan("ClearParserCaches"); _extensionManager?.ClearParserCaches();`).
- `ExtensionManagerService.ClearParserCaches()` drops its cache and calls `ExtensionParser.ClearAllCaches()`:
  "Clears all parser caches including the static caches in ExtensionParser. This ensures newly installed or enabled extensions are discovered on reload." — `EMS#L73-80`.
- `ExtensionParser.ClearAllCaches()` clears `_cachedExtensionRoots = null;` and calls `PyRevitConfig.ClearCache();` — `EPX#L290-296`.
- `PyRevitConfig.ClearCache()` doc: "Drops the cached default instance and the shared service cache so the next `Load()` re-reads from disk. Called at session reload via `ExtensionParser.ClearAllCaches`." — `PRC#L236-245` (quote truncated; `PyRevitConfigService.Reload();` at `PRC#L245`).
- Next parse: `GetCachedExtensionRoots()` rebuilds `_cachedExtensionRoots = GetExtensionRoots();` — `EPX#L348-357` (approx). `GetExtensionRoots()` then reads the user list:
  `var userExtensions = GetConfig().UserExtensionsList` — `EPX#L931` (inside `GetExtensionRoots` starting `EPX#L905`).
  `UserExtensionsList => AsService().Core.UserExtensions ?? new List<string>();` — `PRC#L130-131`.
- `ParseInstalledExtensions` uses those roots: `EPX#L361-363`; `EMS#L56` calls it.
- Caveat: the CLI writes through a different cache. `RegisterExtensionSearchPath` / `UnregisterExtensionSearchPath` use
  `PyRevitConfigs.GetConfigFile()` (`PRE#L486-490`, `PRE#L503-521`, `PRE#L529-536`), and `SaveExtensionSearchPaths` calls
  `PyRevitConfigs.GetConfigFile().SaveSection(new CoreSection() { UserExtensions = searchPaths });` — `PRE#L555-558`.
  The CLI runs in its own process. That both processes resolve the same ini file was NOT verified (`PyRevitConfigService.cs` was not fetched).
- Conclusion (code reading only, not live): a path added with `pyrevit extensions paths add` should be picked up by the next Reload with no
  Revit restart, provided the CLI and Revit resolve the same active ini. Live check is RS-06 spike 14.

## Q4. CLI verb to remove a search path; config file and key

**Verb: `forget`** (not `remove`).
- Usage patterns (docopt source, the authoritative grammar for the CLI):
  - `	pyrevit extensions paths forget --all [--log=<log_file>]` — `USG#L51`
  - `	pyrevit extensions paths (add | forget) <extensions_path> [--log=<log_file>]` — `USG#L52`
  - `	pyrevit extensions paths [(-h | --help)]` — `USG#L50`
- Help text: `{ "forget", "Remove an existing search path" }` and `{ "--all", "All extension search paths" }` — `CLH#L233-244` (approx; `ExtensionsPaths` case at `CLH#L233`).
- Dispatch: `else if (all("forget")) PyRevitCLIExtensionCmds.ForgetAllExtensionPaths(all: arguments["--all"].IsTrue, searchPath: TryGetValue("<extensions_path>"));` — `CLI#L478-483`.
- Implementation: `ForgetAllExtensionPaths(bool all, string searchPath)`: with `all`, unregisters each `GetRegisteredExtensionSearchPaths()` entry; else `UnregisterExtensionSearchPath(searchPath)` — `CLX#L178-184`.
- `UnregisterExtensionSearchPath` matches on the expanded, normalized path and rewrites the stored list — `PRE#L529-536`.

**Config file location**
- Per-user default: `Path.Combine(PyRevitAppDataPath, DefaultConfigsFileName)` where `PyRevitAppDataPath` = `Environment.SpecialFolder.ApplicationData` + `pyRevit`:
  - `public const string DefaultConfigsFileName = "pyRevit_config.ini";` — `PCO#L60`
  - `public const string AppdataDirName = ProductName;` with `ProductName = "pyRevit"` — `PCO#L54` and `PCO`(approx L15 for ProductName)
  - `PyRevitPath` = `Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppdataDirName)` unless `PYREVIT_PATH_OVERRIDE` is set — `PCO#L64-72`.
  - `UserConfigFilePath => FindConfigFileInDirectory(PyRevitAppDataPath) ?? Path.Combine(PyRevitAppDataPath, DefaultConfigsFileName);` — `PCP#L24-29`.
- The file is not necessarily named `pyRevit_config.ini`: `FindConfigIniInDirectory` returns the first `*.ini` in the folder matching `.*(pyrevit|config).*\.ini` (`PIS#L43`, `PIS#L251-270` approx). Versioned names like `pyRevit_config.2025.ini` also match.
- Active file for the current scope: `GetActiveConfigFilePath()` — `PIS#L102-104`. All-users installs use ProgramData: `GetConfigDirectory()` returns `PyRevitProgramDataPath` when `IsAllUsersInstall()` — `PIS#L92-96`.
- So: `%APPDATA%\pyRevit\pyRevit_config.ini` is the per-user default, confirmed. The actual file read is the active one above.

**Key**
- Section `[core]`: `[SectionName("core")]` on `CoreSection` — `CSC#L16`.
- Key `userextensions`: `[KeyName("userextensions")] public List<string>? UserExtensions { get; set; }` — `CSC#L175-176`.
  Also `public const string ConfigsUserExtensionsKey = "userextensions";` — `dev/pyRevitLabs/pyRevitLabs.PyRevit/PyRevitConsts.cs#L102` (file fetched from that path).
- Value format: `DecodeStringList` accepts a single bare path, a JSON string list, or a legacy single-quoted Python list
  (with a logged warning for the legacy form) — `ICF#L236-270` (approx). The writer's exact output format was NOT verified.

So the stored ini shape is `[core]` then `userextensions = ...` (exact writer format unverified).

## Q5. Full `EXEC_PARAMS` builtin name list

`EXEC_PARAMS = _ExecutorParams()` — `PYI#L909` (the class starts at `PYI#L600`; comment "create an instance of _ExecutorParams wrapping current runtime" at `PYI#L908`).

Names read by the `_ExecutorParams` properties (`PYI#L600-909`), with the property that reads each:
1. `__execid__` — `exec_id`, `PYI#L606`
2. `__timestamp__` — `exec_timestamp`, `PYI#L617`
3. `__cachedengineid__` — `engine_id`, `PYI#L628`
4. `__cachedengine__` — `cached_engine`, `PYI#L645`
5. `__sessionfirstload__` — `first_load`, bare read `PYI#L660` (not scope-checked; `NameError` falls back to window-handle inference)
6. `__scriptruntime__` — `script_runtime`, `PYI#L667`
7. `__commandpath__` — `command_path`, `PYI#L806` (also `__builtins__` fallback `PYI#L809-810`)
8. `__configcommandpath__` — `command_config_path`, `PYI#L817`
9. `__commandname__` — `command_name`, `PYI#L831`
10. `__commandbundle__` — `command_bundle`, `PYI#L842`
11. `__commandextension__` — `command_extension`, `PYI#L853`
12. `__commanduniqueid__` — `command_uniqueid`, `PYI#L867`
13. `__commandcontrolid__` — `command_controlid`, `PYI#L881`
14. `__uibutton__` — `command_uibutton`, `PYI#L895`

Also read by a different wrapper in the same file: `__revit__` — `PYI#L331` (host wrapper, not `_ExecutorParams`).

Names the runtime injects (source of truth for what exists):
- `RSB` `ReservedNames` set: `__execid__`, `__timestamp__`, `__cachedengine__`, `__cachedengineid__`, `__scriptruntime__`, `__revit__`, `__commanddata__`, `__elements__`, `__uibutton__`, `__commandpath__`, `__configcommandpath__`, `__commandname__`, `__commandbundle__`, `__commandextension__`, `__commanduniqueid__`, `__commandcontrolid__`, `__forceddebugmode__`, `__shiftclick__`, `__result__`, `__eventsender__`, `__eventargs__` — `RSB#L17-35` (approx).
- `RSB` `CreateRuntimeVariables` maps these to values: `RSB#L48-68` (approx).
- `__sessionfirstload__` is NOT in `ReservedNames`; the session loader supplies it through `ScriptRuntimeConfigs.Variables`: `["__sessionfirstload__"] = sessionFirstLoad.Value` — `SM#L1083-1088` (approx).
- `RIP` (IronPython) also pre-sets `__cachedengine__`, `__cachedengineid__`, `__scriptruntime__`, `__commanddata__`, `__elements__`, `__uibutton__`, `__commandpath__`, `__configcommandpath__`, `__commandname__`, `__commandbundle__`, `__commandextension__`, `__commanduniqueid__`, `__commandcontrolid__`, `__forceddebugmode__`, `__shiftclick__`, `__result__`, `__eventsender__`, `__eventargs__` to `None` in the builtins — `RIP#L299-318` (approx).

Not read by `_ExecutorParams` (exist in runtime only): `__commanddata__`, `__elements__`, `__forceddebugmode__`, `__shiftclick__`, `__result__`, `__eventsender__`, `__eventargs__`. `__forceddebugmode__`, `__shiftclick__` and `__revit__` (previously UNVERIFIED in RS-06) are now confirmed by `RSB#L22, L33-34` and `RSB#L53-65`.

---

## Version notes

- **IronPython 2.7 vs 3.4 (pyRevitLoader.2712PR / .342):** the engine family choice (Q1) is the same for both; the IronPython version string is read from `EnvDict.PyRevitIPYVersion` (`RSR#L293-296`). Which of 2.7.12 or 3.4.2 is used per Revit year was not traced here (RS-06 Q3 lists both loaders).
- **CPython:** selected only by a `python3`/`cpython` marker on the first line (`RSR#L196-205`), not by any `bundle.yaml` setting on the startup path.
- **Revit 2024 / 2025 / 2026:** the tree has per-year runtime project files (`dev/pyRevitLabs.PyRevit.Runtime/2024` … `2027`), but the sources read here are the single shared `dev/` files. Per-year differences were NOT diffed.
- **Startup-script engine vs. command engine:** commands use `bundle.yaml`-driven engine configs (`ExtensionParser` `bundleInComponent?.Engine`, `EPX` approx L1435); startup scripts do not (`SM#L1036-1073`).

## Unverified / could not find

1. **Startup vs. ribbon-build order:** pass 2 (`SM#L205-215`) runs before the hooks pass (`SM` "PASS 2.5"), but I did not trace where the ribbon/button build sits relative to pass 2 in `LoadSessionSteps` (`SM#L120-...`). Thread: the repo says the init call sites run on the Revit main thread (`RSE#L203-204`), but the Revit-side guarantee that `OnStartup` is called on the UI thread was not read from the repo.
2. **Which verb triggers Python `reload_pyrevit()`:** `PYS#L327` has no caller in the fetched files; the CLI has no `reload` verb in `CLI`. Not located: `dev/pyRevitLabs/pyRevitCLI/*.cs` other files, and the UI/ribbon code.
3. **Live Reload picks up a new path without restart:** code-supported (Q3) but not live-verified. Still needs RS-06 spike 14.
4. **Same ini for CLI and Revit:** `PyRevitConfigService.cs` (`GetShared`, `Reload`, `LoadedConfigPath`) was NOT fetched, so that the CLI process and the Revit process resolve the same active file is inferred, not verified. URL to fetch next: `https://raw.githubusercontent.com/pyrevitlabs/pyRevit/develop/dev/pyRevitLabs/pyRevitLabs.Configurations.Ini/PyRevitConfigService.cs`.
5. **Exact writer format of `userextensions`:** the reader accepts three forms (`ICF#L236-270`); the writer (`IniConfiguration` save path) was not read.
6. **Tree-path confirmation for `PyRevitConsts.cs`:** the constant was read from the raw URL `dev/pyRevitLabs/pyRevitLabs.PyRevit/PyRevitConsts.cs#L102`; the tree listing was not re-checked for that exact path.
7. **`LA` line for `sessionManager.LoadSession(firstLoad)` and `SM#L1083-1088` / `SM#L794`** are approximate; re-check if a line-exact cite is needed.
8. **`EXEC_PARAMS` completeness:** the list is the set of names read by `_ExecutorParams` properties in `PYI#L600-909`. Names read from a different wrapper (`__revit__`, `PYI#L331`) are listed separately. Not checked: names read via `sys._getframe` scope lookups beyond those in `_get_execution_scope_value` calls (they all appear in the list above).
9. **`master` branch:** not consulted.
