---
name: rvtharness
description: Drive the RvtDevHarness hot-reload harness — edit, compile, hot-reload, and execute Revit add-in commands and tests against live Revit sessions with no Revit restart. Use in any repo with a hotreload.json, and when developing the harness itself.
---

# rvtharness — the agent's Revit hot-reload loop

Everything here is operational. Architecture and rationale live in the design doc:
`C:\Users\mattycakes\.claude\docs\revit-hot-reload-design.md`. Adoption for a new repo:
`templates\README.md` in the harness repo (`C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness`).

## How it works (30 seconds)

A tiny manifest-loaded **shim** add-in runs inside each Revit session and serves a named pipe
(`\\.\pipe\rvtharness.<pid>`). The **`rvtharness` CLI** (net8 console; run it via
`dotnet run --project src\RvtDevHarness.Cli --` from the harness repo, or a built copy) reads the
repo's `hotreload.json`, builds the target project, and sends `{assemblyPath, fullClassName}` over the
pipe. The shim hot-loads the DLL **fresh per invocation** (net48: temp-copy + `LoadFile`; Revit 2025+:
collectible ALC + `LoadFromStream`, zero file locks) and executes it on the UI thread via a long-lived
`ExternalEvent`. A build-stamp **canary** (`AssemblyMetadata` + `.stamp.json` sidecar) proves every run
executed the fresh build — never trust behavior alone.

The payoff: the agent can edit → `reload-run` all day with **no Revit restart and no security dialog**.

## Session ownership — the human owns Revit

- The human starts/stops Revit and approves the unsigned-add-in security dialog. The agent NEVER
  starts or kills a Revit process, and never asks to except at a designed checkpoint.
- Hot loads (impl DLL rebuilds) never re-prompt the dialog. Only a **shim redeploy** re-prompts —
  and `install-shim` refuses to run while any Revit is open (unless byte-identical), so redeploys are
  always explicit human-cooperation checkpoints: close Revit → install → reopen → approve once.
- The agent may run `install-shim` itself ONLY after confirming no Revit process is running.

## Add-in manifest stash — quiet Revit for the dev session

At the START of every rvtharness dev session, stash unrelated add-in manifests so the dev Revit
session loads only what the loop needs; RESTORE them when the work session completes.

This is not only noise reduction. On net48 every add-in shares ONE AppDomain, and an assembly with
no strong name is identified by **simple name alone** — version and path are ignored — so if another
installed add-in ships a DLL with the same file name as one of yours, whichever loads first serves
them all, for the whole session. Your add-in then silently runs someone else's build, and the failure
surfaces later as a `MissingMethodException` at a call site rather than as a load error. Stashing is
what makes the session deterministic.

- **Check for shared-assembly conflicts first.** List the DLL names your repo deploys, then look for
  the same names under the other `Addins\<V>\*\` folders:
  `Get-ChildItem "$env:APPDATA\Autodesk\Revit\Addins\<V>\*\*.dll" | Group-Object Name | Where-Object Count -gt 1`.
  Every add-in carrying a duplicate MUST be stashed, and it is worth reporting the versions found —
  measured case: `RevitFamily.Model.dll` deployed at 0.3.0.0 under one add-in and 0.2.0.0 under
  another. Freezing HIDES this rather than fixing it, so the add-in under test should still report
  which copy it actually loaded (`typeof(T).Assembly.Location` + `GetName().Version`).
- Folder: for each targeted version, `%APPDATA%\Autodesk\Revit\Addins\<V>\_inactive\` (create if
  missing). Revit only scans the top level, so moving a `.addin` into the subfolder deactivates it.
- **Move** every `.addin` in the top level into `_inactive\` EXCEPT: `RvtDevHarness.Shim.addin`,
  the ricaun.RevitTest listener manifest (`*RevitTest*.addin`), and the current repo's own add-in
  manifest(s) — stashing any of those breaks the harness or the work itself.
- **Match FILES only, never a bare `*.addin` glob.** Add-in *binary folders* are conventionally named
  after the add-in (`RevitFamily.Addin\`, `RfaTest.Addin\`), so `*.addin` matches those directories
  too and a naive move relocates the deployed DLLs out of the folder the manifest points at. Measured:
  `Get-ChildItem "$A\*.addin"` returned 9 items where 7 manifests existed, and moved two binary
  directories. Use `Get-ChildItem "$A\*.addin" -File`, and verify the count matches the manifests you
  intended before moving anything.
- Timing: manifests are read only at Revit startup, so stash BEFORE asking the human to start
  Revit (pointless after), and restore by moving everything back out of `_inactive\` at session
  end — no Revit restart needed for the restore itself; the add-ins reappear on the human's next
  normal launch.
- Move, never delete/copy. If `_inactive\` already has manifests at session start, a prior session
  didn't restore. They are only worth moving back first if any of them is in the keep-list — anything
  else would just be stashed again, so leave it and say so. Write a short `_inactive\_stash-log.txt`
  recording which manifests THIS session stashed versus which were already there; after the move the
  two are otherwise indistinguishable and the restore becomes guesswork.
- Scope: user addins only. `%PROGRAMDATA%\Autodesk\Revit\Addins\<V>` (machine-wide) is out of
  scope — needs elevation; leave it alone.
- Tell the human what was stashed (count + folder) at the start, and confirm the restore at the end.

## The loop

```
rvtharness status                      # always safe; discovery + shim freshness + config validity
rvtharness reload-run <name>           # build → hot-run → canary check   (the main loop command)
rvtharness run <name>                  # hot-run WITHOUT building (uses the DLL on disk)
rvtharness run                         # re-run last (stored in %LOCALAPPDATA%\RvtDevHarness\last-run.json)
rvtharness build <name> [--revit-version V]
rvtharness test [args…]                # delegates to hotreload.json testRunner; exit code passes through
rvtharness logs [--since-run] [--errors] [--tail N] [--file P]
rvtharness config --validate
rvtharness install-shim --revit-version V   # human-checkpoint only (see above)
```

Typical agent cycle: `status` (exit 0?) → edit code → `reload-run name` → read payload message +
`Canary OK` line → iterate. On any failure exit, consult the exit-code table before retrying.

## Exit codes → agent reaction

| Code | Meaning | Agent does |
|---|---|---|
| 0 | ok | continue |
| 1 | failure (build error, command threw — stack is in the output) | fix the code, rerun |
| 2 | no Revit running | ask the human to start Revit + approve dialogs |
| 3 | Revit up but no shim pipe | shim not installed/loaded → human checkpoint (install-shim cycle) |
| 4 | shim stale (deployed shim ≠ running session's) | ask the human to restart Revit |
| 5 | busy or ExternalEvent timeout | a modal dialog is probably open in Revit — tell the human, don't spin-retry. After the modal closes the abandoned item is skipped safely; next run is clean |
| 6 | stale impl load (canary mismatch) | the run did NOT execute the fresh build — treat results as void; rebuild and rerun; if persistent, human restarts Revit |
| 7 | usage/config/ambiguous session | fix the invocation: bad name, unresolved `{token}`, unsupported year, or 2+ sessions needing `--pid`/`--revit-version` |

## hotreload.json + multi-version tokens

Per-repo config, found by walking up from cwd; re-read every invocation. One command entry serves every
Revit version via tokens: `{revitVersion}`→"2025", `{rv}`→"25", `{tfm}`→`net48`/`net8.0-windows`,
`{configuration}` (assemblyPath only) → the expanded Configuration:

```json
"hello": { "assemblyPath": "src/MyAddin/bin/{configuration}/{tfm}/MyAddin.dll",
           "fullClassName": "MyAddin.Hello",
           "project": "src/MyAddin/MyAddin.csproj",
           "configuration": "Debug R{rv}" }
```

**Effective version** = `--revit-version` flag > the selected live session's version > config
`revitVersion`. Supported years 2019–2099; anything else is exit 7. With TWO live sessions, no-flag
commands refuse (exit 7) — pass `--revit-version 2024`/`2025` (or `--pid`) to route; this works
concurrently against both sessions.

## What can NEVER hot-reload (restart-required)

The shim itself, `.addin` manifests, the ricaun listener, and anything done at `IExternalApplication`
startup (ribbon, `IUpdater`s, `DockablePane`s, long-lived events/`ExternalEvent`s). Changing those =
human restart checkpoint. Impl-DLL changes always hot-reload; staleness is caught by the canary (exit 6).

## Rules for hot-loaded command code

- Nothing may outlive `Execute`: no static/singleton caches of instances or types, no handing `this`
  to ribbon/timers/events/registries. On net48 a violation leaks forever; on net8 it pins the ALC.
- No long-lived `ExternalEvent`/`IUpdater`/`DockablePane` creation from hot-loaded code (shim-only).
- Null-document safety is the command's job (the shim's ribbon button is enabled with no document).
- Avoid Serilog (or tolerate the oldest version another add-in may have preloaded); use the
  Revit-preloaded JSON library if you need JSON. The shim itself is deliberately zero-dependency.
- `Assembly.Location` is empty on net8 (stream-loaded) — use the `HOTRELOAD_IMPL_DIR` env var.

## Payload semantics (net48 vs net8)

- net48: `Temp folder` = per-run temp copy (locked copies accumulate until Revit closes — expected);
  `ALC leaks` always 0. Fresh statics come from the fresh `LoadFile` per run.
- net8 (2025+): folder = the actual bin dir (no copy, no locks — rebuilding a loaded DLL always works);
  `ALC leaks` **steady 1 is healthy** (the just-disposed context is frame-pinned at measurement, Debug
  builds). **Watch for growth** — a climbing number means hot-loaded code pinned its context.

## Logs

`rvtharness logs` reads CLEF: repo `logs.clef` if configured, else the shim's own
`%LOCALAPPDATA%\RvtDevHarness\logs\shim.clef` (also `shim.log` for humans). `--since-run` filters from
the config marker file or `last-run.json` mtime. CLEF omits `@l` at Information — `--errors` accounts
for that. Never truncate/delete these files (Revit holds them open).

## In-Revit tests (harness repo dogfood; pattern for consumers)

`scripts\run-revit-tests.ps1` runs `tests\RvtDevHarness.Tests.Revit` inside live Revit 2024 via the
ricaun harness (preflight exits 2/3; TRX at `logs\dev\testresults\revit-latest.trx`; expected total
printed — a lower TRX total than expected is a FAIL even at exit 0). `scripts\ensure-revittest-app.ps1`
keeps the listener manifest healthy (shared AddInId arbitration across repos — it stands down if
another repo's valid manifest exists). Traps:
- The console **shadow-copies** the test assembly — resolve repo paths from `[CallerFilePath]`, not the
  assembly directory.
- Never send a pipe `run` request from an in-Revit test (the test holds the UI thread; the
  ExternalEvent can never fire → guaranteed timeout). Pipe-existence checks only.
- Unit suite (`scripts\run-unit-tests.ps1`, Revit-free, seconds) is safe anytime; TRX at
  `logs\dev\testresults\unit-latest.trx`.

## Troubleshooting

| Symptom | Cause / action |
|---|---|
| exit 5 out of nowhere | Modal dialog in Revit (even Options). Human closes it; rerun. |
| exit 6 / behavior contradicts code on disk | Canary caught staleness. Rebuild + rerun; persistent → human restarts Revit. |
| Ribbon "Re-run last" does nothing, no log lines | Startup crash — read the newest Revit journal (`%LOCALAPPDATA%\Autodesk\Revit\Autodesk Revit <V>\Journals\`); look for `API_ERROR: Assembly version conflict` (another add-in preloaded a conflicting DLL — the shim must not share its dependencies). |
| `RevitAPI … conflicts with … preloaded` in journal | Compiled against a newer point release than installed — pin `Nice3point.Revit.Api.*` to the LOWEST point release (`20XX.0.*`). |
| status lists 2 sessions, everything exits 7 | Expected. Route with `--revit-version` or `--pid`. |
| install-shim exit 1 "Revit is running" | By design. Close ALL Revit versions first. |
| Log file shows 0 bytes | NTFS metadata lag while Revit holds it open. Read the file anyway. |

## Machine locations

- Shim deploy: `%LOCALAPPDATA%\RvtDevHarness\shim\<V>\` · manifest:
  `%APPDATA%\Autodesk\Revit\Addins\<V>\RvtDevHarness.Shim.addin`
- Logs: `%LOCALAPPDATA%\RvtDevHarness\logs\shim.log|shim.clef` · sessions:
  `…\RvtDevHarness\sessions\<pid>.json` · last run: `…\RvtDevHarness\last-run.json`
- Verified matrix: Revit 2024 (net48) and 2025 (net8) live-proven; 2026 builds clean, not live-tested.
