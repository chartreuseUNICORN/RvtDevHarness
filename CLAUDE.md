# RvtDevHarness — project rules for agents

Hot-reload harness that lets an LLM (via the `rvtharness` CLI) build, hot-load, execute, query and
eval code against a live, human-owned Revit session. Architecture and rationale:
`C:\Users\mattycakes\.claude\docs\revit-hot-reload-design.md`. Operational loop: the `rvtharness`
skill (`.claude\skills\rvtharness\SKILL.md`). Adoption for other repos: `templates\README.md`.

## Layout (what is safe to change)

- `src\RvtDevHarness.Shim` — the ONE never-reloadable component (manifest-loaded `IExternalApplication`).
  Any change here needs a shim reinstall with Revit closed plus a human restart. It must stay
  **zero-dependency** (Revit API + `RvtDevHarness.Protocol` only): a live Serilog version conflict from
  another add-in once killed it. Never add a PackageReference to it. No dialogs (`TaskDialog`/
  `MessageBox`) anywhere in shim code — a modal blocks the UI thread and every request times out.
- `src\RvtDevHarness.Protocol` — netstandard2.0, zero dependencies, hand-rolled `JsonCodec`. Shared by
  shim and CLI. Additive changes only (new ops/fields with defaults); never renumber `ExitCodes`.
- `src\RvtDevHarness.Cli` — net8 console, **no Revit references**. The LLM-facing surface.
- `samples\RvtDevHarness.SampleAddin` — hot-loadable impl. Impls reference only Revit API + BCL
  (design §12): never a harness assembly. Read-only intent is declared by an attribute the impl
  defines itself, matched by name `RvtDevHarness.HarnessQueryAttribute`.
- `tests\RvtDevHarness.Tests.Unit` — Revit-free NUnit; run anytime: `scripts\run-unit-tests.ps1`.
  Revit-free shim sources are link-compiled into it; keep new shim helpers Revit-free where possible.
- `tests\RvtDevHarness.Tests.Revit` — in-Revit dogfood via ricaun; needs a live Revit 2024 and a
  human. Never send a blocking pipe/HTTP `run` from a test (UI-thread deadlock); `/ping` is safe.

## Build / test conventions

- Build per project with a Revit Configuration: `dotnet build <csproj> -c "Debug R24"` (net48) or
  `-c "Debug R25"` (net8). The `.sln` has no `Debug R24` configuration — do not build the solution
  with it. Always `-p:SkipAddinDeploy=true` for impl builds (the CLI does this for you).
- Definition of done for any change: both shim TFMs build clean, `scripts\run-unit-tests.ps1` green,
  `tests\RvtDevHarness.Tests.Revit` builds; behavior that needs live Revit is listed explicitly for
  the human to verify (the design doc keeps a live-verification log — extend it, don't skip it).
- Never commit unless asked. Never work on `main`; branch first.

## Safety rails the harness enforces (do not weaken)

- **Transaction gate** (`TransactionGate`, shim): closed at every Revit start. A hot-loaded type that
  is not marked `[RvtDevHarness.HarnessQuery]` is refused (`gate-closed`, exit 8) until a human clicks
  "Open Gate" on the RvtDevHarness ribbon. The decision is made on the loaded TYPE in
  `CommandInvoker.Invoke`, never on the request's op string. There is no protocol path to open it.
  A marked (query) type running while the gate is closed executes inside a shim-owned transaction
  that is always rolled back (`QuerySandbox`), so the marker buys read access only; and the shim
  snapshots gate + guard around every hot-loaded execution and reverts any change (`RailSnapshot`,
  logged as SECURITY).
- **Save/Sync guard** (`SaveSyncGuard`, shim): cancels `DocumentSaving`, `DocumentSavingAs`,
  `DocumentSynchronizingWithCentral` by default; only the human ribbon button "Allow Save/Sync" lifts
  it for the session. The CLI's preflight (`SnippetPreflight`) refuses, before anything is built:
  for both verbs `.Save(`, `.SaveAs(`, `SynchronizeWithCentral`; for `query` additionally
  `Transaction`, `SubTransaction`, `TransactionGroup`, `.Delete(` and reflection (`GetMethod(`,
  `Invoke(`, `dynamic`). Preflight is defense-in-depth; the shim-side rails are the real controls.
- Loopback only: the shim's HTTP listener binds `http://127.0.0.1:<port>/` and nothing else.

## Session ownership

The human starts/stops Revit, approves the security dialog, opens the gate, and lifts the save guard.
The agent never launches or kills Revit and never runs `install-shim` while any Revit is open. Stash
unrelated add-in manifests at session start and restore them at the end (skill: "Add-in manifest
stash"; shared-assembly rule).

## Delegation (Claude Code)

Gate/guard/preflight code and anything touching `SaveSyncGuard`, `TransactionGate`,
`HarnessQueryDetection`, `HttpServer` or `SnippetPreflight` goes to `security-executor`. Mechanical
work (templates, docs, tests that follow an existing pattern) goes to `mech-executor`/`task-rabbit`.
Consult the `revit-api` skill before writing any `Autodesk.Revit.*` call; verify member names in its
reference files, never from memory.
