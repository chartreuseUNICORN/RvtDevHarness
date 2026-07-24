# Revit Add-in Hot Reload — Analysis & Design-Doc Plan

## Context

Our agent dev loop (ricaun.RevitTest harness) injects tests into a live Revit session, but any change to the add-in DLL itself requires a Revit restart: the DLL is loaded at startup via its `.addin` manifest and is never reloaded (net48 can't unload; on .NET 8 it sits in the default ALC). This repo — chuongmep's RevitAddInManager — was analyzed as the reference implementation of DLL reload-without-restart. Goal: a design document describing how to get VS-hot-reload-equivalent behavior in our own add-in repos, for both Revit generations. This repo itself is NOT modified.

## What the analysis established (verified in code)

- **net48 (Revit 2019–2024)**: `AddInManager\Command\AddinManagerBase.cs:47-89` + `Model\AssemLoader.cs` — copy DLL+deps to a unique `%TEMP%` folder per run, `Assembly.LoadFile` the copy, reflect + `IExternalCommand.Execute`. Original never locked; freshness comes from the unique path. No unload — old copies/statics accumulate.
- **.NET 8 (Revit 2025+)**: `AddinManagerBase.cs:91-149` + `Model\AssemblyLoadContext.cs` — collectible ALC + `AssemblyDependencyResolver`, `LoadFromStream` (DLL + PDB, zero file locks), execute, `Unload()` + GC loop with `WeakReference` leak detection. `RevitAPI*` excluded so API types unify with the default context. Requires `EnableDynamicLoading=true`.
- Dynamically loaded DLLs bypass Revit's unsigned-add-in security dialog (manifest-loaded DLLs re-prompt per rebuild hash).

## Deliverable

ONE new file: `C:\Users\mattycakes\.claude\docs\revit-hot-reload-design.md` (alongside the user's other cross-project playbooks). No code changes anywhere.

## Design decisions the doc will record (settled during planning)

**Two-phase architecture; the phases are independent:**

**Phase 1 — manifest-free test loop (no new components; restores the AGENT loop):**
- On dev machines, stop deploying the implementation add-in's `.addin` manifest; the test project's existing `ProjectReference` carries the impl into the test output, and the listener's warm per-run reload of the test assembly pulls the freshly built impl with it.
- Freshness canary: build stamps a GUID/ticks into the impl + a stamp file; an always-run test asserts they match, so a stale load is reported explicitly ("impl did not hot-reload") instead of producing phantom results. This converts unverified ricaun-listener internals into an observable.
- net48 fallback if the canary shows identity-dedupe staleness: Debug-only auto-increment of `AssemblyVersion`. .NET 8: add `EnableDynamicLoading=true` to impl csproj.
- Any test-relied-upon `OnStartup` state (e.g. logger config) moves into test `OneTimeSetUp`.

**Phase 2 — loader shim (restores the HUMAN interactive loop):**
- Tiny manifest-loaded shim (`IExternalApplication` + commands, multi-targeted like the reference csproj): ribbon "Dev" panel from a `hotreload.json` config (name → assemblyPath → fullClassName, re-read per invocation), plus a faceless "re-run last" command (last-run persisted to config; keyboard-shortcut friendly). No pipe trigger in v1 — the agent loop already has the harness pipe.
- Shim loads the impl per invocation using exactly the two reference mechanisms, with hygiene fixes: assembly-name-prefix exclusion list (`RevitAPI`, `RevitAPIUI`, `AdWindows`, `UIFramework`, `Serilog*`, the shim itself) instead of path-substring; AssemblyResolve handler answers only for the current temp folder and unhooks in `finally`; no `MessageBox` (CLEF log instead); no caching of instances/assemblies across runs (strings only); drop the reference's `CopyGeneratedFilesBack` and interactive missing-assembly dialog.
- Type-identity boundary = Revit API + BCL only; no contracts assembly in v1 (a contracts DLL would be a second never-reloadable component). `HOTRELOAD_IMPL_DIR` env var covers the empty-`Assembly.Location` caveat of stream loading.
- ALC-per-invocation (not long-lived swapped ALC): a pinned/leaked ALC then degrades to a memory warning (logged with leak counter), never stale code.

**Honest limits + detection (doc gets its own section):**
- Never hot-reloadable: `IExternalApplication` startup work (ribbon, dockable panes, updaters, event subs, long-lived `ExternalEvent`s), shim changes, listener/adapter bumps, manifest edits. Coding rule: hot-loaded commands must not hand instances to anything outliving `Execute`.
- Detection: shim writes a session-stamp file at `OnStartup` (version/hash/PID); runner preflight compares stamp vs disk → new exit code 4 = "shim rebuilt since Revit started — restart" (extends the skill's exit-2/3 convention). Freshness canary catches impl staleness.
- Security-dialog benefit: impl rebuilds never re-prompt (not manifest-loaded); only the rarely-rebuilt shim does.

**Alternative rejected (recorded in doc):** driving the loop through RevitAddInManager's `AddInManagerFaceless` — last-command state is set only via its WPF UI, errors surface as modal `MessageBox`es (agent-loop poison), `CopyGeneratedFilesBack` side effects, third-party release cadence. Keep it as an installed dev utility; its code is the blueprint only.

## Doc outline (12 sections)

1. Problem & goals · 2. Architecture overview (shell/impl split, diagram) · 3. Phase 1 manifest-free test loop · 4. Phase 2 loader shim (contract, `hotreload.json` schema, UX) · 5. net48 mechanics (temp-copy, resolve hygiene, version policy) · 6. .NET 8 mechanics (ALC, exclusion list, deps.json, unload detection, Location caveat) · 7. Coding rules for hot-loaded code (reviewer checklist) · 8. Restart-required list + detection protocol (stamp file, exit 4) · 9. Harness integration deltas (runner, ensure-script, skip-deploy scope narrows to shim/listener) · 10. Security-dialog behavior · 11. Alternatives considered · 12. Phased adoption checklist + unverified-assumptions register

**Unverified-assumptions register (kept explicit in the doc):** (a) ricaun listener load/dependency-resolution behavior per runtime — canary makes it observable; (b) "dynamic loads never trigger the security dialog" is product behavior, not a documented Autodesk guarantee; (c) net48 fusion dedupe for listener dependency resolution — same canary.

## Source references to cite in the doc

- `AddInManager\Command\AddinManagerBase.cs` (both load paths — the blueprint)
- `AddInManager\Model\AssemblyLoadContext.cs` (collectible ALC + exclusion pattern)
- `AddInManager\Model\AssemLoader.cs` (temp-copy/LoadFile/resolve handler to adapt)
- `AddInManager\RevitAddinManager.csproj` (multi-target + `EnableDynamicLoading` wiring)
- `C:\Users\mattycakes\.claude\skills\revit-test\SKILL.md` (loop conventions being extended)

## Execution steps

1. Write `C:\Users\mattycakes\.claude\docs\revit-hot-reload-design.md` per the outline above, incorporating all settled decisions. (~1 file, no code.)
2. Verify: doc covers all 12 sections; every mechanism claim carries a file:line reference into this repo or SKILL.md; unverified items are flagged as such; adoption checklist is phased and each step names its own observable (canary test, exit codes, stamp file).

## Verification

Document-only deliverable — no build/tests apply. Review criteria: (a) an implementer could execute Phase 1 in an add-in repo from the checklist alone; (b) nothing claims coverage the harness can't give (UI layer explicitly excluded); (c) both Revit generations addressed. Implementation of Phase 1/2 in a real add-in repo is a follow-up task, not part of this plan.
