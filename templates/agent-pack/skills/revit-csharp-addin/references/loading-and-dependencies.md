# Assembly loading, dependency conflicts and AssemblyLoadContext

Contents: net48 shared AppDomain · binding redirects · known hijackers · net8 Default ALC ·
hot-loading and ALC rules · stale-assembly symptoms · diagnosing a startup failure.

Evidence: everything here was observed live (2024 = net48, 2025 = net8) unless marked UNVERIFIED.

## net48 (Revit 2024 and earlier): one AppDomain for every add-in

- All add-ins share ONE AppDomain, and an assembly without a strong name is identified by simple
  name only. If two add-ins ship the same DLL name, the first one loaded serves everyone for the
  session. The symptom is a `MissingMethodException` at a call site, not a load error. Fixes:
  strong-name or rename the shared assembly. Stashing other add-ins' manifests for a dev session only
  hides the conflict; have the add-in report which copy it loaded
  (`typeof(T).Assembly.Location` + `GetName().Version`).
- net48 never unloads an assembly. A rebuilt add-in DLL does not replace the one loaded at startup.
- Some Autodesk add-ins are machine-wide (under the Revit install's `AddIns` folder) and load
  before user add-ins; stashing user manifests does not remove them.

## Binding redirects do not exist for add-ins

- Revit reads only `Revit.exe.config`; `MyAddin.dll.config` is never read. netstandard2.0 closure
  packages (System.Text.Json, System.Buffers, System.Memory, System.Numerics.Vectors,
  System.Runtime.CompilerServices.Unsafe) ship mismatched reference versions and fail as
  `FileNotFoundException` / `TypeInitializationException` at first use. Example: System.Text.Json
  8.0.5 carries AssemblyVersion 8.0.0.0 in `lib/netstandard2.0` and 8.0.0.5 in `lib/net462`.
- Resolve that closure by simple name: an `AssemblyResolve` handler scoped to your own dependency
  list (Nice3point's `ResolveHelper` does this; add-ins deriving from Nice3point `ExternalCommand` get
  it, a direct `IExternalCommand` does not).
- A test harness can hide the problem (`dotnet test` generates redirects; the ricaun listener
  installs a simple-name resolver). Verify binds in a DEPLOYED Revit session, not only in tests.

## Known hijackers: avoid the packages they fight over

- Prefer zero-dependency code in add-ins. Every extra DLL is a candidate for these conflicts.
- Serilog: another add-in (Autodesk's PnIDModeler on 2024) preloads `Serilog, Version=2.0.0.0` and the
  CLR silently reuses it; a newer Serilog then fails with `MissingMethodException` at startup, and no
  `AssemblyResolve` fires on that path. Avoid Serilog satellite packages (CompactJsonFormatter);
  hand-roll CLEF through `ITextFormatter` or use zero-dependency logging, and wrap logger set-up in
  try/catch so logging can never abort `OnStartup`.
- JSON: use the library Revit already loaded (Newtonsoft on 2024). A newer System.Text.Json in add-in
  or test code fails with `API_ERROR: Assembly version conflict`.
- Some `AssemblyResolve` handlers are version-agnostic: PnIDModeler answers any
  `System.Collections.Immutable` request with 1.2.5.0, and Fusion caches bind results per display
  name per AppDomain. A scoped resolver must wrap the FIRST-ever touch of the assembly, and each
  hot-reload build needs a unique `AssemblyVersion`.

## net8 (Revit 2025+): the Default AssemblyLoadContext

- Manifest-loaded add-ins live in the Default ALC, where a framework assembly can never be replaced by
  a higher version. Measured: Roslyn 4.14's demand for `System.Collections.Immutable` 9.0.0.0 threw
  `FileLoadException`. Pin Roslyn to 4.11.0 (its S.C.I and S.R.M 8.0.0 are at or below the inbox
  version) while Revit runs .NET 8, and set `CopyLocalLockFileAssemblies=true` or the Roslyn closure
  is missing from bin.
- Non-collectible Roslyn script submissions cannot reference collectible (hot-loaded) assemblies, so
  script EXECUTION cannot be validated under net8 hot-reload; validate it through the
  manifest-loaded add-in.

## Hot-loading rules (what a harness does, and what your code must respect)

- A net8 hot-loader uses a collectible `AssemblyLoadContext` per invocation with `LoadFromStream`,
  and returns `null` from `Load` for assemblies that must unify with the default context
  (`RevitAPI`, `AdWindows`, `UIFramework`, and shared logging). Stream-loaded assemblies have an empty
  `Assembly.Location`; the RvtDevHarness passes the folder in `HOTRELOAD_IMPL_DIR`.
- Anything that outlives a hot-loaded call pins its context: statics holding instances or types,
  `this` handed to ribbon/timers/events, `ExternalEvent`, `IUpdater`, `DockablePane`. Startup-bound
  features always need a manifest-loaded add-in and a Revit restart. The `rvtharness` skill lists
  the rules and how to read `alcLeaks`.
- On Revit 2025 a collectible context that is current when a document event fires (open, Ctrl+N)
  stayed alive after a swap; not seen on 2024. The holder is unknown (UNVERIFIED cause). Never attach
  a dump or debugger to a live Revit to find it.

## Stale-assembly symptoms

- `MissingMethodException`, `InvalidCastException`, or behaviour that contradicts the code on disk,
  after you edited a library the running add-in already loaded: ask the human to restart Revit and
  rerun once clean before debugging. Confirm by string-searching the deployed versus built DLL for a
  DISTINCTIVE new type name.
- Build with the configuration named explicitly. A plain `dotnet build` of a solution once mapped
  every configuration to the Revit 2022 one and deployed there, so the 2024 session ran a stale add-in
  and produced well-formed, old-schema output with no exception. Have output carry a schema version
  and the producing assembly name, and check them.

## Diagnosing a startup failure

Ribbon buttons that "do nothing" with no log lines are startup crashes. Read the newest journal in
`%LOCALAPPDATA%\Autodesk\Revit\Autodesk Revit <year>\Journals\`:

```powershell
$j = Get-ChildItem "$env:LOCALAPPDATA\Autodesk\Revit\Autodesk Revit 2024\Journals\*.txt" |
     Sort-Object LastWriteTime | Select-Object -Last 1
Select-String -Path $j.FullName -Pattern "API_ERROR|API_SUCCESS|LoadAddin|conflicts with"
```

Look for `' API_SUCCESS` / `' API_ERROR`, `Jrn.Directive "LoadAddin"`, exception stacks and event
timing. The two usual killers: `API_ERROR: Assembly version conflict` and
`RevitAPI ... conflicts with ... preloaded` (see the pinning rule in [project-setup.md](project-setup.md)). After a
crash the journal is flushed when your own log may not be.
