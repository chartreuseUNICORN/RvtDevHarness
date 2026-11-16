# RS-07 — IronPython 2.7 / IronPython 3.4 / CPython (pythonnet) compatibility for the pyRevit bridge

Date: 2026-11-16. Consumer: Phase 2 pyRevit bridge (`pyhost.py`, `evaluate.py`, `integrity.py`, `runlog.py`),
see `.claude\worklog\we-need-to-harden-adaptive-mist.md` lines 261-295. Format follows RS-06.

Method: all facts come from raw files pulled with `curl -sL` into the scratchpad, then read with `grep -n`/`sed -n`.
No Revit was run and no behaviour was executed; every answer is a source-level claim unless marked UNVERIFIED.
Line numbers are exact unless marked "approx". Scratch copies: `C:\Users\MATTYC~1\AppData\Local\Temp\claude\8d8cacdd48e88bfd\1a63e0bf-a108-470a-92d5-4205cf973614\scratchpad\rs07\`.

## Questions asked

1. `exec(code, ns)` as a function form on IronPython 2.7; semantics of a dict namespace.
2. `sys.settrace` and frame `f_locals` support; do IronPython builds need `-X:Tracing` / `-X:Frames`; does pyRevit enable them.
3. `sys.exc_info()` / `traceback.format_exc()`; does IronPython wrap .NET exceptions as Python exceptions; does `except BaseException` catch them.
4. `json.loads` with bytes vs str on each engine; `io.StringIO` vs `StringIO`.
5. `importlib.invalidate_caches`, `importlib.reload`, builtin `reload`.
6. `clr.AddReference("RvtDevHarness.Shim")` resolution of an already-loaded assembly (.NET Framework 4.8 vs .NET 8); how to pick the loaded assembly from `AppDomain.CurrentDomain.GetAssemblies()`.
7. Passing a Python callable to a `System.Func[str,str,str,str]` parameter; wrapping needed per engine; delegate lifetime across pyRevit Reload.

## Versions, branches, tags consulted

- `IronLanguages/ironpython2`, branch `master` (default branch confirmed via api.github.com/repos/IronLanguages/ironpython2). Sources under `Src/`.
- `IronLanguages/ironpython3`, branch `main` (default branch confirmed). Sources under `src/core/`. Its stdlib (`src/core/IronPython.StdLib`) is a path with no contents in the tree, so 3.4 stdlib behaviour is taken from CPython tag `v3.4.10` (IronPython 3 targets 3.4 per its README).
- `pyrevitlabs/pyRevit`, branch `develop`, under `dev/pyRevitLabs.PyRevit.Runtime/` (engines) and `dev/pyRevitLoader/`.
- `pythonnet/pythonnet`, branch `master`, under `src/runtime/`.
- `python/cpython`: tag `v3.4.10` (IronPython 3.4 baseline) and `main` (modern CPython 3.x). Docs from `Doc/` on `main`.
- `dotnet/runtime` branch `main` (AssemblyLoadContext.cs).
- pyRevit ships IronPython 2.7.12 and 3.4.2 loaders (see RS-06 Q3). CPython version is pyRevit-configured (see Q7 note).

---

## Q1. `exec(code, ns)`

**IronPython 2.7**
- `exec` is a statement in the IronPython 2.7 parser, not a builtin function. `ParseExecStmt` accepts the 2/3-tuple form and maps it to globals/locals:
  `} else if (code is TupleExpression t) {` / `if (t.Items.Count == 2 || t.Items.Count == 3) { globals = t.Items[1];` / `if (t.Items.Count == 3) { locals = t.Items[2]; }` / `code = t.Items[0];`
  — https://raw.githubusercontent.com/IronLanguages/ironpython2/master/Src/IronPython/Compiler/Parser.cs#L948
- Statement form `exec code in globals[, locals]` maps to `ExecStatement(code, locals, globals)` (`ParseExecStmt` body, approx) — https://raw.githubusercontent.com/IronLanguages/ironpython2/master/Src/IronPython/Compiler/Parser.cs#L937
- `ExecStatement.Reduce` emits `AstMethods.UnqualifiedExec` when both are null and `AstMethods.QualifiedExec` (globals dict, optional locals) otherwise; `NeedsLocalsDictionary()` returns `_globals == null && _locals == null` — https://raw.githubusercontent.com/IronLanguages/ironpython2/master/Src/IronPython/Compiler/Ast/ExecStatement.cs#L36 (approx) and #L40 (approx)
- Namespace defaulting: `if (localsDict == null) localsDict = globals;` and `if (globals == null) globals = Builtin.globals(context);` in `GetExecEvalScopeOptional` — https://raw.githubusercontent.com/IronLanguages/ironpython2/master/Src/IronPython/Modules/Builtin.cs (approx #L2423)
- No `exec` function object exists in the 2.7 `Builtin.cs` (only `compile`, `eval`, `execfile` overloads, e.g. `public static void execfile(CodeContext/*!*/ context, object/*!*/ filename, object globals, object locals)` at #L497). So `exec(code, ns)` works as a statement only; `x = exec(...)` and passing `exec` as a value are not supported by this source. — https://raw.githubusercontent.com/IronLanguages/ironpython2/master/Src/IronPython/Modules/Builtin.cs#L497

**IronPython 3.4**
- `exec` is a real builtin. Signature: `public static void exec(CodeContext/*!*/ context, [NotNone] FunctionCode code, PythonDictionary? globals = null, object? locals = null)` — overloads for `[NotNone] string code` (#L393) and `[NotNone] IBufferProtocol code` (#L402). https://raw.githubusercontent.com/IronLanguages/ironpython3/main/src/core/IronPython/Modules/Builtin.cs#L371
- Doc string: `"Read and execute code from an object, which can be a string, bytes or a code object.\n" + "The globals and locals are dictionaries providing the context."` — same file, #L368-L370.
- `if (locals == null) locals = globals; if (globals == null) globals = context.GlobalDict;` and a `locals must be mapping or None` check — same file #L372-L376.

**CPython 3.4 / 3.x (pythonnet-hosted)**
- `builtin_exec` unpacks `(prog, globals, locals)` and, when `globals` is given and `locals` is None, sets `locals = globals`: `else if (locals == Py_None) locals = globals;` — https://raw.githubusercontent.com/python/cpython/v3.4.10/Python/bltinmodule.c#L871
- Globals must be a dict: `if (!PyDict_Check(globals)) {` (bltinmodule.c, approx #L876); locals must be a mapping (`PyMapping_Check`, approx #L880).
- Namespace semantics: the dict is used as the module-like globals for the executed code; `__builtins__` is inserted if missing (`_PyDict_SetItemId(globals, &PyId___builtins__, ...)`, approx #L884) — https://raw.githubusercontent.com/python/cpython/v3.4.10/Python/bltinmodule.c#L884 (approx)

**Version notes (Q1)**
- IPy2.7: statement only; tuple form `exec(code, ns)` supported via parser. Use `exec(code, ns)` exactly.
- IPy3.4: builtin function; `exec(code, ns)` valid; `bytes` code accepted.
- CPython: builtin; same call shape.

## Q2. `sys.settrace` and `f_locals`

- IronPython options: `Frames` (sys._getframe), `FullFrames` (all locals on heap), `Tracing`. Doc: "Makes available sys._getframe. Local variables will not be available in frames unless the function calls locals(), dir(), vars(), etc... For ensuring locals are always available use the FullFrames option." — https://raw.githubusercontent.com/IronLanguages/ironpython2/master/Src/IronPython/Runtime/PythonOptions.cs#L151 (approx)
- Defaults (2.7): `_frames = _fullFrames || GetOption(options, "Frames", true);` and `_tracing = GetOption(options, "Tracing", false);` — https://raw.githubusercontent.com/IronLanguages/ironpython2/master/Src/IronPython/Runtime/PythonOptions.cs#L266 and #L268
- Tracing doc: "Tracing is always available. Without this option tracing is only enabled when sys.settrace is called. This means code that was already running before sys.settrace will not be debuggable." — same file, #L174-L177 (approx)
- 3.4 defaults: `Frames = FullFrames || GetOption(options, "Frames", true);` and `Tracing = GetOption(options, "Tracing", false);` — https://raw.githubusercontent.com/IronLanguages/ironpython3/main/src/core/IronPython/Runtime/PythonOptions.cs#L171 and #L173
- `sys.settrace` exists on 2.7 as `public static void settrace(CodeContext/*!*/ context, object o) { context.LanguageContext.SetTrace(o); }` — https://raw.githubusercontent.com/IronLanguages/ironpython2/master/Src/IronPython/Modules/sys.cs#L293 ; 3.4 same at https://raw.githubusercontent.com/IronLanguages/ironpython3/main/src/core/IronPython/Modules/sys.cs#L314
- `sys._getframe` on 2.7 builds `TraceBackFrame` objects from `PythonOps.GetFunctionStack()` with `Builtin.locals(elem.Context)` — https://raw.githubusercontent.com/IronLanguages/ironpython2/master/Src/IronPython/Modules/sys.cs#L170 (approx)
- CPython: `settrace(tracefunc)` "Set the system's trace function" — https://raw.githubusercontent.com/python/cpython/main/Doc/library/sys.rst#L1967 . `frame.f_locals`: "The mapping used by the frame to look up local variables. If the frame refers to an optimized scope, this may return a write-through proxy object. versionchanged 3.13: Return a proxy for optimized scopes." — https://raw.githubusercontent.com/python/cpython/main/Doc/reference/datamodel.rst#L1715

**pyRevit's setting**
- `if (ExecEngineConfigs.full_frame) { flags["Frames"] = true; flags["FullFrames"] = true; flags["Tracing"] = true; }` — https://raw.githubusercontent.com/pyrevitlabs/pyRevit/develop/dev/pyRevitLabs.PyRevit.Runtime/IronPythonEngine.cs#L87 (lines #L87-L91, approx for the block end)
- `public bool full_frame = false;` — same file #L21. So by default pyRevit passes none of the three flags.
- Flags are applied only when the engine is created (`if (!RecoveredFromCache)` in `Start`, #L74 approx); `UseNewEngine = ExecEngineConfigs.clean || runtime.ScriptRuntimeConfigs.RefreshEngine;` (#L69) decides when a fresh engine is made. So a cached engine keeps whatever flags it was created with.
- Where `full_frame` is set to true by a command/config: not located (UNVERIFIED, see list).

**Version notes (Q2)**
- IPy2.7 and IPy3.4: `Frames` is ON by default in both, so `sys._getframe` works without `-X:` flags. Tracing is OFF by default, but `sys.settrace` still works (it sets tracing on demand). The `-X:Tracing` / `-X:FullFrames` flags are only needed for debugging code that was already running before `settrace`, and for reliable `f_locals` on every frame.
- pyRevit: only the `full_frame` path enables FullFrames/Tracing; default engines do not.
- CPython: `settrace` and `f_locals` are standard; `f_locals` is a snapshot for optimized scopes before 3.13 and a write-through proxy from 3.13 (datamodel.rst#L1721).

## Q3. `sys.exc_info()`, `traceback.format_exc()`, `except BaseException`

- 2.7 `sys.exc_info` returns `PythonOps.GetExceptionInfo(context)`: `public static PythonTuple exc_info(CodeContext/*!*/ context) { return PythonOps.GetExceptionInfo(context); }` — https://raw.githubusercontent.com/IronLanguages/ironpython2/master/Src/IronPython/Modules/sys.cs#L131
- .NET-to-Python conversion entry: `internal static object ToPython(System.Exception/*!*/ clrException)` — returns `ipe.ToPythonException()` for IronPython's own exceptions, otherwise `ToPythonNewStyle(clrException)` — https://raw.githubusercontent.com/IronLanguages/ironpython2/master/Src/IronPython/Runtime/Exceptions/PythonExceptions.cs#L986
- `ToPythonNewStyle` returns a `BaseException` and calls `pyExcep.InitializeFromClr(clrException)` after `pyExcep = ToPythonHelper(clrException);` — same file #L1033 and #L1050.
- Mapping (generated): `if (clrException is ArgumentException) return new PythonExceptions.BaseException(PythonExceptions.ValueError);` — https://raw.githubusercontent.com/IronLanguages/ironpython2/master/Src/IronPython/Runtime/Exceptions/PythonExceptions.Generated.cs#L857 ; unmapped .NET exceptions fall through to `return new BaseException(Exception);` — same file #L888.
- 3.4 same structure: `ToPythonHelper` at https://raw.githubusercontent.com/IronLanguages/ironpython3/main/src/core/IronPython/Runtime/Exceptions/PythonExceptions.Generated.cs#L889 with fallback `return new BaseException(Exception);` at #L954.
- Therefore a .NET exception reaches Python as a `BaseException` subclass (ValueError, SystemError, or plain `Exception`), so `except BaseException:` matches it at the type level. The except-matching code itself was NOT fetched; the "catches" conclusion is inferred from the conversion, see UNVERIFIED.
- CPython docs: `exc_info()` returns "(type(e), e, e.__traceback__)" where type is "a subclass of BaseException" — https://raw.githubusercontent.com/python/cpython/main/Doc/library/sys.rst#L521 . `format_exc(limit=None, chain=True)` "is like print_exc(limit) but returns a string" — https://raw.githubusercontent.com/python/cpython/main/Doc/library/traceback.rst#L224

**Version notes (Q3)**
- IPy2.7 and IPy3.4: .NET exceptions become Python `BaseException` subclasses via the same mapping shape; the specific Python type differs by mapping table (2.7 file at PythonExceptions.Generated.cs; 3.4 file at the 3.4 path above).
- CPython: pythonnet exception surfacing for CLR exceptions was NOT located (UNVERIFIED).

## Q4. `json.loads` (bytes vs str) and `io.StringIO` / `StringIO`

- 2.7 `json.loads` takes "a ``str`` or ``unicode`` instance containing a JSON document"; a str encoded as non-utf-8 needs `encoding=`: https://raw.githubusercontent.com/IronLanguages/ironpython2/master/Src/StdLib/Lib/json/__init__.py#L296 (the file: `Src/StdLib/Lib/json/__init__.py`). Decode to `unicode` first if the input is not utf-8 — same file #L299-L302 (approx).
- 3.4 (CPython v3.4.10) `json.loads` rejects bytes: `if not isinstance(s, str): raise TypeError('the JSON object must be str, not {!r}'` — https://raw.githubusercontent.com/python/cpython/v3.4.10/Lib/json/__init__.py#L310
- CPython `main` accepts bytes/bytearray: `if not isinstance(s, (bytes, bytearray)): raise TypeError(f'the JSON object must be str, bytes or bytearray, '` — https://raw.githubusercontent.com/python/cpython/main/Lib/json/__init__.py#L363 (approx: `loads` body at #L358-L366)
- `StringIO` (module) exists on 2.7: `class StringIO:` at https://raw.githubusercontent.com/IronLanguages/ironpython2/master/Src/StdLib/Lib/StringIO.py#L42
- `io.StringIO` exists on 2.7: `from _io import (... BytesIO, StringIO, BufferedReader, ...)` at https://raw.githubusercontent.com/IronLanguages/ironpython2/master/Src/StdLib/Lib/io.py#L55 ; the .NET class is `public class StringIO : TextIOWrapper, IDynamicMetaObjectProvider {` at https://raw.githubusercontent.com/IronLanguages/ironpython2/master/Src/IronPython.Modules/_io.cs#L1853
- 3.4 `io.StringIO`: `"BytesIO", "StringIO", "BufferedIOBase",` in `__all__` — https://raw.githubusercontent.com/python/cpython/v3.4.10/Lib/io.py#L45

**Version notes (Q4)**
- IPy2.7: `json.loads` takes str (bytes in 2.7 terms) or unicode. Both `StringIO` and `io.StringIO` import; `io.StringIO` is the TextIOWrapper-based class, so its str/unicode behaviour in 2.7 is not verified here.
- IPy3.4: `json.loads(bytes)` raises TypeError in the 3.4 stdlib. Decode to `str` first: `data.decode('utf-8')`. IronPython 3's shipped stdlib was not in the repo (see Versions), so this is the 3.4 baseline, not a read of IronPython's bundled file (UNVERIFIED).
- CPython 3.6+: bytes accepted.
- The Phase 2 rule "do not use StringIO" is consistent with the 3.x `io` module; on 2.7 the bare `StringIO` module does exist.

## Q5. `importlib.invalidate_caches`, `importlib.reload`, builtin `reload`

- 2.7 `importlib` in the bundled stdlib is a backport with only `import_module`: `def import_module(name, package=None):` at https://raw.githubusercontent.com/IronLanguages/ironpython2/master/Src/StdLib/Lib/importlib/__init__.py#L20 ; the whole file is ~1.3 KB with `_resolve_name` and `import_module` only. So `importlib.invalidate_caches` and `importlib.reload` are NOT in the 2.7 source tree (`grep "def "` returns two functions).
- 2.7 builtin `reload` exists: `public static object reload(CodeContext/*!*/ context, PythonModule/*!*/ module) {` at https://raw.githubusercontent.com/IronLanguages/ironpython2/master/Src/IronPython/Modules/Builtin.cs#L1979 , with `[Python3Warning("In 3.x, reload() is renamed to imp.reload()")]` on the line above.
- 3.4 builtin `reload`: NOT present in `src/core/IronPython/Modules/Builtin.cs` (no `reload` match in the file). Use `importlib.reload`. — https://raw.githubusercontent.com/IronLanguages/ironpython3/main/src/core/IronPython/Modules/Builtin.cs
- CPython 3.4 `importlib`: `def invalidate_caches():` at https://raw.githubusercontent.com/python/cpython/v3.4.10/Lib/importlib/__init__.py#L49 ; `def reload(module):` at #L115.
- CPython `main`: `def invalidate_caches():` at https://raw.githubusercontent.com/python/cpython/main/Lib/importlib/__init__.py#L63 ; `def reload(module):` at #L94 ; and `__all__ = ['__import__', 'import_module', 'invalidate_caches', 'reload']` at #L2.

**Version notes (Q5)**
- IPy2.7: `reload` builtin only; `importlib.invalidate_caches` and `importlib.reload` not in the bundled backport (use the builtin `reload`, or `sys.modules` manipulation; neither verified live).
- IPy3.4: builtin `reload` absent; `importlib.reload` / `invalidate_caches` exist in the 3.4 stdlib baseline (IronPython's own copy not inspected, UNVERIFIED).
- CPython: both exist.

## Q6. `clr.AddReference("RvtDevHarness.Shim")` and reusing the loaded assembly

**IronPython (2.7 and 3.4 share this shape)**
- `AddReference(params object[] references)` accepts "an already loaded Assembly object, a full assembly name, or a partial assembly name" (doc string): https://raw.githubusercontent.com/IronLanguages/ironpython2/master/Src/IronPython/Runtime/ClrModule.cs#L124 (documentation and body at #L118-L137)
- Assembly-object path: `private static void AddReference(CodeContext/*!*/ context, Assembly assembly) { context.LanguageContext.DomainManager.LoadAssembly(assembly); }` — same file #L415. 3.4: https://raw.githubusercontent.com/IronLanguages/ironpython3/main/src/core/IronPython/Runtime/ClrModule.cs#L403
- Name path: `asm = LoadAssemblyByName(context, name);` inside `try { } catch { }`, then `LoadAssemblyByPartialName(name)` as fallback (2.7 #L426-L434 approx). `LoadAssemblyByName` returns `context.LanguageContext.DomainManager.Platform.LoadAssembly(name);` — same file #L237 (approx; body at #L232-L237).
- Consequence: passing the Assembly object from `AppDomain.CurrentDomain.GetAssemblies()` skips name resolution entirely. Using `clr.AddReference("RvtDevHarness.Shim")` relies on the platform's `LoadAssembly(name)`, whose implementation was NOT located (UNVERIFIED).

**pythonnet (CPython)**
- `public static Assembly LoadAssembly(AssemblyName name) { return Assembly.Load(name); }` — https://raw.githubusercontent.com/pythonnet/pythonnet/master/src/runtime/AssemblyManager.cs#L241
- `ResolveHandler` first scans its own list of loaded assemblies with `AssemblyName.ReferenceMatchesDefinition(name, alreadyLoaded.GetName())`, and only then calls `LoadAssemblyPath(name.Name)` — same file #L113-L124.
- `public static Assembly? FindLoadedAssembly(string name)` matches by `a.GetName().Name == name` over pythonnet's own list — same file #L277 (approx; body #L278-L285).
- `LoadAssemblyPath` uses `Assembly.LoadFrom(path)` after `FindAssembly(name)` — same file #L250-L254. Note `LoadFrom` can load a second copy when the path differs.
- The `clr.AddReference` function itself was NOT located in pythonnet (checked `ImportHook.cs` and `Resources/clr.py`; no match) — UNVERIFIED.

**.NET 8 load context**
- `public static AssemblyLoadContext Default => DefaultAssemblyLoadContext.s_loadContext;` — https://raw.githubusercontent.com/dotnet/runtime/main/src/libraries/System.Private.CoreLib/src/System/Runtime/Loader/AssemblyLoadContext.cs#L265
- `public Assembly LoadFromAssemblyName(AssemblyName assemblyName)` — "Attempt to load the assembly, using the same ordering as static load, in the current load context." — same file #L361-L366.
- `public event Func<AssemblyLoadContext, AssemblyName, Assembly?>? Resolving` — same file #L211 (fallback hook when default resolution fails).
- Inference (not verified by running): an assembly loaded into a different ALC (for example a Reload copy, or the R25 startup-core ALC noted in project memory) will not be found by a name-based load from the default context. Passing the live Assembly object avoids this.

**.NET Framework 4.8**
- Could not verify `Assembly.Load(AssemblyName)` semantics from source: referencesource `mscorlib/system/reflection/assembly.cs` returned 404 (https://raw.githubusercontent.com/microsoft/referencesource/master/mscorlib/system/reflection/assembly.cs). UNVERIFIED.

**Recommended pattern (per the question)** — facts only:
- Enumerate: `System.AppDomain.CurrentDomain.GetAssemblies()`; select `a.GetName().Name == "RvtDevHarness.Shim"`. The list can contain more than one copy after a Reload; the selection rule for multiple copies is not verified.
- Pass the Assembly object to `clr.AddReference(asm)` (IronPython: #L415; pythonnet accepts Assembly objects through the same `AddReference` path — UNVERIFIED for pythonnet), or call through reflection: `asm.GetType("RvtDevHarness.Shim.PythonBridge")` and `GetMethod(...).Invoke(...)` (reflection on a `Type` object is ordinary .NET; no source pulled for the Python side).

**Version notes (Q6)**
- IPy2.7 / IPy3.4: `AddReference(Assembly)` is supported; the name path goes through `Platform.LoadAssembly`.
- CPython/pythonnet: name path uses `Assembly.Load(AssemblyName)`; the already-loaded check happens first in `ResolveHandler`.
- pyRevit's own note on CPython: "Reload duplicates assemblies into Revit's assembly load context" (CPythonEngine.cs remarks, approx #L197-L203). So after Reload there can be two `RvtDevHarness.Shim` copies in different contexts; name-based lookup may return either one.
- Revit 2024 (.NET Framework 4.8) vs Revit 2025 (.NET 8): the Framework-side Load rules are UNVERIFIED (see above).

## Q7. Python callable to `Func[str,str,str,str]`; lifetime

**Implicit conversion**
- 2.7 Converter: `if (DelegateType.IsAssignableFrom(toType) && IsPythonType(fromType)) return true;` — https://raw.githubusercontent.com/IronLanguages/ironpython2/master/Src/IronPython/Runtime/Converter.cs#L800
- 3.4 same rule: https://raw.githubusercontent.com/IronLanguages/ironpython3/main/src/core/IronPython/Runtime/Converter.cs#L772
- `IsPythonType(Type t)` tests `t.FullName.StartsWith("IronPython.", StringComparison.Ordinal)` (3.4 at https://raw.githubusercontent.com/IronLanguages/ironpython3/main/src/core/IronPython/Runtime/Converter.cs#L952-L954; comment in source says "this and the check below are hacks").
- So a Python function (IronPython type) is accepted for a delegate-typed parameter by the conversion check. The call-site binding that actually does the conversion was NOT traced; treat implicit passing as "supported by the converter rule, not verified in a live call".
- Explicit wrap: `public static object __new__(CodeContext context, PythonType type, object function) { ... return context.LanguageContext.DelegateCreator.GetDelegate(function, type.UnderlyingSystemType); }` — https://raw.githubusercontent.com/IronLanguages/ironpython3/main/src/core/IronPython/Runtime/Operations/DelegateOps.cs#L20 (2.7 same shape: https://raw.githubusercontent.com/IronLanguages/ironpython2/master/Src/IronPython/Runtime/Operations/DelegateOps.cs#L18)
- So `Func[str,str,str,str](fn)` is the explicit form on both IronPython versions (the generic-type call routes to `DelegateOps.__new__`).

**pythonnet (CPython)**
- Explicit wrap is the only form the pythonnet test suite uses: `d = StringDelegate(hello_func)` — https://raw.githubusercontent.com/pythonnet/pythonnet/master/tests/test_delegate.py#L56 ; `def test_delegate_from_callable():` at #L140 (passes a callable instance to the delegate constructor, then `ob.CallStringDelegate(d)`).
- Constructor path: `Delegate d = PythonEngine.DelegateManager.GetDelegate(type, new PyObject(method));` after `if (Runtime.PyCallable_Check(method) != 1) { return Exceptions.RaiseTypeError("argument must be callable"); }` — https://raw.githubusercontent.com/pythonnet/pythonnet/master/src/runtime/Types/DelegateObject.cs#L72
- Implicit callable-to-delegate conversion in pythonnet's `Converter.cs` was NOT found (no delegate branch in `ToManaged`; only `Func<object,bool>` helper at #L113). So: explicit wrap required on CPython (UNVERIFIED that no implicit path exists).

**Lifetime**
- pythonnet: `Dispatcher` holds `PyObject target`; "The true delegate instance holds the only reference to the dispatcher instance, which ensures that when the delegate dies, the finalizer of the referenced instance will be able to decref the Python callable." — https://raw.githubusercontent.com/pythonnet/pythonnet/master/src/runtime/DelegateManager.cs#L184-L190 (approx; comment block #L176-L196). So a live delegate keeps the Python callable (and its globals) alive; collection of the delegate releases it.
- pythonnet Invoke acquires the GIL: `PyGILState gs = PythonEngine.AcquireLock();` — same file, approx #L208.
- pyRevit CPython never tears the interpreter down: `Shutdown()` (`public override void Shutdown() { CleanupBuiltins(); CleanupStreams(); }`, CPythonEngine.cs#L221) and the invariant "never call PythonEngine.Shutdown from this path" (#L215). So delegates into CPython survive Reload at the runtime level.
- pyRevit Reload and retirement (`ScriptEngineManager.ClearEngines`, https://raw.githubusercontent.com/pyrevitlabs/pyRevit/develop/dev/pyRevitLabs.PyRevit.Runtime/ScriptEngineManager.cs#L229): active engines are retired, not shut down (`RetireEngine`, #L191); idle engines get `ShutdownEngine` (#L398), which calls the public `Shutdown()` method if present.
- IronPython engine `Shutdown()` only calls `CleanupBuiltins(); CleanupStreams();` (IronPythonEngine.cs#L198-L200 approx: https://raw.githubusercontent.com/pyrevitlabs/pyRevit/develop/dev/pyRevitLabs.PyRevit.Runtime/IronPythonEngine.cs#L198). The IronPython interpreter is not disposed by pyRevit.
- IronPython delegate lifetime (what the DLR `DelegateCreator` captures) was NOT traced. Inference only: a Python callable delegate keeps its function object and therefore its module globals alive as long as the delegate is reachable. UNVERIFIED.
- Behaviour after Reload was not run in Revit. Per project rules, a delegate that calls into a retired engine's Python module must be re-registered by `startup.py` on Reload (plan item 4) rather than assumed live.

**Version notes (Q7)**
- IPy2.7 and IPy3.4: explicit `Func[str,str,str,str](fn)` (DelegateOps.__new__); implicit passing has a converter rule (not live-verified).
- CPython: explicit `Func`-equivalent via `DelegateObject` constructor is the tested form; a System.Func for pythonnet is also constructible via `Func[str,str,str,str](fn)` through `DelegateObject.tp_new` (source at #L72) — same type-to-delegate path.
- CPython version: pyRevit selects it via `PyRevitConfigs.GetCPythonEngineVersion()` (CPythonEngine.cs#L391, approx); the configured default was not located (UNVERIFIED). `WarnOnPythonVersionChange` (#L318) notes the interpreter started in the process is kept.

---

## Summary of engine-specific rules (for the bridge)

- Namespace for `exec`: IPy2.7 statement `exec code in ns` or `exec(code, ns)`; IPy3.4 and CPython builtin `exec(code, ns)`. Pass a real dict; locals default to globals.
- Trace/frames: default IronPython Frames ON, Tracing OFF; pyRevit enables Frames/FullFrames/Tracing only with `full_frame`. Do not rely on `f_locals` of every frame without FullFrames.
- Exceptions: .NET exceptions reach Python as BaseException subclasses (IronPython); CPython side unverified.
- JSON: IPy2.7 accepts str/unicode; IPy3.4 needs str (decode bytes first); CPython 3.6+ accepts bytes.
- Reload: `importlib.reload` absent on IPy2.7 bundled stdlib; use builtin `reload` there.
- Assembly: pass the live `Assembly` object to `clr.AddReference`; select by `GetName().Name` from `AppDomain.CurrentDomain.GetAssemblies()`; expect two copies after a pyRevit Reload on CPython.
- Delegates: wrap explicitly `Func[str,str,str,str](fn)` on all three engines.

## Unverified / could not find

1. **Q1, IPy3.4 stdlib exec wrapper**: confirmed builtin; did not run it. Python 3.4 `exec` on bytes not checked against IronPython's own build.
2. **Q2, where pyRevit sets `full_frame = true`**: only the default (`false`, IronPythonEngine.cs#L21) and the use site (#L87) were found; the command/config setter was not located in `develop` (no code search available; `api.github.com/search/code` returned 401).
3. **Q2, IronPython `-X:` flags**: the options are read from the engine's `Options` dictionary (`GetOption`), not from `-X` command-line parsing, as far as the code shows; the CLI `-X` mapping was not checked.
4. **Q3, IronPython except-matching**: the `try/except` clause code (CheckException / exception-match emit) was not fetched. The conclusion that `except BaseException` catches converted .NET exceptions is inferred from `ToPython` returning BaseException subclasses.
5. **Q3, CPython/pythonnet**: how a CLR exception raised inside managed code surfaces to Python (`except BaseException`, `traceback` frames) was not located in pythonnet source.
6. **Q4 / Q5, IronPython 3.4 bundled stdlib**: `src/core/IronPython.StdLib` is not in the repo tree (submodule path only). The 3.4 `json`/`importlib`/`io` behaviour above is from CPython v3.4.10, not from IronPython's shipped copy.
7. **Q5, IPy2.7 `importlib` backport**: fetched `Src/StdLib/Lib/importlib/__init__.py` (only `import_module`); did not check for an `importlib` package elsewhere on the engine's sys.path (pyRevit's embedded stdlib zip — `AddEmbeddedLib` in `pyRevitLoader`, not fetched).
8. **Q6, IronPython `Platform.LoadAssembly(name)`**: the DLR `PlatformAdaptationLayer` source was not located in the ironpython2 tree (`grep` for the file name returned nothing). Name-based load semantics on 2.7/3.4 are UNVERIFIED.
9. **Q6, pythonnet `clr.AddReference`**: the function's location was not found in `src/runtime/ImportHook.cs` or `Resources/clr.py`. Only `AssemblyManager.LoadAssembly`/`ResolveHandler`/`FindLoadedAssembly` were confirmed.
10. **Q6, .NET Framework 4.8 `Assembly.Load(AssemblyName)`**: referencesource URL returned 404 (https://raw.githubusercontent.com/microsoft/referencesource/master/mscorlib/system/reflection/assembly.cs); dotnet-api-docs XML path returned 404 (https://raw.githubusercontent.com/dotnet/dotnet-api-docs/main/xml/System/Reflection/Assembly.xml). UNVERIFIED.
11. **Q6, which copy `GetAssemblies()` should pick after Reload**: no source fact; needs a live check (human-run, no dump tooling per project rules).
12. **Q7, IronPython DLR `DelegateCreator` lifetime** and **implicit call-site conversion**: not traced to the binder; the converter rule is confirmed only.
13. **Q7, pythonnet implicit callable-to-delegate**: not found; explicit form is the only tested one.
14. **Q7, behaviour after Reload**: nothing executed in Revit. Live verification belongs to Phase 2 spike 3 (human-run, per the plan).
15. **CPython version pyRevit uses by default**: `GetCPythonEngineVersion()` not resolved (CPythonEngine.cs#L391 is a comment).
