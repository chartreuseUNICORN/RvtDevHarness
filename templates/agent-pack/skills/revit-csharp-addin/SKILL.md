---
name: revit-csharp-addin
description: Builds and structures C# Revit add-ins - csproj multi-targeting (net48 for Revit 2023/2024, net8 for 2025/2026, net10 for 2027), `Debug R23`..`Debug R27` configurations, Nice3point reference-only API packages, .addin manifests, deployment with SkipAddinDeploy, assembly and dependency conflicts, AssemblyLoadContext on 2025+, version differences including 32-bit ElementId on 2023 and 64-bit after, and wiring a project to the RvtDevHarness hot-reload loop. Use when creating or editing a Revit add-in csproj or manifest, adding a NuGet dependency, building for a Revit year, or diagnosing MissingMethodException, FileLoadException, "Assembly version conflict", MSB3027, or an add-in that fails at Revit startup.
---

# Revit C# add-ins: build, load, multi-version

This skill owns build, loading, dependencies and net48-versus-net8. Revit API member facts live in
`revit-api`; the live run loop and its exit codes in `rvtharness`; in-Revit tests in `revit-test`.

## Two kinds of project

| Kind | Loaded by | Holds | Changes need |
|---|---|---|---|
| Startup add-in | an `.addin` manifest, at Revit start | `IExternalApplication.OnStartup`: ribbon, `IUpdater`, `DockablePane`, long-lived events and `ExternalEvent`s, DirectContext3D servers | a Revit restart by the human |
| Hot-loadable command assembly | the RvtDevHarness shim, per run | `IExternalCommand` bodies and their helpers | `rvtharness reload-run`, no restart |

Keep command logic in the hot-loadable assembly so it iterates in seconds. Give it NO
`ProjectReference` to a shared library that a startup add-in also loads, and no reference to any
harness assembly: it depends on the Revit API and the BCL only. WHY: on net48 the session keeps the
first-loaded copy of a shared library, so the fresh command would bind the stale one
(`MissingMethodException`), and harness-assembly types do not unify across the reload boundary.

## Build

```powershell
dotnet build src\MyAddin\MyAddin.csproj -c "Debug R24" -p:SkipAddinDeploy=true   # net48, Revit 2024
dotnet build src\MyAddin\MyAddin.csproj -c "Debug R25" -p:SkipAddinDeploy=true   # net8, Revit 2025
```

- Build each csproj with its Revit configuration named. Never run a bare `dotnet build` of the
  solution: it may map to another year's configuration and deploy a stale add-in silently.
- Pass `-p:SkipAddinDeploy=true` whenever Revit is open (Revit locks deployed DLLs).
- `MSB3027`/`MSB3021` with no `CSnnnn` error: compilation succeeded, only the locked copy failed.
  Retry once; if it persists, a deploy step ignores `SkipAddinDeploy`.
- Done for a build means: every targeted configuration builds with zero errors, and you read the
  warnings you introduced. A clean compile for a year is not evidence the add-in works in that year.

## Project rules (details: [references/project-setup.md](references/project-setup.md))

- One csproj, configuration-driven: `Debug R23`/`Debug R24` -> `net48`, `Debug R25`/`Debug R26` ->
  `net8.0-windows`, `Debug R27` -> `net10.0-windows`, `PlatformTarget` x64,
  `EnableDynamicLoading=true` on net8 and later. The plain `Debug`/`Release` configuration means
  Revit 2024.
- Reference Revit through `Nice3point.Revit.Api.RevitAPI` / `RevitAPIUI` (and `AdWindows` for ribbon
  chrome) with `ExcludeAssets=runtime`; nothing Revit ships may be copied into bin.
- Pinning versus floating those packages is an open disagreement between recorded templates. Current
  best reading: pin to the year's lowest point release (`2024.0.*`), because a newer resolved point
  release produced a live `RevitAPI ... conflicts with ... preloaded` failure. State which you used.
- Gate every deploy step on `SkipAddinDeploy`.
- Manifests: `%APPDATA%\Autodesk\Revit\Addins\<year>\`, top level only; a unique GUID per add-in.
- No `TaskDialog`/`MessageBox` on any path an agent can trigger, and an empty `message` on a failing
  command: a modal blocks Revit's UI thread and every harness request times out (the dialog rule and
  its one exception: the `rvtharness` skill).
- Never call `Save`/`SaveAs`/`SynchronizeWithCentral` from add-in code an agent runs.

## Dependency rules (details: [references/loading-and-dependencies.md](references/loading-and-dependencies.md))

Before adding ANY PackageReference that copies a DLL into bin, check it against these:

- net48: all add-ins share one AppDomain and unsigned assemblies bind by simple name; the first copy
  loaded wins for the session. Add-ins get no binding redirects.
- Avoid Serilog and its satellites (another add-in preloads an old Serilog); use the JSON library
  Revit already loaded (Newtonsoft on 2024), not a newer System.Text.Json.
- netstandard2.0 closure packages (System.Memory, System.Buffers, ...) need a scoped simple-name
  `AssemblyResolve`; verify binds in a deployed Revit session, not only in tests.
- net8 (2025+): manifest add-ins live in the Default ALC, where a framework assembly can never be
  replaced by a higher version (Roslyn 4.12+ fails; pin 4.11.0).
- Prefer zero dependencies. If you must add one, say which rule above you checked.

## Versions (details: [references/versions.md](references/versions.md))

- 64-bit `ElementId`: the facts live in the `revit-api` skill (`gotchas\elementid.md`); guard
  pre-2024 code with `#if` as [references/versions.md](references/versions.md) describes.
- Grep the `revit-api` reference for EACH year you target; use `#if` on a constant your csproj
  actually defines for members that exist in one year only.
- Verify behaviour on one year live first, then widen; report untested years as untested.

## Wire the project to the harness

Follow `<harness-repo>\templates\README.md`. It is the source of truth; do not copy its contents into
this repo's docs. In order:

1. Copy `<harness-repo>\templates\HotReload.targets` into this repo and import that copy
   (`<repo>\...\HotReload.targets`) from every hot-loadable csproj. It stamps a build canary into the
   DLL and a `.stamp.json` sidecar; without it every harness run exits 6.
2. Gate deploy steps on `SkipAddinDeploy` (above).
3. Write `hotreload.json` at the repo root from `<harness-repo>\templates\hotreload.sample.json`;
   check it with `rvtharness config --validate` (exit 0).
4. Optionally copy `<harness-repo>\templates\ensure-rvtharness-shim.ps1` into `<repo>\scripts\` and
   call it from dev-loop scripts; it only verifies the shim is installed and never installs it.
5. `<harness-repo>\templates\Snippet.csproj.template` documents the scratch project the CLI builds
   for `query`/`eval`; read it when a snippet fails to build for a reason the snippet does not
   explain.
6. Installing the shim (and the MCP server) is a human step with Revit closed.

Then `rvtharness reload-run <name>` should print changed behaviour with `Canary OK` and no restart.

## Diagnose

| Symptom | Read |
|---|---|
| Add-in fails at startup; ribbon does nothing; no log lines | newest Revit journal: [references/loading-and-dependencies.md](references/loading-and-dependencies.md) (last section) |
| `MissingMethodException`, `InvalidCastException`, behaviour contradicts disk | stale assembly: ask the human to restart Revit, rerun once clean, then debug |
| `FileNotFoundException` / `TypeInitializationException` on first use of a package | missing binding redirect: [references/loading-and-dependencies.md](references/loading-and-dependencies.md) |
| `FileLoadException` on 2025+ for a framework assembly | Default ALC rule: [references/loading-and-dependencies.md](references/loading-and-dependencies.md) |
| Regex validators, PowerShell scripts, NUnit timeout on net8, JSON escaping, "cannot happen" bugs | [references/windows-dotnet-traps.md](references/windows-dotnet-traps.md) |

Never attach a debugger, dump or profiler tool to a running Revit; it can hang Revit and lose the
human's work. Logs and the journal are the instruments.
